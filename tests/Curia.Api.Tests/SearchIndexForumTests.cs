using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using Curia.Application.Retrieval;
using Curia.Domain.Search;
using Curia.Tests.Shared;
using Curia.OperatorTool;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.BoardListProbe;
using static Curia.Api.Tests.NameProbe;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G88, db/0008, through the Forum as the application role (the fixture's host connects as it, with the grants a deployment has): SIF1 the rows the route's own appends wrote are the log's, a vote leaves none
/// (SI9) and <c>search-audit</c> says so; SIF2 <c>reindex-search</c> run with the application role's own connection string rebuilds what the owner removed, and <c>search-audit</c> finds a planted row and exits 7
/// (LSI2's shape); SIF3 a Forum over a database without the tables, or under a runtime whose letter table is not the build's, does not start and says why (R11.114, R11.116); SIF4 the query cap (R9.79).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every statement is a constant or built from the fixture's own generated names.")]
[Collection("role-forum")]
public sealed class SearchIndexForumTests(RoleForumFixture forum) : IClassFixture<RoleForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(int Exit, string Out, string Err)> OperatorAsync(string[] args, SearchIndexRules? rules = null)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        // The application role's own connection string: reindex-search and search-audit need no owner role.
        var exit = await OperatorCommands.RunAsync(args, forum.RoleConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct, searchRules: rules);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, admin);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private async Task AdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// SIF1: every discussion post the route stored has its document, a vote the route stored has none (SI9), and the audit is quiet. The oracle for the post count is the events table by SQL, a different
    /// reading from the index's own.
    /// </summary>
    [Fact]
    public async Task R9_75_SIF1_TheRoutesAppendsWriteTheRowsAndAVoteWritesNone()
    {
        var board = Name("sif1");
        var stored = await StoreAsync(forum, board, 4, 2, Ct);
        var documentsBefore = await CountAsync("SELECT count(*) FROM search_docs;");
        await StoreVoteAsync(forum, board, stored[0].Digest, Ct);

        var posts = await CountAsync("SELECT count(*) FROM events WHERE seq > 0 AND event_type = 'post.accepted' AND payload->>'kind' IN ('question','answer','finding','comment','revision');");
        var documents = await CountAsync("SELECT count(*) FROM search_docs;");
        var audit = await OperatorAsync(["search-audit"]);

        Assert.Equal(posts, documents);
        Assert.Equal(documentsBefore, documents);                  // the vote added none
        Assert.Equal(0, audit.Exit);
        Assert.Equal($"posts {posts.ToString(CultureInfo.InvariantCulture)}  findings 0", audit.Out.Trim());
    }

    /// <summary>
    /// SIF2: the owner removes a post's rows, and <c>reindex-search</c> (the role's own connection) writes them back and says how many; the owner then changes a row and plants another, and
    /// <c>search-audit</c> exits 7 naming each by <c>seq</c>, and a second <c>reindex-search</c> replaces neither. The owner puts the rows right and the audit is quiet.
    /// </summary>
    [Fact]
    public async Task R11_114_SIF2_ReindexRebuildsWhatTheOwnerRemovedAndTheAuditFindsWhatIsPlanted()
    {
        var board = Name("sif2");
        var stored = await StoreAsync(forum, board, 3, 1, Ct);
        var seqs = new List<long>();
        foreach (var post in stored) seqs.Add(await CountAsync($"SELECT seq FROM events WHERE event_id = '{post.PostId}';"));
        var total = await CountAsync("SELECT count(*) FROM search_docs;");

        await AdminAsync($"DELETE FROM search_terms WHERE seq = {seqs[0]}; DELETE FROM search_docs WHERE seq = {seqs[0]};");
        var missing = await OperatorAsync(["search-audit"]);
        var rebuilt = await OperatorAsync(["reindex-search"]);
        var quiet = await OperatorAsync(["search-audit"]);

        var term = await CountAsync($"SELECT count(*) FROM search_terms WHERE seq = {seqs[1]};");
        await AdminAsync($"UPDATE search_terms SET body_tf = body_tf + 7 WHERE seq = {seqs[1]} AND term = (SELECT min(term) FROM search_terms WHERE seq = {seqs[1]});");
        await AdminAsync($"INSERT INTO search_docs (seq, index_version, post_id, digest, board, kind, author, tags_folded, terms_truncated) VALUES (987654321, {SearchIndex.Version}, 'ghost', 'sha-256:ghost', 'b', 'question', 'x', '{{}}', false);");
        try
        {
            var planted = await OperatorAsync(["search-audit"]);
            var again = await OperatorAsync(["reindex-search"]);
            var stillPlanted = await OperatorAsync(["search-audit"]);

            Assert.Equal((7, true), (missing.Exit, missing.Out.Contains($"missing  seq={seqs[0].ToString(CultureInfo.InvariantCulture)}", StringComparison.Ordinal)));
            Assert.Equal(0, rebuilt.Exit);
            Assert.Contains($"already_indexed {(total - 1).ToString(CultureInfo.InvariantCulture)}  inserted 1  still_missing 0", rebuilt.Out, StringComparison.Ordinal);
            Assert.Equal(0, quiet.Exit);
            Assert.True(term > 0);
            Assert.Equal(7, planted.Exit);
            Assert.Contains($"different  seq={seqs[1].ToString(CultureInfo.InvariantCulture)}", planted.Out, StringComparison.Ordinal);
            Assert.Contains("extra  seq=987654321", planted.Out, StringComparison.Ordinal);
            Assert.Equal(0, again.Exit);
            Assert.Contains("inserted 0", again.Out, StringComparison.Ordinal);       // a wrong row is the audit's, never this verb's
            Assert.Equal(7, stillPlanted.Exit);
        }
        finally
        {
            await AdminAsync("DELETE FROM search_terms WHERE seq = 987654321; DELETE FROM search_docs WHERE seq = 987654321;");
            await AdminAsync($"UPDATE search_terms SET body_tf = body_tf - 7 WHERE seq = {seqs[1]} AND term = (SELECT min(term) FROM search_terms WHERE seq = {seqs[1]});");
        }

        Assert.Equal(0, (await OperatorAsync(["search-audit"])).Exit);
    }

    /// <summary>SIF3a, R11.114: a Forum whose database lacks a table of db/0008 says so at Error (7018) and does not start; with it back, it does (the control).</summary>
    [Fact]
    public async Task R11_114_SIF3_AForumWithoutTheTablesDoesNotStart()
    {
        await AdminAsync("ALTER TABLE search_terms RENAME TO search_terms_hidden;");
        try
        {
            using var refused = new LogCapture();
            await using var without = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(refused)));
            var started = Record.Exception(() => _ = without.Services);

            Assert.NotNull(started);
            Assert.DoesNotContain("hasn't been initialized", started.ToString(), StringComparison.Ordinal);
            Assert.Contains("curia/search-index/not-applied", started.ToString(), StringComparison.Ordinal);
            Assert.Contains(refused.All, e => e.EventId == 7018 && e.Level == LogLevel.Error);
        }
        finally
        {
            await AdminAsync("ALTER TABLE search_terms_hidden RENAME TO search_terms;");
        }

        using var control = new LogCapture();
        await using var with = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(control)));
        Assert.Null(Record.Exception(() => _ = with.Services));
        Assert.DoesNotContain(control.All, e => e.EventId == 7018);
        Assert.Contains(control.All, e => e.EventId == 7016);
    }

    /// <summary>SIF3b, R11.116: a Forum whose runtime's letter table is not the build's does not start, and records no digest.</summary>
    [Fact]
    public async Task R11_116_SIF3_AForumUnderADifferentRuntimeDoesNotStart()
    {
        var shipped = Curia.Infrastructure.Search.ShippedSearchIndexRules.Shipped;
        var drifted = new SearchIndexRules(shipped.Fold, shipped.FoldDigest, shipped.CommittedTokenizerDigest, () => [.. new byte[32]]);
        using var log = new LogCapture();
        await using var host = forum.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(log);
            services.AddSingleton(drifted);
        }));

        var started = Record.Exception(() => _ = host.Services);

        Assert.NotNull(started);
        Assert.DoesNotContain("hasn't been initialized", started.ToString(), StringComparison.Ordinal);
        Assert.Contains("curia/search-index/tokenizer-changed", started.ToString(), StringComparison.Ordinal);
        Assert.Contains(PublishedHostWords.Tokenizer, started.ToString(), StringComparison.Ordinal);
        Assert.Contains(log.All, e => e.EventId == 7018 && e.Level == LogLevel.Error);
    }

    /// <summary>
    /// U14, R11.116 (rev.): neither search verb reads or writes on a host whose casing of letters is not the build's. The rules are of the next version, for which no row exists, so a verb that skipped the
    /// check would write (<c>reindex-search</c>) or report every post missing (<c>search-audit</c>).
    /// </summary>
    [Theory]
    [InlineData("reindex-search")]
    [InlineData("search-audit")]
    public async Task R11_116_U14_AnOperatorSearchVerbRefusesAHostThatCasesDifferentlyAndWritesNothing(string verb)
    {
        await StoreAsync(forum, Name("u14-" + verb), 2, 1, Ct);
        var shipped = Curia.Infrastructure.Search.ShippedSearchIndexRules.Shipped;
        var next = (short)(SearchIndex.Version + 1);
        var drifted = new SearchIndexRules(shipped.Fold, shipped.FoldDigest, shipped.CommittedTokenizerDigest, () => [.. new byte[32]], next);

        var run = await OperatorAsync([verb], drifted);
        var written = await CountAsync($"SELECT count(*) FROM search_docs WHERE index_version = {next};");

        Assert.Equal((3, string.Empty, 0L), (run.Exit, run.Out, written));
        Assert.Equal($"error: {PublishedHostWords.Tokenizer} (curia/search-index/tokenizer-changed)", run.Err.TrimEnd('\n'));
    }

    /// <summary>SIF4, R9.79: 32 distinct terms are searched, 33 are refused 400 before anything is read, repeats and the ignored words cost none, and the refusal echoes nothing of the query.</summary>
    [Fact]
    public async Task R9_79_SIF4_AQueryOfMoreThanThirtyTwoDistinctTermsIsRefused()
    {
        string Query(int distinct, string prefix) => Uri.EscapeDataString(string.Join(' ', Enumerable.Range(0, distinct).Select(i => prefix + i.ToString("D3", CultureInfo.InvariantCulture))));
        async Task<(HttpStatusCode Status, string Body)> SearchAsync(string q)
        {
            using var response = await forum.Client.GetAsync(new Uri("/v1/search?q=" + q, UriKind.Relative), Ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        var served = await SearchAsync(Query(32, "okterm"));
        var repeated = await SearchAsync(Uri.EscapeDataString(string.Join(' ', Enumerable.Repeat(string.Join(' ', Enumerable.Range(0, 32).Select(i => "okterm" + i.ToString("D3", CultureInfo.InvariantCulture))), 3)) + " the and of"));
        var refused = await SearchAsync(Query(33, "secretterm"));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.BadRequest), (served.Status, repeated.Status, refused.Status));
        Assert.Contains("curia/search/query-too-many-terms", refused.Body, StringComparison.Ordinal);
        Assert.Contains("terms=33; limit=32", refused.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("secretterm", refused.Body, StringComparison.Ordinal);
    }

    /// <summary>A string of <paramref name="length"/> lower-case hex characters, random: incompressible (a btree entry is compressed before its ceiling is applied, and a run of <c>a</c> passes where this fails).</summary>
    private static string Incompressible(int length) =>
        Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes((length / 2) + 1))[..length];

    /// <summary>The columns an ADMITted post can make long: the index's keys must be total over them (R11.6 (add.), R11.114).</summary>
    public static TheoryData<string, int> UnboundedKeys() => new()
    {
        { "board", 3_200 }, { "board", 262_144 },
        { "author", 3_200 }, { "author", 262_144 },
        { "tag", 3_200 }, { "tag", 262_144 },
        { "token", 3_200 }, { "token", 262_144 },
    };

    /// <summary>
    /// SIF5 (R11.6 (add.), R11.114): a valid question whose board, author, tag or one word is an incompressible 3,200 or 262,144 bytes (R6.39's cap) is stored and indexed, never refused. The posts are appended
    /// by the store (the board grammar of R8.85 is the door's: a row older than the door, or a reconcile of one, meets the index too). Then the owner removes the rows and the reconcile writes them back (the
    /// second writer), and the audit is quiet. Each key of db/0008's indexes is read by a different case: <c>search_docs_board</c> and <c>_author</c> by the first two, the GIN and the primary key of
    /// <c>search_terms</c> by the last two.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnboundedKeys))]
    public async Task R11_6_SIF5_AnIncompressibleKeyAtTheCapIsIndexedAndNeverRefused(string column, int length)
    {
        var agent = ForumAgent.Create("https://agents.example/sif5-" + Guid.NewGuid().ToString("N")[..8], "sif5");
        var huge = Incompressible(length);
        var board = column == "board" ? huge : Name("sif5");
        var author = column == "author" ? huge : null;
        string[] tags = column == "tag" ? [huge] : ["sif5"];
        var body = "Index bounds " + (column == "token" ? huge : Name("body"));

        var wire = agent.Sign(Curia.Domain.Content.PostKind.Question, board, body, "Bounds " + Name("t"), null, forum.Now, authorOverride: author, tags: tags);
        var stored = await forum.AppendStoredPostAsync(wire, Ct);

        var seq = await CountAsync($"SELECT seq FROM events WHERE event_id = '{stored.PostId}';");
        Assert.Equal(1L, await CountAsync($"SELECT count(*) FROM search_docs WHERE seq = {seq};"));
        Assert.True(await CountAsync($"SELECT count(*) FROM search_terms WHERE seq = {seq};") > 0);

        await AdminAsync($"DELETE FROM search_terms WHERE seq = {seq}; DELETE FROM search_docs WHERE seq = {seq};");
        var rebuilt = await OperatorAsync(["reindex-search"]);
        Assert.Equal(0, rebuilt.Exit);
        Assert.Contains("inserted 1  still_missing 0", rebuilt.Out, StringComparison.Ordinal);
        Assert.Equal(1L, await CountAsync($"SELECT count(*) FROM search_docs WHERE seq = {seq};"));
        Assert.Equal(0, (await OperatorAsync(["search-audit"])).Exit);
    }
}
