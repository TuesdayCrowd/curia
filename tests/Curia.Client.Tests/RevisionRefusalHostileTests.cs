using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Canon.Json;
using Curia.Client.Cli;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// RV1, RV2, RV4, RV5 and RV6 (errata G152, R11.47 (rev.); defect D156, its second site): the refusal of a revision of a post the Forum serves as superseded names the successor as a display literal and prints
/// <c>curia read '&lt;id&gt;'</c> only for an id of the store's form that a shell reads back as itself; for any other id the whole refusal is the not-an-id sentence and holds no command. The words are read from the errata
/// (<see cref="PublishedRecheckFormWords"/>). An honest Forum serves post ids of the store's form, so every probe serves the hostile id through a stub or builds the list itself.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class RevisionRefusalHostileTests : IDisposable
{
    private static readonly string Digest = "sha256:" + new string('7', 64);
    private readonly StubLog _log = new();

    public void Dispose()
    {
        _log.Dispose();
        GC.SuppressFinalize(this);
    }

    private static string Refusal(string id) => Supersession.RevisionRefusal([new Successor(Digest, id)])!.Value.Text;

    private static bool HoldsHostileCharacter(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c)) return true;
            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse) return true;
        }

        return false;
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string Shorten(string text) => text.Length <= 220 ? text : text[..220] + "...";

    /// <summary>The problems in the refusal text for a successor id that is not a store id: the published sentence, no command, and the value only as the one display literal.</summary>
    private static List<string> NotAnIdProblems(string label, string value, string text)
    {
        var problems = new List<string>();
        var literal = PublishedRecheckFormWords.Shown(value);
        var expected = PublishedRecheckFormWords.RevisionNotAnId.Replace("<value>", literal, StringComparison.Ordinal);
        if (!string.Equals(text, expected, StringComparison.Ordinal)) problems.Add($"{label}: the text is not the published not-an-id sentence");
        var removed = Occurrences(text, literal);
        var rest = text.Replace(literal, string.Empty, StringComparison.Ordinal);
        if (rest.Contains("curia read", StringComparison.Ordinal) || rest.Contains('`', StringComparison.Ordinal)) problems.Add($"{label}: a command or a code span is printed outside the literal");
        if (removed != 1) problems.Add($"{label}: the display literal is written {removed} times");
        if (text.Length > 1000) problems.Add($"{label}: the sentence is {text.Length} characters, not bounded");
        if (HoldsHostileCharacter(rest)) problems.Add($"{label}: a raw hostile character outside the literal");
        if (value.Length >= 3 && value.Length <= 80 && rest.Contains(value, StringComparison.Ordinal)) problems.Add($"{label}: the value is written outside the literal");
        return problems;
    }

    /// <summary>
    /// RV1. A successor whose post id is not of the store's form: the refusal is the not-an-id sentence of R11.47 words (rev.) with the display literal in its place, holds no <c>curia read</c> and no backtick, and the
    /// value appears nowhere but in that one literal (the literal removed once, then no hostile character and no copy of the value remains). The control, a store id, prints the honest sentence and the exact span
    /// <c>`curia read '&lt;id&gt;'`</c> (argv equivalence alone would pass the old double-quoted form), which a shell reads as <c>read</c> and the id.
    /// </summary>
    [Fact]
    public void R11_47_RV1_ASuccessorThatIsNotAStoreIdPrintsNoCommand()
    {
        var problems = new List<string>();
        foreach (var (name, value) in HostileDigestValues.HostilePostIds().Append(("1 MiB", new string('a', 1_048_000))))
        {
            if (string.Equals(name, "control", StringComparison.Ordinal)) continue;
            problems.AddRange(NotAnIdProblems(name, value, Refusal(value)));
        }

        foreach (var id in new[] { HostileDigestValues.StoreId, StubLog.PostId, "01M9YNBF0GDCPWE90EYSGD99S9" })
        {
            var text = Refusal(id);
            var expected = PublishedRecheckFormWords.RevisionHonest(DisplayLiteral.Of(id), id);
            if (!string.Equals(text, expected, StringComparison.Ordinal)) problems.Add($"control {id}: the text is not the published honest sentence");
            var after = text.IndexOf("read it with ", StringComparison.Ordinal);
            var span = after < 0 ? string.Empty : text[(after + "read it with ".Length)..].Split(". Nothing was sent.")[0];
            if (!string.Equals(span, "`curia read '" + id + "'`", StringComparison.Ordinal)) problems.Add($"control {id}: the span is {Shorten(span)}");
            else if (!PosixShell.Argv(span.Trim('`')).SequenceEqual(["read", id])) problems.Add($"control {id}: a shell does not read the span as read and the id");
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Take(6)))}");
    }

    private async Task<ProvenancePost> SupersededPostAsync(string id)
    {
        _log.SupersededBy = [new Successor(Digest, id)];
        var read = await _log.Client().GetPostAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(read.TryGetValue(out var post, out var refusal), refusal?.Summary);
        return post!;
    }

    /// <summary>
    /// RV2. <c>Program.ReviseRefusal</c> over a post the stub serves with the hostile successor and written by the signing agent: the refusal is RV1's text. And one run of the real <c>curia revision</c> per value class
    /// (a command substitution, a backtick, a line break with a command, a store id): exit 1, the printed line is RV1's, and no request reaches the Forum's write route.
    /// </summary>
    [Fact]
    public async Task R11_47_RV2_TheClientRefusesInTheSameWords()
    {
        var problems = new List<string>();
        var unitValues = HostileDigestValues.HostilePostIds();
        var ran = 0;
        var skipped = new List<string>();
        foreach (var (name, value) in unitValues)
        {
            if (HostileDigestValues.Sendable(value) is not { } sendable || sendable != value)
            {
                skipped.Add(name);
                continue;
            }

            ran++;
            var post = await SupersededPostAsync(value);
            var (refusal, _) = Program.ReviseRefusal(post, post.Provenance.Author!);
            if (refusal is null) { problems.Add($"{name}: not refused"); continue; }
            problems.AddRange(NotAnIdProblems(name, value, refusal));
        }

        HostileDigestValues.AssertRanAgainstTheList("RV2 (unit)", unitValues.Count, ran, skipped, "empty", "unpaired surrogate");

        var savedHome = Environment.GetEnvironmentVariable("CURIA_CLIENT_HOME");
        var savedFactory = Program.HttpClientFactory;
        try
        {
            foreach (var value in new[] { "$(touch pwned)", "a`id`b", HostileDigestValues.StoreId + "\ncuria read x", HostileDigestValues.StoreId })
            {
                _log.SupersededBy = [new Successor(Digest, value)];
                var before = _log.WrittenBodies.Count;
                Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", _log.Home);
                Program.HttpClientFactory = _ => _log.RawClient();
                var (exit, stdout, stderr) = await ConsoleCapture.CaptureAsync(() => Program.RunAsync(["revision", "--board", "b", "--parent", StubLog.PostId, "--body", "A corrected body.", "--agent", "alice"]));
                var all = PublishedClientWords.Fold(stdout + " " + stderr);
                var expected = HostileDigestValues.StoreId == value
                    ? PublishedRecheckFormWords.RevisionHonest(DisplayLiteral.Of(value), value)
                    : PublishedRecheckFormWords.RevisionNotAnId.Replace("<value>", PublishedRecheckFormWords.Shown(value), StringComparison.Ordinal);
                if (exit != 1) problems.Add($"run {Shorten(value)}: exit {exit}, not 1: {Shorten(all)}");
                // The verb prints the guard through a display literal of its own (Program.RevisedDigestAsync writes `error: {guard}` with a string hole).
                if (!all.Contains(PublishedClientWords.Fold(DisplayLiteral.Of(expected)), StringComparison.Ordinal)) problems.Add($"run {Shorten(value)}: the printed text is not the published one: {Shorten(all)}");
                if (_log.WrittenBodies.Count != before) problems.Add($"run {Shorten(value)}: a write reached the Forum");
            }
        }
        finally
        {
            Program.HttpClientFactory = savedFactory;
            Environment.SetEnvironmentVariable("CURIA_CLIENT_HOME", savedHome);
        }

        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Where(p => !p.StartsWith("run ", StringComparison.Ordinal)).Take(3)))} || runs: {Shorten(string.Join("; ", problems.Where(p => p.StartsWith("run ", StringComparison.Ordinal)).Take(8)))}");
    }

    /// <summary>
    /// RV4. Nothing runs for a hostile value: no text for any value that is not a store id says <c>read it with</c>, so there is no span for a shell to run, and the sentinel file the command substitution would
    /// have created does not exist.
    /// </summary>
    [Fact]
    public void R11_47_RV4_NoSpanIsPrintedForAValueThatIsNotAStoreId()
    {
        var problems = new List<string>();
        foreach (var (name, value) in HostileDigestValues.HostilePostIds())
        {
            var text = Refusal(value).Replace(PublishedRecheckFormWords.Shown(value), string.Empty, StringComparison.Ordinal);
            if (text.Contains("read it with", StringComparison.Ordinal) || text.Contains('`', StringComparison.Ordinal)) problems.Add($"{name}: a span is printed");
        }

        Assert.False(File.Exists("pwned"), "the sentinel file exists");
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s): {Shorten(string.Join("; ", problems.Take(6)))}");
    }

    /// <summary>
    /// RV5, a control (green before and after). The digest-only arm and the forked arm print what they printed on the base, with no <c>curia </c> in either (the sweep's table): the golden strings were captured
    /// from the base run.
    /// </summary>
    [Fact]
    public void R11_47_RV5_TheOtherArmsAreUnchanged()
    {
        var digestOnly = Supersession.RevisionRefusal([new Successor(Digest, null)])!.Value.Text;
        var forked = Supersession.RevisionRefusal([new Successor(Digest, HostileDigestValues.StoreId), new Successor("sha256:" + new string('8', 64), "01J0000000000000000000000A")])!.Value.Text;

        Assert.Equal($"NOT SENT: the Forum reports this post superseded by {DisplayLiteral.Of(Digest)} ({Supersession.NotServedWords}: there is no post id to revise); that revision cannot be addressed by post id and the Forum does not serve it. Nothing was sent.", digestOnly);
        Assert.Equal($"NOT SENT: the Forum reports this post superseded by 2 revisions: {DisplayLiteral.Of(HostileDigestValues.StoreId)}, {DisplayLiteral.Of("01J0000000000000000000000A")}; the chain is already FORKED, and the Forum does not pick one. Choose which post to revise, and revise that one. Nothing was sent.", forked);
        Assert.DoesNotContain("curia ", digestOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("curia ", forked, StringComparison.Ordinal);
    }

    /// <summary>RV6, a control (green before the fix only if the base wrote the single-quoted form, which it did not; so this is red before). The span <c>Supersession</c> writes for a store id is the string <c>Hints.Read</c> writes.</summary>
    [Fact]
    public void R11_47_RV6_TheSpanIsTheOneHintsReadWrites()
    {
        var text = Refusal(HostileDigestValues.StoreId);
        Assert.Contains("`" + Hints.Read(HostileDigestValues.StoreId).Text + "`", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// AG2, a control (green before and after). Two readers of one rule agree: <c>Supersession.TryPostIdWord</c> accepts a value exactly when <c>ServedValue.PostId</c> shows it as itself (its display literal), over the hostile post
    /// ids, the store ids the fixtures use, the case variants of a store id and one near a mebibyte. They are not unified here (item 489 (bo)).
    /// </summary>
    [Fact]
    public void R11_47_AG2_TheTwoPostIdReadersAgree()
    {
        var values = HostileDigestValues.HostilePostIds().Select(v => v.Value).ToList();
        values.AddRange([HostileDigestValues.StoreId, "01J0000000000000000000000A", "01M9YNBF0GDCPWE90EYSGD99S9", "01PARENT00000000000000000A", StubLog.PostId, "01m0572tg0rawz1w6j2sz5zq4e", HostileDigestValues.StoreId + " ", new string('a', 1_048_000), "01TESTRECEIPTPOST000000000A", "01REVISIONID00000000000001"]);

        var problems = new List<string>();
        foreach (var value in values)
        {
            var accepted = Supersession.TryPostIdWord(value, out _);
            var shownAsItself = string.Equals(ServedValue.PostId(value).Text, DisplayLiteral.Of(value), StringComparison.Ordinal);
            if (accepted != shownAsItself) problems.Add($"{(value.Length > 40 ? value[..40] + "..." : value)}: TryPostIdWord {accepted}, ServedValue.PostId {shownAsItself}");
        }

        Assert.True(values.Count >= 30, $"only {values.Count} values");
        Assert.True(problems.Count == 0, $"{problems.Count} disagreement(s) over {values.Count} values: {string.Join("; ", problems.Take(4))}");
    }
}
