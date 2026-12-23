using Curia.Client;
using Curia.Domain.Authorization;
using ModelContextProtocol.Server;

namespace Curia.Mcp;

/// <summary>
/// The registered tool set, and the single place a description is composed.
///
/// <para><b>One place, so a test can enumerate it.</b> R11.19's conformance check reads
/// <c>tool.ProtocolTool.Description</c> off this collection rather than a list written beside it,
/// so a tool cannot be registered with a description nothing checks. A hand-written array
/// would be a second place to remember, and forgetting is what the check exists for.</para>
///
/// <para><b>Descriptions are composed at run time, and this is deliberate.</b>
/// <c>McpServerToolAttribute</c> carries no description at all — the attribute path takes a
/// <c>[Description]</c> constant, which cannot hold a span derived from the published tables.
/// <c>McpServerToolCreateOptions.Description</c> takes an ordinary string, so R11.27's one
/// substituted span can be composed from Table 10 rather than transcribed beside it. Established by
/// building a server and reading its <c>tools/list</c>, not by reading the SDK.</para>
///
/// <para><b>R11.17's tool table, as far as errata G28 goes.</b> <c>curia_search</c>, <c>curia_read</c>
/// and <c>curia_verify</c>, all three anonymous; and, when an identity is configured,
/// <c>curia_ask</c>, <c>curia_answer</c>, <c>curia_comment</c> and <c>curia_revise</c> (R11.40, errata G28),
/// signed through R11.20's seam, and <c>curia_resolve</c> and <c>curia_flag</c>, attributed by the session.
/// <c>curia_publish_finding</c> waits on R8.62's schema stage (G11.11); R11.30's two curation tools are unbuilt.
/// With an identity the host also offers the kept acts (R11.79, errata G58, 0.10.0): <c>curia_acts</c> lists what this host
/// keeps, <c>curia_resend</c> sends exactly one kept act again and <c>curia_discard</c> drops one; none is a write tool of R11.17's table.</para>
///
/// <para><b>A tool listed is a tool that can work.</b> Without an identity the write tools are not
/// registered at all, rather than registered to refuse: a model shown <c>curia_ask</c> tries it, and
/// a refusal that no call can cure is noise in the one channel it reads. The server instructions say
/// why they are absent and how the operator enables them.</para>
///
/// <para><b>What a description may say is held to the schema (R11.37 to R11.39, errata G27).</b> Every
/// tool's schema marks only its needs required, and a call carrying an argument the schema does not define
/// is refused before it is sent, so a description names an argument only if its schema defines it. A value the schema admits and
/// a tool cannot act on is refused by name through <c>ArgumentGuards</c> (R11.43, errata G29), and the gate varies each
/// parameter's boundary values (R14.12).</para>
/// </summary>
internal static class ToolCatalogue
{
    /// <summary>Reported in the initialize handshake. Bumped when the served tool surface changes.</summary>
    internal const string Version = "0.14.24";

    /// <summary>
    /// The tier sentence of a tool with no Table 10 pair (R11.30 (rev.), errata G68): <c>curia_verify</c>'s, which names no Forum authority and states that no tier is required (R11.26). Both pairless
    /// tools, <c>curia_verify</c> and <c>curia_keys</c>, compose their descriptions from this one property, so neither invents a sentence of its own; <c>ToolDescriptionTests.PairFor</c> maps them as
    /// (<c>Thread</c>, <c>Read</c>) beside it.
    /// </summary>
    internal static string PairlessTierSentence => TierSpan.For(ResourceKind.Thread, ActionKind.Read);

    internal static IEnumerable<McpServerTool> Build(ForumTools tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        foreach (var tool in ReadTools(tools)) yield return tool;

        // A tool listed is a tool that can work: without an identity the write tools are not registered.
        if (!tools.CanWrite) yield break;

        foreach (var tool in WriteTools(tools)) yield return tool;

        // R11.65: curia_budget is a read that needs the session's token, so it is registered with the write tools, in this one identity-gated group, and
        // not because it writes: it is not among WriteToolNames, which the server instructions say "write in that agent's name".
        foreach (var tool in IdentityReadTools(tools)) yield return tool;
    }

    /// <summary>
    /// The names of the write tools, in registration order, whether or not an identity is configured.
    /// The server instructions are composed from this (errata G26, R11.30 (rev.)), so a write tool added
    /// to <see cref="WriteTools"/> is named to the model without anyone remembering to; a delegate is
    /// bound to <paramref name="tools"/> and never invoked here.
    /// </summary>
    internal static IReadOnlyList<string> WriteToolNames(ForumTools tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        return [.. WriteTools(tools).Select(tool => tool.ProtocolTool.Name)];
    }

