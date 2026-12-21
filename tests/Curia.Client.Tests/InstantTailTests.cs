using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.ConsoleCapture;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G148 (R11.170, argument 11): a served instant a page writes as the client's own words is written only after the one parser accepted it. Six members are read by <c>ForumDocuments.IsInstant</c>
/// (<c>vector_checked_at</c>, <c>vector_check_due_at</c>, <c>as_of</c>, <c>next_slot_at</c>, <c>enrolled_for.since</c>, <c>earliest_at</c>); each is served as <c>2026-01-01T00:00:00Z</c> with each of eleven tails as a suffix and as a prefix, and the
/// reader refuses every one, echoing no served byte. The framework's general parse accepted 19 of the 22 on the base: <b>NUL as a prefix and U+200E (both positions) are refused by the framework itself</b>, so those three rows are green on the base by design.
/// <c>latest_post_at</c> is the other side (a whitelist, 0 of 22 accepted) and is held by its own control. The two search members are also driven through <c>curia search</c> in process: no byte of a tail reaches the page.
/// The tool's half (<c>curia_search</c>) is probed in <c>InstantTailToolTests</c> in <c>Curia.Mcp.Tests</c> (gate B, F3).
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InstantTailTests
{
    private const string Honest = "2026-01-01T00:00:00Z";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Cp(int codePoint) => char.ConvertFromUtf32(codePoint);

    /// <summary>The eleven tails: a line feed, a carriage return, a tab, U+0085, U+2028, U+2029, U+00A0, U+3000, NUL, U+200E and a space.</summary>
    private static readonly (string Name, string Tail)[] Tails =
    [
        ("LF", Cp(0x0A)), ("CR", Cp(0x0D)), ("TAB", Cp(0x09)), ("U+0085", Cp(0x85)), ("U+2028", Cp(0x2028)), ("U+2029", Cp(0x2029)),
        ("U+00A0", Cp(0xA0)), ("U+3000", Cp(0x3000)), ("NUL", Cp(0)), ("U+200E", Cp(0x200E)), ("SPACE", " "),
    ];

    public static TheoryData<string, string, bool> Rows()
    {
        var rows = new TheoryData<string, string, bool>();
        foreach (var member in Members)
            foreach (var (name, _) in Tails)
                foreach (var prefix in new[] { false, true })
                    rows.Add(member, name, prefix);
        return rows;
    }

    private static readonly string[] Members = ["vector_checked_at", "vector_check_due_at", "as_of", "next_slot_at", "enrolled_for.since", "earliest_at"];

    private static string Candidate(string tailName, bool prefix)
    {
        var tail = Tails.Single(t => t.Name == tailName).Tail;
        return prefix ? tail + Honest : Honest + tail;
    }

    private static string Quoted(string value) => JsonSerializer.Serialize(value);

    private const string Budget = StubLog.ValidBudgetJson;
    private const string Standing = """,{"name":"questions_without_upheld_flags","unit":"count","have":1,"need":3,"met":false},{"name":"owner_verified","unit":"fact","have":1,"need":1,"met":true}]}""";

    /// <summary>The budget document the member is read from, with the member's value as the JSON string given.</summary>
    private static string BudgetDocument(string member, string jsonString) =>
        member switch
        {
            "as_of" => Budget.Replace("\"2026-10-30T12:00:00.0000000+00:00\"", jsonString, StringComparison.Ordinal),
            "next_slot_at" => Budget.Replace("\"2026-10-31T10:00:00.0000000+00:00\"", jsonString, StringComparison.Ordinal),
            "enrolled_for.since" => Budget[..^1] + ",\"standing\":{\"next_tier\":\"T1\",\"conditions\":[{\"name\":\"enrolled_for\",\"unit\":\"seconds\",\"have\":28800,\"need\":172800,\"met\":false,\"since\":" + jsonString + "}" + Standing + "}",
            "earliest_at" => Budget[..^1] + ",\"standing\":{\"next_tier\":\"T1\",\"conditions\":[{\"name\":\"enrolled_for\",\"unit\":\"seconds\",\"have\":28800,\"need\":172800,\"met\":false}" + Standing[..^1] + ",\"earliest_at\":" + jsonString + "}}",
            _ => throw new ArgumentOutOfRangeException(nameof(member), member, "not a member of the budget or standing document"),
        };

    /// <summary>Reads the document the member is in; the refusal's detail is the sentence the page would carry.</summary>
    private static (bool Ok, string Sentence) Read(string member, string jsonString)
    {
        if (member is "vector_checked_at" or "vector_check_due_at")
        {
            var bytes = Encoding.UTF8.GetBytes(SearchPage(member, jsonString));
            Assert.True(JsonReader.ParseUnrestricted(bytes).TryGetValue(out var page, out _));
            var read = ForumDocuments.ReadSearchPage(bytes, page!);
            return (read.TryGetValue(out _, out var searchError), searchError?.Detail ?? string.Empty);
        }

        var budgetBytes = Encoding.UTF8.GetBytes(BudgetDocument(member, jsonString));
        Assert.True(JsonReader.ParseUnrestricted(budgetBytes).TryGetValue(out var document, out _));
        var budget = ForumDocuments.ReadBudget(budgetBytes, document!);
        return (budget.TryGetValue(out _, out var budgetError), budgetError?.Detail ?? string.Empty);
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void PT_TheDocumentReaderRefusesAnInstantWithATail_AndEchoesNoServedByte(string member, string tailName, bool prefix)
    {
        var (ok, text) = Read(member, Quoted(Candidate(tailName, prefix)));

        Assert.False(ok, $"{member} with a {tailName} {(prefix ? "prefix" : "suffix")} was read as an instant");
        Assert.DoesNotContain(Tails.Single(t => t.Name == tailName).Tail, text.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vector_checked_at")]
    [InlineData("vector_check_due_at")]
    [InlineData("as_of")]
    [InlineData("next_slot_at")]
    [InlineData("enrolled_for.since")]
    [InlineData("earliest_at")]
    public void PT_Control_TheCleanInstantIsRead(string member) => Assert.True(Read(member, Quoted(Honest)).Ok);

    /// <summary>The control that holds the fence's reasoned row: <c>latest_post_at</c> is whitelisted, so 0 of the 22 are accepted by <c>IsStoredInstant</c> (and the clean instant is).</summary>
    [Fact]
    public void PT_Control_LatestPostAtIsWhitelistedAndAcceptsNoTail()
    {
        string Page(string at) => $$"""{"boards":[{"board":"b","posts":1,"authors":1,"latest_post_at":{{Quoted(at)}}}],"corpus_bound":1,"total":1}""";
        bool Reads(string at)
        {
            var bytes = Encoding.UTF8.GetBytes(Page(at));
            Assert.True(JsonReader.ParseUnrestricted(bytes).TryGetValue(out var value, out _));
            return ForumDocuments.ReadBoardPage(value!).IsOk;
        }

        Assert.True(Reads(Honest));
        foreach (var (name, _) in Tails)
            foreach (var prefix in new[] { false, true })
                Assert.False(Reads(Candidate(name, prefix)), $"latest_post_at with a {name} {(prefix ? "prefix" : "suffix")} was accepted");
    }

    /// <summary>
    /// Gate B, F5: what a search page states of a check time is the round-trip form of the instant the parser read, not the bytes the Forum served. A <c>Z</c> prints as <c>+00:00</c>, a short fraction as seven digits, and an offset is kept;
    /// the stated text is then not the served string where the two spell the same instant differently (a Forum cannot choose the bytes that reach the line).
    /// </summary>
    [Theory]
    [InlineData("2026-11-01T10:00:00Z", "2026-11-01T10:00:00.0000000+00:00")]
    [InlineData("2026-11-01T10:00:00.5Z", "2026-11-01T10:00:00.5000000+00:00")]
    [InlineData("2026-11-01T10:00:00+01:00", "2026-11-01T10:00:00.0000000+01:00")]
    [InlineData("2026-11-01T10:00:00.0000000+00:00", "2026-11-01T10:00:00.0000000+00:00")]
    public void PT_TheStatedCheckTimeIsTheRoundTripFormOfTheParsedInstant_NotTheServedBytes(string served, string printed)
    {
        foreach (var member in new[] { "vector_checked_at", "vector_check_due_at" })
        {
            var bytes = Encoding.UTF8.GetBytes(SearchPage(member, Quoted(served)));
            Assert.True(JsonReader.ParseUnrestricted(bytes).TryGetValue(out var document, out _));
            Assert.True(ForumDocuments.ReadSearchPage(bytes, document!).TryGetValue(out var page, out _));

            var stated = member == "vector_checked_at" ? page!.VectorCheckedAt : page!.VectorCheckDueAt;
            Assert.Equal(StatedKind.Instant, stated!.Kind);
            Assert.Equal(printed, stated.Instant);
        }
    }

    private static string SearchPage(string member, string jsonString)
    {
        using var log = new StubLog
        {
            SearchEmpty = true,
            SearchVectorPendingJson = "0",
            SearchVectorCheckedAtJson = member == "vector_checked_at" ? jsonString : "\"2026-11-01T10:00:00.0000000+00:00\"",
            SearchVectorCheckDueAtJson = member == "vector_check_due_at" ? jsonString : "null",
        };
        return log.SearchJson();
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> SearchAsync(string checkedAtJson, string dueAtJson)
    {
        using var log = new StubLog();
        log.SearchVectorPendingJson = "0";
        log.SearchVectorCheckedAtJson = checkedAtJson;
        log.SearchVectorCheckDueAtJson = dueAtJson;
        return await CaptureAsync(() => Program.SearchPageAsync(Args.Parse(["search", "x"], 1), "x", null, log.Client(), MarkingMode.None, null, Ct));
    }

    private const string HonestChecked = "\"2026-11-01T10:00:00.0000000+00:00\"";

    /// <summary>The page, as <c>curia search</c> draws it: refused (exit 8, no <c>vector</c> line) and no byte of a tail on stdout or stderr; the clean instant prints its line.</summary>
    [Theory]
    [InlineData("vector_checked_at")]
    [InlineData("vector_check_due_at")]
    public async Task PT_CuriaSearchWritesNoByteOfATail(string member)
    {
        foreach (var (name, tail) in Tails)
            foreach (var prefix in new[] { false, true })
            {
                var candidate = Quoted(Candidate(name, prefix));
                var (exit, stdout, stderr) = member == "vector_checked_at" ? await SearchAsync(candidate, "null") : await SearchAsync(HonestChecked, candidate);

                var all = stdout + stderr;
                Assert.False(all.Split('\n').Any(l => l.StartsWith("vector  ", StringComparison.Ordinal)), $"{member} with a {name} {(prefix ? "prefix" : "suffix")} printed a vector line");
                Assert.Equal(8, exit);
                if (tail is not (" " or "\n" or "\r" or "\t")) Assert.DoesNotContain(tail, all, StringComparison.Ordinal);
            }

        var (ok, text, _) = await SearchAsync(HonestChecked, "null");
        Assert.Equal(0, ok);
        Assert.Contains("vector  ", text, StringComparison.Ordinal);
    }
}
