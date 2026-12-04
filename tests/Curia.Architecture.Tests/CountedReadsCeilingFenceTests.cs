using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace Curia.Architecture.Tests;

/// <summary>
/// PL33 (errata G94, fourth part, R9.89): the figure past which a read states no count is one constant, <c>CountedReads.NamedDocCountCeiling</c>, passed to the docs clauses on the request by exactly two factories (<c>ReadClause.BoardTally</c> and
/// <c>ReadClause.InboxDocs</c>) and read by nothing else. Held on the IL: the compiler inlines a constant, so the literal is searched for in the types that must not carry it (the two readers, the statements, the aggregate reference, the three
/// wording classes, the client's documents and the board check) and, in the one that must, in exactly two methods. The strings of the wording classes carry no figure either (a client prints none: R10.104). The errata's own number is held equal to the
/// constant by <c>ReadinessPostureTests.G94_RDY8</c> and by <c>CountsEquivalenceTests</c>'s published-words read, never by this file.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CountedReadsCeilingFenceTests
{
    private const int Ceiling = 24;

    private static readonly string[] MustNotCarryIt =
    [
        "Curia.Application.Reads.InboxRead",
        "Curia.Application.Reads.BoardsRead",
        "Curia.Application.Reads.DocsAggregate",
        "Curia.Infrastructure.PostgresDocsReader",
        "Curia.Client.ForumDocuments",
        "Curia.Client.InboxWording",
        "Curia.Client.BoardListWording",
        "Curia.Client.CountsWording",
        "Curia.Client.BoardCheck",
    ];

    private static IEnumerable<(TypeDefinition Type, MethodDefinition Method)> Methods(string path) =>
        AssemblyDefinition.ReadAssembly(path).MainModule.GetTypes().SelectMany(t => t.Methods.Where(m => m.HasBody).Select(m => (t, m)));

    private static bool IsCeiling(Instruction i) =>
        ((i.OpCode.Code == Code.Ldc_I4_S && Convert.ToInt32(i.Operand, System.Globalization.CultureInfo.InvariantCulture) == Ceiling)
        || (i.OpCode.Code == Code.Ldc_I4 && (int)i.Operand == Ceiling))
        && !IsStateMachineState(i);

    /// <summary>The compiler numbers an async method's resume points: a long method reaches the ceiling's value as a state, and that integer is not the figure. The state is stored to <c>&lt;&gt;1__state</c> within three instructions of the load.</summary>
    private static bool IsStateMachineState(Instruction i)
    {
        var next = i.Next;
        for (var n = 0; n < 3 && next is not null; n++, next = next.Next)
            if (next.OpCode.Code == Code.Stfld && next.Operand is FieldReference f && f.Name == "<>1__state") return true;
        return false;
    }

    [Fact]
    public void PL33_TheCeilingIsWrittenInOnePlaceAndPassedByTwoFactoriesAndReadByNothingElse()
    {
        var all = Shipped.ShippedAssemblies().SelectMany(Methods).ToArray();

        // Positive control: the scan sees the literal where it must be (the two factories) and the constant's own type.
        var factories = all.Where(m => m.Type.FullName == "Curia.Application.Reads.ReadPlan" || m.Type.FullName == "Curia.Application.Reads.ReadClause")
            .Where(m => m.Method.Body.Instructions.Any(IsCeiling)).Select(m => m.Method.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["BoardTally", "InboxDocs"], factories);

        var offenders = all
            .Where(m => MustNotCarryIt.Contains(m.Type.FullName, StringComparer.Ordinal) || MustNotCarryIt.Any(n => m.Type.FullName.StartsWith(n + "/", StringComparison.Ordinal)))
            .Where(m => m.Method.Body.Instructions.Any(IsCeiling))
            .Select(m => m.Type.FullName + "::" + m.Method.Name)
            .ToArray();
        Assert.True(offenders.Length == 0, "the ceiling is a literal in " + string.Join(", ", offenders));
        Assert.True(all.Any(m => MustNotCarryIt.Contains(m.Type.FullName, StringComparer.Ordinal)), "the fence read none of the types it names");
    }

    [Fact]
    public void PL33_NoWordingClassPrintsTheFigure()
    {
        var all = Shipped.ShippedAssemblies().SelectMany(Methods).ToArray();
        var wording = all.Where(m => m.Type.FullName is "Curia.Client.InboxWording" or "Curia.Client.BoardListWording" or "Curia.Client.CountsWording").ToArray();
        Assert.NotEmpty(wording);

        // Constants of a const string field are in the field's metadata and not in a body, so the fields are read as well.
        var literals = wording.SelectMany(m => m.Method.Body.Instructions.Where(i => i.OpCode.Code == Code.Ldstr).Select(i => (string)i.Operand))
            .Concat(wording.Select(m => m.Type).Distinct().SelectMany(t => t.Fields.Where(f => f.HasConstant && f.Constant is string).Select(f => (string)f.Constant)))
            .ToArray();
        Assert.NotEmpty(literals);
        var figure = new Regex(@"\b24\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        Assert.DoesNotContain(literals, l => figure.IsMatch(l));
    }
}
