using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// PR 3 (errata G47, plan ruling 23), CHN55: every read of a post's <c>.Parent</c> in <c>src/</c> is a reasoned row, held as a build-failing fence by
/// file and count, as <see cref="PortStringFenceTests"/> holds a port's <c>string</c>. A revision's <c>parent</c> is its author's word and no listing
/// reads it to place a post (R9.48); the reads below are the ones Task 0's M4 found, none of which places a revision. A read in a file with no row, or
/// more reads in a file than its row allows, fails and names the file, so a new reader of the author's word that decides something is a review
/// by build failure and not the next exercise's finding.
///
/// <para>The scan is a source scan of every <c>*.cs</c> under <c>src/</c> (outside <c>bin</c> and <c>obj</c>), for the member access <c>.Parent</c>
/// as a whole word and the property pattern <c>Parent:</c>. It is a control, green on the unmodified tree, and goes red under FCHN68 (a new placement read).</para>
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class ParentReadFenceTests
{
    /// <summary>The reads, by file (repository-relative, forward slashes): how many, and why none of them places a revision.</summary>
    private static readonly (string File, int Reads, string Reason)[] Rows =
    [
        ("src/Curia.Application/Ingest/IngestPipeline.cs", 3, "ADMIT parses the submitted parent as a reference (two reads on one line), and PERSIST copies it into the event payload; neither decides a thread"),
        ("src/Curia.Application/Projections/PostProjection.cs", 1, "placement of a post of any kind but a revision (R9.48): the one place a parent places a post"),
        ("src/Curia.Application/Ingest/SubmissionDecider.cs", 1, "the existence check of a submitted answer or comment (G38, errata G87's sixth part): the author's parent is parsed as a reference and asked of the read the plan names it for; it places no thread"),
        ("src/Curia.Application/Reads/SubmitRead.cs", 1, "the plan names the stream of the post an answer or comment replies to (its parent) to decide that it exists, its kind and its board; the author's word is a key of a stream there and places nothing"),
        ("src/Curia.Application/Reads/ReadPlan.cs", 3, "the closed clause list names PayloadMember.Parent, the member whose md5 is indexed (db/0009): a key of a lookup, never a decision about a thread"),
        ("src/Curia.Application/Reads/WholeLogPlanReader.cs", 3, "the reference semantics of that clause and of ThreadOf's closure (a parent read from the payload, as the index and the fold read it)"),
        ("src/Curia.Infrastructure/PostgresPlanReader.cs", 2, "the statements of that clause: md5 of the payload's parent with an equality recheck, bounded whatever the author wrote (R11.6 (add.), second)"),
        ("src/Curia.Application/Reads/ServedPageRead.cs", 15, "a served page reads an answer's parent to read the thread's stream (its acceptance, R8.68) and a correction chain's root's parent, and names a question's answers by ChildrenOf; each is a key of a stream, and the placement of a post stays PostProjector's. A board's page (errata G92) adds two reads, both of the seed: an answer is read for a candidate question when its parent is one (stage 3 reads the answers a question lists, R9.69), a membership test against the candidates' question ids and no placement The caller's own window (errata G108) adds two reads of one lambda: the posts that name a candidate as parent are read whole (their streams and authors), because a reply is a comment on the post and its being served is decided from its own stream; a key of ChildrenOf and a key of the stream, never a placement. The same window (errata G133) names, for each answer it holds, the question the answer is attached to (its parent), in three reads: two build one set (siblingParents), a key of ChildrenOf, so that the served answers to that question are read and counted, and one is a membership test of the third stage's seed, which reads those answers' streams and authors; the author's word places nothing."),
        ("src/Curia.Application/Reads/MineRead.cs", 2, "a reply is a served comment whose parent is the post (errata G108, R9.92): ServedRepliesTo counts the comments the page was read for, by the parent they name, a key of ChildrenOf and the same relation the board page lists answers by; it places nothing and decides no thread, and a withheld comment is not counted; and ServedAnswersOnQuestion (errata G133) finds the question an answer is attached to in the window's own posts by the answer's parent, to hand it to AcceptedAnswerIndex.ServedAnswersTo, the one function that counts a question's served answers: a key of a lookup, placing nothing"),
        ("src/Curia.Application/Reads/SearchRead.cs", 4, "the page's render context (errata G88): the answers attached to a page's questions are read by their parent, a key of ChildrenOf, and the posts the page's seeds name, and the questions a page's answer hits are attached to are read for what the answer states of its question (R9.71: revised before or after it, the one fact that is the question author's); the author's word places nothing"),
        ("src/Curia.Application/Reads/AgentRead.cs", 2, "the read plan names the stream of the thread an answer belongs to (its parent) to read that thread's acceptances (R8.68, errata G87); the author's word is a key of a stream there and places nothing"),
        ("src/Curia.Application/Projections/AcceptedAnswerIndex.cs", 2, "ThreadOf: the question an answer is attached to, read from the chain root's parent, never from a revision's; and QuestionIdOfAnswer: an answer's own attachment, the one read the served-answer count and question_revised both make (answers only, G76, R9.69 and R9.71)"),
        ("src/Curia.Application/Projections/InboxSelection.cs", 1, "the inbox counts the answers whose parent is a question; answers only"),
        ("src/Curia.Api/ForumEndpoints.cs", 4, "SubmitAttemptAsync (X15-1): the revision's submitted parent is handed to the one decision that compares it with the post its prev names, an ingest refusal and no placement; InboxAsync (errata G94): no longer reads a parent, the questions the reader answered being the selection's own anti-join; PersistSubmissionAsync: the existence check of a submitted answer or comment (G38); AcceptAnswerAsync: the chain root's parent, read for the accept route; ToResponse: the wire copy of the author's parent. The duplicate refusal's filter on answers is gone: it lists them from AcceptedAnswerIndex.ServedAnswersOf (G76)"),
        ("src/Curia.Client/MineWording.cs", 1, "an answer's mine row points to the thread its question holds by the answer's parent, written as a display literal beside the command that reads a thread (errata G130): the parent is the author's word and the thread read is the check; it places no post and decides no thread"),
        ("src/Curia.Client/TitledIndex.cs", 1, "prints the author's parent beside a title, escaped, as the author's word"),
        ("src/Curia.Client/SignatureCheck.cs", 1, "reads post.Parent only to compare it with the parent the signed envelope names, in the one comparison function; it does not print it (the detail prints it through ServedValue.Name), does not walk to the parent, and does not use it as a selector"),
        ("src/Curia.Client/ActaCheck.cs", 1, "reads post.Parent only to compare it with the parent the log entry's payload carries, in the one comparison function the signature check uses; it prints it only in the mismatch sentence, through ServedValue.Name; it does not walk to the parent and does not use it as a selector"),
        ("src/Curia.Client/Passage.cs", 1, "prints the author's parent as a line, escaped, as the author's word"),
        ("src/Curia.Client/SubmissionBuilder.cs", 1, "writes the draft's parent into the envelope being signed"),
        ("src/Curia.Mcp/ForumTools.cs", 2, "curia_read's walk to a root and its cut line (plan ruling 5)"),
        ("src/Curia.Mcp/WriteTools.cs", 2, "two reads: the receipt prints the draft's parent (.Parent), and RevisedQuestionPointerAsync matches a verified revision's signed envelope by the property pattern `Parent: { Length: > 0 }` to name the question a revision revises in a refusal; it decides no placement because each step is accepted only when the parent's Forum-served superseded_by lists the digest recomputed from the revision (the author's word is never trusted alone), and it places no post, only a pointer"),
        ("src/Curia.Client.Cli/Screen/PassageHeader.cs", 1, "the screen's header prints the author's parent"),
        ("src/Curia.Client.Cli/Screen/BoardModel.cs", 1, "the board layout places a comment under the card its parent names, labelled as its author's word (replying to <id> (as its author wrote it; the Forum has not checked that it answers that post)) and one level in; a revision is placed from the Forum's own members (Revises, SupersededBy) and never from its parent"),
        ("src/Curia.Client.Cli/Screen/BoardDetail.cs", 2, "the board layout's details card prints the author's parent as a display value, as the screen's header does, and the content card's status words a comment's place as its author's word (replying to <id> (author's word))"),
    ];

    // The member access `.Parent`, and the property pattern `Parent:` (`is { Parent: { Length: > 0 } p }`), which reads the same member without the dot.
    [GeneratedRegex(@"\.Parent\b|\bParent\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex ParentRead();

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        return dir?.FullName ?? throw new InvalidOperationException("Could not find a 'src' directory above " + AppContext.BaseDirectory);
    }

    /// <summary>CHN55. Every file under <c>src/</c> that reads <c>.Parent</c> has a row, and none reads more than its row allows.</summary>
    [Fact]
    public void R9_48_CHN55_EveryReadOfAPostsParentIsAReasonedRow()
    {
        var root = RepositoryRoot();
        var scanned = 0;
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal)) continue;
            scanned++;
            var reads = ParentRead().Count(File.ReadAllText(file));
            if (reads > 0) found[relative] = reads;
        }

        // The scan must not be vacuous: it read source files, and it found the reads the rows describe.
        Assert.True(scanned > 100, $"the scan read {scanned} source files under src/");
        Assert.NotEmpty(found);

        var problems = new List<string>();
        foreach (var (file, count) in found)
        {
            var row = Rows.FirstOrDefault(r => r.File == file);
            if (row.File is null) problems.Add($"{file} reads .Parent {count} time(s) and has no row (a new reader of the author's word)");
            else if (count > row.Reads) problems.Add($"{file} reads .Parent {count} time(s); its row allows {row.Reads}");
        }

        foreach (var row in Rows.Where(r => !found.ContainsKey(r.File)))
            problems.Add($"{row.File} has a row and reads no .Parent (a stale row: {row.Reason})");

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
