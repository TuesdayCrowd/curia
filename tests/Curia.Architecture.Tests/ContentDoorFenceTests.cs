using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Errata G143 (R11.164, UB10): a reader prints a post's content only through <c>Passage.Render</c>, which reads <c>Passage.ContentWithheld</c>. Every method of <c>Curia.Client</c>, <c>Curia.Client.Cli</c> and
/// <c>Curia.Mcp</c> that reads the post's envelope, the Forum's rendering, the covered form, this client's own rendering or the raw served canonical form is on a named list, each row with the reason that method cannot
/// print an unverified post's content; a method that is not on the list fails the build, and so does a row no method calls any more (a stale row is a row nobody reads). Compiler-generated types are rolled to the
/// method that wrote them. Read from the IL of the shipped assemblies, so it runs in Release and Debug.
/// <b>What it cannot see</b> (gate B F8; named in the entry's non-property (f)): the list is per method, so a printer added inside a method already on it (<c>Passage.Render</c>'s other branches, <c>BoardDetail.Cards</c>,
/// <c>ForumTools.ReadAsync</c>) passes; <c>Passage.Render</c> is held by the withheld-page probes and by UB17 over <c>Passage.cs</c>, the others by their own rows' reasons and the surface probes. It does not see reflection, or a
/// second parse of the response JSON that never touches <c>Canonical</c> or <c>Rendered</c>. Twenty-one rows, each a method that returns a boolean, returns bytes to <c>Render</c>, or prints none of the body.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ContentDoorFenceTests
{
    private static readonly (string Type, string Member)[] Doors =
    [
        ("Curia.Client.Passage", "get_Envelope"),
        ("Curia.Client.SpanCheck", "Rendering"),
        ("Curia.Client.SpanCheck", "CoveredForm"),
        ("Curia.Client.ProvenancePost", "get_Rendered"),
        ("Curia.Client.ProvenancePost", "get_Canonical"),
    ];

    /// <summary>(caller type, method) to the reason it cannot print an unverified post's content.</summary>
    private static readonly Dictionary<(string Type, string Method), string> Allowed = new()
    {
        [("Curia.Client.Passage", "Render")] = "the one printer: reads ContentWithheld before it writes any span, rendering or count",
        [("Curia.Client.Passage", "get_Envelope")] = "the parser of the served form into the envelope; it prints nothing",
        [("Curia.Client.Passage", "PrintMembers")] = "a record's generated ToString; no printer interpolates a Passage (FrameBuilder's handler takes strings and OwnText), so nothing prints it",
        [("Curia.Client.ProvenancePost", "Deconstruct")] = "a record's generated member; prints nothing",
        [("Curia.Client.ProvenancePost", "PrintMembers")] = "a record's generated ToString; no printer interpolates a ProvenancePost, so nothing prints it",
        [("Curia.Client.SpanCheck", "CoveredForm")] = "the checker: re-canonicalizes the served form; returns it and prints nothing",
        [("Curia.Client.SpanCheck", "Rendering")] = "the checker: this client's own rendering of the covered form, returned to Passage.Render, which writes it only for a verified signature",
        [("Curia.Client.SpanCheck", "RendersCanonical")] = "a boolean comparison of the Forum's span with the covered form; prints nothing",
        [("Curia.Client.SignatureCheck", "Verify")] = "parses and canonicalizes the served form to check a signature; its detail is bounded in the signature line (errata G143, task 2c)",
        [("Curia.Client.ActaCheck", "EntryDescribes")] = "compares the log entry's bytes with the served canonical form and returns a boolean; prints no byte",
        [("Curia.Client.TitledIndex", "Title")] = "returns a title only where SignatureOutcome is Verified and the served form is the covered one",
        [("Curia.Client.TitledIndex", "NoTitle")] = "compares the served form with the covered form to choose a sentence of the client's own; prints none of it",
        [("Curia.Client.QuestionChain", "WalkAsync")] = "reads kind and prev of a post fetched under an empty key set to walk a chain by digest; prints neither",
        [("Curia.Client.Cli.Screen", "LayoutPassages")] = "lays out the covered form only where ContentWithheld is false; otherwise the no-content rows",
        [("Curia.Client.Cli.BoardModel", "Read")] = "returns content only where Outcome is Verified (a verified signature over an honest span)",
        [("Curia.Client.Cli.BoardDetail", "Cards")] = "reads the envelope only after BoardModel.Read returned content (Verified-gated)",
        [("Curia.Client.Cli.BoardDetail", "Document")] = "reads the envelope only after BoardModel.Read returned content (Verified-gated)",
        [("Curia.Client.Cli.Testis", "Submission")] = "hands the served bytes to the independent verifier process as its input file; this method prints none of them",
        [("Curia.Mcp.ForumTools", "ReadAsync")] = "reads the signed prev of the requested revision only where its Outcome is Verified",
        [("Curia.Mcp.ForumTools", "RevisedQuestionPointerAsync")] = "reads kind and parent of a post only after an Outcome is Verified test returned; prints neither",
    };

    [Fact]
    public void UB10_EveryReaderOfAPostsBodyIsOnTheList()
    {
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Shipped.ShippedAssemblies().Where(p => Path.GetFileName(p) is "Curia.Client.dll" or "curia.dll" or "curia-mcp.dll"))
        {
            foreach (var (callerType, callerMethod, calleeType, calleeMember) in IlCallSites.CallSites(path))
            {
                if (Doors.Any(d => d.Type == calleeType && d.Member == calleeMember))
                    found[$"{callerType}.{callerMethod}"] = $"{calleeType}.{calleeMember}";
            }
        }

        Assert.NotEmpty(found);
        var unlisted = found.Where(f => !Allowed.Keys.Any(k => $"{k.Type}.{k.Method}" == f.Key)).Select(f => $"{f.Key} (reads {f.Value})").ToList();
        Assert.True(unlisted.Count == 0, "These methods read a post's body and are not on the list; add a row only with the reason the method cannot print an unverified post's content: " + string.Join("; ", unlisted));

        var stale = Allowed.Keys.Where(k => !found.ContainsKey($"{k.Type}.{k.Method}")).Select(k => $"{k.Type}.{k.Method}").ToList();
        Assert.True(stale.Count == 0, "These rows name a method that no longer reads a post's body: " + string.Join("; ", stale));
    }
}
