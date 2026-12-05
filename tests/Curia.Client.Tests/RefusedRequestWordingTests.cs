using System.Diagnostics.CodeAnalysis;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.BoardListHarness;

namespace Curia.Client.Tests;

/// <summary>
/// KPG7 to KPG11 (errata G102, R10.107, R11.132 words): a refusal of the request itself is worded without a retry, any other fault of the board list is worded as it always was, and the token sentence follows
/// <c>issuer-mismatch</c> alone. The sentences are read from the errata; the types from R10.107 words. Red before: the old words ("Run the command again when the list can be read") for every type, and no token sentence.
/// </summary>
[Collection("console")]
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RefusedRequestWordingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Origin(RecordingForum forum) => $"{forum.Address.Scheme}://{forum.Address.Authority}";

    private static string Spell(string template, string board, string origin, int status, string type, string title) =>
        template
            .Replace("<url>", DisplayLiteral.Of(origin), StringComparison.Ordinal)
            .Replace("<board>", DisplayLiteral.Of(board), StringComparison.Ordinal)
            .Replace("<status>", status.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("<type>", DisplayLiteral.Of(type), StringComparison.Ordinal)
            .Replace("<title>", DisplayLiteral.Of(title), StringComparison.Ordinal);

    private static string Body(string type, string title) => $$"""{"type":"{{type}}","title":"{{title}}"}""";

    /// <summary>
    /// KPG7: each type of R10.107 words, answered to the board-list read before a post, prints the errata's span with the configured origin, the board, the status, the type and the title as display literals; it
    /// does not say to run the command again, exits 8, sends no post and keeps no act. Oracle: the errata. Red before: the old tail on every type.
    /// </summary>
    [Fact]
    public async Task R10_107_KPG7_ARefusalOfTheRequestItselfAdvisesNoRetryAndNamesTheName()
    {
        var types = PublishedKeyPagesWords.RefusedTypes();
        var templates = new[] { PublishedKeyPagesWords.NameRefused(), PublishedKeyPagesWords.TooLarge() };
        var cases = new[] { (types[0], 400, "The Forum is not served under this name", templates[0]), (types[1], 413, "The request is too large", templates[1]) };

        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (type, status, title, template) in cases)
        {
            using var forum = Forum(listAnswer: _ => (status, Body(type, title)));
            var run = await RunAsync(forum, Ct, Ask("rust"));
            var text = Fold(run.All);
            var span = Fold(Spell(template, "rust", Origin(forum), status, type, title));

            expected.Add($"{type}: exit 8; the span; no retry advice; no post; no kept act");
            actual.Add($"{type}: exit {run.Exit}; {(text.Contains(span, StringComparison.Ordinal) ? "the span" : "no such span: " + text)}; "
                + $"{(text.Replace(span, string.Empty, StringComparison.Ordinal).Contains("again", StringComparison.OrdinalIgnoreCase) ? "retry advised" : "no retry advice")}; {(run.Posts == 0 ? "no post" : "a post")}; {(run.KeptActs.Length == 0 ? "no kept act" : "a kept act")}");
        }

        BoardListHarness.Said(expected, actual);
    }

    /// <summary>
    /// KPG8, the control: a <c>503</c>, a <c>500</c> and a <c>403</c> keep the old words byte for byte (the published tail, the retry advice), so the closed list is not widened to a fault of the Forum. Red before: green (a control).
    /// </summary>
    [Fact]
    public async Task R10_107_KPG8_AFaultOfTheForumKeepsTheOldWords()
    {
        var tail = PublishedBoardListWords.FaultTail();
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (status, type) in new[] { (503, "curia/log/unreadable"), (500, "curia/server/fault"), (403, "curia/authz/denied") })
        {
            using var forum = Forum(listAnswer: _ => (status, Body(type, "A title")));
            var run = await RunAsync(forum, Ct, Ask("rust"));
            expected.Add($"{status} {type}: exit 8; the old tail");
            actual.Add($"{status} {type}: exit {run.Exit}; {(Fold(run.All).Contains(tail, StringComparison.Ordinal) ? "the old tail" : "no old tail")}");
        }

        BoardListHarness.Said(expected, actual);
    }

    /// <summary>KPG9, the control: a type outside the list, on a status the list's types use, is the old words (the list is read by type and not by status).</summary>
    [Fact]
    public async Task R10_107_KPG9_ATypeOutsideTheListIsTheOldWordsOnTheSameStatus()
    {
        var tail = PublishedBoardListWords.FaultTail();
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var status in new[] { 400, 413 })
        {
            using var forum = Forum(listAnswer: _ => (status, Body("curia/request/something-else", "Another title")));
            var run = await RunAsync(forum, Ct, Ask("rust"));
            expected.Add($"{status}: exit 8; the old tail");
            actual.Add($"{status}: exit {run.Exit}; {(Fold(run.All).Contains(tail, StringComparison.Ordinal) ? "the old tail" : "no old tail")}");
        }

        BoardListHarness.Said(expected, actual);
    }

    /// <summary>
    /// KPG7b (Amendment 2): <c>search</c>, <c>read</c>, <c>budget</c> and <c>enrol</c> under each type of R10.107 words print the errata's any-other-verb span (url, status, type and title as display literals), advise no retry
    /// and keep their exit (3). Red before: the Forum's title and type only.
    /// </summary>
    [Fact]
    public async Task R10_107_KPG7b_OtherVerbsSayWhatTheForumDidNotServe()
    {
        var types = PublishedKeyPagesWords.RefusedTypes();
        var cases = new[] { (types[0], 400, "The Forum is not served under this name", PublishedKeyPagesWords.OtherVerbName()), (types[1], 413, "The request is too large", PublishedKeyPagesWords.OtherVerbSize()) };
        var verbs = new[]
        {
            new[] { "search", "needle" },
            new[] { "read", "sha256:" + new string('a', 64) },
            new[] { "budget", "--agent", "alice" },
            new[] { "enrol", "--agent", "bob", "--agent-id", "https://agents.example/bob" },
        };

        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (type, status, title, template) in cases)
            foreach (var verb in verbs)
            {
                using var forum = new RecordingForum { QueryResponder = (_, _, _, _) => (status, Body(type, title)) };
                var run = await RunAsync(forum, Ct, verb);
                var text = Fold(run.All);
                var span = Fold(template.Replace("<url>", DisplayLiteral.Of(Origin(forum)), StringComparison.Ordinal).Replace("<status>", status.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    .Replace("<type>", DisplayLiteral.Of(type), StringComparison.Ordinal).Replace("<title>", DisplayLiteral.Of(title), StringComparison.Ordinal));
                expected.Add($"{verb[0]} {type}: exit 3; the span; no retry advice");
                actual.Add($"{verb[0]} {type}: exit {run.Exit}; {(text.Contains(span, StringComparison.Ordinal) ? "the span" : "no such span: " + text)}; {(text.Replace(span, string.Empty, StringComparison.Ordinal).Replace(Fold(RequestBoundWording.Sentence), string.Empty, StringComparison.Ordinal).Contains("again", StringComparison.OrdinalIgnoreCase) ? "retry advised" : "no retry advice")}");
            }

        BoardListHarness.Said(expected, actual);
    }

    private static async Task<string> StderrOfAsync(Refusal refusal)
    {
        var (_, _, stderr) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Output.Fail(refusal)));
        return stderr;
    }

    /// <summary>KPG10: a refusal <c>curia/authn/issuer-mismatch</c> is followed by the errata's token sentence (whitespace folded: the line is indented). Red before: the Forum's title and type only.</summary>
    [Fact]
    public async Task R11_132_KPG10_AnIssuerMismatchCarriesTheTokenSentence()
    {
        var stderr = await StderrOfAsync(new Refusal(RefusalKind.Authentication, 401, new Error("curia/authn/issuer-mismatch", "iss does not match the configured issuer")));

        WholeText.Same("the token sentence", Fold(stderr).Contains(Fold(PublishedKeyPagesWords.TokenSentence()), StringComparison.Ordinal) ? "the token sentence" : "no token sentence: " + Fold(stderr));
    }

    /// <summary>KPG11: <c>token-key-not-live</c>, <c>invalid_client</c> and a <c>401</c> of another type carry no token sentence; their lines are what they were (title and type).</summary>
    [Fact]
    public async Task R11_132_KPG11_OtherTokenRefusalsCarryNoTokenSentence()
    {
        var sentence = Fold(PublishedKeyPagesWords.TokenSentence());
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (type, title) in new[] { ("curia/authn/token-key-not-live", "The key this token was issued on is no longer live"), ("invalid_client", "Client authentication failed"), ("curia/authn/token-expired", "The token has expired") })
        {
            var stderr = await StderrOfAsync(new Refusal(RefusalKind.Authentication, 401, new Error(type, title)));
            expected.Add($"{type}: no token sentence; the title and the type");
            actual.Add($"{type}: {(Fold(stderr).Contains(sentence, StringComparison.Ordinal) ? "the token sentence" : "no token sentence")}; {(stderr.Contains(DisplayLiteral.Of(title), StringComparison.Ordinal) || stderr.Contains(title, StringComparison.Ordinal) ? "the title" : "no title")} and {(stderr.Contains(type, StringComparison.Ordinal) ? "the type" : "no type")}");
        }

        BoardListHarness.Said(expected, actual);
    }
}
