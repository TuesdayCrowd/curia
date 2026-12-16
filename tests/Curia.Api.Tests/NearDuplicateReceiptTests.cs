using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Search;
using Curia.Tests.Shared;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;
using static Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// R8.101 (errata G136), NQR1 to NQR7, NQR9, NQR10 and NQR12, on the production Forum over a real Postgres: the <c>201</c> of a question and of a finding carries <c>near_duplicate</c> in three states, naming the post the
/// stored annotation names; no other kind carries it; the confirm path answers it; a post withheld before the ask is never named; no title or text is in the receipt; the write path's plan counts are what RS4 records; and the
/// receipt's cosine is the refusal's for the same pair.
///
/// <para><b>Oracles.</b> The stored annotation is read from the <c>events</c> table by SQL and never from the response; the expected post is the one the test made nearer; the texts' cosines under the test adapter are
/// computed by the adapter itself before each row runs (a fixture that does not land in its band fails by name, not by a wrong comparison); the counts are a counting <see cref="IEventReader"/> over the host's own.</para>
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class NearDuplicateReceiptTests(ConfirmFixture forum) : IClassFixture<ConfirmFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Title = "Certificate pinning";

    private static readonly string[] Words = "how should a mobile client rotate a pinned leaf certificate without bricking installed apps in production".Split(' ');

    /// <summary>The base question's body with the words at the given positions replaced.</summary>
    private static string BodyWith(params (int Position, string With)[] swaps)
    {
        var words = Words.ToArray();
        foreach (var (position, with) in swaps) words[position] = with;
        return string.Join(' ', words);
    }

    /// <summary>The text the Forum embeds for a question of <see cref="Title"/>, <paramref name="body"/> and the default tag.</summary>
    private static string Embedded(string body) => Title + "\n" + body + "\njcs";

    private static double Cosine(string a, string b)
    {
        Assert.True(HashedNGramEmbedding.Embed(a).TryGetValue(out var va, out _));
        Assert.True(HashedNGramEmbedding.Embed(b).TryGetValue(out var vb, out _));
        return HashedNGramEmbedding.Cosine(va, vb);
    }

    /// <summary>The base question, the nearer candidate (cosine 0.932: annotated, below the refusal's 0.94) and the farther one (0.858: annotated).</summary>
    private static readonly string BaseBody = BodyWith();

    private static readonly string NearBody = BodyWith((1, "cache"), (4, "vacuum"));

    private static readonly string FarBody = BodyWith((2, "socket"), (5, "queue"), (8, "index"), (11, "shard"));

    /// <summary>Fails by name when a fixture text does not land where the row needs it: the bands are the Forum's (annotate at 0.85, refuse at 0.94 with the overlap floor 0.5).</summary>
    private static void PreconditionOfTheScene()
    {
        var near = Cosine(Embedded(BaseBody), Embedded(NearBody));
        var far = Cosine(Embedded(BaseBody), Embedded(FarBody));
        var between = Cosine(Embedded(NearBody), Embedded(FarBody));
        Assert.True(near is >= 0.85 and < 0.94 && far is >= 0.85 and < 0.94 && near > far && between < 0.85,
            $"NOT REACHED: the fixture's cosines are near {near:0.000}, far {far:0.000}, near-to-far {between:0.000}");
    }

    private static byte[] QuestionWire(SceneActor actor, string board, string body, DateTimeOffset now) => actor.Agent.SignQuestion(board, body, Title, now);

    private static string NearOf(Sent sent)
    {
        if (sent.Status != 201) return $"(refused {sent.Says})";
        using var json = JsonDocument.Parse(sent.Body);
        return json.RootElement.TryGetProperty("near_duplicate", out var member) ? member.GetRawText() : "(absent)";
    }

    private static JsonElement NearMember(Sent sent)
    {
        using var json = JsonDocument.Parse(sent.Body);
        return json.RootElement.TryGetProperty("near_duplicate", out var member) ? member.Clone() : default;
    }

    private static string Text(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "(absent)";

    private static string Number(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "(absent)";

    /// <summary>The stored annotation of the post that bears <paramref name="digest"/>, read from the table: the digest it names, the cosine in millionths and the model, or null where the payload holds none.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "A constant statement; the digest is bound as a parameter.")]
    private async Task<(string Of, long Micro, string Model)?> StoredAnnotationAsync(string digest)
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT payload->'possible_duplicate'->>'of', payload->'possible_duplicate'->>'cosine_micro', payload->'possible_duplicate'->>'model' FROM events WHERE event_type = 'post.accepted' AND payload->>'digest' = @digest;", admin);
        command.Parameters.AddWithValue("digest", digest);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        if (!await reader.ReadAsync(Ct) || await reader.IsDBNullAsync(0, Ct)) return null;
        return (reader.GetString(0), long.Parse(reader.GetString(1), CultureInfo.InvariantCulture), reader.GetString(2));
    }

    /// <summary>The id of the post that bears <paramref name="digest"/>, read from the table.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "A constant statement; the digest is bound as a parameter.")]
    private async Task<string> PostIdOfAsync(string digest)
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT payload->>'post_id' FROM events WHERE event_type = 'post.accepted' AND payload->>'digest' = @digest;", admin);
        command.Parameters.AddWithValue("digest", digest);
        return (string?)await command.ExecuteScalarAsync(Ct) ?? "(no event)";
    }

    private async Task<Sent> AskAsync(SceneActor actor, string board, string body) =>
        await SendAsync(forum, actor, QuestionWire(actor, board, body, forum.Now), cancellationToken: Ct);

    /// <summary>The two candidates on a board, the farther first: both accepted, neither annotated against the other.</summary>
    private async Task<(Sent Far, Sent Near)> CandidatesAsync(string board)
    {
        PreconditionOfTheScene();
        var far = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr-far", Ct), board, FarBody);
        var near = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr-near", Ct), board, NearBody);
        Assert.True(far.Status == 201 && near.Status == 201, $"NOT REACHED: the candidates were answered {far.Says} and {near.Says}");
        return (far, near);
    }

    /// <summary>
    /// NQR1. Two candidates on a board, one nearer: asking the base question near both is <c>201</c> with <c>near_duplicate</c> <c>annotated</c>, its <c>post_id</c> and <c>digest</c> the <b>nearer</b> candidate's and the same
    /// as the stored annotation's, which SQL reads (not the endpoint); the cosine is the stored one in basis points; the line is 8500 and the model the test adapter's. The scene has two candidates on purpose: with one, a route that
    /// took the first it found would pass (FNQR2).
    /// </summary>
    [Fact]
    public async Task R8_101_NQR1_TheReceiptNamesTheNearerOfTwoCandidatesAndTheStoredAnnotationAgrees()
    {
        var board = Board();
        var (far, near) = await CandidatesAsync(board);
        var asked = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr1", Ct), board, BaseBody);
        var stored = asked.Digest is null ? null : await StoredAnnotationAsync(asked.Digest);
        var member = asked.Status == 201 ? NearMember(asked) : default;
        var storedId = stored is { } s ? await PostIdOfAsync(s.Of) : "(no annotation)";

        Said(
            [
                "201 annotated",
                $"post_id {near.PostId} (the nearer; the farther is {far.PostId})",
                $"digest {near.Digest}",
                "the stored annotation names the same digest and the same post, read by SQL",
                "cosine_bp the stored cosine in basis points",
                "annotate_cosine_bp 8500 and model hashed-ngram@1",
            ],
            [
                $"{asked.Status} {(asked.Status == 201 ? Text(member, "state") : asked.Says)}",
                $"post_id {(asked.Status == 201 ? Text(member, "post_id") : "n/a")} (the nearer; the farther is {far.PostId})",
                $"digest {(asked.Status == 201 ? Text(member, "digest") : "n/a")}",
                stored is { } st && st.Of == (asked.Status == 201 ? Text(member, "digest") : string.Empty) && storedId == (asked.Status == 201 ? Text(member, "post_id") : string.Empty)
                    ? "the stored annotation names the same digest and the same post, read by SQL"
                    : $"the stored annotation is {(stored is null ? "absent" : stored.ToString())} and names post {storedId}",
                stored is { } sc && asked.Status == 201 && Number(member, "cosine_bp") == ((int)Math.Round(sc.Micro / 100.0, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)
                    ? "cosine_bp the stored cosine in basis points"
                    : $"cosine_bp {(asked.Status == 201 ? Number(member, "cosine_bp") : "n/a")} against stored {stored?.Micro}",
                $"annotate_cosine_bp {(asked.Status == 201 ? Number(member, "annotate_cosine_bp") : "n/a")} and model {(asked.Status == 201 ? Text(member, "model") : "n/a")}",
            ]);
    }

    /// <summary>
    /// NQR2. Nothing near: <c>none</c>, with the line and the model and no cosine, no id and no digest; the stored event holds no <c>possible_duplicate</c> (SQL). Rows: the first question of a board (no candidate at all) and a question
    /// on a board whose one candidate is far under the line (the check looked and found none).
    /// </summary>
    [Fact]
    public async Task R8_101_NQR2_NothingNearIsNoneWithTheLineAndNoAnnotationIsStored()
    {
        var firstBoard = Board();
        var first = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr2a", Ct), firstBoard, BaseBody);
        var farBoard = Board();
        var unrelated = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr2b", Ct), farBoard, Unrelated());
        var looked = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr2c", Ct), farBoard, BaseBody);

        string Describe(Sent sent) => sent.Status == 201 ? $"{NearOf(sent)} stored:{(StoredAnnotationAsync(sent.Digest!).GetAwaiter().GetResult() is null ? "no annotation" : "an annotation")}" : sent.Says;
        const string Expected = """{"state":"none","model":"hashed-ngram@1","annotate_cosine_bp":8500} stored:no annotation""";
        Said(
            ["the first question of a board: " + Expected, "the one candidate far under the line: " + Expected, "(the candidate was accepted: 201)"],
            ["the first question of a board: " + Describe(first), "the one candidate far under the line: " + Describe(looked), $"(the candidate was accepted: {unrelated.Status})"]);
    }

    /// <summary>
    /// NQR4 (the refusal is unchanged). An exact repeat of another author's question is still refused <c>409</c> as <c>curia/posts/duplicate-question</c>, with no <c>near_duplicate</c> member, and it spends no posting slot:
    /// the refused author's next, unrelated question is accepted with the budget at 1 used. An exact repeat by the same author is the <c>409 already-recorded</c> and carries none.
    /// </summary>
    [Fact]
    public async Task R8_101_NQR4_AnExactRepeatIsStillRefusedWithTheSameBodyAndSpendsNoSlot()
    {
        var board = Board();
        var first = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr4a", Ct), board, BaseBody);
        var repeater = await AcceptedAnswerScene.EnrolAsync(forum, "nqr4b", Ct);
        var refused = await AskAsync(repeater, board, BaseBody);
        var next = await AskAsync(repeater, board, Unrelated());
        using var nextJson = JsonDocument.Parse(next.Body);
        var used = next.Status == 201 ? nextJson.RootElement.GetProperty("budget").GetProperty("used").GetInt32() : -1;
        using var refusedJson = JsonDocument.Parse(refused.Body);
        var members = string.Join(" ", refusedJson.RootElement.EnumerateObject().Select(m => m.Name).Order(StringComparer.Ordinal));

        Said(
            ["first 201", "the repeat 409 curia/posts/duplicate-question", "members: answers canonical detail override similarity title type", "no near_duplicate", "the next question 201 with budget used 1"],
            [$"first {first.Status}", $"the repeat {refused.Says}", $"members: {members}", refused.Body.Contains("near_duplicate", StringComparison.Ordinal) ? "a near_duplicate" : "no near_duplicate", $"the next question {next.Status} with budget used {used}"]);
    }

    /// <summary>NQR5. An answer, a comment, a revision, a vote, a verification and a flag, each accepted, carry no <c>near_duplicate</c> (a control: green with the member absent).</summary>
    [Fact]
    public async Task R8_101_NQR5_NoOtherKindCarriesTheMember()
    {
        var board = Board();
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "nqr5a", Ct);
        var answerer = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var voter = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(asker, board, BaseBody);
        var answer = await SendAsync(forum, answerer, answerer.Agent.SignAnswer(board, BaseBody, question.PostId ?? "none", forum.Now), cancellationToken: Ct);
        var comment = await SendAsync(forum, answerer, answerer.Agent.Sign(PostKind.Comment, board, BaseBody + " again", null, question.PostId ?? "none", forum.Now), cancellationToken: Ct);
        var revision = await SendAsync(forum, asker, asker.Agent.SignRevision(board, "Corrected " + Unrelated(), question.PostId ?? "none", question.Digest, forum.Now), cancellationToken: Ct);
        var vote = await SendAsync(forum, voter, voter.Agent.SignVote(board, answer.Digest ?? "none", forum.Now), cancellationToken: Ct);
        var verification = await SendAsync(forum, voter, voter.Agent.SignVerification(board, answer.Digest ?? "none", "reproduced", forum.Now), cancellationToken: Ct);

        var flagToken = await voter.Dpop.GetTokenAsync(forum.Client, TokenEndpoint, forum.Now, Ct);
        using var flagged = await voter.Dpop.PostAsync(forum.Client, $"http://localhost/v1/posts/{answer.PostId}/flags", flagToken,
            """{"kind":"incorrect","rationale":"The premise is wrong."}"""u8.ToArray(), forum.Now, Ct, contentType: "application/json");
        var flagBody = await flagged.Content.ReadAsStringAsync(Ct);

        Said(
            ["question: (a member)", "answer: (absent)", "comment: (absent)", "revision: (absent)", "vote: (absent)", "verification: (absent)", "flag: 201 with no near_duplicate"],
            [$"question: {(NearOf(question) is "(absent)" ? "(absent)" : "(a member)")}", $"answer: {NearOf(answer)}", $"comment: {NearOf(comment)}", $"revision: {NearOf(revision)}", $"vote: {NearOf(vote)}", $"verification: {NearOf(verification)}",
                $"flag: {(int)flagged.StatusCode} with {(flagBody.Contains("near_duplicate", StringComparison.Ordinal) ? "a near_duplicate" : "no near_duplicate")}"]);
    }

    /// <summary>
    /// NQR6. The confirm path (errata G55, R8.84): a question whose append commits and then throws is answered <c>201</c> composed from the log, and its <c>near_duplicate</c> is the one an ordinary ask of the same scene gets:
    /// <c>annotated</c>, the nearer candidate's id and digest.
    /// </summary>
    [Fact]
    public async Task R8_101_NQR6_TheConfirmedReceiptCarriesTheSameMember()
    {
        await using var host = forum.NewHost();
        var board = Board();
        var (_, near) = await CandidatesAsync(board);
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "nqr6", Ct);
        var token = await asker.Dpop.GetTokenAsync(host.Client, TokenEndpoint, forum.Now, Ct);
        var wire = QuestionWire(asker, board, BaseBody, forum.Now);

        host.Store.Arm(EventStoreFault.AppendThenThrow);
        Sent confirmed;
        try
        {
            confirmed = await SendViaAsync(forum, host.Client, asker, wire, token, Ct);
        }
        finally
        {
            host.Store.Disarm();
        }

        var member = confirmed.Status == 201 ? NearMember(confirmed) : default;
        Said(
            $"201 annotated naming {near.PostId} and {near.Digest}",
            $"{confirmed.Status} {(confirmed.Status == 201 ? Text(member, "state") : confirmed.Says)} naming {(confirmed.Status == 201 ? Text(member, "post_id") : "n/a")} and {(confirmed.Status == 201 ? Text(member, "digest") : "n/a")}");
    }

    /// <summary>
    /// NQR7. A post that moderation withheld <b>before</b> the ask is never named: with the nearer candidate withheld the receipt names the farther one; with both withheld it says <c>none</c>. The control, the nearer served,
    /// names the nearer and comes first.
    /// </summary>
    [Fact]
    public async Task R8_101_NQR7_APostWithheldBeforeTheAskIsNeverNamed()
    {
        var board = Board();
        var (far, near) = await CandidatesAsync(board);
        var control = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr7a", Ct), board, BaseBody);
        await forum.WithholdAsync(near.PostId!, Ct);
        if (control.PostId is not null) await forum.WithholdAsync(control.PostId, Ct);
        var onlyFar = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr7b", Ct), board, BaseBody);
        await forum.WithholdAsync(far.PostId!, Ct);
        if (onlyFar.PostId is not null) await forum.WithholdAsync(onlyFar.PostId, Ct);
        var noneServed = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr7c", Ct), board, BaseBody);

        string Named(Sent sent) => sent.Status != 201 ? sent.Says : $"{Text(NearMember(sent), "state")} {Text(NearMember(sent), "post_id")}";
        Said(
            [$"the nearer served: annotated {near.PostId}", $"the nearer withheld: annotated {far.PostId}", "none served: none (absent)"],
            [$"the nearer served: {Named(control)}", $"the nearer withheld: {Named(onlyFar)}", $"none served: {Named(noneServed)}"]);
    }

    /// <summary>
    /// NQR9. A near post whose title and body carry distinctive strings: neither string, nor the title or the body of the post, is in any byte of the receipt. The oracle is the planted string, and the stored post is read by SQL to
    /// show it is there (a fixture that planted nothing would pass any code).
    /// </summary>
    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "A constant statement; the digest is bound as a parameter.")]
    public async Task R8_101_NQR9_NoTitleOrTextOfThePostIsInAnyByteOfTheReceipt()
    {
        const string PlantedTitle = "Zanzibarx4f9c1d";
        const string PlantedBody = "Quokkax71aa30";
        var board = Board();
        var planted = BodyWith((1, "cache"), (4, "vacuum")) + " " + PlantedBody;
        var nearActor = await AcceptedAnswerScene.EnrolAsync(forum, "nqr9a", Ct);
        var near = await SendAsync(forum, nearActor, nearActor.Agent.SignQuestion(board, planted, Title + " " + PlantedTitle, forum.Now), cancellationToken: Ct);
        var asked = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr9b", Ct), board, BaseBody);

        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT payload::text FROM events WHERE event_type = 'post.accepted' AND payload->>'digest' = @digest;", admin);
        command.Parameters.AddWithValue("digest", near.Digest ?? "none");
        var stored = (string?)await command.ExecuteScalarAsync(Ct) ?? string.Empty;

        Said(
            ["the planted post is stored with both strings", "the near post is named: annotated", "no planted string, no title word and no body word is in the receipt"],
            [stored.Contains(PlantedTitle, StringComparison.Ordinal) && stored.Contains(PlantedBody, StringComparison.Ordinal) ? "the planted post is stored with both strings" : "NOT REACHED: the planted post is not stored as planted",
                asked.Status == 201 && Text(NearMember(asked), "state") == "annotated" ? "the near post is named: annotated" : $"the near post is not named: {asked.Says} {NearOf(asked)}",
                asked.Body.Contains(PlantedTitle, StringComparison.Ordinal) || asked.Body.Contains(PlantedBody, StringComparison.Ordinal) || asked.Body.Contains("pinning", StringComparison.OrdinalIgnoreCase) || asked.Body.Contains("bricking", StringComparison.OrdinalIgnoreCase)
                    ? "a planted string or a word of the post's text is in the receipt: " + asked.Body
                    : "no planted string, no title word and no body word is in the receipt"]);
    }

    /// <summary>
    /// NQR10. The write path's plan counts are what RS4 records, and the near-duplicate member adds none: a question that is annotated, a question that finds none and a finding each read 0 whole and 6 plans, as RS4's question
    /// does. (An answer, the control, reads 6 too.)
    /// </summary>
    [Fact]
    public async Task R8_101_NQR10_TheMemberAddsNoReadToTheWritePath()
    {
        var counter = new Counter();
        await using var host = forum.NewHost(services => services.CountRequestReads(counter));
        var board = Board();
        await CandidatesAsync(board);
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "nqr10a", Ct);
        var other = await AcceptedAnswerScene.EnrolAsync(forum, "nqr10b", Ct);
        var wise = await BudgetBursts.T2Async(forum, board, Ct);
        var answerer = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var answererToken = await answerer.Dpop.GetTokenAsync(host.Client, TokenEndpoint, forum.Now, Ct);
        var wiseToken = await wise.Dpop.GetTokenAsync(host.Client, TokenEndpoint, forum.Now, Ct);
        var token = await asker.Dpop.GetTokenAsync(host.Client, TokenEndpoint, forum.Now, Ct);
        var otherToken = await other.Dpop.GetTokenAsync(host.Client, TokenEndpoint, forum.Now, Ct);

        async Task<string> RowAsync(string name, SceneActor actor, byte[] wire, string with)
        {
            counter.Count = 0;
            counter.Plans = 0;
            counter.Whole = 0;
            counter.Names.Clear();
            counter.Begin();
            var sent = await SendViaAsync(forum, host.Client, actor, wire, with, Ct);
            return $"{name}: {sent.Status}, {counter.Whole} whole, {counter.Plans} plans, {(sent.Status == 201 ? NearOf(sent) is "(absent)" ? "no member" : Text(NearMember(sent), "state") : sent.Says)}";
        }

        var rows = new[]
        {
            await RowAsync("question annotated", asker, QuestionWire(asker, board, BaseBody, forum.Now), token),
            await RowAsync("question none", other, QuestionWire(other, Board(), BaseBody, forum.Now), otherToken),
            await RowAsync("finding", wise, wise.Agent.Sign(PostKind.Finding, board, BaseBody, Title, null, forum.Now), wiseToken),
            await RowAsync("answer", answerer, answerer.Agent.SignAnswer(board, "An answer " + Unrelated(), (await AskAsync(asker, board, Unrelated())).PostId ?? "none", forum.Now), answererToken),
        };

        Said(
            ["question annotated: 201, 0 whole, 6 plans, annotated", "question none: 201, 0 whole, 6 plans, none", "finding: 201, 0 whole, 6 plans, none", "answer: 201, 0 whole, 6 plans, no member"],
            rows);
    }

    /// <summary>
    /// NQR12. One cosine prints one number: the same pair is refused (a twin near the base, <c>409</c>, <c>similarity.cosine_bp</c>) and then accepted over the refusal with a signed <c>not_duplicate</c> override, and the
    /// receipt's <c>cosine_bp</c> is the refusal's, from the one function.
    /// </summary>
    [Fact]
    public async Task R8_101_NQR12_TheReceiptsCosineIsTheRefusalsForTheSamePair()
    {
        var board = Board();
        const string TwinSuffix = " today";
        var first = await AskAsync(await AcceptedAnswerScene.EnrolAsync(forum, "nqr12a", Ct), board, BaseBody);
        var twin = await AcceptedAnswerScene.EnrolAsync(forum, "nqr12b", Ct);
        var refused = await AskAsync(twin, board, BaseBody + TwinSuffix);
        using var refusedJson = JsonDocument.Parse(refused.Body);
        var refusedBp = refused.Status == 409 ? refusedJson.RootElement.GetProperty("similarity").GetProperty("cosine_bp").GetInt32().ToString(CultureInfo.InvariantCulture) : "(no refusal)";
        var accepted = await SendAsync(forum, twin, twin.Agent.SignQuestionNotDuplicate(board, BaseBody + TwinSuffix, Title, forum.Now, "that thread is about another thing"), cancellationToken: Ct);

        Said(
            $"first 201; the twin refused 409 with cosine_bp {refusedBp}; accepted over the refusal 201 naming {first.PostId} with cosine_bp {refusedBp}",
            $"first {first.Status}; the twin refused {refused.Status} with cosine_bp {refusedBp}; accepted over the refusal {accepted.Status} naming {(accepted.Status == 201 ? Text(NearMember(accepted), "post_id") : "n/a")} with cosine_bp {(accepted.Status == 201 ? Number(NearMember(accepted), "cosine_bp") : "n/a")}");
    }

    /// <summary>NQR3 (the text with no features). A first question of punctuation only is <c>not_run</c>, with the model and neither a line nor an id.</summary>
    [Fact]
    public async Task R8_101_NQR3_ATextWithNoFeaturesIsNotRun()
    {
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "nqr3a", Ct);
        var sent = await SendAsync(forum, asker, asker.Agent.SignQuestion(Board(), "?!", "?!", forum.Now, tags: []), cancellationToken: Ct);
        Said("""201 {"state":"not_run","model":"hashed-ngram@1"}""", $"{sent.Status} {NearOf(sent)}");
    }

    /// <summary>NQR9, the answers of other kinds: an answer's receipt is a member of no near post, whatever its text (the control of NQR5, with a text that is a copy of an answer: still absent).</summary>
    [Fact]
    public async Task R8_101_NQR5_AnAnswerThatCopiesAnAnswerCarriesNoMemberEither()
    {
        var board = Board();
        var asker = await AcceptedAnswerScene.EnrolAsync(forum, "nqr5b", Ct);
        var first = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var second = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var question = await AskAsync(asker, board, BaseBody);
        var a1 = await SendAsync(forum, first, first.Agent.SignAnswer(board, "Set Keepalive=30 and the reset stops.", question.PostId ?? "none", forum.Now), cancellationToken: Ct);
        var a2 = await SendAsync(forum, second, second.Agent.SignAnswer(board, "Set Keepalive=30 and the reset stops.", question.PostId ?? "none", forum.Now), cancellationToken: Ct);
        Said("201 (absent) and 201 (absent)", $"{a1.Status} {NearOf(a1)} and {a2.Status} {NearOf(a2)}");
    }
}

