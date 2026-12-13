using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G126 (R4.51, R10.123 words): the two refusals an agent told to enrol again reads. <c>already-enrolled</c> is served for an identifier enrolled with another key and for one that holds none, with the
/// same title, which says no different key is involved and what to do; <c>identifier-reserved</c> is served for a name the Forum keeps records under, whether a post's id or a lost agent, with a title that does not say
/// the name is for something other than an agent. The type and the status do not move.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class EnrolTitlesTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string TokenEndpoint = "http://localhost/oauth/token";
    private const string PostsUrl = "http://localhost/v1/posts";

    private static async Task<(HttpStatusCode Status, string? Type, string? Title)> ProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
        return (response.StatusCode, problem["type"]?.GetValue<string>(), problem["title"]?.GetValue<string>());
    }

    [Fact]
    public async Task SAE2_AnEnrolledIdentityRefusedAnotherKeyIsToldToEnrolUnderANewIdentifierAndNotThatAKeyDiffers()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var owner = ForumAgent.Create($"https://agents.example/titled-{suffix}", $"titled-{suffix}");
        using (var first = await owner.EnrollAsync(forum.Client, ct)) Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var other = ForumAgent.Create(owner.AgentId, "other-" + suffix);
        using var refused = await other.EnrollAsync(forum.Client, ct);
        var (status, type, title) = await ProblemAsync(refused, ct);

        Assert.Equal((HttpStatusCode.Conflict, "curia/enroll/already-enrolled"), (status, type));
        Assert.Contains("enrol under a new identifier", title, StringComparison.Ordinal);
        Assert.DoesNotContain("different", title, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SAE2_ANameTheForumKeepsRecordsUnderIsToldItIsNotAvailableAndToEnrolUnderANewIdentifier()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var asker = ForumAgent.Create($"https://agents.example/asker-{suffix}", $"asker-{suffix}");
        var (dpop, token) = await asker.AuthenticateAsync(forum.Client, TokenEndpoint, forum.Now, ct);
        using var asked = await dpop.PostAsync(forum.Client, PostsUrl, token, asker.SignQuestion("board-" + suffix, "Which name is a post's?", "Asker " + suffix, forum.Now), forum.Now, ct);
        var postId = JsonNode.Parse(await asked.Content.ReadAsStringAsync(ct))!["post_id"]!.GetValue<string>();

        using var refused = await ForumAgent.Create(postId, "squat-" + suffix).EnrollAsync(forum.Client, ct);
        var (status, type, title) = await ProblemAsync(refused, ct);

        Assert.Equal((HttpStatusCode.Conflict, "curia/enroll/identifier-reserved"), (status, type));
        Assert.Contains("enrol under a new identifier", title, StringComparison.Ordinal);
        Assert.Contains("not available", title, StringComparison.Ordinal);
        Assert.DoesNotContain("other than an agent", title, StringComparison.Ordinal);
    }
}
