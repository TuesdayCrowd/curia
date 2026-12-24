using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives.Boundary;
using Curia.Infrastructure;

namespace Curia.OperatorTool;

/// <summary>
/// <c>suspend</c>, <c>lift-suspension</c> and <c>suspensions</c> (errata G163, fourth part, R12.29): R12.10's agent grain. The first two sign with the operator-acts key and append through
/// <see cref="RecordSuspension"/>; the third reads and writes nothing. There is no dry run and no prompt, as <c>moderate</c> and <c>attest-owner</c> have none: the other verb undoes an act, and the row stays public.
/// </summary>
internal static class SuspensionVerbs
{
    public const string Suspend = "suspend";
    public const string LiftSuspension = "lift-suspension";
    public const string List = "suspensions";

    public static async Task<int> WriteAsync(
        string verb,
        IReadOnlyList<string> argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        CancellationToken cancellationToken)
    {
        var effect = verb == LiftSuspension ? SuspensionTerms.Lift : SuspensionTerms.Suspend;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < argv.Count; i++)
        {
            var arg = argv[i];
            if (arg is not ("--agent" or "--reason" or "--by"))
                return await OperatorCommands.UsageErrorAsync(stderr, $"unexpected argument '{TerminalText.Line(arg)}'. {verb} takes --agent <agent-id> --reason <word> --by <operator-role>.").ConfigureAwait(false);
            if (i + 1 >= argv.Count)
                return await OperatorCommands.UsageErrorAsync(stderr, $"{arg} needs a value.").ConfigureAwait(false);
            values[arg[2..]] = argv[++i];
        }

        foreach (var required in (string[])["agent", "reason", "by"])
            if (!values.TryGetValue(required, out var given) || string.IsNullOrWhiteSpace(given))
                return await OperatorCommands.UsageErrorAsync(stderr, $"--{required} is required.").ConfigureAwait(false);

        // The operator namespace, applied once here as attest-owner applies it (plan D4).
        var role = values["by"];
        var actorValue = role.StartsWith("operator:", StringComparison.Ordinal) ? role : "operator:" + role;
        if (!ActorId.Create(actorValue).TryGetValue(out var actor, out _))
            return await OperatorCommands.UsageErrorAsync(stderr, "--by <operator-role> is required.").ConfigureAwait(false);

        // R12.18: before the operator-acts key is parsed or used.
        if (await OperatorCommands.HeldWithAnotherKeyAsync(stderr, verb, readLogSigningKeyPem, readDeclarationSigningKeyPem).ConfigureAwait(false) is { } sharedExit)
            return sharedExit;

        using var actsKey = await OperatorCommands.LoadOperatorActsKeyAsync(stderr, readOperatorActsSigningKeyPem).ConfigureAwait(false);
        if (actsKey is null)
            return ExitCode.Environment;

        Curia.Domain.Primitives.Result<SuspensionRecorded> result;
        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            result = await new RecordSuspension(adapters.EventStore, OperatorCommands.Verifier, clock)
                .RecordAsync(AgentId.Parse(values["agent"], "agent"), effect, values["reason"], actor, actsKey, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!result.TryGetValue(out var recorded, out var error))
            return await OperatorCommands.RefuseAsync(stderr, error!).ConfigureAwait(false);

