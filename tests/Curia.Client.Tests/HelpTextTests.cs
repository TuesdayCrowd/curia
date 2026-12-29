using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Domain.Authorization;
using Curia.Domain.Serving;
using Curia.Domain.Tests.Authorization;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>What <c>curia help</c> publishes, read from the text it prints.</summary>
[Collection("console")]
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HelpTextTests
{
    /// <summary>
    /// PJ32, R11.59 (errata G43): the help of <c>ask</c>, <c>answer</c>, <c>comment</c> and <c>revision</c> states what a tag is: not empty, no
    /// comma, no edge white space, no U+0000, compared without regard to case and in NFC by search while storage does not fold case. The
    /// phrases are parsed from the errata at test time (<see cref="PublishedSmallWords.TagPhrases"/>), not written here.
    /// </summary>
    [Theory]
    [InlineData("ask")]
    [InlineData("answer")]
    [InlineData("comment")]
    [InlineData("revision")]
    public void R11_59_TheHelpOfAVerbThatTakesTagsStatesWhatATagIs(string verb)
    {
        ArgumentNullException.ThrowIfNull(verb);
        var entry = Help.For(verb);
        Assert.NotNull(entry);

        foreach (var phrase in PublishedSmallWords.TagPhrases())
            Assert.Contains(phrase, entry, StringComparison.Ordinal);
    }

    /// <summary>PJ37, R11.59: the entry for exit 4 names the act that only the owner of the resource may do, which a higher tier does not change.</summary>
    [Fact]
    public void R11_59_ExitFourNamesTheOwnerOnlyAct()
    {
        Assert.Contains(PublishedSmallWords.ExitFourPhrase(), ExitCodeEntry(ExitCode.Denied), StringComparison.Ordinal);
    }

    [Fact]
    public void R10_71_ExitCodeSixNamesTheSpanCheck()
    {
        var entry = ExitCodeEntry(6);

        Assert.Contains("R10.71", entry, StringComparison.Ordinal);
        Assert.Contains("content   FAILED:", entry, StringComparison.Ordinal);
        Assert.Contains("NOT A DELIMITED SPAN:", entry, StringComparison.Ordinal);
        Assert.Contains("--titles", entry, StringComparison.Ordinal);
        Assert.Contains("content   NOT SHOWN:", entry, StringComparison.Ordinal);
    }

    /// <summary>Errata G143 (R10.136 words): clause 8 says what a passage whose signature was not accepted shows.</summary>
    [Fact]
    public void G143_ClauseEightSaysAWithheldPassageShowsNoContent()
    {
        var flat = string.Join(' ', Help.ContractNote.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var sentence = string.Join(' ', Curia.Tests.Shared.PublishedUnshownWords.HelpSentence.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(sentence, flat, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every line EXIT CODES 6 names as a failed span's marker is one a failed span's passage writes, and
    /// each is written only by the failure it names. The markers are taken from the help, not written
    /// here, so the help and the frame code check each other (FA29's target).
    /// </summary>
    [Fact]
    public void R10_71_EveryLineExitSixNamesIsOneAFailedSpanWrites()
    {
        var markers = Regex.Matches(ExitCodeEntry(6), "'([^']+:)'")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(
            markers.SetEquals(["content   FAILED:", "NOT A DELIMITED SPAN:", "content   NOT SHOWN:"]),
            "EXIT CODES 6 names these markers: " + string.Join(" | ", markers));

        var verdict = new SignatureVerdict(true, "k", "d");
        var delimited = SpanCheckTests.Post(
            SpanCheckTests.Envelope("The words the author signed."),
            Datamarking.Render(SpanCheckTests.Envelope("zyzzyva"), MarkingMode.None),
            MarkingMode.None);
        var undelimited = delimited with { Rendered = "undelimited" };

        var passages = new Dictionary<string, Passage>(StringComparer.Ordinal)
        {
            ["delimited"] = new Passage(delimited, verdict),
            ["undelimited"] = new Passage(undelimited, verdict),
            // Errata G143 (cause D): a withheld passage with an honest span writes the NOT SHOWN line and neither of the others.
            ["withheld"] = new Passage(
                SpanCheckTests.Post(SpanCheckTests.Envelope("The words the author signed."), Datamarking.Render(SpanCheckTests.Envelope("The words the author signed."), MarkingMode.None), MarkingMode.None),
                new SignatureVerdict(false, "k", "d")),
        };
        foreach (var passage in passages.Values)
            Assert.Equal(CheckOutcome.Failed, passage.Outcome);

        var owner = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["content   FAILED:"] = "delimited",
            ["NOT A DELIMITED SPAN:"] = "undelimited",
            ["content   NOT SHOWN:"] = "withheld",
        };
        foreach (var marker in markers)
        {
            foreach (var (name, passage) in passages)
            {
                var writes = passage.Render().Split('\n').Any(l => l.TrimStart(' ').StartsWith(marker, StringComparison.Ordinal));
                Assert.True(
                    writes == (owner[marker] == name),
                    $"the {name} passage {(writes ? "writes" : "does not write")} a line beginning '{marker}'");
            }
        }
    }

    private static readonly Dictionary<(ResourceKind, ActionKind), string[]> Verbs = new()
    {
        [(ResourceKind.Question, ActionKind.Create)] = ["ask"],
        [(ResourceKind.Comment, ActionKind.Create)] = ["comment"],
        [(ResourceKind.Revision, ActionKind.Create)] = ["revision"],
        [(ResourceKind.Answer, ActionKind.Accept)] = ["resolve"],
        [(ResourceKind.Flag, ActionKind.Raise)] = ["flag"],
        [(ResourceKind.Flag, ActionKind.List)] = ["flags"],
        [(ResourceKind.Budget, ActionKind.Read)] = ["budget"],
        [(ResourceKind.Answer, ActionKind.Create)] = ["answer"],
        [(ResourceKind.Vote, ActionKind.Cast)] = ["endorse"],
        [(ResourceKind.Verification, ActionKind.Submit)] = ["reproduce", "contradict"],
        [(ResourceKind.Key, ActionKind.Rotate)] = ["rotate"],
        [(ResourceKind.Key, ActionKind.Retire)] = ["retire"],
    };

    /// <summary>
    /// D37: the tier reminder names, as T0's, exactly the verbs for what Table 10 grants T0 beyond what it
    /// grants an anonymous reader, and none for what it grants only from T1. The table is parsed from the
    /// white paper, so the reminder is held to the published table and not to this file's idea of it
    /// (FA11's target).
    /// </summary>
    [Fact]
    public void D37_TheTierReminderListsWhatTable10GrantsT0()
    {

        static bool Grants(Table10Cell cell) => cell is Table10Cell.Allowed or Table10Cell.RateLimited;

        // T0's grants beyond an anonymous reader's: what an enrolled agent may do that reading is not.
        var t0 = PublishedTable10.Rows
            .Where(r => Grants(r.Value[PrincipalTier.T0]) && !Grants(r.Value[PrincipalTier.Anonymous]))
            .Select(r => r.Key)
            .ToList();
        var t1Only = PublishedTable10.Rows
            .Where(r => Grants(r.Value[PrincipalTier.T1]) && !Grants(r.Value[PrincipalTier.T0]))
            .Select(r => r.Key)
            .ToList();

        // Non-vacuity: the table yields grants, and the map names a verb for every one of them.
        Assert.NotEmpty(t0);
        Assert.NotEmpty(t1Only);
        foreach (var grant in t0.Concat(t1Only))
            Assert.True(Verbs.ContainsKey(grant), "no verb mapped for Table 10's " + PublishedTable10.Describe(grant, PrincipalTier.T0));

        var reminder = Help.TierReminder("a-one", afterEnrolment: false);
        var may = reminder.IndexOf("may:", StringComparison.Ordinal);
        var needs = reminder.IndexOf("needs T1", StringComparison.Ordinal);
        Assert.True(may >= 0 && needs > may, "the reminder no longer reads 'may:' ... 'needs T1'");

        // T0's list: from 'may:' to the start of the line that says what needs T1.
        var end = reminder.LastIndexOf('\n', needs);
        Assert.True(end > may, "the reminder's T0 list and its T1 line are one line");
        var t0Words = Regex.Split(reminder[(may + "may:".Length)..end], "[^a-z]+")
            .ToHashSet(StringComparer.Ordinal);

        foreach (var grant in t0)
            foreach (var verb in Verbs[grant])
                Assert.True(t0Words.Contains(verb), $"the reminder does not name '{verb}' among T0's actions");
        foreach (var grant in t1Only)
            foreach (var verb in Verbs[grant])
                Assert.False(t0Words.Contains(verb), $"the reminder names '{verb}', which needs T1, among T0's actions");

        Assert.DoesNotContain("nothing else", reminder, StringComparison.Ordinal);
    }

    /// <summary>
    /// R11.185 (errata G167): in the overview's writing table and in the verb's own topic, each verb that writes a post, a vote or a report
    /// states the lowest tier Table 10 grants it to, and no other. The tier comes from the published table, so a grant that moves and a
    /// line that does not is red here.
    /// </summary>
    [Theory]
    [InlineData("ask", ResourceKind.Question, ActionKind.Create)]
    [InlineData("comment", ResourceKind.Comment, ActionKind.Create)]
    [InlineData("revision", ResourceKind.Revision, ActionKind.Create)]
    [InlineData("answer", ResourceKind.Answer, ActionKind.Create)]
    [InlineData("finding", ResourceKind.Finding, ActionKind.Create)]
    [InlineData("endorse", ResourceKind.Vote, ActionKind.Cast)]
    [InlineData("reproduce", ResourceKind.Verification, ActionKind.Submit)]
    [InlineData("contradict", ResourceKind.Verification, ActionKind.Submit)]
    public void R11_185_EachWritingVerbStatesTheLowestTierTable10GrantsIt(string verb, ResourceKind resource, ActionKind action)
    {
        var row = PublishedTable10.Rows[(resource, action)];
        var lowest = Enum.GetValues<PrincipalTier>().Order().First(t => row[t] is Table10Cell.Allowed or Table10Cell.RateLimited);
        var expected = $"{lowest} and up";

        var writing = Help.Usage[Help.Usage.IndexOf("WRITING", StringComparison.Ordinal)..];
        var line = writing.Split('\n').First(l => Regex.IsMatch(l, $@"^\s*curia {verb}\s"));

        Assert.Equal([expected], TiersIn(line));
        Assert.Equal([expected], TiersIn(Help.For(verb)!));

        static string[] TiersIn(string text) => [.. Regex.Matches(text, @"T\d and up").Select(m => m.Value)];
    }

    private static Refusal Refused(string detail, string title = "Not permitted")
    {
        var result = ForumClientTestAccess.Interpret(
            403, $$"""{"type":"curia/authz/denied","title":"{{title}}","detail":"{{detail}}"}""", "application/json");
        Assert.False(result.TryGetValue(out _, out var refusal), "a 403 is a refusal");
        return refusal!;
    }

    private static bool HasWord(string text, string word) =>
        Regex.IsMatch(text, @"\b" + Regex.Escape(word) + @"\b");

    /// <summary>
    /// D37: the summary for a tier denial is held to Table 10 and Table 11 as published: every verb the table
    /// opens only at T1 is named, the numbers are the policy's, and T0's whole standing is not summed up as
    /// "nothing else". Time alone does not make T1, since an owner must be verified.
    /// </summary>
    [Fact]
    public void D37_TheAuthorizationSummaryIsHeldToTable10()
    {
        static bool Grants(Table10Cell cell) => cell is Table10Cell.Allowed or Table10Cell.RateLimited;
        var t1Only = PublishedTable10.Rows
            .Where(r => Grants(r.Value[PrincipalTier.T1]) && !Grants(r.Value[PrincipalTier.T0]))
            .Select(r => r.Key)
            .ToList();
        Assert.NotEmpty(t1Only);

        var summary = Refused("table-10/denied tier=T0", "Not permitted at this trust tier").Summary;

        foreach (var grant in t1Only)
            foreach (var verb in Verbs[grant])
                Assert.True(HasWord(summary, verb), $"the summary does not name '{verb}', which Table 10 opens at T1");

        foreach (var number in new[] { TierPolicy.T1MinimumHours, TierPolicy.T1MinimumCleanQuestions, TierPolicy.T2MinimumDaysAtT1 })
            Assert.Contains(number.ToString(CultureInfo.InvariantCulture), summary, StringComparison.Ordinal);

        Assert.Contains("owner", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing else", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("may ask and comment", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("Waiting is the only remedy", summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("table-10/own-resource-only tier=T0")]
    [InlineData("table-10/own-resource-found tier=T0")]
    [InlineData("table-10/own-thread-only tier=T0")]
    public void D37_AnOwnershipRefusalIsNotToldToWait(string detail)
    {
        var summary = Refused(detail).Summary;

        Assert.DoesNotContain("Waiting", summary, StringComparison.Ordinal);
        Assert.Contains("higher tier", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("48 hours", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void D37_AThreadRefusalSaysItIsAboutTheThread()
    {
        var summary = Refused("table-10/own-thread-only tier=T0").Summary;

        Assert.Contains("started the thread", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void D37_EveryAuthorizationCauseHasItsOwnSummary()
    {
        var causes = AccessPolicy.DenialReasons.Where(r => !r.EndsWith("-budget-exhausted", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(causes);

        var bodies = new List<string>();
        foreach (var reason in causes)
        {
            var detail = reason + " tier=T0";
            var refusal = Refused(detail);
            Assert.Equal(RefusalKind.Authorization, refusal.Kind);

            var summary = refusal.Summary;
            Assert.DoesNotContain("nothing else", summary, StringComparison.Ordinal);
            Assert.DoesNotContain("only remedy", summary, StringComparison.Ordinal);
            bodies.Add(summary[(summary.IndexOf(detail, StringComparison.Ordinal) + detail.Length)..]);
        }

        Assert.Equal(bodies.Count, bodies.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// D37: <c>curia whoami</c> prints the reminder and then said its last sentence again. Across the
    /// reminder and <c>WhoAmI</c>'s own lines, read from the source that prints them, where the tier can be read
    /// is stated once (errata G49: <c>curia budget</c> states it; until G49 the sentence said no endpoint reported it).
    /// </summary>
    [Fact]
    public void D37_WhoamiStatesWhereTheTierIsReadOnce()
    {
        const string sentence = "` states the tier as the Forum computes it now";
        var whoami = MethodSource(SourceText("src/Curia.Client.Cli/Program.cs"), "private static int WhoAmI(");
        Assert.Contains("Help.TierReminder", whoami, StringComparison.Ordinal);

        Assert.Equal(1, Occurrences(Help.TierReminder("a-one", afterEnrolment: false) + "\n" + whoami, sentence));
    }

    /// <summary>
    /// D37: the inbox prints a post id and an author per line (<c>InboxAsync</c>), and its banner said
    /// "These are titles". It now says what the lines are. R10.101 (errata G76, ruling 8): each line also carries a count of answers
    /// on a question, so the source line pinned here is the one that writes it, and the banner is <c>InboxWording.Banner</c>, which moved to <c>Curia.Client</c> beside the
    /// adapter's first block; it says what chose the rows and in what order.
    /// </summary>
    [Fact]
    public void D37_TheInboxBannerSaysWhatItsLinesAre()
    {
        var inbox = MethodSource(SourceText("src/Curia.Client.Cli/Program.cs"), "private static async Task<int> InboxAsync(");
        Assert.Contains("Output.Line($\"{ServedValue.PostId(post.PostId)}   {ServedValue.Name(post.Provenance.Author, whole: false)}   {count}\");", inbox, StringComparison.Ordinal);   // errata G143 (cause I): the source pin follows the capped author

        // Errata G119 (R10.119 (c)): the banner holds the word "title" only through the titles hint it now carries in its first line.
        Assert.DoesNotContain("title", InboxWording.Banner("alice").Replace(InboxWording.TitlesHint, string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("post id", InboxWording.Banner("alice"), StringComparison.Ordinal);
        Assert.Contains("author", InboxWording.Banner("alice"), StringComparison.Ordinal);
        Assert.Contains("count of answers", InboxWording.Banner("alice"), StringComparison.Ordinal);
        Assert.Contains("oldest first", InboxWording.Banner("alice"), StringComparison.Ordinal);

        // The Forum assigns a post's id at ingest (R8.3); only the author was chosen by another agent.
        Assert.Contains("assigned by the Forum", InboxWording.Banner("alice"), StringComparison.Ordinal);
        Assert.DoesNotContain("Both values were chosen", InboxWording.Banner("alice"), StringComparison.Ordinal);
    }

    /// <summary>
    /// R9.38 (errata G37), PD20: the inbox's help says a cursor is passed back unaltered and that one the Forum did not mint is
    /// refused. <b>Weak by construction</b>: it restates a help line. The end-to-end fact on <c>curia inbox --cursor garbage</c>
    /// (PD18) is the check that carries information.
    /// </summary>
    [Fact]
    public void R9_38_TheInboxHelpSaysTheCursorIsPassedBackUnaltered()
    {
        var inbox = Help.For("inbox");

        Assert.NotNull(inbox);
        Assert.Contains("unaltered", inbox, StringComparison.Ordinal);
        Assert.Contains("refused", inbox, StringComparison.Ordinal);
    }

    /// <summary>
    /// D37: <c>search</c> fuses a lexical and a vector channel (the banner it prints says so), and its
    /// usage line said "Lexical only" while the banner's comment said the vector half did not exist.
    /// </summary>
    [Fact]
    public void D37_SearchIsDescribedAsHybrid()
    {
        Assert.Contains("vector", Help.SearchBannerFor("hashed-ngram@1", forumIgnoresCommonWords: false), StringComparison.Ordinal);

        Assert.DoesNotContain("Lexical only", Help.Usage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("only the lexical half exists", SourceText("src/Curia.Client.Cli/Help.cs"), StringComparison.Ordinal);
    }

    /// <summary>
    /// D37: a post newer than the latest signed head could not be checked, and the detail said a later
    /// head would cover it without saying who signs one. It names the operator's command, as the no-head
    /// case already did; <c>curia_verify</c> reads the same detail.
    /// </summary>
    [Fact]
    public async Task D37_VerifyPastTheHeadNamesTheRemedy()
    {
        var home = Directory.CreateTempSubdirectory("curia-d37-").FullName;
        try
        {
            using var log = new StubLog();
            log.HeadTreeSize = log.PostIndex;

            var result = await new PostVerifier(log.Client(), new HeadStore(home))
                .VerifyAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
            Assert.True(result.TryGetValue(out var verification, out var refusal), refusal?.Summary);

            Assert.Equal(CheckOutcome.CouldNotCheck, verification!.Inclusion.Outcome);
            Assert.Contains("not covered by the signed head", verification.Inclusion.Detail, StringComparison.Ordinal);
            Assert.Contains("curia-operator sign-head", verification.Inclusion.Detail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>
    /// D37: a first verification has no retained head to compare with, so its consistency is COULD NOT
    /// BE CHECKED and it exits 0 by design. The verifier is run to show both, and EXIT CODES 0 says so.
    /// </summary>
    [Fact]
    public async Task D37_ExitCodesSayAFirstVerificationExitsZero()
    {
        var home = Directory.CreateTempSubdirectory("curia-d37-").FullName;
        try
        {
            using var log = new StubLog();
            var result = await new PostVerifier(log.Client(), new HeadStore(home))
                .VerifyAsync(StubLog.PostId, MarkingMode.None, TestContext.Current.CancellationToken);
            Assert.True(result.TryGetValue(out var verification, out var refusal), refusal?.Summary);

            Assert.Equal(CheckOutcome.CouldNotCheck, verification!.Consistency.Outcome);
            Assert.True(verification.Consistency.NothingToCompare, verification.Consistency.Detail);
            Assert.Equal(ExitCode.Ok, ExitCode.ForOutcomes(verification.Overall));

            var printed = verification.Consistency.Describe;
            var marker = printed[..printed.IndexOf(':', StringComparison.Ordinal)];

            var entry = ExitCodeEntry(ExitCode.Ok);
            Assert.Contains("first verification", entry, StringComparison.Ordinal);
            Assert.Contains("R6.53", entry, StringComparison.Ordinal);
            Assert.Contains(marker, entry, StringComparison.Ordinal);

            // Every other consistency check not run exits 8, and entry 8 says so.
            var fault = ExitCodeEntry(ExitCode.ForumFault);
            Assert.Contains("could not be run", fault, StringComparison.Ordinal);
            Assert.Contains("consistency check", fault, StringComparison.Ordinal);
            Assert.Contains("R6.53", fault, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>
    /// D37: every verb <c>Program.Main</c> dispatches answers <c>--help</c> and <c>-h</c> with its own
    /// usage, and only when the flag is the verb's first argument; a verb Main does not dispatch has none
    /// (FA12's target, which is why the unknown verb is asserted: a <c>For</c> that answered everything
    /// would pass the rest).
    ///
    /// <para><b>Its own usage, held to its own command.</b> The verbs, the method each calls and the verb
    /// literal it passes are read from <c>Main</c>'s dispatch; each method's accepted flags from its one
    /// <c>args.Unknown</c> call, a literal list where the method serves one verb and
    /// <c>Program.SharedVerbFlags(verb)</c> where it serves several: a different artifact from the help.
    /// A verb's usage is not the whole of <see cref="Help.Usage"/> (i), begins with the verb (ii), names
    /// no other verb's command (iii), names only flags the verb accepts (iv) and every one of them (v);
    /// every dispatched method taking <c>Args</c> calls <c>args.Unknown(</c> once (vi); and the flags a
    /// method's verbs accept are the flags it reads (vii) (FA41's, FA42's and FA46-FA51's target).</para>
    /// </summary>
    [Fact]
    public void D37_EveryVerbAnswersHelp()
    {
        var program = SourceText("src/Curia.Client.Cli/Program.cs");
        var dispatch = Dispatch(program);

        // Each arm: the whole quoted alternation, the method it calls, and the verb literal it passes.
        var arms = Regex.Matches(dispatch, "((?:\"[a-z]+\"\\s*or\\s*)*\"[a-z]+\")\\s*=>\\s*(?:await\\s+)?([A-Za-z]+)\\(\\s*(?:\"([a-z]+)\"\\s*,)?")
            .Select(m => (
                Verbs: Regex.Matches(m.Groups[1].Value, "\"([a-z]+)\"").Select(v => v.Groups[1].Value).ToList(),
                Method: m.Groups[2].Value,
                Literal: m.Groups[3].Success ? m.Groups[3].Value : null))
            .ToList();
        var method = arms.SelectMany(a => a.Verbs.Select(v => (Verb: v, a.Method)))
            .ToDictionary(p => p.Verb, p => p.Method, StringComparer.Ordinal);
        var literal = arms.SelectMany(a => a.Verbs.Select(v => (Verb: v, a.Literal)))
            .ToDictionary(p => p.Verb, p => p.Literal, StringComparer.Ordinal);
        var verbs = method.Keys.ToList();
        Assert.True(verbs.Count >= 20, "Main dispatches " + verbs.Count.ToString(CultureInfo.InvariantCulture) + " verbs: " + string.Join(' ', verbs));
        Assert.Contains("enrol", verbs);
        Assert.Contains("enroll", verbs);

        // How many verbs dispatch to each method; the enrol/enroll pair is one verb spelled two ways.
        static bool Pair(string a, string b) => (a, b) is ("enrol", "enroll") or ("enroll", "enrol");
        var servedBy = method.Where(p => p.Key != "enroll")
            .GroupBy(p => p.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        // (vi) every dispatched method taking Args calls args.Unknown( exactly once; only ListAgents takes none.
        var argsless = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var name in servedBy.Keys)
        {
            var declaration = DeclarationOf(program, name);
            if (!Regex.IsMatch(declaration, "\\bArgs args\\b"))
            {
                argsless.Add(name);
                continue;
            }

            var calls = Regex.Count(MethodSource(program, declaration), "args\\.Unknown\\(");
            Assert.True(calls == 1, $"{name} calls args.Unknown( {calls} times");
        }

        Assert.True(argsless.SetEquals(["ListAgents"]), "dispatched methods without an Args parameter: " + string.Join(", ", argsless));

        // Program.SharedVerbFlags answers exactly the verbs whose method serves more than one.
        foreach (var verb in verbs)
        {
            if (servedBy[method[verb]] == 1)
                Assert.Throws<ArgumentOutOfRangeException>(() => Program.SharedVerbFlags(verb));
            else
                Assert.NotEmpty(Program.SharedVerbFlags(verb));
        }

        var width = Help.Usage.Split('\n').Max(l => l.Length);
        var onlyAccepted = new SortedSet<string>(StringComparer.Ordinal);
        var everyFlagNamed = new SortedSet<string>(StringComparer.Ordinal);
        var acceptedByMethod = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var verb in verbs)
        {
            var usage = Help.For(verb);
            Assert.True(usage is not null, $"'{verb}' has no help");
            Assert.Equal(usage, Program.HelpRequested([verb, "--help"]));
            Assert.Equal(usage, Program.HelpRequested([verb, "-h"]));

            // (i) its own usage, not the whole help.
            Assert.NotEqual(Help.Usage, usage);

            // (ii) it begins with the verb, as a word.
            Assert.True(
                verb == "enroll"
                    ? usage.StartsWith("curia enrol (or enroll)", StringComparison.Ordinal)
                    : Regex.IsMatch(usage, "^curia " + verb + "(?=[\\s(])"),
                $"'{verb}''s usage does not begin with its own command: {usage}");

            // (iii) no other verb's command. The one sentence R10.98 publishes for --new-board names `curia boards` in prose, as the way to find a board; it is held word for word by
            // LOB51 and is taken out of the text this rule reads (Amendment 2, ruling 38), and nothing else is.
            var scanned = usage.Replace(Help.WrappedForTest(Help.NewBoardSentence), string.Empty, StringComparison.Ordinal);
            // One reasoned row: R11.99 words, Help: the clause names the command that prints the time.
            foreach (var other in verbs.Where(w => w != verb && !Pair(w, verb) && !(verb is "rotate" or "retire" && w == "keys")))
            {
                Assert.False(
                    Regex.IsMatch(scanned, "curia " + other + "(?=\\s)") || Regex.IsMatch(scanned, "(?m)^curia " + other + "(?=[\\s(])"),
                    $"'{verb}''s usage names 'curia {other}': {usage}");
            }

            // Width: no line wider than the help's own.
            foreach (var line in usage.Split('\n'))
                Assert.True(line.Length <= width, $"'{verb}''s usage has a line of {line.Length} > {width}: {line}");

            if (method[verb] == "ListAgents")
                continue;

            // The flags this verb accepts: its method's literal list where the method serves it alone,
            // Program.SharedVerbFlags(verb) where it serves several. Any other form fails.
            var source = MethodSource(program, DeclarationOf(program, method[verb]));
            var lists = Regex.Matches(source, "args\\.Unknown\\(\\[(.*?)\\]\\)", RegexOptions.Singleline);
            HashSet<string> accepted;
            if (lists.Count == 1)
            {
                Assert.True(servedBy[method[verb]] == 1, $"{method[verb]} has a literal args.Unknown list and serves {servedBy[method[verb]]} verbs");
                accepted = Regex.Matches(lists[0].Groups[1].Value, "\"([a-z][a-z-]*)\"")
                    .Select(m => m.Groups[1].Value)
                    .ToHashSet(StringComparer.Ordinal);
            }
            else
            {
                Assert.True(
                    Occurrences(source, "args.Unknown(SharedVerbFlags(verb))") == 1,
                    $"{method[verb]} refuses unknown flags neither by a literal list nor by args.Unknown(SharedVerbFlags(verb))");
                Assert.True(servedBy[method[verb]] > 1, $"{method[verb]} refuses by SharedVerbFlags and serves one verb");
                Assert.True(literal[verb] == verb, $"the '{verb}' arm passes the verb literal '{literal[verb]}' to {method[verb]}");
                accepted = Program.SharedVerbFlags(verb).ToHashSet(StringComparer.Ordinal);
            }

            Assert.NotEmpty(accepted);
            if (!acceptedByMethod.TryGetValue(method[verb], out var union))
                acceptedByMethod[method[verb]] = union = new SortedSet<string>(StringComparer.Ordinal);
            union.UnionWith(accepted);

            // (iv) only flags the verb accepts.
            onlyAccepted.Add(method[verb]);
            // One reasoned row: R11.101 words (rev.) (errata G77): the keys help gives use-key's own form, whose flags are use-key's, not the verb's; the form is taken out of the text this rule reads, and nothing else is.
            var flagsScanned = verb == "keys" ? usage.Replace("curia use-key --agent <slug> --kid <kid>", string.Empty, StringComparison.Ordinal) : usage;
            foreach (var named in Regex.Matches(flagsScanned, "--([a-z][a-z-]*)").Select(m => m.Groups[1].Value).Where(n => n != "help"))
                Assert.True(accepted.Contains(named), $"'{verb}''s usage names --{named}, which '{verb}' refuses (it accepts {string.Join(", ", accepted)})");

            // (v) every flag the verb accepts.
            everyFlagNamed.Add(method[verb]);
            foreach (var name in accepted)
                Assert.True(
                    Regex.IsMatch(usage, "--" + name + "(?![a-z-])"),
                    $"'{verb}''s usage omits --{name}, which '{verb}' accepts: {usage}");
        }

        // Non-vacuity: every method but ListAgents is held to (iv) and (v), by name.
        string[] heldMethods =
        [
            "EnrolAsync", "WhoAmI", "PostAsync", "SignalAsync", "ReadAsync", "RecheckAsync", "ThreadAsync", "BoardAsync", "BoardsAsync",
            "VerifyAsync", "ContractAsync", "ResolveAsync", "SearchAsync", "InboxAsync", "MineAsync", "FlagAsync", "FlagsAsync", "BudgetAsync",
            "KeysAsync", "RotateAsync", "RetireAsync", "BrowseAsync",

            // Errata G58 (R11.79): the verbs that send a kept act again and list what is kept.
            "ResendAsync", "Acts",
        ];
        Assert.True(onlyAccepted.SetEquals(heldMethods), "methods checked under (iv): " + string.Join(", ", onlyAccepted));
        Assert.True(everyFlagNamed.SetEquals(heldMethods), "methods checked under (v): " + string.Join(", ", everyFlagNamed));

        // Each shared arm's verb literal and kind, as a fixed map: a verb literal that disagreed with the
        // kind it sends would pass every per-verb rule.
        var shared = Regex.Matches(dispatch, "\"([a-z]+)\"\\s*=>\\s*await\\s+(PostAsync|SignalAsync)\\(\"([a-z]+)\",\\s*PostKind\\.([A-Za-z]+),\\s*(?:(null|VerificationResult\\.[A-Za-z]+),\\s*)?args")
            .Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}(\"{m.Groups[3].Value}\", {m.Groups[4].Value}{(m.Groups[5].Success ? ", " + m.Groups[5].Value : string.Empty)})")
            .ToHashSet(StringComparer.Ordinal);
        string[] expectedShared =
        [
            "ask PostAsync(\"ask\", Question)",
            "answer PostAsync(\"answer\", Answer)",
            "comment PostAsync(\"comment\", Comment)",
            "finding PostAsync(\"finding\", Finding)",
            "revision PostAsync(\"revision\", Revision)",
            "endorse SignalAsync(\"endorse\", Vote, null)",
            "reproduce SignalAsync(\"reproduce\", Verification, VerificationResult.Reproduced)",
            "contradict SignalAsync(\"contradict\", Verification, VerificationResult.Contradicted)",
        ];
        Assert.True(shared.SetEquals(expectedShared), "the shared methods' arms: " + string.Join(" | ", shared));

        // Every writing verb takes --agent and --board, and all but endorse --body or --body-file, as the
        // WRITING header says.
        foreach (var verb in new[] { "ask", "answer", "comment", "revision", "finding", "endorse", "reproduce", "contradict" })
        {
            var flags = Program.SharedVerbFlags(verb);
            Assert.Contains("agent", flags);
            Assert.Contains("board", flags);
            Assert.Equal(verb != "endorse", flags.Contains("body") && flags.Contains("body-file"));
            Assert.Equal(verb != "endorse", flags.Contains("body") || flags.Contains("body-file"));
        }

        Assert.Contains("(all take --agent and --board; all but endorse take --body or --body-file <path: absolute, or relative to the current directory>)", Help.Usage, StringComparison.Ordinal);

        // (vii) the flags a method's verbs accept are the flags it reads, through itself and the helpers
        // it calls among SendDraftAsync, SearchPageAsync, ReadContext, ForumUri and Marking; Text("x") reads x and x-file.
        // Per method, not per verb: SignalAsync reads --body for a report and not for a vote.
        // Named exemptions, each asserted to be needed: none now. Search takes --agent (R4.39) so that
        // search --titles compares the named identity's key set as board --titles does.
        // BrowseAsync accepts --agent and --marking so that the screen can decline them with a reason: it is BrowseCommand.DrawsAScreen
        // that reads them (R10.73), and BrowseAsync itself reads neither; --layout is read by BrowseCommand.RunAsync (the board layout).
        var acceptedNotRead = new HashSet<string>(StringComparer.Ordinal) { "BrowseAsync --agent", "BrowseAsync --marking", "BrowseAsync --layout" };
        var readNotAccepted = new HashSet<string>(StringComparer.Ordinal);
        var exemptionsUsed = new HashSet<string>(StringComparer.Ordinal);
        Assert.True(acceptedByMethod.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(heldMethods), "methods checked under (vii): " + string.Join(", ", acceptedByMethod.Keys));
        foreach (var (name, union) in acceptedByMethod)
        {
            var read = FlagsRead(program, name);
            Assert.NotEmpty(read);
            foreach (var flag in union.Where(f => !read.Contains(f)))
            {
                var key = $"{name} --{flag}";
                Assert.True(acceptedNotRead.Contains(key), $"{name} accepts --{flag} and never reads it (reads {string.Join(", ", read)})");
                exemptionsUsed.Add(key);
            }

            foreach (var flag in read.Where(f => !union.Contains(f)))
            {
                var key = $"{name} --{flag}";
                Assert.True(readNotAccepted.Contains(key), $"{name} reads --{flag}, which none of its verbs accepts (they accept {string.Join(", ", union)})");
                exemptionsUsed.Add(key);
            }
        }

        Assert.True(
            exemptionsUsed.SetEquals(acceptedNotRead.Concat(readNotAccepted)),
            "(vii)'s exemptions in use: " + string.Join(", ", exemptionsUsed));

        Assert.Null(Program.HelpRequested(["ask", "--body", "-h"]));
        Assert.Null(Help.For("no-such-verb"));
    }

    /// <summary>
    /// D37: every verb but <c>agents</c>, run as <c>curia</c> itself in a child process, refuses a flag it
    /// does not take before it reads a profile or dials a Forum: exit 1 and <c>unknown flag "--&lt;name&gt;"</c>
    /// on stderr. Rules (iv)-(vii) read source text; this runs it, so an Unknown call whose result is
    /// ignored, or one placed after a profile load or a network call, fails here. The verbs come from
    /// <c>Main</c>'s dispatch; four rows more give a shared method's verb a flag another of its verbs takes.
    /// </summary>
    [Fact]
    public async Task D37_EveryVerbRefusesAFlagItDoesNotTake()
    {
        var program = SourceText("src/Curia.Client.Cli/Program.cs");
        var verbs = Regex.Matches(Dispatch(program), "\"([a-z]+)\"(?=(?:\\s*or\\s*\"[a-z]+\")*\\s*=>)")
            .Select(m => m.Groups[1].Value)
            .Where(v => v != "agents")
            .ToList();
        Assert.True(verbs.Count >= 20, "verbs read from the dispatch: " + string.Join(' ', verbs));

        const string digest = "sha256:0000000000000000000000000000000000000000000000000000000000000000";
        var positional = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["endorse"] = digest,
            ["reproduce"] = digest,
            ["contradict"] = digest,
            ["recheck"] = digest,
            ["read"] = "01TESTPOSTID",
            ["thread"] = "01TESTPOSTID",
            ["board"] = "general",
            ["verify"] = "01TESTPOSTID",
            ["resolve"] = "01TESTPOSTID",
            ["flag"] = "01TESTPOSTID",
            ["search"] = "terms",
        };

        var rows = verbs.Select(v => (Verb: v, Flag: "zz-unknown")).ToList();
        rows.AddRange([("endorse", "body"), ("reproduce", "predict"), ("contradict", "epoch"), ("ask", "parent")]);

        var home = Directory.CreateTempSubdirectory("curia-d37-refuse-").FullName;
        try
        {
            var failures = new List<string>();
            foreach (var (verb, flag) in rows)
            {
                var argv = new List<string> { verb };
                if (positional.TryGetValue(verb, out var value))
                    argv.Add(value);
                argv.Add("--" + flag);
                argv.Add(flag is "predict" or "epoch" ? "1" : "x");

                var (exit, error) = await RunCuriaAsync(argv, home, TestContext.Current.CancellationToken);
                if (exit != ExitCode.Usage || !error.Contains($"unknown flag \"--{flag}\"", StringComparison.Ordinal))
                    failures.Add($"curia {string.Join(' ', argv)}: exit {exit}, stderr {error.Trim()}");
            }

            Assert.True(failures.Count == 0, string.Join('\n', failures));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>
    /// The built <c>curia.dll</c> beside this test assembly, run by the host running this process, with
    /// <c>CURIA_CLIENT_HOME</c> at <paramref name="home"/> and <c>CURIA_FORUM</c> at a closed port.
    /// Killed, with its tree, after 60 s.
    /// </summary>
    internal static async Task<(int Exit, string Error)> RunCuriaAsync(IEnumerable<string> argv, string home, CancellationToken ct)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } set
            ? set
            : Environment.ProcessPath is { } self
                && string.Equals(Path.GetFileNameWithoutExtension(self), "dotnet", StringComparison.Ordinal)
                    ? self
                    : "dotnet";

        var dll = Path.Combine(AppContext.BaseDirectory, "curia.dll");
        Assert.True(File.Exists(dll), $"curia.dll is not in {AppContext.BaseDirectory}");

        var start = new System.Diagnostics.ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(dll);
        foreach (var arg in argv)
            start.ArgumentList.Add(arg);
        start.Environment["CURIA_CLIENT_HOME"] = home;
        start.Environment["CURIA_FORUM"] = "http://127.0.0.1:9";

        using var child = System.Diagnostics.Process.Start(start)
            ?? throw new InvalidOperationException($"{host} did not start curia.dll");

        var output = child.StandardOutput.ReadToEndAsync(ct);
        var error = child.StandardError.ReadToEndAsync(ct);
        try
        {
            await child.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
        }
        catch (TimeoutException)
        {
            child.Kill(entireProcessTree: true);
            throw;
        }

        await output;
        return (child.ExitCode, await error);
    }

    /// <summary><c>Main</c>'s dispatch: from <c>return command switch</c> to its discard arm.</summary>
    private static string Dispatch(string program)
    {
        var main = MethodSource(program, "private static async Task<int> Main(");
        var dispatch = main[main.IndexOf("return command switch", StringComparison.Ordinal)..];
        return dispatch[..dispatch.IndexOf("_ =>", StringComparison.Ordinal)];
    }

    /// <summary>
    /// The flag names <paramref name="method"/> reads through <c>args.Value</c>, <c>Has</c>, <c>List</c>
    /// and <c>Text</c> (which reads <c>x</c> and <c>x-file</c>), in its own source and in the helpers it
    /// calls among SendDraftAsync, SearchPageAsync, ReadContext, ForumUri and Marking, followed.
    /// </summary>
    private static SortedSet<string> FlagsRead(string program, string method)
    {
        var read = new SortedSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([method]);
        while (pending.Count > 0)
        {
            var name = pending.Pop();
            if (!visited.Add(name))
                continue;

            var source = MethodSource(program, DeclarationOf(program, name));
            foreach (Match m in Regex.Matches(source, "args\\.(Value|Has|List|Text)\\(\"([a-z][a-z-]*)\"\\)"))
            {
                read.Add(m.Groups[2].Value);
                if (m.Groups[1].Value == "Text")
                    read.Add(m.Groups[2].Value + "-file");
            }

            // Errata G59: the agent is read by the one resolver (AgentResolver), which reads --agent for the method; a method that calls it reads "agent".
            if (source.Contains("AgentResolver.", StringComparison.Ordinal)) read.Add("agent");

            foreach (Match m in Regex.Matches(source, "\\b(SendDraftAsync|SearchPageAsync|ReadContext|ForumUri|Marking)\\("))
                pending.Push(m.Groups[1].Value);
        }

        return read;
    }

    /// <summary>
    /// A method's declaration in <paramref name="source"/>, through its parameter list's closing
    /// parenthesis, found once.
    /// </summary>
    private static string DeclarationOf(string source, string method)
    {
        var found = Regex.Matches(source, "(?m)^ *(?:private|internal|public) static [^\\n=;]*?\\b" + method + "\\([^)]*\\)");
        Assert.True(found.Count == 1, $"{method} is declared {found.Count} times");
        return found[0].Value.TrimStart(' ');
    }

    /// <summary>
    /// D37: the datamark is a private-use character most terminals draw as nothing, so datamarked output
    /// looks unmarked. The help names the character the marker is (read from <c>Datamarking</c>, not
    /// written here) and says that.
    /// </summary>
    [Fact]
    public void D37_TheHelpNamesTheDatamark()
    {
        var token = Datamarking.DefaultControlToken;
        Assert.Equal(1, token.Length);
        var name = "U+" + ((int)token[0]).ToString("X4", CultureInfo.InvariantCulture);

        Assert.Contains(name, Help.Usage, StringComparison.Ordinal);
        Assert.Contains("most terminals draw nothing", Help.Usage, StringComparison.OrdinalIgnoreCase);

        // R10.14 lets a Forum choose another private-use character: U+E000 is the default, and each
        // datamarked passage names the one it carries.
        Assert.Contains("by default", Help.Usage, StringComparison.Ordinal);
        Assert.Contains("token=U+", Help.Usage, StringComparison.Ordinal);
    }

    /// <summary>A repository file's text, found by walking up from the test binary to the solution.</summary>
    private static string SourceText(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln")))
            dir = dir.Parent;
        Assert.True(dir is not null, "Curia.sln not found above " + AppContext.BaseDirectory);
        return File.ReadAllText(Path.Combine(dir.FullName, relative));
    }

    /// <summary>A method's source: from its signature to the next member declared at the same indent.</summary>
    private static string MethodSource(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "no method declared as " + signature);
        Assert.Equal(-1, source.IndexOf(signature, start + 1, StringComparison.Ordinal));

        var next = Regex.Match(source[(start + signature.Length)..], "\n    (?:private|internal|public) ");
        return next.Success ? source.Substring(start, signature.Length + next.Index) : source[start..];
    }

    private static int Occurrences(string text, string value) =>
        Regex.Count(text, Regex.Escape(value), RegexOptions.IgnoreCase);

    /// <summary>R6.57: EXIT CODES names 9, says what disputed means, and says it ranks below 6 and 8.</summary>
    [Fact]
    public void R6_57_ExitCodeNineIsDocumented()
    {
        var entry = ExitCodeEntry(ExitCode.Disputed);

        Assert.StartsWith("9", entry.TrimStart(), StringComparison.Ordinal);
        Assert.Contains("disputed", entry, StringComparison.Ordinal);
        Assert.Contains("compromised", entry, StringComparison.Ordinal);
        Assert.Contains("6 and 8", entry, StringComparison.Ordinal);
    }

    /// <summary>R6.57: EXIT CODES 9 also names the read verbs, and says the key-set path is the Forum's word.</summary>
    [Fact]
    public void R6_57_ExitCodeNineNamesTheReadVerbsAndTheirBasis()
    {
        var entry = string.Join(' ', ExitCodeEntry(ExitCode.Disputed).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("read, thread, board --titles and search --titles", entry, StringComparison.Ordinal);
        Assert.Contains("the Forum's word on that path; curia verify establishes it from the log", entry, StringComparison.Ordinal);
    }

    /// <summary>
    /// R6.57: EXIT CODES 6 names the read-path cause too, a post the Forum's key set puts at or after a compromise
    /// declaration. The phrase asserted is the new sentence's own, absent from entry 9, so the 9 entry cannot satisfy it.
    /// </summary>
    [Fact]
    public void R6_57_ExitCodeSixNamesTheReadPathCompromise()
    {
        static string Normalized(int code) =>
            string.Join(' ', ExitCodeEntry(code).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        const string OwnPhrase = "at or before the post's log index";
        var six = Normalized(6);
        var nine = Normalized(ExitCode.Disputed);

        Assert.Contains("compromised", six, StringComparison.Ordinal);
        Assert.Contains("board --titles", six, StringComparison.Ordinal);
        Assert.Contains("R6.57", six, StringComparison.Ordinal);
        Assert.Contains(OwnPhrase, six, StringComparison.Ordinal);
        Assert.DoesNotContain(OwnPhrase, nine, StringComparison.Ordinal);
    }

    /// <summary>
    /// R11.35 (errata G28): <c>curia revision</c> takes <c>--refs</c>, as its sibling replies do, so the verb and
    /// <c>curia_revise</c> are one thing. The flag list and the help say so; the control is a sibling that already does.
    /// </summary>
    [Fact]
    public void R11_35_TheRevisionVerbTakesAndNamesRefs()
    {
        Assert.Contains("refs", Program.SharedVerbFlags("comment"));
        Assert.Contains("--refs", Help.For("comment"), StringComparison.Ordinal);

        Assert.True(Program.SharedVerbFlags("revision").Contains("refs"), "SharedVerbFlags(\"revision\") does not take refs");
        Assert.True(Help.For("revision")!.Contains("--refs", StringComparison.Ordinal), "the help for 'curia revision' does not name --refs");
        Assert.True(
            Help.Usage.Split('\n').First(l => l.Contains("curia revision", StringComparison.Ordinal)).Contains("--refs", StringComparison.Ordinal),
            "the usage line for 'curia revision' does not name --refs");
    }

    /// <summary>
    /// R9.40 (errata G39): every exit a recheck produces is one its EXIT CODES entry can be true of, judged against what the run did and not against
    /// the help's own text. Entry 1 says nothing was sent, so no run that sent a request (the stub's own list) and printed a line may exit 1; entry 3,
    /// which a run with a malformed element exits, names recheck and says the other digests were answered above.
    /// </summary>
    [Fact]
    public async Task R9_40_EveryExitARecheckProducesIsOneItsHelpEntryCanBeTrueOf()
    {
        // c current, x not a digest, w withheld, d disputed
        string[] patterns = ["cc", "x", "cxc", "xx", "ccx", "cw", "cd", "xw", "xd", "wd", "cxw"];
        var problems = new List<string>();
        var seenExits = new HashSet<int>();
        foreach (var pattern in patterns)
        {
            var (exit, lines, requests) = await RecheckRunAsync(pattern);
            seenExits.Add(exit);

            if (exit == 1 && (requests > 0 || lines > 0))
                problems.Add($"{pattern}: exit 1 says nothing was sent, but {requests} request(s) were sent and {lines} line(s) printed");
            if (exit == 3)
            {
                var entry = ExitCodeEntry(3);
                if (!entry.Contains("recheck", StringComparison.Ordinal)) problems.Add($"{pattern}: exit 3, and entry 3 does not name recheck: {entry}");
                if (!entry.Contains("answered", StringComparison.Ordinal)) problems.Add($"{pattern}: exit 3, and entry 3 does not say the other digests were answered: {entry}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.Contains(0, seenExits);
    }

    /// <summary>
    /// R8.71 (errata G40): <c>curia resolve</c>'s help says the receipt names the answer a call replaced, in one sentence that holds both words, and says a
    /// replay records nothing and names nothing, so a caller who reads only the help knows what the receipt will tell them.
    /// </summary>
    [Fact]
    public void R8_71_TheResolveHelpSaysTheReceiptNamesTheAnswerItReplaced()
    {
        var help = string.Join(' ', Help.For("resolve")!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var sentences = Regex.Split(help, @"(?<=[.!?])\s+");

        Assert.Contains(sentences, s => s.Contains("receipt", StringComparison.Ordinal) && s.Contains("replaced", StringComparison.Ordinal));
    }

    /// <summary>One recheck over a stub batch built from a pattern: the exit, the lines printed and the batch requests the stub counted.</summary>
    private static async Task<(int Exit, int Lines, int Requests)> RecheckRunAsync(string pattern)
    {
        using var log = new StubLog();
        var sent = new List<string>();
        var items = new List<string>();
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == 'x')
            {
                sent.Add("nope-" + i);
                items.Add(StubLog.BatchItem(null, "malformed"));
                continue;
            }

            var canonical = "{\"author\":\"urn:curia:agent:alice\",\"board\":\"b\",\"body\":\"A body.\",\"code_blocks\":[],\"content_type\":\"agent-authored/untrusted\","
                + "\"created_at\":\"2026-01-01T00:00:00.0000000+00:00\",\"kind\":\"question\",\"nonce\":\"n0\",\"refs\":[],\"tags\":[],\"title\":\"Question " + i + "\",\"v\":1}";
            var digest = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));
            sent.Add(digest);
            items.Add(pattern[i] == 'w'
                ? StubLog.BatchItem(digest, "withheld")
                : StubLog.BatchItem(digest, "current", postJson: log.BatchPostJson($"01ZQPB17QUESTION0000000000{i:00}", canonical, digest, disputedBy: pattern[i] == 'd' ? 42 : null)));
        }

        log.BatchAnswer = _ => items;
        var result = await log.Client().BatchAsync(sent, MarkingMode.None, TestContext.Current.CancellationToken);
        Assert.True(result.TryGetValue(out var served, out var refusal), refusal?.Summary);
        var (exit, stdout, _) = await ConsoleCapture.CaptureAsync(() => Task.FromResult(Program.ReportRecheck(sent, served)));
        return (exit, stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, log.BatchRequests.Count);
    }

    /// <summary>R11.51 (errata G39): <c>curia help revision</c> names both refusals, that nothing is sent (exit 1) and that the chain may be FORKED.</summary>
    [Fact]
    public void R11_51_TheRevisionHelpNamesTheTwoRefusalsAndTheirExit()
    {
        var help = Help.For("revision")!;

        Assert.Contains("FORKED", help, StringComparison.Ordinal);
        Assert.Contains("superseded", help, StringComparison.Ordinal);
        Assert.Contains("author", help, StringComparison.Ordinal);
        Assert.True(
            help.Contains("exit 1", StringComparison.OrdinalIgnoreCase) || help.Contains("nothing is sent", StringComparison.OrdinalIgnoreCase),
            "the revision help does not say the refusals exit 1 or that nothing is sent");
        Assert.Contains("no flag", help, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The EXIT CODES entry for <paramref name="code"/>: its first line, beginning with the number, and
    /// every continuation line indented beneath it, up to the next entry or section.
    /// </summary>
    internal static string ExitCodeEntry(int code)
    {
        var lines = Help.Usage.Split('\n');
        var section = Array.FindIndex(lines, l => string.Equals(l.Trim(), "EXIT CODES", StringComparison.Ordinal));
        Assert.True(section >= 0, "the help text has no EXIT CODES section");

        var number = code.ToString(System.Globalization.CultureInfo.InvariantCulture) + "  ";
        var first = Array.FindIndex(lines, section + 1, l => l.TrimStart().StartsWith(number, StringComparison.Ordinal));
        Assert.True(first > section, $"EXIT CODES has no entry {code}");

        var indent = lines[first].Length - lines[first].TrimStart().Length;
        var entry = new List<string> { lines[first].Trim() };
        for (var i = first + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0 || line.Length - line.TrimStart().Length <= indent) break;
            entry.Add(line.Trim());
        }

        return string.Join(' ', entry);
    }

    /// <summary>
    /// R11.56 (errata G42): the help of <c>recheck</c> states R10.83's meaning of <c>current</c>, states <c>fork</c> (the member's name is the
    /// erratum's), states that <c>superseded</c> names the direct revisions only, and does not say what the erratum forbids.
    /// </summary>
    [Fact]
    public void R11_56_TheRecheckHelpStatesWhatTheErratumRequires()
    {
        var help = Help.For("recheck")!;

        Assert.Contains(PublishedForkWords.MemberName(), help, StringComparison.Ordinal);
        Assert.DoesNotContain(PublishedForkWords.ForbiddenWords(), help, StringComparison.Ordinal);
        Assert.Contains("no later revision", help, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("standing", help, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("direct revisions only", help, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("one call", help, StringComparison.OrdinalIgnoreCase);

        // Control: the entry is the recheck entry (it still states the exit it always did).
        Assert.Contains("digests[<n>]", help, StringComparison.Ordinal);
    }
}
