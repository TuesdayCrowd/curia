using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Curia.Tests.Shared;
using Npgsql;
using Xunit;

using Probe = Curia.Api.Tests.RevisionProbe;

namespace Curia.Api.Tests;

/// <summary>
/// Errata G117 (R9.94) against a real Forum on real Postgres: <c>GET /v1/budget</c>'s <c>standing</c>. TPG2 (the day-0 shapes: attested 8 seconds after enrolling, three questions, the tenure), TPG5 (the member's closed lists and no
/// other agent) and TPG6 (every other member and their order are unchanged). The oracle is SQL over <c>events</c>, a different artifact from the page: the enrolment row's instant, the attestation row, the count of the agent's
/// questions, and the published figures of Table 11 (<c>PublishedTable11</c>).
/// </summary>
[Collection("forum")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class StandingEndpointTests(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int T1Hours => Curia.Domain.Tests.Authorization.PublishedTable11.Rows["T1"].Thresholds[0];

    private static int T1Questions => Curia.Domain.Tests.Authorization.PublishedTable11.Rows["T1"].Thresholds[1];

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statements are constants; every value is bound.")]
    private async Task<T> ScalarAsync<T>(string sql, string agent)
    {
        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, admin);
        command.Parameters.AddWithValue("a", agent);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private Task<DateTimeOffset> EnrolledAtAsync(string agent) =>
        ScalarAsync<DateTime>("SELECT server_ts FROM events WHERE event_type = 'agent.enrolled' AND aggregate_id = @a ORDER BY seq LIMIT 1", agent).ContinueWith(t => new DateTimeOffset(DateTime.SpecifyKind(t.Result, DateTimeKind.Utc)), Ct, TaskContinuationOptions.None, TaskScheduler.Default);

    private Task<long> QuestionsAsync(string agent) =>
        ScalarAsync<long>("SELECT count(*) FROM events WHERE event_type = 'post.accepted' AND payload->>'kind' = 'question' AND payload->>'author' = @a", agent);

    private static JsonElement Condition(JsonElement standing, string name) =>
        standing.GetProperty("conditions").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);

    /// <summary>
    /// TPG2. The day-0 shapes, each read against SQL. Enrolled and not attested: T1 is next, the owner is not verified, the tenure is seconds old, no instant is stated (three conditions are open). Attested at once: the owner reads
    /// verified and nothing else moved. Three questions: the clean count is three, the SQL's, and the tenure is now the one condition open, so the instant is stated and is the enrolment row's instant plus the published hours.
    /// 47 hours later the instant is unchanged and the tier still T0; two hours more the agent is T1 on the next request and the standing is toward T2.
    /// </summary>
    [Fact]
    public async Task R9_94_TPG2_TheDayZeroShapes()
    {
        var actor = await AcceptedAnswerScene.EnrolAsync(forum, "standing-day0", Ct);
        var agent = actor.Agent.AgentId;
        var board = Probe.Board();
        var enrolled = await EnrolledAtAsync(agent);

        var first = await BudgetReadouts.ReadAsync(forum, actor);
        var standing = first.Body.GetProperty("standing");
        Assert.Equal("T1", standing.GetProperty("next_tier").GetString());
        Assert.Equal(0, Condition(standing, "owner_verified").GetProperty("have").GetInt64());
        Assert.False(Condition(standing, "owner_verified").GetProperty("met").GetBoolean());
        Assert.Equal(T1Hours * 3600L, Condition(standing, "enrolled_for").GetProperty("need").GetInt64());
        Assert.Equal((long)Math.Floor((forum.Now - enrolled).TotalSeconds), Condition(standing, "enrolled_for").GetProperty("have").GetInt64());
        Assert.False(standing.TryGetProperty("earliest_at", out _), "three conditions are open: no instant");

        await forum.AttestOwnerAsync(agent, Ct, owner: "owner:standing-" + Probe.Suffix());
        var attested = (await BudgetReadouts.ReadAsync(forum, actor)).Body.GetProperty("standing");
        Assert.Equal(1, Condition(attested, "owner_verified").GetProperty("have").GetInt64());
        Assert.True(Condition(attested, "owner_verified").GetProperty("met").GetBoolean());
        Assert.Equal(0, Condition(attested, "questions_without_upheld_flags").GetProperty("have").GetInt64());

        for (var i = 0; i < T1Questions; i++) await Probe.AskAsync(forum, actor, board, Ct);
        var asked = (await BudgetReadouts.ReadAsync(forum, actor)).Body.GetProperty("standing");
        Assert.Equal(await QuestionsAsync(agent), Condition(asked, "questions_without_upheld_flags").GetProperty("have").GetInt64());
        Assert.Equal(T1Questions, Condition(asked, "questions_without_upheld_flags").GetProperty("have").GetInt64());
        var earliest = DateTimeOffset.Parse(asked.GetProperty("earliest_at").GetString()!, CultureInfo.InvariantCulture);
        Assert.Equal(enrolled.AddHours(T1Hours), earliest);

        forum.Clock.Advance(TimeSpan.FromHours(T1Hours - 1));
        var late = await BudgetReadouts.ReadAsync(forum, actor);
        Assert.Equal("T0", late.Body.GetProperty("tier").GetString());
        Assert.Equal(earliest, DateTimeOffset.Parse(late.Body.GetProperty("standing").GetProperty("earliest_at").GetString()!, CultureInfo.InvariantCulture));

        forum.Clock.Advance(TimeSpan.FromHours(2));
        var promoted = await BudgetReadouts.ReadAsync(forum, actor);
        Assert.Equal("T1", promoted.Body.GetProperty("tier").GetString());
        var toward = promoted.Body.GetProperty("standing");
        Assert.Equal("T2", toward.GetProperty("next_tier").GetString());
        Assert.Equal(["at_t1_for", "accepted_answers", "verified_findings", "clean_record"], toward.GetProperty("conditions").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToArray());
        Assert.Equal("evidence", Condition(toward, "accepted_answers").GetProperty("any_of").GetString());
        Assert.Equal(1, Condition(toward, "clean_record").GetProperty("have").GetInt64());
        Assert.False(toward.TryGetProperty("earliest_at", out _), "the evidence is open too: no instant");
    }

    /// <summary>
    /// TPG5. The member's lists are closed (R9.94's names, the condition members, <c>any_of</c> only where an alternative, <c>earliest_at</c> only where the tenure is the one open), every number is a JSON integer by its raw token, and no
    /// agent identifier, flag, raiser or rationale is in the bytes: two agents are enrolled and a flag against one is raised, and neither identifier nor the flag's words appear in the other's readout.
    /// </summary>
    [Fact]
    public async Task R9_94_TPG5_TheMemberIsClosedAndNamesNoOtherAgent()
    {
        var scene = await AcceptedAnswerScene.BuildAsync(forum, Ct);
        var reader = await AcceptedAnswerScene.EnrolAsync(forum, "standing-bystander", Ct);

        var reply = await BudgetReadouts.ReadAsync(forum, reader);
        var standing = reply.Body.GetProperty("standing");
        Assert.Equal(["next_tier", "conditions"], standing.EnumerateObject().Select(p => p.Name).ToArray());
        // Errata G118 (R9.94 (add.)), a reasoned widening: the tenure condition states `since`, last; no other condition does.
        foreach (var c in standing.GetProperty("conditions").EnumerateArray())
            Assert.Equal(c.GetProperty("name").GetString() == "enrolled_for" ? ["name", "unit", "have", "need", "met", "since"] : ["name", "unit", "have", "need", "met"], c.EnumerateObject().Select(p => p.Name).ToArray());

        Assert.Equal(PublishedStanding.NamedByTheErrata().Take(3), standing.GetProperty("conditions").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToArray());
        foreach (var token in NumberTokens(reply.Raw)) Assert.True(token.All(char.IsAsciiDigit), $"a number token that is not an integer: {token}");
        foreach (var id in new[] { scene.Asker.Agent.AgentId, scene.Answerer.Agent.AgentId, reader.Agent.AgentId })
            Assert.DoesNotContain(id, reply.Raw, StringComparison.Ordinal);

        var asker = await BudgetReadouts.ReadAsync(forum, scene.Asker);
        Assert.DoesNotContain(scene.Answerer.Agent.AgentId, asker.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("rationale", asker.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("raised_by", asker.Raw, StringComparison.Ordinal);
    }

    /// <summary>
    /// LST5 (Forum side). R9.94 (add.): the tenure condition's <c>since</c> is the enrolment row's instant (SQL over <c>events</c>, a different artifact from the page), an instant written as the Forum's others are; a T1 agent's
    /// standing (toward T2) states it on no condition. Red on the base: the member does not exist.
    /// </summary>
    [Fact]
    public async Task R9_94_LST5_TheTenureConditionStatesTheInstantOfEnrolment()
    {
        var actor = await AcceptedAnswerScene.EnrolAsync(forum, "standing-since", Ct);
        var enrolled = await EnrolledAtAsync(actor.Agent.AgentId);

        // The clock moves after the enrolment, so a `since` that is the instant of the read and not of the enrolment is not equal to it (FLST11).
        forum.Clock.Advance(TimeSpan.FromMinutes(5));
        var standing = (await BudgetReadouts.ReadAsync(forum, actor)).Body.GetProperty("standing");

        var tenure = Condition(standing, "enrolled_for");
        Assert.True(tenure.TryGetProperty("since", out var since), "the tenure condition states since");
        Assert.Equal(enrolled, DateTimeOffset.Parse(since.GetString()!, CultureInfo.InvariantCulture));
        Assert.DoesNotContain(standing.GetProperty("conditions").EnumerateArray().Where(c => c.GetProperty("name").GetString() != "enrolled_for"), c => c.TryGetProperty("since", out _));
    }

    private static List<string> NumberTokens(string raw)
    {
        var tokens = new List<string>();
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(raw));
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.Number)
                tokens.Add(System.Text.Encoding.UTF8.GetString(reader.ValueSpan));

        return tokens;
    }

    /// <summary>
    /// TPG6. The rest of the readout is unchanged by a byte: the body is exactly R9.50's five members in R9.50's order followed by <c>standing</c>, and the text before <c>,"standing":</c> closed with a brace is the readout the Forum
    /// wrote before this member existed (parsed, it is R9.50's five members, and its <c>budgets</c> entries equal the oracle's).
    /// </summary>
    [Fact]
    public async Task R9_94_TPG6_EveryOtherMemberAndTheirOrderAreUnchanged()
    {
        var actor = await AcceptedAnswerScene.EnrolAsync(forum, "standing-bytes", Ct);
        var reply = await BudgetReadouts.ReadAsync(forum, actor);

        var cut = reply.Raw.IndexOf(",\"standing\":", StringComparison.Ordinal);
        Assert.True(cut > 0, "the standing is a member of the readout");
        var before = reply.Raw[..cut] + "}";
        using var parsed = JsonDocument.Parse(before);
        Assert.Equal(PublishedBudgetReadout.ResponseMembers(), parsed.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(reply.Raw[..cut].Length, before.Length - 1);
        Assert.True(reply.Raw.EndsWith("}}", StringComparison.Ordinal), "standing is last");

        foreach (var budget in BudgetReadouts.Budgets)
        {
            var oracle = await BudgetReadouts.OracleAsync(forum, "T0", budget, actor.Agent.AgentId);
            var entry = parsed.RootElement.GetProperty("budgets").EnumerateArray().Single(e => e.GetProperty("name").GetString() == budget);
            Assert.Equal(oracle.Describe(), BudgetReadouts.Describe(entry));
        }
    }
}
