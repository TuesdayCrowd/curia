using System.Text.Json;
using Curia.Api.Adapters;
using Curia.Api.Issuer;
using Curia.AuthN;
using Curia.AuthN.Ports;
using Curia.Application.Credentials;
using Curia.Application.Ingest;
using Curia.Application.Moderation;
using Curia.Application.Ports;
using Curia.Application.Retrieval;
using Curia.Domain.Search;
using Curia.Application.Projections;
using Curia.Canon.Jws;
using Curia.Canon.Unicode;
using Curia.Canon.Sodium;
using Curia.Domain;
using Curia.Domain.Authorization;
using Curia.Domain.Content;
using Curia.Domain.Primitives;
using Curia.Infrastructure;
using Curia.Infrastructure.Embedder;
using Curia.Infrastructure.Lifecycle;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Curia.Api;

/// <summary>
/// The composition root, and the only place adapters are wired into ports.
///
/// <para><b>How a caller is authenticated here, and what that does and does not give.</b> The
/// principal is <i>not</i> taken from a header. It is the envelope's <c>author</c>, and it counts
/// as authenticated only because the detached signature over the canonical bytes verifies against
/// the key the Registrar has registered <i>to that agent</i>, valid at <c>server_ts</c>. An agent
/// that does not hold the private key cannot produce that, so authorship is established
/// cryptographically rather than asserted.</para>
///
/// <para>What that does <b>not</b> yet give is §5's transport: <c>private_key_jwt</c> exchanged
/// for short-lived DPoP-bound access tokens, and the edge PEP that validates them (R7.1's PEP-1).
/// So this host currently enforces R7.1's <i>service-local</i> PEP only -- the PDP is consulted
/// per request (R7.13) with a tier computed from live posture (R7.7) -- and read endpoints are
/// anonymous, which Table 10 permits and R7.6 requires be an explicit allow rather than an absent
/// check. The Issuer and the edge gateway are the next increment; until they exist this is stated
/// plainly rather than implied to be complete.</para>
/// </summary>
/// <remarks>
/// Not <see langword="static"/>, because <c>WebApplicationFactory&lt;T&gt;</c> needs a
/// non-static entry-point type to host. That constraint is worth accepting: it is what lets
/// <c>Curia.Api.Tests</c> run the <i>real</i> composition root in process rather than a
/// re-creation of it, and a re-creation is the version of an end-to-end test that passes while
/// the deployed wiring is wrong.
/// </remarks>
public sealed class Program
{
    private Program()
    {
    }

    private const string DedupeWords = "Curia:Retrieval:Dedupe thresholds must be numbers in [0, 1] with AnnotateCosine at or below RefuseCosine (R8.21, R11.130).";

    /// <summary>R8.21: a row's thresholds with the configuration's overrides laid over them, or the host stops at startup, with the slug (errata G10).</summary>
    private static DuplicateThresholds ConfiguredThresholds(IConfigurationSection section, DuplicateThresholds row)
    {
        DuplicateThresholds thresholds;
        try
        {
            thresholds = new DuplicateThresholds(
                section.GetValue("RefuseCosine", row.RefuseCosine),
                section.GetValue("RefuseLexicalOverlap", row.RefuseOverlap),
                section.GetValue("AnnotateCosine", row.AnnotateCosine));
        }
        catch (InvalidOperationException)
        {
            // The binder's message quotes the value it could not convert; the refusal is the site's own words (R11.130).
            throw new StartRefusedException(DedupeWords);
        }

        return thresholds.IsValid
            ? thresholds
            : throw new StartRefusedException(DedupeWords);
    }

