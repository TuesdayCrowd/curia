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
        DateTimeOffset ServerTs)
    {
        /// <summary>The author's escape and its cells, built once (R10.143): they do not depend on the room. <see cref="BoardRender"/> uses it only while its source is this item's own author, so an item copied with another author never draws the old author's escape.</summary>
        /// <remarks>Item's record equality compares Escaped by value and so is linear in the author; nothing compares items.</remarks>
        internal AuthorEscape? Escaped { get; init; }
    }

    /// <summary>The escape of <paramref name="Source"/> (<see cref="ContentLayout.Escape"/>) and its cells (<see cref="CellWidth.Of(string)"/>), kept with the string they were made from.</summary>
    internal sealed record AuthorEscape(string Source, string Text, int Cells);

    /// <summary>
    /// The escape of an author and its cells: a served U+2026 is written as the six characters \u2026 so that the client's mark is the one U+2026 the index draws in the author's cell; the untrusted writer's own width cut still draws that glyph
    /// (R10.143, non-property (b)). The author only: <see cref="ContentLayout.Escape"/> is not changed, so no body changes.
    /// </summary>
    internal static AuthorEscape EscapeOf(string author)
    {
        ArgumentNullException.ThrowIfNull(author);

        var text = ContentLayout.Escape(author).Replace("…", @"\u2026", StringComparison.Ordinal);
        return new AuthorEscape(author, text, CellWidth.Of(text));
    }

    /// <summary>What a card is: the question, an answer, a comment on a card, or a revision of one.</summary>
    internal enum CardKind
    {
        Question,
        Answer,
        Comment,
        Revision,
    }

    /// <summary>
    /// One card of a thread. <paramref name="Label"/> is the sentence that says where the card sits and whose word that is (a revision's
    /// placement is the Forum's, a comment's parent is its author's); <paramref name="Indent"/> is 0 or 1, never deeper.
    /// </summary>
    internal sealed record Card(
        string PostId,
        CardKind Kind,
        Standing Standing,
        VerifiedContent? Content,
        Passage Passage,
        bool Accepted,
        int Indent,
        string? Label,
        int? Answers,
        int Superseded);

    /// <summary>A thread: its cards in reading order.</summary>
    internal sealed record Thread(string Root, ImmutableArray<Card> Cards);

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
        var author = provenance.Author;

        return new Item(
            post.PostId,
            standing,
            standing == Standing.Verified ? Read(passage)?.Title : null,
            author,
            provenance.OwnerVerified,
            provenance.Answers?.Served,
            provenance.AcceptedAnswer is { IsNone: false },
            !provenance.SupersededBy.IsDefaultOrEmpty,
            Age(post.ServerTs, now),
            Instant(post.ServerTs))
        {
            Escaped = EscapeOf(author),
        };
    }

    /// <summary>
    /// The thread of <paramref name="root"/> as cards. Provenance places what the Forum places: a revision follows its original, found from
    /// the Forum's members (<c>Revises</c> on the revision, <c>SupersededBy</c> on the original), never from the revision's own <c>parent</c>
    /// or <c>prev</c>; a comment follows the card its <c>parent</c> names, which is its author's word and is labelled so, one level in and no deeper.
    /// The accepted answer comes first among the answers, the rest oldest first.
    /// </summary>
    internal static Thread ThreadOf(string root, ImmutableArray<Passage> posts, DateTimeOffset now)
    {
        var cards = ImmutableArray.CreateBuilder<Card>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var question = posts.FirstOrDefault(p => p.Post.PostId == root);
        var acceptedId = question?.Post.Provenance.AcceptedAnswer?.PostId;
        var revisions = posts.Where(p => Is(p, "revision")).OrderBy(p => Instant(p.Post.ServerTs)).ToList();
        var comments = posts.Where(p => Is(p, "comment")).OrderBy(p => Instant(p.Post.ServerTs)).ToList();

        bool Revises(Passage revision, Passage original) =>
            string.Equals(revision.Post.Provenance.Revises?.PostId, original.Post.PostId, StringComparison.Ordinal)
            || original.Post.Provenance.SupersededBy.AsEnumerable().Any(s => string.Equals(s.PostId, revision.Post.PostId, StringComparison.Ordinal));

        void Block(Passage passage, CardKind kind, bool accepted, int indent, string? label)
        {
            if (!placed.Add(passage.Post.PostId)) return;

            cards.Add(CardOf(passage, now, kind, accepted, indent, label));
            foreach (var revision in revisions.Where(r => !placed.Contains(r.Post.PostId) && Revises(r, passage)))
                Block(revision, CardKind.Revision, false, indent, BoardLayoutWording.RevisionOf(ScreenCommand.Id(passage.Post.PostId)));

            foreach (var comment in comments.Where(c => !placed.Contains(c.Post.PostId) && string.Equals(c.Post.Parent, passage.Post.PostId, StringComparison.Ordinal)))
                Block(comment, CardKind.Comment, false, 1, BoardLayoutWording.ReplyingTo(ScreenCommand.Id(passage.Post.PostId)));
        }

        if (question is not null) Block(question, CardKind.Question, false, 0, null);

        var answers = posts
            .Where(p => Is(p, "answer"))
            .Select(p => (Passage: p, Accepted: p.Post.Accepted || (acceptedId is not null && p.Post.PostId == acceptedId)))
            .OrderByDescending(a => a.Accepted)
            .ThenBy(a => Instant(a.Passage.Post.ServerTs));
        foreach (var (passage, accepted) in answers) Block(passage, CardKind.Answer, accepted, 0, null);

        // What the Forum did not place, and what no card names, after every placed card and never nested.
        foreach (var revision in revisions.Where(r => !placed.Contains(r.Post.PostId)))
            Block(revision, CardKind.Revision, false, 0, BoardLayoutWording.PlacementNotStated);
        foreach (var comment in comments.Where(c => !placed.Contains(c.Post.PostId)))
            Block(comment, CardKind.Comment, false, 0, BoardLayoutWording.ParentNotInThread);

        return new Thread(root, cards.ToImmutable());
    }

    private static bool Is(Passage passage, string kind) => string.Equals(passage.Post.Kind, kind, StringComparison.Ordinal);

    private static Card CardOf(Passage passage, DateTimeOffset now, CardKind kind, bool accepted, int indent, string? label)
    {
        _ = now;
        var standing = StandingOf(passage);
        var provenance = passage.Post.Provenance;
        return new Card(
            passage.Post.PostId,
            kind,
            standing,
            standing == Standing.Verified ? Read(passage) : null,
            passage,
            accepted && standing == Standing.Verified,
            indent,
            label,
            kind == CardKind.Question ? provenance.Answers?.Served : null,
            provenance.SupersededBy.IsDefaultOrEmpty ? 0 : provenance.SupersededBy.Length);
    }

    /// <summary>Whether <see cref="ShortName"/> returns something other than <paramref name="author"/>: the one test of whether the board's narrow shape marks a name as the end of an identifier (decided by the string, not by the width).</summary>
    internal static bool IsShortened(string author) => !string.Equals(ShortName(author), author, StringComparison.Ordinal);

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
        ServedInstant.TryParse(serverTs, out var at) ? at : DateTimeOffset.MinValue;

    /// <summary>A relative age: <c>now</c>, <c>5m ago</c>, <c>3h ago</c>, <c>6d ago</c>, <c>2mo ago</c>, <c>1y ago</c>; <c>?</c> for an instant that does not parse.</summary>
    internal static string Age(string serverTs, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(serverTs);

        if (!ServedInstant.TryParse(serverTs, out var at)) return "?";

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
