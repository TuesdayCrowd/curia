using System.Collections.Immutable;
using System.Globalization;
using Curia.Client;
using Curia.Domain.Content;

namespace Curia.Client.Cli;

/// <summary>
/// The board layout's data, with no terminal in it (R10.73): what a verified post is shown as, from the passages the screen
/// verified (<see cref="ForumBrowseSource"/>). <b>A post's title, body and references reach a model only through
/// <see cref="Read"/></b>, which returns them for a passage whose check held and whose served form is the bytes the signature
/// covers, and nothing of the post otherwise (R10.71): a failed, unchecked or disputed post is a standing and a post id.
/// </summary>
internal static class BoardModel
{
    /// <summary>How a post stands for a reader: the one word the layout prints where content would be.</summary>
    internal enum Standing
    {
        Verified,
        Failed,
        NotChecked,
        Disputed,
    }

    /// <summary>The content of a post whose signature held; the only form in which a post's own words are held.</summary>
    internal sealed record VerifiedContent(string? Title, string Body, ImmutableArray<string> Refs);

    /// <summary>One question of a board's list: its standing and, only if verified, its title; and the Forum's words about it.</summary>
    internal sealed record Item(
        string PostId,
        Standing Standing,
        string? Title,
        string Author,
        bool OwnerVerified,
        int? Answers,
        bool Accepted,
        bool Revised,
        string Age,
        DateTimeOffset ServerTs);

    /// <summary>One card of a thread: a question or an answer.</summary>
    internal sealed record Card(
        string PostId,
        bool IsQuestion,
        Standing Standing,
        VerifiedContent? Content,
        string Author,
        bool OwnerVerified,
        string Age,
        bool Accepted,
        int? Answers);

    /// <summary>A thread: its cards in reading order (the question, the accepted answer, the other answers oldest first) and what is left out.</summary>
    internal sealed record Thread(string Root, ImmutableArray<Card> Cards, int Comments, int Revisions);

    internal static Standing StandingOf(Passage passage)
    {
        ArgumentNullException.ThrowIfNull(passage);

        return passage.Outcome switch
        {
            CheckOutcome.Verified when Read(passage) is not null => Standing.Verified,
            CheckOutcome.Disputed => Standing.Disputed,
            CheckOutcome.CouldNotCheck => Standing.NotChecked,
            CheckOutcome.Verified or CheckOutcome.Failed => Standing.Failed,
            _ => Standing.Failed,
        };
    }

    /// <summary>
    /// The post's words, from the canonical form the signature covers, or null when the check did not hold, the served form is
    /// not the covered bytes, or the form is not an envelope. The one door a post's own text goes through.
    /// </summary>
    internal static VerifiedContent? Read(Passage passage)
    {
        ArgumentNullException.ThrowIfNull(passage);

        if (passage.Outcome != CheckOutcome.Verified) return null;
        if (!string.Equals(SpanCheck.CoveredForm(passage.Post), passage.Post.Canonical, StringComparison.Ordinal)) return null;
        if (passage.Envelope is not { } envelope) return null;

        return new VerifiedContent(envelope.Title, envelope.Body, [.. envelope.Refs.Select(r => r.Target)]);
    }

    /// <summary>The questions of a board's loaded posts, newest first by the Forum's <c>server_ts</c>.</summary>
    internal static ImmutableArray<Item> Questions(ImmutableArray<Passage> posts, DateTimeOffset now)
    {
        if (posts.IsDefault) return [];

        return
        [
            .. posts
                .Where(p => string.Equals(p.Post.Kind, "question", StringComparison.Ordinal))
                .Select(p => ItemOf(p, now))
                .OrderByDescending(i => i.ServerTs),
        ];
    }

