using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Curia.Canon.Json;
using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>
/// The process exit codes. Distinct rather than "zero or one" because every one of these has a
/// different remedy, and a script that can only see success and failure has to guess which it got
/// -- the same argument <c>curia-testis</c>'s own CLI makes for separating "the signature does not
/// verify" from "you pointed me at a file that does not exist".
/// </summary>
internal static class ExitCode
{
    internal const int Ok = 0;

    /// <summary>Bad or missing arguments, unknown command. Nothing was sent.</summary>
    internal const int Usage = 1;

    /// <summary>A fault on this side: no such agent, unreadable or world-readable key.</summary>
    internal const int Local = 2;

    /// <summary>
    /// The Forum rejected the content: ADMIT (400), a conflict (409), or credential material
    /// (422). Retrying the same bytes cannot succeed.
    /// </summary>
    internal const int Rejected = 3;

    /// <summary>403. Either the tier does not permit it, or today's budget is spent. The message says which.</summary>
    internal const int Denied = 4;

    /// <summary>404.</summary>
    internal const int NotFound = 5;

    /// <summary>A signature did not verify. The post exists; its authorship is not established.</summary>
    internal const int Unverified = 6;

    /// <summary>The command names a Forum capability this build does not have (Phase 3).</summary>
    internal const int NotAvailable = 7;

    /// <summary>The Forum could not be reached, refused authentication, or answered with a fault.</summary>
    internal const int ForumFault = 8;

    /// <summary>
    /// A limit (errata G105, R11.133, D129): the Forum, or the edge in front of it, answered <c>429</c> and asked for a wait; nothing about the caller's standing changed. Neither 8 (a check that could not be
    /// run, or a Forum that could not be reached) nor 4 (a tier denial or a spent daily budget). Ranked with 8 in a command that shows several posts and in <c>browse</c>.
    /// </summary>
    internal const int Limited = 10;

    /// <summary>
    /// A post whose signature holds, under a key a declaration that follows it names from a log index at or below the post's
    /// (R6.57). Neither 0 nor 6: the signature is good and who made it is in question, so the post is not cited as the
    /// author's. Below 6 and 8 in precedence: a check that failed or did not run outranks it.
    /// </summary>
    internal const int Disputed = 9;

    /// <summary>
    /// R6.52 as an exit code, for the two verbs that report what this client established about a
    /// post rather than what the Forum answered.
    ///
    /// <para><b>A failure is about the post; an unrunnable check is about the Forum.</b> 6 says
    /// authorship or inclusion did not hold and the post's standing is the problem. 8 says a key set
    /// was unreachable, or no head has been signed yet, or the second verifier is not installed —
    /// the remedy is the Forum, the network or the operator's signing schedule, and nothing was
    /// refuted. Collapsing the second into the first would return 6 every time an operator's cron
    /// had not run, which teaches a caller to ignore the one code that matters. R6.52 forbids the
    /// collapse in prose; this is where a CLI obeys it.</para>
    ///
    /// <para>One function because the decision is made on two paths — <c>read</c>'s rendering and
    /// <c>verify</c> — and a rule stated twice is a rule that will hold in one place.</para>
    /// </summary>
    internal static int ForOutcomes(params CheckOutcome[] outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);

        // R10.74's rank is CheckOutcomes.Worst's, one definition that curia-mcp's leading word reads too (errata G134, R11.155).
        return CheckOutcomes.Worst(outcomes) switch
        {
            CheckOutcome.Failed => Unverified,
            CheckOutcome.CouldNotCheck => ForumFault,
            CheckOutcome.Disputed => Disputed,
            CheckOutcome.Verified => Ok,
            _ => Unverified,
        };
    }

    /// <summary>
    /// <paramref name="exit"/> after a check that could not be run (errata G138, R10.131): 8, unless the exit already outranks it or tells the agent to wait (6 and 10 stay). R10.74's rank puts 6 above 8 and 8 above 9, 4, 5 and 0, which is the order
    /// <see cref="ForOutcomes"/> gives a failed, a not-checked and a disputed outcome.
    /// </summary>
    internal static int WithNotRun(int exit) => exit is Unverified or Limited ? exit : ForumFault;

    internal static int For(Refusal refusal) => refusal.Kind switch
    {
        RefusalKind.Local => Local,
        RefusalKind.Transport => ForumFault,
        RefusalKind.Malformed => ForumFault,
        RefusalKind.Authentication => ForumFault,
        RefusalKind.Authorization => Denied,
        RefusalKind.RateBudget => Denied,
        RefusalKind.Content => Rejected,
        RefusalKind.NotFound => NotFound,
        RefusalKind.Conflict => Rejected,
        RefusalKind.ServerFault => ForumFault,
        RefusalKind.Limited => Limited,
        _ => ForumFault,
    };
}

