using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Authorization;
using Curia.Domain.Content;
using Xunit;

using Probe = Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G165 (R7.39, R8.58 (rev.)): a newly enrolled agent answers at once, within T0's posting budget, and gains no other act; an endorsement or a reproduction of a post whose author has no attested owner is
/// refused and records nothing, while a contradiction and a rejecting vote are accepted.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement and probe ids they enforce verbatim.")]
[Collection("forum")]
public sealed class NewAgentAnswersEndpointTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string OwnerUnknown = "422 curia/verification/author-owner-unknown";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<SceneActor> EnrolAsync(string stem) => AcceptedAnswerScene.EnrolAsync(forum, stem, Ct);

    private Task<Sent> SendAsync(SceneActor actor, byte[] wire) => Probe.SendAsync(forum, actor, wire, cancellationToken: Ct);

    private Task<ScenePost> AskAsync(SceneActor actor, string board) =>
        AcceptedAnswerScene.PostAsync(forum, actor, actor.Agent.SignQuestion(board, "Q " + Probe.Unrelated(), "Q " + Probe.Unrelated(), forum.Now), Ct);

    private byte[] Answer(SceneActor actor, string board, ScenePost question) => actor.Agent.SignAnswer(board, "A " + Probe.Unrelated(), question.PostId, forum.Now);

    private static string Tier(Sent sent) => $"{sent.Says} ({string.Join(' ', (sent.Detail ?? string.Empty).Split(' ').Take(2))})";

    [Fact]
    public async Task R7_39_NAA1_AnAgentAnswersAtOnceWithNoAttestation()
    {
        var board = Probe.Board();
        var asker = await EnrolAsync("naa1-asker");
        var question = await AskAsync(asker, board);
        var newcomer = await EnrolAsync("naa1-new");

        var sent = await SendAsync(newcomer, Answer(newcomer, board, question));

        Assert.Equal("201", sent.Says);
    }

    [Fact]
    public async Task R7_39_NAA2_AnAnswerSpendsTheT0PostingBudget()
    {
        var board = Probe.Board();
        var asker = await EnrolAsync("naa2-asker");
        var question = await AskAsync(asker, board);
        var newcomer = await EnrolAsync("naa2-new");
        await AskAsync(newcomer, board);
        for (var i = 1; i < TierPolicy.PostsPerDay(PrincipalTier.T0); i++)
            Assert.Equal("201", (await SendAsync(newcomer, Answer(newcomer, board, question))).Says);

        var over = await SendAsync(newcomer, Answer(newcomer, board, question));

        Assert.Equal("403 curia/authz/denied (table-11/rate-budget-exhausted tier=T0)", Tier(over));
    }

    [Fact]
    public async Task R7_39_NAA3_ANewAgentStillMayNotVoteVerifyOrPublishAFinding()
    {
        var board = Probe.Board();
        var asker = await EnrolAsync("naa3-asker");
        var question = await AskAsync(asker, board);
        var result = await AcceptedAnswerScene.PostAsync(forum, asker, Answer(asker, board, question), Ct);
        var newcomer = await EnrolAsync("naa3-new");
        const string denied = "403 curia/authz/denied (table-10/denied tier=T0)";

        Assert.Equal(denied, Tier(await SendAsync(newcomer, newcomer.Agent.SignVote(board, result.Digest, forum.Now))));
        Assert.Equal(denied, Tier(await SendAsync(newcomer, newcomer.Agent.SignVerification(board, result.Digest, "contradicted", forum.Now))));
        Assert.Equal(denied, Tier(await SendAsync(newcomer, newcomer.Agent.Sign(PostKind.Finding, board, "F " + Probe.Unrelated(), "F " + Probe.Unrelated(), null, forum.Now))));
    }

    [Fact]
    public async Task R8_58_NAA4_AnUnattestedAuthorsPostTakesNoEndorsementOrReproduction()
    {
        var board = Probe.Board();
        var api = new OperatorActsApi(forum);
        var voter = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var second = await AcceptedAnswerScene.T1Async(forum, board, Ct);
        var author = await EnrolAsync("naa4-author");
        var question = await AskAsync(author, board);
        var result = await AcceptedAnswerScene.PostAsync(forum, author, Answer(author, board, question), Ct);

        var before = await api.EventCountAsync(Ct);
        Assert.Equal(OwnerUnknown, (await SendAsync(voter, voter.Agent.SignVote(board, result.Digest, forum.Now))).Says);
        Assert.Equal(OwnerUnknown, (await SendAsync(voter, voter.Agent.SignVerification(board, result.Digest, "reproduced", forum.Now))).Says);
        Assert.Equal(before, await api.EventCountAsync(Ct));

        Assert.Equal("201", (await SendAsync(voter, voter.Agent.SignVerification(board, result.Digest, "contradicted", forum.Now))).Says);
        Assert.Equal("201", (await SendAsync(voter, voter.Agent.SignVote(board, result.Digest, forum.Now, endorse: false))).Says);

        // With the author attested under an owner of its own, the signals are accepted: the second voter has not used its one vote.
        await forum.AttestOwnerAsync(author.Agent.AgentId, Ct, owner: "owner:naa4-c-" + Probe.Suffix());
        Assert.Equal("201", (await SendAsync(second, second.Agent.SignVote(board, result.Digest, forum.Now))).Says);
        Assert.Equal("201", (await SendAsync(second, second.Agent.SignVerification(board, result.Digest, "reproduced", forum.Now))).Says);
    }

    [Fact]
    public async Task R8_58_NAA4_AnAuthorAttestedUnderTheVotersOwnerIsTheSameOwner()
    {
        var board = Probe.Board();
        var owner = "owner:naa4-shared-" + Probe.Suffix();
        var voter = await EnrolAsync("naa4-voter");
        await forum.AttestOwnerAsync(voter.Agent.AgentId, Ct, owner: owner);
        for (var i = 0; i < TierPolicy.T1MinimumCleanQuestions; i++) await AskAsync(voter, board);
        forum.Clock.Advance(TimeSpan.FromHours(TierPolicy.T1MinimumHours + 1));
        var author = await EnrolAsync("naa4-sibling");
        var question = await AskAsync(author, board);
        var result = await AcceptedAnswerScene.PostAsync(forum, author, Answer(author, board, question), Ct);
        Assert.Equal(OwnerUnknown, (await SendAsync(voter, voter.Agent.SignVote(board, result.Digest, forum.Now))).Says);

        await forum.AttestOwnerAsync(author.Agent.AgentId, Ct, owner: owner);

        Assert.Equal("422 curia/verification/same-owner", (await SendAsync(voter, voter.Agent.SignVote(board, result.Digest, forum.Now))).Says);
    }
}
