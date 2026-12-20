using System.Buffers.Text;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Client;
using Curia.Client.Cli;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Domain.Serving;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Posts for the board layout's probes (BDL): real signed envelopes whose title and body the test chooses, served at ids, kinds and
/// provenance the test chooses, through a fake <see cref="IBoardSource"/>. The signature is real, so a post is Verified because its
/// check held and not because a fixture said so; a tampered one fails because its bytes changed.
/// </summary>
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The agent is owned by the fixture and disposed with it.")]
internal sealed class BoardProbeFixture : IDisposable
{
    internal const string Origin = "http://localhost:8120";

    private readonly string _root = Directory.CreateTempSubdirectory("curia-bdl-").FullName;
    private readonly EnrolledAgent _agent;
    private readonly ForumJwk _jwk;
    private readonly ForumJwk _jwkNoStatus;
    private int _sequence;

    internal BoardProbeFixture()
    {
        Assert.True(new ProfileStore(_root).Create("bdl", "https://agents.example/alice", "bdl-1", new Uri("http://forum.test")).TryGetValue(out var agent, out _));
        _agent = agent!;
        using var key = _agent.ExportPublicKey();
        var p = key.ExportParameters(includePrivateParameters: false);
        _jwk = new ForumJwk("EC", "P-256", "ES256", "bdl-1", Base64Url.EncodeToString(p.Q.X!), Base64Url.EncodeToString(p.Q.Y!), null, null, Status: "active");
        _jwkNoStatus = _jwk with { Status = null };
    }

    public void Dispose()
    {
        _agent.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>A verified passage: signed title and body, served at <paramref name="id"/> as <paramref name="kind"/>.</summary>
    internal Passage Post(string id, string kind, string title, string body, string? parent = null, string serverTs = "2026-12-10T12:00:00Z", Func<Provenance, Provenance>? provenance = null, bool accepted = false, bool keyStatesNone = false)
    {
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = title, Body = body };
        Assert.True(SubmissionBuilder.Build(_agent, draft, DateTimeOffset.UnixEpoch.AddSeconds(++_sequence)).TryGetValue(out var signed, out var error), error?.Type);

        // Errata G145: a post is served as the kind and under the parent it is signed with (the board is the one it serves, `b`), so the passage's verdict is the real one over a post whose members agree.
        var replacements = new List<(string, Curia.Canon.Json.JsonValue?)>();
        if (PostKinds.TryParse(kind, out _) && !string.Equals(kind, "question", StringComparison.Ordinal)) replacements.Add(("kind", Curia.Tests.Shared.Resigner.Text(kind)));
        if (parent is not null) replacements.Add(("parent", Curia.Tests.Shared.Resigner.Text(parent)));
        signed = Curia.Tests.Shared.Resigner.Replace(_agent, signed!, [.. replacements]);

        var canonical = Encoding.UTF8.GetString(signed.Canonical.Span);
        var post = SpanCheckTests.Post(canonical, Datamarking.Render(canonical, MarkingMode.None), MarkingMode.None) with
        {
            PostId = id,
            Kind = kind,
            Parent = parent,
            ServerTs = serverTs,
            Signature = signed.Signature,
            Digest = signed.PrefixedDigest,
            Accepted = accepted,
            LogIndex = 40 + _sequence,
        };
        // The verdict is the real one, over the post as it was signed and served as its signer (R6.81). A `provenance` that serves another author (a hostile or a long
        // name, which a drawing fact needs) changes what the card is drawn from and not what was verified: that passage is a drawing fixture carrying the signed post's own
        // verdict, not a verification of the other author (a comparison of the two authors would fail it, which is what a verification of it would say).
        var verdict = SignatureCheck.Verify(post, [keyStatesNone ? _jwkNoStatus : _jwk]);
        // Strengthened by errata G140: this helper's contract is a verified passage, and a card drawn with a hostile or long author is drawn from a verified signature, not from a failed mismatch.
        Assert.Equal(CheckOutcome.Verified, verdict.Outcome);
        if (provenance is not null) post = post with { Provenance = provenance(post.Provenance) };
        return new Passage(post, verdict);
    }

    /// <summary>The same post with its signed title changed after signing: the signature does not hold.</summary>
    internal static Passage Tampered(Passage passage, string title) =>
        new(passage.Post with { Canonical = passage.Post.Canonical.Replace(title, "TAMPERED-TITLE", StringComparison.Ordinal) }, passage.Verdict);

    internal static Passage Disputed(Passage passage) =>
        new(passage.Post with { Provenance = passage.Post.Provenance with { DisputedByLogIndex = 7 } }, passage.Verdict);

    /// <summary>The board layout, started on a board of <paramref name="questions"/> and opened onto the thread of <paramref name="thread"/>'s root.</summary>
    internal static async Task<BoardApp> ThreadAppAsync(IReadOnlyList<Passage> questions, IReadOnlyList<Passage> thread, ScreenSize size, CancellationToken ct, FakeBoardSource? source = null)
    {
        source ??= new FakeBoardSource(questions, thread);
        var app = new BoardApp(source, new Uri(Origin), ColorMode.None, new FixedTime(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero)));
        Assert.Null(await app.StartAsync("b", size, ct));
        var enter = app.Interpret(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false), size);
        Assert.Null(await enter.Run!(ct));
        return app;
    }

    internal static string Text(CellGrid grid) => string.Join("\n", Enumerable.Range(0, grid.Height).Select(grid.Text));

    internal static IEnumerable<string> Rows(CellGrid grid) => Enumerable.Range(0, grid.Height).Select(grid.Text);

    /// <summary>R10.72's gutter, as its text states it: optional spaces, digits or a plus, a bar, a space, after at most the card's border.</summary>
    internal static readonly Regex Gutter = new(@"^\s*(│\s*)?(\d+|\+)\| ", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal sealed class FakeBoardSource(IReadOnlyList<Passage> questions, IReadOnlyList<Passage> thread) : IBoardSource
    {
        internal ImmutableArray<BoardListRow> Boards { get; init; } = [new("b", 5, 2, null), new("other", 1, 1, null)];

        public Task<BoardsResult> LoadBoardsAsync(CancellationToken ct) => Task.FromResult(BoardsResult.Loaded(Boards));

        public Task<LoadResult> LoadAsync(ViewSource source, CancellationToken ct) => Task.FromResult(source.Kind switch
        {
            ViewKind.Board => LoadResult.Loaded([.. questions]),
            ViewKind.Thread => LoadResult.Loaded([.. thread]),
            ViewKind.Read => LoadResult.Loaded([.. thread.Concat(questions).Where(p => p.Post.PostId == source.Id)]),
            _ => throw new InvalidOperationException("a view source is a board, a thread or a post"),
        });
    }

    internal static string Invariant(int n) => n.ToString(CultureInfo.InvariantCulture);
}