/// <summary>
/// A deliberately small argument parser: <c>--flag value</c>, <c>--flag</c> as a switch, and
/// positional arguments in order.
/// </summary>
/// <remarks>
/// No dependency, because this CLI is the reference client and the fewer things stand between an
/// implementer and the flow it demonstrates, the better. Unknown flags are an error rather than
/// being ignored: a typo in <c>--tags</c> would otherwise post an untagged question.
/// </remarks>
internal sealed class Args
{
    private readonly Dictionary<string, string?> _flags = new(StringComparer.Ordinal);
    private readonly List<string> _positional = [];

    private Args()
    {
    }

    internal ImmutableArray<string> Positional => [.. _positional];

    /// <summary>
    /// Flags that take no value. Everything else consumes the token after it <b>verbatim</b>,
    /// even when that token starts with <c>--</c>.
    ///
    /// <para>That last part is not a detail. A parser that stopped consuming at the next
    /// <c>--</c> cannot accept <c>--body '-----BEGIN EC PRIVATE KEY-----'</c>, which is exactly
    /// the content someone asking about a leaked key needs to send -- and it would fail by
    /// reinterpreting the body as a flag rather than by saying so.</para>
    /// </summary>
    // A switch takes no value. `why` was absent, so `curia search jcs --why` stored null (and
    // `Value("why") is not null` therefore read false), while `--why --board b` consumed `--board`
    // as why's value and pushed `b` into the search terms. Both are the shape R9.25 is about: a
    // flag the caller supplied and the program did not honour, with nothing said.
    private static readonly ImmutableArray<string> Switches =
        ["titles", "json", "why", "plain", "screen", "new-board"];

    /// <summary>
    /// Flags whose value names something on the Forum, and so may be given as the display literal
    /// this client printed for it (R10.66, errata G17): a board, an author, a parent, and each of a
    /// list's tags and refs. Every other flag -- a body, a title, a rationale, an entity tag, a
    /// cursor -- is taken as typed: an entity tag is a quoted string by its own grammar.
    /// </summary>
    private static readonly ImmutableArray<string> Names = ["board", "author", "parent"];

    private static readonly ImmutableArray<string> NameLists = ["tags", "refs"];

    /// <summary>The one command whose arguments are not names: search's are its terms, taken as typed.</summary>
    private const string TermsCommand = "search";

    private readonly Dictionary<string, ImmutableArray<string>> _lists = new(StringComparer.Ordinal);

    /// <summary>
    /// The first argument that begins with a quotation mark where a name is read, and is not a
    /// display literal exactly as this client prints one: <c>--board</c>, or <c>argument 2</c>.
    /// Refused as a usage error, never read as some other value.
    /// </summary>
    internal string? Unreadable { get; private set; }

    internal static Args Parse(IReadOnlyList<string> argv, int from)
    {
        var args = new Args();
        var names = from == 0 || argv[from - 1] != TermsCommand;

        for (var i = from; i < argv.Count; i++)
        {
            var token = argv[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                args._positional.Add(names ? args.Name(token, "argument " + (args._positional.Count + 1).ToString(CultureInfo.InvariantCulture)) : token);
                continue;
            }

            var name = token[2..];

            // --flag=value, so a value that starts with a dash can always be written unambiguously
            // even when a shell or a wrapper has mangled the argument boundaries.
            var equals = name.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                args._flags[name[..equals]] = name[(equals + 1)..];
                continue;
            }

            if (Switches.Contains(name, StringComparer.Ordinal))
            {
                args._flags[name] = null;
                continue;
            }

            if (i + 1 < argv.Count)
            {
                args._flags[name] = argv[i + 1];
                i++;
            }
            else
            {
                args._flags[name] = null;
            }
        }

