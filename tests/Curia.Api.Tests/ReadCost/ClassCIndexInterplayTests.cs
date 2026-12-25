using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Curia.Domain.Search;
using Curia.Application.Ports;
using Curia.OperatorTool;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.BoardListProbe;

namespace Curia.Api.Tests.ReadCost;

/// <summary>
/// RL11 (errata G87, seventh part, non-property (f); the same one G88 states): the list of boards and the inbox read the index's docs, so a doc that no post's append wrote changes them until <c>search-audit</c> finds it and the owner removes
/// it. A planted doc on a board no post bears lists that board; the audit exits 7 naming it; with it gone the list is as the log's rows say. A probe that planted nothing proves nothing: the board is absent before and after.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Every statement is a constant or built from the fixture's own generated names.")]
[Collection("role-forum")]
public sealed class ClassCIndexInterplayTests(RoleForumFixture forum) : IClassFixture<RoleForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(int Exit, string Out)> AuditAsync()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(["search-audit"], forum.RoleConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct);
        return (exit, stdout.ToString());
    }

    private async Task AdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<int> TotalAsync(string board)
    {
        using var response = await forum.Client.GetAsync("/v1/boards?board=" + Uri.EscapeDataString(board), Ct);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("total").GetInt32();
    }

    [Fact]
    public async Task RL11_AnIndexDocNoAppendWroteChangesTheListUntilTheAuditFindsItAndItIsRemoved()
    {
        var board = Name("rl11");
        await StoreAsync(forum, board, 2, 1, Ct);
        var planted = Name("rl11-planted");
        Assert.Equal((1, 0), (await TotalAsync(board), await TotalAsync(planted)));

        // a doc under the seq of a row that is no post (a row of a type nothing folds): the join to its event row finds an instant, and the index says a post is there
        await using (var admin = new NpgsqlConnection(forum.ConnectionString))
        {
            await admin.OpenAsync(Ct);
            await AdminAsync("INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload) VALUES ('rl11-noise', 'rl11.noise', 'rl11-noise', 'rl11', '{}'::jsonb);");
            await using var seqRead = new NpgsqlCommand("SELECT seq FROM events WHERE event_id = 'rl11-noise';", admin);
            var seq = Convert.ToInt64(await seqRead.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
            await AdminAsync($"INSERT INTO search_docs (seq, index_version, post_id, digest, board, kind, author, tags_folded, terms_truncated) VALUES ({seq}, {SearchIndex.Version}, 'ghost-rl11', 'sha256:ghost-rl11', '{planted}', 'question', 'ghost', '{{}}', false);");
            try
            {
                Assert.Equal(1, await TotalAsync(planted));
                var found = await AuditAsync();
                Assert.Equal(7, found.Exit);
                Assert.Contains($"extra  seq={seq.ToString(CultureInfo.InvariantCulture)}", found.Out, StringComparison.Ordinal);
            }
            finally
            {
                await AdminAsync("DELETE FROM search_docs WHERE post_id = 'ghost-rl11'; DELETE FROM events WHERE event_id = 'rl11-noise';");
            }
        }

        Assert.Equal((1, 0), (await TotalAsync(board), await TotalAsync(planted)));
        Assert.Equal(0, (await AuditAsync()).Exit);
    }
}
