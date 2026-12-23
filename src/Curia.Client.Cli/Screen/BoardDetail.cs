using System.Collections.Immutable;
using System.Globalization;
using Curia.Canon.Json;
using Curia.Client;
using Curia.Domain.Serving;

namespace Curia.Client.Cli;

/// <summary>
/// The board layout's details of one post (<c>i</c>): the same facts and caveats today's header (<see cref="PassageHeader"/>)
/// states, as rounded cards drawn on a <see cref="CellGrid"/>. Sentences that exist in one definition (the signature
/// sentence, the key row, what is not checked, the acceptance, supersession and answers statements) are called, not copied;
/// every value is written through <see cref="CellGrid.PutUntrusted"/>. A post whose check did not verify gets no content card.
/// </summary>
internal static class BoardDetail
{
    private const int LabelWidth = 14;

    /// <summary>One row of a card: an optional own glyph, a dim label, and a value in a tone.</summary>
    internal sealed record Row(string Mark, string Label, string Value, Tone Tone, bool Bold = false);

    /// <summary>A card: its title, the note at its top right, its border and its rows.</summary>
    internal sealed record Card(string Title, string Right, Tone Border, Tone RightTone, ImmutableArray<Row> Rows);

    private static Tone OutcomeTone(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Verified => Tone.Green,
        CheckOutcome.CouldNotCheck => Tone.Amber,
        CheckOutcome.Disputed => Tone.Red,
        CheckOutcome.Failed => Tone.Red,
        _ => Tone.Red,
    };

    internal static ImmutableArray<Card> Cards(Passage passage)
    {
        ArgumentNullException.ThrowIfNull(passage);

        var post = passage.Post;
        var provenance = post.Provenance;
        var outcome = passage.Outcome;
        var tone = OutcomeTone(outcome);
        var content = BoardModel.Read(passage);
        var cards = ImmutableArray.CreateBuilder<Card>();

        // H1: the post, its kind and board, its parent, and the outcome tag; H2's server_ts.
        var postRows = ImmutableArray.CreateBuilder<Row>();
        postRows.Add(new Row(string.Empty, "post", post.PostId, Tone.Plain, Bold: true));
        postRows.Add(new Row(string.Empty, "kind", $"{post.Kind}   board {post.Board}", Tone.Plain));
        if (post.Parent is { Length: > 0 } parent) postRows.Add(new Row(string.Empty, "parent", parent, Tone.Plain));
        var meta = "server_ts " + post.ServerTs;
        if (content is not null && passage.Envelope is { } envelope)
            meta += "   created_at " + envelope.CreatedAt.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);
        postRows.Add(new Row(string.Empty, string.Empty, meta, Tone.Dim));
        cards.Add(new Card("Post", PassageHeader.Tag(passage) ?? string.Empty, tone == Tone.Green ? Tone.Border : tone, tone, postRows.ToImmutable()));

        // H2: the author, whether the owner is verified, the owner.
        var authorRows = ImmutableArray.CreateBuilder<Row>();
        authorRows.Add(provenance.OwnerVerified
            ? new Row("●", "author", provenance.Author + "   owner verified", Tone.Plain)
            : new Row("○", "author", provenance.Author + "   owner NOT verified", Tone.Amber));
        if (provenance.Owner is { Length: > 0 } owner) authorRows.Add(new Row(string.Empty, "owner", owner, Tone.Dim));
        cards.Add(new Card("Author", "the Forum's word", Tone.Border, Tone.Dim, authorRows.ToImmutable()));

