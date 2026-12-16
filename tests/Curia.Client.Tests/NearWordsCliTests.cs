using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;
using static Curia.Client.Tests.ConsoleCapture;

namespace Curia.Client.Tests;

/// <summary>
/// R10.129 (errata G136), NQR3, NQR8, NQR9 and NQR11 in <c>curia</c> and in the parser: a question's and a finding's receipt prints the near-duplicate line in each state the Forum can leave it in, in the published
/// words, a receipt that said nothing prints <c>NOT STATED</c>, no title or text a Forum plants beside the member is printed, and a number that is not a whole number of basis points is a malformed receipt.
///
/// <para><b>Oracles.</b> Every line is built from the errata's R10.129 words (<see cref="PublishedNearWords"/>), with the ids a display literal; the receipt is a recorder's (<see cref="RecordingForum.Responder"/>) and
/// the command is the real <c>curia</c> in a child process. No expected line is copied from the code.</para>
/// </summary>
[Collection("console")]
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class NearWordsCliTests
{
    private const string NearId = "01HXNQR8NEARPOST00000000A";
    private const string NearDigest = "sha256:0000000000000000000000000000000000000000000000000000000000000001";
    private const string Model = "bge-small-en-v1.5@1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Annotated(string extra = "") =>
        $$"""{"state":"annotated","model":"{{Model}}","post_id":"{{NearId}}","digest":"{{NearDigest}}","cosine_bp":8841,"annotate_cosine_bp":8500{{extra}}}""";

    private static string None => $$"""{"state":"none","model":"{{Model}}","annotate_cosine_bp":8500}""";

    private static string NotRun => $$"""{"state":"not_run","model":"{{Model}}"}""";

    private static string Receipt(string digest, string? nearJson) =>
        $$"""{"post_id":"01HXNQR8RECEIPT000000000","digest":"{{digest}}","server_ts":"1970-01-01T00:00:00.0000000+00:00","risk_flags":[],"vector_index":"indexed","board_new":false{{(nearJson is null ? string.Empty : ",\"near_duplicate\":" + nearJson)}}}""";

    /// <summary>The receipt as the client's JSON reader reads it, or the type of the reader's own refusal (a fraction is refused here, before the receipt parser sees it).</summary>
    private static string ReadAs(string json)
    {
        var parsed = JsonReader.Parse(Encoding.UTF8.GetBytes(json), ClientJson.Limits);
        if (!parsed.TryGetValue(out var value, out var error)) return $"refused by the reader ({error!.Type})";
        return Described(ForumDocuments.ReadReceipt(Assert.IsType<JsonValue.Object>(value)));
    }

    private static void Said(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var (e, a) = (string.Join(" | ", expected), string.Join(" | ", actual));
        if (!string.Equals(e, a, StringComparison.Ordinal)) throw new Xunit.Sdk.XunitException($"Expected: {e}{Environment.NewLine}Actual:   {a}");
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> PostAsync(string verb, string? nearJson)
    {
        using var forum = new RecordingForum
        {
            Boards = ["rust"],
            Responder = (method, path, body) => method == "POST" && path == "/v1/posts" && ReceivedAct.IsSubmission(body)
                ? (201, Receipt(ReceivedAct.DigestOf(body), nearJson))
                : null,
        };
        var home = CuriaCli.NewHome(forum.Address);
        try
        {
            string[] argv = verb is "ask" or "finding"
                ? [verb, "--agent", "alice", "--board", "rust", "--title", "A title", "--body", "A body", "--forum", forum.Address.ToString()]
                : [verb, "--agent", "alice", "--board", "rust", "--parent", "01ARZ3NDEKTSV4RRFFQ69G5FAV", "--body", "A body", "--forum", forum.Address.ToString()];
            return await CuriaCli.RunAsync(home, Ct, argv);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static string[] Lines(string stdout) => stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string NearLine(string stdout) =>
        Lines(stdout).FirstOrDefault(l => l.StartsWith("near_duplicate", StringComparison.Ordinal)) ?? "(no near_duplicate line)";

    private static (string Json, string Line)[] Rows(string kind)
    {
        var id = DisplayLiteral.Of(NearId);
        return
        [
            (Annotated(), PublishedNearWords.Annotated(id, kind, 8841, 8500, DisplayLiteral.Of(Model), PublishedNearWords.CliRead(NearId))),
            (None, PublishedNearWords.None(kind, 8500, DisplayLiteral.Of(Model))),
            (NotRun, PublishedNearWords.NotRun(kind, DisplayLiteral.Of(Model))),
        ];
    }

    /// <summary>
    /// NQR8, <c>curia ask</c> and <c>curia finding</c>. Each state's line is the errata's span with the Forum's values filled in, the line right after the <c>board_new</c> line, and a receipt with no member prints <c>NOT STATED</c>.
    /// NQR3 (the client half): the not-run receipt prints <c>NOT RUN</c> and carries no sentence of the none line.
    /// </summary>
    [Fact]
    public async Task R10_129_NQR8_AQuestionAndAFindingPrintTheNearLineInEveryStateInThePublishedWords()
    {
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var (verb, kind) in new[] { ("ask", "question"), ("finding", "finding") })
        {
            var rows = Rows(kind).Append((null!, PublishedNearWords.NotStated()));
            foreach (var (json, line) in rows)
            {
                var (exit, stdout, stderr) = await PostAsync(verb, json);
                var lines = Lines(stdout);
                var boardNewAt = Array.FindIndex(lines, l => l.StartsWith("board_new", StringComparison.Ordinal));
                expected.Add($"{verb} {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: exit 0, the line after board_new is: {line}");
                actual.Add($"{verb} {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: exit {exit}, the line after board_new is: {(boardNewAt >= 0 && boardNewAt + 1 < lines.Length ? lines[boardNewAt + 1] : "(none) stderr: " + stderr)}");
            }
        }

        Said(expected, actual);
    }

    /// <summary>NQR3 (client half). A not-run receipt prints NOT RUN and never the none line's words or the paraphrase sentence's claim that nothing was found.</summary>
    [Fact]
    public async Task R10_129_NQR3_ANotRunReceiptPrintsNotRunAndNotTheNoneLine()
    {
        var (exit, stdout, _) = await PostAsync("ask", NotRun);
        var line = NearLine(stdout);
        Said(
            ["exit 0", "NOT RUN, no 'reached', no paraphrase sentence"],
            [$"exit {exit}", line.Contains("NOT RUN", StringComparison.Ordinal) && !line.Contains("reached", StringComparison.Ordinal) && !stdout.Contains(PublishedNearWords.ParaphraseSentence(), StringComparison.Ordinal) ? "NOT RUN, no 'reached', no paraphrase sentence" : line]);
    }

    /// <summary>NQR8, the other kinds. <c>curia answer</c> and <c>curia comment</c> print no near line even where the receipt carries the member.</summary>
    [Fact]
    public async Task R10_129_NQR8_AnAnswerAndACommentPrintNoNearLine()
    {
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var verb in new[] { "answer", "comment" })
        {
            var (exit, stdout, _) = await PostAsync(verb, Annotated());
            expected.Add($"{verb}: exit 0, no near_duplicate line");
            actual.Add($"{verb}: exit {exit}, {(stdout.Contains("near_duplicate", StringComparison.Ordinal) ? "a near_duplicate line" : "no near_duplicate line")}");
        }

        Said(expected, actual);
    }

    /// <summary>
    /// NQR9 (client half). A Forum that plants a title and a body beside the member (an added member, and an added member of the object itself) has none of it printed: the line holds the id, the measures and the model, and
    /// the distinctive strings are in no byte of the output.
    /// </summary>
    [Fact]
    public async Task R10_129_NQR9_NoTitleOrTextAPostIsPlantedWithIsPrinted()
    {
        const string Title = "Zanzibar-title-4f9c1d";
        const string Body = "Quokka-body-71aa30";
        var (exit, stdout, stderr) = await PostAsync("ask", Annotated(",\"title\":\"" + Title + "\",\"body\":\"" + Body + "\""));

        Assert.True(exit == 0, stderr);
        Said(
            ["exit 0", "neither planted string is printed", "the annotated line is printed"],
            [$"exit {exit}", stdout.Contains(Title, StringComparison.Ordinal) || stdout.Contains(Body, StringComparison.Ordinal) || stderr.Contains(Title, StringComparison.Ordinal) ? "a planted string is printed" : "neither planted string is printed", NearLine(stdout).Contains("annotated", StringComparison.Ordinal) ? "the annotated line is printed" : NearLine(stdout)]);
    }

    private static string Described(Result<PostReceipt> read) =>
        read.TryGetValue(out var receipt, out var error)
            ? $"read as {(receipt!.NearDuplicate is { } n ? $"{n.State} {n.CosineBp?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}" : "NOT STATED")}"
            : $"malformed ({error!.Type})";

    /// <summary>
    /// NQR11, and R11.157's parse. The three states and an absent member are read; a state of another spelling, a member missing from its state, a string, a boolean, null, an array, and a number that is not a whole number of
    /// basis points from 0 to 10000 (a fraction, a negative, one over 10000) are each a malformed receipt and never a state the client picked.
    /// </summary>
    [Fact]
    public void R11_157_NQR11_TheReceiptReaderIsStrictAboutNearDuplicate()
    {
        string With(string nearJson) => Receipt("sha256:" + new string('a', 64), nearJson);
        var rows = new (string Name, string Receipt, string Expected)[]
        {
            ("absent", Receipt("sha256:" + new string('a', 64), null), "read as NOT STATED"),
            ("annotated", With(Annotated()), "read as Annotated 8841"),
            ("none", With(None), "read as None -"),
            ("not_run", With(NotRun), "read as NotRun -"),
            ("a fractional cosine", With(Annotated().Replace("8841", "8841.5", StringComparison.Ordinal)), "refused by the reader (curia/admit/non-integer-number)"),
            ("a negative cosine", With(Annotated().Replace("8841", "-1", StringComparison.Ordinal)), "malformed"),
            ("a cosine over 10000", With(Annotated().Replace("8841", "10001", StringComparison.Ordinal)), "malformed"),
            ("a string cosine", With(Annotated().Replace("8841", "\"8841\"", StringComparison.Ordinal)), "malformed"),
            ("a fractional line", With(None.Replace("8500", "8500.25", StringComparison.Ordinal)), "refused by the reader (curia/admit/non-integer-number)"),
            ("an unknown state", With(None.Replace("\"none\"", "\"maybe\"", StringComparison.Ordinal)), "malformed"),
            ("annotated without an id", With(Annotated().Replace("\"post_id\":\"" + NearId + "\",", string.Empty, StringComparison.Ordinal)), "malformed"),
            ("annotated without a cosine", With(Annotated().Replace("\"cosine_bp\":8841,", string.Empty, StringComparison.Ordinal)), "malformed"),
            ("none without its line", With(None.Replace(",\"annotate_cosine_bp\":8500", string.Empty, StringComparison.Ordinal)), "malformed"),
            ("a model-less member", With(NotRun.Replace("\"model\":\"" + Model + "\"", "\"x\":1", StringComparison.Ordinal)), "malformed"),
            ("a string", With("\"annotated\""), "malformed"),
            ("a boolean", With("true"), "malformed"),
            ("null", With("null"), "malformed"),
            ("an array", With("[]"), "malformed"),
        };

        Said(
            rows.Select(r => $"{r.Name}: {r.Expected}"),
            rows.Select(r => { var read = ReadAs(r.Receipt); return $"{r.Name}: {(r.Expected == "malformed" && read.StartsWith("malformed", StringComparison.Ordinal) ? "malformed" : read)}"; }));
    }

    /// <summary>
    /// NQR11, the integer on the wire. A cosine with a fraction is refused by the reader (<c>curia/admit/non-integer-number</c>), as every number of every response is (the rows of the reader test above). A whole-valued double
    /// (<c>8841.0</c>) is read as the integer by that reader and so by the receipt parser: the Forum never writes one (R6.33), and the parser is not stricter than the rest of the client. Recorded so that the order's "a double is
    /// refused" is stated as it holds.
    /// </summary>
    [Fact]
    public void R11_157_NQR11_AWholeValuedDoubleIsReadLikeEveryOtherNumberOfTheClient()
    {
        var read = ReadAs(Receipt("sha256:" + new string('a', 64), Annotated().Replace("8841", "8841.0", StringComparison.Ordinal)));
        Said(["8841.0: read as Annotated 8841"], [$"8841.0: {read}"]);
    }

    /// <summary>
    /// R11.157's second half: a malformed member is a malformed receipt, not an act refused. The post is recorded (the Forum answered 201), and <c>curia ask</c> exits 8 saying the answer could not be read; it never prints a
    /// near line that the receipt did not state.
    /// </summary>
    [Fact]
    public async Task R11_157_NQR8_AMalformedMemberIsAMalformedReceiptAndNeverALine()
    {
        var (exit, stdout, stderr) = await PostAsync("ask", Annotated().Replace("8841", "\"high\"", StringComparison.Ordinal));
        Said(
            ["a non-zero exit, no near_duplicate line, a stderr that says the receipt was malformed"],
            [$"{(exit == 0 ? "exit 0" : "a non-zero exit")}, {(stdout.Contains("near_duplicate", StringComparison.Ordinal) ? "a near_duplicate line" : "no near_duplicate line")}, {(stderr.Contains("malformed", StringComparison.OrdinalIgnoreCase) ? "a stderr that says the receipt was malformed" : "stderr: " + stderr)}"]);
    }

    /// <summary>A kept question or finding, planted as a host leaves one after a send that was not answered, sent by <c>curia resend</c> to a recorder whose receipt carries the given member.</summary>
    private static async Task<(int Exit, string Stdout, string Stderr)> ResendAsync(string kind, string? nearJson)
    {
        using var forum = new RecordingForum
        {
            Responder = (method, path, body) => method == "POST" && path == "/v1/posts" && ReceivedAct.IsSubmission(body)
                ? (201, Receipt(ReceivedAct.DigestOf(body), nearJson))
                : null,
        };
        var home = CuriaCli.NewHome(forum.Address);
        try
        {
            var store = new ProfileStore(home);
            Assert.True(store.Load("alice").TryGetValue(out var agent, out var loadError), loadError?.Type);
            using (agent)
            {
                var draft = new PostDraft { Kind = kind == "question" ? PostKind.Question : PostKind.Finding, Board = "rust", Title = "A title", Body = "A kept body" };
                Assert.True(SubmissionBuilder.Build(agent!, draft, DateTimeOffset.UtcNow).TryGetValue(out var signed, out var error), error?.Type);
                KeptActFiles.Plant(Path.Combine(store.DirectoryFor("alice"), "acts"), signed!, kind, forum.Address.ToString().TrimEnd('/'), agent!.Profile.AgentId, attempts: 1, lastAnswer: "503", board: "rust");

                return await CuriaCli.RunAsync(home, Ct, ["resend", signed.PrefixedDigest, "--agent", "alice", "--forum", forum.Address.ToString()]);
            }
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>NQR8, the resend. <c>curia resend</c> of a kept question and of a kept finding prints the same line in every state, from the same definition as the first send's.</summary>
    [Fact]
    public async Task R10_129_NQR8_AResendPrintsTheSameLineInEveryState()
    {
        var expected = new List<string>();
        var actual = new List<string>();
        foreach (var kind in new[] { "question", "finding" })
        {
            foreach (var (json, line) in Rows(kind).Append((null!, PublishedNearWords.NotStated())))
            {
                var (exit, stdout, stderr) = await ResendAsync(kind, json);
                expected.Add($"resend {kind} {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: exit 0, {line}");
                actual.Add($"resend {kind} {json?[..Math.Min(json.Length, 24)] ?? "(no member)"}: exit {exit}, {(exit == 0 ? NearLine(stdout) : stderr)}");
            }
        }

        Said(expected, actual);
    }
}
