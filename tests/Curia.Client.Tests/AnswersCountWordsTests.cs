using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Nodes;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// AC7 to AC9 (register item 458, ruling D): <c>answers_on_question</c> as the client reads and words it. <b>Oracles.</b> <see cref="PublishedAnswersCountWords"/> (the words, read from the errata (R10.127 words)), the existing
/// thread pointer's own span and the request the Forum recorded; the parser is judged by the exit and the page it prints, never by <see cref="MineStanding"/>.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AnswersCountWordsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ProvenancePost Served(string kind, string? parent) =>
        SpanCheckTests.Post("{}", "{}", MarkingMode.None) with { Kind = kind, Parent = parent };

    private static async Task<(int Exit, string Stdout)> RunAsync(string kind, string standing)
    {
        using var log = new StubLog(forum: StubLogListener.Reserve());
        var node = JsonNode.Parse(log.PostJson())!.AsObject();
        node["kind"] = kind;
        node["parent"] = kind == "answer" ? "01QUESTION" : null;

        // Errata G145: the post is served as the kind and under the parent it is signed with.
        var signed = log.SignedAs(kind, (string?)node["parent"]);
        node["canonical"] = Encoding.UTF8.GetString(signed.Canonical.Span);
        node["rendered"] = Datamarking.Render((string)node["canonical"]!, MarkingMode.None);
        node["signature"] = signed.Signature;
        node["digest"] = signed.PrefixedDigest;
        log.MineJson = "{\"posts\":[" + node.ToJsonString() + "],\"corpus_bound\":41,\"standing\":{\"" + StubLog.PostId + "\":" + standing + "}}";
        using var listener = new StubLogListener(log);
        var run = await CliHome.RunInAsync(log.Store.Root, ["mine", "--agent", "alice", "--forum", listener.Address.ToString()]);
        return (run.Exit, run.Stdout);
    }

    /// <summary>AC7: the client's two sentences are the errata's spans, byte for byte (the one definition both clients print).</summary>
    [Fact]
    public void R10_127_AC7_TheClientsSentencesAreTheErratasSpans()
    {
        Assert.Equal(MineWording.AnswersOnQuestionWords, PublishedAnswersCountWords.Template());
        Assert.Equal(MineWording.AnswersOnQuestionNotStated, PublishedAnswersCountWords.NotStated());
    }

    /// <summary>AC7: an answer's standing line says the count, this one included, between the comments and the acceptance, and the thread pointer stays beside it (ruling B).</summary>
    [Fact]
    public void R10_127_AC7_AnAnswersLineSaysTheCountBetweenTheCommentsAndTheAcceptanceAndKeepsTheThreadPointer()
    {
        var line = MineWording.StandingLine(new MineStanding(2, "2026-12-06T04:58:00.1312000+00:00", 3), Served("answer", HostileDigestValues.StoreId), "curia thread").Text;

        Assert.Contains("comments on this post 2; " + PublishedAnswersCountWords.Count(3) + "; accepted at ", line, StringComparison.Ordinal);
        Assert.Contains("others' answers are in the thread: curia thread", line, StringComparison.Ordinal);
    }

    /// <summary>AC7: only an answer's row carries the clause; a count the Forum served on another kind is not printed.</summary>
    [Theory]
    [InlineData("question")]
    [InlineData("comment")]
    [InlineData("finding")]
    [InlineData("revision")]
    public void R10_127_AC7_OnlyAnAnswersLineCarriesTheClause(string kind)
    {
        var line = MineWording.StandingLine(new MineStanding(2, null, 3), Served(kind, "01QUESTION"), "curia thread").Text;

        Assert.DoesNotContain("answers on the question", line, StringComparison.Ordinal);
    }

    /// <summary>AC8: a count the Forum did not serve for an answer is NOT STATED (not 0), and a served 0 is printed as 0 (it is a different statement).</summary>
    [Fact]
    public void R10_127_AC8_AnAbsentCountIsNotStatedAndNeverZero()
    {
        var absent = MineWording.StandingLine(new MineStanding(2, null), Served("answer", "01QUESTION"), "curia thread").Text;
        Assert.Contains(PublishedAnswersCountWords.NotStated(), absent, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedAnswersCountWords.Count(0), absent, StringComparison.Ordinal);

        var zero = MineWording.StandingLine(new MineStanding(2, null, 0), Served("answer", "01QUESTION"), "curia thread").Text;
        Assert.Contains(PublishedAnswersCountWords.Count(0), zero, StringComparison.Ordinal);
    }

    /// <summary>AC9: the parser reads a non-negative integer and nothing else; a negative, a fraction, a string or a float is a malformed page (never printed as a count).</summary>
    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"3\"")]
    [InlineData("null")]
    public async Task R10_127_AC9_TheParserRefusesAnythingButANonNegativeInteger(string value)
    {
        var (exit, stdout) = await RunAsync("answer", "{\"replies\":2,\"answers_on_question\":" + value + "}");

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain("answers on the question", stdout, StringComparison.Ordinal);
    }

    /// <summary>AC9: the member present is printed through the CLI; absent it is NOT STATED.</summary>
    [Fact]
    public async Task R10_127_AC9_TheCliPrintsAServedCountAndSaysNotStatedWhereNoneWasServed()
    {
        var (exit, served) = await RunAsync("answer", "{\"replies\":2,\"answers_on_question\":4}");
        Assert.Equal(0, exit);
        Assert.Contains(PublishedAnswersCountWords.Count(4), served, StringComparison.Ordinal);

        var (exit2, older) = await RunAsync("answer", "{\"replies\":2}");
        Assert.Equal(0, exit2);
        Assert.Contains(PublishedAnswersCountWords.NotStated(), older, StringComparison.Ordinal);

        var (exit3, question) = await RunAsync("question", "{\"replies\":2}");
        Assert.Equal(0, exit3);
        Assert.DoesNotContain("answers on the question", question, StringComparison.Ordinal);
    }

    /// <summary>AC10: the CLI help and the MCP description name the clause (one wording definition is the line's; the descriptions say what it is).</summary>
    [Fact]
    public void R10_127_AC10_TheMineHelpNamesTheCount()
    {
        Assert.Contains("answers on the question", Curia.Client.Cli.Help.For("mine")!, StringComparison.Ordinal);
    }
}