    /// <summary>
    /// Errata G99, R11.130: a refused start is one line on standard error and the exit code 78, and nothing else; a fault is left alone and keeps its exception. Only <see cref="StartRefusedException"/> is
    /// answered, whether <see cref="Build"/> or a hosted service's start threw it (the host rethrows it as the type it was). It is answered as the process's unhandled-exception event and not by a
    /// <c>catch</c> here, because a test host (<c>WebApplicationFactory</c>) runs this entry point in-process and must receive the refusal as an exception: a catch would swallow it and a start that
    /// was refused would look started. An event no test host raises for an exception it handles is the same behaviour in a real process (the exception is unhandled there) and none in a test.
    /// </summary>
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException -= AnswerARefusedStart;
        AppDomain.CurrentDomain.UnhandledException += AnswerARefusedStart;
        var builder = WebApplication.CreateBuilder(args);
        var app = Build(builder);
        app.Run();
    }

    private static void AnswerARefusedStart(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is not StartRefusedException refusal) return;
        Console.Error.WriteLine($"{StartRefusedException.Prefix} {refusal.Message.ReplaceLineEndings(" ")}");
        Environment.Exit(StartRefusedException.ExitCode);
    }

    /// <summary>The issuer key from its PEM, or a refusal in the site's own words: <c>IssuerSigningKey.FromPem</c>'s library exceptions are caught and none of their text is kept (R11.130).</summary>
    private static IssuerSigningKey ReadIssuerKey(string pem)
    {
        try
        {
            return IssuerSigningKey.FromPem(pem);
        }
        catch (Exception e) when (e is ArgumentException or System.Security.Cryptography.CryptographicException or InvalidOperationException or FormatException)
        {
            throw new StartRefusedException(
                "Curia:IssuerSigningKeyPem (or CURIA_ISSUER_SIGNING_KEY_PEM) is not a PEM-encoded ECDSA P-256 private key (ES256 is P-256 and nothing else; R11.130). " +
                "Generate one with `openssl ecparam -genkey -name prime256v1 -noout | openssl pkcs8 -topk8 -nocrypt`.");
        }
    }

    /// <summary>Separated from <see cref="Main"/> so tests can host the same wiring in-process. <paramref name="nfc"/> is the normalizer the host check asks about (R11.182): the runtime's own unless a test says.</summary>
    public static WebApplication Build(WebApplicationBuilder builder, Func<string, string>? nfc = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Errata G164, R11.182: the signed bytes are normalized by the host's ICU library. First, so that this line is the one printed and nothing is read on a host that cannot keep them.
        if (!HostNormalization.ComposesUnicode16(nfc))
            throw new StartRefusedException($"{HostNormalization.Code}: {HostNormalization.ForumRefusal}");

        // R11.130: the host logs a hosted service's failed start at Critical, with its stack, before it reaches Main: the same words twice and a stack for a refusal. That one category is silenced; a fault's
        // stack still reaches the operator through the unhandled exception on standard error, and a check's own Error line (7014, 7018...) is another category and stays.
        builder.Logging.AddFilter("Microsoft.Extensions.Hosting.Internal.Host", LogLevel.None);

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IAuthorizationAlertSink, LoggingAlertSink>();

        // The crypto adapters, alg-keyed. DetachedJws treats this dictionary as its allow-list, so
        // an algorithm absent here is rejected before any adapter is reached (R6.20's spirit: the
        // set of acceptable algorithms is a decision, not whatever the library happens to support).
        builder.Services.AddSingleton<IReadOnlyDictionary<string, IContentVerifier>>(_ =>
            new Dictionary<string, IContentVerifier>(StringComparer.Ordinal)
            {
                ["EdDSA"] = new Ed25519Adapter(),
                ["ES256"] = new Es256Adapter(),
            });

        // The event store is Postgres, always. There is deliberately no in-memory production
        // adapter to fall back on: R11.6 makes append-only a property of the database *grant*
        // (INSERT and SELECT only, UPDATE and DELETE revoked), and an in-memory store cannot
        // carry that guarantee. A Forum running without it would look identical and be a
        // different system. The connection string is required; startup fails loudly without one
        // rather than quietly starting something that cannot keep its own promises.
        //
        // The same data source also serves db/0002's operational tables -- the replay cache, the
        // DPoP nonces, and the Registrar's key store. Same database, different grants and a
        // different migration, because those tables are not the system of record and legitimately
        // need UPDATE and DELETE; 0002's header states the distinction at length so that a reader
        // who knows R11.6 finds the answer where the grants are rather than having to reason it
        // out from the code.
        builder.Services.AddSingleton(sp =>
        {
            var connectionString = builder.Configuration.GetConnectionString("Events")
                ?? Environment.GetEnvironmentVariable("CURIA_EVENTS_POSTGRES")
                ?? throw new StartRefusedException(
                    "No events database configured. Set ConnectionStrings:Events or " +
                    "CURIA_EVENTS_POSTGRES. The Forum does not run without one: R11.6's " +
                    "append-only guarantee is a database grant, not application code.");

            return new PostgresAdapters(connectionString, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILifecycleAppendGate>());
        });

        // R4.38 (add.): the lifecycle guard's gate, built by its one public factory over the approval
        // record embedded in the build (lock 1) and the opt-in Curia:Lifecycle:Enabled (lock 2). An opt-in
        // that does not parse, enables rotation or retirement without compromise, or names a kind the
        // record does not approve stops the host at startup, by name: resolved below, before the host
        // runs, so a refusal is never logged and continued past.
        builder.Services.AddSingleton<ILifecycleAppendGate>(_ =>
            EmbeddedLifecycleAppendGate.FromEmbedded(builder.Configuration["Curia:Lifecycle:Enabled"]).Match(
                gate => gate,
                error => throw new StartRefusedException(
                    $"Curia:Lifecycle:Enabled is refused ({error.Type}: {error.Title}; {error.Detail}). " +
                    "The lifecycle guard is on until the owner lifts it (R4.38 (add.)); the opt-in is none " +
                    "until then.")));

        // The Registrar's key store, satisfying three ports from one table (see
        // PostgresAgentKeyStore's remarks: Curia.Application and Curia.AuthN cannot see each
        // other, so each declares the capability it needs and the composition root -- here --
        // satisfies all of them). No TimeProvider: R6.31 evaluates key validity at the caller's
        // server_ts, so this adapter has no business knowing what time it is.
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().AgentKeys);
        builder.Services.AddSingleton<IAuthorKeyRegistry>(sp => sp.GetRequiredService<PostgresAgentKeyStore>());

        // R4.35 (errata G16): every key the Forum honours is a key the event log binds. Ingest, the
        // token endpoint and the key set all read through this one rule; the store alone answers
        // only enrollment, whose own rule (R4.31) reads the log's binding itself.
        builder.Services.AddSingleton(sp => new LifecycleVerifier(sp.GetRequiredService<IReadOnlyDictionary<string, IContentVerifier>>()));
        builder.Services.AddSingleton(sp => new LogBoundKeys(
            sp.GetRequiredService<PostgresAgentKeyStore>(),
            sp.GetRequiredService<PostgresAgentKeyStore>(),
            sp.GetRequiredService<IEventReader>(),
            sp.GetRequiredService<LifecycleVerifier>()));
        builder.Services.AddSingleton<IAuthorKeyResolver>(sp => sp.GetRequiredService<LogBoundKeys>());
        builder.Services.AddSingleton<ILiveKeyResolver>(sp => sp.GetRequiredService<LogBoundKeys>());
        builder.Services.AddSingleton<IAgentKeyResolver>(sp => new StoredAgentKeyResolver(sp.GetRequiredService<LogBoundKeys>()));
        builder.Services.AddSingleton<IAgentKeyLiveness>(sp => new LogKeyLiveness(sp.GetRequiredService<LogBoundKeys>()));

        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().EventStore);

        // The read half, registered separately and resolving to the same instance. CS-15: a
        // component typed to IEventReader has no member that reaches the store's write surface, so
        // the read endpoints cannot append even by accident -- the compiler enforces that, not a
        // review convention. Registering it is what lets them ask for the narrower type.
        builder.Services.AddSingleton<IEventReader>(sp => sp.GetRequiredService<IEventStore>());

        // Errata G87, R11.113: the read a request decides from, the same reader seen through its bounded read (a test that replaces the reader replaces this). A route is handed this, and not a whole-log read.
        builder.Services.AddSingleton<IPositionedEventReader>(sp => sp.GetRequiredService<IEventReader>());

        // R11.71 (errata G52): the one predicate for a fault of a store the Forum owns, behind its port, so the outermost middleware names no driver type.
        builder.Services.AddSingleton<IStoreFaultClassifier, PostgresStoreFaults>();

        // The private half of every flag (R10.62, R11.32). Its own port rather than a member of the
        // event store's, because what it holds must never become an event: R6.51 serves every event.
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().FlagDetails);

        // R7.22, R10.70 (errata G18): one raiser's flags are counted and recorded under one hold.
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().FlagRaiserGate);

        // R8.77 (errata G45): one post's revisions entered one at a time. Registered as the port; the submit route enters it for a revision.
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().RevisionGate);

        // R7.27 (errata G48): one agent's posts and acceptances counted and recorded under one hold. One instance per host, so the queue is one per host.
        // Task 0 seam: registered, entered by no route yet.
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().AgentWriteGate);

        // The vector half of hybrid retrieval (§9.2). The embedder is bge-small-en-v1.5 run by ONNX Runtime
        // (errata G65, R11.91): the Forum has no other embedder and no configuration key that selects one, and
        // the start-up check below stops the host when the model's files or its canaries are not the build's.
        // The index is pgvector through the same adapters object as every other Postgres port; the reconcile
        // brings the index up to the log before the first request and refuses to start without pgvector. The
        // first start under a model id the database has no rows for reindexes the whole log first, with the
        // port closed (about 30 ms a post on the build machine, Task 0 M8): it logs how far it is.
        // TryAdd: a caller of Build that has registered an embedder in code (a test that never reaches the model) keeps it; nothing in configuration can.
        // This door is for an in-process caller of Build and is outside SEM13's fence, which reads the shipped assemblies' IL for a construction of the real embedder and not for who registered first;
        // no configuration value reaches it, and the check below runs only for an embedder that implements IStartupChecked.
        builder.Services.TryAddSingleton(_ => EmbeddingComposition.Create(builder.Configuration[EmbeddingComposition.ConfigurationKey]));
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().VectorIndex);
        builder.Services.AddSingleton(sp => new EmbeddingIndexer(
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<IVectorIndex>()));
        // R8.81, R11.69 (errata G51): the post committed and not indexed is held by digest, post id and sequence, and retried from the log while the Forum is up.
        builder.Services.AddSingleton<IndexBacklog>();
        // R8.83 (errata G54): the state of the check of the log against the index; its first instant is the process's start, from the clock port.
        builder.Services.AddSingleton(sp => new IndexSweep(sp.GetRequiredService<TimeProvider>().GetUtcNow()));
        builder.Services.AddSingleton(sp => new CommittedPostIndexer(
            sp.GetRequiredService<EmbeddingIndexer>(),
            sp.GetRequiredService<IndexBacklog>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IndexSweep>()));
        builder.Services.AddSingleton(sp => new EmbeddingCatchUp(
            sp.GetRequiredService<EmbeddingIndexer>(),
            sp.GetRequiredService<IndexBacklog>(),
            sp.GetRequiredService<IndexSweep>(),
            sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().EventsPositionGrant);
        builder.Services.AddHostedService<EventsSeqWritableCheck>();
        builder.Services.AddHostedService<ReadIndexStartCheck>();
        // Errata G120, R11.147: the log must not contradict its own latest verified head. It precedes the Acta's node check and the reindex (which closes the port), so a refusal is reached before either.
        builder.Services.AddHostedService<LogHeadStartCheck>();

        // Errata G89, R11.120: the Acta's stored subtrees (db/0010). The Forum does not start without the table or with a grant a node could be changed by; it says at every start how many nodes differ and that the table lags.
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().ActaNodes);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().ActaNodeStore);
        builder.Services.AddHostedService<ActaNodesStartCheck>();
        builder.Services.AddHostedService<PostureStartCheck>();

        // Errata G88, R11.114, R11.116: the keyword channel's index (db/0008) is written by the append and rebuilt by an insert-only reconcile; the Forum does not start without its tables, with the build's
        // tokenizer or with a post missing from it. Nothing reads the index in this release.
        builder.Services.AddSingleton(_ => Curia.Infrastructure.Search.ShippedSearchIndexRules.Shipped);
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().SearchIndex);
        builder.Services.AddHostedService<SearchIndexStartService>();
        builder.Services.AddHostedService<EmbeddingReconcileService>();
        builder.Services.AddHostedService<EmbeddingCatchUpService>();
        builder.Services.AddHostedService<LifecycleEntryScan>();
        builder.Services.AddHostedService<OperatorActEntryScan>();

        // R10.2's floors: the published table with configuration laid over it, and R8.21's dedupe
        // thresholds likewise. A surface or level configuration cannot name stops the host here,
        // at startup, with the slug -- a floor that fell back to a default would make a missing
        // decision indistinguishable from a deliberate one (errata G10).
        builder.Services.AddSingleton(_ =>
        {
            var entries = builder.Configuration.GetSection("Curia:Retrieval:Floors").GetChildren()
                .Select(c => new KeyValuePair<string, string?>(c.Key, c.Value));
            return RetrievalFloors.Parse(entries).Match(
                floors => floors,
                // The words are the site's, from the closed set; error.Detail names the configured surface and is not echoed (R11.130).
                _ => throw new StartRefusedException(
                    "Curia:Retrieval:Floors is not usable (R10.2, R11.130). Each entry names a modelled surface (rest-search, mcp-search) and a floor (V0, V1, V2)."));
        });
        // Errata G66, R11.102: the served model's row of retrieval numbers (the near-duplicate thresholds and the vector floor), or none. An id with no row refuses nothing and removes nothing; the Forum says
        // so, and says when a row's thresholds are carried and not derived, once at start (RetrievalRowNote).
        builder.Services.AddSingleton(sp => new ServedRetrievalRow(RetrievalRows.For(sp.GetRequiredService<ITextEmbedder>().Model.Id)));
        builder.Services.AddHostedService<RetrievalRowNote>();
        builder.Services.AddSingleton(sp => new HybridSearch(
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<IVectorIndex>(),
            sp.GetRequiredService<RetrievalFloors>(),
            sp.GetRequiredService<ServedRetrievalRow>().Row));
        // R11.130: the configured thresholds are their own singleton so that Build resolves them at start without building the store behind DuplicateCheck.
        builder.Services.AddSingleton(sp => new ServedDedupeThresholds(
            sp.GetRequiredService<ServedRetrievalRow>().Row?.Thresholds is { } row ? ConfiguredThresholds(builder.Configuration.GetSection("Curia:Retrieval:Dedupe"), row) : null));
        builder.Services.AddSingleton(sp => new DuplicateCheck(
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<IVectorIndex>(),
            sp.GetRequiredService<ServedDedupeThresholds>().Value));

        builder.Services.AddSingleton<IIngestPipeline>(sp => new IngestPipeline(
            sp.GetRequiredService<ILiveKeyResolver>(),
            sp.GetRequiredService<IEventStore>(),
            sp.GetRequiredService<IReadOnlyDictionary<string, IContentVerifier>>(),
            sp.GetRequiredService<TimeProvider>()));

        // The other writer of events, and the only one besides the pipeline: enrollment. R4.21
        // makes credential state a projection of append-only lifecycle events, so an agent's
        // standing -- when it enrolled, whether its owner is verified -- belongs in the same log as
        // its posts rather than in process memory that a restart empties. See EnrollAgent for why
        // this holds IEventStore rather than IEventReader, and why CS-15's phase typing has nothing
        // to say about a write that carries no submitted content.
        builder.Services.AddSingleton(sp => new EnrollAgent(
            sp.GetRequiredService<IEventStore>(),
            sp.GetRequiredService<LifecycleVerifier>(),
            sp.GetRequiredService<TimeProvider>()));

        // The enrollment use case the endpoint calls (R4.31, R4.32; errata G14): the log's binding,
        // then the key store's, then the log's record. The endpoint holds this and nothing that
        // writes keys, so no request writes to the key store except through enrollment's rule.
        builder.Services.AddSingleton(sp => new EnrollIdentity(
            sp.GetRequiredService<IEventReader>(),
            sp.GetRequiredService<IAuthorKeyRegistry>(),
            sp.GetRequiredService<EnrollAgent>(),
            sp.GetRequiredService<LifecycleVerifier>(),
            sp.GetRequiredService<TimeProvider>()));

        // R4.18 (rev.), R4.39: the use cases behind the key routes. Each holds the event store, whose
        // chokepoint asks the lifecycle gate again (R4.38 (add.)); the routes ask it first.
        builder.Services.AddSingleton(sp => new RotateKey(
            sp.GetRequiredService<IEventStore>(),
            sp.GetRequiredService<IAuthorKeyRegistry>(),
            sp.GetRequiredService<LogBoundKeys>(),
            sp.GetRequiredService<IReadOnlyDictionary<string, IContentVerifier>>(),
            sp.GetRequiredService<LifecycleVerifier>(),
            sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(sp => new RetireKey(
            sp.GetRequiredService<IEventStore>(),
            sp.GetRequiredService<LogBoundKeys>(),
            sp.GetRequiredService<IReadOnlyDictionary<string, IContentVerifier>>(),
            sp.GetRequiredService<LifecycleVerifier>(),
            sp.GetRequiredService<TimeProvider>()));

        // R4.30's attestation path (errata G5), reached by no HTTP route: an operator endpoint would
        // need a Table 10 pair that does not exist, and ResourceActionModel reports an unmodelled
        // pair as a failure precisely so nobody invents one to reach a route. Registered so this
        // composition root is the one place that knows how to build it -- the end-to-end tests
        // resolve it from here, and the operator tool builds the same type over the same store.
        builder.Services.AddSingleton(sp => new AttestOwner(
            sp.GetRequiredService<IEventStore>(),
            sp.GetRequiredService<LifecycleVerifier>(),
            sp.GetRequiredService<TimeProvider>()));

        // R10.35's flag path. Holds IEventStore for the reason EnrollAgent does, and the private
        // store because a flag's post, raiser and rationale are never an event (R10.62, R11.32).
        builder.Services.AddSingleton(sp =>
        {
            // R10.94 (errata G57): a flag decided again is logged (5007) with its pass count and nothing else.
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Curia.Api.AppendGuard");
            return new RaiseFlag(
                sp.GetRequiredService<IEventStore>(),
                sp.GetRequiredService<IFlagDetailStore>(),
                sp.GetRequiredService<TimeProvider>(),
                onRedecided: (pass, passes) => AppendGuardLog.Redecided(log, pass, passes));
        });

        // R10.59's writer, reached by no HTTP route: registered so the end-to-end fixture withholds
        // through the same object the operator tool builds, never by hand-building the event.
        builder.Services.AddSingleton(sp => new ApplyModeration(
            sp.GetRequiredService<IEventStore>(),
            sp.GetRequiredService<IFlagDetailStore>(),
            sp.GetRequiredService<LifecycleVerifier>(),
            sp.GetRequiredService<TimeProvider>()));

        // Table 10's answer/accept. Holds IEventStore for the reason EnrollAgent and RaiseFlag do.
        builder.Services.AddSingleton(sp => new AcceptAnswer(
            sp.GetRequiredService<IEventStore>(),
            sp.GetRequiredService<TimeProvider>()));

        // R7.4 (rev.), R7.34: no policy decision outlives a request, so the point is the domain's own, undecorated. The read half of principle P6
        // (fail open on reads) has no implementation while the point is in process (R7.5 (rev.)).
        builder.Services.AddSingleton<IPolicyDecisionPoint>(_ => new DomainPolicyDecisionPoint());

        // §5's transport. The issuer is co-hosted for the prototype (see TokenIssuer's remarks);
        // the resource server verifies what it minted through IssuerKeyResolver, which resolves
        // exactly one kid and refuses every other.
        //
        // The signing key is configured, not generated, and startup fails without one for the
        // same reason it fails without a connection string: a Forum that mints tokens it will
        // stop being able to verify is not a working prototype with a caveat, it is an
        // intermittent outage waiting for its first restart. See IssuerSigningKey for the whole
        // argument, including why this is configuration rather than a fifth database table.
        builder.Services.AddSingleton(_ => ReadIssuerKey(
            builder.Configuration["Curia:IssuerSigningKeyPem"]
            ?? Environment.GetEnvironmentVariable("CURIA_ISSUER_SIGNING_KEY_PEM")
            ?? throw new StartRefusedException(
                "No issuer signing key configured. Set Curia:IssuerSigningKeyPem or " +
                "CURIA_ISSUER_SIGNING_KEY_PEM to a PEM-encoded ECDSA P-256 private key. " +
                "Generate one with `openssl ecparam -genkey -name prime256v1 -noout | " +
                "openssl pkcs8 -topk8 -nocrypt`, and hold it the way R4.20 requires -- " +
                "hardware-backed or an OS secret store, never committed anywhere. The Forum " +
                "does not generate one for you: a per-process key makes every token minted " +
                "before a restart unverifiable after one.")));

        // R11.109 (errata G82): the Forum's one name, read from Curia:PublicOrigin then CURIA_PUBLIC_ORIGIN, refused when absent or not its own canonical form, and the
        // replaced Curia:Issuer and Curia:Audience refused when set. Resolved right after Build, below, so a host with no name never serves a request. The issuer is co-hosted, so
        // iss and aud are both the origin (TokenIssuer's remarks); a split issuer host would need a second setting and none is built.
        // R11.112 (errata G85) is the same resolution's second refusal: a host whose environment is Development and whose origin is not loopback does not start. It is called here, in the one registration, so
        // nothing can obtain an origin without passing it, and before any store or key is read; it reads the host's own environment and no setting (HostingGuard).
        builder.Services.AddSingleton(_ =>
        {
            var origin = PublicOrigin.Read(builder.Configuration).Match(
                origin => origin,
                error => throw new StartRefusedException(error.Detail ?? error.Title));
            return HostingGuard.Check(builder.Environment.EnvironmentName, origin).Match(
                checkedOrigin => checkedOrigin,
                error => throw new StartRefusedException(error.Detail ?? error.Title));
        });

        // R11.128 (errata G95): whether enrolment is open, read from Curia:Enrolment then CURIA_ENROLMENT, absent closed, any other value refused. Resolved right after Build, below, with the origin, so a bad value
        // stops the start before a store or a key is read; the gate (R7.37) and the start line read this singleton and never the configuration.
        builder.Services.AddSingleton(_ => EnrolmentSetting.Read(builder.Configuration).Match(
            setting => setting,
            error => throw new StartRefusedException(error.Detail ?? error.Title)));
        builder.Services.AddHostedService<EnrolmentStartNote>();

        // R11.142 (errata G115): the operator's optional published contact, read from Curia:OperatorContact then CURIA_OPERATOR_CONTACT; absent publishes none, a value outside the form refuses the start.
        builder.Services.AddSingleton(_ => OperatorContactSetting.Read(builder.Configuration).Match(
            setting => setting,
            error => throw new StartRefusedException(error.Detail ?? error.Title)));
        builder.Services.AddHostedService<OperatorContactStartNote>();

        // R5.27 (errata G82): first of all, on every route, before a store is read: a request not addressed to the Forum's name is refused in the Forum's own words.
        // A startup filter, so that it is outside a forwarding middleware registered after it (see HostNotServed.Filter).
        builder.Services.AddSingleton<IStartupFilter>(sp => new HostNotServed.Filter(sp.GetRequiredService<PublicOrigin>()));

        builder.Services.AddSingleton(sp => new TokenIssuer(
            issuer: sp.GetRequiredService<PublicOrigin>().Value,
            audience: sp.GetRequiredService<PublicOrigin>().Value,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IssuerSigningKey>()));

        // R5.15's "shared across all instances of a resource server", and its restart-shaped
        // twin. Both of these were in-process dictionaries; both were therefore security controls
        // that protected one pod. See PostgresReplayCache and PostgresDpopNonceStore.
        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().ReplayCache);

        builder.Services.AddSingleton(sp => sp.GetRequiredService<PostgresAdapters>().DpopNonceStore);

        builder.Services.AddSingleton(sp =>
        {
            var issuer = sp.GetRequiredService<TokenIssuer>();
            return new AccessTokenValidationContext(
                ConfiguredIssuer: issuer.Issuer,
                ResourceServer: issuer.Audience,
                IssuerKeyResolver: new IssuerKeyResolver(issuer.VerificationKey),
                ReplayCache: sp.GetRequiredService<IReplayCache>(),
                VerifiersByAlg: sp.GetRequiredService<IReadOnlyDictionary<string, IContentVerifier>>(),
                Clock: sp.GetRequiredService<TimeProvider>(),
                KeyLiveness: sp.GetRequiredService<IAgentKeyLiveness>(),
                DpopNonceStore: sp.GetRequiredService<IDpopNonceStore>());
        });

        // In Development the binder otherwise throws BadHttpRequestException, and the exception page serves its stack trace as text/plain.
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

        var app = builder.Build();

        // R11.109: the Forum's name, before anything else is checked or served; a missing or malformed value stops the start.
        _ = app.Services.GetRequiredService<PublicOrigin>();

        // R11.128: the enrolment setting, before anything else is read; a value that is neither closed nor open stops the start.
        _ = app.Services.GetRequiredService<EnrolmentSetting>();

        // R11.142: the operator contact, before anything else is read; a value outside the form stops the start.
        _ = app.Services.GetRequiredService<OperatorContactSetting>();

        // Lock 2 at startup: the gate is built now, so a refused opt-in fails the start rather than the
        // first append.
        _ = app.Services.GetRequiredService<ILifecycleAppendGate>();

        // R11.91 (errata G65): the embedding model is verified before the host is returned and so before it listens: both digests, the session and every committed canary.
        // A failure throws, naming the configuration key, the file or the canary; there is no fallback. A host that replaced the embedder (the test fixture's one explicit door) has
        // nothing to check.
        if (app.Services.GetRequiredService<ITextEmbedder>() is IStartupChecked startupChecked)
        {
            try
            {
                startupChecked.Check();
            }
            catch (InvalidOperationException refusal)
            {
                // The check's messages are its own words (the configuration key, the file or the canary, never a path or an exception's message: R11.91); the check is the operator's to fix.
                throw new StartRefusedException(refusal.Message);
            }
        }

        // R11.130 (errata G99): what used to fail at the first request that needed it fails the start. Resolved after the embedding check because the dedupe row is keyed by the served model's id.
        _ = app.Services.GetRequiredService<IssuerSigningKey>();
        _ = app.Services.GetRequiredService<RetrievalFloors>();
        _ = app.Services.GetRequiredService<ServedDedupeThresholds>();

        // R11.71 (errata G52): outermost of the Forum's own middleware, before the status-code pages, so a fault of a store is answered by one rule on
        // every route and in every hosting environment (the developer exception page, which WebApplication adds in Development, sits above this).
        app.UseStoreFaults();
        app.UseUnreadableRequests();
        app.UseBodyBound();
        // R7.37 (errata G95): after routing, so the endpoint is known, and after the body bound, so an oversize declared body is 413; before UseUtf8JsonBodies, which reads the Content-Type header, so that a closed route reads no header first.
        app.UseEnrolmentGate();
        app.UseUtf8JsonBodies();
        TokenEndpoint.Map(app);
        ForumEndpoints.Map(app);
        ActaEndpoints.Map(app);
        return app;
    }
}

