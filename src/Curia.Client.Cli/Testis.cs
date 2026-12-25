using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>
/// What running the independent verifier established.
///
/// <para><b>The same three outcomes as every other check</b> (<see cref="CheckOutcome"/>), and
/// deliberately not a second enum. This distinction — verified, failed, and <i>could not be
/// checked</i> — is what R6.52 makes normative, and a second spelling of it is a second place for
/// the collapse to reappear. <c>CheckOutcome.CouldNotCheck</c> is what this file used to call
/// <c>Unavailable</c>, and the argument the old name carried is the one written here: "I could not
/// run the second opinion" and "the second opinion says no" are different claims.</para>
/// </summary>
internal sealed record TestisResult(CheckOutcome Outcome, string Description);

/// <summary>
/// Errata G144 (R11.165): this client's own finding for the signature of the post the verifier was run over, built from the verdict alone (<see cref="Of"/>) and the only representation of it
/// <see cref="Testis.Classify"/> takes, so that a cause nobody listed is a field to read and not a boolean to forget.
/// </summary>
/// <param name="Outcome">The verdict's three-valued outcome.</param>
/// <param name="KeyAbsent">The key set names no key with the signature's <c>kid</c> (R6.81).</param>
/// <param name="AuthorMismatch">The signed envelope names another author than the post is served as (R6.81).</param>
/// <param name="KeyStandingReported">The signature verified and the key set reports the key declared compromised (a disputed or failed read, R6.57).</param>
/// <param name="WindowNotEvaluable">The key declares a window and the post's <c>server_ts</c> or a declared bound cannot be read as an instant with an offset.</param>
/// <param name="KeysUnreachable">The author's key set could not be fetched: the verifier is not run.</param>
/// <param name="LifecycleNotEvaluable">The key the signature names carries a lifecycle member this client could not read (errata G154); carried, not branched on, as <paramref name="WindowNotEvaluable"/> is.</param>
/// <param name="SignedAuthor">The author the comparison read from the re-canonicalized bytes (null where the envelope names none); set for a mismatch only.</param>
internal readonly record struct ClientFinding(
    CheckOutcome Outcome,
    bool KeyAbsent,
    bool AuthorMismatch,
    bool KeyStandingReported,
    bool WindowNotEvaluable,
    bool KeysUnreachable,
    string? SignedAuthor,
    bool LifecycleNotEvaluable)
{
    internal static ClientFinding Of(SignatureVerdict local)
    {
        ArgumentNullException.ThrowIfNull(local);
        return new ClientFinding(
            local.Outcome,
            local.KeyAbsent,
            local.AuthorMismatch,
            local.Outcome is CheckOutcome.Verified && local.ReadOutcome is not CheckOutcome.Verified,
            local.WindowNotEvaluable,
            local.KeysUnreachable,
            local.SignedAuthor,
            local.LifecycleNotEvaluable);
    }
}

/// <summary>
/// Runs <c>curia-testis</c>, the independently written Rust verifier, over a served post.
///
/// <para><b>Why shell out rather than verify twice in process.</b> Phase 1's exit criterion is
/// that an <i>independently written</i> verifier confirms authorship offline, from the bytes the
/// Forum returns. <c>curia-testis</c> was built in a cleanroom with no access to the C#
/// implementation; a second check inside this process would share <c>Curia.Canon</c>'s
/// canonicalizer with the first and could therefore only ever agree with it. The disagreement is
/// the whole product.</para>
///
/// <para><b>An unavailable verifier is not a verification failure.</b> "I could not run the second
/// opinion" and "the second opinion says no" are different claims, and collapsing them would
/// train a caller to ignore the one that matters -- the same distinction <c>curia-testis</c>'s own
/// CLI draws between exit 1, a verdict, and exits 2 and 3, which are not one. (3 is "could not be
/// checked": the Acta verbs' third outcome, and <c>verify</c>'s for one case alone, a signature that fails
/// over a text holding a code point Unicode 16.0 does not assign, R6.89. Any other 3 is reported by its
/// code rather than by naming a condition it would be guessing at.)</para>
/// </summary>
internal static class Testis
{
    /// <summary>
    /// Where the binary is. <c>$CURIA_TESTIS_BIN</c> names it outright; otherwise <c>curia-testis</c>
    /// is looked up on <c>PATH</c>. No repo-relative guess: this client is installable away from
    /// the checkout, and a path that happened to work in one working directory would fail silently
    /// everywhere else.
    /// </summary>
    private static string Binary =>
        Environment.GetEnvironmentVariable("CURIA_TESTIS_BIN") is { Length: > 0 } configured
            ? configured
            : "curia-testis";

