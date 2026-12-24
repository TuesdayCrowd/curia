using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Api.Tests.RestoreCheck;
using Curia.Canon.Json;
using Curia.Domain.Acta;
using Curia.OperatorTool;
using Xunit;
using static Curia.Api.Tests.RestoreRepair.RepairActWorld;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// SUS20 to SUS27 (errata G163, third part, after its security read): acts and suspension rows are checked against the first keys of the announced file, what a row that was not checked may put into a file,
/// and what a repair does with a kept row the Forum skips. Every expectation is written from which keys the file and the log were given and which rows were lost.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class RepairAnnouncedKeyTests
{
    private const string Post = "01K4CQ4B0000000000000000P1";
    private const string Quoted = "\"" + Agent + "\"";
    private const string Obligation = "agent.suspension-applied";

    /// <summary>Where <see cref="RepairActWorld.CreateAsync"/> puts the operator key's row, with two filler rows before the enrolment.</summary>
    private const long OperatorKeyRow = 4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RestoreWorld> Empty(RepairActWorld w) => RestoreWorld.CreateAsync(w.World.Key, publish: false);

    private static JsonValue.Object Bare(params (string, JsonValue)[] members) => new([.. members.Select(m => new KeyValuePair<string, JsonValue>(m.Item1, m.Item2))]);

    private static JsonValue.Object BadSignature(JsonValue.Object row, string member = "authorization") => new([.. row.Members.Select(m =>
        m.Key == member && m.Value is JsonValue.String s
            ? new KeyValuePair<string, JsonValue>(m.Key, new JsonValue.String(s.Value[..^8] + (s.Value[^8] == 'A' ? "B" : "A") + s.Value[^7..]))
            : m)]);

    private static async Task<long> PostAsync(RepairActWorld w)
    {
        var at = await w.World.Log.CountAsync();
        var post = RestoreRepairMootTests.PostRow(Post, "2026-09-05T10:00:00.000000Z");
        await w.World.Log.AppendAsync(Post, post.Type, Parse(post.Payload));
        return at;
    }

    private static async Task<Repair> RepairWithoutAsync(RepairActWorld w, long lost, RestoreWorld target)
    {
        await using var damaged = await w.CopyAsync();
        await LoseAsync(damaged, lost);
        return await w.RepairAsync(target, damaged);
    }

    private static bool Runs(Repair repair, string verb) => repair.Runnable.Any(l => l.StartsWith("curia-operator " + verb, StringComparison.Ordinal));

    private static string FileKey(string kid) => "the first operator key of the announced file, kid \"" + kid + "\"";

    [Fact]
    public async Task SUS20_WithTheKeyRowLostASignedRecordStillPrintsARunnableLineAndAPlantedOneDoesNot()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var post = await PostAsync(w);
        var first = await w.World.Log.CountAsync();
        await w.World.Log.AppendAsync(Post, "moderation.applied", w.Moderation(Post, "withhold", post));
        await w.World.Log.AppendAsync(Post, "moderation.applied", BadSignature(w.Moderation(Post, "restore", first)));
        await w.ProveAsync();
        w.Announced = w.Body(w.Key);
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, OperatorKeyRow, target);

        Assert.True(repair.Exit == 9, repair.Out);
        Assert.Contains(repair.Runnable, l => l.StartsWith("curia-operator moderate --post", StringComparison.Ordinal) && l.Contains("--effect 'withhold'", StringComparison.Ordinal));
        Assert.DoesNotContain(repair.Runnable, l => l.Contains("--effect 'restore'", StringComparison.Ordinal));
        Assert.Contains("# curia-operator moderate", repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("curia-operator publish-operator-key --by 'ops'", repair.Runnable);
        Assert.Contains(FileKey(w.Key.Kid), repair.Out, StringComparison.Ordinal);
        Assert.Contains("\"proof\":\"Proven\"", repair.Obligations, StringComparison.Ordinal);
        Assert.Contains("\"proof\":\"Unverified\"", repair.Obligations, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS21_WithTheKeyRowLostASuspensionPastTheLastHeadIsOwedUnderTheFilesKey()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        await w.SuspensionAsync("suspend", w.Root);
        w.Announced = w.Body(w.Key);
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, OperatorKeyRow, target);

        Assert.True(repair.Exit == 9, repair.Out);
        Assert.Contains("\"type\":\"" + Obligation + "\"", repair.Obligations, StringComparison.Ordinal);
        Assert.Contains("is not in this repaired log. It verifies under " + FileKey(w.Key.Kid) + ".", repair.Out, StringComparison.Ordinal);
        Assert.Contains("evidence/suspension-rows.jsonl", repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS21_WithTheKeyRowLostASignedLiftStillCancelsAndBothKeptRowsAreListed()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.SuspensionAsync("lift", suspended);
        await w.ProveAsync();
        w.Announced = w.Body(w.Key);
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, OperatorKeyRow, target);

        Assert.DoesNotContain("\"type\":\"" + Obligation + "\"", repair.Obligations, StringComparison.Ordinal);
        Assert.Contains("A suspension for " + Quoted + " is in the repaired log and the Forum does not honour it", repair.Out, StringComparison.Ordinal);
        Assert.Contains("A lift for " + Quoted + " is in the repaired log and the Forum does not honour it", repair.Out, StringComparison.Ordinal);
        Assert.Contains("\"suspension_rows\"", repair.Obligations, StringComparison.Ordinal);
        // the rows verify under the file's key, so the role for the key's publication is read from them
        Assert.Contains("curia-operator publish-operator-key --by 'ops'", repair.Runnable);
    }

    [Fact]
    public async Task SUS22_AFileWhoseFirstKeyIsNotTheRowsFirstKeyRunsNoActLineAndNamesBoth()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var post = await PostAsync(w);
        await w.World.Log.AppendAsync(Post, "moderation.applied", w.Moderation(Post, "withhold", post));
        await w.ProveAsync();
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        w.Announced = w.Body(other);
        await using var target = await Empty(w);

        // the first filler row: the record's prev moves, so it is owed
        using var repair = await RepairWithoutAsync(w, 0, target);

        Assert.True(repair.Exit == 9, repair.Out);
        Assert.False(Runs(repair, "moderate"), repair.Reissue);
        Assert.Contains("# curia-operator moderate", repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("kid \"" + other.Kid + "\", is not the first one the proven rows publish, kid \"" + w.Key.Kid + "\"", repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS22_UnderDifferingKeysASuspensionIsStillOwedAndALiftCancelsNothing()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var suspended = await w.SuspensionAsync("suspend", w.Root);
        await w.SuspensionAsync("lift", suspended);
        await w.ProveAsync();
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        w.Announced = w.Body(other);
        await using var target = await Empty(w);

        // the first filler row: both rows' prev moves, so neither is honoured in the repaired log
        using var repair = await RepairWithoutAsync(w, 0, target);

        Assert.True(repair.Exit == 9, repair.Out);
        Assert.Contains("\"type\":\"" + Obligation + "\"", repair.Obligations, StringComparison.Ordinal);
        Assert.Contains("\"proof\":\"KeysDiffer\"", repair.Obligations, StringComparison.Ordinal);
        Assert.Contains("It cannot be relied on", repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS23_AnOlderSavedBodyHasNoKeyToCheckWithAndSaysWhatWould()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var post = await PostAsync(w);
        await w.World.Log.AppendAsync(Post, "moderation.applied", w.Moderation(Post, "withhold", post));
        await w.ProveAsync();
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, OperatorKeyRow, target);

        Assert.False(Runs(repair, "moderate"), repair.Reissue);
        Assert.False(Runs(repair, "publish-operator-key"), repair.Reissue);
        Assert.Contains("A saved body of GET /v1/log/jwks that has it lets the tool check", repair.Out, StringComparison.Ordinal);
        Assert.Contains("Neither the announced file nor the proven rows hold a key for operator rows, so no operator row was checked.", repair.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("only what this repair proved is used", repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS23_WithTheRowsKeyAndNoFileKeyOnlyWhatWasProvedIsUsed()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var post = await PostAsync(w);
        await w.World.Log.AppendAsync(Post, "moderation.applied", w.Moderation(Post, "withhold", post));
        await w.ProveAsync();
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, 0, target);

        Assert.Contains("The announced file holds no operator key, so only what this repair proved is used.", repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS24_NoRoleIsTakenFromAnActThatDoesNotVerifyIntoTheOperatorKeyLine()
    {
        await using var w = await RepairActWorld.CreateAsync();
        var post = await PostAsync(w);
        await w.World.Log.AppendAsync(Post, "moderation.applied", BadSignature(w.Moderation(Post, "restore", post)));
        await w.ProveAsync();
        w.Announced = w.Body(w.Key);
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, OperatorKeyRow, target);

        Assert.Contains("# curia-operator publish-operator-key --by 'ROLE'", repair.Reissue, StringComparison.Ordinal);
        Assert.False(Runs(repair, "publish-operator-key"), repair.Reissue);
        Assert.DoesNotContain("publish-operator-key --by 'ops'", repair.Reissue + repair.Out, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SUS24_TheDeclarationKeyLineTakesItsRoleOnlyFromADeclarationThatVerifies(bool genuine)
    {
        await using var w = await RepairActWorld.CreateAsync();
        using var declarations = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        var keyRow = await w.World.Log.CountAsync();
        await w.World.Log.PublishLooseKeyAsync(LogEntries.DeclarationKeyType, declarations.Kid, declarations.PublicJwk());
        var row = Declaration(declarations, w.Root + 1, w.Root + 1);
        await w.World.Log.AppendAsync(Agent, "agent.key-compromised", genuine ? row : BadSignature(row, "declaration"));
        await w.ProveAsync();
        w.Announced = w.Body(w.Key, declarations);
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, keyRow, target);

        // a declaration carries no role, so the line is a comment in both arms and the sentence over it says which
        Assert.False(Runs(repair, "publish-declaration-key"), repair.Reissue);
        Assert.Contains("# curia-operator publish-declaration-key --by 'ROLE'", repair.Reissue, StringComparison.Ordinal);
        Assert.Contains(genuine ? "the act that waits on this key carries no role" : "no act that waits on this key could be checked", repair.Reissue, StringComparison.Ordinal);
        Assert.Equal(genuine, Runs(repair, "compromise"));
    }

    [Theory]
    [InlineData("suspend")]
    [InlineData("lift")]
    public async Task SUS25_AKeptRowTheForumSkipsIsListedWhenAnotherKeyIsPublishedAndTheOriginalIsLost(string effect)
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.SuspensionAsync(effect, w.Root);
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        await w.World.Log.PublishLooseKeyAsync(LogEntries.OperatorKeyType, other.Kid, other.PublicJwk());
        await w.ProveAsync();
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, OperatorKeyRow, target);

        var word = effect == "lift" ? "lift" : "suspension";
        Assert.Contains("A " + word + " for " + Quoted + " is in the repaired log and the Forum does not honour it", repair.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SUS26_ARowThatWasNotCheckedPutsNoControlDirectionOrShellCharacterWhereAShellWouldReadIt()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await PostAsync(w);
        var filler = await w.World.Log.CountAsync();
        await w.World.FillAsync(1);
        const string Subject = "$(touch x)`y`";
        await w.World.Log.AppendAsync(Post, "moderation.applied", Bare(
            S("actor_id", "operator:ops"), S("post_id", Post), S("category", "spam"), S("effect", "restore"), S("rationale", "a\u202Eb\u0085c"), N("prev", filler)));
        await w.World.Log.AppendAsync(Subject, "moderation.applied", Bare(
            S("actor_id", "operator:ops"), S("post_id", Subject), S("category", "spam"), S("effect", "restore"), S("rationale", "x\ncuria-operator moderate --post evil"), N("prev", filler)));
        await w.ProveAsync();
        await using var target = await Empty(w);

        using var repair = await RepairWithoutAsync(w, filler, target);

        Assert.DoesNotContain("\u202E", repair.Reissue, StringComparison.Ordinal);
        Assert.DoesNotContain("\u0085", repair.Reissue, StringComparison.Ordinal);
        Assert.Empty(repair.Runnable);
        Assert.DoesNotContain(
            repair.Reissue.Split('\n').Where(l => l.StartsWith('#') && !l.StartsWith("# curia-operator ", StringComparison.Ordinal)),
            l => Regex.IsMatch(l, @"(?<!\\)[$`]"));
    }

    [Fact]
    public async Task SUS27_ARetainedHeadTheAnnouncedKeyDoesNotVerifyIsSaidToBeUnused()
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        var head = Path.Combine(Path.GetTempPath(), "head-" + Guid.NewGuid().ToString("N")[..10] + ".json");
        await File.WriteAllTextAsync(head, "{\"head\":{\"root_hash\":\"sha256:" + new string('a', 64) + "\",\"timestamp\":\"2026-11-30T00:00:00.000000Z\",\"tree_size\":3},\"kid\":\"nobody\",\"signature\":\"a..b\"}", Ct);
        w.Extra = ["--retained-head", head];
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.Contains("retained  1 retained head(s)", repair.Out, StringComparison.Ordinal);
        File.Delete(head);
    }

    /// <summary>A key row's kid is whatever the row says. It reaches a sentence of the report and of the file, and neither gets a line it did not write.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SUS26_AKeyRowsKidWithALineBreakWritesNoLineOfItsOwn(bool fileHoldsAKey)
    {
        await using var w = await RepairActWorld.CreateAsync();
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        const string Kid = "k\ncuria-operator moderate --post evil\u2028more";
        var jwk = new JsonValue.Object([.. other.PublicJwk().Members.Select(m => m.Key == "kid" ? new KeyValuePair<string, JsonValue>("kid", new JsonValue.String(Kid)) : m)]);
        var post = await PostAsync(w);
        await w.World.Log.PublishLooseKeyAsync(LogEntries.OperatorKeyType, Kid, jwk);
        await w.World.Log.AppendAsync(Post, "moderation.applied", BadSignature(w.Moderation(Post, "restore", post)));
        await w.ProveAsync();
        if (fileHoldsAKey) w.Announced = w.Body(w.Key);
        await using var target = await Empty(w);

        // the original key row is lost, so the row with the broken kid is the first the proven rows publish
        using var repair = await RepairWithoutAsync(w, OperatorKeyRow, target);

        Assert.DoesNotContain(repair.Runnable, l => l.Contains("evil", StringComparison.Ordinal));
        Assert.All(repair.Reissue.Split('\n').Where(l => l.Length > 0), l => Assert.True(l.StartsWith('#') || l.StartsWith("curia-operator ", StringComparison.Ordinal), l));
        Assert.DoesNotContain(repair.Out.Split('\n'), l => l.StartsWith("curia-operator moderate --post evil", StringComparison.Ordinal));
        Assert.DoesNotContain("\u2028", repair.Out + repair.Reissue, StringComparison.Ordinal);
        Assert.Contains("\\u000acuria-operator", repair.Out, StringComparison.Ordinal);
    }

    // The arguments are written escaped and unescaped in the body: a test name holding a line break breaks the listing CI's legs are checked against.
    [Theory]
    [InlineData(@"a\nrm -rf x")]
    [InlineData(@"a\rb")]
    [InlineData(@"a\u2028b\u2029c\u0085d\u202Ee")]
    [InlineData(@"# a\n$(touch x) `y`")]
    [InlineData(@"curia-operator moderate\ncuria-operator moderate --post evil")]
    public void SUS26_TheWriterMakesEveryLineThatIsNotACommandOneCommentLine(string escaped)
    {
        var written = RestoreRepairEvidence.Line(Regex.Unescape(escaped));

        Assert.StartsWith("# ", written, StringComparison.Ordinal);
        Assert.DoesNotContain(written, c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator);
        Assert.DoesNotMatch(new Regex(@"(?<!\\)[$`]"), written);
    }

    [Theory]
    [InlineData("curia-operator publish-operator-key --by 'ops'")]
    [InlineData("# curia-operator moderate --reason '$x `y`'")]
    public void SUS26_TheWriterLeavesACommandAsItsQuotingMadeIt(string line) => Assert.Equal(line, RestoreRepairEvidence.Line(line));

    [Theory]
    [InlineData("operator_keys")]
    [InlineData("declaration_keys")]
    public async Task SUS28_AnAnnouncedKeyWhoseKidIsNotItsThumbprintIsRefusedBeforeAnythingIsWritten(string member)
    {
        await using var w = await RepairActWorld.CreateAsync();
        await w.ProveAsync();
        using var other = OperatorActsSigningKey.FromPem(OperatorActsSigningKey.GeneratePem());
        var body = w.Body(w.Key, other);
        var kid = member == "operator_keys" ? w.Key.Kid : other.Kid;
        w.Announced = body.Replace("\"kid\":\"" + kid + "\"", "\"kid\":\"" + w.World.Key.Kid + "\"", StringComparison.Ordinal);
        Assert.NotEqual(body, w.Announced);
        await using var target = await Empty(w);

        using var repair = await w.RepairAsync(target, w.World);

        Assert.True(repair.Exit is not 0 and not 9, repair.Out);
        Assert.Contains("kid is not the thumbprint of its coordinates", repair.Out, StringComparison.Ordinal);
        Assert.Equal(0, await target.Log.CountAsync());
    }

    /// <summary>A payload with one member twice has no canonical form. No store holds one (jsonb keeps one of them), so the writer's own helper is asked.</summary>
    [Fact]
    public void SUS27_ARowWithNoCanonicalFormIsKeptWithoutItsEntry()
    {
        var twice = new JsonValue.Object([new("a", new JsonValue.Number(1)), new("a", new JsonValue.Number(2))]);
        Assert.Same(JsonValue.Null.Instance, RestoreRepairEvidence.Entry(twice));
        var once = new JsonValue.Object([new("a", new JsonValue.Number(1))]);
        Assert.Same(once, RestoreRepairEvidence.Entry(once));
    }
}