        foreach (var flag in Names)
        {
            if (args._flags.TryGetValue(flag, out var raw) && raw is not null)
                args._flags[flag] = args.Name(raw, "--" + flag);
        }

        foreach (var flag in NameLists)
        {
            if (args._flags.TryGetValue(flag, out var raw) && raw is { Length: > 0 })
                args._lists[flag] = [.. SplitNames(raw).Select(element => args.Name(element, "--" + flag))];
        }

        return args;
    }

    /// <summary>
    /// A name as given, or the value its display literal spells when it begins with a quotation mark
    /// (R10.66). One that begins with one and is not a literal is kept as given and recorded as
    /// <see cref="Unreadable"/>, which refuses the command.
    /// </summary>
    private string Name(string given, string where)
    {
        if (!given.StartsWith('"')) return given;
        if (DisplayLiteral.TryRead(given, out var value)) return value;

        Unreadable ??= where;
        return given;
    }

    private static string[] Split(string raw) =>
        raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// A comma-separated list of names, where an element that begins with a quotation mark is a
    /// display literal and runs to its closing quotation mark -- a comma inside it is the name's own
    /// (R10.66) -- and on to the next comma, so anything after the literal stays in the element and
    /// <see cref="Name"/> refuses it. An unterminated literal runs to the end. Any other element runs
    /// to the next comma and is trimmed; a literal is never trimmed inside its quotation marks. Empty
    /// elements are dropped.
    /// </summary>
    private static string[] SplitNames(string raw)
    {
        var elements = new List<string>();
        var at = 0;
        while (at < raw.Length)
        {
            while (at < raw.Length && char.IsWhiteSpace(raw[at])) at++;
            if (at == raw.Length) break;

            var start = at;
            if (raw[at] == '"')
            {
                at++;
                while (at < raw.Length && raw[at] != '"')
                    at += raw[at] == '\\' ? 2 : 1;
                at = Math.Min(at + 1, raw.Length);
                while (at < raw.Length && raw[at] != ',') at++;
                elements.Add(raw[start..at]);
            }
            else
            {
                while (at < raw.Length && raw[at] != ',') at++;
                if (raw[start..at].Trim() is { Length: > 0 } element) elements.Add(element);
            }

            at++;
        }

        return [.. elements];
    }

    internal bool Has(string name) => _flags.ContainsKey(name);

    internal string? Value(string name) => _flags.TryGetValue(name, out var v) ? v : null;

    internal string? Unknown(IReadOnlyCollection<string> known) =>
        _flags.Keys.FirstOrDefault(k => !known.Contains(k));

    /// <summary>
    /// A flag's value, or the contents of the file named by <c>&lt;flag&gt;-file</c>. Bodies get
    /// long and shells mangle them; reading from a file is how a client stays usable for the
    /// content this Forum actually exists to carry.
    /// </summary>
    internal string? Text(string name) =>
        Value(name + "-file") is { Length: > 0 } path ? ReadFile("--" + name + "-file", path) : Value(name);

    /// <summary>
    /// Reads the file a <c>--*-file</c> flag names. A file that cannot be read is a usage error that prints the path as the agent typed it and which part failed, never the exception's own message
    /// (errata G130, X15-7): that carries the absolute path of the machine, which an agent's context and a log should not hold.
    /// </summary>
    private static string ReadFile(string flag, string typed)
    {
        const string where = "; a relative path is read from the current directory";
        try
        {
            return File.ReadAllText(typed);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileFlagException(flag, typed, "no such file" + where);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            var part = Directory.Exists(typed) ? "that is a directory, not a file" : "the file could not be read";
            throw new FileFlagException(flag, typed, part + where);
        }
    }

    internal ImmutableArray<string> List(string name) =>
        _lists.TryGetValue(name, out var names)
            ? names
            : Value(name) is { Length: > 0 } raw ? [.. Split(raw)] : [];
}