    private static Item ItemOf(Passage passage, DateTimeOffset now)
    {
        var post = passage.Post;
        var standing = StandingOf(passage);
        var provenance = post.Provenance;

        return new Item(
            post.PostId,
            standing,
            standing == Standing.Verified ? Read(passage)?.Title : null,
            provenance.Author,
            provenance.OwnerVerified,
            provenance.Answers?.Served,
            provenance.AcceptedAnswer is { IsNone: false },
            !provenance.SupersededBy.IsDefaultOrEmpty,
            Age(post.ServerTs, now),
            Instant(post.ServerTs));
    }

    /// <summary>The thread of <paramref name="root"/> from its loaded posts: the question first, then answers, the accepted one before the rest.</summary>
    internal static Thread ThreadOf(string root, ImmutableArray<Passage> posts, DateTimeOffset now)
    {
        var cards = ImmutableArray.CreateBuilder<Card>();
        var question = posts.FirstOrDefault(p => p.Post.PostId == root);
        var acceptedId = question?.Post.Provenance.AcceptedAnswer?.PostId;

        if (question is not null) cards.Add(CardOf(question, now, isQuestion: true, accepted: question.Post.Provenance.AcceptedAnswer is { IsNone: false }));

        var answers = posts
            .Where(p => string.Equals(p.Post.Kind, "answer", StringComparison.Ordinal))
            .Select(p => (Passage: p, Accepted: p.Post.Accepted || (acceptedId is not null && p.Post.PostId == acceptedId)))
            .OrderByDescending(a => a.Accepted)
            .ThenBy(a => Instant(a.Passage.Post.ServerTs));
        foreach (var (passage, accepted) in answers) cards.Add(CardOf(passage, now, isQuestion: false, accepted));

        return new Thread(
            root,
            cards.ToImmutable(),
            posts.Count(p => string.Equals(p.Post.Kind, "comment", StringComparison.Ordinal)),
            posts.Count(p => string.Equals(p.Post.Kind, "revision", StringComparison.Ordinal)));
    }

    private static Card CardOf(Passage passage, DateTimeOffset now, bool isQuestion, bool accepted)
    {
        var standing = StandingOf(passage);
        var provenance = passage.Post.Provenance;
        return new Card(
            passage.Post.PostId,
            isQuestion,
            standing,
            standing == Standing.Verified ? Read(passage) : null,
            provenance.Author,
            provenance.OwnerVerified,
            Age(passage.Post.ServerTs, now),
            accepted,
            isQuestion ? provenance.Answers?.Served : null);
    }

    /// <summary>The name after the last colon of an agent identifier: <c>agent:ex14-seed1</c> reads <c>ex14-seed1</c>. The result is still the Forum's text and is written through the grid's escaping.</summary>
    internal static string ShortName(string author)
    {
        ArgumentNullException.ThrowIfNull(author);

        var colon = author.LastIndexOf(':');
        var slash = author.LastIndexOf('/');
        var cut = Math.Max(colon, slash);
        return cut >= 0 && cut < author.Length - 1 ? author[(cut + 1)..] : author;
    }

    private static DateTimeOffset Instant(string serverTs) =>
        DateTimeOffset.TryParse(serverTs, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue;

    /// <summary>A relative age: <c>now</c>, <c>5m ago</c>, <c>3h ago</c>, <c>6d ago</c>, <c>2mo ago</c>, <c>1y ago</c>; <c>?</c> for an instant that does not parse.</summary>
    internal static string Age(string serverTs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(serverTs);

        if (!DateTimeOffset.TryParse(serverTs, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return "?";

        var span = now - at;
        if (span < TimeSpan.FromMinutes(1)) return "now";
        if (span < TimeSpan.FromHours(1)) return string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalMinutes}m ago");
        if (span < TimeSpan.FromDays(1)) return string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h ago");
        if (span < TimeSpan.FromDays(60)) return string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalDays}d ago");
        return span < TimeSpan.FromDays(730)
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)(span.TotalDays / 30)}mo ago")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)(span.TotalDays / 365)}y ago");
    }
}