    internal static async Task<TestisResult> RunAsync(
        ProvenancePost post, ReadOnlyMemory<byte> jwksBytes, ClientFinding client, CancellationToken ct)
    {
        var directory = Directory.CreateTempSubdirectory("curia-verify-");
        try
        {
            var envelopePath = Path.Combine(directory.FullName, "submission.json");
            var jwksPath = Path.Combine(directory.FullName, "jwks.json");

            await File.WriteAllTextAsync(envelopePath, Submission(post), ct).ConfigureAwait(false);
            await File.WriteAllBytesAsync(jwksPath, jwksBytes.ToArray(), ct).ConfigureAwait(false);

            return await ExecuteAsync(envelopePath, jwksPath, client, ct).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            return new TestisResult(CheckOutcome.CouldNotCheck, Said($"could not stage input files: {ex.Message}"));
        }
        finally
        {
            try
            {
                directory.Delete(recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory is not worth failing a verification over. It carries
                // only public material: a signed envelope and a published JWKS.
            }
        }
    }

    /// <summary>
    /// The wire submission, rebuilt from what the Forum served: <c>canonical</c> embedded verbatim
    /// as the <c>envelope</c> member, and the detached signature beside it. Embedded verbatim
    /// rather than reserialized -- re-encoding the bytes whose authorship is in question is the
    /// one thing a verification input must not do.
    /// </summary>
    private static string Submission(ProvenancePost post)
    {
        var builder = new StringBuilder();
        builder.Append("{\"envelope\":");
        builder.Append(post.Canonical);
        builder.Append(",\"signature\":");
        builder.Append(JsonSerializer.Serialize(post.Signature));
        builder.Append('}');
        return builder.ToString();
    }

    private static async Task<TestisResult> ExecuteAsync(
        string envelopePath, string jwksPath, ClientFinding client, CancellationToken ct)
    {
        var info = new ProcessStartInfo(Binary)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        info.ArgumentList.Add("verify");
        info.ArgumentList.Add("--envelope");
        info.ArgumentList.Add(envelopePath);
        info.ArgumentList.Add("--jwks");
        info.ArgumentList.Add(jwksPath);

        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new TestisResult(
                CheckOutcome.CouldNotCheck,
                new FrameBuilder()
                    .Append($"not run ({ex.Message}). Build it with 'cargo build --bin curia-testis' and point ")
                    .Append($"$CURIA_TESTIS_BIN at the binary, or put it on PATH. This is a missing second ")
                    .Append($"opinion, not a failed one.")
                    .ToString());
        }

        if (process is null)
            return new TestisResult(CheckOutcome.CouldNotCheck, "not run: the process did not start.");

        using (process)
        {
            var (stdout, stderr) = await ProgramOutput.ReadAsync(process, ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);

            return Classify(process.ExitCode, stdout, stderr, client);
        }
    }

    /// <summary>
    /// The verifier's exit and output as an outcome, in one function (errata G140 and G144; R6.81, R6.82, R10.133, R10.137, R11.161, R11.165). <paramref name="client"/> is this client's own finding for the same post's signature,
    /// built from its verdict (<see cref="ClientFinding.Of"/>): what the verifier said is worded by what this client found.
    ///
    /// <para><b>Exit 0</b> is worded by the finding. Where this client verified the post and the key set reports nothing against the key, the line says what was verified (<c>independently verified the signature under the key set the
    /// Forum served</c>) and quotes the verifier's output, which a verified signature covers; where the key set reports the key declared compromised, the line starts <c>NOT CLEARED:</c>. Every other finding writes no phrase
    /// of verification and quotes none of the verifier's output (it names an author this client did not verify, uncapped): a mismatch says what each side did, a failed or could-not-be-checked post says the verifier checks no window,
    /// retirement or compromise, and the length of what it printed is stated (<see cref="ServedValue.NotShown"/>). A finding of no key is G140's disagreement.</para>
    ///
    /// <para><b>Exit 1</b> is a failed check, except one report: the verifier found no key (<c>key-not-found</c>), where this client found none either, is an absent key and not a failed signature. Only that: the
    /// predicate is matched against the <b>raw first line</b> of stderr, at index 0, ordinal, and never a substring, a later line, a trimmed line, a line <see cref="Compact"/> made first (it drops empty lines) or the text the door
    /// below printed, because the <c>alg</c> of a signature's protected header is the author's own text and appears inside another predicate's message, so a match anywhere would let a forgery print the phrase that softens its verdict.
    /// Where this client found the key and the verifier did not, it stays failed (two verifiers disagreeing about whether a key exists).</para>
    ///
    /// <para><b>Every quotation of stderr goes through <see cref="ServedValue.Detail"/></b> (240 code units, the rest counted): the verifier echoes a header's <c>alg</c>, a <c>kid</c> or a member name, which an author chose.</para>
    /// </summary>
    internal static TestisResult Classify(int exit, string stdout, string stderr, ClientFinding client)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        // The verifier was not run where the key set was not fetched (the verb returns before it); a defined arm all the same, closed and not thrown.
        if (client.KeysUnreachable)
            return NotRun;

