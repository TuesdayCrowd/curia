using System.Collections.Immutable;
using System.Reflection;
using System.Text;

namespace Curia.Infrastructure.Migrations;

/// <summary>
/// The whole forward-only migration set in <c>db/</c>, in order, rendered as one executable
/// script.
///
/// <para>Exists because there is now more than one migration. <see cref="EventStoreSchema"/>
/// knows about <c>0001_create_events.sql</c> specifically and stays that way -- its remarks are
/// about that file's Appendix D provenance and are worth keeping attached to it -- but a
/// consumer provisioning a database wants <i>every</i> migration, applied in numeric order, and
/// a consumer that names them one at a time is a consumer that will one day forget the newest.
/// That is exactly how a test fixture ends up green against a schema no deployment has.</para>
///
/// <para>Order is the file-name order, and the names are listed explicitly rather than
/// discovered by enumerating manifest resources: <see cref="Assembly.GetManifestResourceNames"/>
/// makes no ordering guarantee, and "forward-only, numbered" is a promise about sequence. A new
/// migration is one line here, and forgetting that line fails the Infrastructure tests rather
/// than passing quietly.</para>
/// </summary>
public static class SchemaMigrations
{
    private const string ResourcePrefix = "Curia.Infrastructure.Migrations.";
    private const string PasswordToken = "__CURIA_APP_ROLE_PASSWORD__";

    /// <summary>db/0002: the operational tables (replay cache, DPoP nonces, agent keys) and their
    /// grants. Named because it is the one migration a caller has reason to render on its own --
    /// see Curia.Infrastructure.Tests' per-test schema isolation.</summary>
    public const string OperationalStateFile = "0002_create_operational_state.sql";

    /// <summary>db/0003: pgvector and the post-embedding read model behind hybrid retrieval (§9.2).</summary>
    public const string RetrievalIndexFile = "0003_create_retrieval_index.sql";

    /// <summary>db/0004: the private half of a flag (R10.62, R11.32), under the event table's append-only grant.</summary>
    public const string FlagDetailsFile = "0004_create_flag_details.sql";

    /// <summary>db/0005: UPDATE on <c>agent_keys</c> narrowed to the validity window (R4.32). Rendered beside
    /// <see cref="OperationalStateFile"/> wherever that file is rendered on its own.</summary>
    public const string AgentKeyMaterialFile = "0005_protect_agent_key_material.sql";

    /// <summary>db/0006: <c>INSERT</c> on <c>events</c> narrowed to the columns the Forum supplies; <c>seq</c> is the database's (R11.6 (add.)). Rendered beside
    /// <see cref="EventStoreSchema.FileName"/> wherever that table is built on its own.</summary>
    public const string EventInsertColumnsFile = "0006_events_insert_columns.sql";

    /// <summary>db/0007: the stored leaf hash (<c>events.leaf_hash</c>, its column grant and covering index) and the payload indexes the serving routes read by (errata G87, R6.69).</summary>
    public const string StoredLeafHashFile = "0007_store_leaf_hashes.sql";

    /// <summary>db/0008: the keyword channel's index (<c>search_docs</c>, <c>search_terms</c>, <c>search_index_versions</c>), append-only by grant (errata G88, R11.114).</summary>
    public const string SearchIndexFile = "0008_create_search_index.sql";

    /// <summary>db/0009: the lookups a served page makes by what a post says about another or who wrote it (<c>events_post_parent</c>, <c>events_post_board</c>, <c>events_post_actor</c>, <c>events_post_prev</c>), keyed by md5 so every key is total and bounded (errata G87, fifth part, R11.113 (rev.)).</summary>
    public const string PostIndexesFile = "0009_index_posts_by_parent_and_board.sql";

    /// <summary>db/0010: the Acta's complete subtrees, one row each, written by the append in its own transaction (<c>acta_nodes</c>; errata G89, R6.70, R11.120).</summary>
    public const string StoredActaNodesFile = "0010_store_acta_nodes.sql";

    /// <summary>db/0011: an agent's standing counted (<c>agent_posture</c> and its cursor, <c>events.moderated_author_md5</c> and the lookups the decision reads by; errata G94, R11.125).</summary>
    public const string CountedStandingFile = "0011_count_standing.sql";