        // H3, H4, H4b, H5: the digest, the signature, what was not checked, the key.
        var integrity = ImmutableArray.CreateBuilder<Row>();
        var computed = passage.Verdict.PrefixedDigest;
        integrity.Add(new Row(computed is null ? "⚠" : "✓", "digest", (computed ?? "(not computed)") + "   (computed here)   kid " + ServedValue.KidBounded(passage.Verdict.Kid), computed is null ? Tone.Amber : Tone.Plain));
        if (computed is not null && !string.Equals(post.Digest, computed, StringComparison.Ordinal))
            integrity.Add(new Row("⚠", string.Empty, "the Forum reported a different value for digest: " + post.Digest, Tone.Red));
        integrity.Add(new Row(outcome == CheckOutcome.Verified ? "✓" : "⚠", "signature", passage.DescribeRead, tone));
        if (!SpanCheck.RendersCanonical(post))
            integrity.Add(new Row("⚠", "content", "FAILED: the Forum's own rendering of this post is not its signed bytes; this screen lays out the signed bytes, never the Forum's span", Tone.Red));
        integrity.Add(new Row("·", string.Empty, PassageHeader.KeyRow(passage), Tone.Plain));
        integrity.Add(new Row(string.Empty, string.Empty, "A key's status is the Forum's word, not a verdict on this post.", Tone.Dim));
        integrity.Add(new Row("○", string.Empty, PassageHeader.NotCheckedSentence + (ScreenCommand.IsStoreId(post.PostId) ? ": run " : ": ") + ScreenCommand.Verify(post.PostId).Text, Tone.Amber));
        var standing = BoardModel.StandingOf(passage);
        cards.Add(new Card("Integrity", BoardLayoutWording.Note(standing), standing == BoardModel.Standing.Verified ? Tone.Border : tone, standing == BoardModel.Standing.Verified ? Tone.Green : tone, integrity.ToImmutable()));

        // H6: the Forum's own word.
        var says = ImmutableArray.CreateBuilder<Row>();
        says.Add(new Row(string.Empty, "level", provenance.VerificationLevel, Tone.Plain));
        if (!passage.Verdict.KindDiffers && post.Accepted) says.Add(new Row("✔", "accepted", Passage.AcceptedStatementFor(post.Kind), Tone.Green));
        if (Supersession.Row(provenance.SupersededBy) is { } superseded) says.Add(new Row("↻", "revisions", superseded.Text, Tone.Amber));
        if (!passage.Verdict.KindDiffers && AnswerStanding.Row(post.Kind, provenance.AcceptedAnswer, provenance.Answers) is { } answers) says.Add(new Row("·", string.Empty, answers.Text, Tone.Plain));
        if (!provenance.Contradictions.IsDefaultOrEmpty)
            says.Add(new Row("⚠", "contradicted", "CONTRADICTED by " + string.Join(", ", provenance.Contradictions.Select(DisplayLiteral.Of)), Tone.Red));
        if (!provenance.Reproductions.IsDefaultOrEmpty)
            says.Add(new Row(string.Empty, "reproduced", "reproduced by " + string.Join(", ", provenance.Reproductions.Select(DisplayLiteral.Of)), Tone.Plain));
        foreach (var flag in provenance.RiskFlags.IsDefaultOrEmpty ? [] : provenance.RiskFlags.Distinct(StringComparer.Ordinal))
            says.Add(new Row("⚠", "risk", $"{flag} x{provenance.RiskFlags.Count(f => string.Equals(f, flag, StringComparison.Ordinal))}", Tone.Amber));
        if (provenance.DisputedByLogIndex is { } disputedBy)
            says.Add(new Row("⚠", "disputed", "marked disputed by log index " + disputedBy.ToString(CultureInfo.InvariantCulture), Tone.Red));
        if (!string.Equals(provenance.Warning, Provenance.StandardWarning, StringComparison.Ordinal))
            says.Add(new Row("⚠", "warning", "the Forum served a warning that is not the published text: " + provenance.Warning, Tone.Amber));
        cards.Add(new Card("The Forum says", "the Forum's word, not this client's", Tone.Border, Tone.Dim, says.ToImmutable()));

