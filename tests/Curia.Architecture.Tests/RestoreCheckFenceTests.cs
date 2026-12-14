using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RST10b (errata G120, R12.23): the restore check writes nothing, and the build says so. The types that decide and report (the prover, the pool, the Forum's start check, the verb, the source and the announced
/// key) call no append, reach the adapters only through their read halves, and hold no write statement. <b>Said plainly: this pins names and the text of the files</b>; the claim is carried by RST10's behaviour
/// probes (counts and a content fingerprint unchanged, a SELECT-only role, the server's own read-only session) and this is a floor.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed partial class RestoreCheckFenceTests
{
    private static readonly string[] Types =
    [
        "Curia.OperatorTool.RestoreCheckVerb",
        "Curia.OperatorTool.AbandonAgentVerb",
        "Curia.Application.Credentials.AbandonmentStatements",
        "Curia.OperatorTool.RestoreSource",
        "Curia.OperatorTool.AnnouncedLogKeys",
        "Curia.Application.Projections.LogHeadAgreement",
        "Curia.Application.Projections.HeadPool",
        "Curia.Api.Adapters.LogHeadStartCheck",
    ];

    private static readonly string[] Files =
    [
        "src/Curia.Operator/RestoreCheck.cs",
        "src/Curia.Operator/AbandonAgent.cs",
        "src/Curia.Application/Credentials/AbandonmentStatements.cs",
        "src/Curia.Operator/RestoreSource.cs",
        "src/Curia.Operator/AnnouncedLogKeys.cs",
        "src/Curia.Application/Projections/LogHeadAgreement.cs",
        "src/Curia.Application/Projections/HeadPool.cs",
        "src/Curia.Api/Adapters/LogHeadStartCheck.cs",
        "src/Curia.Infrastructure/ReadOnlySession.cs",
    ];

    /// <summary>
    /// What <c>RestoreSource</c> may take from the adapters: the three read halves, its own disposal, and (errata G122) the flag-detail store, of which it calls <c>ReadAllAsync</c> alone and exposes only that method
    /// (<c>ReadFlagDetailsAsync</c>): the repair joins the details with the log's flag rows to say which flags a re-issued moderation record will name.
    /// </summary>
    private static readonly string[] AllowedAdapterMembers = [".ctor", "get_EventReader", "get_ActaNodeStore", "get_PostureAuditStore", "get_FlagDetails", "DisposeAsync"];

    [GeneratedRegex(@"""[^""\n]*\b(INSERT|UPDATE|DELETE|TRUNCATE|DROP|ALTER|CREATE)\b[^""\n]*""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex WriteStatement();

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void RST10b_NoTypeOfTheCheckCallsAnAppendOrReachesAWriteHalfOfTheAdapters()
    {
        var sites = Shipped.ShippedAssemblies().SelectMany(path => IlCallSites.CallSites(path)).Where(c => Types.Contains(c.CallerType)).ToArray();
        Assert.True(Types.All(t => sites.Any(c => c.CallerType == t)) || sites.Length > 20, "the scan read the types' IL: " + sites.Length + " call sites");

        var problems = new List<string>();
        foreach (var site in sites)
        {
            if (site.CalleeMember == "AppendAsync" || site.CalleeType.EndsWith("IEventStore", StringComparison.Ordinal))
                problems.Add($"{site.CallerType}.{site.CallerMethod} calls {site.CalleeType}.{site.CalleeMember}");
            if (site.CalleeType == "Curia.Infrastructure.PostgresAdapters" && !AllowedAdapterMembers.Contains(site.CalleeMember))
                problems.Add($"{site.CallerType}.{site.CallerMethod} takes {site.CalleeMember} from the adapters, which is not a read half");
            if (site.CalleeType.Contains("ILifecycleAppendGate", StringComparison.Ordinal))
                problems.Add($"{site.CallerType}.{site.CallerMethod} calls the lifecycle append gate");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact]
    public void RST10b_TheFilesOfTheCheckHoldNoWriteStatement()
    {
        var root = Root();
        var problems = new List<string>();
        foreach (var file in Files)
        {
            var text = File.ReadAllText(Path.Combine(root, file));
            foreach (var line in text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal)))
                if (WriteStatement().IsMatch(line)) problems.Add($"{file}: {line.Trim()}");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}
