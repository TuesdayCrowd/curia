using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// Errata G148 (R11.170), the tool half (gate B, F3): a served instant that reaches a printed line is first read by <c>ServedInstant</c>, so <c>curia_search</c> refuses a page whose <c>vector_checked_at</c> or <c>vector_check_due_at</c>
/// carries a tail (the eleven of <c>InstantTailTests</c>, as a suffix and as a prefix) with the page the reader already refuses for a non-instant, and echoes no byte of the tail. These are probes of behaviour already built: green on the
/// tree as built, and held by falsification (<c>IsInstant</c> read by the general parse turns the line-feed rows red). Every hostile character is built from its code point, never typed.
/// A leading NUL and U+200E (at either end) are refused by the framework before the client reads them: green on the base by design, said here so a reader does not take the row for the client's. The CLI's half is <c>InstantTailTests</c>.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InstantTailToolTests : IDisposable
{
    private const string Honest = "2026-01-01T00:00:00Z";
    private const string CheckedAt = "2026-11-01T10:00:00.0000000+00:00";

    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-g148-").FullName;

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Cp(int codePoint) => char.ConvertFromUtf32(codePoint);

    /// <summary>The eleven tails of <c>InstantTailTests</c>; <c>Whitespace</c> where a does-not-contain check on the message is vacuous (the tail is what the message already has between its words).</summary>
    private static readonly (string Name, string Tail, bool Whitespace)[] Tails =
    [
        ("LF", Cp(0x0A), true), ("CR", Cp(0x0D), true), ("TAB", Cp(0x09), true), ("U+0085", Cp(0x85), true), ("U+2028", Cp(0x2028), true), ("U+2029", Cp(0x2029), true),
        ("U+00A0", Cp(0xA0), true), ("U+3000", Cp(0x3000), true), ("NUL", Cp(0), false), ("U+200E", Cp(0x200E), false), ("SPACE", " ", true),
    ];

    public static TheoryData<string, string, bool> Rows()
    {
        var rows = new TheoryData<string, string, bool>();
        foreach (var member in new[] { "vector_checked_at", "vector_check_due_at" })
            foreach (var (name, _, _) in Tails)
                foreach (var prefix in new[] { false, true })
                    rows.Add(member, name, prefix);
        return rows;
    }

    private static string Quoted(string value) => JsonSerializer.Serialize(value);

    private async Task<string> RefusalAsync(string member, string valueJson)
    {
        using var log = member == "vector_checked_at"
            ? new StubLog { SearchEmpty = true, SearchVectorPendingJson = "0", SearchVectorCheckedAtJson = valueJson, SearchVectorCheckDueAtJson = "null" }
            : new StubLog { SearchEmpty = true, SearchVectorPendingJson = "0", SearchVectorCheckedAtJson = Quoted(CheckedAt), SearchVectorCheckDueAtJson = valueJson };
        var tools = new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_home), null);
        var thrown = await Assert.ThrowsAsync<McpException>(() => tools.SearchAsync(new SearchCriteria { Query = "x" }, Ct));
        return thrown.Message;
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task PT_CuriaSearchRefusesAnInstantWithATail_WithTheMalformedPageSentence_AndEchoesNoByteOfIt(string member, string tailName, bool prefix)
    {
        var (_, tail, whitespace) = Tails.Single(t => t.Name == tailName);
        var message = await RefusalAsync(member, Quoted(prefix ? tail + Honest : Honest + tail));

        Assert.Contains($"search page: {member} is not an instant{(member == "vector_check_due_at" ? " or null" : string.Empty)}", message, StringComparison.Ordinal);

        // (b) equal to the refusal of a plain non-instant: no byte of any tail is echoed, which "does not contain" cannot show for a whitespace tail.
        Assert.Equal(await RefusalAsync(member, Quoted("x")), message);

        // (c) and, for a tail that is not whitespace, the byte itself is not in the message.
        if (!whitespace) Assert.DoesNotContain(tail, message, StringComparison.Ordinal);
    }

    /// <summary>The control: an honest spelling is read, and printed in the round-trip form of the instant read (F5), so <c>Z</c> prints as <c>+00:00</c>.</summary>
    [Theory]
    [InlineData("2026-11-01T10:00:00.0000000+00:00", "2026-11-01T10:00:00.0000000+00:00")]
    [InlineData("2026-11-01T10:00:00Z", "2026-11-01T10:00:00.0000000+00:00")]
    public async Task PT_Control_AnHonestSpellingOfTheCheckTimeIsReadAndPrinted(string checkedAt, string printed)
    {
        using var log = new StubLog { SearchEmpty = true, SearchVectorPendingJson = "0", SearchVectorCheckedAtJson = Quoted(checkedAt), SearchVectorCheckDueAtJson = "null" };
        var tools = new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_home), null);

        var block = PublishedCheckWords.Fold(string.Join('\n', (await tools.SearchAsync(new SearchCriteria { Query = "x" }, Ct)).Content.OfType<TextContentBlock>().Select(b => b.Text)));

        Assert.Contains($"vector_checked_at={printed}", block, StringComparison.Ordinal);
    }

    /// <summary>
    /// What the 0.14.20 claim rests on: <c>curia_read</c> of a post whose key declares a window and whose <c>server_ts</c> has no offset prints the errata's title (<c>R6.31 words</c>, read at test time), not the old words.
    /// Held by changing the title constant.
    /// </summary>
    [Fact]
    public async Task PT_CuriaReadOfAWindowedKeyAndAnOffsetLessServerTsPrintsTheErratasTitle()
    {
        using var log = new StubLog { ServedServerTs = "2026-01-01T00:30:00" };
        var tools = new ForumTools(log.Client(), MarkingMode.None, new HeadStore(_home), null);

        var read = await tools.ReadAsync(StubLog.PostId, Ct);

        var text = string.Join('\n', read.Content.SelectMany(Texts));
        Assert.Contains(PublishedInstantWords.InstantTitle, text, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Texts(ContentBlock block) => block switch
    {
        TextContentBlock t => [t.Text],
        EmbeddedResourceBlock { Resource: TextResourceContents r } => [r.Text],
        _ => [],
    };
}
