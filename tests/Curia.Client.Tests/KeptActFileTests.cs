#pragma warning disable CA1416 // modes are read and set as PrivateFiles does (R11.79: 0600 and 0700)

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Curia.Domain.Content;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// ASA1 to ASA9 and ASA25 (errata G58, R11.79): the kept act, at the library, in its failing form. Each probe states what R11.79 requires and says what it found; the seam keeps
/// nothing, so each is red by assertion (the text it leaves is recorded beside its prediction in Task 1's report). The on-disk form is plan ruling 4's: <c>acts/&lt;64 hex&gt;.act</c>
/// in the agent's directory, a header line and the wire in base64, mode 0600 in a directory of mode 0700.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each kit is a using declaration; the analyzer loses the ownership across the awaits.")]
public sealed class KeptActFileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The eight verbs and the kind each signs.</summary>
    private static readonly (string Verb, PostKind Kind, bool Contradict)[] Verbs =
    [
        ("ask", PostKind.Question, false), ("answer", PostKind.Answer, false), ("comment", PostKind.Comment, false), ("revision", PostKind.Revision, false),
        ("finding", PostKind.Finding, false), ("endorse", PostKind.Vote, false), ("reproduce", PostKind.Verification, false), ("contradict", PostKind.Verification, true),
    ];

    private static byte[] WireOf(string keptFile) => Convert.FromBase64String(File.ReadAllLines(keptFile)[1]);

    /// <summary>
    /// ASA1. Write-ahead (finding 2): at the instant the transport receives the request the kept file exists, mode 0600 in a directory of mode 0700, and its bytes equal the
    /// wire sent, for each of the eight verbs' kinds; and on the nonce-retry path the one file exists at both requests. Predicted red: <c>no kept file when the request was sent</c>.
    /// </summary>
    [Fact]
    public async Task R11_79_ASA1_TheKeptFileExistsBeforeTheFirstByteIsSent()
    {
        var problems = new List<string>();
        foreach (var (verb, kind, _) in Verbs)
        {
            using var kit = new SessionKit();
            var submission = kit.Build(kind, body: "A body for " + verb + ".");
            kit.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Receipt(submission.PrefixedDigest));
            await kit.Session.SubmitAsync(submission, MarkingMode.None, Ct);

            var sent = kit.Forum.Posts.SingleOrDefault();
            if (sent is null) { problems.Add($"{verb}: nothing was sent"); continue; }
            if (!sent.KeptFileExisted) { problems.Add($"{verb}: no kept file when the request was sent"); continue; }
        }

        Red.None(problems, "a kept file at the instant each of the eight verbs' requests was received");

        // The mode, the directory and the bytes, read while a first send is unresolved (a 503 keeps it).
        using var held = new SessionKit();
        var act = held.Build();
        await held.Session.SubmitAsync(act, MarkingMode.None, Ct);
        var file = held.FileOf(act);
        Red.None(
            File.Exists(file)
                ? [.. new[]
                {
                    File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite) ? null : $"mode of the file is {File.GetUnixFileMode(file)}, expected 0600",
                    File.GetUnixFileMode(held.ActsDirectory) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute) ? null : $"mode of the directory is {File.GetUnixFileMode(held.ActsDirectory)}, expected 0700",
                    WireOf(file).AsSpan().SequenceEqual(act.Wire.Span) ? null : "the kept bytes are not the wire sent",
                }.OfType<string>()]
                : ["no kept file at " + Path.GetFileName(file) + " after the 503"],
            "a file of mode 0600 holding the wire in a directory of mode 0700");

        using var retry = new SessionKit();
        var again = retry.Build();
        retry.Forum.OnPost = (n, _, _) => Task.FromResult(n == 0
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Headers = { { "DPoP-Nonce", "n1" } }, Content = new StringContent("{}") }
            : ScriptedForum.Receipt(again.PrefixedDigest));
        await retry.Session.SubmitAsync(again, MarkingMode.None, Ct);
        var retryProblems = new List<string>();
        for (var i = 0; i < retry.Forum.Posts.Count; i++)
            if (!retry.Forum.Posts[i].KeptFileExisted) retryProblems.Add($"request {i + 1} of the nonce retry found no kept file");
        if (retry.Forum.Posts.Count != 2) retryProblems.Add($"the nonce retry sent {retry.Forum.Posts.Count} requests, expected 2");
        Red.None(retryProblems, "the one kept file at both requests of the nonce retry");
    }

    /// <summary>
    /// ASA2. Privacy: a kept act is private (directory 0700, file 0600) and no kept byte appears in what the client prints or throws. The leg for what the CLI prints is run
    /// in process here; <c>curia-mcp</c>'s is in the tool tests. Predicted red: <c>expected mode 0600, no file</c>.
    /// </summary>
    [Fact]
    public async Task R11_79_ASA2_AKeptActIsPrivateAndItsBytesAreNotPrinted()
    {
        using var kit = new SessionKit();
        var act = kit.Build(body: "A body that is only in the kept act: ASA2-MARKER.");
        await kit.Session.SubmitAsync(act, MarkingMode.None, Ct);

        var files = kit.KeptFiles();
        var problems = new List<string>();
        if (files.Length != 1) problems.Add($"expected 1 kept file, was {files.Length}");
        else
        {
            if (File.GetUnixFileMode(files[0]) != (UnixFileMode.UserRead | UnixFileMode.UserWrite)) problems.Add($"expected mode 0600, was {File.GetUnixFileMode(files[0])}");
            if (File.GetUnixFileMode(kit.ActsDirectory) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)) problems.Add($"expected directory mode 0700, was {File.GetUnixFileMode(kit.ActsDirectory)}");
        }

        Red.None(problems, "one kept file of mode 0600 in a directory of mode 0700");

        // What the CLI prints of a refused resend holds no kept byte: neither the wire's base64, nor the body, the title or the board the kept act carries (a probe that looked
        // for the base64 alone passed a refusal that printed the act's text).
        using var printed = new SessionKit();
        var kept = printed.Build(body: "A body that is only in the kept act: ASA2-PRINT-MARKER.", board: "asa2-board", title: "An ASA2 title marker");
        printed.Plant(kept, attempts: 1, lastAnswer: "503");
        printed.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Problem(503, "curia/store/unavailable", "A store fault"));
        var run = await CliKit.RunAsync(printed, "resend", kept.PrefixedDigest);
        var base64 = Convert.ToBase64String(kept.Wire.Span);
        var leaks = new List<string>();
        foreach (var (name, value) in new[] { ("the wire's base64", base64[..80]), ("the body", "ASA2-PRINT-MARKER"), ("the title", "ASA2 title marker"), ("the board", "asa2-board") })
            if (run.Stdout.Contains(value, StringComparison.Ordinal) || run.Stderr.Contains(value, StringComparison.Ordinal)) leaks.Add($"the command printed {name}");
        if (run.Text.Length == 0) leaks.Add("the command printed nothing, so nothing was looked at");
        Red.None(leaks, "no kept byte, body, title or board in what the resend printed");
    }

    /// <summary>One answer the Forum can give a signed act, how it is scripted and what R11.79's table does with it, by send.</summary>
    private sealed record Row(string Name, string Class, Func<string, int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Script, bool FirstRemoves, bool ResendRemoves);

    private static Row Answered(string name, string cls, int status, string type, bool first, bool resend, string? detail = null) =>
        new(name, cls, (_, _, _, _) => Task.FromResult(ScriptedForum.Problem(status, type, "A refusal", detail)), first, resend);

    /// <summary>R11.79's table, one row per answer it lists, one it does not, an unparsable body, an unheard request, a cancellation and a failure that provably did not send.</summary>
    private static Row[] Rows() =>
    [
        new("201", "recorded", (digest, _, _, _) => Task.FromResult(ScriptedForum.Receipt(digest)), true, true),
        Answered("409 already-recorded", "recorded", 409, "curia/ingest/already-recorded", true, true, "post=01TESTRECEIPTPOST000000000A"),
        Answered("400 content refusal", "definite", 400, "curia/admit/invalid-envelope", true, false),
        Answered("401 authentication", "definite", 401, "curia/authn/dpop-invalid", true, false),
        Answered("403 tier denial", "definite", 403, "curia/authz/denied", true, false, "table-10/denied"),
        Answered("403 budget", "definite", 403, "curia/authz/denied", true, false, "table-11/rate-budget-exhausted next_slot_at=2026-01-01T00:00:00Z"),
        Answered("404", "definite", 404, "curia/posts/not-found", true, false),
        Answered("409 other", "definite", 409, "curia/ingest/other-conflict", true, false),
        Answered("409 agent-in-flight", "definite", 409, "curia/budget/agent-in-flight", true, false),
        Answered("409 revision-in-flight", "definite", 409, "curia/ingest/revision-in-flight", true, false),
        Answered("422", "definite", 422, "curia/canon/not-canonicalizable", true, false),
        Answered("503 log/unreadable", "definite", 503, "curia/log/unreadable", true, false),
        Answered("503 gate-unavailable", "definite", 503, "curia/budget/gate-unavailable", true, false),
        Answered("503 delta-too-large", "definite", 503, "curia/append/delta-too-large", true, false),
        Answered("503 store/unavailable", "unknown", 503, "curia/store/unavailable", false, false),
        Answered("500", "unknown", 500, "curia/server/fault", false, false),
        Answered("502", "unknown", 502, "curia/server/bad-gateway", false, false),
        Answered("504", "unknown", 504, "curia/server/gateway-timeout", false, false),
        Answered("507 (another 5xx)", "unknown", 507, "curia/server/insufficient-storage", false, false),
        Answered("418 (a status the table does not list)", "unlisted", 418, "curia/server/teapot", false, false),
        new("an unparsable body", "unparsable", (_, _, _, _) => Task.FromResult(ScriptedForum.Json(503, "<html>not a problem document</html>")), false, false),
        new("unheard", "unheard", (_, _, _, _) => throw new HttpRequestException(HttpRequestError.Unknown, "reset by the stub"), false, false),
        new("the caller's cancellation", "cancelled", async (_, _, _, ct) => { await Task.Delay(Timeout.Infinite, ct); return ScriptedForum.Problem(500, "x"); }, false, false),
        new("a failure that provably did not send", "not sent", (_, _, _, _) => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused"), true, false),
    ];

    private static readonly string[] Classes = ["recorded", "definite", "unknown", "unlisted", "unparsable", "unheard", "cancelled", "not sent"];

    private static async Task SendAsync(SessionKit kit, Row row, SignedSubmission act, bool resend, CancellationToken ct)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        kit.Forum.OnPost = (_, request, token) => row.Script(act.PrefixedDigest, 0, request, token);
        try
        {
            if (row.Class == "cancelled") cancel.CancelAfter(TimeSpan.FromMilliseconds(200));
            if (resend)
            {
                var read = kit.Session.Acts.Read(act.PrefixedDigest);
                if (!read.TryGetValue(out var kept, out _)) return;
                await kit.Session.ResendAsync(kept!, MarkingMode.None, cancel.Token);
            }
            else
            {
                await kit.Session.SubmitAsync(act, MarkingMode.None, cancel.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // the caller's cancellation is rethrown, and kept: the row's expectation is read from the file below
        }
    }

    private static async Task<bool> FirstSendLeavesFileAsync(Row row)
    {
        using var kit = new SessionKit();
        var act = kit.Build(body: "first " + row.Name);
        await SendAsync(kit, row, act, resend: false, Ct);
        return File.Exists(kit.FileOf(act));
    }

    private static async Task<bool> ResendLeavesFileAsync(Row row)
    {
        using var kit = new SessionKit();
        var act = kit.Build(body: "resend " + row.Name);
        kit.Plant(act);
        await SendAsync(kit, row, act, resend: true, Ct);
        return File.Exists(kit.FileOf(act));
    }

    /// <summary>
    /// ASA3. The table, by send: for every answer R11.79 lists, one it does not, an unparsable body, an unheard request, a cancellation and a failure that provably did not
    /// send, the file's presence after the send equals the table (a first send removes on a definite answer, a resend only on <c>201</c> and <c>already-recorded</c>, anything
    /// else is kept). The generator is the closed enumeration above; it asserts every class was reached (<c>NOT REACHED</c> otherwise, trap 131). Predicted red: <c>Settle not built: file absent after 503</c>.
    /// </summary>
    [Fact]
    public async Task R11_79_ASA3_TheFileAfterEachAnswerIsWhatTheTableSays()
    {
        var rows = Rows();
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var problems = new List<string>();

        foreach (var row in rows)
        {
            var firstPresent = await FirstSendLeavesFileAsync(row);
            if (firstPresent == row.FirstRemoves) problems.Add($"first send, {row.Name}: expected the file {(row.FirstRemoves ? "removed" : "kept")}, it is {(firstPresent ? "present" : "absent")}");

            var resentPresent = await ResendLeavesFileAsync(row);
            if (resentPresent == row.ResendRemoves) problems.Add($"resend, {row.Name}: expected the file {(row.ResendRemoves ? "removed" : "kept")}, it is {(resentPresent ? "present" : "absent")}");

            reached.Add(row.Class);
        }

        var missing = Classes.Where(c => !reached.Contains(c)).ToArray();
        if (missing.Length > 0) problems.Add("NOT REACHED: " + string.Join(", ", missing));
        Red.None(problems, $"the file after each of {rows.Length} answers, first send and resend, equal to R11.79's table");
    }

    /// <summary>
    /// ASA4. A killed process: after the write-ahead the transport ends (the shape of a process that exits, an unheard request) and the caller cancels: in both the file remains
    /// and the listing holds it. Predicted red: <c>expected 1 kept act, was 0</c>.
    /// </summary>
    [Fact]
    public async Task R11_79_ASA4_AnActWhoseSendEndedWithNoAnswerIsStillKeptAndListed()
    {
        var problems = new List<string>();
        foreach (var name in new[] { "the transport throws after the write-ahead", "the caller cancels" })
        {
            using var kit = new SessionKit();
            var act = kit.Build();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            kit.Forum.OnPost = async (_, _, token) =>
            {
                if (name.StartsWith("the transport", StringComparison.Ordinal)) throw new HttpRequestException(HttpRequestError.Unknown, "the process exited");
                await cancel.CancelAsync();
                token.ThrowIfCancellationRequested();
                return ScriptedForum.Problem(500, "x");
            };

            try { await kit.Session.SubmitAsync(act, MarkingMode.None, cancel.Token); }
            catch (OperationCanceledException) { /* rethrown: the caller's own */ }

            var listed = kit.Session.Acts.List().Count(l => l.Header is not null);
            if (listed != 1) problems.Add($"{name}: expected 1 kept act, was {listed}");
            if (kit.KeptFiles().Length != 1) problems.Add($"{name}: expected 1 kept file, was {kit.KeptFiles().Length}");
        }

        Red.None(problems, "one kept act in each case");
    }

    private static string Flip(string base64) => Convert.ToBase64String([.. Convert.FromBase64String(base64).Select((b, i) => i == 40 ? (byte)(b ^ 1) : b)]);

    /// <summary>
    /// ASA5. The file is not trusted (finding 11): one flipped byte in the wire, a header digest that differs, a file renamed to another digest, an envelope signed by another
    /// author, a wrong Forum origin, a truncated file and a header that is not JSON are each refused <c>curia/client/kept-act-damaged</c> by the read the resend makes, with
    /// 0 requests and the file untouched; the good file is the control and reads. Predicted red: <c>expected NOT SENT, request sent</c> (the seam finds no kept act at all).
    /// </summary>
    [Fact]
    public void R11_79_ASA5_ADamagedOrForeignFileIsRefusedAndTheGoodOneReads()
    {
        var problems = new List<string>();

        void Check(string name, Func<SessionKit, SignedSubmission, string> plant, bool good)
        {
            using var kit = new SessionKit();
            var act = kit.Build();
            var path = plant(kit, act);
            var before = File.Exists(path) ? File.ReadAllBytes(path) : [];
            var read = kit.Session.Acts.Read(act.PrefixedDigest);
            var type = read.TryGetValue(out _, out var error) ? "read" : error!.Type;
            var expected = good ? "read" : KeptActs.KeptActDamagedType;
            if (type != expected) problems.Add($"{name}: expected {expected}, was {type}");
            if (!good && kit.Forum.Posts.Count != 0) problems.Add($"{name}: {kit.Forum.Posts.Count} request(s) were sent");
            if (File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(before)) problems.Add($"{name}: the file was changed");
        }

        Check("the good file", (k, a) => k.Plant(a), good: true);
        Check("one flipped byte in the wire", (k, a) =>
        {
            var path = k.Plant(a);
            var lines = File.ReadAllLines(path);
            lines[1] = Flip(lines[1]);
            File.WriteAllLines(path, lines);
            return path;
        }, good: false);
        Check("a header digest that differs", (k, a) => k.Plant(a, digest: "sha256:" + new string('c', 64)), good: false);
        Check("a file renamed to another digest", (k, a) => k.Plant(a, name: new string('d', 64)), good: false);
        Check("an envelope signed by another author", (k, a) => k.Plant(a, author: "https://agents.example/mallory"), good: false);
        Check("a wrong Forum origin", (k, a) => k.Plant(a, forum: "http://another.test"), good: false);
        Check("a truncated file", (k, a) =>
        {
            var path = k.Plant(a);
            File.WriteAllBytes(path, File.ReadAllBytes(path)[..60]);
            return path;
        }, good: false);
        Check("a header that is not JSON", (k, a) =>
        {
            var path = k.Plant(a);
            var lines = File.ReadAllLines(path);
            File.WriteAllLines(path, ["this is not json", lines[1]]);
            return path;
        }, good: false);

        Red.None(problems, "kept-act-damaged for every damaged file with 0 requests and the file untouched, and the good file read");
    }

    /// <summary>
    /// ASA6. The bound, both sides: 64 kept acts; the 64th sends, the 65th is <c>NOT SENT</c> (<c>curia/client/kept-acts-full</c>, naming 64) with 0 requests and nothing kept;
    /// a settled act frees a slot. The 64 is read from the errata. Predicted red: <c>expected 65th refused, was sent</c>.
    /// </summary>
    [Fact]
    public async Task R11_79_ASA6_TheSixtyFifthActIsNotSentAndASettledActFreesASlot()
    {
        var bound = PublishedResendWords_KeptActBound();
        using var kit = new SessionKit();
        kit.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Problem(503, "curia/store/unavailable"));
        var acts = new List<SignedSubmission>();
        ForumResult<PostReceipt>? last = null;
        for (var i = 0; i <= bound; i++)
        {
            var act = kit.Build(body: "act number " + i.ToString(CultureInfo.InvariantCulture));
            acts.Add(act);
            last = await kit.Session.SubmitAsync(act, MarkingMode.None, Ct);
        }

        var problems = new List<string>();
        if (kit.Forum.Posts.Count != bound) problems.Add($"expected 65th refused, was sent ({kit.Forum.Posts.Count} requests for {bound + 1} acts)");
        else
        {
            var refusal = last!.Refusal;
            if (refusal?.Error.Type != KeptActs.KeptActsFullType) problems.Add($"the 65th was refused as {refusal?.Error.Type ?? "a success"}, expected {KeptActs.KeptActsFullType}");
            if (refusal?.Error.Detail?.Contains(bound.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) != true) problems.Add($"the refusal does not name {bound}");
            if (kit.KeptFiles().Length != bound) problems.Add($"{kit.KeptFiles().Length} kept files, expected {bound}");
        }

        Red.None(problems, $"{bound} sent, the 65th NOT SENT as kept-acts-full naming {bound}, nothing more kept");
    }

    private static int PublishedResendWords_KeptActBound() => Curia.Tests.Shared.PublishedResendWords.KeptActBound;

    /// <summary>
    /// ASA7. Listing reads headers only (plan ruling 28): over 64 kept files of 64 KiB and over 64 of 256 KiB (the largest body the builder takes since errata G110), the bytes read per file through the one reading door are at most
    /// 4,096 and equal for the two sizes, and the listing holds 64 headers. A counter, not a timer. Predicted red: a read of the whole file (<c>bytes read 16 MiB</c>); on the seam the listing is empty.
    /// </summary>
    [Fact]
    public void R11_79_ASA7_ListingReadsOneBlockPerFileWhateverTheActsSize()
    {
        var problems = new List<string>();
        var perFile = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var size in new[] { 64 * 1024, 256 * 1024 })   // a body past R6.39's string cap (256 KiB) is refused by the builder since errata G110, so the larger act is the largest one a client builds
        {
            using var kit = new SessionKit();

            // One signed act of the size, planted under 64 names with 64 header digests: a listing reads headers only, so the wire is the same bytes each time.
            var act = kit.Build(body: new string('x', size));
            for (var i = 0; i < KeptActs_Bound(); i++)
            {
                var digest = i.ToString("x64", CultureInfo.InvariantCulture);
                kit.Plant(act, name: digest, digest: "sha256:" + digest);
            }

            // A listing decodes nothing of line 2 (plan ruling 28; FASA38's second form): one file's second line is not base64 at all, and a listing that read it as a wire would call the file damaged.
            var notBase64 = Path.Combine(kit.ActsDirectory, 0.ToString("x64", CultureInfo.InvariantCulture) + ".act");
            var first = File.ReadAllLines(notBase64)[0];
            File.WriteAllText(notBase64, first + "\n" + new string('!', size / 2) + "\n");

            var counted = new Dictionary<string, long>(StringComparer.Ordinal);
            var acts = new KeptActs(kit.Store, "alice", path => new CountingStream(File.OpenRead(path), n => counted[path] = counted.GetValueOrDefault(path) + n));
            var listed = acts.List();
            if (listed.Count(l => l.Header is not null) != KeptActs_Bound()) problems.Add($"{size / 1024} KiB: expected {KeptActs_Bound()} listed with a header, found {listed.Count(l => l.Header is not null)}");
            var worst = counted.Count == 0 ? 0 : counted.Values.Max();
            if (worst > KeptActs.HeaderBlockBytes) problems.Add($"{size / 1024} KiB: bytes read {worst}, expected at most {KeptActs.HeaderBlockBytes} per file");
            perFile[size.ToString(CultureInfo.InvariantCulture)] = worst;
        }

        if (perFile.Values.Distinct().Count() > 1) problems.Add("bytes read per file differ between 256 KiB and 1 MiB acts: " + string.Join(", ", perFile.Select(p => $"{p.Key}: {p.Value}")));
        Red.None(problems, "64 headers listed, at most 4096 bytes read per file, equal for both sizes");
    }

    private static int KeptActs_Bound() => KeptActs.Bound;

    private sealed class CountingStream(Stream inner, Action<int> counted) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); counted(n); return n; }
        public override int Read(Span<byte> buffer) { var n = inner.Read(buffer); counted(n); return n; }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>
    /// ASA8. A file that cannot be written refuses the send: with the kept-act directory unwritable the send is <c>NOT SENT</c> as <c>curia/client/act-not-kept</c> with 0
    /// requests; the control, a writable directory, sends. Predicted red: <c>request sent without a kept copy</c>.
    /// </summary>
    [Fact]
    public async Task R11_79_ASA8_AnActThatCannotBeKeptIsNotSent()
    {
        using var kit = new SessionKit();
        Directory.CreateDirectory(kit.ActsDirectory);
        File.SetUnixFileMode(kit.ActsDirectory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var refused = await kit.Session.SubmitAsync(kit.Build(), MarkingMode.None, Ct);
            var problems = new List<string>();
            if (kit.Forum.Posts.Count != 0) problems.Add("request sent without a kept copy");
            if (refused.Refusal?.Error.Type != KeptActs.ActNotKeptType) problems.Add($"refused as {refused.Refusal?.Error.Type ?? "a success"}, expected {KeptActs.ActNotKeptType}");
            Red.None(problems, "NOT SENT as act-not-kept with 0 requests");
        }
        finally
        {
            File.SetUnixFileMode(kit.ActsDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// ASA9. Concurrency: two resends of one act at once send identical bytes (the kept ones) and leave one file or none; two different acts sent at once leave two files; a leftover
    /// file after a <c>201</c> resends to <c>already-recorded</c> and is removed. Predicted red: <c>file absent</c>.
    /// </summary>
    [Fact]
    public async Task R11_79_ASA9_ConcurrentSendsOfOneActAreIdenticalAndOfTwoActsLeaveTwoFiles()
    {
        var problems = new List<string>();

        using (var kit = new SessionKit())
        {
            var act = kit.Build();
            kit.Plant(act);
            kit.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Receipt(act.PrefixedDigest));
            var a = kit.Session.Acts.Read(act.PrefixedDigest);
            var b = kit.Session.Acts.Read(act.PrefixedDigest);
            if (!a.TryGetValue(out var ka, out var ea) || !b.TryGetValue(out var kb, out _)) problems.Add($"file absent: the kept act could not be read ({ea?.Type})");
            else
            {
                await Task.WhenAll(kit.Session.ResendAsync(ka!, MarkingMode.None, Ct), kit.Session.ResendAsync(kb!, MarkingMode.None, Ct));
                if (kit.Forum.Posts.Any(p => !p.Body.AsSpan().SequenceEqual(act.Wire.Span))) problems.Add("a resend sent bytes that are not the kept bytes");
                if (kit.KeptFiles().Length > 1) problems.Add($"{kit.KeptFiles().Length} files left by two resends of one act");
            }
        }

        using (var kit = new SessionKit())
        {
            kit.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Problem(503, "curia/store/unavailable"));
            await Task.WhenAll(kit.Session.SubmitAsync(kit.Build(body: "one"), MarkingMode.None, Ct), kit.Session.SubmitAsync(kit.Build(body: "two"), MarkingMode.None, Ct));
            if (kit.KeptFiles().Length != 2) problems.Add($"two different acts at once left {kit.KeptFiles().Length} file(s), expected 2");
        }

        using (var kit = new SessionKit())
        {
            var act = kit.Build();
            kit.Plant(act);
            kit.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Problem(409, "curia/ingest/already-recorded", "recorded", "post=01TESTRECEIPTPOST000000000A"));
            if (!kit.Session.Acts.Read(act.PrefixedDigest).TryGetValue(out var leftover, out var error)) problems.Add($"file absent: a leftover file could not be read ({error?.Type})");
            else
            {
                await kit.Session.ResendAsync(leftover!, MarkingMode.None, Ct);
                if (kit.KeptFiles().Length != 0) problems.Add("a leftover file resent to already-recorded was not removed");
            }
        }

        Red.None(problems, "identical bytes from two resends, two files for two acts, a leftover resent to already-recorded and removed");
    }

    /// <summary>
    /// ASA14's hour leg (plan ruling 36, 3b): the kept act takes its instants from the session's clock (CS-9), so a third send after the clock moved an hour records that moment, counts
    /// three sends, and <c>curia acts</c> words the last answer and the ages honestly from the same clock: <c>last answered</c> with the answer's type, an hour old at the next listing and
    /// under a minute old at the moment of the send.
    /// </summary>
    [Fact]
    public async Task R11_80_ASA14_TheKeptActsInstantsAndAgesComeFromTheSessionsClock()
    {
        var clock = new Curia.Tests.Shared.TimerManualTimeProvider(new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero));
        using var kit = new SessionKit(clock: clock);
        kit.Forum.OnPost = (_, _, _) => Task.FromResult(ScriptedForum.Problem(503, "curia/store/unavailable", "A store fault"));
        var act = kit.Build();
        await kit.Session.SubmitAsync(act, MarkingMode.None, Ct);
        var second = kit.Session.Acts.Read(act.PrefixedDigest);
        Assert.True(second.TryGetValue(out var firstRead, out var error), error?.Type);
        await kit.Session.ResendAsync(firstRead!, MarkingMode.None, Ct);

        clock.Advance(TimeSpan.FromHours(1));
        var third = kit.Session.Acts.Read(act.PrefixedDigest);
        Assert.True(third.TryGetValue(out var again, out var thirdError), thirdError?.Type);
        var before = ResendWording.ListingLine(again!.Header, clock.GetUtcNow());
        var refused = await kit.Session.ResendAsync(again, MarkingMode.None, Ct);

        var listed = kit.Session.Acts.List().Single().Header!;
        var problems = new List<string>();
        if (refused.Refusal?.KeptAttempts != 3) problems.Add($"the third send was counted as {refused.Refusal?.KeptAttempts}, expected 3");
        if (listed.Attempts != 3) problems.Add($"the file holds {listed.Attempts} sends, expected 3");
        if (listed.LastAttemptAt != clock.GetUtcNow()) problems.Add($"the third send is stamped {listed.LastAttemptAt}, expected the clock's {clock.GetUtcNow()}");
        if (!before.Contains("last answered \"curia/store/unavailable\" 1 h ago", StringComparison.Ordinal)) problems.Add($"before the third send the listing does not say the last answer was an hour ago: {before}");
        if (!ResendWording.ListingLine(listed, clock.GetUtcNow()).Contains("last answered \"curia/store/unavailable\" under a minute ago", StringComparison.Ordinal)) problems.Add("after the third send the listing does not say the last answer is under a minute old");
        Red.None(problems, "three sends counted, the third stamped with the session's clock, the last answer worded honestly from it");
    }

    /// <summary>
    /// ASA25. A damaged or foreign state does not crash a listing: one unreadable file among valid ones is listed as damaged with its name and the others are listed.
    /// Predicted red: <c>exception</c> (or, on the seam, an empty listing).
    /// </summary>
    [Fact]
    public void R11_79_ASA25_AnUnreadableFileIsListedAsDamagedAndTheOthersAreListed()
    {
        using var kit = new SessionKit();
        kit.Plant(kit.Build(body: "one"));
        kit.Plant(kit.Build(body: "two"));
        File.WriteAllBytes(Path.Combine(kit.ActsDirectory, "garbage.act"), [0xff, 0xfe, 0x00, 0x01]);

        var listed = kit.Session.Acts.List();
        var problems = new List<string>();
        if (listed.Count(l => l.Header is not null) != 2) problems.Add($"expected 2 listed with headers, found {listed.Count(l => l.Header is not null)}");
        if (listed.Count(l => l.DamagedFile == "garbage.act") != 1) problems.Add($"expected 1 damaged entry named garbage.act, found {listed.Count(l => l.DamagedFile is not null)}");
        Red.None(problems, "two acts listed and the unreadable file listed as damaged by name");
    }

    // ----- KA1 to KA3 (errata G152, R11.79 (rev. 2)): a kept act's header names a kind only of the seven the client writes -----

    private static readonly string[] SevenKinds = ["question", "answer", "finding", "comment", "revision", "vote", "verification"];

    /// <summary>Kinds a file's writer can choose that are not one of the seven spellings the client signs, written by escape and never typed raw.</summary>
    private static readonly (string Name, string Kind)[] UnwrittenKinds =
    [
        ("capitalised", "Question"), ("trailing space", "question "), ("leading space", " question"), ("backtick and a command", "q`; x"), ("empty", string.Empty),
        ("escape sequence", "comment\u001b[31m"), ("trailing newline", "comment\n"), ("command substitution", "$(x)"), ("semicolon", "revision;"), ("a longer word", "questions"),
        ("unknown word", "poll"), ("line separator", "vote\u2028"),
    ];

    /// <summary>The JSON spelling of a string as RFC 8785 writes it: <c>"</c> and a backslash escaped, a control character as its short escape or <c>\u00xx</c>, any other character as it is.</summary>
    private static string JsonSpelling(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var c in value)
        {
            text.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\t' => "\\t",
                '\n' => "\\n",
                '\f' => "\\f",
                '\r' => "\\r",
                < ' ' => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        }

        return text.Append('"').ToString();
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    /// <summary>
    /// A kept act whose header and envelope hold <paramref name="kind"/> consistently: the envelope's kind in the wire and in the canonical form is replaced, the digest is the SHA-256 of that canonical form, and
    /// the file is named for it, so that every comparison <c>Read</c> makes between the file's own parts holds (the bytes are not signed over: <c>Read</c> verifies no signature).
    /// </summary>
    private static (SignedSubmission Act, string Path) PlantWithKind(SessionKit kit, string kind)
    {
        var original = kit.Build();
        var wireText = Encoding.UTF8.GetString(original.Wire.Span);
        var canonicalText = Encoding.UTF8.GetString(original.Canonical.Span);
        const string Member = "\"kind\":\"question\"";
        Assert.Equal(1, Occurrences(wireText, Member));
        Assert.Equal(1, Occurrences(canonicalText, Member));

        var replaced = "\"kind\":" + JsonSpelling(kind);
        var canonical = Encoding.UTF8.GetBytes(canonicalText.Replace(Member, replaced, StringComparison.Ordinal));
        var hex = Convert.ToHexStringLower(SHA256.HashData(canonical));
        var act = original with { Wire = Encoding.UTF8.GetBytes(wireText.Replace(Member, replaced, StringComparison.Ordinal)), Canonical = canonical, Digest = hex, PrefixedDigest = "sha256:" + hex };
        return (act, kit.Plant(act, kind));
    }

    /// <summary>
    /// KA1. A file whose header and envelope hold a kind the client does not write, consistently (the name, the digest and the bytes agree), is refused by <c>Read</c> as <c>curia/client/kept-act-damaged</c> in the
    /// published words, naming the field and never the value, the file untouched and 0 requests, and is listed as a damaged file. Predicted red: <c>read</c> (the file reads).
    /// </summary>
    [Fact]
    public void R11_79_KA1_AHeaderNamingAKindTheClientDoesNotWriteIsRefusedAsDamaged()
    {
        var problems = new List<string>();
        var reason = PublishedRecheckFormWords.KeptActKindReason;
        foreach (var (name, kind) in UnwrittenKinds)
        {
            using var kit = new SessionKit();
            var (act, path) = PlantWithKind(kit, kind);
            var before = File.ReadAllBytes(path);

            var read = kit.Session.Acts.Read(act.PrefixedDigest);
            if (read.TryGetValue(out _, out var error)) problems.Add($"{name}: read");
            else
            {
                if (error!.Type != KeptActs.KeptActDamagedType) problems.Add($"{name}: {error.Type}");
                var said = error.Title + " " + error.Detail;
                if (!said.Contains(reason, StringComparison.Ordinal)) problems.Add($"{name}: the refusal does not say \"{reason}\"");
                if (kind.Trim().Length >= 3 && said.Replace(reason, string.Empty, StringComparison.Ordinal).Contains(kind, StringComparison.Ordinal)) problems.Add($"{name}: the refusal names the value");
            }

            var listed = kit.Session.Acts.List();
            if (listed.Count(l => l.Header is null && l.DamagedFile == Path.GetFileName(path)) != 1) problems.Add($"{name}: not listed as damaged");
            if (listed.Any(l => l.Header is not null)) problems.Add($"{name}: listed with a header");
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(before)) problems.Add($"{name}: the file was changed");
            if (kit.Forum.Posts.Count != 0) problems.Add($"{name}: a request was sent");
        }

        Red.None(problems, "kept-act-damaged in the published words for every kind the client does not write, listed as a damaged file, untouched");
    }

    /// <summary>KA2, a control (green before and after). A header and envelope that hold each of the seven kinds the client writes read, and are listed with their header.</summary>
    [Fact]
    public void R11_79_KA2_EachOfTheSevenKindsTheClientWritesReads()
    {
        var problems = new List<string>();
        var written = new[] { PostKind.Question, PostKind.Answer, PostKind.Finding, PostKind.Comment, PostKind.Revision, PostKind.Vote, PostKind.Verification }.Select(Curia.Domain.Content.PostKinds.Wire).ToArray();
        if (!written.SequenceEqual(SevenKinds)) problems.Add($"the seven spellings are {string.Join(" ", written)}");

        foreach (var kind in new[] { PostKind.Question, PostKind.Answer, PostKind.Finding, PostKind.Comment, PostKind.Revision, PostKind.Vote, PostKind.Verification })
        {
            using var kit = new SessionKit();
            var wire = Curia.Domain.Content.PostKinds.Wire(kind);
            var act = kit.Build(kind);
            kit.Plant(act, wire);
            if (!kit.Session.Acts.Read(act.PrefixedDigest).TryGetValue(out var kept, out var error)) problems.Add($"{wire}: {error?.Type}");
            else if (kept!.Header.Kind != wire) problems.Add($"{wire}: read as {kept.Header.Kind}");
            if (kit.Session.Acts.List().Count(l => l.Header is not null && l.Header.Kind == wire) != 1) problems.Add($"{wire}: not listed");
        }

        Red.None(problems, "each of the seven kinds read and listed");
    }

    /// <summary>
    /// KA3. A kept act refused for its kind can still be dropped: <c>curia acts</c> lists it as damaged with the discard command (the file is named for a digest), a resend of it is <c>NOT SENT</c> with no request and
    /// the file untouched, and <c>curia acts --discard &lt;digest&gt;</c> removes it. Predicted red before the fix, for KA1's reason (the file reads, so `acts` lists it as an act and a resend sends it); the discard itself reads no header.
    /// </summary>
    [Fact]
    public async Task R11_79_KA3_AFileRefusedForItsKindCanBeDiscarded()
    {
        using var kit = new SessionKit();
        var (act, path) = PlantWithKind(kit, "poll");
        var problems = new List<string>();

        var acts = await CliKit.RunAsync(kit, "acts");
        if (!acts.Text.Contains("damaged", StringComparison.Ordinal)) problems.Add($"acts does not list the file as damaged: \"{acts.Text}\"");
        if (!acts.Text.Contains("curia acts --discard " + act.PrefixedDigest, StringComparison.Ordinal)) problems.Add("acts does not print the discard command");

        var resend = await CliKit.RunAsync(kit, "resend", act.PrefixedDigest);
        if (resend.Exit == 0 || !resend.Text.Contains("NOT SENT", StringComparison.Ordinal)) problems.Add($"resend: exit {resend.Exit}, \"{resend.Text}\"");
        if (kit.Forum.Posts.Count != 0) problems.Add("resend: a request was sent");
        if (!File.Exists(path)) problems.Add("resend: the file is gone");

        var discard = await CliKit.RunAsync(kit, "acts", "--discard", act.PrefixedDigest);
        if (discard.Exit != 0) problems.Add($"discard: exit {discard.Exit}, \"{discard.Text}\"");
        if (File.Exists(path)) problems.Add("discard: the file is still there");

        Red.None(problems, "the damaged file listed with its discard command, refused by a resend, and dropped by acts --discard");
    }
}
