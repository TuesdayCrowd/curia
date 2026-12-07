using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Api.Tests.Fuzz;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// RCG1 to RCG4 (errata G90, R11.110 (rev. 2), R14.18): the certified figure follows a committed grid, the grid has a row for every route the Forum serves, and the rule that reads it refuses what it must.
/// <para><b>What these prove and what they do not.</b> They prove that the figure the errata states is the rule applied to <c>tools/read-cost/grid.json</c>, that the rule is the one written here independently of the script, and that
/// no route of the route table has been left out. They do not prove that the run happened: a grid file is data a person produced on a Release Forum at the sizes it names, and its method is in the file and in the errata's Status.</para>
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ReadCostGridTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Root => PublishedEdge.RepoRoot();

    private static string GridPath => Path.Combine(Root, "tools", "read-cost", "grid.json");

    private static string Certify => Path.Combine(Root, "tools", "read-cost", "certify.py");

    // --- the second implementation of the rule, written here and not by calling the script (RCG2) ---

    /// <summary>
    /// The certified size of one shape of a grid document, by the rule in the errata: written from that sentence, not from certify.py. <paramref name="amended"/> is the owner's amendment of 2026-11-30 (errata G90): a cell whose
    /// bracket stays wider than the bracket counts as passing only if it passes against the LOWEST baseline of its bracket; false is the rule as the brief wrote it (such a cell is not certified).
    /// </summary>
    internal static (int? Certified, string? Binding) CertifiedBy(JsonElement doc, string shape, bool amended = true)
    {
        var rule = doc.TryGetProperty("rule_ms", out var r) ? r.GetDouble() : 25.0;
        var bracket = doc.TryGetProperty("bracket_ms", out var br) ? br.GetDouble() : 3.0;
        var baseline = doc.TryGetProperty("baseline_size", out var bs) ? bs.GetInt32() : 1000;
        var s = doc.GetProperty("shapes").GetProperty(shape);
        var sizes = s.GetProperty("sizes").EnumerateArray().Select(e => e.GetProperty("size").GetInt32()).OrderBy(x => x).ToList();
        var variants = s.GetProperty("routes").EnumerateObject()
            .SelectMany(route => route.Value.GetProperty("variants").EnumerateObject().Select(v => (Route: route.Name, Name: v.Name, Body: v.Value)))
            .Where(v => !v.Body.TryGetProperty("certifies", out var c) || c.GetBoolean())
            .ToList();

        bool Passes(JsonElement variant, int size)
        {
            var cells = variant.GetProperty("sizes");
            if (!cells.TryGetProperty(size.ToString(CultureInfo.InvariantCulture), out var cell)) return false;
            if (!cell.TryGetProperty("b", out var b) || b.GetArrayLength() == 0) return false;
            if (size == baseline) return true;
            var a = cell.TryGetProperty("a", out var aa) ? aa.EnumerateArray().Select(x => x.GetDouble()).ToList() : [];
            if (a.Count == 0) return false;
            var wide = a.Max() - a.Min() > bracket;
            if (wide && !amended) return false;
            if (variant.TryGetProperty("pinned", out var pinned) && pinned.GetBoolean())
            {
                if (!cells.TryGetProperty(baseline.ToString(CultureInfo.InvariantCulture), out var baseCell)) return false;
                if (!baseCell.TryGetProperty("rendered", out var br0) || !cell.TryGetProperty("rendered", out var rn)) return false;
                if (Math.Abs(rn.GetDouble() - br0.GetDouble()) > 0.15 * br0.GetDouble()) return false;
            }

            var bs2 = b.EnumerateArray().Select(x => x.GetDouble()).OrderBy(x => x).ToList();
            var median = bs2.Count % 2 == 1 ? bs2[bs2.Count / 2] : (bs2[(bs2.Count / 2) - 1] + bs2[bs2.Count / 2]) / 2;
            return median - (wide ? a.Min() : a.Average()) <= rule;
        }

        int? certified = null;
        foreach (var size in sizes)
        {
            var failing = variants.FirstOrDefault(v => !Passes(v.Body, size));
            if (failing.Name is not null) return (certified, $"{failing.Route} [{failing.Name}] at {size}");
            certified = size;
        }

        return (certified, null);
    }

    private static JsonDocument Grid() => JsonDocument.Parse(File.ReadAllText(GridPath));

    private static (int ExitCode, string Output) RunCertify(string path, params string[] extra)
    {
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        string[] argv = ["-I", Certify, path, "--json", .. extra];
        foreach (var a in argv) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var text = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, text);
    }

    /// <summary>A grid of one shape: <paramref name="cells"/> maps a size to (b, a, rendered); the baseline is 1,000.</summary>
    private static string Synthetic(Dictionary<int, (double[] B, double[] A, int Rendered)> cells, bool pinned = false, bool certifies = true, string route = "GET /v1/posts/{postId}")
    {
        var sizes = cells.Keys.Order().ToList();
        var cellObjects = new JsonObject();
        foreach (var size in sizes)
            cellObjects[size.ToString(CultureInfo.InvariantCulture)] = new JsonObject { ["b"] = new JsonArray([.. cells[size].B.Select(x => JsonValue.Create(x))]), ["a"] = new JsonArray([.. cells[size].A.Select(x => JsonValue.Create(x))]), ["rendered"] = cells[size].Rendered };
        var doc = new JsonObject
        {
            ["rule_ms"] = 25,
            ["bracket_ms"] = 3.0,
            ["baseline_size"] = 1000,
            ["shapes"] = new JsonObject
            {
                ["b"] = new JsonObject
                {
                    ["sizes"] = new JsonArray([.. sizes.Select(s => (JsonNode)new JsonObject { ["size"] = s })]),
                    ["routes"] = new JsonObject { [route] = new JsonObject { ["variants"] = new JsonObject { ["v"] = new JsonObject { ["certifies"] = certifies, ["pinned"] = pinned, ["sizes"] = cellObjects } } } },
                },
            },
        };
        var file = Path.Combine(Path.GetTempPath(), "curia-rcg-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, doc.ToJsonString());
        return file;
    }

    private static (double[] B, double[] A, int Rendered) Cell(double added, int rendered = 1, double baseline = 5.0) => ([baseline + added, baseline + added + 0.5, baseline + added - 0.5], [baseline, baseline + 0.5], rendered);

    /// <summary>The rule both implementations are checked against, on grids whose answer is known from the sentence (RCG2).</summary>
    private static readonly (string Name, Dictionary<int, (double[], double[], int)> Cells, int? AsWritten, int? Amended)[] Cases =
    [
        ("everything passes: the top of the grid", new() { [1000] = Cell(0), [5000] = Cell(10), [10000] = Cell(20), [20000] = Cell(24) }, 20000, 20000),
        ("a fail above a pass: the pass above it certifies nothing", new() { [1000] = Cell(0), [5000] = Cell(10), [10000] = Cell(30), [20000] = Cell(10) }, 5000, 5000),
        ("the first size above the baseline fails", new() { [1000] = Cell(0), [5000] = Cell(26), [10000] = Cell(5) }, 1000, 1000),
        ("exactly the rule passes", new() { [1000] = Cell(0), [5000] = Cell(25), [10000] = Cell(25.5) }, 5000, 5000),
        ("a bracket wider than 3 ms passes only under the amendment, against its lowest baseline", new() { [1000] = Cell(0), [5000] = Cell(5), [10000] = ([6, 6, 6], [0, 5], 1) }, 5000, 10000),
        ("a wide bracket that passes against its mean but fails against its lowest baseline is never counted", new() { [1000] = Cell(0), [5000] = Cell(5), [10000] = ([37, 37, 37], [10, 14], 1), [20000] = Cell(1) }, 5000, 5000),
        ("a wide bracket whose lowest baseline passes by exactly the rule is counted", new() { [1000] = Cell(0), [5000] = ([35, 35, 35], [10, 14], 1) }, 1000, 5000),
    ];

    /// <summary>RCG2a: the figure is the rule applied to the file. Both implementations (the script's and this test's own) give the known answer on every synthetic grid, and agree with each other.</summary>
    [Fact]
    public void RCG2a_TheRuleIsTheSentenceAndBothImplementationsFollowIt()
    {
        foreach (var (name, cells, asWritten, amended) in Cases)
        {
            var file = Synthetic(cells);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var (ruleName, isAmended, expected) in new[] { ("amended", true, amended), ("as-written", false, asWritten) })
                {
                    var mine = CertifiedBy(doc.RootElement, "b", isAmended).Certified;
                    var (exit, output) = RunCertify(file, "--rule", ruleName);
                    using var theirs = JsonDocument.Parse(output);
                    var script = theirs.RootElement.GetProperty("b").GetProperty("certified") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : (int?)null;
                    Assert.True(exit == 0 && mine == expected && script == expected, $"{name} ({ruleName}): expected {expected}, the test's rule gave {mine}, the script gave {script} (exit {exit}) {output}");
                }
            }
            finally
            {
                File.Delete(file);
            }
        }
    }

    /// <summary>RCG2d: the committed grid, stated as a pin (errata G90's amendment of 2026-11-30, re-run through G94). Shape (b) certifies 1,338 by the rule as written (every wide-bracket cell is NOT CERTIFIED at 5,004) and 15,043 by the amended rule, which certifies; shape (c) is 1,338 under both. Each is read by the test's own rule and by the script.</summary>
    [Fact]
    public void RCG2d_TheRuleOnTheCommittedGridGives1338AsWrittenAnd15043Amended()
    {
        using var doc = Grid();
        Assert.Equal(1338, CertifiedBy(doc.RootElement, "b", amended: false).Certified);
        Assert.Equal(15043, CertifiedBy(doc.RootElement, "b", amended: true).Certified);
        Assert.Equal(1338, CertifiedBy(doc.RootElement, "c", amended: false).Certified);
        Assert.Equal(1338, CertifiedBy(doc.RootElement, "c", amended: true).Certified);
        foreach (var (ruleName, b, c) in new[] { ("as-written", 1338, 1338), ("amended", 15043, 1338) })
        {
            var (exit, output) = RunCertify(GridPath, "--rule", ruleName);
            using var theirs = JsonDocument.Parse(output);
            Assert.True(exit == 0 && theirs.RootElement.GetProperty("b").GetProperty("certified").GetInt32() == b && theirs.RootElement.GetProperty("c").GetProperty("certified").GetInt32() == c, $"{ruleName}: {output}");
        }
    }

    /// <summary>RCG2b: a missing cell is NOT CERTIFIED, never a pass; a route that stopped being measured at a size ends the certification there.</summary>
    [Fact]
    public void RCG2b_AMissingRowIsNotCertified()
    {
        var file = Synthetic(new() { [1000] = Cell(0), [5000] = Cell(5), [10000] = Cell(5) });
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(file))!;
            Assert.True(node["shapes"]!["b"]!["routes"]!["GET /v1/posts/{postId}"]!["variants"]!["v"]!["sizes"]!.AsObject().Remove("5000"));
            var text = node.ToJsonString();
            File.WriteAllText(file, text);
            using var doc = JsonDocument.Parse(text);
            var mine = CertifiedBy(doc.RootElement, "b").Certified;
            var (_, output) = RunCertify(file);
            using var theirs = JsonDocument.Parse(output);
            var script = theirs.RootElement.GetProperty("b").GetProperty("certified") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : (int?)null;
            Assert.True(mine == 1000 && script == 1000, $"with the 5,000 row removed both must stop at 1,000: the test's rule {mine}, the script {script}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>RCG2c: no sum of component p95s certifies. A cell that carries the phase timers' components (here, ten small ones) is judged on the route's own end-to-end readings, which fail.</summary>
    [Fact]
    public void RCG2c_ASumOfComponentsNeverCertifiesARouteWhoseOwnReadingsFail()
    {
        var file = Synthetic(new() { [1000] = Cell(0), [5000] = Cell(40), [10000] = Cell(1) });
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(file))!;
            var cell = node["shapes"]!["b"]!["routes"]!["GET /v1/posts/{postId}"]!["variants"]!["v"]!["sizes"]!["5000"]!.AsObject();
            cell["components"] = new JsonArray([1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0]);
            File.WriteAllText(file, node.ToJsonString());
            using var doc = JsonDocument.Parse(node.ToJsonString());
            var (_, output) = RunCertify(file);
            using var theirs = JsonDocument.Parse(output);
            Assert.True(CertifiedBy(doc.RootElement, "b").Certified == 1000 && theirs.RootElement.GetProperty("b").GetProperty("certified").GetInt32() == 1000, $"a route whose readings fail certifies nothing whatever its components sum to: {output}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>RCG4: a request whose page is not the baseline's is refused an added figure: fed the growing board (18 rendered at 1,000, 535 at 25,000) the script certifies nothing above the baseline for it.</summary>
    [Fact]
    public void RCG4_ThePinnedShapeIsHeldAndTheGrowingBoardIsRefused()
    {
        var growing = Synthetic(new() { [1000] = Cell(0, rendered: 18), [5000] = Cell(1, rendered: 113), [10000] = Cell(1, rendered: 212) }, pinned: true);
        var pinned = Synthetic(new() { [1000] = Cell(0, rendered: 33), [5000] = Cell(1, rendered: 33), [10000] = Cell(1, rendered: 34) }, pinned: true);
        try
        {
            var (_, refused) = RunCertify(growing);
            var (_, held) = RunCertify(pinned);
            using var refusedDoc = JsonDocument.Parse(refused);
            using var heldDoc = JsonDocument.Parse(held);
            Assert.True(refusedDoc.RootElement.GetProperty("b").GetProperty("certified").GetInt32() == 1000 && refused.Contains("REFUSED", StringComparison.Ordinal), $"the growing board must be refused an added figure: {refused}");
            Assert.True(heldDoc.RootElement.GetProperty("b").GetProperty("certified").GetInt32() == 10000, $"a board that stays within 15 percent keeps its figure: {held}");
            using var refusedMine = JsonDocument.Parse(File.ReadAllText(growing));
            Assert.Equal(1000, CertifiedBy(refusedMine.RootElement, "b").Certified);
        }
        finally
        {
            File.Delete(growing);
            File.Delete(pinned);
        }
    }

    /// <summary>RCG1: the figures are read from the errata by phrases that must occur once; a second ceiling, or a sentence that changed shape, is refused and not read as its first match.</summary>
    [Fact]
    public void RCG1_TheParserReadsTheRevisionAndRefusesWhatItCannotReadOnce()
    {
        const string Text = "intro\n\n**R11.110 (rev. 2)** A readiness report SHALL include a check that the log holds no more than **12,345** events, SHALL give a reading above **9,259** as a warning in the reason of a PASS, SHALL FAIL above 12,345, and the figure for 32 KB posts (shape (c)) is **7,777**.\n\nafter";
        Assert.Equal((12345, 9259), PublishedEdge.EventBandOf(Text));
        Assert.Equal(7777, PublishedEdge.ShapeCFigureOf(Text));
        Assert.Throws<InvalidOperationException>(() => PublishedEdge.EventBandOf(Text.Replace("SHALL FAIL above 12,345", "SHALL FAIL above no more than **99,999** events", StringComparison.Ordinal)));
        Assert.Throws<InvalidOperationException>(() => PublishedEdge.EventBandOf(Text.Replace("no more than **12,345** events", "no more than 12,345 events", StringComparison.Ordinal)));
        Assert.Throws<InvalidOperationException>(() => PublishedEdge.EventBandOf("**R11.110 (rev. 2)** no figures here.\n\n"));
        Assert.Throws<InvalidOperationException>(() => PublishedEdge.ShapeCFigureOf(Text.Replace("after", "x", StringComparison.Ordinal).Replace("(shape (c)) is **7,777**.", "(shape (c)) is **7,777** and (shape (c)) is **8,888**.", StringComparison.Ordinal)));
        // the revision wins over the earlier paragraph, and the earlier one is still read while no revision exists
        var both = "**R11.110 (add.)** no more than **1,500** events, above **1,125** as a warning.\n\n" + Text;
        Assert.Equal((12345, 9259), PublishedEdge.EventBandOf(both));
        Assert.Equal((1500, 1125), PublishedEdge.EventBandOf("**R11.110 (add.)** no more than **1,500** events, above **1,125** as a warning.\n\n"));
        Assert.Null(PublishedEdge.ShapeCFigureOf("**R11.110 (add.)** no more than **1,500** events, above **1,125** as a warning.\n\n"));
    }

    /// <summary>
    /// RCG2: the errata's figure follows the committed grid. With R11.110 (rev. 2) in the errata, its ceiling is the size the grid certifies for shape (b) (and its shape (c) figure is shape (c)'s); before it, the errata's ceiling
    /// (G86's, measured at 1,000 to 10,000) never exceeds what the grid certifies. This test cannot tell that the run happened, only that the figure follows the file.
    /// </summary>
    [Fact]
    public void RCG2_TheFigureIsTheRuleAppliedToTheCommittedGrid()
    {
        using var doc = Grid();
        var (certifiedB, _) = CertifiedBy(doc.RootElement, "b");
        var (ceiling, warn) = PublishedEdge.EventBand();
        Assert.NotNull(certifiedB);
        if (PublishedEdge.HasRevisionFour())
        {
            // rev. 4 restates the owner's figure: it may stand below what the grid certifies, never above it, and it states what the grid certifies, read here and compared to the rule applied to the file
            var text = File.ReadAllText(Path.Combine(Root, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
            Assert.True(ceiling <= certifiedB, $"the errata's ceiling {ceiling} exceeds the {certifiedB} the committed grid certifies");
            Assert.Equal(certifiedB, PublishedEdge.GridCertifiesOf(text));
            Assert.Equal((int)Math.Round(0.75 * ceiling), warn);
            if (PublishedEdge.ShapeCFigureOf(text) is { } c4) Assert.Equal(CertifiedBy(doc.RootElement, "c").Certified, c4);
        }
        else if (PublishedEdge.HasRevisionTwo())
        {
            Assert.Equal(certifiedB, ceiling);
            Assert.Equal((int)Math.Round(0.75 * ceiling), warn);
            var errata = File.ReadAllText(Path.Combine(Root, "curia-whitepaper-ERRATA-AND-ADDENDUM.md"));
            if (PublishedEdge.ShapeCFigureOf(errata) is { } c) Assert.Equal(CertifiedBy(doc.RootElement, "c").Certified, c);
        }
        else
        {
            Assert.True(ceiling <= certifiedB, $"the errata's ceiling {ceiling} exceeds the {certifiedB} the committed grid certifies");
        }
    }

    /// <summary>
    /// RCG5: every place that quotes the ceiling quotes the errata's figure, read from the errata and never typed here: readiness's defaults and help, the runbooks, the README. The two derived figures are recomputed from the ceiling (one listed address appends about two events a
    /// second, so minutes = ceiling / 2 / 60; a T0 identity appends about 23 events a day, so newly enrolled T0 agents = ceiling / 23), the shape (c) figure is stated beside it, and the figures G86 stated are not quoted as current.
    /// </summary>
    [Fact]
    public void RCG5_TheQuotesOfTheCeilingAreTheErratasAndTheArithmeticIsRecomputedFromIt()
    {
        var (ceiling, warn) = PublishedEdge.EventBand();
        var shapeC = PublishedEdge.ShapeCFigureOf(File.ReadAllText(Path.Combine(Root, "curia-whitepaper-ERRATA-AND-ADDENDUM.md")));
        Assert.NotNull(shapeC);
        var c = ceiling.ToString("N0", CultureInfo.InvariantCulture);
        var w = warn.ToString("N0", CultureInfo.InvariantCulture);
        var minutes = ((int)Math.Round(ceiling / 2.0 / 60)).ToString(CultureInfo.InvariantCulture);
        var agents = ((int)Math.Round(ceiling / 23.0)).ToString(CultureInfo.InvariantCulture);
        var c30 = shapeC.Value.ToString("N0", CultureInfo.InvariantCulture);
        string Read(string path) => File.ReadAllText(Path.Combine(Root, path));
        var runbook = Read("docs/runbooks/hosted-instance.md");
        var proxy = Read("docs/runbooks/reverse-proxy.md");
        var readme = Read("README.md");
        var readiness = Read("tools/deploy/readiness.py");
        var problems = new List<string>();
        void Has(string where, string text, string needle)
        {
            if (!text.Contains(needle, StringComparison.Ordinal)) problems.Add($"{where} lacks '{needle}'");
        }

        void Lacks(string where, string text, string needle)
        {
            if (text.Contains(needle, StringComparison.Ordinal)) problems.Add($"{where} still quotes '{needle}'");
        }

        Has("hosted-instance.md", runbook, $"**{c} events** (a warning above {w})");
        Has("hosted-instance.md", runbook, $"between {w} and {c}, and FAILs above {c}");
        Has("hosted-instance.md", runbook, $"in about {minutes} minutes");
        Has("hosted-instance.md", runbook, $"{c} events is about {agents} newly enrolled T0 agents");
        Has("hosted-instance.md", runbook, $"the certified size is {c30} events");
        Has("reverse-proxy.md", proxy, $"about {minutes} minutes to the log's {c}-event ceiling");
        Has("README.md", readme, $"**{c} events**, with a warning at {w}");
        Has("README.md", readme, $"{c30} for 30 KB posts");
        Has("readiness.py", readiness, $"default {c}");
        Has("readiness.py", readiness, $"{w}):");
        foreach (var (where, text) in new[] { ("hosted-instance.md", runbook), ("reverse-proxy.md", proxy), ("README.md", readme) })
        {
            Lacks(where, text, "**1,500 events**");
            Lacks(where, text, "1,125");
            Lacks(where, text, "about 12 minutes");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>RCG3: every route the Forum serves has a row in the grid, in every shape, and every row names a route the Forum serves (a route added after the run, or one removed, turns this red).</summary>
    [Fact]
    public void RCG3_EveryServedRouteHasARowAndEveryRowIsServed()
    {
        var served = SurfaceInventory.Routes(forum).Select(r => r.Method + " " + r.Pattern).ToHashSet(StringComparer.Ordinal);
        using var doc = Grid();
        var excluded = doc.RootElement.TryGetProperty("excluded", out var ex) ? ex.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty, StringComparer.Ordinal) : [];
        foreach (var shape in doc.RootElement.GetProperty("shapes").EnumerateObject())
        {
            var rows = shape.Value.GetProperty("routes").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var missing = served.Where(r => !rows.Contains(r) && !excluded.ContainsKey(r)).Order().ToList();
            var stale = rows.Where(r => !served.Contains(r)).Order().ToList();
            var staleExclusions = excluded.Where(e => !served.Contains(e.Key) || rows.Contains(e.Key) || string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key).Order().ToList();
            Assert.True(missing.Count == 0, $"shape {shape.Name}: routes the Forum serves and the grid has no row for: {string.Join("; ", missing)}");
            Assert.True(stale.Count == 0, $"shape {shape.Name}: rows for routes the Forum no longer serves: {string.Join("; ", stale)}");
            Assert.True(staleExclusions.Count == 0, $"the grid's exclusions are stale or have no reason: {string.Join("; ", staleExclusions)}");
        }
    }
}
