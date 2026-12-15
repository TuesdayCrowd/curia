using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Infrastructure;
using Curia.OperatorTool;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.BoardListProbe;
using static Curia.Api.Tests.NameProbe;

namespace Curia.Api.Tests;

/// <summary>
/// Errata F-B2: an operator verb works at every pool size the constructor accepts. PL1 <c>search-audit</c> and PL2 <c>reindex-search</c> at <c>Maximum Pool Size=4</c> (the Forum's share is two) exit 0, PL3 the
/// audit's output is the same bytes at pool 4 and pool 20, PL4 the index's stream holds one connection of a pool of two (a second is free while it is open), PL5 only a bare pool wait is worded as one.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("role-forum")]
public sealed class SearchAuditPoolTests(RoleForumFixture forum) : IClassFixture<RoleForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A short wait, so a starved pool is red in two seconds and not fifteen.
    private string Pool(int size) => $"{forum.RoleConnectionString};Maximum Pool Size={size};Timeout=2";

    private async Task<(int Exit, string Out, string Err)> OperatorAsync(string verb, int pool)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync([verb], Pool(pool), forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task F_B2_PL1_SearchAuditAtPoolFourExitsZero()
    {
        await StoreAsync(forum, Name("pl1"), 4, 2, Ct);
        var at4 = await OperatorAsync("search-audit", 4);
        Assert.Equal((0, string.Empty), (at4.Exit, at4.Err));
    }

    [Fact]
    public async Task F_B2_PL2_ReindexSearchAtPoolFourExitsZero()
    {
        await StoreAsync(forum, Name("pl2"), 4, 2, Ct);
        var at4 = await OperatorAsync("reindex-search", 4);
        Assert.Equal((0, string.Empty), (at4.Exit, at4.Err));
    }

    [Fact]
    public async Task F_B2_PL3_TheAuditSaysTheSameBytesAtPoolFourAndTwenty()
    {
        await StoreAsync(forum, Name("pl3"), 6, 3, Ct);
        var at4 = await OperatorAsync("search-audit", 4);
        var at20 = await OperatorAsync("search-audit", 20);
        Assert.Equal((0, 0), (at4.Exit, at20.Exit));
        Assert.Equal(at20.Out, at4.Out);
        Assert.StartsWith("posts ", at4.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task F_B2_PL4_TheStreamHoldsOneConnection()
    {
        await StoreAsync(forum, Name("pl4"), 4, 2, Ct);
        var builder = new NpgsqlConnectionStringBuilder(forum.RoleConnectionString) { MaxPoolSize = 2, Timeout = 2 };
        await using var source = NpgsqlDataSource.Create(builder.ConnectionString);
        await using var index = new PostgresSearchIndex(source);
        var entries = index.ReadAllAsync(Curia.Infrastructure.Search.ShippedSearchIndexRules.Shipped.Version, Ct).GetAsyncEnumerator(Ct);
        await using (entries.ConfigureAwait(false))
        {
            Assert.True(await entries.MoveNextAsync());
            await using var second = await source.OpenConnectionAsync(Ct);   // would wait out the 2 s Timeout and throw if the stream held both
            Assert.Equal(System.Data.ConnectionState.Open, second.State);
        }
    }

    [Fact]
    public void F_B2_PL5_OnlyAWaitClassifiedAtTheOpenIsWordedAsOne()
    {
        var wait = new ConnectionWaitException("x", new NpgsqlException("The connection pool has been exhausted", new TimeoutException("y")));
        Assert.True(PostgresStoreFaults.IsConnectionWait(new LogUnreadableException("TimeoutException", wait)));
        Assert.True(PostgresStoreFaults.Is(wait));                                            // R11.71 still holds it a store fault
        Assert.Equal("TimeoutException", PostgresStoreFaults.Cause(wait));                    // the cause is what it was
        Assert.False(PostgresStoreFaults.IsConnectionWait(new NpgsqlException("Exception while reading from stream", new TimeoutException("Timeout during reading attempt"))));
        Assert.False(PostgresStoreFaults.IsConnectionWait(new TimeoutException("x")));
        Assert.False(PostgresStoreFaults.IsConnectionWait(new NpgsqlException("refused")));
    }

    [Fact]
    public async Task F_B2_PL6_TheWaitIsWordedAndAnotherFaultIsNot()
    {
        var words = OperatorCommands.StoreUnavailableWords(await StarvedReadAsync());
        Assert.Contains("(cause: TimeoutException)", words, StringComparison.Ordinal);
        Assert.Contains(PostgresStoreFaults.ConnectionWaitHint, words, StringComparison.Ordinal);
        Assert.DoesNotContain("Maximum Pool Size", OperatorCommands.StoreUnavailableWords(new NpgsqlException("refused")), StringComparison.Ordinal);
        Assert.Contains(PostgresStoreFaults.ConnectionWaitHint, ErrataText(), StringComparison.Ordinal);   // R11.153 words: the span is the code's
    }

    private static string ErrataText()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
    }

    /// <summary>A stream asked for while both connections of a pool of two are held: the store fault the wait raises, as the verb would catch it.</summary>
    private async Task<LogUnreadableException> StarvedReadAsync()
    {
        var builder = new NpgsqlConnectionStringBuilder(forum.RoleConnectionString) { MaxPoolSize = 2, Timeout = 1 };
        await using var source = NpgsqlDataSource.Create(builder.ConnectionString);
        await using var one = await source.OpenConnectionAsync(Ct);
        await using var two = await source.OpenConnectionAsync(Ct);
        await using var index = new PostgresSearchIndex(source);
        return await Assert.ThrowsAsync<LogUnreadableException>(async () =>
        {
            await foreach (var _ in index.ReadAllAsync(1, Ct)) break;
        });
    }

    /// <summary>PL8: the wait is classified at the open, by type, whatever the driver words it.</summary>
    [Fact]
    public async Task F_B2_PL8_AnOpenThatWaitsOutThePoolIsClassifiedAtTheOpen() =>
        Assert.True(PostgresStoreFaults.IsConnectionWait(await StarvedReadAsync()));

    /// <summary>PL9: a command that outruns its Command Timeout is a store fault without the connection hint.</summary>
    [Fact]
    public async Task F_B2_PL9_ACommandTimeoutIsNotAConnectionWait()
    {
        var builder = new NpgsqlConnectionStringBuilder(forum.RoleConnectionString) { MaxPoolSize = 2, CommandTimeout = 1 };
        await using var source = NpgsqlDataSource.Create(builder.ConnectionString);
        await using var connection = await source.OpenConnectionAsync(Ct);
        await using var sleep = new NpgsqlCommand("SELECT pg_sleep(3);", connection);
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => sleep.ExecuteNonQueryAsync(Ct));
        Assert.True(PostgresStoreFaults.Is(thrown));
        Assert.False(PostgresStoreFaults.IsConnectionWait(thrown));
        Assert.DoesNotContain("Maximum Pool Size", OperatorCommands.StoreUnavailableWords(thrown), StringComparison.Ordinal);
    }

    [Fact]
    public async Task F_B2_PL7_AnotherIndexVersionsRowsAreNotTheAudits()
    {
        await StoreAsync(forum, Name("pl7"), 3, 1, Ct);
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        const string plant = "INSERT INTO search_docs (seq, index_version, post_id, digest, board, kind, author, tags_folded, terms_truncated) VALUES (987654322, 99, 'other', 'sha-256:other', 'b', 'question', 'x', '{}', false); " +
                             "INSERT INTO search_terms (index_version, term, seq, title_tf, tag_tf, body_tf) VALUES (99, 'other', 987654322, 1, 0, 0), (99, 'other', 987654323, 1, 0, 0);";
        await using (var insert = new NpgsqlCommand(plant, admin)) await insert.ExecuteNonQueryAsync(Ct);
        try
        {
            var audit = await OperatorAsync("search-audit", 4);
            Assert.Equal(0, audit.Exit);
        }
        finally
        {
            await using var delete = new NpgsqlCommand("DELETE FROM search_terms WHERE index_version = 99; DELETE FROM search_docs WHERE index_version = 99;", admin);
            await delete.ExecuteNonQueryAsync(Ct);
        }
    }
}
