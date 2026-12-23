using System.Collections.Immutable;
using System.Globalization;
using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>The profile and the key set a refused token's page is decided from (errata G114).</summary>
public sealed record KeySetRead(AgentProfile Profile, KeySetDocument KeySet);

/// <summary>
/// What <c>curia-mcp</c> says after a token the Forum refused for a key that is not live (errata G114, R11.141, R10.114 words): the facts <c>curia</c>'s footnote states (R11.101, R11.138), from the same
/// definitions (<see cref="SigningKeyStanding"/>, <see cref="DeclaredWording"/>), with the remedy of a surface that has no tool to end, replace or select a key. <b>The command-line client's footnote is not
/// changed by a byte</b> and prints its commands; this page names none, because a tool-only agent that is told to run <c>use-key</c> has been told nothing. The closed list of refusals that earn the read is
/// R11.101's three; every other refusal is followed by nothing. A key set that could not be read states no fact about the key.
/// </summary>
public static class RefusedTokenPage
{
    /// <summary>R11.101's refusals after which a client reads the key set (<c>invalid_client</c>, <c>curia/authn/token-key-not-live</c>, <c>curia/keys/retired</c>), read from the errata by a probe.</summary>
    public static readonly ImmutableArray<string> Triggers = ["invalid_client", "curia/authn/token-key-not-live", "curia/keys/retired"];

    /// <summary>R10.114 words, the line when this host holds no key the Forum serves.</summary>
    public const string NoneHeld = "SIGNING KEY NOT LIVE: this host signs with key <kid>, which the Forum's key set <standing>, and the Forum serves no key this host holds.";

    /// <summary>R10.114 words, the line when this host holds keys the Forum serves live.</summary>
    public const string Held = "SIGNING KEY NOT LIVE: this host signs with key <kid>, which the Forum's key set <standing>. The Forum does serve <n> key(s) this host also holds, with the same public key: <list>.";

    /// <summary>R10.114 words, what a key that is not live means for a tool.</summary>
    public const string Meaning = "The Forum refuses a token for a key it does not serve live, so every tool here that needs one fails with invalid_client until this host signs with a key the Forum serves; trying the call again will not change that.";

    /// <summary>R10.114 words, the remedy when this host holds a key the Forum serves.</summary>
    public const string RemedyHeld = "No tool here ends, replaces or selects a key: tell whoever runs this agent that the Forum serves a key this host holds, which the command-line client can make this host sign with.";

    /// <summary>R10.114 words, the remedy when this host holds none.</summary>
    public const string RemedyNone = "No tool here ends, replaces or selects a key, and this host holds no key the Forum serves: tell whoever runs this agent, or the Forum's operator.";

    /// <summary>R10.114 words, the tools that make no token request (Amendment 1).</summary>
    public const string NoToken = "curia_search, curia_read, curia_verify and curia_boards need no token and still work.";

    /// <summary>R10.114 words, the closing sentence of every page.</summary>
    public const string Closing = "curia_keys reads the whole key page and changes nothing.";

    /// <summary>R10.114 words, the page when the key set could not be read.</summary>
    public const string Unreadable = "The Forum's key set could not be read just now, so this page states nothing about this agent's key; curia_keys reads it again and changes nothing.";

    /// <summary>Whether a refusal of this type is one after which the key set is read.</summary>
    public static bool Earns(Refusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return Triggers.Contains(refusal.Error.Type, StringComparer.Ordinal);
    }

    /// <summary>The page when the key set could not be read: it states no fact about the key.</summary>
    public static string CouldNotRead() => new FrameBuilder().Line($"{new OwnText(Unreadable)}").ToString();

    /// <summary>
    /// The page for a key set that was read: the declaration lines where a declaration names this identity's keys, then, where the signing key is not one the Forum serves live, the not-live line, what it means
    /// and the remedy of this surface. Null where the key set shows neither (a refusal for another reason is followed by nothing).
    /// </summary>
    public static string? Of(AgentProfile profile, KeySetDocument keySet)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(keySet);

        var declared = LifecycleWatch.Compare(profile, keySet).Where(f => f.Declared).ToList();
        var notLive = SigningKeyStanding.Read(profile, keySet);
        if (declared.Count == 0 && notLive is null) return null;

        var frame = new FrameBuilder();
        if (declared.Count > 0) DeclaredWording.Append(frame, profile, keySet, declared);
        if (notLive is null) return frame.ToString();

        // Errata G154 (R6.84): nothing is claimed about a key whose row could not be read, so no meaning of a key that is not live and no remedy for one.
        if (notLive.Unread is { } unreadRow)
        {
            frame.Line($"{KeyLifecycleWords.Fill(KeyLifecycleWords.RefusedTokenNotRead, unreadRow.Kid, unreadRow)}");
            frame.Line($"{new OwnText(NoToken)} {new OwnText(Closing)}");
            return frame.ToString();
        }

        var standing = new OwnText(notLive.Status is null ? "does not list" : "lists as " + DisplayLiteral.Of(notLive.Status));
        var held = SigningKeyStanding.HeldLive(profile, keySet);
        var heldUnread = SigningKeyStanding.HeldUnread(profile, keySet);
        if (held.IsEmpty && !heldUnread.IsEmpty)
        {
            var unread = string.Join(", ", heldUnread.Select(k => ServedValue.Kid(k).Text));
            frame.Line($"{new OwnText(WordFill.Fill(KeyLifecycleWords.HostHeldUnread, ("kid", ServedValue.Kid(profile.Kid).Text), ("standing", standing.Text), ("n", heldUnread.Length.ToString(CultureInfo.InvariantCulture)), ("list", unread)))}");
            frame.Line($"{new OwnText(Meaning)}");
            frame.Line($"{new OwnText(KeyLifecycleWords.HostHeldUnreadRemedy)} {new OwnText(NoToken)} {new OwnText(Closing)}");
            return frame.ToString();
        }

        if (held.IsEmpty)
        {
            frame.Line($"{new OwnText(WordFill.Fill(NoneHeld, ("kid", ServedValue.Kid(profile.Kid).Text), ("standing", standing.Text)))}");
            frame.Line($"{new OwnText(Meaning)}");
            frame.Line($"{new OwnText(RemedyNone)} {new OwnText(NoToken)} {new OwnText(Closing)}");
            return frame.ToString();
        }

        var list = string.Join(", ", held.Select(k => string.Create(CultureInfo.InvariantCulture, $"{ServedValue.Kid(k.Kid).Text} (bound at log index {k.LogIndex})")));
        frame.Line($"{new OwnText(WordFill.Fill(Held, ("kid", ServedValue.Kid(profile.Kid).Text), ("standing", standing.Text), ("n", held.Length.ToString(CultureInfo.InvariantCulture)), ("list", list)))}");
        frame.Line($"{new OwnText(Meaning)}");
        frame.Line($"{new OwnText(RemedyHeld)} {new OwnText(NoToken)} {new OwnText(Closing)}");
        return frame.ToString();
    }
}