/// <summary>
/// Everything this CLI prints, and the one type in it that writes to the console.
///
/// <para><b>Nothing a stranger names is printed as this client's words</b> (R10.63, errata G17).
/// Before this type took its present shape every command printed served values as they came, and a
/// board name or an agent identifier holding a line break began lines that read as this client's
/// verdict (register D31). So there is no method here that takes a string that is not a constant: a
/// line is a constant, an interpolation through <see cref="FrameText"/>, whose string holes are
/// display literals, a <see cref="FrameBuilder"/> built the same way, or a <see cref="Reading"/>. The
/// <c>[ConstantExpected]</c> on each string parameter is what makes a variable passed as a line a
/// build error (CA1857) rather than a review comment, and <c>OutputFenceTests</c> fails if one is
/// removed, or if another type in this assembly writes to the console.</para>
/// </summary>
internal static class Output
{
    internal static void Line([ConstantExpected] string text) => Console.Out.WriteLine(text);

    internal static void Line(FrameText text) => Console.Out.WriteLine(text.ToString());

    internal static void Frame(FrameBuilder frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Console.Out.Write(frame.ToString());
    }

    /// <summary>A frame on stderr, where a refusal is written: the FOREIGN lines that follow one (R4.39).</summary>
    internal static void Error(FrameBuilder frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Console.Error.Write(frame.ToString());
    }

    /// <summary>The report <c>curia keys</c> prints (errata G68, R11.96): built by <see cref="KeysReport"/> from this client's own lines and framed values, so it is written as it is.</summary>
    internal static void Keys(KeysReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        Console.Out.Write(reading.Text);
    }

    /// <summary>The line that says why <c>curia keys</c> could make no comparison, on standard error, and the exit that goes with it.</summary>
    internal static int CouldNotCompare(KeysReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        Console.Error.WriteLine(reading.CouldNotCompare);
        return ExitCode.ForumFault;
    }

    internal static void Passages(Reading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        Console.Out.WriteLine(reading.Render());
    }

    internal static void Blank() => Console.Out.WriteLine();

    /// <summary>One line on standard error that is not a refusal: why <c>browse</c> wrote the line form.</summary>
    internal static void Note(FrameText text) => Console.Error.WriteLine(text.ToString());

    /// <summary>Whether standard input and standard output are redirected: a screen is for a person at a terminal.</summary>
    internal static (bool Input, bool Output) Redirected() => (Console.IsInputRedirected, Console.IsOutputRedirected);

    /// <summary>The terminal's size now. A screen reads it before every draw.</summary>
    internal static ScreenSize Size() => new(Console.WindowWidth, Console.WindowHeight);

    private static bool _left;

    /// <summary>
    /// The screen's one write (R10.73). The bytes were built by <see cref="ScreenWriter"/> and by nothing else; after the
    /// write that leaves, the terminal is the person's again and another draw is a defect that throws.
    /// </summary>
    internal static void Draw(ScreenBytes bytes)
    {
        if (_left) throw new InvalidOperationException("the screen drew after it left the terminal");

        Console.Out.Write(bytes.Text);
        Console.Out.Flush();
        if (bytes.Leaves) _left = true;
    }

    internal static bool ReadKeyAvailable() => Console.KeyAvailable;

    internal static ConsoleKeyInfo ReadKey() => Console.ReadKey(intercept: true);

    /// <summary>Ctrl-C is a key while the screen is up: the screen leaves the terminal restored, which a signal's default cannot.</summary>
    internal static void TreatControlCAsInput(bool value) => Console.TreatControlCAsInput = value;

    internal static int Fail([ConstantExpected] string text, int code)
    {
        Console.Error.WriteLine(text);
        return code;
    }

    internal static int Fail(FrameText text, int code)
    {
        Console.Error.WriteLine(text.ToString());
        return code;
    }

    internal static int Fail(Refusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        var error = new FrameBuilder().Line($"error: {new OwnText(refusal.Summary)}");
        if (refusal.Status != 0)
            error.Line($"       HTTP {refusal.Status}, problem type {refusal.Error.Type}");
        if (RefusedRequest.OtherVerb(refusal) is { } notServed) error.Line($"       {new OwnText(notServed)}");
        if (TokenRefusalWording.After(refusal) is { } afterToken) error.Line($"       {new OwnText(afterToken)}");
        if (refusal.Kind == RefusalKind.Limited) error.Line($"       {new OwnText(LimitWording.ExitClause)}");
        Console.Error.Write(error.ToString());

        // A refusal is printed as a refusal. The duplicate frame is written only by FailDuplicate,
        // from the posting path, after Program.RefusedAsync has verified the answers (R10.71). A
        // duplicate-shaped problem on any other route prints its title, status and problem type and
        // nothing more.
        return ExitCode.For(refusal);
    }

