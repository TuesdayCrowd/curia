using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// R10.144 (errata G153): the client's own words are made only of constants, closed forms, a door's output, or a leaf that has a reasoned row.
///
/// <para><b>What this is.</b> A call-site fence with caller and writer closure over the IL of the twelve <c>src</c> assemblies, read once per
/// process (<see cref="OwnWords.Analysis"/>) in whichever configuration is built. Every <c>OwnText</c> made, every <c>CellGrid.PutOwn</c> argument
/// and every <c>Box</c> own-argument is closed or reaches a leaf that <c>OwnWordsRows.tsv</c> names. A parameter or a field is a closed form only if
/// every call site or writer passes a closed form (a greatest fixpoint: a helper with no caller is open). A leaf the analysis cannot close is a row
/// that says where it is written and why that writer cannot carry a served byte.</para>
///
/// <para><b>What it is not.</b> It is not data flow over values. It does not read reflection, <c>Unsafe.As</c>, <c>Activator</c> or
/// <c>MemberwiseClone</c>; strings built in another assembly or by a library; raw prints that are not <c>OwnText</c>. A <c>guard-il</c> row's guard
/// is checked for presence in IL, not for gating the print (the hostile-value probes hold that), and a <c>read</c> row's reason is a human's
/// reading: the evidence line proves the line is still there, not that it is enough.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class OwnWordsFenceTests
{
#if DEBUG
    private const bool DebugBuild = true;
#else
    private const bool DebugBuild = false;
#endif
    private const string RowsFile = "tests/Curia.Architecture.Tests/OwnWordsRows.tsv";

    private static List<OwnWordsRow> Table(List<string> failures) => OwnWordsTable.Parse(File.ReadAllText(Path.Combine(OwnWords.RepoRoot(), RowsFile)), failures);

    private static string SinkName(string kind) =>
        kind.StartsWith("S1", StringComparison.Ordinal) ? "OwnText" : kind.StartsWith("S2", StringComparison.Ordinal) ? "OwnText.set_Text" : kind.StartsWith("S3", StringComparison.Ordinal) ? "PutOwn" : "Box " + kind[(kind.IndexOf(':', StringComparison.Ordinal) + 1)..];

    [Fact(Timeout = 180_000)]
    public void OW1_EveryOwnWordsArgumentIsClosedOrReachesARow()
    {
        var flow = OwnWords.Analysis;
        var failures = new List<string>();
        var keys = Table(failures).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var s in flow.SinkResults.Where(s => s.IsSink && !s.Closed))
        {
            var missing = s.RowKeys.Where(k => !keys.Contains(k)).Distinct().ToList();
            if (s.RowKeys.Count == 0) failures.Add($"{s.Method}: {SinkName(s.Kind)} argument is {string.Join(", ", s.Opens)}, not a closed form; add a reasoned row or write it through a door");
            foreach (var k in missing) failures.Add($"{s.Method}: {SinkName(s.Kind)} argument is {k}, not a closed form; add a reasoned row or write it through a door");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Distinct().OrderBy(x => x, StringComparer.Ordinal)));
    }

    [Fact(Timeout = 180_000)]
    public void OW2_NoSetTextCallerAndNoSinkIsMadeIntoADelegate()
    {
        var flow = OwnWords.Analysis;
        Assert.Equal(0, flow.SetTextCallers);
        Assert.Equal(0, flow.SinkLdftn);
        Assert.DoesNotContain(flow.SinkResults, s => s.IsSink && s.Assembly == "curia-operator");
    }

    [Fact(Timeout = 180_000)]
    public void OW3_TheRowTableIsExactlyTheOpenLeaves()
    {
        var flow = OwnWords.Analysis;
        var failures = new List<string>();
        var table = Table(failures);
        var root = OwnWords.RepoRoot();
        failures.AddRange(OwnWordsTable.Verify(table, flow.RowResults, r => OwnWordsTable.GuardInIl(flow, r), r => OwnWordsTable.EvidenceExists(r.Evidence, root), DebugBuild));
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact(Timeout = 180_000)]
    public void OW4_FloorsDoorsAndTheSharedAnalysis()
    {
        var flow = OwnWords.Analysis;
        var sinks = flow.SinkResults.Where(s => s.IsSink).ToList();
        var s1 = sinks.Where(s => s.Kind.StartsWith("S1", StringComparison.Ordinal)).ToList();
        var failures = new List<string>();
        void AtLeast(string what, int got, int floor) { if (got < floor) failures.Add($"{what}: {got}, floor {floor}"); }
        AtLeast("sink sites", sinks.Count, 570);
        AtLeast("OwnText sites", s1.Count, 500);
        AtLeast("OwnText sites in Curia.Client", s1.Count(s => s.Assembly == "Curia.Client"), 250);
        AtLeast("OwnText sites in curia", s1.Count(s => s.Assembly == "curia"), 180);
        AtLeast("OwnText sites in curia-mcp", s1.Count(s => s.Assembly == "curia-mcp"), 70);
        AtLeast("PutOwn sites", sinks.Count(s => s.Kind.StartsWith("S3-PutOwn", StringComparison.Ordinal)), 50);
        AtLeast("Box argument sites", sinks.Count(s => s.Kind.StartsWith("S4", StringComparison.Ordinal)), 8);
        #if DEBUG
        AtLeast("OwnText sites in the call form", s1.Count(s => s.Kind == "S1-call"), 5);
#else
        AtLeast("OwnText sites in the call form", s1.Count(s => s.Kind == "S1-call"), 8);
#endif
        foreach (var door in new[] { "Canon.Json.DisplayLiteral::Of", "ShellWord::TryOf", "PrintedCommand::Span", "PrintedCommand::AsAgent" })
            if (!flow.DoorUseCounts.ContainsKey(door)) failures.Add($"door {door} was never seen at a call");
        if (flow.Failures.Count != 0) failures.Add("the interpreter failed on: " + string.Join("; ", flow.Failures.Take(5)));
        if (OwnWords.RealRuns != 1) failures.Add($"the analysis ran {OwnWords.RealRuns} times in this process, not once");
        if (Environment.GetEnvironmentVariable("CURIA_OW_REPORT") is { Length: > 0 } report)
        {
            var closed = sinks.Count(s => s.Closed);
            File.WriteAllText(report, string.Join("\n",
                $"sink sites {sinks.Count} = OwnText {s1.Count} + PutOwn {sinks.Count(s => s.Kind.StartsWith("S3-PutOwn", StringComparison.Ordinal))} + Box {sinks.Count(s => s.Kind.StartsWith("S4", StringComparison.Ordinal))} + set_Text {sinks.Count(s => s.Kind.StartsWith("S2", StringComparison.Ordinal))}",
                $"closed {closed} open {sinks.Count - closed}",
                $"OwnText per assembly: Curia.Client {s1.Count(s => s.Assembly == "Curia.Client")}, curia {s1.Count(s => s.Assembly == "curia")}, curia-mcp {s1.Count(s => s.Assembly == "curia-mcp")}",
                $"OwnText call form {s1.Count(s => s.Kind == "S1-call")}",
                $"culture sites {flow.CultureSites}",
                $"rows {flow.RowResults.Count}",
                $"analysis ms {flow.Milliseconds}, closure sweeps {flow.ClosureSweeps}",
                $"doors {string.Join(", ", flow.DoorUseCounts.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => d.Key + "=" + d.Value))}")
                + "\n" + string.Join("\n", flow.RowResults.Values.Select(r => $"row\t{r.Key}\t{r.Kind}\t{r.Reaches}\t{string.Join(";", r.OpenAt)}")) + "\n");
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact(Timeout = 180_000)]
    public void OW5_FrameTextIsNotMadeByNewAndTheRawPrintsHaveTheirCallersPinned()
    {
        var src = Path.Combine(OwnWords.RepoRoot(), "src");
        var hits = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && l.Contains("new FrameText(", StringComparison.Ordinal)).Select(_ => f))
            .ToList();
        Assert.True(hits.Count == 0, "new FrameText( appears in: " + string.Join(", ", hits.Distinct()));
        var flow = OwnWords.Analysis;
        var failures = new List<string>();
        foreach (var (callee, pinned) in PinnedCallers)
        {
            var actual = string.Join(";", flow.CallersOf(callee));
            if (actual != pinned) failures.Add($"callers of {callee}: pinned [{pinned}], found [{actual}]: a new caller is red until read");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>
    /// Who may hand an <c>Error</c> to the two raw prints of an ADMIT refusal: the callers are pinned by name, so a new one is red until read. Read at
    /// WriteTools.cs:177, :262 and :658 and Program.cs:741: the Errors handed on come from <c>ReferenceForms.ParseAll</c> and <c>SubmissionBuilder.Build</c>,
    /// both local; <c>IsAdmitRefusal</c> is a prefix test the Forum could satisfy, so it is the callers, not the test, that hold a served Error out. The pins are
    /// METHOD NAMES: a served Error passed inside a pinned method (<c>SubmitAsync</c>, <c>ReplyAsync</c>) would stay green; the refusal-pair probe holds that. The two
    /// other raw prints, <c>ResendTools.KeptRefusal</c> (its Title) and <c>StartupError.Describe</c> (its Type and Title; its Detail is a quoted hole), are pinned here too.
    /// </summary>
    private static readonly (string Callee, string Callers)[] PinnedCallers =
    [
        ("Mcp.ForumTools::NotSent", "Curia.Mcp.ForumTools::NotSentResult"),
        ("Mcp.ForumTools::NotSentResult", "Curia.Mcp.ForumTools::ReplyAsync~async;Curia.Mcp.ForumTools::ReviseAsync~async;Curia.Mcp.ForumTools::SubmitAsync~async"),
        ("AdmitWording::IsAdmitRefusal", "Curia.Mcp.ForumTools::NotSent;Program::SendDraftAsync~async"),
        ("Mcp.ForumTools::KeptRefusal", "Curia.Mcp.ForumTools::ResendAsync~async"),
        ("Mcp.StartupError::Describe", "Program::<Main~async"),
    ];

    /// <summary>The number of sink sites that carry a number formatted by the current culture. It may only fall; the runner prints the new figure when it does. 68th site: Floor, via the Result&lt;T&gt; merge; origins AbandonAgentVerb::RunAsync ToString and Supersession::Statement handler; not a flow (the 67 before the out write-back are unchanged).</summary>
    private const int CultureFormattedSites = 68;

    [Fact(Timeout = 180_000)]
    public void OW6_CultureFormattedLeavesOnlyFall()
    {
        var n = OwnWords.Analysis.CultureSites;
        Assert.True(n <= CultureFormattedSites, $"{n} sink sites carry a culture-formatted number, pin {CultureFormattedSites}: a rise is red");
        if (n < CultureFormattedSites) TestContext.Current.SendDiagnosticMessage($"OW6: the pin falls: {n} sink sites carry a culture-formatted number; amend CultureFormattedSites and the errata's figure to {n}");
    }
}
