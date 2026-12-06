using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Client.Cli;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// LIM10 to LIM12 (errata G105, Amendment 2): the limit page says what the client did, by the call it made and never by the answer's body, and the page's claim is held against the profile's files after the run
/// (LIM10); the kept-act page avoids ASA51's forbidden phrases, the no-sign page carries its clause and the rotation page names <c>curia keys</c> exactly once (LIM11); and with no <c>Retry-After</c> the page prints no
/// figure as a wait (LIM12). The clauses are read from the errata (<see cref="PublishedLimitWords"/>), never from <c>LimitWording</c>.
/// </summary>
[Collection("console")]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Each kit is a using declaration; the analyzer loses the ownership across the awaits.")]
public sealed class LimitRecordingTests
{
    private const string KeyActType = "curia/keys/rotation-budget-exhausted";
    private static string Fold(string text) => CliRun.Fold(text);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpResponseMessage Limit(string kind, string? retryAfter)
    {
        var response = kind switch
        {
            "edge" => ScriptedForum.Json(429, """{"type":"curia/edge/rate-limited","title":"Too many requests","detail":"slow down"}"""),
            "typeless" => new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("upstream said no", Encoding.UTF8, "text/plain") },
            "token" => ScriptedForum.Json(429, """{"error":"temporarily_unavailable","error_description":"Too many token requests from this address; retry shortly"}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        if (retryAfter is not null) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }

    /// <summary>One run of a shape: the page, the files that remain, and which clause the files say the page owes.</summary>
    private sealed record Page(string Shape, string Text, string Owed, int Kept, string Profile);

    private static async Task<List<Page>> PagesAsync(string? retryAfter)
    {
        var pages = new List<Page>();
        foreach (var kind in new[] { "edge", "typeless" })
        {
            using var ask = new SessionKit();
            ask.Forum.OnPost = (_, _, _) => Task.FromResult(Limit(kind, retryAfter));
            var run = await CliKit.RunAsync(ask, "ask", "--board", "b", "--title", "A title?", "--body", "A body.");
            pages.Add(new Page($"a signed ask, {kind} 429", run.Text, ask.KeptFiles().Length > 0 ? "KeptAct" : "NoSign", ask.KeptFiles().Length, string.Empty));
        }

        using (var token = new SessionKit())
        {
            token.Forum.OnToken = () => Limit("token", retryAfter);
            var run = await CliKit.RunAsync(token, "ask", "--board", "b", "--title", "A title?", "--body", "A body.");
            pages.Add(new Page("an ask whose token fetch was limited", run.Text, token.KeptFiles().Length > 0 ? "KeptAct" : "NoSign", token.KeptFiles().Length, string.Empty));
        }

        using (var read = new SessionKit())
        {
            read.Forum.OnOther = (_, _) => Task.FromResult(Limit("edge", retryAfter));
            var run = await CliKit.RunAsync(read, "search", "needle");
            pages.Add(new Page("a search", run.Text, read.KeptFiles().Length > 0 ? "KeptAct" : "NoSign", read.KeptFiles().Length, string.Empty));
        }

        using (var rig = KeyActRig.Create())
        {
            var response = (HttpStatusCode.TooManyRequests, KeyActDouble.Problem(KeyActType, "The identity has made the most rotations it may in a day"));
            rig.Double.LifecycleAnswers.Enqueue(response);
            var before = rig.Fingerprint();
            var run = await KeyActRig.CaptureAsync(() => Program.RotateKeyAsync(rig.Client, rig.Session, rig.Agent, rig.Store, null, Ct));
            var unchanged = rig.Fingerprint() == before && rig.Profile().Pending.Length == 0;
            pages.Add(new Page("a rotation", Fold(run.Stdout + " " + run.Stderr), unchanged ? "KeyAct" : "KeptAct", unchanged ? 0 : 1, rig.Fingerprint()));
        }

        return pages;
    }

    /// <summary>
    /// LIM10. After each shape's command the page carries the clause the profile's files call for, and only that one: a kept act file means the signed-act clause, a rotation that left the profile as it was means the
    /// key-act clause, and no file means the no-sign clause. A typeless <c>429</c> is the row that tells the call from the body.
    /// </summary>
    [Fact]
    public async Task R10_108_LIM10_ThePagesRecordingClauseIsTheProfilesState()
    {
        var problems = new List<string>();
        foreach (var page in await PagesAsync("1"))
        {
            foreach (var shape in new[] { "NoSign", "KeptAct", "KeyAct" })
            {
                var clause = Fold(PublishedLimitWords.Recording(shape)).Trim();
                var present = page.Text.Contains(clause, StringComparison.Ordinal);
                if (present != string.Equals(shape, page.Owed, StringComparison.Ordinal))
                    problems.Add($"{page.Shape}: the {shape} clause is {(present ? "present" : "absent")} and the files ({page.Kept} kept) owe the {page.Owed} clause");
            }
        }

        Red.None(problems, "the one clause the files call for, on every shape");
    }

    /// <summary>
    /// LIM11. The kept-act page says neither "nothing was recorded" nor "nothing was stored" (ASA51's forbidden phrases), the no-sign pages carry the no-sign clause, and the rotation page contains
    /// <c>curia keys</c> exactly once and does not tell the agent to run the act again.
    /// </summary>
    [Fact]
    public async Task R10_108_LIM11_TheClausesTextAndTheForbiddenPhrases()
    {
        var problems = new List<string>();
        foreach (var page in await PagesAsync("1"))
        {
            if (page.Owed == "KeptAct")
                foreach (var phrase in new[] { "nothing was recorded", "nothing was stored" })
                    if (page.Text.Contains(phrase, StringComparison.OrdinalIgnoreCase)) problems.Add($"{page.Shape}: says \"{phrase}\"");

            if (page.Owed == "NoSign" && !page.Text.Contains(Fold(PublishedLimitWords.Recording("NoSign")).Trim(), StringComparison.Ordinal)) problems.Add($"{page.Shape}: no no-sign clause");

            if (page.Owed == "KeyAct")
            {
                var keys = Regex.Count(page.Text, "curia keys", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                if (keys != 1) problems.Add($"{page.Shape}: `curia keys` occurs {keys} times");
                if (page.Text.Contains("curia rotate", StringComparison.Ordinal)) problems.Add($"{page.Shape}: names `curia rotate`");
            }
        }

        Red.None(problems, "no forbidden phrase on a kept act; the no-sign clause; `curia keys` once on a rotation");
    }

    /// <summary>LIM12. With no <c>Retry-After</c> the page prints no figure as a wait: the none-stated clause is there, nothing says "asked for a wait" or "seconds", and the key-act page says the budget is a rolling window of 24 hours.</summary>
    [Fact]
    public async Task R10_108_LIM12_NoHeaderPrintsNoInventedWait()
    {
        var problems = new List<string>();
        foreach (var page in await PagesAsync(null))
        {
            var type = page.Shape == "a rotation" ? KeyActType : "curia/edge/rate-limited";
            var none = Fold(PublishedLimitWords.Wait(null, type)).Trim();
            if (!page.Text.Contains(none, StringComparison.Ordinal)) problems.Add($"{page.Shape}: no \"{none}\"");
            if (page.Text.Contains("asked for a wait", StringComparison.Ordinal) || page.Text.Contains("seconds", StringComparison.OrdinalIgnoreCase)) problems.Add($"{page.Shape}: a wait or a figure of seconds is stated");
            // The none-stated clause is the errata's own words and may name R7.23's window (24 hours); a figure after the wait words anywhere else is an invented wait.
            if (Regex.IsMatch(page.Text.Replace(none, string.Empty, StringComparison.Ordinal), @"(wait|try again)[^.]*\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2))) problems.Add($"{page.Shape}: a figure follows the wait words");
        }

        Red.None(problems, "the none-stated clause and no figure");
    }
}