    /// <summary>
    /// Every migration file in <c>db/</c>, in the order it must be applied. The names are the
    /// checked-in file names, so a reader comparing this list against a directory listing can
    /// see at a glance whether one is missing.
    /// </summary>
    public static ImmutableArray<string> FileNames { get; } =
    [
        EventStoreSchema.FileName,
        OperationalStateFile,
        RetrievalIndexFile,
        FlagDetailsFile,
        AgentKeyMaterialFile,
        EventInsertColumnsFile,
        StoredLeafHashFile,
        SearchIndexFile,
        PostIndexesFile,
        StoredActaNodesFile,
        CountedStandingFile,
    ];

    /// <summary>
    /// One migration's raw, unrendered template text, read from the embedded resource so it
    /// works regardless of the process's current directory (see
    /// <see cref="EventStoreSchema.LoadTemplate"/> for why embedding rather than reading
    /// <c>db/</c> from disk).
    /// </summary>
    public static string LoadTemplate(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var logicalName = ResourcePrefix + fileName;
        var assembly = typeof(SchemaMigrations).Assembly;
        using var stream = assembly.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{logicalName}' was not found in {assembly.FullName}. " +
                $"Check Curia.Infrastructure.csproj's EmbeddedResource/LogicalName for db/{fileName}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// One migration, rendered with a real role name and -- for the one migration that creates
    /// the role -- a real password.
    ///
    /// <para><paramref name="rolePassword"/> is optional because only
    /// <c>0001_create_events.sql</c> issues <c>CREATE ROLE</c>; every later migration merely
    /// grants to a role that already exists, and demanding a password for one of those would mean
    /// a caller inventing a value that goes nowhere. Omitting it against a template that <i>does</i>
    /// carry the password placeholder is refused rather than silently rendered, because a
    /// <c>CREATE ROLE ... PASSWORD '__CURIA_APP_ROLE_PASSWORD__'</c> that reached Postgres
    /// unsubstituted would create a real, loginable role with a password printed in this
    /// repository.</para>
    /// </summary>
    public static string Render(string fileName, string roleName, string? rolePassword = null)
    {
        var template = LoadTemplate(fileName);

        if (rolePassword is not null)
            return EventStoreSchema.Render(template, roleName, rolePassword);

        if (template.Contains(PasswordToken, StringComparison.Ordinal))
        {
            throw new ArgumentNullException(
                nameof(rolePassword),
                $"Migration '{fileName}' creates the application role and therefore needs a password; " +
                "rendering it without one would leave the placeholder token in executable SQL.");
        }

        // Rendered through the same call the password-carrying path uses, so the role-name
        // validation (a plain lowercase identifier, because it is substituted unquoted) is not
        // duplicated and cannot drift. The password argument is a placeholder this template has
        // no occurrence of, so the substitution is a no-op by construction.
        return EventStoreSchema.Render(template, roleName, "-");
    }

    /// <summary>
    /// Every migration, in order, rendered with a real role name and password and concatenated
    /// into a single script a Postgres connection can execute in one command.
    ///
    /// <para>Concatenated rather than executed one file at a time because the caller that wants
    /// this wants a provisioned database, not a migration runner: applying half the set and
    /// stopping leaves a database that is neither the old shape nor the new one. A real
    /// deployment's migration tool (the scoping document names dbup-postgresql) tracks which
    /// files it has applied and is the right answer once there is a database it must not
    /// re-provision from scratch; this is the right answer for provisioning one from nothing,
    /// which is what every fixture in this solution does.</para>
    /// </summary>
    public static string RenderAll(string roleName, string rolePassword)
    {
        var script = new StringBuilder();
        foreach (var fileName in FileNames)
        {
            // Blank-line separated and named, so a Postgres error message's statement text can
            // be traced back to the file it came from without counting semicolons.
            script.Append("-- >>> ").Append(fileName).Append('\n');
            script.Append(Render(fileName, roleName, rolePassword));
            script.Append("\n\n");
        }

        return script.ToString();
    }
}
