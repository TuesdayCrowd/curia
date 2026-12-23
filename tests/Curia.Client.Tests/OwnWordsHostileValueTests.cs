#pragma warning disable CA1416 // the kept-act directory is mode 0700 (R11.79): the probes set Unix modes, as KeptActFiles does

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G153 (R10.144), the hostile-value probes of SPEC 15.6: for each <c>guard-il</c> row of the own-words fence whose guard the fence checks only for presence, a served value
/// outside the guard is put where the Forum (or a file the Forum's words once wrote) puts it, and the page that holds it holds it only as a display literal or not at all; and a control
/// per row, the known values printing as the client's own words, so that a probe that held only the hostile arm could not be green on a page that prints nothing. Each probe is shown
/// red by its own falsification row (FW32 to FW39 for the guard removed, FC7 to FC14 for the guard's call kept and its effect neutralised) before it counts.
///
/// <para><b>Surfaces.</b> A probe drives the one definition that <c>curia</c> and <c>curia-mcp</c> both print (<c>KeysReport.Of</c>, <c>BudgetLines.Of</c>, <c>CitationLines.For</c> over a real
/// client read of a stub Forum, <c>Program.ClampWords</c>, <c>ForumDocuments.ReadBoardPage</c>, <c>ProfileStore.ReadProfile</c>, <c>KeptActs.List</c> and <c>ResendWording.DamagedLine</c>); the
/// refusal pair runs the real <c>curia</c> command against a stub Forum. The tool side is in <c>Curia.Mcp.Tests</c> where a stub can serve the value.</para>
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each stub is a using declaration; the analyzer loses the ownership across the reserved address.")]
[Collection("console")]
public sealed class OwnWordsHostileValueTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 22, 8, 9, 10, TimeSpan.Zero);
    private readonly StubLog _log = new();

    public void Dispose()
    {
        _log.Dispose();
        GC.SuppressFinalize(this);
    }

    private AgentProfile Profile()
    {
        Assert.True(_log.Store.ReadProfile("alice").TryGetValue(out var profile, out var error), error?.Detail);
        return profile!;
    }

    private static string Words(Curia.Domain.Primitives.Error e) => e.Type + "\n" + e.Title + "\n" + e.Detail;

    // ---- 1. ForumJwk::Status -> KeysReport.Of -------------------------------------------------------------------------------------------------------------------------

    private static KeySetDocument KeySetOf(string status) => new(
        [new ForumJwk("OKP", "Ed25519", "EdDSA", "alice-1", "x", null, null, null, LogIndex: 5, Status: status)], null, null, null);

    /// <summary>P-Status (15.3): a status outside the four prints only as a literal; the four print raw. It asserts no exit code, no verdict and not that the value appears.</summary>
    [Fact]
    public void P1_ForumJwkStatusOutsideTheFourIsNeverPrintedRaw()
    {
        var profile = Profile();
        foreach (var (name, value) in OwnWordsHostile.NotOneOf("active"))
            OwnWordsHostile.AssertOnlyAsLiteral(KeysReport.Of(profile, KeySetOf(value), At).Render(), value, $"curia keys, status {name}");
        foreach (var (name, value) in OwnWordsHostile.NotOneOf("retired").Append(OwnWordsHostile.OneMebibyte("active")))
            OwnWordsHostile.AssertOnlyAsLiteral(KeysReport.Of(profile, KeySetOf(value), At).Render(), value, $"curia keys, status {name}");
    }

    [Fact]
    public void P1_Control_TheFourKnownStatusesPrintRaw()
    {
        var profile = Profile();
        foreach (var status in new[] { "active", "retired", "compromised", "unbound" })
            Assert.Contains($"key \"alice-1\" {status}, bound at log index 5", KeysReport.Of(profile, KeySetOf(status), At).Render(), StringComparison.Ordinal);
    }

    // ---- 9. KeysReport::KnownType(served) and KeysReport::KnownPredicate(served) -> KeysReport.Of (the SKIPPED line): the two rows FC5 and FC6 showed the existing probe (LRV27) does not hold ----

    private static KeySetDocument SkippedSet(string type, string predicate) => new(
        [new ForumJwk("OKP", "Ed25519", "EdDSA", "alice-1", "x", null, null, null, LogIndex: 5, Status: "active")], null, null, null,
        Skipped: ImmutableArray.Create(new SkippedRowDocument(9, type, predicate)), SkippedTotal: 1);

    [Fact]
    public void P9_ASkippedRowsTypeOrPredicateOutsideTheKnownIsNeverPrintedRaw()
    {
        var profile = Profile();
        var knownPredicate = SkippedWording.Known.Order(StringComparer.Ordinal).First();
        foreach (var (name, value) in OwnWordsHostile.NotOneOf("agent.key-bound"))
            OwnWordsHostile.AssertOnlyAsLiteral(KeysReport.Of(profile, SkippedSet(value, knownPredicate), At).Render(), value, $"curia keys, skipped row type {name}", mustAppearAsLiteral: true);
        foreach (var (name, value) in OwnWordsHostile.NotOneOf(knownPredicate))
            OwnWordsHostile.AssertOnlyAsLiteral(KeysReport.Of(profile, SkippedSet("agent.key-bound", value), At).Render(), value, $"curia keys, skipped row predicate {name}", mustAppearAsLiteral: true);
    }

    [Fact]
    public void P9_Control_TheKnownTypesAndAKnownPredicatePrintRaw()
    {
        var profile = Profile();
        var predicate = SkippedWording.Known.Order(StringComparer.Ordinal).First();
        foreach (var type in new[] { "agent.key-bound", "agent.key-retired", "agent.key-compromised" })
            Assert.Contains($"row of type {type} at log index 9 ({predicate})", KeysReport.Of(profile, SkippedSet(type, predicate), At).Render(), StringComparison.Ordinal);
    }

    // ---- 2. BudgetEntryStanding::Name -> BudgetLines.Of ---------------------------------------------------------------------------------------------------------------

    private static BudgetStanding BudgetOf(string name) => new(
        "novicius", "normal", "2026-12-22T10:00:00Z", 86400,
        [new BudgetEntryStanding(name, 10, 1, 9, new NextSlot(NextSlotKind.Instant, "2026-12-22T11:00:00Z"))]);

    [Fact]
    public void P2_ABudgetNameOutsideTheThreeIsNeverPrintedRaw()
    {
        foreach (var baseWord in new[] { "posting", "flag" })
            foreach (var (name, value) in OwnWordsHostile.NotOneOf(baseWord).Append(OwnWordsHostile.OneMebibyte(baseWord)))
                OwnWordsHostile.AssertOnlyAsLiteral(BudgetLines.Of(BudgetOf(value)), value, $"curia budget, name {name}", mustAppearAsLiteral: true);
    }

    [Fact]
    public void P2_Control_TheThreeKnownNamesPrintRawInTheirSlotWords()
    {
        foreach (var name in new[] { "posting", "acceptance", "flag" })
            Assert.Contains($"next {name} slot \"2026-12-22T11:00:00Z\"", BudgetLines.Of(BudgetOf(name)), StringComparison.Ordinal);
    }

    // ---- 3. CitationDocument::State -> CitationLines.For, over a real read of a stub Forum --------------------------------------------------------------------------------

    private const string IdMain = "01ZQPI0MAIN0000000000000001";

    private static string Canon(string title) =>
        "{\"author\":\"urn:curia:agent:alice\",\"board\":\"b\",\"body\":\"A body.\",\"code_blocks\":[],\"content_type\":\"agent-authored/untrusted\","
        + "\"created_at\":\"2026-01-01T00:00:00.0000000+00:00\",\"kind\":\"question\",\"nonce\":\"n0\",\"refs\":[],\"tags\":[],\"title\":\"" + title + "\",\"v\":1}";

    private static string Sha(string canonical) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));

    private async Task<string> RecheckLineAsync(string state, bool withMismatchingPost)
    {
        var asked = "sha256:" + new string('a', 64);
        var post = withMismatchingPost ? _log.BatchPostJson(IdMain, Canon("Other"), Sha(Canon("Other"))) : null;
        _log.BatchAnswer = _ => [StubLog.BatchItem(asked, state, null, false, post)];
        var result = await _log.Client().BatchAsync([asked], MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(result.TryGetValue(out var served, out var refusal), refusal?.Summary);
        var report = CitationLines.For([asked], served, At, CitationSurface.Cli);
        Assert.Null(report.Error);
        return Assert.Single(report.Lines).Text.Text;
    }

    [Fact]
    public async Task P3_ACitationStateOutsideTheKnownIsNeverPrintedRaw()
    {
        foreach (var baseWord in new[] { "current", "superseded" })
            foreach (var (name, value) in OwnWordsHostile.NotOneOf(baseWord))
            {
                if (string.IsNullOrWhiteSpace(value)) continue;   // an empty state is a member the reader refuses before any line is made
                foreach (var mismatching in new[] { false, true })
                    OwnWordsHostile.AssertOnlyAsLiteral(await RecheckLineAsync(value, mismatching), value, $"curia recheck, state {name}, mismatching post {mismatching}");
            }
    }

    [Fact]
    public async Task P3_Control_TheTwoKnownStatesPrintAsToday()
    {
        var current = await RecheckLineAsync("current", withMismatchingPost: false);
        Assert.StartsWith("current     ", current, StringComparison.Ordinal);
        var superseded = await RecheckLineAsync("superseded", withMismatchingPost: false);
        Assert.StartsWith("superseded  ", superseded, StringComparison.Ordinal);
        // The mismatch arm names the state the Forum answered, raw, because it is one of the two.
        Assert.Contains("the Forum answered current with a post whose served canonical form hashes to", await RecheckLineAsync("current", withMismatchingPost: true), StringComparison.Ordinal);
        Assert.Contains("the Forum answered superseded with a post whose served canonical form hashes to", await RecheckLineAsync("superseded", withMismatchingPost: true), StringComparison.Ordinal);
    }

    // ---- 4. Program::Level -> Program.ClampWords (the retrieval floor line of `curia search`) ----------------------------------------------------------------------------

    private static RetrievalFloorDocument FloorOf(string level) =>
        new("search", level, "published-default", [], [], null, null, PublishedDefault: level, RequestedMinVerification: level, Clamped: true, RequestedMinVerificationStated: true);

    [Fact]
    public void P4_AVerificationLevelOutsideTheThreeIsNeverPrintedRaw()
    {
        foreach (var baseWord in new[] { "V0", "V2" })
            foreach (var (name, value) in OwnWordsHostile.NotOneOf(baseWord).Append(OwnWordsHostile.OneMebibyte(baseWord)))
                OwnWordsHostile.AssertOnlyAsLiteral(Program.ClampWords(FloorOf(value)).Text, value, $"curia search floor line, level {name}", mustAppearAsLiteral: true);
        foreach (var value in new[] { "V3", "v0", "V0 ", "V0\n" + OwnWordsHostile.Marker + "51" })
            OwnWordsHostile.AssertOnlyAsLiteral(Program.ClampWords(FloorOf(value)).Text, value, $"curia search floor line, level {value}", mustAppearAsLiteral: true);
    }

    [Fact]
    public void P4_Control_TheThreeLevelsPrintRaw()
    {
        foreach (var level in new[] { "V0", "V1", "V2" })
            Assert.Equal($"requested {level} -> served {level} (CLAMPED; published default {level})", Program.ClampWords(FloorOf(level)).Text);
    }

    // ---- 5. LifecycleFinding::Kind -> ProfileStore.ReadProfile (a profile act of a kind the client does not write) --------------------------------------------------------

    private void WriteActs(params (string Kind, long Index)[] acts)
    {
        var path = Path.Combine(_log.Store.DirectoryFor("alice"), "identity.json");
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var array = new JsonArray();
        foreach (var (kind, index) in acts)
            array.Add(new JsonObject { ["kind"] = kind, ["kid"] = "alice-1", ["log_index"] = index, ["in_force"] = true });
        node["lifecycle_acts"] = array;
        File.WriteAllText(path, node.ToJsonString());
    }

    [Fact]
    public void P5_AProfileActOfAnotherKindIsRefusedAndNoByteOfItsKindIsPrinted()
    {
        foreach (var baseWord in new[] { "rotation", "retirement" })
            foreach (var (name, value) in OwnWordsHostile.NotOneOf(baseWord))
            {
                WriteActs((value, 7));
                var read = _log.Store.ReadProfile("alice");
                Assert.False(read.TryGetValue(out _, out var error), $"a profile act of kind {name} was read");
                OwnWordsHostile.AssertOnlyAsLiteral(Words(error!), value, $"profile act kind {name}");
            }
    }

    [Fact]
    public void P5_Control_TheTwoKnownKindsAreRead()
    {
        WriteActs(("rotation", 7), ("retirement", 8));
        Assert.True(_log.Store.ReadProfile("alice").TryGetValue(out var profile, out var error), error?.Detail);
        Assert.Equal(["rotation", "retirement"], profile!.Acts.Select(a => a.Kind).ToArray());
    }

    // ---- 6. BoardListRow::LatestPostAt -> ForumDocuments.ReadBoardPage -------------------------------------------------------------------------------------------------

    private static Curia.Canon.Json.JsonValue ParseJson(string json)
    {
        Assert.True(JsonReader.Parse(Encoding.UTF8.GetBytes(json), ClientJson.Limits).TryGetValue(out var value, out var error), error?.Type);
        return value!;
    }

    private static string BoardsWith(string instantJson) =>
        "{\"boards\":[{\"board\":\"a\",\"posts\":2,\"authors\":1,\"latest_post_at\":" + instantJson + "}],\"total\":1,\"counts_stated\":true,\"corpus_bound\":7}";

    [Fact]
    public void P6_AnInstantThatIsNotAStoredInstantRefusesThePageAndPrintsNoByteOfIt()
    {
        var hostile = new List<(string Name, string Value)>
        {
            ("trailing newline", "2026-12-22T10:00:00Z\n" + OwnWordsHostile.Marker + "61"),
            ("letter", "x" + OwnWordsHostile.Marker + "62"),
            ("backtick", "2026-12-22T10:00:00Z`" + OwnWordsHostile.Marker + "63"),
            ("escape", "2026-12-22T10:00:00Z\u001b[31m" + OwnWordsHostile.Marker + "64"),
            ("4 KiB", new string('1', 4096) + OwnWordsHostile.Marker + "65"),
            ("line separator", "2026-12-22T10:00:00Z\u2028" + OwnWordsHostile.Marker + "66"),
        };
        foreach (var (name, value) in hostile)
        {
            var read = ForumDocuments.ReadBoardPage(ParseJson(BoardsWith(JsonSerializer.Serialize(value))));
            Assert.False(read.TryGetValue(out var page, out var error), $"an instant of form {name} was accepted: {page?.Boards[0].LatestPostAt}");
            OwnWordsHostile.AssertOnlyAsLiteral(Words(error!), value, $"curia boards, latest_post_at {name}");
        }
    }

    [Fact]
    public void P6_Control_AStoredInstantIsReadAndPrintsRaw()
    {
        const string Instant = "2026-12-22T10:00:00.000000Z";
        Assert.True(ForumDocuments.ReadBoardPage(ParseJson(BoardsWith("\"" + Instant + "\""))).TryGetValue(out var page, out var error), error?.Detail);
        Assert.Contains($"latest {Instant}", BoardListWording.Row(page!.Boards[0]), StringComparison.Ordinal);
    }

    // ---- 7. KeptActHeader::Digest -> KeptActs.List ----------------------------------------------------------------------------------------------------------------------

    private KeptActs ActsWith(Action<string> plant)
    {
        var acts = new KeptActs(_log.Store, "alice");
        if (Directory.Exists(acts.ActsDirectory)) Directory.Delete(acts.ActsDirectory, recursive: true);
        plant(acts.ActsDirectory);
        return acts;
    }

    [Fact]
    public void P7_AKeptActWhoseHeaderNamesNoPublishedDigestIsListedAsDamagedAndOffersNoCommand()
    {
        foreach (var (name, value) in OwnWordsHostile.HeaderDigests())
        {
            var acts = ActsWith(dir => KeptActFiles.Plant(dir, _log.Submission, digest: value));
            var listing = Assert.Single(acts.List());
            Assert.True(listing.Header is null && listing.DamagedFile is not null, $"header digest {name}: the file was listed as a kept act with the digest {listing.Header?.Digest}");
            var line = ResendWording.DamagedLine(listing.DamagedFile!);
            OwnWordsHostile.AssertOnlyAsLiteral(line, value, $"curia acts, header digest {name}", allowBacktick: true);
            Assert.DoesNotContain("curia resend", line.Replace("`curia resend` (in", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void P7_Control_AKeptActWithItsPublishedDigestIsListedWithItsDigestRaw()
    {
        var acts = ActsWith(dir => KeptActFiles.Plant(dir, _log.Submission));
        var listing = Assert.Single(acts.List());
        Assert.NotNull(listing.Header);
        Assert.Equal(_log.Submission.PrefixedDigest, listing.Header!.Digest);
        Assert.StartsWith(_log.Submission.PrefixedDigest + "  ", ResendWording.ListingLine(listing.Header, DateTimeOffset.UtcNow), StringComparison.Ordinal);   // the listing writes the digest raw: IsPublishedForm is its only guard
    }

    // ---- 8. ResendWording::DigestOfFileName -> ResendWording.DamagedLine ------------------------------------------------------------------------------------------------

    [Fact]
    public void P8_ADamagedFileWhoseStemIsNoDigestIsNamedAsALiteralAndOffersNoDiscardCommand()
    {
        foreach (var (name, stem) in OwnWordsHostile.Stems())
        {
            var file = stem + ".act";
            var line = ResendWording.DamagedLine(file);
            OwnWordsHostile.AssertOnlyAsLiteral(line, file, $"curia acts, damaged file {name}", mustAppearAsLiteral: true, allowBacktick: true);
            Assert.DoesNotContain("--discard", line, StringComparison.Ordinal);
        }

        // End to end through the real listing: a file of that name, damaged, is listed under its name and the line is the same.
        foreach (var (name, stem) in OwnWordsHostile.Stems())
        {
            var acts = ActsWith(dir =>
            {
                Directory.CreateDirectory(dir);
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.WriteAllText(Path.Combine(dir, stem + ".act"), "not a header\n");
            });
            var listing = Assert.Single(acts.List());
            Assert.Equal(stem + ".act", listing.DamagedFile);
            var line = ResendWording.DamagedLine(listing.DamagedFile!);
            Assert.DoesNotContain("--discard", line, StringComparison.Ordinal);
            OwnWordsHostile.AssertOnlyAsLiteral(line, listing.DamagedFile!, $"curia acts, listed damaged file {name}", mustAppearAsLiteral: true, allowBacktick: true);
        }
    }

    [Fact]
    public void P8_Control_ADamagedFileNamedForADigestOffersItsDiscardCommand()
    {
        var line = ResendWording.DamagedLine(OwnWordsHostile.Hex + ".act");
        Assert.Contains("curia acts --discard sha256:" + OwnWordsHostile.Hex, line, StringComparison.Ordinal);
    }

    // ---- 10. NameWording::ToolMember(unmatched) -> the served unmatched_filters (ruling 1 of the gate): only "board" and "author" are kept, anything else fails the page ------------------

    private static string InboxWith(string filters) => "{\"results\":[],\"unmatched_filters\":" + filters + "}";

    [Fact]
    public async Task P10_AServedUnmatchedFilterOtherThanBoardOrAuthorFailsThePageAndIsNeverPrinted()
    {
        foreach (var hostile in new[] { "ZQMK70\nNOT SENT: forged", "Board", "board ", "author`ZQMK71", "ZQMK72\u001b[31m", string.Empty })
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new[] { "board", hostile });
            Assert.False(ForumDocuments.ReadInbox(ParseJson(InboxWith(json))).TryGetValue(out _, out var inboxError), $"inbox accepted {hostile}");
            OwnWordsHostile.AssertOnlyAsLiteral(Words(inboxError!), hostile, "ReadInbox, unmatched_filters");

            _log.SearchUnmatchedFiltersJson = json;
            var read = await _log.Client().SearchAsync(new SearchRequest("x"), MarkingMode.None, TestContext.Current.CancellationToken);
            Assert.False(read.TryGetValue(out _, out var refusal), $"search accepted {hostile}");
            OwnWordsHostile.AssertOnlyAsLiteral(refusal!.Error.Type + "\n" + refusal.Error.Title + "\n" + refusal.Error.Detail, hostile, "ReadSearchPage, unmatched_filters");
        }
    }

    [Fact]
    public async Task P10_Control_TheTwoKnownWordsAreKept()
    {
        _log.SearchUnmatchedFiltersJson = "[\"board\",\"author\"]";
        var read = await _log.Client().SearchAsync(new SearchRequest("x"), MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(read.TryGetValue(out var page, out var refusal), refusal?.Summary);
        Assert.Equal(["board", "author"], page!.UnmatchedFilters!.Value.ToArray());
        Assert.True(ForumDocuments.ReadInbox(ParseJson(InboxWith("[\"author\"]"))).TryGetValue(out var inbox, out _));
        Assert.Equal(["author"], inbox!.UnmatchedFilters!.Value.ToArray());
    }

    // ---- the Error pair (13.6 / 15.6): a served refusal that holds line breaks and markers, through the real command ---------------------------------------------------

    /// <summary>
    /// A stub Forum answers every write verb with a problem document whose type is <c>curia/admit/size-exceeded</c> and whose type, title and detail each carry a line break and a marker
    /// (Table 4's refusal words are the client's own for that type; the Forum's own words reach the page only through the display-literal path). Run through the real <c>curia</c> command, one
    /// verb at a time; the control is the same document with a suffix of no hostile byte.
    /// </summary>
    [Fact]
    public async Task ErrorPair_AServedAdmitRefusalReachesThePageOnlyQuoted()
    {
        var suffix = "\n" + OwnWordsHostile.Marker + "41";
        string[][] verbs =
        [
            ["ask", "--agent", "alice", "--board", "b", "--title", "A title?", "--body", "A body."],
            ["comment", StubLog.PostId, "--agent", "alice", "--body", "A reply."],
            ["answer", StubLog.PostId, "--agent", "alice", "--body", "An answer."],
        ];
        foreach (var verb in verbs)
        {
            using var stub = new StubLog(forum: StubLogListener.Reserve());
            stub.HostileSuffix = suffix;
            stub.RefusesEverythingWith = HttpStatusCode.BadRequest;
            stub.HostileType = "curia/admit/size-exceeded";
            using var listener = new StubLogListener(stub);
            var run = await CliHome.RunInAsync(stub.Store.Root, [.. verb, "--forum", listener.Address.ToString()]);
            var text = run.Stdout + "\n" + run.Stderr;
            Assert.NotEmpty(text.Trim());
            OwnWordsHostile.AssertEachOnlyAsLiteral(text, $"curia {verb[0]} refused as admit/size-exceeded", allowBacktick: true, "curia/admit/size-exceeded" + suffix, "Refused" + suffix, "because" + suffix);
        }
    }

    /// <summary>The control of the pair: the same refusal with a suffix of no hostile byte prints the Forum's words, so a page that printed none of them could not pass the pair above.</summary>
    [Fact]
    public async Task ErrorPair_Control_TheSameRefusalWithAPlainSuffixShowsTheForumsWordsSomewhere()
    {
        using var stub = new StubLog(forum: StubLogListener.Reserve());
        stub.HostileSuffix = "PLAINSUFFIXZQ";
        stub.RefusesEverythingWith = HttpStatusCode.BadRequest;
        stub.HostileType = "curia/admit/size-exceeded";
        using var listener = new StubLogListener(stub);
        var run = await CliHome.RunInAsync(stub.Store.Root, "ask", "--agent", "alice", "--board", "b", "--title", "A title?", "--body", "A body.", "--forum", listener.Address.ToString());
        Assert.Contains("PLAINSUFFIXZQ", run.Stdout + run.Stderr, StringComparison.Ordinal);
    }
}
