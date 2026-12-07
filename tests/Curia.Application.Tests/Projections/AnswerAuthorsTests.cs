using System.Diagnostics.CodeAnalysis;
using Curia.Application.Projections;
using Curia.Domain.Content;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// R9.91 (errata G101), probes ANA1 to ANA5: the number of distinct authors among the answers the Forum serves a question. <b>Oracle:</b> the scene each fact builds (post by post: id, kind, parent,
/// author, <c>prev</c>, and the serving filter the fact chooses), counted by hand beside R9.91's sentence; never the index's own report.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class AnswerAuthorsTests
{
    private static readonly string Q = PostLogScene.Id("Q");
    private static readonly string Q2 = PostLogScene.Id("Q2");
    private static readonly string C = PostLogScene.Id("C");
    private static readonly string Rev = PostLogScene.Id("REV");
    private const string Asker = "https://agents.example/asker";
    private const string One = "https://agents.example/one";
    private const string Two = "https://agents.example/two";
    private const string Three = "https://agents.example/three";

    private static string A(int n) => PostLogScene.Id($"A{n}");

    /// <summary>
    /// The hand table. Q has five answers A0 to A4 by <c>One</c>, one answer A5 by <c>Two</c> and one answer A6 by <c>Three</c>, who has no other post; Rev is <c>One</c>'s revision of A0 and C is a comment by
    /// <c>Three</c>. Q2 has no answer. With nothing withheld: 7 served, 3 authors.
    /// </summary>
    private static async Task<PostLogScene.Built> BuildAsync(CancellationToken ct)
    {
        var scene = new PostLogScene();
        await scene.PostAsync(Q, PostLogScene.DigestOf('q'), PostKind.Question, Asker, null, null, ct).ConfigureAwait(false);
        await scene.PostAsync(Q2, PostLogScene.DigestOf('r'), PostKind.Question, Asker, null, null, ct).ConfigureAwait(false);
        for (var i = 0; i < 5; i++)
            await scene.PostAsync(A(i), PostLogScene.DigestOf((char)('a' + i)), PostKind.Answer, One, Q, null, ct).ConfigureAwait(false);
        await scene.PostAsync(A(5), PostLogScene.DigestOf('f'), PostKind.Answer, Two, Q, null, ct).ConfigureAwait(false);
        await scene.PostAsync(A(6), PostLogScene.DigestOf('g'), PostKind.Answer, Three, Q, null, ct).ConfigureAwait(false);
        await scene.PostAsync(Rev, PostLogScene.DigestOf('h'), PostKind.Revision, One, Q, PostLogScene.DigestOf('a'), ct).ConfigureAwait(false);
        await scene.PostAsync(C, PostLogScene.DigestOf('i'), PostKind.Comment, Three, Q, null, ct).ConfigureAwait(false);
        return await scene.BuildAsync(ct).ConfigureAwait(false);
    }

    /// <summary>ANA1. Five answers by one author and one by another: 7 served, 3 authors; with the other two withheld, 5 served and 1 author.</summary>
    [Fact]
    public async Task R9_91_ANA1_FiveAnswersByOneAuthorAreOneAuthor()
    {
        var built = await BuildAsync(TestContext.Current.CancellationToken);
        var question = built.Post(Q);

        Assert.Equal((7, 3), (built.Index(_ => true).ServedAnswersTo(question), built.Index(_ => true).ServedAuthorsTo(question)));
        Assert.Equal((5, 1), (built.Index(id => id != A(5) && id != A(6)).ServedAnswersTo(question), built.Index(id => id != A(5) && id != A(6)).ServedAuthorsTo(question)));
    }

    /// <summary>ANA2. Five answers by five authors read 5 and 5 (a new scene, so that a count that returns the served count is not green on ANA1's table alone).</summary>
    [Fact]
    public async Task R9_91_ANA2_FiveAnswersByFiveAuthorsAreFiveAuthors()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = new PostLogScene();
        await scene.PostAsync(Q, PostLogScene.DigestOf('q'), PostKind.Question, Asker, null, null, ct).ConfigureAwait(true);
        for (var i = 0; i < 5; i++)
            await scene.PostAsync(A(i), PostLogScene.DigestOf((char)('a' + i)), PostKind.Answer, $"https://agents.example/who{i}", Q, null, ct).ConfigureAwait(true);
        var built = await scene.BuildAsync(ct).ConfigureAwait(true);

        var index = built.Index(_ => true);
        Assert.Equal((5, 5), (index.ServedAnswersTo(built.Post(Q)), index.ServedAuthorsTo(built.Post(Q))));
    }

    /// <summary>ANA3. The withheld answer's author, who has no other served answer, is not counted: A6 withheld reads 6 served and 2 authors. A withheld answer by an author with other served answers changes nothing.</summary>
    [Fact]
    public async Task R9_91_ANA3_AWithheldAnswersSoleAuthorIsNotCounted()
    {
        var built = await BuildAsync(TestContext.Current.CancellationToken);
        var question = built.Post(Q);

        Assert.Equal((6, 2), (built.Index(id => id != A(6)).ServedAnswersTo(question), built.Index(id => id != A(6)).ServedAuthorsTo(question)));
        Assert.Equal((6, 3), (built.Index(id => id != A(0)).ServedAnswersTo(question), built.Index(id => id != A(0)).ServedAuthorsTo(question)));
    }

    /// <summary>ANA4. A revision of an answer by its author is no answer: it is not counted as an answer and its author is not counted for it. With every answer of <c>One</c> withheld, the revision (served) adds no author.</summary>
    [Fact]
    public async Task R9_91_ANA4_ARevisionOfAnAnswerIsNotCounted()
    {
        var built = await BuildAsync(TestContext.Current.CancellationToken);
        var question = built.Post(Q);

        var onlyRevisionOfOne = built.Index(id => id is not ("" or null) && id != A(0) && id != A(1) && id != A(2) && id != A(3) && id != A(4));
        Assert.Equal((2, 2), (onlyRevisionOfOne.ServedAnswersTo(question), onlyRevisionOfOne.ServedAuthorsTo(question)));
    }

    /// <summary>ANA5. A question nobody answered, and a comment's author, read 0 authors; the count of a question with no answer is 0 beside 0 served.</summary>
    [Fact]
    public async Task R9_91_ANA5_NoAnswersIsNoAuthors()
    {
        var built = await BuildAsync(TestContext.Current.CancellationToken);

        var index = built.Index(_ => true);
        Assert.Equal((0, 0), (index.ServedAnswersTo(built.Post(Q2)), index.ServedAuthorsTo(built.Post(Q2))));

        var none = built.Index(id => id == Q || id == C);
        Assert.Equal((0, 0), (none.ServedAnswersTo(built.Post(Q)), none.ServedAuthorsTo(built.Post(Q))));
    }

    /// <summary>ANA5b. The authors are compared ordinally: two identifiers that differ only in case are two authors (non-property (e)).</summary>
    [Fact]
    public async Task R9_91_ANA5b_AuthorsAreComparedOrdinally()
    {
        var ct = TestContext.Current.CancellationToken;
        var scene = new PostLogScene();
        await scene.PostAsync(Q, PostLogScene.DigestOf('q'), PostKind.Question, Asker, null, null, ct).ConfigureAwait(true);
        await scene.PostAsync(A(0), PostLogScene.DigestOf('a'), PostKind.Answer, "https://agents.example/Who", Q, null, ct).ConfigureAwait(true);
        await scene.PostAsync(A(1), PostLogScene.DigestOf('b'), PostKind.Answer, "https://agents.example/who", Q, null, ct).ConfigureAwait(true);
        var built = await scene.BuildAsync(ct).ConfigureAwait(true);

        Assert.Equal(2, built.Index(_ => true).ServedAuthorsTo(built.Post(Q)));
    }
}
