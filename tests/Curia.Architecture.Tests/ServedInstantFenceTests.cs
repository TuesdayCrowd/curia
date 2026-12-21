using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// IS8 (errata G148, R11.170): a served instant that decides a verdict, an order or a printed line is read by one parser, <c>ServedInstant.TryParse</c>. The fence reads the <b>compiled IL</b> of <c>Curia.Client</c>, <c>curia</c> and <c>curia-mcp</c>
/// (<see cref="IlCallSites.CallSites"/>: a method group and an alias are seen) for every call of <c>DateTimeOffset</c>'s or <c>DateTime</c>'s <c>TryParse</c>, <c>Parse</c>, <c>TryParseExact</c> or <c>ParseExact</c>, of <c>Convert.ToDateTime</c> and of a read of the
/// machine's zone or local time, and lists every one outside <c>ServedInstant</c> with the string's source and a reason; the <b>source</b> of the three trees must hold no <c>DateTimeStyles.AssumeLocal</c>. A positive table holds exactly who calls the one parser.
/// <b>What it cannot see:</b> it reads call sites, not data flow: a row whose reason says <c>own file:</c> is a person's assertion of provenance, held for served values by the probes (<c>ServedInstantTests</c>, <c>InstantTailTests</c>) and not by this fence;
/// reflection; a parse written inside <c>System.Text.Json</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedInstantFenceTests
{
    private const int MaximumRows = 8;

    private static readonly string[] Trees = ["Curia.Client", "Curia.Client.Cli", "Curia.Mcp"];

    private static readonly string[] AssemblyFiles = ["Curia.Client.dll", "curia.dll", "curia-mcp.dll"];

    /// <summary>The callee types and members this fence bans outside the one parser: general, culture-sensitive and local-zone readers of an instant.</summary>
    private static readonly (string Type, string Member)[] Banned =
    [
        ("System.DateTimeOffset", "TryParse"), ("System.DateTimeOffset", "Parse"), ("System.DateTimeOffset", "TryParseExact"), ("System.DateTimeOffset", "ParseExact"),
        ("System.DateTime", "TryParse"), ("System.DateTime", "Parse"), ("System.DateTime", "TryParseExact"), ("System.DateTime", "ParseExact"),
        ("System.Convert", "ToDateTime"),
        ("System.Text.Json.Utf8JsonReader", "GetDateTimeOffset"),
        ("System.Text.Json.Utf8JsonReader", "TryGetDateTimeOffset"),
        ("System.Text.Json.Utf8JsonReader", "GetDateTime"),
        ("System.TimeZoneInfo", "get_Local"),
        ("System.DateTimeOffset", "ToLocalTime"), ("System.DateTime", "ToLocalTime"), ("System.DateTimeOffset", "get_LocalDateTime"),
        ("System.DateTime", "get_Now"), ("System.DateTimeOffset", "get_Now"),
    ];

    /// <summary>
    /// The call sites outside the parser that remain, each with where the string comes from and why it is not a verdict, an order or a printed line: the caller's type and method as the IL names them, the callee's member, the source, and the reason, which begins
    /// <c>own file:</c> (a file this client wrote) or <c>shape only:</c> (a check whose result decides nothing).
    /// </summary>
    private static readonly (string CallerType, string CallerMethod, string CalleeMember, string Source, string Reason)[] Allowed =
    [
        ("Curia.Client.ForumDocuments", "IsStoredInstant", "TryParse", "latest_post_at of a served board-list row, printed as read",
            "shape only: the result is discarded; the whitelist before it (length at most 40, characters 0-9 - : . T Z + only), not this parse, keeps a tail from the board list (InstantTailTests: 0 of 22 hostile tails accepted)"),
        ("Curia.Client.HeadSignedWords", "TryRead", "TryParseExact", "the timestamp of a signed head (signed by the operator's key), used for wording only",
            "shape only: its own strict format list, Z only; no verdict reads it"),
        ("Curia.Client.HeadStore", "ReadRetained", "TryParseExact", "head.json, a file this client wrote",
            "own file: its own strict format"),
        ("Curia.Client.KeptActs", "Instant", "TryParse", "kept_at and last_attempt_at of this client's kept-act header",
            "own file: written by this client from its own clock"),
        ("Curia.Client.ProfileStore", "ReadPending", "TryParse", "sent_at of a kept-act file this client wrote",
            "own file: written by this client from its own clock"),
        ("Curia.Client.ProfileStore", "ReadToken", "TryParse", "expires_at of the token file this client wrote (ToString(\"o\") from the client's clock)",
            "own file: written by this client from its own clock"),
    ];

    /// <summary>Exactly who calls <c>ServedInstant.TryParse</c>: every reader of a served instant, and no other method. An added caller needs a row here and a ruling.</summary>
    private static readonly (string CallerType, string CallerMethod)[] Readers =
    [
        ("Curia.Client.ForumDocuments", "IsInstant"),
        ("Curia.Client.ServedColumns", "TryMicroseconds"),
        ("Curia.Client.ServedValue", "ServerTs"),
        ("Curia.Client.SignatureCheck", "SelectKey"),
        ("Curia.Client.Cli.BoardModel", "Age"),
        ("Curia.Client.Cli.BoardModel", "Instant"),
        ("Curia.Client.Cli.Program", "WhoAmI"),
    ];

    private static List<(string CallerType, string CallerMethod, string CalleeType, string CalleeMember)> Sites() =>
    [
        .. Shipped.ShippedAssemblies()
            .Where(p => AssemblyFiles.Contains(Path.GetFileName(p), StringComparer.Ordinal))
            .SelectMany(p => IlCallSites.CallSites(p)),
    ];

    [Fact]
    public void IS8_EveryBannedInstantCallOutsideTheParserIsOnTheListWithItsSourceAndReason()
    {
        var hits = Sites()
            .Where(s => s.CallerType != "Curia.Client.ServedInstant" && Banned.Contains((s.CalleeType, s.CalleeMember)))
            .Select(s => (s.CallerType, s.CallerMethod, s.CalleeMember))
            .Distinct()
            .ToList();

        var unlisted = hits.Where(h => !Allowed.Any(a => a.CallerType == h.CallerType && a.CallerMethod == h.CallerMethod && a.CalleeMember == h.CalleeMember))
            .Select(h => $"{h.CallerType}.{h.CallerMethod} calls {h.CalleeMember}").ToList();
        Assert.True(unlisted.Count == 0, "These methods read an instant by a banned call and are not on the list; read the served instant through ServedInstant.TryParse, or add a row only with the string's source and a reason: " + string.Join("; ", unlisted));

        var stale = Allowed.Where(a => !hits.Contains((a.CallerType, a.CallerMethod, a.CalleeMember))).Select(a => $"{a.CallerType}.{a.CallerMethod} {a.CalleeMember}").ToList();
        Assert.True(stale.Count == 0, "These rows name a call no assembly makes any longer: " + string.Join("; ", stale));
    }

    [Fact]
    public void IS8_EveryRowNamesItsSourceAndItsReason_AndTheTableStaysSmall()
    {
        Assert.All(Allowed, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(a.Source), $"{a.CallerType}.{a.CallerMethod}: the row names no source");
            Assert.False(string.IsNullOrWhiteSpace(a.Reason), $"{a.CallerType}.{a.CallerMethod}: the row gives no reason");
            Assert.True(a.Reason.StartsWith("own file:", StringComparison.Ordinal) || a.Reason.StartsWith("shape only:", StringComparison.Ordinal), $"{a.CallerType}.{a.CallerMethod}: the reason begins neither own file: nor shape only:");
        });
        Assert.True(Allowed.Length <= MaximumRows, $"{Allowed.Length} rows: the table grows only by a ruling");
    }

    [Fact]
    public void IS8_ExactlyTheSevenReadersCallTheParser()
    {
        var callers = Sites()
            .Where(s => s.CalleeType == "Curia.Client.ServedInstant" && s.CalleeMember == "TryParse")
            .Select(s => (s.CallerType, s.CallerMethod))
            .Distinct()
            .ToList();

        var missing = Readers.Where(r => !callers.Contains(r)).Select(r => $"{r.CallerType}.{r.CallerMethod}").ToList();
        var extra = callers.Where(c => !Readers.Contains(c)).Select(c => $"{c.CallerType}.{c.CallerMethod}").ToList();
        Assert.True(missing.Count == 0, "These readers of a served instant no longer call ServedInstant.TryParse: " + string.Join("; ", missing));
        Assert.True(extra.Count == 0, "These methods call ServedInstant.TryParse and are not on the table of readers: " + string.Join("; ", extra));
    }

    [Fact]
    public void IS8_NoSourceFileHoldsAssumeLocal()
    {
        var root = FindRepoRoot();
        var hits = Trees
            .SelectMany(t => Directory.EnumerateFiles(Path.Combine(root, "src", t), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Hits(File.ReadAllText(f), ["DateTimeStyles.AssumeLocal"]).Count > 0)
            .ToList();

        Assert.True(hits.Count == 0, "DateTimeStyles.AssumeLocal reads a string in the machine's zone: " + string.Join(", ", hits));
    }

    /// <summary>Mirrors <c>Shipped.FindRepoRoot</c>: each file in this suite is self-contained.</summary>
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not find repo root (a 'src' directory) above " + AppContext.BaseDirectory);
    }

    /// <summary>The source scanner, here so that a control can hold it: the needles found in <paramref name="source"/>.</summary>
    private static List<string> Hits(string source, IEnumerable<string> needles) => [.. needles.Where(n => source.Contains(n, StringComparison.Ordinal))];

    [Fact]
    public void IS8_Control_TheScannerFlagsEachBannedCallAndNotTheParser()
    {
        string[] needles = ["DateTimeStyles.AssumeLocal", .. Banned.Select(b => b.Type.Replace("System.", string.Empty, StringComparison.Ordinal) + "." + b.Member)];

        foreach (var needle in needles)
            Assert.Contains(needle, Hits($"var x = {needle}(a, b);", needles));

        Assert.Empty(Hits("ServedInstant.TryParse(text, out var at)", needles));
    }
}
