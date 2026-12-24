using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.RegularExpressions;
using Curia.Application.Ports;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RC9 (errata G87, R11.113): <i>a route does not read the log whole</i>, held as a build-failing fence by method. Every call in <c>src/</c> that reads the whole log or folds one (a whole-log read, a verifier
/// over a whole list, the standings or moderation of every agent, the Acta's fold) is a reasoned row, keyed by (file, method) and counted, with the class of the site (W, whole by design; B, a serving
/// route's fold, which leaves with the stage that scopes it; C, a corpus-shaped read) and the reason. A read in a method with no row, or more of them than its row allows, fails and names it, so a class A
/// route (authentication, the token, enrolment, key acts, the key set, the budget, the flag routes, a submission's or an acceptance's or a flag's authorization) that reads the log whole is a build failure
/// and not the next measurement's finding. A row naming no call fails too (stale).
///
/// <para>It is a source scan of every <c>*.cs</c> under <c>src/</c> outside <c>bin</c> and <c>obj</c>, comment lines excluded. Its positive control is the rows themselves: the scan must find each one.
/// Falsified (FRC11) by putting one whole-log read back in a class A method.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class WholeLogReadFenceTests
{
    private const string W = "W (whole by design)";
    private const string C = "C (corpus-shaped)";
    private const string F = "F (fall-back and oracle)";
    private const string NotTheLog = "not the event log";

    /// <summary>(file, method, calls, class, reason). Operator verbs are by design; so are the start-up scans, the head signer's fold and the Acta's own routes.</summary>
    private static readonly (string File, string Method, int Calls, string Class, string Reason)[] Rows =
    [
        ("src/Curia.Api/ActaEndpoints.cs", "FoldAsync", 2, F, "the Acta's own routes' counted fall-back, which is today's handler kept verbatim as the oracle (errata G91): the five routes read a plan and call it only when they cannot answer from it"),
        ("src/Curia.Api/Adapters/LifecycleEntryScan.cs", "StartAsync", 1, W, "the start-up scan (EventId 7007)"),
        ("src/Curia.Api/Adapters/OperatorActEntryScan.cs", "StartAsync", 1, W, "the start-up scan (EventId 7010)"),
        ("src/Curia.Application/Projections/GapClosure.cs", "Plan", 1, W, "the repair verb's closure (errata G122, R6.78): one decision of the target rows by the production fold, run offline by the operator over rows it assembled itself; no route calls it"),
        ("src/Curia.Application/Projections/GapClosure.cs", "NotInForce", 2, W, "the repair verb's closure (errata G122, R6.78): the acts the repaired rows' folds skip, one decision of the kept rows, and the operator keys those rows publish (errata G163), run offline by the operator; no route calls it"),
        ("src/Curia.Application/Projections/GapClosure.cs", "Obligations", 2, W, "the repair verb's closure (errata G122, R6.78): the verifier over the kept rows, for the subject test of each held-back act, and the keys the proven rows publish, for whether an act's signature can be checked (errata G163, D168); no route calls it"),
        ("src/Curia.Application/Projections/SuspensionRepair.cs", "Assess", 3, W, "the repair verb's suspension pass (errata G163, R12.28): the keys the proven rows publish, one decision of the repaired rows and the set of the old proven log's honoured rows, run offline by the operator; no route calls it"),
        ("src/Curia.Application/Projections/GapClosure.cs", "SubjectInRepairedLog", 1, W, "the repair verb's subject test: the standings of the kept rows, as the verb that re-issues the act reads them; no route calls it"),
        ("src/Curia.Api/Adapters/LogHeadStartCheck.cs", "StartAsync", 2, W, "the start-up check of the log against its latest verified head (EventId 7039, errata G120, R11.147), once: one read of the log, hashed once, and the published keys decided from the same rows"),
        ("src/Curia.Api/Adapters/ActaNodesStartCheck.cs", "StartAsync", 2, W, "the start-up check of the Acta's stored nodes against the tree the rows make (EventIds 7023 to 7025, errata G89), once: one read of the log and one of the table of nodes"),
        ("src/Curia.Infrastructure/PostgresActaNodeStore.cs", "RunAsync", 1, NotTheLog, "the backfill's read of the table of nodes (errata G89, R11.121); the log it reads in batches of its own"),
        ("src/Curia.Application/Credentials/RecordSuspension.cs", "AppendAsync", 3, W, "the operator's out-of-band verb reads again to say whether the row is honoured (errata G163, R12.29)"),
        ("src/Curia.Application/Credentials/RecordSuspension.cs", "RecordAsync", 2, W, "the operator's out-of-band verb (errata G163, R12.29)"),
        ("src/Curia.Application/Credentials/SuspensionRecords.cs", "InForce", 1, W, "the operator's out-of-band listing and writer (errata G163, R12.29); no route calls it"),
        ("src/Curia.Application/Credentials/AttestOwner.cs", "AppendAsync", 2, W, "the operator's out-of-band verb (R4.30)"),
        ("src/Curia.Application/Credentials/AttestOwner.cs", "RecordAsync", 3, W, "the operator's out-of-band verb (R4.30)"),
        ("src/Curia.Application/Credentials/DeclareCompromise.cs", "DeclareAsync", 1, W, "the operator's declaration (R12.11)"),
        ("src/Curia.Application/Credentials/KeyActs.cs", "ReadWholeLifecycleAsync", 4, W, "the operator's declaration reads the whole log; no route calls it"),
        ("src/Curia.Application/Credentials/LifecycleVerifier.cs", "?", 1, W, "the verifier's own whole-log constructor"),
        ("src/Curia.Application/Credentials/LifecycleVerifier.cs", "ExtendTo", 1, W, "the whole-log extension (G71): no route calls it since the near-duplicate half of a submission reads a plan (errata G87, sixth part)"),
        ("src/Curia.Application/Credentials/KeyClassGuard.cs", "For", 1, NotTheLog, "the class guard of a key publisher (errata G104, R6.76) reads the delta its append hands it, at most 2,000 rows, and no log"),
        ("src/Curia.Application/Credentials/AbandonmentStatements.cs", "IsFirstOperatorKey", 1, W, "abandon-agent's check that its key is the first the log publishes, read from the rows the operator tool holds; no route"),
        ("src/Curia.Application/Credentials/AbandonmentStatements.cs", "Read", 1, W, "restore-obligations' check of a statement against the operator keys of the rows the operator tool holds; no route"),
        ("src/Curia.Application/Credentials/OperatorActStatements.cs", "IsFirstOperatorKey", 1, W, "the operator verbs' check that the key is the first published"),
        ("src/Curia.Application/Credentials/PublishDeclarationKey.cs", "PublishAsync", 3, W, "the operator's out-of-band verb (R6.62)"),
        ("src/Curia.Application/Credentials/PublishOperatorKey.cs", "PublishAsync", 3, W, "the operator's out-of-band verb (R6.66)"),
        ("src/Curia.Application/Ingest/LogFacts.cs", "OfHonoured", 1, W, "the whole-log reference of a submission's facts, which the tests hold the scoped read to; no route builds it (RS12 asserts it)"),
        ("src/Curia.Application/Ingest/LogFacts.cs", "OwnerOf", 1, W, "the whole-log reference's owner of an agent (every agent's standing, read from the verified log); a slice's is the agent's own stream"),
        ("src/Curia.Application/Ingest/LogFacts.cs", "ServableAfter", 2, W, "the whole-log reference after a delta (a slice's own is ServableAfterInSlice, which reads no log)"),
        ("src/Curia.Application/Moderation/ApplyModeration.cs", "RecordAsync", 6, W, "the operator's out-of-band verb (R10.59)"),
        ("src/Curia.Application/Projections/PostureQuery.cs", "Of", 3, C, "the whole-log posture: the inbox's reader and the oracle the equivalence tests hold the scoped read to"),
        ("src/Curia.Application/Projections/SearchProjection.cs", "FoldHonoured", 2, C, "the whole-log corpus fold: no route reads it since search reads the index (errata G88); the oracle of the tests"),
        ("src/Curia.Application/Reads/FlagReads.cs", "ReadAsync", 1, NotTheLog, "the private flag store's own table (bounded by flags raised)"),
        ("src/Curia.Application/Reads/WholeLogPlanReader.cs", "AnswerRoute", 1, W, "the reference of an Acta route's plan (errata G91): the whole-log fold the Postgres reader's nodes are held to"),
        ("src/Curia.Application/Reads/WholeLogPlanReader.cs", "RunAsync", 1, W, "the reference semantics of a plan, and the default of a reader with no better; a fence below holds every shipped reader to its own"),
        ("src/Curia.Application/Retrieval/SearchIndexAudit.cs", "RunAsync", 1, NotTheLog, "the search index's stored rows"),
    ];

    [GeneratedRegex(@"\.ReadAllAsync\(|ReadEventsAsync\(|\.OfLog\(|ActaLog\.Fold\(|\.Standings\(\)|\.Moderation\(\)|ReadWholeLifecycleAsync\(", RegexOptions.CultureInvariant)]
    private static partial Regex WholeRead();

    [GeneratedRegex(@"^ {4}(?:\[[^\]]*\]\s*)*(?:public|private|internal|protected)\s+(?:static\s+)?(?:async\s+)?(?:sealed\s+)?(?:override\s+)?[\w<>\[\],\.\?\(\) ]+?\s+(\w+)\s*(?:<[^>]*>)?\(", RegexOptions.CultureInvariant)]
    private static partial Regex MethodDeclaration();

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not find a 'src' directory above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void RC9_EveryWholeLogReadIsAReasonedRowAndNoClassARouteReadsTheLogWhole()
    {
        var root = RepositoryRoot();
        var found = new Dictionary<(string File, string Method), int>();
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)) continue;
            // The operator's own tool is whole by design, as a whole: every verb of it reads the log to sign, to audit or to attest.
            if (relative.StartsWith("src/Curia.Operator/", StringComparison.Ordinal)) continue;
            scanned++;

            var method = "?";
            foreach (var line in File.ReadLines(file))
            {
                if (MethodDeclaration().Match(line) is { Success: true } declared) method = declared.Groups[1].Value;
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                var calls = WholeRead().Count(line);
                if (calls > 0) found[(relative, method)] = found.GetValueOrDefault((relative, method)) + calls;
            }
        }

        Assert.True(scanned > 150, $"the scan read {scanned} source files under src/");

        var problems = new List<string>();
        foreach (var ((file, method), count) in found)
        {
            var row = Rows.FirstOrDefault(r => r.File == file && r.Method == method);
            if (row.File is null) problems.Add($"{file} {method} reads the log whole {count} time(s) and has no row (a route that does is not class A; a new reader needs a reasoned row)");
            else if (count > row.Calls) problems.Add($"{file} {method} reads the log whole {count} time(s); its row allows {row.Calls}");
        }

        foreach (var row in Rows.Where(r => !found.ContainsKey((r.File, r.Method))))
            problems.Add($"{row.File} {row.Method} has a row and reads no whole log (a stale row: {row.Reason})");

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    private static readonly string[] AllFive = ["GetHeadAsync", "GetProofAsync", "GetConsistencyAsync", "GetEntryAsync", "GetLogJwksAsync"];

    /// <summary>The text of method <paramref name="name"/> in <paramref name="text"/>: from its declaration to the next member at the same indent.</summary>
    private static string BodyOf(string text, string name)
    {
        var start = text.IndexOf($"private static async Task<IResult> {name}(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{name} was not found: the positive control of this fence");
        var end = text.IndexOf("\n    private static", start + 10, StringComparison.Ordinal);
        var summary = text.IndexOf("\n    /// <summary>", start + 10, StringComparison.Ordinal);
        return text[start..(new[] { end, summary }.Where(i => i > 0).DefaultIfEmpty(text.Length).Min())];
    }

    /// <summary>
    /// AR16 (errata G91, R6.73): each of the five Acta routes reads a plan and names no whole-log token (<c>ReadAllAsync</c>, <c>FoldAsync(</c>, <c>ActaLog.Fold(</c>, <c>.OfLog(</c>) except through the one call to the whole-log
    /// handler it keeps as its counted fall-back, which is the only place the route may read the log whole. The existing scan counts the regex's tokens per method; this one is what stops the route reading whole as well as falling back.
    /// </summary>
    [Fact]
    public void AR16_EachActaRouteReadsAPlanAndNamesAWholeLogReadOnlyThroughItsOneFallBack()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "src/Curia.Api/ActaEndpoints.cs"));
        foreach (var name in AllFive)
        {
            var body = BodyOf(text, name);
            foreach (var banned in new[] { "ReadAllAsync", "FoldAsync(", "ActaLog.Fold(", ".OfLog(", "ReadForwardAsync" })
                Assert.False(body.Contains(banned, StringComparison.Ordinal), $"{name} names {banned}: a route that reads the log whole (errata G91)");

            Assert.Contains(".ReadAsync(", body, StringComparison.Ordinal);
            var fallbacks = Regex.Count(body, @"Get\w+WholeAsync\(");
            Assert.True(fallbacks == 1, $"{name} calls its whole-log handler {fallbacks} time(s): once, and only where the plan could not answer");
        }

        // The fall-back is today's handler and still reads whole: its row says so (the first fence above counts it), so deleting it would hide that.
        foreach (var whole in new[] { "GetHeadWholeAsync", "GetProofWholeAsync", "GetConsistencyWholeAsync", "GetEntryWholeAsync", "GetLogJwksWholeAsync" })
            Assert.Contains("FoldAsync(", BodyOf(text, whole), StringComparison.Ordinal);
    }

    /// <summary>
    /// AR23 (errata G91, R6.74, vacuity question 4): the facts an Acta route serves (the heads and the three key lists) are composed in <c>ActaRouteRead.cs</c> by code of their own. It names neither the fold nor the
    /// published-keys reader that composes the whole-log answer (<c>ActaLog.Fold</c>, <c>FoldRecomputed</c>, <c>.OfLog(</c>), so the oracle and the route do not derive from one helper and agree whatever it does.
    /// </summary>
    [Fact]
    public void AR23_TheRoutesFactsAreComposedWithoutTheFoldsOrThePublishedKeysWholeLogReader()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Curia.Application", "Reads", "ActaRouteRead.cs"));
        var code = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal)));
        Assert.Contains("PublishedKeys.Decide(", code, StringComparison.Ordinal);                      // the positive control: the file does compose the lists, from the one decision of which entry holds a position
        foreach (var banned in new[] { "ActaLog.Fold(", "ActaLog.FoldRecomputed(", ".OfLog(", "FoldWith(" })
            Assert.DoesNotContain(banned, code, StringComparison.Ordinal);
    }

    /// <summary>
    /// BKF1 (errata G97, Amendment 2): the filter that drops a key entry a class standing denied a position is spelled once, in <c>PublishedKeys</c>. The projector and the route's facts call
    /// <c>ListedLogKeys(</c> and name neither <c>Standing.OperatorKeyClass</c> nor <c>Standing.DeclarationKeyClass</c>, so a copy cannot drift from the rule.
    /// </summary>
    [Fact]
    public void BKF1_TheKeyListsAreFilteredByTheOneFunctionAndNoSiteNamesAClassStanding()
    {
        var root = RepositoryRoot();
        var problems = new List<string>();
        foreach (var file in new[] { Path.Combine("Projections", "ActaProjector.cs"), Path.Combine("Reads", "ActaRouteRead.cs") })
        {
            var text = File.ReadAllText(Path.Combine(root, "src", "Curia.Application", file));
            var code = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            if (!code.Contains("ListedLogKeys(", StringComparison.Ordinal)) problems.Add($"{file} does not call ListedLogKeys(");
            foreach (var banned in new[] { "Standing.OperatorKeyClass", "Standing.DeclarationKeyClass" })
                if (code.Contains(banned, StringComparison.Ordinal)) problems.Add($"{file} names {banned}");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>
    /// AR17 (errata G91, H9): nothing the operator's tool calls is built by the Acta routes' nodes path. The signer, the audit and the backfill never trust a stored node; a fence says that no operator source names the route's plans,
    /// its facts, its ask or the node request that checks them.
    /// </summary>
    [Fact]
    public void AR17_NoOperatorSourceNamesTheActaRoutesNodePath()
    {
        var root = RepositoryRoot();
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src/Curia.Operator"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains("/bin/", StringComparison.Ordinal) || file.Contains("/obj/", StringComparison.Ordinal)) continue;
            scanned++;
            var text = File.ReadAllText(file);
            foreach (var banned in new[] { "ActaRoutePlans", "ActaRouteFacts", "ActaRouteResult", "WithActaRoute", "ForAsk(", "ActaAsk" })
                Assert.False(text.Contains(banned, StringComparison.Ordinal), $"{Path.GetRelativePath(root, file)} names {banned}: the control that signs reads no stored node (errata G91)");
        }

        Assert.True(scanned > 5, $"the scan read {scanned} operator files");
    }

    /// <summary>
    /// RS12 (errata G87, sixth part): no route builds whole-log facts and no route reads the log whole to decide a submission. A source scan, the fence's own positive control being the rows above: the file of the routes names
    /// neither <c>LogFacts.OfHonoured</c> nor <c>LogFacts.Of(</c> nor <c>SearchProjector.FoldHonoured</c> inside the submission's methods, and <c>ReadEventsAsync</c> has exactly the callers its row names (the class C routes).
    /// </summary>
    [Fact]
    public void RS12_NoRouteBuildsWholeLogFactsAndTheSubmissionNamesNoWholeRead()
    {
        var root = RepositoryRoot();
        var text = File.ReadAllText(Path.Combine(root, "src/Curia.Api/ForumEndpoints.cs"));
        var start = text.IndexOf("private static async Task<IResult?> SubmitAttemptAsync(", StringComparison.Ordinal);
        var end = text.IndexOf("private static int? GuardRefusalStatus(", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "the submission's methods were not found: the positive control of this fence");

        var submission = text[start..end];
        foreach (var banned in new[] { "LogFacts.OfHonoured", "LogFacts.Of(", "SearchProjector.FoldHonoured", "ReadEventsAsync(", ".ReadAllAsync(", ".OfLog(", "ActaOf(", ".ExtendTo(", "ParentLookup.FindAsync" })
            Assert.False(submission.Contains(banned, StringComparison.Ordinal), $"the submission's methods name {banned}, a whole-log read or fold (errata G87, sixth part)");

        Assert.Contains("SubmitRead.ReadAsync", submission, StringComparison.Ordinal);
        Assert.Contains("DuplicateRead.ReadAsync", submission, StringComparison.Ordinal);
    }

    /// <summary>
    /// The default of <see cref="IPositionedEventReader.ReadAsync"/> answers a plan over the whole log, which is correct and unbounded. Every type built from <c>src/</c> that is an event reader declares
    /// its own, so the unbounded default is a test wrapper's convenience and a shipped adapter never rides on it silently.
    /// </summary>
    [Fact]
    public void RC9_EveryShippedEventReaderAnswersAPlanItself()
    {
        var shipped = new[] { typeof(IEventReader).Assembly, typeof(Curia.Infrastructure.PostgresEventStore).Assembly };
        var readers = shipped
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IEventReader).IsAssignableFrom(t))
            .ToArray();

        Assert.Contains(typeof(Curia.Infrastructure.PostgresEventStore), readers);
        var lacking = readers
            .Where(t => t.GetMethod(nameof(IPositionedEventReader.ReadAsync), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is null)
            .Select(t => t.FullName)
            .ToArray();

        Assert.True(lacking.Length == 0, "an event reader answers a plan by the whole-log default: " + string.Join(", ", lacking));
    }
}