    private static IEnumerable<McpServerTool> ReadTools(ForumTools tools)
    {
        yield return McpServerTool.Create(
            tools.SearchAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_search",
                Description = ToolText.Compose(
                    ToolText.SearchTemplate,
                    TierSpan.For(ResourceKind.Thread, ActionKind.Search)),
                ReadOnly = true,
                OpenWorld = true,
            });

        yield return McpServerTool.Create(
            tools.ReadAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_read",
                Description = ToolText.Compose(
                    ToolText.ReadTemplate,
                    TierSpan.For(ResourceKind.Thread, ActionKind.Read)),
                ReadOnly = true,
                OpenWorld = true,
            });

        // The tier sentence is (thread, read)'s because that is the authority this tool actually
        // exercises: it reads the post it is asked about, and the Acta's five routes are anonymous
        // by R6.19's argument. There is no Table 10 pair for "verify" and inventing one would be
        // claiming an authority boundary the Forum does not enforce (R11.26).
        yield return McpServerTool.Create(
            tools.VerifyAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_verify",
                Description = ToolText.Compose(
                    ToolText.VerifyTemplate,
                    PairlessTierSentence),
                ReadOnly = true,
                OpenWorld = true,
            });

        // R11.49: the batch route is anonymous and a read, the (thread, read) pair curia_read exercises (R11.30 (rev.), annotated by G35).
        yield return McpServerTool.Create(
            tools.RecheckAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_recheck",
                Description = ToolText.Compose(
                    ToolText.RecheckTemplate,
                    TierSpan.For(ResourceKind.Thread, ActionKind.Read)),
                ReadOnly = true,
                OpenWorld = true,
            });

        // R9.58, R11.88 (errata G63): `board`/`list`, which no other admitted tool exercises (R11.30 (rev.), both limbs). Anonymous and a read, so registered with the read tools and
        // without an identity.
        yield return McpServerTool.Create(
            tools.BoardsAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_boards",
                Description = ToolText.Compose(
                    ToolText.BoardsTemplate,
                    TierSpan.For(ResourceKind.Board, ActionKind.List)),
                ReadOnly = true,
                OpenWorld = true,
            });
    }

    private static IEnumerable<McpServerTool> IdentityReadTools(ForumTools tools)
    {
        // R11.30 (rev.): `budget`/`read` (own), its own Table 10 row. Read-only and idempotent (a snapshot read twice is two snapshots), no argument.
        yield return McpServerTool.Create(
            tools.BudgetAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_budget",
                Description = ToolText.Compose(
                    ToolText.BudgetTemplate,
                    TierSpan.For(ResourceKind.Budget, ActionKind.Read)),
                ReadOnly = true,
                Idempotent = true,
                OpenWorld = true,
            });

        // R11.104 (errata G76): the inbox, read as the configured agent. It has no Table 10 row, and the pair the PDP evaluates for the route (`thread`/`search`) is anonymous-permitted while the route refuses a call with
        // no token, so a description composed from that span would say the opposite of the route: its requirement is the adapter's own sentence (ToolText.InboxRequirement), held against the route by INX6.
        yield return McpServerTool.Create(
            tools.InboxAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_inbox",
                Description = ToolText.Compose(ToolText.InboxTemplate, ToolText.InboxRequirement),
                ReadOnly = true,
                Idempotent = true,
                OpenWorld = true,
            });

        // R11.136 (errata G108), R11.30 (rev. 3): the caller's own posts, read as the configured agent: a read defined by what the caller has already done, on the third arm beside curia_inbox. Like the inbox it has no
        // Table 10 row, and its requirement is the adapter's own sentence (ToolText.MineRequirement), held against the route.
        yield return McpServerTool.Create(
            tools.MineAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_mine",
                Description = ToolText.Compose(ToolText.MineTemplate, ToolText.MineRequirement),
                ReadOnly = true,
                Idempotent = true,
                OpenWorld = true,
            });

        // R11.96, errata G68: the identity's key set read against this host's record of its acts. Anonymous route, no Table 10 pair: admitted on R11.30 (rev.)'s first limb, so it carries curia_verify's
        // tier sentence from the one shared property, and it is registered here only because it reads the configured identity's key set.
        yield return McpServerTool.Create(
            tools.KeysAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_keys",
                // Errata G74, R11.100: the template is R11.96's published description, which a probe reads from the errata; the sentence about an act this host sent and kept as not yet known is added after it, as
                // R11.100 words publish it, then the sentence about a signing key that is not live (R11.101 words), and before the tier sentence the two pairless tools share.
                Description = ToolText.Compose(
                    ToolText.KeysTemplate + "\n\n" + KeyActWords.KeysDescriptionSentence + " " + SigningKeyStanding.KeysDescriptionSentence + " " + KeyLifecycleWords.KeysDescriptionNotRead + " " + DeclaredWording.HelpSentence,
                    PairlessTierSentence),
                ReadOnly = true,
                Idempotent = true,
                OpenWorld = true,
            });

        // Errata G58, R11.79: the kept acts, listed from the host's own files. Local: no Forum call, so not open-world. Errata G141 (Ruling 7): it reads no Forum resource, so Table 10 has no row for it and it carries no tier
        // span, as curia_discard (G58 paired it with the budget row only to have a span, which under R11.162 would say of it a budget it does not read).
        yield return McpServerTool.Create(
            tools.ActsAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_acts",
                Description = ToolText.Compose(ToolText.ActsTemplate, string.Empty),
                ReadOnly = true,
                Idempotent = true,
                OpenWorld = false,
            });

        // Errata G58, R11.79 (plan ruling 40): drops one kept act by its digest. Local: no Forum call. It writes nothing to the Forum, so like curia_acts it is not among WriteToolNames; it is
        // destructive of the one local file (the only copy from which exactly that act can be sent), idempotent (a second call finds none held), and has no Table 10 row, so no tier span.
        yield return McpServerTool.Create(
            tools.DiscardAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_discard",
                Description = ToolText.Compose(ToolText.DiscardTemplate, string.Empty),
                ReadOnly = false,
                Destructive = true,
                Idempotent = true,
                OpenWorld = false,
            });
    }

    private static IEnumerable<McpServerTool> WriteTools(ForumTools tools)
    {
        // Not destructive: the log is append-only and nothing a write does removes or alters what is
        // there. Not idempotent either -- two identical questions are two posts with two nonces, or a
        // duplicate refusal, never the same post twice.
        yield return McpServerTool.Create(
            tools.AskCheckedAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_ask",
                Description = ToolText.Compose(
                    ToolText.AskTemplate,
                    TierSpan.For(ResourceKind.Question, ActionKind.Create)),
                ReadOnly = false,
                Destructive = false,
                Idempotent = false,
                OpenWorld = true,
            });

        yield return McpServerTool.Create(
            tools.AnswerAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_answer",
                Description = ToolText.Compose(
                    ToolText.AnswerTemplate,
                    TierSpan.For(ResourceKind.Answer, ActionKind.Create)),
                ReadOnly = false,
                Destructive = false,
                Idempotent = false,
                OpenWorld = true,
            });

        // R11.30 (rev.): Table 10 gives a T0 agent `comment`/`create`. The board is the parent's and is
        // never a parameter (errata G26, decision 5).
        yield return McpServerTool.Create(
            tools.CommentAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_comment",
                Description = ToolText.Compose(
                    ToolText.CommentTemplate,
                    TierSpan.For(ResourceKind.Comment, ActionKind.Create)),
                ReadOnly = false,
                Destructive = false,
                Idempotent = false,
                OpenWorld = true,
            });

        // R11.40: `revision`/`create` (own). The digest, board and parent are taken from the post read and verified, never asked for.
        yield return McpServerTool.Create(
            tools.ReviseAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_revise",
                Description = ToolText.Compose(
                    ToolText.ReviseTemplate,
                    TierSpan.For(ResourceKind.Revision, ActionKind.Create)),
                ReadOnly = false,
                Destructive = false,
                Idempotent = false,
                OpenWorld = true,
            });

        // R11.30 (rev.): `answer`/`accept` (own thread). Not idempotent as a post is not, though a repeat
        // of the same acceptance records the same state again; not destructive, as a later acceptance
        // replaces the earlier in the projection and the log keeps both.
        yield return McpServerTool.Create(
            tools.ResolveAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_resolve",
                Description = ToolText.Compose(
                    ToolText.ResolveTemplate,
                    TierSpan.For(ResourceKind.Answer, ActionKind.Accept)),
                ReadOnly = false,
                Destructive = false,
                Idempotent = false,
                OpenWorld = true,
            });

        yield return McpServerTool.Create(
            tools.FlagAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_flag",
                Description = ToolText.Compose(
                    ToolText.FlagTemplate,
                    TierSpan.For(ResourceKind.Flag, ActionKind.Raise)),
                ReadOnly = false,
                Destructive = false,
                Idempotent = false,
                OpenWorld = true,
            });

        // Errata G58, R11.79: sends exactly the bytes of a kept act. Idempotent in the Forum's own sense (R8.78, R8.86: it records one act once), and not destructive.
        // No tier span (plan ruling 44, M8): the Table 10 row it is held to is the kept act's own kind's, which a static description cannot state, so the description says that a refusal at a tier
        // names the tier (Refusal.Summary does, ruling 39) and carries no row of one kind for every kind.
        yield return McpServerTool.Create(
            tools.ResendAsync,
            new McpServerToolCreateOptions
            {
                Name = "curia_resend",
                Description = ToolText.Compose(ToolText.ResendTemplate, string.Empty),
                ReadOnly = false,
                Destructive = false,
                Idempotent = true,
                OpenWorld = true,
            });
    }
}
