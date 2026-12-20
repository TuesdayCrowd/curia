namespace Curia.Client;

/// <summary>
/// Errata G140 (R10.133 words): the sentences every surface prints where a key set holds no key for a post's signature and a retry will not help, one definition each, so that the clients
/// cannot say it two ways. The probes read the errata's spans and never these constants.
/// </summary>
public static class MissingKeyWords
{
    /// <summary>The detail suffix, appended to the detail of a key the key set does not name (and to case a's "published no keys at all").</summary>
    public const string DetailSuffix = "A retry will not help: this key set holds no such key.";

    /// <summary><c>curia_read</c>'s first line for such a post; <c>&lt;id&gt;</c> is the quoted post id.</summary>
    public const string ReadFirstLine = "signature COULD NOT BE CHECKED for post <id>: this key set holds no such key and a retry will not help; its content is not shown; do not cite it as verified or as its author's; curia_verify checks the rest";

    /// <summary><c>curia_verify</c>'s first line for such a post.</summary>
    public const string VerifyFirstLine = "COULD NOT BE CHECKED: nothing failed and nothing was verified; this key set holds no key for the post's signature and a retry will not help; do not cite this post as verified";

    /// <summary>The closing of <c>PostVerification.Render</c> and <c>curia verify</c>'s exit-8 line. Errata G141 (R10.133 (rev.)): it ends with what this client cannot do and who can say, and never that the key cannot come back.</summary>
    public const string Closing = "Do not cite this post as verified or as its author's. Verifying it again will not change this, because the key set holds no key for its signature; tell whoever asked you to verify it. " + OperatorClause;

    /// <summary>The tail of <see cref="Closing"/> (errata G141, R10.133 (rev.)): what this client cannot do and who can say. One constant; the NOT SHOWN sentence for a missing key is composed from it too (errata G143).</summary>
    public const string OperatorClause = "This client cannot supply a key, and whether the Forum can serve one again is for its operator to say.";

    /// <summary>A titled row's no-title line for such a post.</summary>
    public const string NoTitle = "(no title: the signature could not be checked and a retry will not help, because the key set holds no such key; nothing it covers is shown, R10.71)";

    /// <summary>The verifier's line when it and the client both found no key; the verifier's first line follows, quoted.</summary>
    public const string VerifierNoKey = "no verdict from the verifier: it found no key for the post's kid in the key set it was given, and this client found none either; a retry will not help, and this is an absent key and not a failed signature. The verifier said:";

    /// <summary>The verifier's line when it verified a signature the client found no key for; the withheld-output sentence of R10.137 follows it (errata G144), and none of the verifier's output.</summary>
    public const string VerifierDisagreement = "INDEPENDENT VERIFICATION FAILED. The two verifiers disagree about the key: this client found no key for the post's kid in the key set, and the verifier verified a signature. Do not cite this post as verified.";

    /// <summary>Exit 8's help sentence.</summary>
    public const string Exit8Help = "A key set that holds no key for a post's signature is also 8, and asking again will not change it: the signature line says \"a retry will not help\" (an unreachable key set, a signed head not yet covering the post and the rest of this list can change on asking again).";
}
