#pragma warning disable CA1305, CA1707, CA2007, CA2234
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using Curia.Application.Credentials;
using Curia.OperatorTool;
using Xunit;
using Probe = Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// SVB1 to SVB7 (errata G163, fourth part, R12.29): <c>curia-operator suspend</c>, <c>lift-suspension</c> and <c>suspensions</c> against a running Forum. The acts are made by the verbs and their effect read
/// through the Forum's routes; every test that reads the list of suspensions has a database of its own.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class SuspensionVerbTests
{
    private const string Suspended = "curia/agent/suspended";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] Suspend(string agent, string reason = "anomaly") => ["suspend", "--agent", agent, "--reason", reason, "--by", "ops"];

    private static string[] Lift(string agent, string reason = "review-complete") => ["lift-suspension", "--agent", agent, "--reason", reason, "--by", "ops"];

    private static async Task<(string Token, Func<string, Task<OperatorActsApi.Reply>> Ask)> SignedInAsync(OperatorActsApi api, OperatorActsApi.Actor who)
    {
        var (status, body) = await who.Dpop.RequestTokenAsync(api.Http(), OperatorActsApi.Token, api.Forum.Now, who.Agent.AgentId, Ct);
        Assert.Equal(HttpStatusCode.OK, status);
        var token = JsonDocument.Parse(body).RootElement.GetProperty("access_token").GetString()!;
        return (token, async board =>
        {
            var wire = who.Agent.SignQuestion(board, Probe.Unrelated(), "Q " + Probe.Unrelated(), api.Forum.Now);
            using var sent = await who.Dpop.PostAsync(api.Http(), OperatorActsApi.Posts, token, wire, api.Forum.Now, Ct);
            return OperatorActsApi.Read(sent.StatusCode, await sent.Content.ReadAsStringAsync(Ct));
        });
    }

    [Fact]
    public async Task R12_29_SVB1_SuspendRefusesALiveTokenAtOnceReadsStillWorkAndLiftLetsItWrite()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbone", Ct);
        var (_, ask) = await SignedInAsync(api, agent);
        var board = OperatorActsApi.Board();
        var first = await ask(board);
        Assert.Equal(201, first.Status);

        var suspend = await api.OperatorAsync(Ct, Suspend(agent.Agent.AgentId));
        var during = await ask(board);
        var read = await api.GetStatusAsync("/v1/posts/" + first.PostId, Ct);
        var lift = await api.OperatorAsync(Ct, Lift(agent.Agent.AgentId));
        var after = await ask(board);

        Assert.True(suspend.Exit == 0, suspend.Err);
        Assert.Equal((403, Suspended), (during.Status, during.Type));
        Assert.Equal(200, read);
        Assert.True(lift.Exit == 0, lift.Err);
        Assert.Equal(201, after.Status);
    }

    [Fact]
    public async Task R12_29_SVB2_WhatTheVerbsPrintAndTheUndoLineRunsOnlyOnceItsWordsAreFilledIn()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbtwo", Ct);
        var quoted = "\"" + agent.Agent.AgentId + "\"";

        var suspend = await api.OperatorAsync(Ct, Suspend(agent.Agent.AgentId, "owner-request"));

        Assert.True(suspend.Exit == 0, suspend.Err);
        var lines = suspend.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("suspended  " + quoted, lines[0]);
        Assert.Equal("reason     owner-request", lines[1]);
        Assert.Equal("by         \"operator:ops\"", lines[2]);
        Assert.StartsWith("log index  ", lines[3], StringComparison.Ordinal);
        foreach (var sentence in (string[])[SuspensionVerbWording.Suspended, SuspensionVerbWording.Limits, SuspensionVerbWording.Build, SuspensionVerbWording.Public, SuspensionVerbWording.UndoChoices, SuspensionVerbWording.SignAHead])
            Assert.Contains(sentence, lines);
        Assert.DoesNotContain(SuspensionVerbWording.NoLiveKeySuspended, lines);
        var undo = Assert.Single(lines, l => l.StartsWith("  curia-operator ", StringComparison.Ordinal));
        Assert.Equal($"  curia-operator lift-suspension --agent '{agent.Agent.AgentId}' --reason 'REASON' --by 'ROLE'", undo);

        var unfilled = await api.OperatorAsync(Ct, "lift-suspension", "--agent", agent.Agent.AgentId, "--reason", "REASON", "--by", "ROLE");
        Assert.Equal(1, unfilled.Exit);
        var lift = await api.OperatorAsync(Ct, Lift(agent.Agent.AgentId, "in-error"));
        Assert.True(lift.Exit == 0, lift.Err);
        Assert.StartsWith("lifted     " + quoted, lift.Out, StringComparison.Ordinal);
        Assert.Contains(SuspensionVerbWording.Lifted, lift.Out, StringComparison.Ordinal);
        Assert.Contains(SuspensionVerbWording.LiftWarning, lift.Out, StringComparison.Ordinal);
        var again = Assert.Single(lift.Out.Split('\n'), l => l.StartsWith("  curia-operator ", StringComparison.Ordinal));
        Assert.Equal($"  curia-operator suspend --agent '{agent.Agent.AgentId}' --reason 'REASON' --by 'ROLE'", again);
        Assert.Contains(SuspensionVerbWording.AgainChoices, lift.Out, StringComparison.Ordinal);
        var asPrinted = await api.OperatorAsync(Ct, "suspend", "--agent", agent.Agent.AgentId, "--reason", "REASON", "--by", "ROLE");
        Assert.Equal(1, asPrinted.Exit);
    }

    [Fact]
    public async Task R12_29_SVB9_APlaceholderLeftInAPrintedLineIsRefusedAndWritesNothing()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbnine", Ct);
        var id = agent.Agent.AgentId;

        string[][] halfFilled =
        [
            ["suspend", "--agent", id, "--reason", "anomaly", "--by", "ROLE"],
            ["suspend", "--agent", id, "--reason", "anomaly", "--by", "operator:ROLE"],
            ["attest-owner", "--agent", id, "--owner", "owner-nine", "--by", "ops", "--reason", "REASON"],
            ["sign-head", "--by", "ROLE"],
        ];
        foreach (var line in halfFilled)
        {
            var refused = await api.OperatorAsync(Ct, line);
            Assert.Equal(1, refused.Exit);
            Assert.Contains(SuspensionVerbWording.Placeholder, refused.Err, StringComparison.Ordinal);
        }

        var listed = await api.OperatorAsync(Ct, "suspensions", "--agent", id);
        Assert.Contains(SuspensionVerbWording.NotSuspendedMark, listed.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R12_29_SVB3_AnActThatWouldChangeNothingIsRefusedAndWritesNothing()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbthree", Ct);
        _ = await api.OperatorAsync(Ct, "moderate", "--help");

        var nothingToLift = await api.OperatorAsync(Ct, Lift(agent.Agent.AgentId));
        var once = await api.OperatorAsync(Ct, Suspend(agent.Agent.AgentId));
        var before = await api.EventCountAsync(Ct);
        var again = await api.OperatorAsync(Ct, Suspend(agent.Agent.AgentId, "moderation"));
        var after = await api.EventCountAsync(Ct);

        Assert.Equal(2, nothingToLift.Exit);
        Assert.Contains("is not suspended; nothing was written.", nothingToLift.Err, StringComparison.Ordinal);
        Assert.True(once.Exit == 0, once.Err);
        Assert.Equal(2, again.Exit);
        Assert.Contains("is already suspended (since ", again.Err, StringComparison.Ordinal);
        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData("unknown-agent", 2, "curia/suspend/not-enrolled")]
    [InlineData("no-agent-id", 2, "curia/suspend/not-enrolled")]
    [InlineData("free-text", 2, "curia/suspend/unknown-reason")]
    [InlineData("a-lifts-reason", 2, "curia/suspend/unknown-reason")]
    [InlineData("no-reason", 1, "--reason is required")]
    [InlineData("unknown-flag", 1, "unexpected argument")]
    [InlineData("no-key", 3, "CURIA_OPERATOR_ACTS_SIGNING_KEY_PEM")]
    [InlineData("unpublished-key", 2, "curia/keys/operator-key-not-published")]
    [InlineData("the-log-key", 3, "CURIA_LOG_SIGNING_KEY_PEM")]
    public async Task R12_29_SVB4_EveryRefusalHasItsExitAndWritesNothing(string arm, int exit, string says)
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbfour", Ct);
        var id = agent.Agent.AgentId;
        var published = await forum.OperatorActsKeyAsync(Ct);
        var before = await api.EventCountAsync(Ct);

        var run = arm switch
        {
            "unknown-agent" => await api.OperatorAsync(Ct, Suspend("urn:curia:agent:nobody-here")),
            "no-agent-id" => await api.OperatorAsync(Ct, Suspend("not an id")),
            "free-text" => await api.OperatorAsync(Ct, Suspend(id, "because they posted rubbish")),
            "a-lifts-reason" => await api.OperatorAsync(Ct, Suspend(id, "in-error")),
            "no-reason" => await api.OperatorAsync(Ct, "suspend", "--agent", id, "--by", "ops"),
            "unknown-flag" => await api.OperatorAsync(Ct, [.. Suspend(id), "--force"]),
            "no-key" => await api.OperatorWithKeysAsync(Suspend(id), Ct, operatorActsKey: () => null),
            "unpublished-key" => await api.OperatorWithKeysAsync(Suspend(id), Ct, operatorActsKey: OperatorActsSigningKey.GeneratePem),
            _ => await api.OperatorWithKeysAsync(Suspend(id), Ct, operatorActsKey: () => published, logKey: () => published),
        };

        Assert.True(run.Exit == exit, $"{run.Exit} {run.Err}");
        Assert.Contains(says, run.Err, StringComparison.Ordinal);
        Assert.Empty(run.Out);
        Assert.Equal(before, await api.EventCountAsync(Ct));
    }

    [Fact]
    public async Task R12_29_SVB5_TheListSaysWhatIsInForceAndWhatTheAgentRecorded()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbfive", Ct);
        var other = await api.GenuineAsync("svbfiveb", Ct);
        var quoted = "\"" + agent.Agent.AgentId + "\"";
        var (_, ask) = await SignedInAsync(api, agent);
        var post = await ask(OperatorActsApi.Board());

        var none = await api.OperatorAsync(Ct, "suspensions");
        _ = await api.OperatorAsync(Ct, Suspend(agent.Agent.AgentId));
        _ = await api.OperatorAsync(Ct, Suspend(other.Agent.AgentId));
        _ = await api.OperatorAsync(Ct, Lift(other.Agent.AgentId));
        var all = await api.OperatorAsync(Ct, "suspensions");
        var one = await api.OperatorAsync(Ct, "suspensions", "--agent", agent.Agent.AgentId);
        var lifted = await api.OperatorAsync(Ct, "suspensions", "--agent", other.Agent.AgentId);
        var unknown = await api.OperatorAsync(Ct, "suspensions", "--agent", "urn:curia:agent:nobody-here");

        Assert.Equal((0, "none"), (none.Exit, none.Out.Trim()));
        Assert.Contains("suspended  " + quoted, all.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(other.Agent.AgentId, all.Out, StringComparison.Ordinal);
        Assert.Contains("reason     \"anomaly\"", all.Out, StringComparison.Ordinal);
        Assert.Contains("kind \"question\"  post \"" + post.PostId + "\"", one.Out, StringComparison.Ordinal);
        Assert.Contains(SuspensionVerbWording.NotPosts, one.Out, StringComparison.Ordinal);
        Assert.Contains("\"" + other.Agent.AgentId + "\"  " + SuspensionVerbWording.NotSuspendedMark, lifted.Out, StringComparison.Ordinal);
        Assert.Equal(2, unknown.Exit);
        var withhold = Assert.Single(one.Out.Split('\n'), l => l.StartsWith("  curia-operator moderate ", StringComparison.Ordinal));
        Assert.Equal("  curia-operator moderate --post 'POST-ID' --category 'CATEGORY' --effect 'withhold' --reason 'REASON' --by 'ROLE'", withhold);
        Assert.Contains(SuspensionVerbWording.WithholdHow, one.Out, StringComparison.Ordinal);
        var unfilled = await api.OperatorAsync(Ct, "moderate", "--post", "POST-ID", "--category", "CATEGORY", "--effect", "withhold", "--reason", "REASON", "--by", "ROLE");
        Assert.NotEqual(0, unfilled.Exit);
        Assert.DoesNotContain("moderate", lifted.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R12_29_SVB6_TheOtherIdentitiesOfTheOwnerAreNamedWithTheirState()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var first = await api.GenuineAsync("svbsix", Ct);
        var second = await api.GenuineAsync("svbsixb", Ct);
        var third = await api.GenuineAsync("svbsixc", Ct);
        var elsewhere = await api.GenuineAsync("svbsixd", Ct);
        foreach (var a in (OperatorActsApi.Actor[])[first, second, third]) await api.GenuineAttest(a.Agent.AgentId, Ct, "owner:one");
        await api.GenuineAttest(elsewhere.Agent.AgentId, Ct, "owner:two");
        _ = await api.OperatorAsync(Ct, Suspend(second.Agent.AgentId));

        var run = await api.OperatorAsync(Ct, Suspend(first.Agent.AgentId));

        Assert.True(run.Exit == 0, run.Err);
        Assert.Contains(SuspensionVerbWording.SameOwner, run.Out, StringComparison.Ordinal);
        Assert.Contains($"\"{second.Agent.AgentId}\"  {SuspensionVerbWording.AlsoSuspended}", run.Out, StringComparison.Ordinal);
        Assert.Contains($"\"{third.Agent.AgentId}\"  {SuspensionVerbWording.NotSuspendedMark}", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(elsewhere.Agent.AgentId, run.Out, StringComparison.Ordinal);
        Assert.Contains(SuspensionVerbWording.OnlyAttested, run.Out, StringComparison.Ordinal);

        var alone = await api.OperatorAsync(Ct, Suspend(elsewhere.Agent.AgentId));
        Assert.Contains(SuspensionVerbWording.NoneAttested, alone.Out, StringComparison.Ordinal);
        var unattested = await api.GenuineAsync("svbsixe", Ct);
        var none = await api.OperatorAsync(Ct, Suspend(unattested.Agent.AgentId));
        Assert.Contains(SuspensionVerbWording.NoAttestation, none.Out, StringComparison.Ordinal);
    }

    /// <summary>A row the database credential wrote changes nothing, and an answer of "none" must not be all that is said of a log that holds it.</summary>
    [Fact]
    public async Task R12_29_SVB8_RowsTheForumDoesNotHonourAreCountedBesideTheAnswer()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbeight", Ct);
        var other = await api.GenuineAsync("svbeightb", Ct);
        var clean = await api.OperatorAsync(Ct, "suspensions");
        foreach (var who in (string[])[agent.Agent.AgentId, agent.Agent.AgentId, other.Agent.AgentId])
            Assert.Null(await api.TryInsertRowAsync(
                "agent.suspension-applied", who, $"{{\"actor_id\":\"operator:ops\",\"agent_id\":\"{who}\",\"effect\":\"suspend\",\"reason\":\"anomaly\"}}", "operator:ops", forum.Now, Ct));

        var all = await api.OperatorAsync(Ct, "suspensions");
        var one = await api.OperatorAsync(Ct, "suspensions", "--agent", agent.Agent.AgentId);

        Assert.DoesNotContain("lifecycle-audit", clean.Out, StringComparison.Ordinal);
        Assert.Contains("none", all.Out, StringComparison.Ordinal);
        Assert.Contains("3 suspension row(s)", all.Out, StringComparison.Ordinal);
        Assert.Contains("2 suspension row(s)", one.Out, StringComparison.Ordinal);
        Assert.Contains("curia-operator lifecycle-audit", one.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R12_29_SVB7_AnIdentityWithNoLiveKeyIsSaidToHaveNone()
    {
        await using var forum = await VerifiedStopSupport.NewAsync();
        var api = new OperatorActsApi(forum);
        var agent = await api.GenuineAsync("svbseven", Ct);
        var boundAt = await KeyActRequests.LatestLifecycleAsync(api.Http(), agent.Agent.AgentId, Ct);
        var declarations = DeclarationSigningKey.GeneratePem();
        var published = await api.OperatorWithKeysAsync(["publish-declaration-key", "--by", "ops"], Ct, declarationKey: () => declarations);
        var declared = await api.OperatorWithKeysAsync(
            ["compromise", "--agent", agent.Agent.AgentId, "--kid", agent.Agent.Kid, "--from-index", boundAt.ToString(System.Globalization.CultureInfo.InvariantCulture), "--reason", "owner-reported", "--operator", "ops"],
            Ct, declarationKey: () => declarations);
        Assert.True(published.Exit == 0 && declared.Exit == 0, published.Err + declared.Err);

        var suspend = await api.OperatorAsync(Ct, Suspend(agent.Agent.AgentId));
        var lift = await api.OperatorAsync(Ct, Lift(agent.Agent.AgentId));

        Assert.True(suspend.Exit == 0, suspend.Err);
        Assert.Contains(SuspensionVerbWording.NoLiveKeySuspended, suspend.Out, StringComparison.Ordinal);
        Assert.Contains(SuspensionVerbWording.NoLiveKeyLifted, lift.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(SuspensionVerbWording.LiftWarning, lift.Out, StringComparison.Ordinal);
    }
}
