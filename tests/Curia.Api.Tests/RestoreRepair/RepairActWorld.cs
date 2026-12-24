using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Curia.Api.Tests.RestoreCheck;
using Curia.Application.Credentials;
using Curia.Canon;
using Curia.Canon.Canonical;
using Curia.Canon.Json;
using Curia.Canon.Jws;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Keys;
using Curia.OperatorTool;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests.RestoreRepair;

/// <summary>
/// A log with one enrolled agent, the test's own operator key and acts signed with it, as the operator's verbs would sign them (R6.66): the statement's canonical form, a detached ES256 JWS under
/// <c>curia-operator-act+jws</c>, and the row's members beside them. The tests write the rows themselves, so that what a repair reads is not what the writer under test made.
/// </summary>
internal sealed class RepairActWorld : IAsyncDisposable
{
    internal const string Agent = "agent://curia.example/tuesdaycrowd/scriptor";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pem;

    private RepairActWorld(RestoreWorld world, string pem, OperatorActsSigningKey key)
    {
        _pem = pem;
        World = world;
        Key = key;
    }

    /// <summary>Runs a printed <c>curia-operator</c> line against <paramref name="target"/> with this world's operator-acts key: a shell splits the line into words, and the tool gets them.</summary>
    internal async Task<(int Exit, string Out)> RunPrintedAsync(string line, RestoreWorld target)
    {
        Assert.StartsWith("curia-operator ", line, StringComparison.Ordinal);
        var shell = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
        shell.ArgumentList.Add("-c");
        shell.ArgumentList.Add("printf '%s\\n' " + line["curia-operator ".Length..]);
        using var process = Process.Start(shell)!;
        var words = (await process.StandardOutput.ReadToEndAsync(Ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        await process.WaitForExitAsync(Ct);
        return await OperatorAsync(target, words);
    }

    /// <summary>The operator tool over <paramref name="target"/>, holding this world's operator-acts key and no other.</summary>
    internal async Task<(int Exit, string Out)> OperatorAsync(RestoreWorld target, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(
            args, target.Connection, target.Forum.Clock, target.Forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct,
            readOperatorActsSigningKeyPem: () => _pem);
        return (exit, stdout.ToString() + stderr.ToString());
    }

    internal RestoreWorld World { get; }

    internal OperatorActsSigningKey Key { get; }

    /// <summary>The position of the enrolment root: the chain's start.</summary>
    internal long Root { get; private set; }

    internal static JsonValue Parse(string text) => JsonReader.Parse(Encoding.UTF8.GetBytes(text), AdmitLimits.Default).Match(v => v, e => throw new InvalidOperationException(e.Type));

    private static string VectorPayload(int index)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir!.FullName, "conformance", "operator-acts", "suspension-honoured", "entries", index.ToString(CultureInfo.InvariantCulture) + ".json")));
        return doc.RootElement.GetProperty("entry").GetProperty("payload").GetRawText();
    }

    /// <summary><paramref name="before"/> filler rows, then the enrolment root and its key binding, then the operator key.</summary>
    internal static async Task<RepairActWorld> CreateAsync(int before = 2)
    {
        var pem = OperatorActsSigningKey.GeneratePem();
        var key = OperatorActsSigningKey.FromPem(pem);
        var world = await RestoreWorld.CreateAsync(publish: false);
        var w = new RepairActWorld(world, pem, key);
        await world.FillAsync(before);
        w.Root = before;
        await world.Log.AppendAsync(Agent, "agent.enrolled", Parse(VectorPayload(0)));
        await world.Log.AppendAsync(Agent, "agent.key-bound", Parse(VectorPayload(1)));
        await w.PublishOperatorKeyAsync(world);
        return w;
    }

    internal Task PublishOperatorKeyAsync(RestoreWorld into) => into.Log.PublishLooseKeyAsync(LogEntries.OperatorKeyType, Key.Kid, Key.PublicJwk());

    /// <summary>The log key, a head over every row so far, and one filler row after it: everything before the head is proven.</summary>
    internal async Task ProveAsync()
    {
        await World.Log.PublishKeyAsync(LogEntries.KeyType, World.Key);
        await World.SignAsync();
        await World.FillAsync(1);
    }

    private sealed class Signer(IOperatorActSigner port) : IAgentSigner
    {
        public string Alg => "ES256";

        public string Kid => port.Kid;

        public ReadOnlyMemory<byte> PublicKey => ReadOnlyMemory<byte>.Empty;

        public byte[] Sign(ReadOnlySpan<byte> signingInput) => port.SignStatement(signingInput).Match(s => s, e => throw new InvalidOperationException(e.Type));
    }

    /// <summary>The row of one act: <paramref name="members"/> are the statement's; the row states them beside the statement and its signature.</summary>
    internal JsonValue.Object Signed(params (string Name, JsonValue Value)[] members)
    {
        var statement = new JsonValue.Object([.. members.Select(m => new KeyValuePair<string, JsonValue>(m.Name, m.Value))]);
        var canonical = CanonicalJson.CanonicalizeWithNfc(statement).Match(c => c, e => throw new InvalidOperationException(e.Type));
        var es256 = new Es256Adapter();
        var jws = new DetachedJws(new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = es256 }, new Dictionary<string, IContentVerifier>(StringComparer.Ordinal), "curia-operator-act+jws");
        var signature = jws.Sign(canonical, new Signer(Key)).Match(s => s.Compact, e => throw new InvalidOperationException(e.Type));
        return new JsonValue.Object([
            .. statement.Members.Where(m => m.Key is not ("typ" or "prev" or "prev_leaf")),
            new("statement", new JsonValue.String(Encoding.UTF8.GetString(canonical.Span))),
            new("authorization", new JsonValue.String(signature)),
        ]);
    }

    internal static (string, JsonValue) S(string name, string value) => (name, new JsonValue.String(value));

    internal static (string, JsonValue) N(string name, long value) => (name, new JsonValue.Number(value));

    /// <summary>A signed suspension or lift whose <c>prev</c> is the row at <paramref name="prev"/> of <paramref name="into"/>'s log.</summary>
    internal async Task<JsonValue.Object> SuspensionRowAsync(RestoreWorld into, string effect, long prev, string? reason = null)
    {
        var log = await into.Log.ReadAllAsync();
        var leaf = LogLeaf.Hash(log[(int)prev]).Match(h => LogEntries.Prefixed(h), e => throw new InvalidOperationException(e.Type));
        return Signed(
            S("actor_id", "operator:ops"), S("agent_id", Agent), S("effect", effect), N("prev", prev), S("prev_leaf", leaf),
            S("reason", reason ?? (effect == "suspend" ? "anomaly" : "review-complete")), S("typ", "curia.suspension/1"));
    }

    /// <summary>Appends a signed suspension or lift to the world's log and returns its position.</summary>
    internal async Task<long> SuspensionAsync(string effect, long prev)
    {
        var row = await SuspensionRowAsync(World, effect, prev);
        var at = await World.Log.CountAsync();
        await World.Log.AppendAsync(Agent, "agent.suspension-applied", row);
        return at;
    }

    internal JsonValue.Object Moderation(string post, string effect, long prev) => Signed(
        S("actor_id", "operator:ops"), ("adjudicates", new JsonValue.Array([])), S("category", "spam"), S("digest", "sha256:" + new string('a', 64)),
        S("effect", effect), S("moderator", "human"), S("post_id", post), N("prev", prev), S("rationale", "a signed record"), S("typ", "curia.moderation/1"));

    /// <summary>A copy of the log as it stands: the six columns the append writes, in order, and the stored nodes.</summary>
    internal async Task<RestoreWorld> CopyAsync()
    {
        var copy = await RestoreWorld.CreateAsync(World.Key, publish: false);
        await using var source = new NpgsqlDataSourceBuilder(World.Connection).Build();
        await using var target = new NpgsqlDataSourceBuilder(copy.Connection).Build();
        await using (var read = source.CreateCommand("SELECT event_id, event_type, aggregate_id, actor_id, payload::text, server_ts FROM events ORDER BY seq"))
        await using (var reader = await read.ExecuteReaderAsync(Ct))
            while (await reader.ReadAsync(Ct))
            {
                await using var insert = target.CreateCommand("INSERT INTO events (event_id, event_type, aggregate_id, actor_id, payload, server_ts) VALUES ($1, $2, $3, $4, $5::jsonb, $6)");
                for (var i = 0; i < 6; i++) insert.Parameters.Add(new NpgsqlParameter { Value = await reader.IsDBNullAsync(i, Ct) ? DBNull.Value : reader.GetValue(i) });
                await insert.ExecuteNonQueryAsync(Ct);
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

    internal static Task LoseAsync(RestoreWorld copy, long position) =>
        copy.DamageAsync($"DELETE FROM events WHERE seq = (SELECT seq FROM events ORDER BY seq OFFSET {position.ToString(CultureInfo.InvariantCulture)} LIMIT 1)");

    public async ValueTask DisposeAsync()
    {
        Key.Dispose();
        await World.DisposeAsync();
    }

    /// <summary>A file of the output directory, or nothing where the verb refused and wrote none.</summary>
    private static async Task<string> Written(string path) => File.Exists(path) ? await File.ReadAllTextAsync(path, Ct) : string.Empty;

    internal sealed record Repair(int Exit, string Out, string Reissue, string Obligations, string Dir) : IDisposable
    {
        public void Dispose() => Directory.Delete(Dir, recursive: true);

        /// <summary>The lines of the re-issue file a shell would run.</summary>
        internal IReadOnlyList<string> Runnable => [.. Reissue.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#'))];
    }

    /// <summary>The file <c>--log-keys</c> names: the log key alone (an older saved body) unless a test sets the body a Forum serves now.</summary>
    internal string? Announced { get; set; }

    /// <summary>Arguments a test adds to the verb's.</summary>
    internal IReadOnlyList<string> Extra { get; set; } = [];

    /// <summary>The body of <c>GET /v1/log/jwks</c> as a Forum serves it: the log key, and the operator and declaration keys a test gives it.</summary>
    internal string Body(OperatorActsSigningKey? operatorKey = null, OperatorActsSigningKey? declarationKey = null)
    {
        static string Entries(OperatorActsSigningKey? key) => key is null
            ? "[]"
            : "[" + Encoding.UTF8.GetString(CanonicalJson.Canonicalize(new JsonValue.Object([
                .. key.PublicJwk().Members, new("log_index", new JsonValue.Number(0)), new("valid_from", new JsonValue.String("2026-11-30T00:00:00.000000Z"))])).Match(b => b.ToArray(), e => throw new InvalidOperationException(e.Type))) + "]";
        var log = RestoreWorld.AnnouncedJson(World.Key);
        return log[..^1] + ",\"operator_keys\":" + Entries(operatorKey) + ",\"declaration_keys\":" + Entries(declarationKey) + "}";
    }

    /// <summary>The row of one declaration of compromise, signed by <paramref name="key"/> as the verb signs it (R4.18).</summary>
    internal static JsonValue.Object Declaration(OperatorActsSigningKey key, long fromIndex, long prev)
    {
        var statement = new JsonValue.Object([
            new("agent_id", new JsonValue.String(Agent)), new("from_index", new JsonValue.Number(fromIndex)),
            new("kids", new JsonValue.Array([new JsonValue.String("conformance-ed25519-minimal")])), new("prev", new JsonValue.Number(prev)),
            new("reason", new JsonValue.String("operator-observed")), new("typ", new JsonValue.String(KeyStatements.CompromiseStatementTyp))]);
        var canonical = CanonicalJson.CanonicalizeWithNfc(statement).Match(c => c, e => throw new InvalidOperationException(e.Type));
        var jws = new DetachedJws(new Dictionary<string, IContentSigner>(StringComparer.Ordinal) { ["ES256"] = new Es256Adapter() }, new Dictionary<string, IContentVerifier>(StringComparer.Ordinal), KeyStatements.CompromiseHeaderTyp);
        var signature = jws.Sign(canonical, new Signer(key)).Match(s => s.Compact, e => throw new InvalidOperationException(e.Type));
        return new JsonValue.Object([
            .. statement.Members.Where(m => m.Key != "typ"),
            new("statement", new JsonValue.String(Encoding.UTF8.GetString(canonical.Span))),
            new("declaration", new JsonValue.String(signature)),
        ]);
    }

    internal async Task<Repair> RepairAsync(RestoreWorld target, params RestoreWorld[] sources)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sus-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        var keys = Path.Combine(dir, "announced.json");
        await File.WriteAllTextAsync(keys, Announced ?? RestoreWorld.AnnouncedJson(World.Key), Ct);
        var env = new Dictionary<string, string> { ["T"] = target.Connection };
        var args = new List<string> { "--log-keys", keys };
        for (var i = 0; i < sources.Length; i++)
        {
            var name = "S" + i.ToString(CultureInfo.InvariantCulture);
            env[name] = sources[i].Connection;
            args.AddRange(["--source-var", name]);
        }

        args.AddRange(["--target-var", "T", "--out", Path.Combine(dir, "out")]);
        args.AddRange(Extra);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreRepairVerb.RunAsync(args, n => env.GetValueOrDefault(n), TimeProvider.System, stdout, stderr, Ct);
        var outDir = Path.Combine(dir, "out");
        return new Repair(
            exit,
            stdout.ToString() + stderr.ToString(),
            await Written(Path.Combine(outDir, "reissue-operator.txt")),
            await Written(Path.Combine(outDir, "obligations.json")),
            dir);
    }

    internal static async Task<(int Exit, string Out)> ObligationsAsync(Repair repair, RestoreWorld target)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await RestoreObligationsVerb.RunAsync(["--obligations", Path.Combine(repair.Dir, "out", "obligations.json"), "--source-var", "T"], n => n == "T" ? target.Connection : null, TimeProvider.System, stdout, stderr, Ct);
        return (exit, stdout.ToString() + stderr.ToString());
    }

    internal static async Task<(int Exit, string Out)> AuditAsync(Repair repair, RestoreWorld target)
    {
        var run = await VerifiedStopSupport.OperatorAsync(target.Forum, Ct, ["lifecycle-audit", "--obligations", Path.Combine(repair.Dir, "out", "obligations.json")]);
        return (run.Exit, run.Out + run.Err);
    }

    /// <summary>The report's own first step, so that the audit's output is the lifecycle's and nothing else.</summary>
    internal static async Task BackfillAsync(RestoreWorld target)
    {
        foreach (var verb in new[] { "backfill-leaves", "backfill-nodes", "backfill-posture" })
        {
            var run = await VerifiedStopSupport.OperatorAsync(target.Forum, Ct, [verb]);
            Assert.True(run.Exit == 0, run.Out + run.Err);
        }
    }
}
