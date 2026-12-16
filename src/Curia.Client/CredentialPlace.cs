using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using Curia.Domain.Screening;

namespace Curia.Client;

/// <summary>
/// Where a credential hit is in the signed form of a post (errata G137, R10.130): the member's name and, where it applies, the line, counted from 1. Fixed names and numbers only, never any of the post's own
/// text (R10.27, R10.28).
/// </summary>
public sealed record CredentialPlace(string Field, int? Line);

/// <summary>
/// Maps a credential hit's offset in the canonical text to its member (errata G137). The offset is a UTF-16 code unit of the canonical text, which is what <see cref="ContentScreener.ScreenEnvelope"/> reports:
/// it decodes each string token and maps a hit's start back to the canonical index of that character's representation (the backslash of <c>\n</c>), so a token character whose representation starts at the
/// offset is the hit's first character. Where no such character exists, or the member is not one of the signed form's own names, the place is <see langword="null"/> and is never guessed.
/// </summary>
public static class CredentialPlaces
{
    /// <summary>Every member name the builder writes, at any depth. A name outside this list is an author's choice and is never printed.</summary>
    private static readonly FrozenSet<string> KnownNames = new[]
    {
        "v", "kind", "author", "board", "parent", "prev", "title", "not_duplicate", "duplicate_rationale", "target", "endorse", "predicted_endorsement_bp", "epoch", "body", "method", "result",
        "code_blocks", "refs", "tags", "content_type", "created_at", "nonce", "language", "source", "declared_license", "version",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Members that hold lines of text whatever their value is today.</summary>
    private static readonly FrozenSet<string> LineMembers = new[] { "body", "method", "duplicate_rationale" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The place of the hit starting at <paramref name="offset"/> (a UTF-16 code unit of the canonical text), or <see langword="null"/> where it cannot be placed.</summary>
    public static CredentialPlace? Of(ReadOnlySpan<byte> canonical, int offset)
    {
        if (offset < 0) return null;

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(canonical);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        if (offset >= text.Length) return null;

        List<CanonicalString> tokens;
        List<string?> paths;
        try
        {
            tokens = [.. CanonicalStrings.Of(text)];
            paths = new Walker(text).Paths();
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (tokens.Count != paths.Count) return null;

        for (var i = 0; i < tokens.Count; i++)
        {
            var at = tokens[i].Start.IndexOf(offset);
            if (at < 0) continue;

            var path = paths[i];
            if (path is null) return null;

            var line = 1 + tokens[i].Text.AsSpan(0, at).Count('\n');
            var prints = LineMembers.Contains(path) || path.EndsWith(".source", StringComparison.Ordinal) || tokens[i].Text.Contains('\n', StringComparison.Ordinal);
            return new CredentialPlace(path, prints ? line : null);
        }

        return null;
    }

    /// <summary>Reads JCS text (no white space) and gives, for each string token in order, the member path of a value, or null for a member name or a name that is not the signed form's own.</summary>
    private sealed class Walker(string text)
    {
        private readonly List<string?> _paths = [];
        private int _at;

        public List<string?> Paths()
        {
            Value(string.Empty);
            return _paths;
        }

        private void Value(string path)
        {
            if (_at >= text.Length) throw Bad();

            switch (text[_at])
            {
                case '{':
                    _at++;
                    if (text[_at] == '}')
                    {
                        _at++;
                        return;
                    }

                    while (true)
                    {
                        var name = Name();
                        Expect(':');
                        Value(KnownNames.Contains(name) ? (path.Length == 0 ? name : path + "." + name) : "\0");
                        if (_at < text.Length && text[_at] == ',')
                        {
                            _at++;
                            continue;
                        }

                        Expect('}');
                        return;
                    }

                case '[':
                    _at++;
                    if (text[_at] == ']')
                    {
                        _at++;
                        return;
                    }

                    for (var i = 0; ; i++)
                    {
                        Value(path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]");
                        if (_at < text.Length && text[_at] == ',')
                        {
                            _at++;
                            continue;
                        }

                        Expect(']');
                        return;
                    }

                case '"':
                    Skip();
                    _paths.Add(path.Contains('\0', StringComparison.Ordinal) ? null : path);
                    return;

                default:
                    while (_at < text.Length && text[_at] is not (',' or '}' or ']')) _at++;
                    return;
            }
        }

        private string Name()
        {
            if (_at >= text.Length || text[_at] != '"') throw Bad();

            var start = _at + 1;
            Skip();
            _paths.Add(null);
            return text[start..(_at - 1)];
        }

        private void Skip()
        {
            _at++;
            while (_at < text.Length && text[_at] != '"') _at += text[_at] == '\\' ? 2 : 1;
            if (_at >= text.Length) throw Bad();

            _at++;
        }

        private void Expect(char c)
        {
            if (_at >= text.Length || text[_at] != c) throw Bad();

            _at++;
        }

        private static InvalidOperationException Bad() => new("not canonical JSON");
    }
}
