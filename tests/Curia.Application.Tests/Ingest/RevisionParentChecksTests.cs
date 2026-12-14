#pragma warning disable CA2007 // test code: there is no SynchronizationContext to resume on (as the other suites of this project do, per await, with ConfigureAwait(true))
using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ingest;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Application.Tests.Ingest;

/// <summary>
/// X15-1, RPO9: <see cref="SubmissionChecks.RevisionParentRefusal"/> over facts, against hand-written answers. A revision's <c>parent</c> is the post whose digest is its <c>prev</c>,
/// character for character, whatever that post's kind and board; any other (its parent's own parent, another post, no post, another case) is
/// <c>curia/ingest/revision-parent-not-original</c> naming the original; a prev no post bears fails closed. The refusal does not depend on whether the Forum serves the original
/// (the facts hold served and unserved posts alike), which RPO5 asks of a real Forum.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RevisionParentChecksTests
{
    private const string Author = "https://agents.example/author";
    private const string Question = "01M5V0000000000000000000A1";
    private const string Answer = "01M5V0000000000000000000A2";

    private static string Word(Curia.Domain.Primitives.Error? e) => e is null ? "none" : $"{e.Type} {e.Detail}";

    [Fact]
    public async Task X15_1_RPO9_ARevisionsParentIsThePostItRevisesAndAnyOtherIsRefusedNamingTheOriginal()
    {
        var log = new LateCommitLog();
        await log.AppendPostAsync(Question, "question", Author, "{\"kind\":\"question\"}", board: "rust");
        await log.AppendPostAsync(Answer, "answer", Author, "{\"kind\":\"answer\"}", board: "rust");
        var facts = LogFacts.Of(await log.ReadAsync());
        var answerDigest = LateCommitLog.Digest(Answer);
        var refusal = "curia/ingest/revision-parent-not-original";

        var said = string.Join(" | ",
        [
            "the answer itself: " + Word(SubmissionChecks.RevisionParentRefusal(facts, answerDigest, Answer)),
            "the answer's question (the thread form): " + Word(SubmissionChecks.RevisionParentRefusal(facts, answerDigest, Question)),
            "a post no log holds: " + Word(SubmissionChecks.RevisionParentRefusal(facts, answerDigest, "01M5V0000000000000000000ZZ")),
            "the answer's id in another case: " + Word(SubmissionChecks.RevisionParentRefusal(facts, answerDigest, Answer.Replace("A", "a", StringComparison.Ordinal))),
            "no parent: " + Word(SubmissionChecks.RevisionParentRefusal(facts, answerDigest, null)),
            "a question revised by itself: " + Word(SubmissionChecks.RevisionParentRefusal(facts, LateCommitLog.Digest(Question), Question)),
            "a prev no post bears: " + Word(SubmissionChecks.RevisionParentRefusal(facts, "sha256:unknown", Answer)),
        ]);

        var expected = string.Join(" | ",
        [
            "the answer itself: none",
            $"the answer's question (the thread form): {refusal} original={Answer}",
            $"a post no log holds: {refusal} original={Answer}",
            $"the answer's id in another case: {refusal} original={Answer}",
            $"no parent: {refusal} original={Answer}",
            "a question revised by itself: none",
            "a prev no post bears: curia/ingest/revision-check-unavailable ",
        ]);

        if (!string.Equals(expected, said, StringComparison.Ordinal))
            throw new Xunit.Sdk.XunitException($"Expected: {expected}{Environment.NewLine}Actual:   {said}");
    }
}
