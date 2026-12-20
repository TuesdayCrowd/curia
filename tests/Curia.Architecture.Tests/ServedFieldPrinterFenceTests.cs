using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Errata G143 (UB10b, ruling 19): every method of <c>Curia.Client</c>, <c>Curia.Client.Cli</c> and <c>Curia.Mcp</c> that reads a field of a served post a store writer can choose (the board, parent, kind and
/// <c>server_ts</c> of a <c>ProvenancePost</c>, the author and owner of its provenance) is on a named list with a state: <b>Bounded</b> (the method also calls a <c>ServedValue</c> door, read from the IL),
/// <b>VerifiedGated</b> (reads it only after a verified outcome), <b>OwnValue</b> (the reader's own id or an identifier it computed or compared), <b>NotPrinted</b> (reads without printing), or <b>Deferred6b</b> (the browse
/// screens' headers and cards, which print the columns unbounded until stage 6b; the list is asserted to be exactly those two). A reader not on the list fails the build, and so does a row that no longer reads a field.
/// <b>What it cannot see</b> (gate B F8; named in the entry's non-property (f)): it is per method, so a printer added inside a method already listed passes, except that a Bounded row also pins how many times it reads each getter,
/// so an added read changes a number (whether the new read is raw is for the person who updates the pin, and for UB17 over <c>Passage.cs</c>); reflection; a second parse of the response JSON; and the four Deferred6b types, which print unbounded by design.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ServedFieldPrinterFenceTests
{
    private enum State { Bounded, VerifiedGated, OwnValue, NotPrinted, Deferred6b }

    private static readonly (string Type, string Member)[] Getters =
    [
        ("Curia.Client.ProvenancePost", "get_Board"),
        ("Curia.Client.ProvenancePost", "get_Parent"),
        ("Curia.Client.ProvenancePost", "get_Kind"),
        ("Curia.Client.ProvenancePost", "get_ServerTs"),
        ("Curia.Domain.Serving.Provenance", "get_Author"),
        ("Curia.Domain.Serving.Provenance", "get_Owner"),
    ];

    private static readonly string[] DeferredTypes = ["BoardDetail", "BoardModel", "BoardRender", "PassageHeader"];

    private static readonly Dictionary<string, (State State, string Reason)> Rows = new(StringComparer.Ordinal)
    {
        ["Curia.Client.Passage.Render"] = (State.Bounded, "every served value on the frame goes through a ServedValue door"),
        ["Curia.Client.SignatureCheck.Verify"] = (State.Bounded, "reads post.Kind, post.Board and post.Parent to compare them with the signed envelope's; the only place it prints one is the failing detail, through ServedValue.Name(..., whole: false); the author and kid values composed into a detail go through ServedValue.Bounded; the whole detail is cut at 240"),
        ["Curia.Client.TitledIndex.Head"] = (State.Bounded, "the shared first-line head: id, kind and server_ts each in their shape"),
        ["Curia.Client.TitledIndex.Write"] = (State.Bounded, "the parent line goes through ServedValue.PostId"),
        ["Curia.Client.ActaCheck.ReadLoggedPost"] = (State.Bounded, "reads the served kind, board, parent and server_ts to compare them with the log entry's; the only place it prints one is the mismatch sentence, through ServedValue.Name(..., whole: false); the author, compared twice and quoted through ServedValue.Bounded"),
        ["Curia.Client.Cli.Program.InboxAsync"] = (State.Bounded, "a list row's author is capped at 80 (nothing attests it)"),
        ["Curia.Client.Cli.Program.VerifyAsync"] = (State.Bounded, "the author line is whole when the signature verified, capped otherwise"),
        ["Curia.Client.Cli.Program.ReviseRefusal"] = (State.VerifiedGated, "prints the author only after the parent post verified (Program.RevisedDigestAsync refuses first)"),
        ["Curia.Mcp.ForumTools.ReviseAsync"] = (State.VerifiedGated, "prints the author only after the parent's signature verified (the tool answers 'does not verify' first)"),
        ["Curia.Client.AnswerStanding.ListingLine"] = (State.NotPrinted, "reads kind to choose the client's own sentence"),
        ["Curia.Client.Cli.BoardApp.StartAtAsync"] = (State.NotPrinted, "uses the board as a request argument"),
        ["Curia.Client.Cli.BoardModel.Is"] = (State.NotPrinted, "tests the kind"),
        ["Curia.Client.Cli.BoardModel.Questions"] = (State.NotPrinted, "filters by kind"),
        ["Curia.Client.Cli.Program.ReadParentAsync"] = (State.NotPrinted, "tests the kind of the parent it read"),
        ["Curia.Client.Cli.Program.RevisedDigestAsync"] = (State.NotPrinted, "returns the board it read for the next request; prints none of it"),
        ["Curia.Client.Cli.Program.SearchPageAsync"] = (State.NotPrinted, "passes the kind to the count wording"),
        ["Curia.Client.Cli.Program.VerifyAllAsync"] = (State.NotPrinted, "passes the author to the key route"),
        ["Curia.Client.MineWording.StandingLine"] = (State.NotPrinted, "chooses its wording by whether a parent exists"),
        ["Curia.Client.PostVerifier.LifecycleAsync"] = (State.NotPrinted, "passes the author to the key and lifecycle checks (stage 7 owns its lines)"),
        ["Curia.Client.PostVerifier.SignatureAsync"] = (State.NotPrinted, "passes the author to the key route (stage 7 owns its lines)"),
        ["Curia.Client.ProvenancePost.Deconstruct"] = (State.NotPrinted, "a record's generated member"),
        ["Curia.Client.ProvenancePost.PrintMembers"] = (State.NotPrinted, "a record's generated ToString; no printer interpolates a ProvenancePost"),
        ["Curia.Mcp.ForumTools.AcceptedLine"] = (State.NotPrinted, "tests whether the root is a question"),
        ["Curia.Mcp.ForumTools.PassagesAsync"] = (State.NotPrinted, "passes the author to the key route"),
        ["Curia.Mcp.ForumTools.ReadAsync"] = (State.NotPrinted, "follows parent upward as a request argument"),
        ["Curia.Mcp.ForumTools.ReplyAsync"] = (State.NotPrinted, "tests the kind of the post replied to"),
        ["Curia.Client.Cli.BoardDetail.Cards"] = (State.Deferred6b, "the board layout's cards print owner and the other columns unbounded until stage 6b"),
        ["Curia.Client.Cli.BoardDetail.PlaceOf"] = (State.Deferred6b, "the board layout's detail prints the parent unbounded until stage 6b"),
        ["Curia.Client.Cli.PassageHeader.Logical"] = (State.Deferred6b, "the classic screen's header prints owner and the other columns unbounded until stage 6b"),
        ["Curia.Client.Cli.BoardModel.ItemOf"] = (State.Deferred6b, "FOUND BEYOND THE NINE: the board layout's list item carries the author to its painter; with BoardRender, the same 6b surface as BoardDetail"),
        ["Curia.Client.Cli.BoardModel.ThreadOf"] = (State.Deferred6b, "FOUND BEYOND THE NINE: the board layout's thread view carries server_ts to its painter (6b)"),
        ["Curia.Client.Cli.BoardRender.SpecOf"] = (State.Deferred6b, "FOUND BEYOND THE NINE: the board layout's painter prints the author (6b)"),
    };

    /// <summary>
    /// Gate B F8: a Bounded row also pins how many times its method reads each getter (the IL call sites, not the distinct ones), so a read added inside a listed method changes a number and fails by name. What the pin
    /// cannot see: whether a new read is printed raw or through a door (the person who updates the number must look; <c>UncheckedBodyTests.UB17</c> reads <c>Passage.cs</c> line by line for that one file), a read through
    /// reflection, a getter reached through a second parse of the response JSON, or a field copied to a local in a method not on the list and printed from there (the unlisted method fails; the listed one does not).
    /// </summary>
    private static readonly Dictionary<string, string> Pinned = new(StringComparer.Ordinal)
    {
        ["Curia.Client.Passage.Render"] = "get_Author=1,get_Board=1,get_Kind=5,get_Owner=1,get_Parent=1,get_ServerTs=1",
        ["Curia.Client.SignatureCheck.Verify"] = "get_Author=2,get_Board=1,get_Kind=1,get_Parent=1,get_ServerTs=1",
        ["Curia.Client.TitledIndex.Head"] = "get_Kind=1,get_ServerTs=1",
        ["Curia.Client.TitledIndex.Write"] = "get_Kind=2,get_Parent=1",
        ["Curia.Client.ActaCheck.ReadLoggedPost"] = "get_Author=4,get_Board=1,get_Kind=1,get_Parent=1,get_ServerTs=1",
        ["Curia.Client.Cli.Program.InboxAsync"] = "get_Author=2,get_Kind=1",
        ["Curia.Client.Cli.Program.VerifyAsync"] = "get_Author=3",
    };

    [Fact]
    public void UB10b_EveryReaderOfAServedPostsChosenFieldsIsOnTheList()
    {
        var counts = new Dictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
        foreach (var path in Shipped.ShippedAssemblies().Where(p => Path.GetFileName(p) is "Curia.Client.dll" or "curia.dll" or "curia-mcp.dll"))
        {
            foreach (var (callerType, callerMethod, calleeType, calleeMember, count) in IlCallSites.CallSiteCounts(path))
            {
                if (!Getters.Any(g => g.Type == calleeType && g.Member == calleeMember)) continue;
                var key = $"{callerType}.{callerMethod}";
                if (!counts.TryGetValue(key, out var byGetter)) counts[key] = byGetter = new SortedDictionary<string, int>(StringComparer.Ordinal);
                byGetter[calleeMember] = byGetter.GetValueOrDefault(calleeMember) + count;
            }
        }

        var pins = Rows.Where(r => r.Value.State == State.Bounded).Select(r => r.Key).ToList();
        var wrong = pins.Where(k => !counts.TryGetValue(k, out var byGetter) || !Pinned.TryGetValue(k, out var pinned) || pinned != string.Join(",", byGetter.Select(g => $"{g.Key}={g.Value}"))).ToList();
        Assert.True(
            wrong.Count == 0,
            "A Bounded row's pinned reads differ from the IL (a read was added or removed: check that it goes through a ServedValue door, then update the pin):\n"
            + string.Join("\n", wrong.Select(k => $"[\"{k}\"] = \"{(counts.TryGetValue(k, out var byGetter) ? string.Join(",", byGetter.Select(g => $"{g.Key}={g.Value}")) : "(none)")}\"   was \"{Pinned.GetValueOrDefault(k, "(unpinned)")}\"")));

        var found = new SortedDictionary<string, (string Field, bool CallsDoor)>(StringComparer.Ordinal);
        foreach (var path in Shipped.ShippedAssemblies().Where(p => Path.GetFileName(p) is "Curia.Client.dll" or "curia.dll" or "curia-mcp.dll"))
        {
            var sites = IlCallSites.CallSites(path);
            foreach (var (callerType, callerMethod, calleeType, calleeMember) in sites)
            {
                if (!Getters.Any(g => g.Type == calleeType && g.Member == calleeMember)) continue;
                var key = $"{callerType}.{callerMethod}";
                var door = sites.Any(s => s.CallerType == callerType && s.CallerMethod == callerMethod && s.CalleeType == "Curia.Client.ServedValue");
                found[key] = (calleeMember, door);
            }
        }

        Assert.NotEmpty(found);
        var report = string.Join("\n", found.Select(f => $"{f.Key} reads {f.Value.Field}; door={f.Value.CallsDoor}"));
        var unlisted = found.Keys.Where(k => !Rows.ContainsKey(k)).ToList();
        Assert.True(unlisted.Count == 0, "Not on the list:\n" + report);

        var stale = Rows.Keys.Where(k => !found.ContainsKey(k)).ToList();
        Assert.True(stale.Count == 0, "Rows no method reads any more: " + string.Join("; ", stale));

        var notBounded = Rows.Where(r => r.Value.State == State.Bounded && !found[r.Key].CallsDoor).Select(r => r.Key).ToList();
        Assert.True(notBounded.Count == 0, "Rows marked Bounded that call no ServedValue door: " + string.Join("; ", notBounded));

        var deferred = Rows.Where(r => r.Value.State == State.Deferred6b).Select(r => r.Key.Split('.')[^2]).Distinct().Order().ToArray();
        Assert.Equal(DeferredTypes, deferred);
        Assert.All(Rows, r => Assert.False(string.IsNullOrWhiteSpace(r.Value.Reason), r.Key));
    }
}
