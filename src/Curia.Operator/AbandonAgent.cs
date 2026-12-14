using System.Globalization;
using Curia.Application.Credentials;
using Curia.Application.Projections;
using Curia.Domain;
using Curia.Canon.Json;
using Curia.Infrastructure;

namespace Curia.OperatorTool;

/// <summary>
/// <c>curia-operator abandon-agent</c> (a stage after errata G126): signs the operator's statement that a lost agent's open, agent-owed obligation is let go, and writes it to a file. It appends nothing to the log, opens
/// the database read-only as <c>restore-obligations</c> does, and is handed the operator-acts key and no other (R12.18). It refuses before it signs an obligation that is not open, not owed by an agent, or has no
/// published first operator key to sign under.
/// </summary>
internal static class AbandonAgentVerb
{
    private static readonly CultureInfo N = CultureInfo.InvariantCulture;

    internal static async Task<int> RunAsync(
        IReadOnlyList<string> argv,
        Func<string, string?> readVariable,
        TimeProvider clock,
        TextWriter stdout,
        TextWriter stderr,
        Func<string?>? readLogSigningKeyPem,
        Func<string?>? readDeclarationSigningKeyPem,
        Func<string?>? readOperatorActsSigningKeyPem,
        CancellationToken cancellationToken)
    {
        string? obligations = null, variable = null, reason = null, output = null;
        int? ordinal = null;
        const string UsageText = "error: abandon-agent takes --obligations <file>, --obligation <ordinal>, --reason <text>, --out <file> and --source-var <NAME>.";
        for (var i = 0; i < argv.Count; i++)
        {
            if (i + 1 >= argv.Count)
            {
                await stderr.WriteLineAsync(UsageText).ConfigureAwait(false);
                return ExitCode.Usage;
            }

            switch (argv[i])
            {
                case "--obligations": obligations = argv[++i]; break;
                case "--source-var": variable = argv[++i]; break;
                case "--reason": reason = argv[++i]; break;
                case "--out": output = argv[++i]; break;
                case "--obligation" when int.TryParse(argv[i + 1], NumberStyles.None, N, out var n): ordinal = n; i++; break;
                default:
                    await stderr.WriteLineAsync(UsageText).ConfigureAwait(false);
                    return ExitCode.Usage;
            }
        }

        if (obligations is null || variable is null || reason is null || output is null || ordinal is null)
        {
            await stderr.WriteLineAsync(UsageText).ConfigureAwait(false);
            return ExitCode.Usage;
        }

        if (variable.Length == 0 || char.IsAsciiDigit(variable[0]) || !variable.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            await stderr.WriteLineAsync("error: --source-var takes the NAME of an environment variable that holds a connection string, not the connection string itself.").ConfigureAwait(false);
            return ExitCode.Usage;
        }

        if (reason.Length is 0 or > AbandonmentStatements.MaxReason || reason.Any(char.IsControl))
        {
            await stderr.WriteLineAsync($"error: curia/abandon/reason: --reason is one line of 1 to {AbandonmentStatements.MaxReason.ToString(N)} characters.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        if (!ObligationsFileReader.TryRead(obligations, out var parsed))
        {
            await stderr.WriteLineAsync("error: curia/restore/not-an-obligations-file: the file is not the obligations file restore-repair writes.").ConfigureAwait(false);
            return ExitCode.Refused;
        }

        // R12.18: the operator-acts key is never held with the log key or the declaration key.
        if (await OperatorCommands.HeldWithAnotherKeyAsync(stderr, "abandon-agent", readLogSigningKeyPem, readDeclarationSigningKeyPem).ConfigureAwait(false) is { } sharedExit)
            return sharedExit;

        var (rows, readExit) = await RestoreRowsReader.ReadAsync(variable, readVariable, clock, stderr, cancellationToken).ConfigureAwait(false);
        if (rows is null) return readExit;

        var item = parsed.Items.FirstOrDefault(o => o.Ordinal == ordinal);
        if (item is null) return await RefuseAsync(stderr, "unknown-obligation", $"the file has no obligation {ordinal.Value.ToString(N)}").ConfigureAwait(false);

        var honoured = ObligationsFileReader.Verifier.OfLog(rows).HonouredEvents.Events.ToList();
        if (ObligationsFileReader.Decide(item, honoured, parsed.RootsAtRepair, rows).Done)
            return await RefuseAsync(stderr, "already-done", "the log already says this obligation is done").ConfigureAwait(false);
        if (ObligationOwners.IsGuardOwed(item.Type))
            return await RefuseAsync(stderr, "guard-owed", "a declaration of compromise is never let go: it is a fact about other agents' trust").ConfigureAwait(false);
        if (ObligationOwners.Of(item.Type) != ObligationOwner.Agent)
            return await RefuseAsync(stderr, "not-agent-owed", "the operator can discharge this obligation, so it is not let go").ConfigureAwait(false);

        using var key = await OperatorCommands.LoadOperatorActsKeyAsync(stderr, readOperatorActsSigningKeyPem).ConfigureAwait(false);
        if (key is null) return ExitCode.Environment;

        switch (AbandonmentStatements.IsFirstOperatorKey(rows, key))
        {
            case null:
                return await RefuseAsync(stderr, "operator-key-unpublished", "the log publishes no operator key yet (an operator-key publication is owed), so there is no key to sign under").ConfigureAwait(false);
            case false:
                return await RefuseAsync(stderr, "key-not-first", "this key is not the first operator key the log publishes").ConfigureAwait(false);
        }

        var digest = AbandonmentStatements.Digest(item.Type, item.Subject, item.Why, item.Decision);
        var signedAt = clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", N);
        if (!AbandonmentStatements.Sign(item.Subject, item.Type, digest, reason, signedAt, key).TryGetValue(out var file, out var error))
            return await RefuseAsync(stderr, "sign", error!.Type).ConfigureAwait(false);

        try
        {
            var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(file!), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            await stderr.WriteLineAsync("error: curia/abandon/not-written: the statement file could not be created (it is never overwritten).").ConfigureAwait(false);
            return ExitCode.Environment;
        }

        await stdout.WriteLineAsync($"abandon-agent  wrote {DisplayLiteral.Of(output)}  agent {DisplayLiteral.Of(item.Subject)}  obligation {item.Ordinal.ToString(N)}  signed_at {signedAt}  signed by {key.Kid}").ConfigureAwait(false);
        await stdout.WriteLineAsync("pass it to restore-obligations and to readiness.py with --abandoned; nothing was appended to the log, and removing the file brings the obligation back").ConfigureAwait(false);
        return ExitCode.Ok;
    }

    private static async Task<int> RefuseAsync(TextWriter stderr, string slug, string why)
    {
        await stderr.WriteLineAsync($"error: curia/abandon/{slug}: {why}; nothing was signed.").ConfigureAwait(false);
        return ExitCode.Refused;
    }
}