        foreach (var line in Recorded(effect, values["reason"], actor.Value, recorded!))
            await stdout.WriteLineAsync(line).ConfigureAwait(false);
        return ExitCode.Ok;
    }

    private static IEnumerable<string> Recorded(string effect, string reason, string actor, SuspensionRecorded recorded)
    {
        var suspend = effect == SuspensionTerms.Suspend;
        yield return $"{(suspend ? "suspended" : "lifted"),-11}{DisplayLiteral.Of(recorded.Agent)}";
        yield return $"reason     {reason}";
        yield return $"by         {DisplayLiteral.Of(actor)}";
        yield return $"log index  {recorded.LogIndex.ToString(CultureInfo.InvariantCulture)}";
        yield return $"at         {recorded.At.ToString("O", CultureInfo.InvariantCulture)}";

        if (suspend)
        {
            yield return SuspensionVerbWording.Suspended;
            if (recorded.NoLiveKey) yield return SuspensionVerbWording.NoLiveKeySuspended;
            yield return SuspensionVerbWording.Limits;
            yield return SuspensionVerbWording.Build;
            yield return SuspensionVerbWording.Public;
            if (ShellWord(recorded.Agent) is { } word)
            {
                yield return $"  curia-operator lift-suspension --agent {word} --reason 'REASON' --by 'ROLE'";
                yield return SuspensionVerbWording.UndoChoices;
            }
            else
            {
                yield return SuspensionVerbWording.NoUndoLine;
            }

            yield return SuspensionVerbWording.SignAHead;
        }
        else
        {
            yield return recorded.NoLiveKey ? SuspensionVerbWording.NoLiveKeyLifted : SuspensionVerbWording.Lifted;
            if (!recorded.NoLiveKey)
            {
                yield return SuspensionVerbWording.LiftWarning;
                if (ShellWord(recorded.Agent) is { } again)
                {
                    yield return $"  curia-operator suspend --agent {again} --reason 'REASON' --by 'ROLE'";
                    yield return SuspensionVerbWording.AgainChoices;
                }
            }
        }

        if (suspend && !recorded.Attested)
        {
            yield return SuspensionVerbWording.NoAttestation;
        }
        else if (suspend)
        {
            yield return SuspensionVerbWording.OnlyAttested;
            yield return SuspensionVerbWording.SameOwner;
            if (recorded.SameOwner.IsEmpty) yield return "  " + SuspensionVerbWording.NoneAttested;
            foreach (var other in recorded.SameOwner)
                yield return $"  {DisplayLiteral.Of(other.Agent)}  {(other.Suspended ? SuspensionVerbWording.AlsoSuspended : SuspensionVerbWording.NotSuspendedMark)}";
        }
    }

    /// <summary>The value as one shell word, or null where it holds a character a terminal does not show: no command is printed around such a value.</summary>
    private static string? ShellWord(string value) => ObligationText.IsPlain(value) ? RestoreRepairVerb.ShellQuote(value) : null;

    public static async Task<int> ListAsync(
        IReadOnlyList<string> argv,
        string connectionString,
        TimeProvider clock,
        ILifecycleAppendGate lifecycleGate,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        string? agent = null;
        for (var i = 0; i < argv.Count; i++)
        {
            if (argv[i] == "--agent" && i + 1 < argv.Count && agent is null && !string.IsNullOrWhiteSpace(argv[i + 1])) { agent = argv[++i]; continue; }
            return await OperatorCommands.UsageErrorAsync(stderr, $"unexpected argument '{TerminalText.Line(argv[i])}'. suspensions takes [--agent <agent-id>].").ConfigureAwait(false);
        }

        IReadOnlyList<AppendedEvent> log;
        var adapters = new PostgresAdapters(connectionString, clock, lifecycleGate);
        await using (adapters.ConfigureAwait(false))
        {
            var read = await adapters.EventStore.ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (!read.TryGetValue(out var events, out var readError))
                return await OperatorCommands.RefuseAsync(stderr, readError!).ConfigureAwait(false);
            log = events!;
        }

        var verified = OperatorCommands.Verifier.OfLog(log);
        var inForce = SuspensionRecords.InForce(verified);
        if (agent is null)
        {
            if (inForce.IsEmpty) await stdout.WriteLineAsync(SuspensionVerbWording.Nothing).ConfigureAwait(false);
            foreach (var line in inForce.SelectMany(Block))
                await stdout.WriteLineAsync(line).ConfigureAwait(false);
            await SayUnhonouredAsync(stdout, SuspensionRecords.Unhonoured(verified, null)).ConfigureAwait(false);
            return ExitCode.Ok;
        }

        // A mistyped id must not read as an agent with nothing suspended and nothing posted.
        if (!AgentId.Parse(agent, "agent").TryGetValue(out var id, out _) || verified.StandingOf(id!)?.EnrolledAt is null)
            return await OperatorCommands.RefuseAsync(stderr, SuspensionActErrors.NotEnrolled(agent)).ConfigureAwait(false);

        var own = inForce.FirstOrDefault(s => string.Equals(s.Agent, id!.Value, StringComparison.Ordinal));
        if (own is null)
            await stdout.WriteLineAsync($"agent      {DisplayLiteral.Of(id!.Value)}  {SuspensionVerbWording.NotSuspendedMark}").ConfigureAwait(false);
        else
            foreach (var line in Block(own))
                await stdout.WriteLineAsync(line).ConfigureAwait(false);

        await SayUnhonouredAsync(stdout, SuspensionRecords.Unhonoured(verified, id!)).ConfigureAwait(false);

        var posts = SuspensionRecords.PostsOf(log, id!);
        await stdout.WriteLineAsync(SuspensionVerbWording.Recorded).ConfigureAwait(false);
        if (posts.IsEmpty) await stdout.WriteLineAsync("  " + SuspensionVerbWording.Nothing).ConfigureAwait(false);
        foreach (var post in posts)
            await stdout.WriteLineAsync(
                $"  log index {post.LogIndex.ToString(CultureInfo.InvariantCulture)}  {post.At.ToString("O", CultureInfo.InvariantCulture)}  kind {DisplayLiteral.Of(post.Kind)}  post {DisplayLiteral.Of(post.PostId)}")
                .ConfigureAwait(false);
        await stdout.WriteLineAsync(SuspensionVerbWording.NotPosts).ConfigureAwait(false);
        if (!posts.IsEmpty)
        {
            await stdout.WriteLineAsync(SuspensionVerbWording.WithholdHow).ConfigureAwait(false);
            await stdout.WriteLineAsync("  curia-operator moderate --post 'POST-ID' --category 'CATEGORY' --effect 'withhold' --reason 'REASON' --by 'ROLE'").ConfigureAwait(false);
        }
        return ExitCode.Ok;
    }

    private static async Task SayUnhonouredAsync(TextWriter stdout, int count)
    {
        if (count > 0)
            await stdout.WriteLineAsync(RestoreRepairWording.Fill(SuspensionVerbWording.Unhonoured, count)).ConfigureAwait(false);
    }

    private static IEnumerable<string> Block(SuspensionInForce s) =>
    [
        $"suspended  {DisplayLiteral.Of(s.Agent)}",
        $"since      {s.Since.ToString("O", CultureInfo.InvariantCulture)}",
        $"reason     {DisplayLiteral.Of(s.Reason)}",
        $"by         {DisplayLiteral.Of(s.By)}",
        $"log index  {s.LogIndex.ToString(CultureInfo.InvariantCulture)}",
    ];
}
