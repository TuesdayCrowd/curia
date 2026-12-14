using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.OperatorTool;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// Errata G126 (R12.25, R6.79, D135): <c>restore-obligations</c> says who owes each open obligation and exits 9, not 7, when only agents owe; <c>lifecycle-audit --obligations</c> says which skipped rows a repair's own
/// record explains. Real databases, the verbs as the operator runs them. Every expectation is written from what a person reads: which rows are skipped, which obligations are open and who can sign them. A skipped
/// <c>act-broken-link</c> row is built the way a restore leaves one: a copy of an honoured attestation appended again (its <c>prev</c> is then stale), which stands for the old act the re-issue replaced.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RepairedForumReadsCleanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Owner = "owner:rfc";
    private const string LostAgent = "urn:curia:agent:lost-rfc";

    private sealed record World(ForumFixture Forum, ForumAgent Agent);

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The forum is the caller's: it is returned inside the world and disposed by the test that asked for it.")]
    private static async Task<World> AttestedAsync()
    {
        var forum = await VerifiedStopSupport.NewAsync();
        var agent = await VerifiedStopSupport.EnrolAsync(forum, "rfc", Ct);
        var run = await VerifiedStopSupport.OperatorAsync(forum, Ct, ["attest-owner", "--agent", agent.AgentId, "--owner", Owner, "--by", "ops", "--reason", "rfc"]);
        Assert.True(run.Exit == 0, run.Out + run.Err);
        return new World(forum, agent);
    }

    /// <summary>The attestation row appended again as it stands: honoured once, and now stale, so the fold skips it <c>act-broken-link</c>.</summary>
    private static Task CopyAttestationAsync(ForumFixture forum) => CopyAttestationAsync(forum, forum);

    private static async Task CopyAttestationAsync(ForumFixture from, ForumFixture into)
    {
        await using var connection = new NpgsqlConnection(from.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("SELECT aggregate_id, payload::text FROM events WHERE event_type = 'agent.owner-attested' ORDER BY seq DESC LIMIT 1", connection);
        await using var reader = await read.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        var (aggregate, payload) = (reader.GetString(0), reader.GetString(1));
        await reader.CloseAsync();
        await VerifiedStopSupport.InsertRowAsync(into, "agent.owner-attested", aggregate, payload, Ct);
    }

    private static string Ob(int ordinal, string type, string subject, string why, string decision = "{}", int? after = null, bool moot = false, string extra = "") =>
        $"{{\"ordinal\":{ordinal.ToString(CultureInfo.InvariantCulture)},\"type\":\"{type}\",\"subject\":\"{subject}\",\"why\":\"{why}\",\"old\":null,\"new\":null,\"decision\":{decision},"
        + $"\"after\":{(after is null ? "null" : after.Value.ToString(CultureInfo.InvariantCulture))},\"moot\":{(moot ? "true" : "false")},\"signer\":\"x\"{extra}}}";

    private static string Attest(int ordinal, string subject, string owner = Owner, int? after = null) =>
        Ob(ordinal, "agent.owner-attested", subject, "ActNotInForce", $"{{\"owner_id\":\"{owner}\",\"owner_verified\":\"true\"}}", after);

    private static string Orphan(int ordinal, string subject = LostAgent) => Ob(ordinal, "agent.enrolled", subject, "KeptNotHonoured", "{\"new_identifier\":\"true\"}");

    private static string FileText(long roots, params string[] obligations) =>
        $"{{\"version\":1,\"honoured_roots_at_repair\":{roots.ToString(CultureInfo.InvariantCulture)},\"obligations\":[{string.Join(",", obligations)}]}}";

    private static async Task<string> WriteAsync(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), "rfc-" + Guid.NewGuid().ToString("N")[..10] + ".json");
        await File.WriteAllTextAsync(path, text, Ct);
        return path;
    }

    private sealed record Out(int Exit, string Text);

    private static async Task<Out> ObligationsAsync(ForumFixture forum, string text)
    {
        var path = await WriteAsync(text);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreObligationsVerb.RunAsync(["--obligations", path, "--source-var", "T"], n => n == "T" ? forum.ConnectionString : null, TimeProvider.System, stdout, stderr, Ct);
        return new Out(exit, stdout.ToString() + stderr.ToString());
    }

    private static async Task<Out> AuditAsync(ForumFixture forum, params string[] files)
    {
        var args = new List<string> { "lifecycle-audit" };
        foreach (var f in files) { args.Add("--obligations"); args.Add(await WriteAsync(f)); }
        var run = await VerifiedStopSupport.OperatorAsync(forum, Ct, [.. args]);
        return new Out(run.Exit, run.Out + run.Err);
    }

    private static async Task InsertOrphanRowAsync(ForumFixture forum, string type = "agent.key-bound", string aggregate = LostAgent) =>
        await VerifiedStopSupport.InsertRowAsync(forum, type, aggregate, "{\"agent_id\":\"" + aggregate + "\",\"kid\":\"lost-kid\",\"prev\":0}", Ct);

    private static string Line(string text, string prefix) => text.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal)) ?? "(no such line in: " + text.Trim() + ")";

    // ---- restore-obligations: who owes, and the exit

    [Fact]
    public async Task SRC1_AnOpenObligationOwedByTheOperatorKeepsExitSevenAndAnAgentOwedOneIsNamedAsSuch()
    {
        await using var w = (await AttestedAsync()).Forum;
        var run = await ObligationsAsync(w, FileText(99, Attest(1, "urn:curia:agent:nobody"), Orphan(2)));

        Assert.Equal(7, run.Exit);
        Assert.Contains($"obligation 2  open  agent.enrolled  subject \"{LostAgent}\"", run.Text, StringComparison.Ordinal);
        Assert.Contains("owed by an agent", Line(run.Text, "obligation 2"), StringComparison.Ordinal);
        Assert.DoesNotContain("owed by an agent", Line(run.Text, "obligation 1"), StringComparison.Ordinal);
        Assert.Contains("open operator 1  open agent 1", run.Text, StringComparison.Ordinal);
        Assert.Contains("do not announce this Forum", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC2_WhenOnlyAnAgentOwesTheExitIsNineAndNothingSaysDoNotAnnounce()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var run = await ObligationsAsync(forum, FileText(99, Attest(1, w.Agent.AgentId), Orphan(2)));

        Assert.Equal(9, run.Exit);
        Assert.Contains("obligation 1  done", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("do not announce this Forum", run.Text, StringComparison.Ordinal);
        Assert.Contains("the operator owes nothing more; 1 obligation(s) owed by an agent stay open", run.Text, StringComparison.Ordinal);
        Assert.Contains(LostAgent, run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC3_AnUnclassifiedTypeAndAKeyPublicationKeptNotHonouredAreTheOperatorsAndBlock()
    {
        await using var forum = (await AttestedAsync()).Forum;
        var unknown = await ObligationsAsync(forum, FileText(99, Ob(1, "frob.unknown", "x", "ActNotInForce")));
        var publication = await ObligationsAsync(forum, FileText(99, Ob(1, "log.operator-key", "kid-x", "KeptNotHonoured", "{\"kid\":\"kid-x\"}")));

        Assert.Equal((7, 7), (unknown.Exit, publication.Exit));
        Assert.Contains("open operator 1  open agent 0", unknown.Text, StringComparison.Ordinal);
        Assert.Contains("open operator 1  open agent 0", publication.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC4_AllDoneIsExitZeroWithTheCountsAddedAndNoWarning()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var run = await ObligationsAsync(forum, FileText(99, Attest(1, w.Agent.AgentId)));

        Assert.Equal(0, run.Exit);
        Assert.Contains("restore-obligations  open 0  done 1  open operator 0  open agent 0", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("do not announce", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("owed by an agent", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC5_AnOperatorActWaitingOnAnOpenAgentObligationCountsWithTheAgentAndIsTheOperatorsOnceTheAgentHasActed()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        var waiting = await ObligationsAsync(forum, FileText(99, Orphan(1), Attest(2, "urn:curia:agent:nobody", after: 1)));
        var released = await ObligationsAsync(forum, FileText(0, Orphan(1), Attest(2, "urn:curia:agent:nobody", after: 1)));

        Assert.Equal(9, waiting.Exit);
        Assert.Contains("waits on obligation 1, owed by an agent", Line(waiting.Text, "obligation 2"), StringComparison.Ordinal);
        Assert.Contains("open operator 0  open agent 2", waiting.Text, StringComparison.Ordinal);
        Assert.Equal(7, released.Exit);
        Assert.Contains("obligation 1  done", released.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("owed by an agent", Line(released.Text, "obligation 2"), StringComparison.Ordinal);

        // an act waiting on an open obligation the OPERATOR owes is the operator's too: the wait is only ever on an agent's
        var behindTheOperator = await ObligationsAsync(forum, FileText(99, Attest(1, "urn:curia:agent:nobody"), Attest(2, "urn:curia:agent:nobody-either", after: 1)));
        Assert.Equal(7, behindTheOperator.Exit);
        Assert.Contains("open operator 2  open agent 0", behindTheOperator.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC7_AnAbandonedMemberOnAnAgentOwedObligationChangesNothing()
    {
        await using var forum = (await AttestedAsync()).Forum;
        var plain = await ObligationsAsync(forum, FileText(99, Orphan(1)));
        var abandoned = await ObligationsAsync(forum, FileText(99, Ob(1, "agent.enrolled", LostAgent, "KeptNotHonoured", "{\"new_identifier\":\"true\",\"abandoned\":\"true\"}", extra: ",\"abandoned\":true")));

        Assert.Equal((9, 9), (plain.Exit, abandoned.Exit));
        Assert.Contains("open operator 0  open agent 1", abandoned.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SRC8_AnOpenDeclarationOfCompromiseBlocksAtSevenAndSaysTheGuardIsWhyTheVerbIsRefused()
    {
        await using var forum = (await AttestedAsync()).Forum;
        var run = await ObligationsAsync(forum, FileText(99, Ob(1, "agent.key-compromised", "urn:curia:agent:x", "NamesAChangedIndex", "{\"kid\":\"k\"}")));

        Assert.Equal(7, run.Exit);
        Assert.Contains("the verb is refused while the lifecycle guard is on (the owner lifts it); a key the owner declared compromised reads as in force until it is re-issued", run.Text, StringComparison.Ordinal);
        Assert.Contains("open operator 1  open agent 0", run.Text, StringComparison.Ordinal);
    }

    // ---- lifecycle-audit --obligations

    [Fact]
    public async Task SSU1_ASkippedActThatADoneObligationReissuedIsSupersededAndTheAuditExitsZeroOnlyWithTheFile()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        await CopyAttestationAsync(forum);

        var without = await AuditAsync(forum);
        var with = await AuditAsync(forum, FileText(5, Attest(1, w.Agent.AgentId)));

        Assert.Equal(7, without.Exit);
        Assert.Matches(@"^honoured \d+  skipped 1\nskipped  log_index=\d+  type=agent\.owner-attested  aggregate=""" + Regex_Escape(w.Agent.AgentId) + @"""  predicate=act-broken-link\n", without.Text);
        Assert.Equal(0, with.Exit);
        Assert.Matches(@"^honoured \d+  skipped 0  superseded 1  orphaned 0\n", with.Text);
        Assert.Contains("superseded  log_index=", with.Text, StringComparison.Ordinal);
        Assert.Contains("  by obligation 1", with.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("skipped  log_index", with.Text, StringComparison.Ordinal);
    }

    private static string Regex_Escape(string s) => System.Text.RegularExpressions.Regex.Escape(s);

    [Fact]
    public async Task SSU2_ARowOfAnotherPredicateIsNeverSupersededEvenForADoneObligationOfItsSubject()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        await VerifiedStopSupport.InsertRowAsync(forum, "agent.key-retired", w.Agent.AgentId, VerifiedStopSupport.ForgedRetirement(w.Agent.AgentId, w.Agent.Kid, prev: 99), Ct);

        var run = await AuditAsync(forum, FileText(5, Attest(1, w.Agent.AgentId)));

        Assert.Equal(7, run.Exit);
        Assert.Matches(@"^honoured \d+  skipped 1  superseded 0  orphaned 0\n", run.Text);
    }

    [Fact]
    public async Task SSU3_OneDoneObligationExplainsOneRowAndAnExtraCopyStaysAFinding()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        await CopyAttestationAsync(forum);
        await CopyAttestationAsync(forum);

        var run = await AuditAsync(forum, FileText(5, Attest(1, w.Agent.AgentId)));

        Assert.Equal(7, run.Exit);
        Assert.Matches(@"^honoured \d+  skipped 1  superseded 1  orphaned 0\n", run.Text);
    }

    [Fact]
    public async Task SSU4_AnObligationThatIsNotDoneSupersedesNothingAndOneThatIsDoesDecidedByContent()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        await CopyAttestationAsync(forum);

        var open = await AuditAsync(forum, FileText(5, Attest(1, w.Agent.AgentId, owner: "owner:someone-else")));
        var done = await AuditAsync(forum, FileText(5, Attest(1, w.Agent.AgentId)));

        Assert.Equal((7, 0), (open.Exit, done.Exit));
        Assert.Matches(@"^honoured \d+  skipped 1  superseded 0  orphaned 0\n", open.Text);
    }

    [Fact]
    public async Task SSU5_ASkippedRowNoObligationNamesStaysSkipped()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        await CopyAttestationAsync(forum);

        var run = await AuditAsync(forum, FileText(5, Attest(1, "urn:curia:agent:elsewhere")));

        Assert.Equal(7, run.Exit);
        Assert.Matches(@"^honoured \d+  skipped 1  superseded 0  orphaned 0\n", run.Text);
    }

    [Fact]
    public async Task SSU8_EveryRepairsFileIsReadAndTheLaterOneAloneNamesNothing()
    {
        var w = await AttestedAsync();
        await using var forum = w.Forum;
        await CopyAttestationAsync(forum);
        var first = FileText(5, Attest(1, w.Agent.AgentId));
        var second = FileText(5);

        var both = await AuditAsync(forum, first, second);
        var lastOnly = await AuditAsync(forum, second);

        Assert.Equal((0, 7), (both.Exit, lastOnly.Exit));
        Assert.Matches(@"^honoured \d+  skipped 0  superseded 1  orphaned 0\n", both.Text);
    }

    [Fact]
    public async Task SOR1_ARowOfALostEnrolmentIsOrphanedWhileTheObligationIsOpenAndAgainOnceTheAgentHasEnrolled()
    {
        await using var forum = (await AttestedAsync()).Forum;
        await InsertOrphanRowAsync(forum);

        var open = await AuditAsync(forum, FileText(99, Orphan(1)));
        var done = await AuditAsync(forum, FileText(0, Orphan(1)));

        Assert.Equal((0, 0), (open.Exit, done.Exit));
        Assert.Matches(@"^honoured \d+  skipped 0  superseded 0  orphaned 1\n", open.Text);
        Assert.Matches(@"^honoured \d+  skipped 0  superseded 0  orphaned 1\n", done.Text);
        Assert.Contains($"orphaned  log_index=", open.Text, StringComparison.Ordinal);
        Assert.Contains($"aggregate=\"{LostAgent}\"  by obligation 1", open.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SOR2_ASecondRowOfTheSubjectAndARowOfAnotherTypeStayFindings()
    {
        await using var forum = (await AttestedAsync()).Forum;
        await InsertOrphanRowAsync(forum);
        await InsertOrphanRowAsync(forum);

        var two = await AuditAsync(forum, FileText(99, Orphan(1)));
        await InsertOrphanRowAsync(forum, "agent.owner-attested");
        var other = await AuditAsync(forum, FileText(99, Orphan(1)));

        Assert.Equal((7, 7), (two.Exit, other.Exit));
        Assert.Matches(@"^honoured \d+  skipped 1  superseded 0  orphaned 1\n", two.Text);
    }

    [Fact]
    public async Task SOR4_WithoutTheFlagTheOrphanIsASkippedRowAsItAlwaysWas()
    {
        await using var forum = (await AttestedAsync()).Forum;
        await InsertOrphanRowAsync(forum);

        var run = await AuditAsync(forum);

        Assert.Equal(7, run.Exit);
        Assert.Matches(@"^honoured \d+  skipped 1\nskipped  log_index=\d+  type=agent\.key-bound  aggregate=""" + Regex_Escape(LostAgent) + @"""  predicate=broken-link\n", run.Text);
    }

    // ---- act-key-unpublished: the row's own signing kid must be the key the re-issue waits on (errata G126, amendment 3)

    private static async Task<string> OperatorKeyKidAsync(ForumFixture forum)
    {
        await using var connection = new NpgsqlConnection(forum.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var read = new NpgsqlCommand("SELECT payload->>'kid' FROM events WHERE event_type = 'log.operator-key' ORDER BY seq LIMIT 1", connection);
        return (string)(await read.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>
    /// The same agent enrolled in two forums: an attestation signed in the second is copied into the first before its operator key exists there, so the first skips it <c>act-key-unpublished</c> under a kid it never publishes;
    /// then the first attests for real, which publishes its own key. Returns the first forum, the agent, its own key's kid and the kid the planted row names.
    /// </summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The forums are returned to the test, which disposes them.")]
    private static async Task<(ForumFixture Forum, ForumAgent Agent, string OwnKid, string RowKid)> PlantedUnpublishedAsync()
    {
        var other = await VerifiedStopSupport.NewAsync();
        var forum = await VerifiedStopSupport.NewAsync();
        var agent = ForumAgent.Create($"https://agents.example/rfc-{Guid.NewGuid():N}"[..48], "rfc-" + Guid.NewGuid().ToString("N")[..8]);
        using (var first = await agent.EnrollAsync(other.Client, Ct)) Assert.Equal(System.Net.HttpStatusCode.Created, first.StatusCode);
        using (var second = await agent.EnrollAsync(forum.Client, Ct)) Assert.Equal(System.Net.HttpStatusCode.Created, second.StatusCode);
        var signed = await VerifiedStopSupport.OperatorAsync(other, Ct, ["attest-owner", "--agent", agent.AgentId, "--owner", Owner, "--by", "ops", "--reason", "rfc"]);
        Assert.True(signed.Exit == 0, signed.Out + signed.Err);
        var rowKid = await OperatorKeyKidAsync(other);
        await CopyAttestationAsync(other, forum);
        var real = await VerifiedStopSupport.OperatorAsync(forum, Ct, ["attest-owner", "--agent", agent.AgentId, "--owner", Owner, "--by", "ops", "--reason", "rfc"]);
        Assert.True(real.Exit == 0, real.Out + real.Err);
        await other.DisposeAsync();
        return (forum, agent, await OperatorKeyKidAsync(forum), rowKid);
    }

    private static string KeyOb(int ordinal, string kid) => Ob(ordinal, "log.operator-key", kid, "ActNotInForce", $"{{\"kid\":\"{kid}\"}}");

    [Fact]
    public async Task SSU10_ARowSignedUnderAKidNoObligationNamesStaysSkippedWhateverKeyTheFileSaysTheReissueWaitsOn()
    {
        var (forum, agent, ownKid, rowKid) = await PlantedUnpublishedAsync();
        await using var _ = forum;
        Assert.NotEqual(ownKid, rowKid);

        var planted = await AuditAsync(forum, FileText(5, KeyOb(1, ownKid), Attest(2, agent.AgentId, after: 1)));

        Assert.Equal(7, planted.Exit);
        Assert.Contains("predicate=act-key-unpublished", planted.Text, StringComparison.Ordinal);
        Assert.Matches(@"^honoured \d+  skipped 1  superseded 0  orphaned 0\n", planted.Text);
    }

    [Fact]
    public async Task SSU11_AKeyPublicationTheLogNeverHoldsExcusesNothing()
    {
        var (forum, agent, _, rowKid) = await PlantedUnpublishedAsync();
        await using var _a = forum;

        var run = await AuditAsync(forum, FileText(5, KeyOb(1, rowKid), Attest(2, agent.AgentId, after: 1)));

        Assert.Equal(7, run.Exit);
        Assert.Matches(@"^honoured \d+  skipped 1  superseded 0  orphaned 0\n", run.Text);
    }
}
