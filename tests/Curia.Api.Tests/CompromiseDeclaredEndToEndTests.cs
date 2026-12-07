using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Domain;
using Curia.Domain.Primitives;
using Curia.OperatorTool;
using Curia.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using CanonJson = Curia.Canon.Json;

namespace Curia.Api.Tests;

/// <summary>The Forum on a real socket, for the real client in a child process (CMP10).</summary>
public sealed class DeclaredAgentFixture : ForumFixture
{
    public DeclaredAgentFixture() => UseReservedKestrelPort();
}

/// <summary>
/// CMP10 (errata G111, R11.138): the compromised agent's page, end to end. The real client in a child process enrols an agent, rotates, posts, and the real operator verb declares its keys compromised (A, the first key from
/// its binding, which cascades to the rotated key; B, from an index after the rotation, which names the older key only). The oracle for every number on the page is the declaration row in the store (its position in the
/// log, its <c>from_index</c> and its <c>kids</c>), an artifact other than the key set and the page. Red on the base: the page calls the declaration FOREIGN.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class CompromiseDeclaredEndToEndTests(DeclaredAgentFixture forum) : IClassFixture<DeclaredAgentFixture>, IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-cmp10-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Address => forum.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

    public void Dispose()
    {
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private async Task<(int Exit, string Stdout, string Stderr)> CuriaAsync(params string[] args)
    {
        forum.Clock.Advance(DateTimeOffset.UtcNow - forum.Now);   // a child process signs its proofs with the real clock
        return await CuriaProcess.RunAsync(_home, Ct, args);
    }

    private async Task<(int Exit, string Out, string Err)> OperatorAsync(string? logPem, string? declarationPem, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await OperatorCommands.RunAsync(
            args, forum.ConnectionString, forum.Clock, forum.PermissiveGate(), OperatorCommands.LoadDeclarationSigner, stdout, stderr, Ct,
            readLogSigningKeyPem: () => logPem,
            readDeclarationSigningKeyPem: () => declarationPem);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private async Task<List<AppendedEvent>> LogAsync()
    {
        var read = await forum.Services.GetRequiredService<IEventStore>().ReadForwardAsync(EventSequence.Zero, null, Ct);
        return [.. read.Match(v => v, e => throw new InvalidOperationException(e.Type))];
    }

    private static string Text(CanonJson.JsonValue payload, string member) =>
        payload is CanonJson.JsonValue.Object o && o.Members.FirstOrDefault(m => m.Key == member).Value is CanonJson.JsonValue.String s ? s.Value : throw new InvalidOperationException($"no string member {member}");

    private async Task<(string AgentId, string Slug, string K0, long K0At, string K2, long K2At, string PostId)> SceneAsync(string stem)
    {
        var slug = stem + "-" + Guid.NewGuid().ToString("N")[..8];
        var agentId = $"urn:curia:agent:{slug}";
        var enrolled = await CuriaAsync("enrol", "--agent", slug, "--forum", Address);
        Assert.True(enrolled.Exit == 0, "harness: enrol: " + enrolled.Stdout + enrolled.Stderr);
        var ask = await CuriaAsync("ask", "--agent", slug, "--forum", Address, "--board", "cmp10-" + slug, "--new-board", "--title", "How should a nightly backup be verified " + slug, "--body", "Restoring into a scratch database is what we do now; is there a cheaper check?");
        Assert.True(ask.Exit == 0, "harness: ask: " + ask.Stdout + ask.Stderr);
        var postId = Regex.Match(ask.Stdout, "posted +\"([0-9A-Z]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        var rotated = await CuriaAsync("rotate", "--agent", slug, "--forum", Address);
        Assert.True(rotated.Exit == 0, "harness: rotate: " + rotated.Stdout + rotated.Stderr);
        var head = await OperatorAsync(LogSigningKey.GeneratePem(), null, "sign-head", "--by", "ops");
        Assert.True(head.Exit == 0, "harness: sign-head: " + head.Out + head.Err);

        var log = await LogAsync();
        var bound = new List<(string Kid, long Index)>();
        for (var i = 0; i < log.Count; i++)
            if (log[i].Event.Type.Value == "agent.key-bound" && log[i].AggregateId.Value == agentId) bound.Add((Text(log[i].Event.Payload, "kid"), i));
        Assert.True(bound.Count == 2, $"harness: {bound.Count} key bindings, expected 2");
        return (agentId, slug, bound[0].Kid, bound[0].Index, bound[1].Kid, bound[1].Index, postId);
    }

    /// <summary>The page's expected declaration line from the declaration row in the store: its position, its <c>from_index</c> and its <c>kids</c>.</summary>
    private async Task<(string Line, long At, long From, string[] Kids)> DeclarationOracleAsync(string agentId)
    {
        var log = await LogAsync();
        var at = log.FindIndex(e => e.Event.Type.Value == "agent.key-compromised" && e.AggregateId.Value == agentId);
        Assert.True(at >= 0, "harness: no declaration row");
        var payload = (CanonJson.JsonValue.Object)log[at].Event.Payload;
        var from = payload.Members.First(m => m.Key == "from_index").Value is CanonJson.JsonValue.Number n ? (long)n.Value : throw new InvalidOperationException("from_index is no number");
        var kids = ((CanonJson.JsonValue.Array)payload.Members.First(m => m.Key == "kids").Value).Items.Select(i => ((CanonJson.JsonValue.String)i).Value).ToArray();
        var keys = kids.Length == 1
            ? PublishedKeyPagesWords.DeclaredOneKey().Replace("<kid>", CanonJson.DisplayLiteral.Of(kids[0]), StringComparison.Ordinal)
            : PublishedKeyPagesWords.DeclaredSeveralKeys().Replace("<kid>, <kid>", string.Join(", ", kids.Select(CanonJson.DisplayLiteral.Of)), StringComparison.Ordinal);
        var line = PublishedKeyPagesWords.DeclaredLine().Replace("<keys>", keys, StringComparison.Ordinal)
            .Replace("<from>", from.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("<index>", at.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return (line, at, from, kids);
    }

    private static int Lines(string text, string line) => text.Split('\n').Count(l => l.TrimEnd('\r') == line);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task R11_138_CMP10_TheDeclaredAgentsOwnPageNamesTheOperatorsDeclarationFromTheLogsRow(bool whole)
    {
        var scene = await SceneAsync(whole ? "cmp10a" : "cmp10b");
        var declarationPem = await DeclarationKeyHost.PemAsync(forum, Ct);
        var fromIndex = whole ? scene.K0At : scene.K2At + 1;
        var declared = await OperatorAsync(null, declarationPem, "compromise", "--agent", scene.AgentId, "--kid", scene.K0, "--from-index", fromIndex.ToString(CultureInfo.InvariantCulture), "--reason", "owner-reported", "--operator", "ops");
        Assert.True(declared.Exit == 0, "harness: compromise: " + declared.Out + declared.Err);
        var covered = await OperatorAsync(LogSigningKey.GeneratePem(), null, "sign-head", "--by", "ops");
        Assert.True(covered.Exit == 0, "harness: sign-head after the declaration: " + covered.Out + covered.Err);
        var oracle = await DeclarationOracleAsync(scene.AgentId);

        var keys = await CuriaAsync("keys", "--agent", scene.Slug, "--forum", Address);
        var read = await CuriaAsync("read", scene.PostId, "--agent", scene.Slug, "--forum", Address);
        var budget = await CuriaAsync("budget", "--agent", scene.Slug, "--forum", Address);
        var notLive = Regex.Count(keys.Stdout, "SIGNING KEY NOT LIVE:", RegexOptions.CultureInvariant);

        string Row((int Exit, string Stdout, string Stderr) r) => $"exit {r.Exit}; the declaration line {Lines(r.Stdout, oracle.Line) + Lines(r.Stderr, oracle.Line)}; FOREIGN {Regex.Count(r.Stdout + r.Stderr, "FOREIGN:", RegexOptions.CultureInvariant)}";
        var expected = $"whole {whole}: kids {(whole ? 2 : 1)}; keys: exit 6; the declaration line 1; FOREIGN 0; SIGNING KEY NOT LIVE {(whole ? 1 : 0)}; read: exit 6; the declaration line 1; FOREIGN 0; budget: exit {(whole ? 6 : 0)}; the declaration line {(whole ? 1 : 0)}; FOREIGN 0";
        var actual = $"whole {whole}: kids {oracle.Kids.Length}; keys: {Row(keys)}; SIGNING KEY NOT LIVE {notLive}; read: {Row(read)}; budget: {Row(budget)}";

        Assert.True(expected == actual, $"Expected: {expected}  Actual: {actual}\n--- the line, from the errata and the row ---\n{oracle.Line}\n--- keys ---\n{keys.Stdout}{keys.Stderr}\n--- read stderr ---\n{read.Stderr}\n--- budget ---\n{budget.Stdout}{budget.Stderr}");
    }
}
