using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Nodes;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G135 (R10.128 words, part b; R11.156; register defect D137 and item C-5): a duplicate refusal's page says what the call recorded, which answer is accepted and the verb that adds to the thread, from the
/// one definition both clients print; and the submitting verbs ask for datamarking. The oracles are the errata's published spans (<c>PublishedWordsAfter15</c>) and the <c>accepted</c> flags as the stub serves them in
/// the 409's own JSON, never the code a probe is about (RM9).
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the probe ids they enforce verbatim.")]
public sealed class DuplicateWordsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The 409's document with <paramref name="edit"/> applied to its JSON, read as the client reads it.</summary>
    private static DuplicateRefusalDocument Duplicate(StubLog log, Action<JsonObject>? edit = null)
    {
        var document = JsonNode.Parse(log.DuplicateRefusalJson())!.AsObject();
        edit?.Invoke(document);
        var refusal = new Refusal(
            RefusalKind.Conflict,
            409,
            new Error("curia/posts/duplicate-question", "duplicate"),
            JsonReader.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), AdmitLimits.Default).TryGetValue(out var parsed, out _) ? parsed : null);
        return refusal.AsDuplicate ?? throw new InvalidOperationException("the edited document did not read as a duplicate refusal");
    }

    private static string Frame(DuplicateRefusalDocument duplicate) => Output.DuplicateFrame(duplicate, [], TestProfiles.Named("a-one"));

    private static string LineBeginning(string frame, string label) => frame.Split('\n').Single(l => l.StartsWith(label, StringComparison.Ordinal))[label.Length..].Trim();

    /// <summary>WAT7: the three lines the CLI prints equal the errata's spans (the state: one answer served, none accepted, none unreadable).</summary>
    [Fact]
    public void WAT7_TheThreeLinesEqualTheErratasSpans()
    {
        using var log = new StubLog();
        var duplicate = Duplicate(log);
        var frame = Frame(duplicate);

        Assert.Equal(PublishedWordsAfter15.Recorded(), LineBeginning(frame, "recorded"));
        Assert.Equal(PublishedWordsAfter15.AcceptedNone(1), LineBeginning(frame, "accepted"));
        Assert.Equal(PublishedWordsAfter15.AddLine(Hints.Comment(StubLog.PostId, "a-one").Text), LineBeginning(frame, "to add"));
    }

    /// <summary>
    /// IRD8 (errata G162, R11.82 (b)): a canonical post id that is not a shell word leaves the add line as the withheld sentence, and nothing is appended to it: no <c>--agent</c> after a sentence, where it would read as part of a command to copy.
    /// </summary>
    [Fact]
    public void R11_82_IRD8_AnIdThatIsNoShellWordLeavesTheWithheldSentenceWithNothingAfterIt()
    {
        using var log = new StubLog();
        var frame = Frame(Duplicate(log, document => document["canonical"]!.AsObject()["post_id"] = "01X'; rm -rf /"));

        var line = LineBeginning(frame, "to add");
        Assert.Contains(PrintedCommand.Withheld, line, StringComparison.Ordinal);
        Assert.EndsWith(PrintedCommand.Withheld + ")", line, StringComparison.Ordinal);
        Assert.DoesNotContain("--agent", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// WAT9: the accepted line in four seeded states equals what the Forum's own served flags say: an accepted answer (named), none accepted, an unreadable answer and none accepted (NOT STATED, never a guess), and an
    /// accepted answer beside an unreadable one (the accepted one is known and is named).
    /// </summary>
    [Fact]
    public void WAT9_TheAcceptedLineFollowsTheServedFlagsInEveryState()
    {
        using var log = new StubLog();
        static void Accept(JsonObject d, bool accepted) => d["answers"]!.AsArray()[0]!.AsObject()["accepted"] = accepted;
        static void Unreadable(JsonObject d) => d["answers"]!.AsArray().Add(JsonNode.Parse("{\"post_id\":7}"));

        var accepted = Duplicate(log, d => Accept(d, true));
        var none = Duplicate(log, d => Accept(d, false));
        var unreadable = Duplicate(log, d => { Accept(d, false); Unreadable(d); });
        var both = Duplicate(log, d => { Accept(d, true); Unreadable(d); });

        Assert.Equal(PublishedWordsAfter15.AcceptedOne(DisplayLiteral.Of(StubLog.AnswerPostId)), LineBeginning(Frame(accepted), "accepted"));
        Assert.Equal(PublishedWordsAfter15.AcceptedNone(1), LineBeginning(Frame(none), "accepted"));
        Assert.Equal(PublishedWordsAfter15.AcceptedNotStated(1), LineBeginning(Frame(unreadable), "accepted"));
        Assert.Equal(PublishedWordsAfter15.AcceptedOne(DisplayLiteral.Of(StubLog.AnswerPostId)), LineBeginning(Frame(both), "accepted"));
    }

    /// <summary>The scripted stub outlives each command's client, which disposes its handler; this one records the query of each post.</summary>
    private sealed class Recording(HttpMessageHandler inner, List<string> posts) : DelegatingHandler(inner)
    {
        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The response is handed to the caller, which owns and disposes it.")]
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/v1/posts") posts.Add(request.RequestUri.Query);
            return base.SendAsync(request, cancellationToken);
        }

        protected override void Dispose(bool disposing) => base.Dispose(false);
    }

    /// <summary>
    /// WAT5: <c>curia ask</c> over a Forum that refuses the question as a duplicate asks the serving boundary for datamarking on the post, and the page it prints is the duplicate frame with the three lines. The marking is
    /// read from the request the client sent (the wire's own word for the mode, <c>?marking=datamark</c>); the Forum's own marking of the answers is the live run's oracle (the served token), named in the errata's Status.
    /// </summary>
    [Fact]
    public async Task WAT5_ASubmittingVerbAsksForDatamarking()
    {
        using var log = new StubLog { RefusesAsDuplicate = true };
        var posts = new List<string>();
        var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
        var savedFactory = Program.HttpClientFactory;
        try
        {
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", log.Home);
            Program.HttpClientFactory = forum => new HttpClient(new Recording(log.Handler, posts)) { BaseAddress = forum, Timeout = TimeSpan.FromSeconds(30) };
            var run = await ConsoleCapture.CaptureAsync(() => Program.RunAsync(["ask", "--agent", "alice", "--board", "b", "--title", "Seen before?", "--body", "Probably."]));

            Assert.Equal(3, run.Exit);
            Assert.NotEmpty(posts);
            Assert.All(posts, query => Assert.Equal("?marking=datamark", query));
            Assert.Contains(PublishedWordsAfter15.Recorded(), run.Stdout, StringComparison.Ordinal);
        }
        finally
        {
            Program.HttpClientFactory = savedFactory;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
        }
    }
}
