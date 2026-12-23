#pragma warning disable CA1305, CA1707, CA2007
using System.Globalization;
using Curia.OperatorTool;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// G94_AO1 to G94_AO5 (errata G94, R11.126): <c>lifecycle-audit</c> and <c>sign-head --if-grown</c> over the counted standing, run in-process against a Forum's own database, one tamper at a time as the database owner. Each is shown
/// against the control that holds on the tree (a clean store: exit 0 and a head signed) and against the finding it exists for (exit 7, the line named, no head signed under <c>--if-grown</c>, and a head still signed by hand without it).
/// A ledger that merely lags and a key not yet written are shown not to stop a head.
/// </summary>
[Collection("forum")]
public sealed class PostureAuditOperatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ForumFixture Forum, OperatorActsApi Api)> SceneAsync()
    {
        var f = new ForumFixture();
        await f.InitializeAsync();
        var api = new OperatorActsApi(f);
        var q = await api.QuestionAsync("audited", Ct);
        var moderated = await api.OperatorAsync(Ct, "moderate", "--post", q.Id, "--category", "spam", "--effect", "withhold", "--reason", "genuine", "--by", "ops");
        Assert.Equal(0, moderated.Exit);
        return (f, api);
    }

    private static async Task ExecAsync(ForumFixture f, string sql)
    {
        await using var source = new NpgsqlDataSourceBuilder(f.ConnectionString).Build();
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> HeadsAsync(ForumFixture f)
    {
        await using var source = new NpgsqlDataSourceBuilder(f.ConnectionString).Build();
        await using var command = source.CreateCommand("SELECT count(*) FROM events WHERE event_type = 'log.head'");
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
    }

    private static Task<(int Exit, string Out, string Err)> SignAsync(OperatorActsApi api, string pem, bool ifGrown) =>
        api.OperatorWithKeysAsync(ifGrown ? ["sign-head", "--by", "ops", "--if-grown"] : ["sign-head", "--by", "ops"], Ct, logKey: () => pem);

    [Fact]
    public async Task G94_AO1_ACleanStoreAuditsCleanNamesItsMostModeratedAgentAndSignsAHead()
    {
        var (f, api) = await SceneAsync();
        await using var disposeOfTheFixture = f;
        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        Assert.True(audit.Exit == 0 && !audit.Out.Contains("stored-posture", StringComparison.Ordinal) && !audit.Out.Contains("moderated-author", StringComparison.Ordinal), $"exit {audit.Exit}: {audit.Out}{audit.Err}");
        Assert.Matches(@"moderated-posts  max 1  agent=""urn:curia:agent:", audit.Out);
        Assert.DoesNotContain("WARNING", audit.Out, StringComparison.Ordinal);

        var signed = await SignAsync(api, LogSigningKey.GeneratePem(), ifGrown: true);
        Assert.True(signed.Exit == 0 && await HeadsAsync(f) == 1, $"exit {signed.Exit}: {signed.Out}{signed.Err}");
    }

    [Fact]
    public async Task G94_AO2_ALedgerTotalThatIsNotTheLogsStopsTheUnattendedSignerAndNotTheOneByHand()
    {
        var (f, api) = await SceneAsync();
        await using var disposeOfTheFixture = f;
        await ExecAsync(f, "UPDATE agent_posture SET questions_asked = questions_asked + 5");
        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        Assert.True(audit.Exit == 7 && audit.Out.Contains("stored-posture  covered yes", StringComparison.Ordinal) && audit.Out.Contains("field=questions_asked  ledger=6  log=1", StringComparison.Ordinal), $"exit {audit.Exit}: {audit.Out}{audit.Err}");

        var pem = LogSigningKey.GeneratePem();
        var withheld = await SignAsync(api, pem, ifGrown: true);
        Assert.True(withheld.Exit == 6 && withheld.Out.Length == 0 && withheld.Err.Contains("counted standing disagrees", StringComparison.Ordinal) && await HeadsAsync(f) == 0, $"exit {withheld.Exit}: {withheld.Out}{withheld.Err}");

        var byHand = await SignAsync(api, pem, ifGrown: false);
        Assert.True(byHand.Exit == 0 && await HeadsAsync(f) == 1, $"exit {byHand.Exit}: {byHand.Out}{byHand.Err}");
    }

    [Fact]
    public async Task G94_AO3_AModerationKeyThatIsNotTheStreamRootsAuthorStopsTheUnattendedSigner()
    {
        var (f, api) = await SceneAsync();
        await using var disposeOfTheFixture = f;
        await ExecAsync(f, "UPDATE events SET moderated_author_md5 = md5('somebody-else') WHERE event_type = 'moderation.applied'");
        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        Assert.True(audit.Exit == 7 && audit.Out.Contains("moderated-author  mismatched 1", StringComparison.Ordinal) && audit.Out.Contains("moderation-key-mismatch", StringComparison.Ordinal), $"exit {audit.Exit}: {audit.Out}{audit.Err}");

        var withheld = await SignAsync(api, LogSigningKey.GeneratePem(), ifGrown: true);
        Assert.True(withheld.Exit == 6 && withheld.Err.Contains("moderated-author: 1 finding", StringComparison.Ordinal) && await HeadsAsync(f) == 0, $"exit {withheld.Exit}: {withheld.Out}{withheld.Err}");
    }

    [Fact]
    public async Task G94_AO4_AnUnkeyedRecordIsCountedAndStopsNothingUntilTheOwnerKeysIt()
    {
        var (f, api) = await SceneAsync();
        await using var disposeOfTheFixture = f;
        await ExecAsync(f, "UPDATE events SET moderated_author_md5 = NULL WHERE event_type = 'moderation.applied'");
        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        Assert.True(audit.Exit == 0 && audit.Out.Contains("moderated-author  mismatched 0  keyed_rootless 0  unbackfilled 1", StringComparison.Ordinal), $"exit {audit.Exit}: {audit.Out}{audit.Err}");

        var signed = await SignAsync(api, LogSigningKey.GeneratePem(), ifGrown: true);
        Assert.True(signed.Exit == 0 && await HeadsAsync(f) == 1, $"exit {signed.Exit}: {signed.Out}{signed.Err}");

        var keyed = await api.OperatorAsync(Ct, "backfill-leaves");
        var after = await api.OperatorAsync(Ct, "lifecycle-audit");
        Assert.True(keyed.Exit == 0 && keyed.Out.Contains("moderation_keys_filled 1", StringComparison.Ordinal) && !after.Out.Contains("moderated-author", StringComparison.Ordinal), $"{keyed.Out}{keyed.Err} | {after.Out}{after.Err}");
    }

    [Fact]
    public async Task G94_AO5_ALedgerThatLagsTheLogIsSaidAndIsNoFinding()
    {
        var (f, api) = await SceneAsync();
        await using var disposeOfTheFixture = f;
        await ExecAsync(f, "DELETE FROM agent_posture_cursor WHERE seq = (SELECT max(seq) FROM agent_posture_cursor)");
        var audit = await api.OperatorAsync(Ct, "lifecycle-audit");
        Assert.True(audit.Exit == 0 && audit.Out.Contains("stored-posture  covered no", StringComparison.Ordinal) && audit.Out.Contains("backfill-posture", StringComparison.Ordinal), $"exit {audit.Exit}: {audit.Out}{audit.Err}");

        var signed = await SignAsync(api, LogSigningKey.GeneratePem(), ifGrown: true);
        Assert.True(signed.Exit == 0, $"exit {signed.Exit}: {signed.Out}{signed.Err}");

        var backfill = await api.OperatorAsync(Ct, "backfill-posture");
        var after = await api.OperatorAsync(Ct, "lifecycle-audit");
        Assert.True(backfill.Exit == 0 && !after.Out.Contains("stored-posture", StringComparison.Ordinal), $"{backfill.Out}{backfill.Err} | {after.Out}{after.Err}");
    }
}