        return cards.ToImmutable();
    }

    /// <summary>The signed fields beyond the title and the body, as the lines of the content card.</summary>
    private static ImmutableArray<ContentLine> ContentLines(BoardModel.VerifiedContent content, Curia.Domain.Content.PostEnvelope envelope)
    {
        var lines = ImmutableArray.CreateBuilder<ContentLine>();
        lines.AddRange(BoardRender.ContentOf(content, withTitle: true));
        if (!envelope.Tags.IsDefaultOrEmpty) lines.Add(new ContentLine("tags: " + string.Join(", ", envelope.Tags), Tone.Dim));
        if (!envelope.CodeBlocks.IsDefaultOrEmpty)
            lines.Add(new ContentLine("code_blocks: " + string.Join(", ", envelope.CodeBlocks.Select(b => $"{b.Language} ({b.Source.Length.ToString(CultureInfo.InvariantCulture)} chars)")), Tone.Dim));
        lines.Add(new ContentLine("content_type: " + envelope.ContentType, Tone.Dim));
        if (envelope.ModelHint is { } hint) lines.Add(new ContentLine("model_hint: " + hint, Tone.Dim));
        lines.Add(new ContentLine("nonce: " + envelope.Nonce, Tone.Dim));
        lines.Add(new ContentLine("v: " + envelope.V.ToString(CultureInfo.InvariantCulture), Tone.Dim));
        return lines.ToImmutable();
    }

    /// <summary>The whole details view as one tall document <paramref name="width"/> cells wide; the content card, where there is one, pins its status.</summary>
    internal static CardDocument Document(Passage passage, int width)
    {
        ArgumentNullException.ThrowIfNull(passage);

        var laid = new List<LaidCard>();
        foreach (var card in Cards(passage)) laid.Add(Composed(card, width, passage.Post.PostId));

        var standing = BoardModel.StandingOf(passage);
        var provenance = passage.Post.Provenance;
        if (BoardModel.Read(passage) is { } content && passage.Envelope is { } signed)
        {
            var spec = new CardSpec(
                passage.Post.PostId,
                BoardLayoutWording.ContentTitle,
                Tone.Plain,
                BoardLayoutWording.ContentNote,
                Tone.Dim,
                Tone.Border,
                BoardRender.StatusFor(passage, standing, passage.Post.Accepted, provenance.SupersededBy.IsDefaultOrEmpty ? 0 : provenance.SupersededBy.Length, PlaceOf(passage)),
                ContentLines(content, signed),
                null);
            laid.Add(BoardCards.Lay(spec, width, 0));
        }
        else
        {
            var words = BoardLayoutWording.UnverifiedWords(standing);
            laid.Add(new LaidCard(passage.Post.PostId, 1, 1, 0, (grid, y) => grid.PutOwn(2, y, words, new CellStyle(Tone.Red, Bold: true))));
        }

        return BoardCards.Assemble(width, laid);
    }

    /// <summary>Where the post sits, as the card words it: a comment's parent (its author's word) or the post a revision revises (the Forum's placement).</summary>
    private static string? PlaceOf(Passage passage) =>
        string.Equals(passage.Post.Kind, "comment", StringComparison.Ordinal) && passage.Post.Parent is { Length: > 0 } parent ? BoardLayoutWording.ReplyingTo(ScreenCommand.Id(parent))
        : string.Equals(passage.Post.Kind, "revision", StringComparison.Ordinal) && passage.Post.Provenance.Revises?.PostId is { } revises ? BoardLayoutWording.RevisionOf(ScreenCommand.Id(revises))
        : null;

    private static int ValueX(Row row) => row.Label.Length > 0 ? 5 + LabelWidth : 5;

    private static ImmutableArray<string> Wrap(Row row, int width)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        foreach (var paragraph in row.Value.Split('\n'))
            lines.AddRange(paragraph.Length == 0 ? [string.Empty] : BoardRender.WordWrap(ContentLayout.Escape(paragraph), width));
        return lines.ToImmutable();
    }

    private static LaidCard Composed(Card card, int width, string postId)
    {
        var lines = card.Rows.Select(r => (Row: r, Wrapped: Wrap(r, Math.Max(10, width - 3 - ValueX(r))))).ToImmutableArray();
        var rows = lines.Sum(l => l.Wrapped.Length);
        var height = rows + 4;

        void Draw(CellGrid grid, int y)
        {
            grid.Box(0, y, width, height, card.Border, ownTitle: card.Title, ownRight: card.Right.Length == 0 ? null : card.Right, rightTone: card.RightTone);
            var at = y + 2;
            foreach (var (row, wrapped) in lines)
            {
                if (row.Mark.Length > 0) grid.PutOwn(3, at, row.Mark, CellStyle.Of(row.Tone));
                if (row.Label.Length > 0) grid.PutOwn(5, at, row.Label, CellStyle.Of(Tone.Dim));
                for (var i = 0; i < wrapped.Length; i++)
                    grid.PutUntrusted(ValueX(row), at + i, wrapped[i], new CellStyle(row.Tone, row.Bold), Math.Max(10, width - 3 - ValueX(row)));
                at += wrapped.Length;
            }
        }

        return new LaidCard(postId, height, height, 0, Draw);
    }
}
