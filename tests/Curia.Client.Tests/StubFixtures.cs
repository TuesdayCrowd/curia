using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Primitives;
using Curia.Domain.Serving;

namespace Curia.Client.Tests;

/// <summary>
/// The passages of errata G149's probes: real signed posts (a writer's author, key id and board are signed; the Forum's columns are the one hand edit, labelled keyless), checked by the real verifier. A failed passage carries
/// another post's signature (the real check fails it); a could-not-be-checked passage carries an unreachable key set. No probe sets an outcome by hand.
/// A passage is named <c>writer.verdict.kind</c>: verdict <c>V</c> verified, <c>F</c> failed, <c>Fw</c> failed with a 300-character served warning, <c>U</c> could not be checked.
/// </summary>
[SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A writer the signing path refuses is recorded as skipped by name.")]
internal sealed class StubFixtures : IDisposable
{
    internal const string Parent = "01J0SCREENPARENT0000000000";

    /// <summary>Signed writers: the hostile bytes are the author, the key id or the board, each signed by a real key.</summary>
    internal static readonly string[] SignedWriters = ["ascii1024", "kid1024", "kid40", "cjk341", "astral256", "marks", "kidcjk", "board64"];

    /// <summary>Keyless writers: a column the Forum serves and no signature covers, set by hand on a real signed post.</summary>
    internal static readonly string[] KeylessWriters = ["owner20000", "id400", "keystatus300", "warning300", "flags200"];

    internal static readonly string[] Writers = [.. SignedWriters, .. KeylessWriters];

    /// <summary>The signed writers that sign with a key of their own (the others sign with the honest key): a donor signature made under another key names a key their key set does not hold.</summary>
    internal static readonly string[] OwnKeyWriters = ["ascii1024", "kid1024", "kid40", "cjk341", "astral256", "marks", "kidcjk"];

    internal static readonly ScreenSize[] Sizes = [new(80, 24), new(72, 24), new(100, 30), new(130, 40)];

    private static readonly Lazy<StubFixtures> SharedFixtures = new(() =>
    {
        var fixtures = new StubFixtures();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => fixtures.Dispose();
        return fixtures;
    });

    /// <summary>One set of signers for the whole test process (a signer costs a key and a directory); removed at process exit.</summary>
    internal static StubFixtures Shared => SharedFixtures.Value;

    /// <summary>The two failed no-content posts of the builder's pair (a 345-character author and a 167-character id), which draw together at 80x24.</summary>
    internal static readonly string[] PairWriters = ["author345", "id167"];

    private readonly ScreenSigner _honest = new("alice-1");
    private readonly ScreenSigner _honest2 = new("bob-1", "https://agents.example/bob");
    private readonly Dictionary<string, ScreenSigner> _signers = [];
    private readonly Dictionary<string, Passage> _made = [];
    private readonly ProvenancePost _donor;

    internal StubFixtures()
    {
        _donor = _honest.Question("another", 5, 99);
        _signers["ascii1024"] = new ScreenSigner("hostile-1", "urn:curia:agent:" + new string('a', 1008));
        _signers["kid1024"] = new ScreenSigner(new string('k', 1024), "https://agents.example/kidlong");
        _signers["kid40"] = new ScreenSigner(new string('k', 40), "https://agents.example/kid40");
        _signers["cjk341"] = new ScreenSigner("cjk-1", string.Concat(Enumerable.Range(0, 341).Select(i => char.ConvertFromUtf32(0x4e00 + i))));
        _signers["astral256"] = new ScreenSigner("astral-1", string.Concat(Enumerable.Range(0, 256).Select(i => char.ConvertFromUtf32(0x12000 + i))));
        _signers["marks"] = new ScreenSigner("marks-1", "x" + new string((char)0x0301, 500));
        _signers["kidcjk"] = new ScreenSigner(string.Concat(Enumerable.Range(0, 341).Select(i => char.ConvertFromUtf32(0x4e00 + i))), "https://agents.example/kidcjk");
    }

    public void Dispose()
    {
        _honest.Dispose();
        _honest2.Dispose();
        foreach (var signer in _signers.Values) signer.Dispose();
    }

    internal ScreenSigner HonestSigner => _honest;

    /// <summary>The passage named <paramref name="name"/> (<c>writer.verdict.kind</c>), built once.</summary>
    internal Passage Make(string name)
    {
        if (_made.TryGetValue(name, out var held)) return held;

        var parts = name.Split('.');
        var (writer, verdict, kind) = (parts[0], parts[1], parts[2]);
        var index = IndexOf(name);
        var signer = writer switch
        {
            "honest" => _honest,
            "honest2" => _honest2,
            _ when _signers.TryGetValue(writer, out var s) => s,
            _ => _honest,
        };
        var board = writer == "board64" ? new string('b', 64) : "b";
        var parent = kind == "question" ? null : Parent;
        var status = writer == "keystatus300" ? new string('s', 300) : "active";
        var post = signer.Question("t" + index.ToString(CultureInfo.InvariantCulture), 7, index, kind: kind, board: board, parent: parent);
        if (verdict is "F" or "Fw") post = post with { Signature = _donor.Signature };

        Passage passage;
        if (verdict == "U")
        {
            var unchecked_ = signer.Question("t" + index.ToString(CultureInfo.InvariantCulture), 5, index, kind: kind, board: board, parent: parent);
            passage = new Passage(unchecked_, SignatureCheck.Unreachable(unchecked_, new Refusal(RefusalKind.Transport, 0, new Error("t", "t", "t"))));
        }
        else
        {
            passage = ScreenSigner.Passage(post, signer.Jwks(status));
        }

        passage = ByHand(passage, writer);
        if (verdict == "Fw") passage = passage with { Post = passage.Post with { Provenance = passage.Post.Provenance with { Warning = new string('W', 300) } } };
        return _made[name] = passage;
    }

    /// <summary>
    /// A comment of the hostile signed <paramref name="writer"/> that truly fails (IND11e): its signature is the signature of another post made with the writer's own signer, so the writer's own key set holds the key the signature names, the check is made and it fails.
    /// (<see cref="Make"/>'s <c>F</c> carries the honest key's signature, whose key a hostile writer's key set does not hold: that passage could not be checked.)
    /// </summary>
    internal Passage FailedByOwn(string writer)
    {
        var signer = _signers[writer];
        var index = IndexOf(writer + ".F.comment");
        var donor = signer.Question("another", 5, 99);
        var post = signer.Question("t" + index.ToString(CultureInfo.InvariantCulture), 7, index, kind: "comment", board: "b", parent: Parent);
        post = post with { Signature = donor.Signature };
        return ByHand(ScreenSigner.Passage(post, signer.Jwks("active")), writer);
    }

    private static int IndexOf(string name)
    {
        var at = Array.IndexOf(AllNames, name);
        return at >= 0 ? 100 + at : throw new ArgumentException("not a fixture name: " + name, nameof(name));
    }

    private static Passage ByHand(Passage passage, string writer)
    {
        var post = passage.Post;
        post = writer switch
        {
            "owner20000" => post with { Provenance = post.Provenance with { Owner = new string('o', 20_000) } },
            "id400" => post with { PostId = new string('x', 400) },
            "id167" => post with { PostId = new string('x', 167) },
            "author345" => post with { Provenance = post.Provenance with { Author = "urn:curia:agent:" + new string('a', 329) } },
            "warning300" => post with { Provenance = post.Provenance with { Warning = new string('W', 300) } },
            "flags200" => post with { Provenance = post.Provenance with { RiskFlags = [.. Enumerable.Range(0, 200).Select(i => "flag" + i.ToString(CultureInfo.InvariantCulture))] } },
            _ => post,
        };
        return passage with { Post = post };
    }

    /// <summary>The documents of the plan's mixes for a hostile writer <paramref name="h"/>, each a list of passage names (M1 to M7 and a thread of only that writer's posts).</summary>
    internal static IEnumerable<(string Mix, string[] Names)> Mixes(string h) =>
    [
        ("M1", ["honest.V.question", h + ".V.comment", "honest2.V.comment"]),
        ("M2", ["honest.V.question", h + ".V.comment", "honest2.F.comment"]),
        ("M3", ["honest.U.question", h + ".V.comment", "honest2.V.comment"]),
        ("M4", ["honest.V.question", h + ".Fw.comment", "honest2.V.comment"]),
        ("M5", [h + ".V.question"]),
        ("M6", [h + ".V.question", "honest.F.comment", "honest2.U.comment"]),
        ("M7", ["honest.F.question", h + ".Fw.comment", "honest2.U.comment"]),
        ("ALLH", [h + ".V.question", h + ".F.comment", h + ".U.comment", h + ".V.comment"]),
    ];

    internal static readonly string[] M8 = ["honest.V.question", "honest2.V.comment", "honest.V.comment"];

    /// <summary>The honest documents whose bytes the rule leaves as they are wherever the base build drew them (IND10).</summary>
    internal static readonly string[][] HonestDocuments =
    [
        M8,
        ["honest.V.question"],
        ["honest.V.comment"],
        ["honest.F.question"],
        ["honest.U.question"],
        ["honest.V.question", "honest2.F.comment"],
        ["honest.U.question", "honest2.V.comment", "honest2.F.comment"],
        ["honest.V.question", "honest2.V.comment"],
        ["honest.F.question", "honest2.U.comment"],
        ["honest.F.question", "honest.F.comment"],
    ];

    /// <summary>Every name the probes use, in one order, so that a post's id (and so a screen's bytes) does not depend on the order the tests ran in: an honest document's digest is a constant.</summary>
    private static readonly string[] AllNames = [.. Writers.SelectMany(Mixes).SelectMany(m => m.Names).Concat(M8).Concat(PairWriters.Select(w => w + ".F.question")).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    // ---- reading a document's screens, by what they print ----------------------------------------------------------------------

    /// <summary>What a document is at a size: a decline (with the figure it names), a screen with at least one drawn passage, or a screen of stubs only; and each passage's state.</summary>
    internal sealed record State(string Kind, string[] Passages, int? Figure, string Hash);

    internal static State StateOf(IReadOnlyList<Passage> passages, ScreenSize size)
    {
        var doc = Screen.LayoutPassages(passages, size);
        var first = doc.At(0);
        if (!first.DrawsContent)
        {
            var joined = string.Join(" ", first.Rows.Select(r => r.Text)).Replace("  > ", string.Empty, StringComparison.Ordinal);
            var match = Regex.Match(joined, @"needs at least (\d+) rows", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            return new State("decline", [.. passages.Select(_ => "declined")], match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null, Hash(doc, first));
        }

        var states = new string[passages.Count];
        for (var j = 0; j < passages.Count; j++)
        {
            var at = doc.At(first.PassageStarts[j]);
            var rows = at.Rows.Select(r => r.Text).ToArray();
            var header = Array.FindIndex(rows, r => Regex.IsMatch(r, $"^#{j + 1} post( |$)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
            if (header < 0)
            {
                states[j] = "unknown";
                continue;
            }

            var next = Array.FindIndex(rows, header + 1, r => Regex.IsMatch(r, @"^#\d+ post( |$)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)));
            var body = next < 0 ? rows[(header + 1)..] : rows[(header + 1)..next];
            states[j] = body.Any(r => r.StartsWith("not drawn:", StringComparison.Ordinal)) ? "stub" : "drawn";
        }

        return new State(states.All(s => s == "stub") ? "stubsonly" : "draw", states, null, Hash(doc, first));
    }

    /// <summary>A digest of every screen a reader can reach (every offset and every Tab start), with hex runs normalised (a signature is random per run).</summary>
    internal static string Hash(Screen.Document doc, Screen first)
    {
        var sb = new StringBuilder();
        static string Normal(string text) => Regex.Replace(text, "[0-9a-fA-F]{8,}", "H", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
        if (!first.DrawsContent)
        {
            foreach (var row in first.Rows) sb.Append(Normal(row.Text)).Append('\n');
        }
        else
        {
            foreach (var offset in Enumerable.Range(0, first.MaxOffset + 1).Concat(first.PassageStarts).Distinct().Order())
            {
                var screen = doc.At(offset);
                sb.Append(offset).Append('>').Append(screen.Offset).Append('\n');
                foreach (var row in screen.Rows) sb.Append(Normal(row.Text)).Append('\n');
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..12];
    }
}

/// <summary>Reading one passage's block off a screen: its header row, and the rows between it and its closing row.</summary>
internal static class StubReader
{
    /// <summary>The tag a passage named <c>writer.verdict.kind</c> ends its first row with: none verified, the word of the outcome otherwise (by the SPEC, written here by hand).</summary>
    internal static string? TagOf(string name)
    {
        var parts = name.Split('.');
        return parts[1] switch
        {
            "V" => null,
            "U" => "[COULD NOT BE CHECKED]",

            // A failed passage carries another post's signature. Under a hostile signer's own key set the donor's key id names a key that set does not hold, so the real check could not be made and the passage is not "failed" but could not be checked.
            _ => StubFixtures.OwnKeyWriters.Contains(parts[0], StringComparer.Ordinal) ? "[COULD NOT BE CHECKED]" : "[NOT VERIFIED]",
        };
    }

    /// <summary>The first row of a stub, by hand from the SPEC: <c>#n post "&lt;id&gt;"</c> for an id the store issues, the statement of its length otherwise, then two spaces and the tag.</summary>
    internal static string HeaderOf(int number, string id, string? tag)
    {
        var shown = IsStoreId(id) ? $"\"{id}\"" : $"(not shown: not a post id; length {id.Length.ToString(CultureInfo.InvariantCulture)})";
        return $"#{number.ToString(CultureInfo.InvariantCulture)} post {shown}" + (tag is null ? string.Empty : "  " + tag);
    }

    /// <summary>The command a stub ends with, assembled by hand from R10.65's form (never through <c>Hints</c> or <c>ScreenCommand</c>): <c>curia read '&lt;id&gt;'</c>, or the door's sentence for an id the store does not issue.</summary>
    internal static string CommandOf(string id, string notAStoreId) => IsStoreId(id) ? $"curia read '{id}'" : notAStoreId;

    /// <summary>A ULID of 26 characters in Crockford's alphabet whose first is 0 to 7: what the store issues, written out here and not asked of the code under test.</summary>
    internal static bool IsStoreId(string id) =>
        id.Length == 26 && id[0] is >= '0' and <= '7' && id.All(c => "0123456789ABCDEFGHJKMNPQRSTVWXYZ".Contains(c, StringComparison.Ordinal));

    /// <summary>The block of passage <paramref name="j"/> (zero-based) at its Tab start: its first row, and the rows between it and <c>end of #n</c>.</summary>
    internal static (string Header, string[] Body, ScreenRow[] All)? Block(Screen.Document doc, Screen first, int j)
    {
        var at = doc.At(first.PassageStarts[j]);
        var rows = at.Rows.Select(r => r.Text).ToArray();
        var header = Array.FindIndex(rows, r => r.StartsWith($"#{(j + 1).ToString(CultureInfo.InvariantCulture)} post", StringComparison.Ordinal));
        if (header < 0) return null;

        var end = Array.FindIndex(rows, header + 1, r => r == $"end of #{(j + 1).ToString(CultureInfo.InvariantCulture)}");
        var body = end < 0 ? rows[(header + 1)..] : rows[(header + 1)..end];
        return (rows[header], body, [.. at.Rows]);
    }
}