        // The verifier's output is another program's words: quoted, as a served value is (R10.63, errata G17), after its lines are joined so none begins a line here. The sentences before it are this client's own.
        switch (exit)
        {
            case 0:
                return Accepted(stdout, client);
            case 1 when client.KeyAbsent && stderr.StartsWith(KeyNotFoundPrefix, StringComparison.Ordinal):
                return new TestisResult(CheckOutcome.CouldNotCheck, Said($"{new OwnText(MissingKeyWords.VerifierNoKey)} {ServedValue.Detail(Compact(stderr))}"));
            // R6.89: the one refusal that is neither a failed check nor a passed one.
            case 3 when stderr.StartsWith(TextNotCheckablePrefix, StringComparison.Ordinal):
                return new TestisResult(CheckOutcome.CouldNotCheck, Said($"no verdict from the verifier: {new OwnText(VerifierWords.TextNotCheckable)}"));
            case 1:
                return new TestisResult(CheckOutcome.Failed, Said($"INDEPENDENT VERIFICATION FAILED. {ServedValue.Detail(Compact(stderr))}"));
            default:
                return new TestisResult(CheckOutcome.CouldNotCheck, Said($"no verdict from the verifier (exit {exit}): {ServedValue.Detail(Compact(stderr))}"));
        }
    }

    /// <summary>The line for a verifier that exited 0, by this client's finding (the table of R10.137).</summary>
    private static TestisResult Accepted(string stdout, ClientFinding client)
    {
        if (client.KeyAbsent)
            return new TestisResult(CheckOutcome.Failed, Said($"{new OwnText(MissingKeyWords.VerifierDisagreement)} {ServedValue.NotShown(stdout.Length)}"));

        if (client.AuthorMismatch)
            return new TestisResult(
                CheckOutcome.Failed,
                client.SignedAuthor is { } signed
                    ? Said($"{new OwnText(VerifierWords.MismatchBefore)}{ServedValue.Name(signed, whole: false)}{new OwnText(VerifierWords.MismatchAfter)}")
                    : Said($"{new OwnText(VerifierWords.MismatchNoAuthor)}"));

        return client.Outcome switch
        {
            CheckOutcome.Verified when client.KeyStandingReported =>
                new TestisResult(CheckOutcome.Verified, Said($"{new OwnText(VerifierWords.NotCleared)} {Compact(stdout)}")),
            CheckOutcome.Verified =>
                new TestisResult(CheckOutcome.Verified, Said($"{new OwnText(VerifierWords.Plain)} {Compact(stdout)}")),
            CheckOutcome.CouldNotCheck =>
                new TestisResult(CheckOutcome.CouldNotCheck, Said($"{new OwnText(VerifierWords.ClientCouldNotCheck)} {ServedValue.NotShown(stdout.Length)}")),
            // Failed, and a disputed outcome (which no verdict produces) fail closed in the same row.
            CheckOutcome.Failed or CheckOutcome.Disputed =>
                new TestisResult(CheckOutcome.Failed, Said($"{new OwnText(VerifierWords.ClientFailed)} {ServedValue.NotShown(stdout.Length)}")),
            _ =>
                new TestisResult(CheckOutcome.Failed, Said($"{new OwnText(VerifierWords.ClientFailed)} {ServedValue.NotShown(stdout.Length)}")),
        };
    }

    /// <summary>The verifier was not run because the author's key set was not fetched (R10.137's not-run line): could not be checked, and a fault reaching the keys.</summary>
    internal static TestisResult NotRun { get; } = new(CheckOutcome.CouldNotCheck, VerifierWords.NotRun);

    /// <summary>The first thing <c>curia-testis verify</c> prints to stderr when no key in its key set has the signature's <c>kid</c> (<c>rust/curia-testis/src/jws.rs</c>), held by the real binary's probe.</summary>
    private const string KeyNotFoundPrefix = "error: curia/jws/key-not-found:";

    /// <summary>What <c>curia-testis verify</c> prints first for a text it cannot normalize (R6.89), held by the real binary's probe.</summary>
    private const string TextNotCheckablePrefix = "error: curia/verify/text-not-checkable:";

    private static string Said(FrameText text) => text.ToString();

    private static string Compact(string text) =>
        string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
