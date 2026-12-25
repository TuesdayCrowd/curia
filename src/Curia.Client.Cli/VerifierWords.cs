namespace Curia.Client.Cli;

/// <summary>
/// Errata G144 (R10.137): the sentences of the lines <c>curia verify</c> writes for the independent verifier's report, one definition each. The errata publishes them (the paragraph <c>R10.137 words.</c>) and
/// the probes read the errata's spans, so an edit here alone turns them red. A sentence that carries a value (the envelope's author, a count) is written with its parts by <see cref="Testis.Classify"/>, through
/// the doors of <see cref="ServedValue"/>; nothing here is a verifier's own text.
/// </summary>
internal static class VerifierWords
{
    /// <summary>The verifier verified a signature for the author the envelope names; the first half of the mismatch sentence, up to where the author is quoted.</summary>
    internal const string MismatchBefore = "INDEPENDENT VERIFICATION FAILED. The verifier verified a signature for the author the envelope names (";

    /// <summary>The rest of the mismatch sentence, after the author.</summary>
    internal const string MismatchAfter = "), and this post is served as another author's; the verifier was not given the served author and does not check it. Do not cite this post as either author's.";

    internal const string MismatchNoAuthor = "INDEPENDENT VERIFICATION FAILED. The verifier verified a signature over an envelope that names no author, and this post is served as an author's; the verifier was not given the served author and does not check it. Do not cite this post as any author's.";

    internal const string ClientFailed = "INDEPENDENT VERIFICATION FAILED. The verifier verified the signature under a key in the key set it was given, and this client's own check of the same post did not hold (the client line above says why). Do not cite this post as verified. The verifier does not check when a key was in force, or whether it was retired or declared compromised.";

    internal const string ClientCouldNotCheck = "no verdict from the two checks together: the verifier verified the signature under a key in the key set it was given and this client could not check the post (the client line above says why), so nothing is verified by both. Do not cite this post as verified. The verifier does not check when a key was in force, or whether it was retired or declared compromised.";

    /// <summary>R6.89: <c>curia-testis</c>'s own sentence for its exit 3, said here whole because quoting its stderr would cut it (held to the errata, and by the end-to-end probe to the binary).</summary>
    internal const string TextNotCheckable = "the signature did not verify over this text as this verifier normalizes it, and the text holds a code point that Unicode 16.0 does not assign, whose normalization the canonicalization version does not fix; this is neither a failed check nor a passed one";

    internal const string NotRun = "not run: the author's key set could not be fetched, so the verifier had no key set to read. This is a fault reaching the keys, not a statement about the signature.";

    internal const string Plain = "independently verified the signature under the key set the Forum served.";

    internal const string NotCleared = "NOT CLEARED: the verifier verified the signature under the key set the Forum served, and that key set says this post's key was declared compromised (the lifecycle and DISPUTED lines say what the log shows; if neither names a declaration, the key set and the log disagree, and that disagreement is itself a finding), so do not cite this post as the author's. The verifier does not check when a key was in force, or whether it was retired or declared compromised.";

    /// <summary>What <c>curia-testis verify</c> checks, said wherever the project says what it checks (<c>curia help verify</c>, the README, CLAUDE.md).</summary>
    internal const string ScopeClaim = "curia-testis verify independently parses, canonicalizes and checks the signature over the bytes the Forum served, under the key set the client gives it. It does not check key windows, retirement, compromise, or the served author. It is not a check of the Forum.";
}