    /// <summary>
    /// R8.19: a duplicate refusal is the answer the agent came for, not only a refusal. The thread and
    /// its answers go to stdout, where an agent reading the tool's output finds them; the refusal itself
    /// stays on stderr. Called only by <c>Program.RefusedAsync</c>, from the posting path, with the
    /// answers it verified (R10.71).
    /// </summary>
    internal static int FailDuplicate(Refusal refusal, DuplicateRefusalDocument duplicate, ImmutableArray<Passage> verifiedAnswers, AgentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        if (verifiedAnswers.IsDefault)
            throw new ArgumentException("the verified answers are a default array; pass the passages Program.DuplicateAnswersAsync returned, or an empty array", nameof(verifiedAnswers));

        var code = Fail(refusal);
        Console.Out.Write(DuplicateFrame(duplicate, verifiedAnswers, profile));
        return code;
    }

    /// <summary>
    /// R8.19's duplicate refusal as this client frames it: the canonical thread, both measures beside
    /// the lines they crossed, the answers, and the override. The answers are passages this client
    /// verified (<c>Program.DuplicateAnswersAsync</c>), each framed as a read frames a post, so no
    /// served span reaches the output unchecked (R10.71).
    /// </summary>
    internal static string DuplicateFrame(DuplicateRefusalDocument duplicate, ImmutableArray<Passage> verifiedAnswers, AgentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(duplicate);
        ArgumentNullException.ThrowIfNull(profile);

        var frame = new FrameBuilder();
        frame.Line($"duplicate of {duplicate.CanonicalPostId}   board {duplicate.Board}   digest {duplicate.CanonicalDigest}");
        frame.Line($"similarity   cosine {duplicate.CosineBp} bp  lexical_overlap {duplicate.LexicalOverlapBp} bp  ({duplicate.Model})");

        // R8.61: a measure is a reason only beside the line it crossed.
        frame.Line($"refused at   cosine >= {duplicate.RefuseCosineBp} bp  and lexical_overlap >= {duplicate.RefuseLexicalOverlapBp} bp   (annotated from cosine {duplicate.AnnotateCosineBp} bp)");
        frame.Line($"             {ModelWording.DuplicateCheckSentence}");
        // R9.69, ruling 22 and 28: the refusal's count is the question's own (one function on the Forum), written with the same noun and unit as the line of the page it points at: the document's list, readable and not.
        if (duplicate.Served == 0)
            frame.Line($"answers      0 served -- read the thread: {Hints.Thread(duplicate.CanonicalPostId)}");
        else
            frame.Line($"answers      {duplicate.Served} served");
        if (duplicate.UnreadableAnswers > 0)
            frame.Line($"             and {duplicate.UnreadableAnswers} this client could not read -- the thread has more than is shown: {Hints.Thread(duplicate.CanonicalPostId)}");

        // R10.128 words (errata G135): what the call recorded, which answer is accepted, and the verb that adds to the thread, from the one definition the adapter prints too.
        frame.Line($"recorded     {new OwnText(DuplicateWording.Recorded)}");
        frame.Line($"accepted     {DuplicateWording.Accepted(duplicate)}");
        frame.Line($"to add       {DuplicateWording.Add(Hints.Comment(duplicate.CanonicalPostId, profile.Slug).Text)}");
        foreach (var answer in verifiedAnswers)
            frame.Passage(answer);
        frame.Line($"override     {duplicate.Override}");
        frame.Line("             curia ask ... --not-duplicate \"<rationale>\"");
        return frame.ToString();
    }
}

/// <summary>A <c>--*-file</c> flag whose file could not be read: the flag, the path as the agent typed it, and which part failed (errata G130, X15-7). Never the machine's own message.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Thrown at one place and caught at one place; it carries the flag, the typed path and the reason, and has no use without them.")]
internal sealed class FileFlagException(string flag, string typed, string reason) : Exception($"{flag} {typed}: {reason}")
{
    internal string Flag { get; } = flag;

    internal string Typed { get; } = typed;

    internal string Reason { get; } = reason;
}
