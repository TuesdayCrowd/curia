using System.Diagnostics.CodeAnalysis;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// Trap 353: a test class in <c>Curia.Client.Tests</c> that drives the CLI in process is in the <c>console</c> xUnit collection.
/// The in-process harness sets state for the whole process (<c>CURIA_CLIENT_HOME</c>, <c>Program.HttpClientFactory</c>, the console
/// streams), and <c>[Collection("console")]</c> is what runs such classes one at a time; a class outside it races every class inside.
/// What a class calls is IL, so the fence reads <c>Curia.Client.Tests.dll</c> from its build output with <see cref="IlCallSites"/>
/// (the idiom of <c>LifecycleGateFenceTests</c>; build the solution first; it runs in Release and in Debug). Not covered: the Mcp and Api
/// suites, and a class that reaches the harness through a delegate or reflection (a call this reader does not see).
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ConsoleCollectionFenceTests
{
    private const string TestAssembly = "Curia.Client.Tests";
    private const string CollectionName = "console";

    /// <summary>
    /// The harness's own entry points, by (declaring type, member): what sets the process-wide state, and the one kit method that runs the real
    /// command in a child process (it sets no state here, but a class that drives the CLI that way joins the collection by the convention of
    /// commit 870f2363). Every other carrier is found: a method of the assembly that calls a carrier is a carrier, to a fixpoint.
    /// </summary>
    private static readonly (string Type, string Member)[] Seeds =
    [
        ("System.Console", "SetOut"),
        ("System.Console", "SetError"),
        ("System.Console", "SetIn"),
        ("System.Environment", "SetEnvironmentVariable"),
        ("Curia.Client.Cli.Program", "RunAsync"),
        ("Curia.Client.Cli.Program", "set_HttpClientFactory"),
        ("Curia.Client.Tests.ConsoleCapture", "CaptureAsync"),
        ("Curia.Client.Tests.CliHome", "RunInAsync"),
    ];

    /// <summary>The classes the owner's list names (trap 353, commit 870f2363) and the one that failed in CI: each must be found, and each must carry the attribute.</summary>
    private static readonly string[] KnownClasses =
    [
        "Curia.Client.Tests.OperatorContactFootnoteTests",
        "Curia.Client.Tests.EnrolDifferentIdentifierTests",
        "Curia.Client.Tests.NeverCompletedPagesTests",
        "Curia.Client.Tests.KeyRouteAgentTests",
        "Curia.Client.Tests.MissingKeyWordsTests",
        "Curia.Client.Tests.RefusalOutputTests",
    ];

    /// <summary>The floors: measured when the fence was built (84 classes reach the harness, 40 of them only through a kit), set a little under so that a class removed from the suite does not break it and an unreadable assembly does.</summary>
    private const int MinimumReachingClasses = 80;
    private const int MinimumKitOnlyClasses = 35;

    private sealed record Reach(string Type, string Via, bool Direct, bool Carries);

    /// <summary>The fence: every test class that reaches the harness, directly or through a kit, carries <c>[Collection("console")]</c>. Red names the class and the call that reaches it.</summary>
    [Fact]
    public void Trap353_EveryTestClassThatDrivesTheCliInProcessIsInTheConsoleCollection()
    {
        var outside = Analyse().Where(r => !r.Carries).ToList();

        Assert.True(
            outside.Count == 0,
            "These test classes drive the CLI in process and are not in the console collection (add [Collection(\"console\")], trap 353): "
            + string.Join("; ", outside.Select(r => $"{r.Type} (reaches {r.Via})")));
    }

    /// <summary>Floors: the fence cannot pass by reading nothing. It finds the seeds, the known classes (by name), a count of classes, and classes that reach the harness only through a kit.</summary>
    [Fact]
    public void Trap353_TheFenceFindsTheClassesItIsMeantToHold()
    {
        var reach = Analyse();
        var reaching = reach.Select(r => r.Type).ToHashSet(StringComparer.Ordinal);

        foreach (var known in KnownClasses)
            Assert.Contains(known, reaching);

        Assert.True(reach.Count >= MinimumReachingClasses, $"the fence found {reach.Count} classes that reach the harness; the floor is {MinimumReachingClasses}");
        Assert.True(reach.Count(r => !r.Direct) >= MinimumKitOnlyClasses, $"the fence found {reach.Count(r => !r.Direct)} classes that reach the harness only through a kit; the floor is {MinimumKitOnlyClasses}");
        Assert.Contains(reach, r => r.Direct && r.Via == "Curia.Client.Cli.Program.RunAsync");
        Assert.Contains(reach, r => r.Direct && r.Via == "Curia.Client.Tests.ConsoleCapture.CaptureAsync");
    }

    /// <summary>Each seed (but <c>Console.SetIn</c>, which nothing calls today and which stays a seed so that a first use is held) is called from somewhere in the assembly, so a renamed entry point makes this red and not the fence silent.</summary>
    [Fact]
    public void Trap353_EverySeedIsStillCalledSomewhere()
    {
        var callees = IlCallSites.CallSites(BuiltTestAssembly()).Select(s => (s.CalleeType, s.CalleeMember)).ToHashSet();
        foreach (var seed in Seeds.Where(s => s.Member != "SetIn"))
            Assert.True(callees.Contains(seed), $"nothing in {TestAssembly} calls {seed.Type}.{seed.Member}; the seed list is out of date");
    }

    private static List<Reach> Analyse()
    {
        var path = BuiltTestAssembly();
        var sites = IlCallSites.CallSites(path);

        // Carriers: (declaring type, method) pairs. Seeds first, then every method that calls a carrier, until nothing is added.
        var carriers = new HashSet<(string Type, string Member)>(Seeds);
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var site in sites)
                if (carriers.Contains((site.CalleeType, site.CalleeMember)) && carriers.Add((site.CallerType, site.CallerMethod)))
                    changed = true;
        }

        var seeds = Seeds.ToHashSet();
        var tests = TestTypes(path);
        var found = new List<Reach>();
        foreach (var (type, carries) in tests)
        {
            var reaching = sites.Where(s => s.CallerType == type && carriers.Contains((s.CalleeType, s.CalleeMember))).ToList();
            if (reaching.Count == 0)
                continue;

            var direct = reaching.FirstOrDefault(s => seeds.Contains((s.CalleeType, s.CalleeMember)));
            var shown = direct != default ? direct : reaching[0];
            found.Add(new Reach(type, $"{shown.CalleeType}.{shown.CalleeMember}", direct != default, carries));
        }

        return found;
    }

    /// <summary>Every outermost type that holds a <c>[Fact]</c> or <c>[Theory]</c> method (in itself or a nested type), and whether it carries <c>[Collection("console")]</c>.</summary>
    private static List<(string Type, bool Carries)> TestTypes(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();

        var hasTests = new HashSet<TypeDefinitionHandle>();
        foreach (var handle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(handle);
            if (type.GetMethods().Any(m => md.GetMethodDefinition(m).GetCustomAttributes().Any(a => IsTestAttribute(md, md.GetCustomAttribute(a)))))
                hasTests.Add(Outermost(md, handle));
        }

        return [.. hasTests
            .Select(h => (Name: FullName(md, h), Carries: md.GetTypeDefinition(h).GetCustomAttributes().Any(a => IsConsoleCollection(md, md.GetCustomAttribute(a)))))
            .OrderBy(t => t.Name, StringComparer.Ordinal)];
    }

    private static bool IsTestAttribute(MetadataReader md, CustomAttribute attribute) =>
        AttributeTypeName(md, attribute) is { } name && (name.EndsWith("FactAttribute", StringComparison.Ordinal) || name.EndsWith("TheoryAttribute", StringComparison.Ordinal));

    private static bool IsConsoleCollection(MetadataReader md, CustomAttribute attribute)
    {
        if (AttributeTypeName(md, attribute) != "Xunit.CollectionAttribute")
            return false;

        var blob = md.GetBlobReader(attribute.Value);
        return blob.ReadUInt16() == 1 && blob.ReadSerializedString() == CollectionName;
    }

    private static string? AttributeTypeName(MetadataReader md, CustomAttribute attribute)
    {
        EntityHandle parent;
        if (attribute.Constructor.Kind == HandleKind.MemberReference)
            parent = md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
        else if (attribute.Constructor.Kind == HandleKind.MethodDefinition)
            parent = md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType();
        else
            return null;

        if (parent.Kind == HandleKind.TypeReference)
            return FullName(md, (TypeReferenceHandle)parent);

        return parent.Kind == HandleKind.TypeDefinition ? FullName(md, (TypeDefinitionHandle)parent) : null;
    }

    private static TypeDefinitionHandle Outermost(MetadataReader md, TypeDefinitionHandle handle)
    {
        for (var declaring = md.GetTypeDefinition(handle).GetDeclaringType(); !declaring.IsNil; declaring = md.GetTypeDefinition(handle).GetDeclaringType())
            handle = declaring;

        return handle;
    }

    private static string FullName(MetadataReader md, TypeDefinitionHandle handle)
    {
        var type = md.GetTypeDefinition(handle);
        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? md.GetString(type.Name) : ns + "." + md.GetString(type.Name);
    }

    private static string FullName(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? md.GetString(type.Name) : ns + "." + md.GetString(type.Name);
    }

    /// <summary><c>Curia.Client.Tests.dll</c> in the configuration and framework this test runs in, located from <c>Curia.Domain.dll</c>'s own output folder (the idiom of <c>LifecycleGateFenceTests</c>).</summary>
    private static string BuiltTestAssembly()
    {
        var repoRoot = new DirectoryInfo(AppContext.BaseDirectory);
        while (repoRoot is not null && !Directory.Exists(Path.Combine(repoRoot.FullName, "src")))
            repoRoot = repoRoot.Parent;

        var root = repoRoot?.FullName ?? throw new InvalidOperationException("Could not find repo root (a 'src' directory) above " + AppContext.BaseDirectory);
        var tfmDir = Path.GetDirectoryName(typeof(Curia.Domain.DomainEvent).Assembly.Location)!;
        var path = Path.Combine(root, "tests", TestAssembly, "bin", Path.GetFileName(Path.GetDirectoryName(tfmDir))!, Path.GetFileName(tfmDir), TestAssembly + ".dll");

        return File.Exists(path)
            ? path
            : throw new InvalidOperationException($"Expected {TestAssembly}.dll at {path}; run `dotnet build Curia.sln` (the whole solution) so every assembly this fact inspects is built.");
    }
}
