using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Canon.Json;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// Errata G141 (R10.134 words, R10.126 annotated): a titled or tool row whose first hop is a revision the Forum served and itself lists as superseded says there is a second id on the line above and what the Forum says of it.
/// The clause is keyed on <c>RowRevision.FirstHopSuperseded</c> (the walk read the first hop and its list names a successor), never on a comparison of ids with the heads: a first hop that answers <c>404</c> or is listed by digest alone is
/// not known to be superseded, and the row is then the base row byte for byte. The expected sentences are the errata's (<see cref="PublishedInboxRevisedWords"/>, <see cref="PublishedSweepWords"/>); the ids come from the Forum's own <c>GET</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class InboxEarlierRevisionWordsTests : IDisposable
{
    private const string Digest = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string Digest2 = "sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private const string QuestionId = "01EARLIERQ000000000000000A";
    private readonly StubLog _log = new();

    public void Dispose()
    {
        _log.Dispose();
        GC.SuppressFinalize(this);
    }

    private static ImmutableArray<Successor> Served(params string[] ids) => [.. ids.Select(id => new Successor(Digest, id))];

    private InboxPage Page(ImmutableArray<Successor> firstHop)
    {
        var draft = new PostDraft { Kind = PostKind.Question, Board = "b", Title = "T", Body = "B" };
        _log.ServePost(QuestionId, draft, _log.SignDraft(draft), firstHop);
        var parsed = JsonReader.Parse(Encoding.UTF8.GetBytes("{\"results\":[" + _log.ServedPosts[QuestionId] + "]}"), ClientJson.Limits);
        Assert.True(parsed.TryGetValue(out var value, out var error), error?.Type);
        Assert.True(ForumDocuments.ReadInbox(value!).TryGetValue(out var page, out var readError), readError?.Type);
        return page!;
    }

    /// <summary>The successors each served revision lists, as the test served them: the Forum's own lists, an artifact other than the clause.</summary>
    private readonly Dictionary<string, string[]> _lists = [];

    private void ServeRevision(string id, params string[] successors)
    {
        _lists[id] = successors;
        var draft = new PostDraft { Kind = PostKind.Revision, Board = "b", Parent = QuestionId, Prev = Digest, Body = "B" + id };
        _log.ServePost(id, draft, _log.SignDraft(draft), Served(successors));
    }

    private async Task<RowRevision> ResolveAsync(InboxPage page) =>
        (await RevisionHeads.ResolveAsync(_log.Client(), page.Results, MarkingMode.None, TestContext.Current.CancellationToken)).Single();

    private static string Read(string id) => "curia read " + id;

    private static string Base(params string[] ids) =>
        PublishedInboxRevisedWords.RevisedRow().Replace("<read>", string.Join(", ", ids.Select(Read)), StringComparison.Ordinal);

    private static string WithClause(params string[] ids) =>
        PublishedSweepWords.RowWithEarlierRevision.Replace("<read>", string.Join(", ", ids.Select(Read)), StringComparison.Ordinal);

    /// <summary>Errata G142 (R10.135 words): the clause a revised row gains where another branch of its chain ends at a revision the Forum lists and does not serve.</summary>
    private static string EndClause => PublishedNotServedWords.BranchClause;

    private static string TitledRow(RowRevision revision) => InboxWording.RevisedRow(revision, Read, listsFirstHop: true)!.Value.Text;

    private static string PlainRow(RowRevision revision) => InboxWording.RevisedRow(revision, Read, listsFirstHop: false)!.Value.Text;

    /// <summary>SW14 (F-one, the control, stage 1's Q2). A once-revised question names the same id on both lines: the row is the base row on every form.</summary>
    [Fact]
    public async Task R10_134_SW14_AOnceRevisedRowIsTheBaseRowOnEveryForm()
    {
        ServeRevision("01EARLIERR1000000000000R1");
        var revision = await ResolveAsync(Page(Served("01EARLIERR1000000000000R1")));

        Assert.False(revision.FirstHopSuperseded);
        Assert.Equal(Base("01EARLIERR1000000000000R1"), TitledRow(revision));
        Assert.Equal(Base("01EARLIERR1000000000000R1"), PlainRow(revision));
    }

    /// <summary>SW15 (F-two, stage 1's Q1). A question revised twice: the titled and the tool row carry the errata's clause and name the head; the plain row prints no "superseded by" line and so no clause.</summary>
    [Fact]
    public async Task R10_134_SW15_ATwiceRevisedRowCarriesTheErratasClauseOnTheTitledAndToolFormsAndNotOnThePlainOne()
    {
        ServeRevision("01EARLIERR1000000000000R1", "01EARLIERR2000000000000R2");
        ServeRevision("01EARLIERR2000000000000R2");
        var revision = await ResolveAsync(Page(Served("01EARLIERR1000000000000R1")));

        Assert.True(revision.FirstHopSuperseded);
        Assert.Equal(WithClause("01EARLIERR2000000000000R2"), TitledRow(revision));
        Assert.Equal(Base("01EARLIERR2000000000000R2"), PlainRow(revision));
        Assert.Equal(PublishedSweepWords.RowWithEarlierRevision.Replace("<read>", InboxWording.ToolRead("01EARLIERR2000000000000R2"), StringComparison.Ordinal), InboxWording.RevisedRow(revision, InboxWording.ToolRead, listsFirstHop: true)!.Value.Text);
    }

    /// <summary>SW16 (F-404, a keystone control). A fork whose second first hop answers 404 is not known to be superseded: the row is the base row, naming the one head, and (errata G142) the end clause of the branch the Forum does not serve.</summary>
    [Fact]
    public async Task R10_134_SW16_AFirstHopThatAnswers404IsNotSaidToBeSuperseded()
    {
        ServeRevision("01EARLIERA1000000000000R1");
        _log.RefusedPosts["01EARLIERB1000000000000R1"] = (System.Net.HttpStatusCode.NotFound, "curia/posts/not-found");
        var revision = await ResolveAsync(Page(Served("01EARLIERA1000000000000R1", "01EARLIERB1000000000000R1")));

        Assert.False(revision.FirstHopSuperseded);
        Assert.Equal(Base("01EARLIERA1000000000000R1") + EndClause, TitledRow(revision));
    }

    /// <summary>SW17 (F-digest, a keystone control). A first hop listed by digest alone has no id to read: the row is the base row plus (errata G142) the end clause, and no read is issued for it.</summary>
    [Fact]
    public async Task R10_134_SW17_AFirstHopListedByDigestAloneIsNotSaidToBeSupersededAndCausesNoRead()
    {
        ServeRevision("01EARLIERA1000000000000R1");
        var page = Page([new Successor(Digest, "01EARLIERA1000000000000R1"), new Successor(Digest2, null)]);
        _log.Requests.Clear();

        var revision = await ResolveAsync(page);

        Assert.False(revision.FirstHopSuperseded);
        Assert.Equal(Base("01EARLIERA1000000000000R1") + EndClause, TitledRow(revision));
        Assert.Single(_log.Requests, r => r.StartsWith("GET /v1/posts/", StringComparison.Ordinal));
    }

    /// <summary>SW18 (F-fork). A fork whose second first hop is served and lists a successor: the clause is printed, both heads are named.</summary>
    [Fact]
    public async Task R10_134_SW18_AForkWhoseSecondFirstHopIsServedAndSupersededCarriesTheClause()
    {
        ServeRevision("01EARLIERA1000000000000R1");
        ServeRevision("01EARLIERB1000000000000R1", "01EARLIERB2000000000000R2");
        ServeRevision("01EARLIERB2000000000000R2");
        var revision = await ResolveAsync(Page(Served("01EARLIERA1000000000000R1", "01EARLIERB1000000000000R1")));

        Assert.True(revision.FirstHopSuperseded);
        Assert.Equal(WithClause("01EARLIERA1000000000000R1", "01EARLIERB2000000000000R2"), TitledRow(revision));
        Assert.Equal(Base("01EARLIERA1000000000000R1", "01EARLIERB2000000000000R2"), PlainRow(revision));
    }

    /// <summary>SW19. The clause attributes the relation to the Forum's listing and never says a text "was replaced" (stage 5's review).</summary>
    [Fact]
    public void R10_134_SW19_TheErratasClauseNeverSaysReplaced() =>
        Assert.DoesNotContain("replaced", PublishedSweepWords.RowWithEarlierRevision, StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> Closure(IReadOnlyDictionary<string, string[]> lists, string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>([id]);
        while (queue.Count > 0)
            foreach (var next in lists.GetValueOrDefault(queue.Dequeue(), []))
                if (seen.Add(next)) queue.Enqueue(next);
        return seen;
    }

    /// <summary>
    /// IHD14 (errata G141, the clause checked against the Forum's own lists, not against its sentence). For each row that prints the clause (the three-deep row and the served fork) every id the instruction names is on the "superseded by" line
    /// or is a later revision the Forum lists after one of the line's ids, and every id on the line that is not named is itself listed as superseded in the Forum's data.
    /// </summary>
    [Fact]
    public async Task R10_134_IHD14_TheClausesTwoClaimsHoldOfTheForumsOwnLists()
    {
        ServeRevision("01EARLIERR1000000000000R1", "01EARLIERR2000000000000R2");
        ServeRevision("01EARLIERR2000000000000R2");
        var deep = (Line: new[] { "01EARLIERR1000000000000R1" }, Row: await ResolveAsync(Page(Served("01EARLIERR1000000000000R1"))));
        ServeRevision("01EARLIERA1000000000000R1");
        ServeRevision("01EARLIERB1000000000000R1", "01EARLIERB2000000000000R2");
        ServeRevision("01EARLIERB2000000000000R2");
        var fork = (Line: new[] { "01EARLIERA1000000000000R1", "01EARLIERB1000000000000R1" }, Row: await ResolveAsync(Page(Served("01EARLIERA1000000000000R1", "01EARLIERB1000000000000R1"))));

        foreach (var (line, row) in new[] { deep, fork })
        {
            Assert.True(row.FirstHopSuperseded);
            Assert.Equal(WithClause([.. row.HeadIds]), TitledRow(row));
            foreach (var named in row.HeadIds)
                Assert.True(line.Contains(named) || line.Any(onLine => Closure(_lists, onLine).Contains(named, StringComparer.Ordinal)), $"{named} is neither on the line nor listed after an id on it");
            foreach (var unnamed in line.Where(onLine => !row.HeadIds.Contains(onLine)))
                Assert.NotEmpty(_lists[unnamed]);
        }
    }

    /// <summary>
    /// IHD15 (the mixed row, keystone for the old over-claim). One first hop served and itself superseded, a second listed by digest alone: the row prints the clause naming only the head, and says nothing of an unnamed id's own state
    /// (the old wording said every unnamed id on the line was "listed as itself superseded", false of the digest-only one).
    /// </summary>
    [Fact]
    public async Task R10_134_IHD15_AMixedRowSaysNothingOfAnUnnamedIdsOwnState()
    {
        ServeRevision("01EARLIERB1000000000000R1", "01EARLIERB2000000000000R2");
        ServeRevision("01EARLIERB2000000000000R2");
        var revision = await ResolveAsync(Page([new Successor(Digest, "01EARLIERB1000000000000R1"), new Successor(Digest2, null)]));

        Assert.True(revision.FirstHopSuperseded);
        var row = TitledRow(revision);
        Assert.Equal(WithClause("01EARLIERB2000000000000R2") + EndClause, row);
        Assert.DoesNotContain("itself superseded", row, StringComparison.Ordinal);
        Assert.DoesNotContain("replaced", row, StringComparison.OrdinalIgnoreCase);
    }
}