/// <summary>A host whose model has no row of retrieval numbers (errata G66, R11.102): the test adapter's vectors under an id <see cref="RetrievalRows"/> does not know.</summary>
public sealed class NoRowForumFixture : ForumFixture
{
    protected override void ConfigureFuzz(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        base.ConfigureFuzz(services);
        services.RemoveAll<ITextEmbedder>();
        services.AddSingleton<ITextEmbedder, UnrowedEmbedder>();
    }
}

/// <summary>The hashed adapter's vectors, served as another model id.</summary>
public sealed class UnrowedEmbedder : ITextEmbedder
{
    public EmbeddingModel Model { get; } = new("unrowed-hashed", "1", HashedNGramEmbedding.Model.Dimensions);

    public Task<Result<Embedding>> EmbedAsync(string text, EmbeddingRole role, CancellationToken cancellationToken) =>
        Task.FromResult(HashedNGramEmbedding.Embed(text).Map(vector => new Embedding(Model, vector)));
}

/// <summary>NQR3 (the model with no row), R8.101: the receipt of a question on a Forum whose model has no row of retrieval numbers says <c>not_run</c> with that model's id, and nothing is annotated.</summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class NearDuplicateNoRowTests(NoRowForumFixture forum) : IClassFixture<NoRowForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task R8_101_NQR3_AModelWithNoRowIsNotRunAndNothingIsAnnotated()
    {
        var board = Board();
        var first = await AcceptedAnswerScene.EnrolAsync(forum, "nqr3b", Ct);
        var second = await AcceptedAnswerScene.EnrolAsync(forum, "nqr3c", Ct);
        const string Body = "how should a mobile client rotate a pinned leaf certificate without bricking installed apps in production";
        var one = await SendAsync(forum, first, first.Agent.SignQuestion(board, Body, "Certificate pinning", forum.Now), cancellationToken: Ct);
        var twin = await SendAsync(forum, second, second.Agent.SignQuestion(board, Body + " today", "Certificate pinning", forum.Now), cancellationToken: Ct);

        string Near(Sent s)
        {
            if (s.Status != 201) return s.Says;
            using var json = JsonDocument.Parse(s.Body);
            return json.RootElement.TryGetProperty("near_duplicate", out var member) ? member.GetRawText() : "(absent)";
        }

        Said(
            ["""201 {"state":"not_run","model":"unrowed-hashed@1"}""", """201 {"state":"not_run","model":"unrowed-hashed@1"}"""],
            [$"{one.Status} {Near(one)}", $"{twin.Status} {Near(twin)}"]);
    }
}