/// <summary>
/// The in-process PDP: the published model, evaluated locally. R7.3 makes the engine swappable;
/// a Cedar or Rego adapter replacing this is a one-line composition-root change.
/// </summary>
public sealed class DomainPolicyDecisionPoint : IPolicyDecisionPoint
{
    public ValueTask<Result<AuthorizationDecision>> EvaluateAsync(
        AuthorizationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(AccessPolicy.Decide(request));
    }
}

/// <summary>
/// R7.5's high-severity alert, as a log line. Never throws: it is called from a fallback path, and
/// an alert sink that failed the request it was warning about would turn a degraded read into an
/// outage.
/// </summary>
public sealed partial class LoggingAlertSink(ILogger<LoggingAlertSink> logger) : IAuthorizationAlertSink
{
    public void PolicyDecisionPointUnavailable(
        AuthorizationRequest request, PolicyUnavailabilityOutcome outcome, Exception cause)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The enums are passed through rather than converted to their Table 10 wire spellings
        // here, so the source-generated logger formats them only if the message is actually
        // emitted. The rendered names differ in case from the wire vocabulary ("Thread" rather
        // than "thread"); for an operator reading an alert that is a non-issue, and it is worth
        // the eager work it avoids on a path that runs during an outage.
        Unavailable(logger, cause, outcome, request.Resource, request.Action);
    }

    [LoggerMessage(
        EventId = 7005,
        Level = LogLevel.Critical,
        Message = "PDP unavailable; outcome {Outcome} for {Resource}:{Action} (R7.5)")]
    private static partial void Unavailable(
        ILogger logger,
        Exception cause,
        PolicyUnavailabilityOutcome outcome,
        ResourceKind resource,
        ActionKind action);
}

/// <summary>R11.130: the near-duplicate thresholds this Forum serves with (the row's, with the configuration laid over them), or none; a singleton of its own so the start can resolve them.</summary>
public sealed record ServedDedupeThresholds(DuplicateThresholds? Value);
