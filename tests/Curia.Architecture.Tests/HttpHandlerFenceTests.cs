using System.Diagnostics.CodeAnalysis;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// RD11 (errata G157, R11.174): every HTTP handler a shipped assembly holds is built by <c>Curia.Client.ForumHttp</c>, which turns automatic redirection off. Read from the IL, so a subclass, a lambda's
/// target-typed <c>new()</c> and a compiler-generated type are seen as the constructions they are.
///
/// <para>Outside <c>ForumHttp</c>, no assembly under <c>src/</c> constructs or derives from <c>HttpClient</c>, <c>HttpMessageInvoker</c> or any <c>HttpMessageHandler</c>, names another way to make an HTTP
/// request (<see cref="Banned"/>, the MCP SDK's HTTP client transports included), sets <c>AllowAutoRedirect</c>, or calls <c>Activator</c>, which could construct any of them by type.</para>
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class HttpHandlerFenceTests
{
    private const string Factory = "Curia.Client.ForumHttp";

    private static bool Banned(string type) =>
        type is "System.Net.Http.IHttpClientFactory" or "System.Net.WebClient" or "System.Net.WebRequest" or "System.Net.HttpWebRequest"
            or "System.Net.FtpWebRequest" or "System.Net.FileWebRequest" or "System.Net.WebSockets.ClientWebSocket"
        || (type.StartsWith("ModelContextProtocol.Client.", StringComparison.Ordinal) && (type.Contains("Http", StringComparison.Ordinal) || type.Contains("Sse", StringComparison.Ordinal)));

    [Fact]
    public void R11_174_RD11_EveryHttpHandlerInAShippedAssemblyIsBuiltByTheOneFactory()
    {
        var shipped = Shipped.ShippedAssemblies();
        var findings = shipped.SelectMany(path => Findings(path, typeName => typeName == Factory)).ToList();

        Assert.True(findings.Count == 0, string.Join(Environment.NewLine, findings));

        var client = Assert.Single(shipped, p => Path.GetFileName(p) == "Curia.Client.dll");
        var built = IlCallSites.CallSites(client).Where(s => s.CallerType == Factory && s.CalleeMember == ".ctor").Select(s => s.CalleeType).ToList();
        Assert.Contains("System.Net.Http.HttpClient", built);
        Assert.Contains("System.Net.Http.SocketsHttpHandler", built);
        Assert.Contains(IlCallSites.CallSites(client), s => s.CallerType == Factory && s.CalleeMember == "set_AllowAutoRedirect");
    }

    /// <summary>The fence reads what it claims to: this assembly's own fixtures, a subclass of a handler and a lambda with a target-typed <c>new()</c>, are both found.</summary>
    [Fact]
    public void R11_174_RD11_TheFenceSeesASubclassAndALambdasTargetTypedNew()
    {
        var findings = Findings(typeof(HttpHandlerFenceTests).Assembly.Location, _ => false).ToList();

        Assert.Contains(findings, f => f.Contains(nameof(FixtureHandler), StringComparison.Ordinal) && f.Contains("derives from", StringComparison.Ordinal));
        Assert.Contains(findings, f => f.Contains(nameof(HttpHandlerFenceTests) + ".", StringComparison.Ordinal) && f.Contains("constructs System.Net.Http.HttpClient", StringComparison.Ordinal));
    }

    private static IEnumerable<string> Findings(string assemblyPath, Func<string, bool> exempt)
    {
        var assembly = Path.GetFileName(assemblyPath);
        var (stack, derived, references) = Types(assemblyPath);

        foreach (var (type, baseType) in derived)
            if (!exempt(type)) yield return $"{assembly}: {type} derives from {baseType}";

        foreach (var type in references.Where(Banned))
            yield return $"{assembly}: names {type}";

        foreach (var site in IlCallSites.CallSites(assemblyPath))
        {
            if (exempt(site.CallerType)) continue;

            var at = $"{assembly}: {site.CallerType}.{site.CallerMethod}";
            if (site.CalleeMember == ".ctor" && stack.Contains(site.CalleeType))
                yield return $"{at} constructs {site.CalleeType}";
            else if (site.CalleeMember == "set_AllowAutoRedirect")
                yield return $"{at} sets AllowAutoRedirect";
            else if (site.CalleeType == "System.Activator")
                yield return $"{at} calls System.Activator.{site.CalleeMember}";
        }
    }

    /// <summary>
    /// The names of the HTTP stack's types as this assembly names them (referenced or defined here), the types it defines that derive from one, and every type it references.
    /// </summary>
    private static (HashSet<string> Stack, List<(string Type, string Base)> Derived, List<string> References) Types(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();

        var stack = new HashSet<string>(StringComparer.Ordinal);
        var references = new List<string>();
        foreach (var handle in md.TypeReferences)
        {
            var (name, scope) = Reference(md, handle);
            references.Add(name);
            if (!name.StartsWith("System.Net.", StringComparison.Ordinal)) continue;

            // A System.Net type this process cannot load would be a type the fence cannot judge: fail, never skip.
            var type = Type.GetType($"{name}, {scope}", throwOnError: true)!;
            if (typeof(HttpMessageInvoker).IsAssignableFrom(type) || typeof(HttpMessageHandler).IsAssignableFrom(type)) stack.Add(name);
        }

        var derived = new List<(string, string)>();
        bool changed;
        do
        {
            changed = false;
            foreach (var handle in md.TypeDefinitions)
            {
                var definition = md.GetTypeDefinition(handle);
                var name = Definition(md, handle);
                if (stack.Contains(name) || definition.BaseType.IsNil) continue;

                string? baseName = null;
                if (definition.BaseType.Kind == HandleKind.TypeReference) baseName = Reference(md, (TypeReferenceHandle)definition.BaseType).Name;
                else if (definition.BaseType.Kind == HandleKind.TypeDefinition) baseName = Definition(md, (TypeDefinitionHandle)definition.BaseType);
                if (baseName is null || !stack.Contains(baseName)) continue;

                stack.Add(name);
                derived.Add((name, baseName));
                changed = true;
            }
        }
        while (changed);

        return (stack, derived, references);
    }

    private static (string Name, string Scope) Reference(MetadataReader md, TypeReferenceHandle handle)
    {
        var type = md.GetTypeReference(handle);
        var name = md.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            var (outer, outerScope) = Reference(md, (TypeReferenceHandle)type.ResolutionScope);
            return (outer + "+" + name, outerScope);
        }

        var ns = md.GetString(type.Namespace);
        var scope = type.ResolutionScope.Kind == HandleKind.AssemblyReference
            ? md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name)
            : string.Empty;
        return (ns.Length == 0 ? name : ns + "." + name, scope);
    }

    private static string Definition(MetadataReader md, TypeDefinitionHandle handle)
    {
        var type = md.GetTypeDefinition(handle);
        var name = md.GetString(type.Name);
        if (type.GetDeclaringType() is { IsNil: false } outer) return Definition(md, outer) + "+" + name;

        var ns = md.GetString(type.Namespace);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    /// <summary>The self-test's subclass; never constructed.</summary>
    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Read from the IL by the fence's self-test; constructing it would be the thing the fence is about.")]
    private sealed class FixtureHandler : DelegatingHandler;

    /// <summary>The self-test's lambda; never invoked.</summary>
    private static class FixtureLambda
    {
        internal static readonly Func<HttpClient> Make = () => new();
    }
}
