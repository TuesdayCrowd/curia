using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Curia.Api.Tests.RestoreCheck;
using Curia.Application.Projections;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Content;
using Curia.OperatorTool;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// MOO5 and MOO6, MOO15 (a lost subject is moot; a key is decided by content): <c>restore-repair</c> and <c>restore-obligations</c> over real databases. The log is built from the signed operator-act vectors
/// (<c>conformance/operator-acts</c>, rows carrying real signatures) with a well-formed post where the vector has a stand-in, then the repaired target is read by the verbs. Every expectation is written from which
/// row was lost.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class RestoreRepairMootTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Post = "01K4CQ4B0000000000000000P1";

    internal sealed record Row(string EventId, string Type, string Aggregate, string Actor, string Payload, string ServerTs);

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static Row VectorRow(string vector, int index)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Root(), "conformance", "operator-acts", vector, "entries", index.ToString(CultureInfo.InvariantCulture) + ".json")));
        var e = doc.RootElement.GetProperty("entry");
        return new Row(e.GetProperty("event_id").GetString()!, e.GetProperty("event_type").GetString()!, e.GetProperty("aggregate_id").GetString()!, e.GetProperty("actor_id").GetString()!, e.GetProperty("payload").GetRawText(), e.GetProperty("server_ts").GetString()!);
    }

    /// <summary>A well-formed post of <paramref name="id"/>, as the projection the moderate verb reads requires it.</summary>
    internal static Row PostRow(string id, string serverTs)
    {
        var canonical = CanonicalJson.CanonicalizeWithNfc(new JsonValue.Object([
            new("v", new JsonValue.Number(PostEnvelope.CurrentVersion)),
            new("kind", new JsonValue.String(PostKinds.Wire(PostKind.Question))),
            new("author", new JsonValue.String("agent://curia.example/tuesdaycrowd/scriptor")),
            new("board", new JsonValue.String("postgres")),
            new("title", new JsonValue.String("a question")),
            new("body", new JsonValue.String("a body")),
            new("code_blocks", new JsonValue.Array([])),
            new("refs", new JsonValue.Array([])),
            new("tags", new JsonValue.Array([])),
            new("content_type", new JsonValue.String(PostEnvelope.RequiredContentType)),
            new("created_at", new JsonValue.String("2026-11-23T12:00:00.0000000+00:00")),
            new("nonce", new JsonValue.String("00112233445566778899aabbccddeeff")),
        ])).Match(b => System.Text.Encoding.UTF8.GetString(b.Span), e => throw new InvalidOperationException(e.Type));
        var payload = new JsonValue.Object([
            new("post_id", new JsonValue.String(id)),
            new("canonical", new JsonValue.String(canonical)),
            new("signature", new JsonValue.String("sig")),
            new("digest", new JsonValue.String("sha256:" + new string('a', 64))),
            new("author", new JsonValue.String("agent://curia.example/tuesdaycrowd/scriptor")),
            new("board", new JsonValue.String("postgres")),
            new("kind", new JsonValue.String(PostKinds.Wire(PostKind.Question))),
        ]);
        var text = CanonicalJson.Canonicalize(payload).Match(b => System.Text.Encoding.UTF8.GetString(b.Span), e => throw new InvalidOperationException(e.Type));
        return new Row(id, "post.accepted", id, "agent://curia.example/tuesdaycrowd/scriptor", text, serverTs);
    }

    /// <summary>Appends the row through the writer, so its leaf and its stored nodes exist and a lost copy of it can be proven by position.</summary>
    private static async Task AppendAsync(RestoreWorld world, Row row)
    {
        var payload = JsonReader.Parse(System.Text.Encoding.UTF8.GetBytes(row.Payload), AdmitLimits.Default).Match(v => v, e => throw new InvalidOperationException(e.Type));
        await world.Log.AppendAsync(row.Aggregate, row.Type, payload);
    }

    private static async Task InsertAsync(RestoreWorld world, Row row)
    {
        await using var source = new NpgsqlDataSourceBuilder(world.Connection).Build();
        await using var insert = source.CreateCommand("INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, server_ts) VALUES ($1, $2, $3, $4, $5::jsonb, $6)");
        insert.Parameters.Add(new NpgsqlParameter { Value = row.EventId });
        insert.Parameters.Add(new NpgsqlParameter { Value = row.Type });
        insert.Parameters.Add(new NpgsqlParameter { Value = row.Aggregate });
        insert.Parameters.Add(new NpgsqlParameter { Value = row.Actor });
        insert.Parameters.Add(new NpgsqlParameter { Value = row.Payload });
        insert.Parameters.Add(new NpgsqlParameter { Value = DateTimeOffset.Parse(row.ServerTs, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.RoundtripKind) });
        await insert.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>The moderation vector: enrolment 0, key binding 1, operator key 2, a post 3, the moderation of it 4, then the log key, a head over all six and a filler.</summary>
    private static async Task<RestoreWorld> ModerationLogAsync()
    {
        var world = await RestoreWorld.CreateAsync(publish: false);
        var ts = VectorRow("moderation-honoured", 3).ServerTs;
        foreach (var i in new[] { 0, 1, 2 }) await AppendAsync(world, VectorRow("moderation-honoured", i));
        await AppendAsync(world, PostRow(Post, ts));
        await AppendAsync(world, VectorRow("moderation-honoured", 4));
        await world.Log.PublishKeyAsync(LogEntries.KeyType, world.Key);
        await world.SignAsync();
        await world.FillAsync(1);
        return world;
    }

    private static string Temp() => Path.Combine(Path.GetTempPath(), "moo-" + Guid.NewGuid().ToString("N")[..10]);

    private sealed record Run(int Exit, string Out, string Dir);

    private static async Task<Run> RepairAsync(RestoreWorld key, string source, string target)
    {
        var dir = Temp();
        Directory.CreateDirectory(dir);
        var keys = Path.Combine(dir, "announced.json");
        await File.WriteAllTextAsync(keys, RestoreWorld.AnnouncedJson(key.Key), Ct);
        var env = new Dictionary<string, string> { ["A"] = source, ["T"] = target };
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreRepairVerb.RunAsync(["--log-keys", keys, "--source-var", "A", "--target-var", "T", "--out", Path.Combine(dir, "out")], n => env.GetValueOrDefault(n), TimeProvider.System, stdout, stderr, Ct);
        return new Run(exit, stdout.ToString() + stderr.ToString(), dir);
    }

    private static async Task<(int Exit, string Out)> ObligationsAsync(Run repair, string target)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreObligationsVerb.RunAsync(["--obligations", Path.Combine(repair.Dir, "out", "obligations.json"), "--source-var", "T"], n => n == "T" ? target : null, TimeProvider.System, stdout, stderr, Ct);
        return (exit, stdout.ToString() + stderr.ToString());
    }

    private static async Task<RestoreWorld> WithRowLostAsync(RestoreWorld truth, int index)
    {
        var copy = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        await using var source = new NpgsqlDataSourceBuilder(truth.Connection).Build();
        await using var target = new NpgsqlDataSourceBuilder(copy.Connection).Build();
        await using (var read = source.CreateCommand("SELECT event_id, event_type, aggregate_id, actor_id, payload::text, server_ts FROM events ORDER BY seq"))
        await using (var reader = await read.ExecuteReaderAsync(Ct))
        {
            var n = 0;
            while (await reader.ReadAsync(Ct))
            {
                if (n++ == index) continue;
                await using var insert = target.CreateCommand("INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, server_ts) VALUES ($1, $2, $3, $4, $5::jsonb, $6)");
                for (var i = 0; i < 6; i++) insert.Parameters.Add(new NpgsqlParameter { Value = await reader.IsDBNullAsync(i, Ct) ? DBNull.Value : reader.GetValue(i) });
                await insert.ExecuteNonQueryAsync(Ct);
            }
        }

        await using var readNodes = source.CreateCommand("SELECT level, idx, hash FROM acta_nodes WHERE level >= 0");
        await using var nodes = await readNodes.ExecuteReaderAsync(Ct);
        while (await nodes.ReadAsync(Ct))
        {
            await using var insert = target.CreateCommand("INSERT INTO acta_nodes (level, idx, hash, seq) VALUES ($1, $2, $3, CASE WHEN $1 = 0 THEN $2 + 1 ELSE NULL END)");
            insert.Parameters.Add(new NpgsqlParameter { Value = nodes.GetInt16(0) });
            insert.Parameters.Add(new NpgsqlParameter { Value = nodes.GetInt64(1) });
            insert.Parameters.Add(new NpgsqlParameter { Value = await nodes.GetFieldValueAsync<byte[]>(2, Ct) });
            await insert.ExecuteNonQueryAsync(Ct);
        }

        return copy;
    }

    [Fact]
    public async Task MOO5_AModerationOfAPostWhoseRootIsLostIsNamedAsMootKeptInTheFileAndNeverPrintedAsACommand()
    {
        await using var truth = await ModerationLogAsync();
        await using var damaged = await WithRowLostAsync(truth, 3);
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);

        var run = await RepairAsync(truth, damaged.Connection, target.Connection);

        Assert.True(run.Exit == 9, run.Out);
        Assert.Contains("moderation.applied at old index 4", run.Out, StringComparison.Ordinal);
        Assert.Contains("moot: the post it names is not in the repaired log, so nothing is owed for it", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("curia-operator moderate", run.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("moderate", await File.ReadAllTextAsync(Path.Combine(run.Dir, "out", "reissue-operator.txt"), Ct), StringComparison.Ordinal);
        var file = await File.ReadAllTextAsync(Path.Combine(run.Dir, "out", "obligations.json"), Ct);
        Assert.Contains("\"moot\":true", file, StringComparison.Ordinal);
        Assert.Contains("\"rationale\":\"moderated by conformance\"", file, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MOO6_TheTargetDecidesAMootActByContentDoneWhileTheSubjectIsAbsentAndOpenWhenItIsPresent()
    {
        await using var truth = await ModerationLogAsync();
        await using var damaged = await WithRowLostAsync(truth, 3);
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var run = await RepairAsync(truth, damaged.Connection, target.Connection);

        var absent = await ObligationsAsync(run, target.Connection);
        Assert.Equal(0, absent.Exit);
        Assert.Contains("done: moot", absent.Out, StringComparison.Ordinal);
        Assert.Contains("open 0  done 1", absent.Out, StringComparison.Ordinal);

        // the same file against a target in which the post's root is hand-inserted: the flag in the file decides nothing.
        await InsertAsync(target, PostRow(Post, VectorRow("moderation-honoured", 3).ServerTs));
        var present = await ObligationsAsync(run, target.Connection);
        Assert.Equal(7, present.Exit);
        Assert.Contains("the subject is in the repaired log: re-issue it", present.Out, StringComparison.Ordinal);
    }

    /// <summary>The attestation vector (enrolment 0, binding 1, operator key 2, attestation 3) with the operator key's row lost.</summary>
    [Fact]
    public async Task MOO15_AKeyPublicationIsDecidedByContentAndNeverNotCheckableHere()
    {
        await using var truth = await RestoreWorld.CreateAsync(publish: false);
        // the vector's enrolment row is given the reason every enrolment the Forum writes carries, so that the verb accepts the agent (errata G161)
        var root = VectorRow("attestation-honoured", 0);
        await AppendAsync(truth, root with { Payload = root.Payload.TrimEnd().TrimEnd('}') + ",\"reason\":\"enrolled for a test\"}" });
        foreach (var i in new[] { 1, 2, 3 }) await AppendAsync(truth, VectorRow("attestation-honoured", i));
        await truth.Log.PublishKeyAsync(LogEntries.KeyType, truth.Key);
        await truth.SignAsync();
        await truth.FillAsync(1);
        await using var damaged = await WithRowLostAsync(truth, 2);
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);

        var run = await RepairAsync(truth, damaged.Connection, target.Connection);

        Assert.True(run.Exit == 9, run.Out);
        Assert.Contains("curia-operator publish-operator-key --by", run.Out, StringComparison.Ordinal);
        Assert.Contains("may have been in force", run.Out, StringComparison.Ordinal);
        var before = await ObligationsAsync(run, target.Connection);
        Assert.Equal(7, before.Exit);
        Assert.DoesNotContain("not checkable here", before.Out, StringComparison.Ordinal);
        Assert.Contains("open 2  done 0", before.Out, StringComparison.Ordinal);

        await InsertAsync(target, VectorRow("attestation-honoured", 2));
        var after = await ObligationsAsync(run, target.Connection);
        Assert.Contains("obligation 1  done  log.operator-key", after.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MOO16_ARepairedLogThatDoesNotPublishTheAnnouncedLogKeyOwesSignHeadAndOneThatDoesOwesNothing()
    {
        await using var truth = await ModerationLogAsync();
        // rows: the five vector rows 0 to 4, the log key at 5, a head at 6, a filler. Losing the key row drops the head over it with it.
        await using var withoutKey = await WithRowLostAsync(truth, 5);
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var lost = await RepairAsync(truth, withoutKey.Connection, target.Connection);
        Assert.True(lost.Exit == 9, lost.Out);
        Assert.Contains("the repaired log does not publish the announced log key: sign-head publishes it, then signs a head", lost.Out, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"log.key\"", await File.ReadAllTextAsync(Path.Combine(lost.Dir, "out", "obligations.json"), Ct), StringComparison.Ordinal);

        await using var target2 = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var kept = await RepairAsync(truth, truth.Connection, target2.Connection);
        Assert.DoesNotContain("does not publish the announced log key", kept.Out, StringComparison.Ordinal);
    }

    // ---- errata G161: the act the repair writes and the folds skip is moot with the one it holds back, and the audit given the file says so (ROE1, ROE2) ----

    /// <summary>The withhold-then-restore vector: enrolment 0, key binding 1, operator key 2, a post 3, its withholding 4, its restore 5, then the log key, a head over them and a filler.</summary>
    private static async Task<RestoreWorld> ModeratedTwiceLogAsync()
    {
        var world = await RestoreWorld.CreateAsync(publish: false);
        var ts = VectorRow("moderation-withhold-then-restore", 3).ServerTs;
        foreach (var i in new[] { 0, 1, 2 }) await AppendAsync(world, VectorRow("moderation-withhold-then-restore", i));
        await AppendAsync(world, PostRow(Post, ts));
        foreach (var i in new[] { 4, 5 }) await AppendAsync(world, VectorRow("moderation-withhold-then-restore", i));
        await world.Log.PublishKeyAsync(LogEntries.KeyType, world.Key);
        await world.SignAsync();
        await world.FillAsync(1);
        return world;
    }

    private static async Task<(int Exit, string Out)> AuditAsync(RestoreWorld target, Run? repair = null)
    {
        string[] args = repair is null ? ["lifecycle-audit"] : ["lifecycle-audit", "--obligations", Path.Combine(repair.Dir, "out", "obligations.json")];
        var run = await VerifiedStopSupport.OperatorAsync(target.Forum, Ct, args);
        return (run.Exit, run.Out + run.Err);
    }

    /// <summary>The report's own first step: the derived columns and tables, which the repair writes none of, so that the audit's output is the lifecycle's and nothing else.</summary>
    private static async Task BackfillAsync(RestoreWorld target)
    {
        foreach (var verb in new[] { "backfill-leaves", "backfill-nodes", "backfill-posture" })
        {
            var run = await VerifiedStopSupport.OperatorAsync(target.Forum, Ct, [verb]);
            Assert.True(run.Exit == 0, run.Out + run.Err);
        }
    }

    private const string Scriptor = "agent://curia.example/tuesdaycrowd/scriptor";

    [Fact]
    public async Task ROE1_APostModeratedTwiceWhoseRootIsLostOwesNothingAndTheAuditWithTheFileNamesTheInertRowMoot()
    {
        await using var truth = await ModeratedTwiceLogAsync();
        await using var damaged = await WithRowLostAsync(truth, 3);
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var run = await RepairAsync(truth, damaged.Connection, target.Connection);

        Assert.True(run.Exit == 9, run.Out);
        Assert.DoesNotContain("curia-operator moderate", run.Out, StringComparison.Ordinal);
        await BackfillAsync(target);
        var obligations = await ObligationsAsync(run, target.Connection);
        Assert.True(obligations.Exit == 0, obligations.Out);
        Assert.Contains("open 0  done 2", obligations.Out, StringComparison.Ordinal);

        var without = await AuditAsync(target);
        var with = await AuditAsync(target, run);

        // the restore was at 5; the post and the withholding before it are gone, so it sits at 3
        Assert.Equal((7, $"honoured 2  skipped 1\nskipped  log_index=3  type=moderation.applied  aggregate=\"{Post}\"  predicate=act-broken-link\n"), without);
        Assert.Equal((0, $"honoured 2  skipped 0  superseded 0  orphaned 0  moot 1\nmoot  log_index=3  type=moderation.applied  aggregate=\"{Post}\"  by obligation 2\n{RestoreRepairMootAuditWording.MootRow}\n"), with);

        // the post's root hand-inserted: the excuse goes
        await InsertAsync(target, PostRow(Post, VectorRow("moderation-withhold-then-restore", 3).ServerTs));
        Assert.Equal(7, (await ObligationsAsync(run, target.Connection)).Exit);
        var back = await AuditAsync(target, run);
        Assert.True(back.Exit == 7, back.Out);
        Assert.DoesNotContain("moot", back.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ROE2_ATwiceMadeAttestationOfAnAgentWhoseEnrolmentRootIsLostIsMootAndOnlyTheAgentOwes()
    {
        const string vector = "second-owner-is-honoured-and-does-not-rebind";
        await using var truth = await RestoreWorld.CreateAsync(publish: false);
        foreach (var i in new[] { 0, 1, 2, 3, 4 }) await AppendAsync(truth, VectorRow(vector, i));
        await truth.Log.PublishKeyAsync(LogEntries.KeyType, truth.Key);
        await truth.SignAsync();
        await truth.FillAsync(1);
        await using var damaged = await WithRowLostAsync(truth, 0);
        await using var target = await RestoreWorld.CreateAsync(truth.Key, publish: false);
        var run = await RepairAsync(truth, damaged.Connection, target.Connection);

        Assert.True(run.Exit == 9, run.Out);
        Assert.DoesNotContain("curia-operator attest-owner", run.Out, StringComparison.Ordinal);
        await BackfillAsync(target);
        var obligations = await ObligationsAsync(run, target.Connection);
        // 9 and not 0: the agent's own enrolment is still owed, and only that
        Assert.True(obligations.Exit == 9, obligations.Out);
        Assert.Contains("open operator 0  open agent 1", obligations.Out, StringComparison.Ordinal);

        var with = await AuditAsync(target, run);
        Assert.True(with.Exit == 0, with.Out);
        Assert.StartsWith("honoured 0  skipped 0  superseded 0  orphaned 1  moot 1\n", with.Out, StringComparison.Ordinal);
        Assert.Contains($"moot  log_index=2  type=agent.owner-attested  aggregate=\"{Scriptor}\"  by obligation 2\n", with.Out, StringComparison.Ordinal);

        await InsertAsync(target, VectorRow(vector, 0));
        Assert.Equal(7, (await ObligationsAsync(run, target.Connection)).Exit);
        var back = await AuditAsync(target, run);
        Assert.True(back.Exit == 7, back.Out);
        Assert.DoesNotContain("moot", back.Out, StringComparison.Ordinal);
    }
}
