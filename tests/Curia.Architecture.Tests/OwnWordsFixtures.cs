// Errata G153 (R10.144): the own-words fence's self-test. The fixtures below are read by the same analysis the fence runs, over THIS assembly's IL,
// with stand-in sink types (a fixture cannot call the client's OwnText.PutOwn: those are internal and the tests have no InternalsVisibleTo).
// Every Closed_* method holds sink sites that must come out closed, every Open_* method sink sites that must come out open, and every Table_* arm
// must turn the table verifier red with exactly its message. A fence that cannot fail is not a fence (trap 366).
#nullable disable
// Whole-file silence, as in OwnWordsFlow.cs: naming, culture, null-check and static-member analyzers (CA1707, CA1305, CA1307, CA1062, CA1822) reject the fixtures' shapes by design.
#pragma warning disable
using System.Collections.Immutable;
using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Xunit;

namespace OwnWordsFixtures
{
    internal readonly record struct FxOwn(string Text);

    internal sealed class FxGrid
    {
        internal int PutOwn(int x, int y, string text, int style) => x + y + text.Length + style;
        internal void Box(int x, string untrustedTitle = null, string ownTitle = null, string ownRight = null) { }
    }

    internal static class FxDoor
    {
        internal static string Quote(string value) => "\"" + value.Replace("\"", "'") + "\"";
    }

    internal static class FxShell
    {
        internal static string Word(string value) => "'" + value.Replace("'", "") + "'";
    }

    internal static class FxPrinted
    {
        internal static string Span(string command, string slug) => "`" + command + " --agent " + FxDoor.Quote(slug) + "`";
    }

    internal static class FxFrame
    {
        internal static string Line([ConstantExpected] string text) => text;
    }

    internal sealed record FxRow(string Board);

    internal enum FxKind { A, B }

    internal sealed class FxBox
    {
        private readonly string _v;
        internal FxBox(string v) { _v = v; }
        internal FxOwn Closed_FieldAllWritersClosed_Make() => new FxOwn(_v);
    }

    internal sealed class FxBadBox
    {
        private string _v;
        internal FxBadBox(string v) { _v = v; }
        internal void Reset(string served) { _v = served; }
        internal FxOwn Open_FieldOneWriterOpen_Make() => new FxOwn(_v);
    }

    internal abstract class FxVirtual
    {
        internal virtual FxOwn Open_Virtual_Make(string s) => new FxOwn(s);
        internal static FxOwn Use(FxVirtual v) => v.Open_Virtual_Make("x");
    }

    internal static class FxCases
    {
        private const string Constant = "constant";
        private static readonly string Lit = "lit";
        private static readonly string ServedStatic = Served();
        private static string Later = "later";

        // A string source with no tracked argument (a call over a constant argument is closed by the rule: see G153's non-properties).
        internal static string Served() => Environment.GetCommandLineArgs()[0];
        internal static string[] ServedList() => Environment.GetCommandLineArgs();
        internal static void Take(FxOwn o) { }

        // ---- closed ----
        internal static FxOwn Closed_Literal() => new FxOwn("x");
        internal static FxOwn Closed_Const() => new FxOwn(Constant);
        internal static FxOwn Closed_Door() => new FxOwn(FxDoor.Quote(Served()));
        internal static FxOwn Closed_ShellWord() => new FxOwn(FxShell.Word(Served()));
        internal static FxOwn Closed_Count(int n) => new FxOwn(n.ToString(CultureInfo.InvariantCulture));
        internal static FxOwn Closed_StaticReadonlyLiteral() => new FxOwn(Lit);
        internal static FxOwn Closed_AllCallersClosed_Sink(string s) => new FxOwn(s);
        internal static FxOwn Closed_AllCallersClosed_A() => Closed_AllCallersClosed_Sink("a");
        internal static FxOwn Closed_AllCallersClosed_B() => Closed_AllCallersClosed_Sink("b" + "c");
        internal static FxOwn Closed_FieldAllWritersClosed() => new FxBox("x").Closed_FieldAllWritersClosed_Make();
        internal static FxOwn Closed_FieldAllWritersClosed_Other() => new FxBox("y").Closed_FieldAllWritersClosed_Make();
        internal static void Closed_SelectDoor()
        {
            foreach (var x in ServedList().Select(FxDoor.Quote)) Take(new FxOwn(x));
        }
        internal static FxOwn Closed_EmptyContainer()
        {
            var e = Array.Empty<string>();
            var list = new List<string>(e);
            list.Add("x");
            return new FxOwn(string.Join(",", list));
        }
        internal static FxOwn Closed_PrintedCommandConstantCommand() => new FxOwn(FxPrinted.Span("curia read", Served()));
        internal static FxOwn Closed_Recursive_Sink(string s, int n)
        {
            if (n > 0) Closed_Recursive_Sink(s, n - 1);
            return new FxOwn(s);
        }
        internal static FxOwn Closed_Recursive() => Closed_Recursive_Sink("x", 2);
        internal static void Closed_PutOwnConstant(FxGrid grid) => grid.PutOwn(0, 0, "x", 0);
        internal static void Closed_BoxConstant(FxGrid grid) => grid.Box(0, ownTitle: "t", ownRight: "r");
        internal static FxOwn Closed_ConstantExpected() => new FxOwn(FxFrame.Line("x"));

        // ---- open ----
        internal static FxOwn Open_Property(FxRow row) => new FxOwn(row.Board);
        internal static FxRow Open_Property_Make() => new FxRow(Served());
        internal static FxOwn Open_Local() { var s = Served(); return new FxOwn(s); }
        private static string Pass(string x) => x;
        internal static FxOwn Open_Helper() => new FxOwn(Pass(Served()));
        internal static FxOwn Open_Interpolation() => new FxOwn($"a {Served()} b");
        internal static FxOwn Open_Concat() => new FxOwn("a" + Served());
        internal static FxOwn Open_Lambda()
        {
            Func<string, FxOwn> f = x => new FxOwn(x);
            return f(Served());
        }
        internal static FxOwn Open_With(FxOwn o) => o with { Text = Served() };
        internal static void Open_StructLocalCall() { var o = new FxOwn(Served()); Take(o); }
        internal static void Open_StructLocalNewobj() => Take(new FxOwn(Served()));
        internal static void Open_TargetTypedNew(FxRow row)
        {
            FxOwn x = new(row.Board);
            Take(x);
        }
        internal static void Open_TargetTypedNewArgument(FxRow row) => Take(new(row.Board));
        internal static void Open_Delegate_PutOwn(FxGrid grid)
        {
            Func<int, int, string, int, int> f = grid.PutOwn;
            f(0, 0, Served(), 0);
        }
        internal static void Open_PutOwn(FxGrid grid) => grid.PutOwn(0, 0, Served(), 0);
        internal static void Open_Box(FxGrid grid) => grid.Box(0, ownTitle: Served(), ownRight: Served());
        internal static FxOwn Open_StaticReadonlyOpenInit() => new FxOwn(ServedStatic);
        internal static void Open_StaticReadonlyStoredLater_Set() => Later = Served();
        internal static FxOwn Open_StaticReadonlyStoredLater() => new FxOwn(Later);
        internal static FxOwn Open_OneCallerOpen_Sink(string s) => new FxOwn(s);
        internal static FxOwn Open_OneCallerOpen_A() => Open_OneCallerOpen_Sink("a");
        internal static FxOwn Open_OneCallerOpen_B() => Open_OneCallerOpen_Sink(Served());
        internal static FxOwn Open_NoCaller_Sink(string s) => new FxOwn(s);
        internal static FxOwn Open_AddressTaken_Sink(string s) => new FxOwn(s);
        internal static FxOwn Open_AddressTaken_Caller() => Open_AddressTaken_Sink("x");
        internal static Func<string, FxOwn> Open_AddressTaken_Take() => Open_AddressTaken_Sink;
        internal static void Open_SelectIdentityLambda()
        {
            foreach (var x in ServedList().Select(x => x)) Take(new FxOwn(x));
        }
        internal static void Open_SelectBclGroup()
        {
            foreach (var x in ServedList().Select(Path.GetFullPath)) Take(new FxOwn(x));
        }
        internal static FxOwn Open_BuilderAddServed()
        {
            var sb = new StringBuilder();
            sb.Append(Served());
            return new FxOwn(sb.ToString());
        }
        internal static FxOwn Open_BclStringSourceOverConstant() => new FxOwn(System.IO.File.ReadAllLines("x")[0]);
        internal static FxOwn Open_BclStringSourceNoArgument() => new FxOwn(Environment.CommandLine);
        // G1 (gate B): a value written through out/ref reaches the caller's local; a read of the world over a closed, non-constant argument is a source.
        private static bool TryTitle(string d, out string t) { t = d; return true; }
        private static bool TryOuter(string d, out string t) => TryTitle(d, out t);
        private static bool TryConst(out string t) { t = "lit"; return true; }
        // Ruling 2 (shape 3): set_Item and Add hand a collection the leaves of their LAST argument (never the key); the immutable conversions hand out what their receiver holds.
        private static readonly System.Collections.Immutable.ImmutableDictionary<string, string> LitDict = new Dictionary<string, string> { ["a"] = "lit" }.ToImmutableDictionary(StringComparer.Ordinal);
        private static readonly System.Collections.Immutable.ImmutableDictionary<string, string> ServedDict = new Dictionary<string, string> { ["a"] = Served() }.ToImmutableDictionary(StringComparer.Ordinal);
        private static readonly System.Collections.Immutable.ImmutableDictionary<string, string> ServedKeyDict = new Dictionary<string, string> { [Served()] = "lit" }.ToImmutableDictionary(StringComparer.Ordinal);
        internal static FxOwn Closed_ImmutableDictionaryOfLiterals() { LitDict.TryGetValue("a", out var g); return new FxOwn(g); }
        internal static FxOwn Open_ImmutableDictionaryOfAServedValue() { ServedDict.TryGetValue("a", out var g); return new FxOwn(g); }
        internal static FxOwn Closed_ImmutableDictionaryWithAServedKey() { ServedKeyDict.TryGetValue("a", out var g); return new FxOwn(g); }
        // ---- G2 (gate B): PINNED-WRONG fixtures. Each is CLOSED today and that answer is WRONG; it is pinned so that fixing the analysis turns it red and the fixer turns it into an Open_ fixture.
        // Shape 2: a collection or builder handed to a helper as a parameter is filled by the helper, and nothing flows back (fixing it takes a write-back through a non-byref parameter: the callee's Add leaves into the caller's argument).
        private static void FillInto(List<string> into) => into.Add(Served());
        internal static FxOwn Pinned_Closed_CollectionFilledByAHelper() { var l = new List<string>(); FillInto(l); return new FxOwn(string.Join(",", l)); }
        // Shape 4: newobj of a shipped record carries no leaves, so an interpolation or a concatenation of the record is closed (fixing it takes the constructor arguments' leaves joining the object, field by field).
        private sealed record FxRec(string V);
        internal static FxOwn Pinned_Closed_RecordInterpolated() => new FxOwn($"{new FxRec(Served())}");
        // ("a" + record) is already open by its ToString call: only the interpolation is pinned.
        // Shape 5 (virtual-override half): a virtual call to a non-abstract base summarises only the base body (fixing it takes the union over every override in the shipped assemblies).
        internal class FxBaseName { internal virtual string Name() => "lit"; }
        internal sealed class FxServedName : FxBaseName { internal override string Name() => Served(); }
        internal static FxOwn Pinned_Closed_VirtualOverrideIgnored(FxBaseName b) => new FxOwn(b.Name());
        // ---- H2 to H5 (gate B2): the immutable conversion with a selector, a served key read back by Keys, the names TryAdd, GetOrAdd, UnionWith, StringBuilder.Replace and a BCL out-method that takes its arguments too.
        internal static FxOwn Open_ImmutableConversionWithASelector() { var d = new[] { "a" }.ToImmutableDictionary(x => x, x => Served()); return new FxOwn(string.Join(",", d.Values)); }
        internal static FxOwn Open_KeyedWriteOfAServedKeyThenKeys() { var d = new Dictionary<string, int>(); d[Served()] = 1; return new FxOwn(string.Join(",", d.Keys)); }
        internal static FxOwn Closed_KeyedWriteOfAServedKeyReadByKey() { var d = new Dictionary<string, string>(); d[Served()] = "lit"; return new FxOwn(d["a"]); }
        internal static FxOwn Open_TryAddOfAServedValue() { var d = new Dictionary<string, string>(); d.TryAdd("k", Served()); return new FxOwn(d["k"]); }
        internal static FxOwn Open_GetOrAddOfAServedValue() { var d = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(); d.GetOrAdd("k", Served()); return new FxOwn(d["k"]); }
        internal static FxOwn Open_UnionWithAServedList() { var h = new HashSet<string>(); h.UnionWith(ServedList()); return new FxOwn(string.Join(",", h)); }
        internal static FxOwn Open_StringBuilderReplaceWithAServedValue() { var sb = new StringBuilder("abc"); sb.Replace("a", Served()); return new FxOwn(sb.ToString()); }
        // Amendment to H4: a non-collection BCL out-method (Uri.TryCreate) unions its arguments; a collection's Try* lookup hands out the receiver only.
        // Uri.TryCreate cannot tell the rules apart (a read of a leafless Uri property is a bcl-source either way), so the fixture is a non-collection BCL method whose ref value comes from its ARGUMENT:
        internal static FxOwn Open_BclOutMethodTakesItsArgumentsToo() { var s = "lit"; System.Threading.Interlocked.Exchange(ref s, Served()); return new FxOwn(s); }
        internal static FxOwn Open_ServedValueWrittenReadByTryGetValue() { var d = new Dictionary<string, string> { ["k"] = Served() }; d.TryGetValue("k", out var v); return new FxOwn(v); }
        internal static FxOwn Closed_TryGetValueByServedKeyIntoLiteralDictionary() { var d = new Dictionary<string, string> { ["k"] = "lit" }; d.TryGetValue(Served(), out var v); return new FxOwn(v); }
        // H5 (d): a write through a property getter's result records nothing (fixing it takes the getter's backing field being treated as the collection).
        internal sealed class FxHolder { internal List<string> Items { get; } = new(); }
        internal static FxOwn Pinned_Closed_WriteThroughAPropertyGetter(FxHolder holder) { holder.Items.Add(Served()); return new FxOwn(string.Join(",", holder.Items)); }
        // Second amendment: an async method keeps a served local across an await and passes it by ref into a BCL method after the await; the result reaches an own-text. OPEN in both configurations
        // (Debug hoists the local into a state-machine field, Release may keep it in a field too: either way the write-back must follow it).
        internal static async System.Threading.Tasks.Task<FxOwn> Open_AsyncServedLocalPassedByRefAfterAnAwait()
        {
            var served = Served();
            await System.Threading.Tasks.Task.Yield();
            var t = "lit";
            System.Threading.Interlocked.Exchange(ref t, served);
            return new FxOwn(t);
        }
        // the control: the same shape with nothing served in it stays closed (the open above is the served local's, not the await's)
        internal static async System.Threading.Tasks.Task<FxOwn> Closed_AsyncLiteralPassedByRefAfterAnAwait()
        {
            var literal = "other";
            await System.Threading.Tasks.Task.Yield();
            var t = "lit";
            System.Threading.Interlocked.Exchange(ref t, literal);
            return new FxOwn(t);
        }
        // The reviewer read this shape as closed (a selector that makes the key the value); RUN, the analysis says OPEN (the selector's delegate carries the served key's leaf into what comes out),
        // so it is not a pinned-wrong fixture: it asserts the answer the analysis gives today. The `ConcurrentDictionary.GetOrAdd(key, k => k)` form of the same shape was not run.
        internal static FxOwn Open_KeySelectedIntoAValue()
        {
            var d = new Dictionary<string, string> { [Served()] = "lit" };
            var swapped = d.ToDictionary(kv => kv.Value, kv => kv.Key);
            return new FxOwn(swapped["lit"]);
        }

        // PINNED WRONG (closing round): ImmutableDictionary.TryGetKey hands out a stored KEY, and the receiver rule reads only the value leaves. Closed today and that is wrong;
        // the one-line fix: for TryGetKey also union the receiver's key leaves.
        internal static FxOwn Pinned_Closed_TryGetKeyOfAServedKey()
        {
            var d = new Dictionary<string, string> { [Served()] = "lit" }.ToImmutableDictionary(StringComparer.Ordinal);
            d.TryGetKey("x", out var actual);
            return new FxOwn(actual);
        }
        internal static FxOwn Open_OutParameter() { TryTitle(Served(), out var t); return new FxOwn(t); }
        internal static FxOwn Open_OutParameterPassedOn() { TryOuter(Served(), out var t); return new FxOwn(t); }
        internal static FxOwn Closed_OutParameterOfAConstant() { TryConst(out var t); return new FxOwn(t); }
        internal static FxOwn Open_BclReadOfAClosedNonConstantPath() => new FxOwn(System.IO.File.ReadAllText(FxDoor.Quote("x")));
        internal static FxOwn Open_BclStringArray() => new FxOwn(Environment.GetCommandLineArgs()[0]);
        internal static FxOwn Open_PrintedCommandOpenCommand() => new FxOwn(FxPrinted.Span(Served(), "slug"));
        private static string Bounded(string value) => value.Length > 8 ? value[..8] : value;
        internal static FxOwn Open_BoundedAsDoor() => new FxOwn(Bounded(Served()));
        internal static FxOwn Open_CultureNumber(int n) => new FxOwn($"{n}");
        internal static FxOwn Open_EnumParse() => new FxOwn(Enum.Parse<FxKind>(Served()).ToString());
        internal static string GuardSample(string s) => s is "a" or "b" ? s : null;
        internal static bool CalledByGuardSample(string s) => FxDoor.Quote(s).Length > 0;
        internal static string GuardCallSample(string s) => CalledByGuardSample(s) ? s : null;
        internal static FxOwn Open_CharFromServed() => new FxOwn(Served()[0].ToString());
    }
}

namespace Curia.Architecture.Tests
{
    using OwnWordsFixtures;

    public sealed class OwnWordsSelfTests
    {
        private static readonly OwnWordsConfig FixtureConfig = new(
            SiteAssemblies: ["Curia.Architecture.Tests"],
            OwnText: "OwnWordsFixtures.FxOwn",
            Grid: "OwnWordsFixtures.FxGrid",
            ShellWord: "OwnWordsFixtures.FxShell",
            Printed: "OwnWordsFixtures.FxPrinted",
            FrameBuilder: "OwnWordsFixtures.FxFrameBuilder",
            FrameText: "OwnWordsFixtures.FxFrameText",
            Doors: ["OwnWordsFixtures.FxDoor::Quote(", "OwnWordsFixtures.FxShell::Word("],
            TypeFilter: t => t.FullName.StartsWith("OwnWordsFixtures", StringComparison.Ordinal));

        private static readonly Lazy<OwnWordsFlow> Fixture = new(() =>
        {
            var f = new OwnWordsFlow(FixtureConfig, [typeof(OwnWordsSelfTests).Assembly.Location]);
            f.RunRows();
            return f;
        }, LazyThreadSafetyMode.ExecutionAndPublication);

        private static string MethodPart(OwSink s) => s.Method[(s.Method.IndexOf("::", StringComparison.Ordinal) + 2)..];

        [Fact(Timeout = 180_000)]
        public void SelfTest_EveryClosedFixtureIsClosedAndEveryOpenFixtureIsOpen()
        {
            var f = Fixture.Value;
            var failures = new List<string>();
            var sinks = f.SinkResults.Where(s => s.IsSink).ToList();
            // every fixture method the class declares must hold a site, or the arm tests nothing (vacuity)
            var declared = typeof(FxCases).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)
                .Select(m => m.Name).Where(n => n.StartsWith("Closed_", StringComparison.Ordinal) || n.StartsWith("Open_", StringComparison.Ordinal) || n.StartsWith("Pinned_Closed_", StringComparison.Ordinal))
                .Concat(typeof(FxBox).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Select(m => m.Name))
                .Concat(typeof(FxBadBox).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Select(m => m.Name))
                .Concat(typeof(FxVirtual).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Select(m => m.Name))
                .Where(n => n.StartsWith("Closed_", StringComparison.Ordinal) || n.StartsWith("Open_", StringComparison.Ordinal)).Distinct().ToList();
            foreach (var s in sinks)
            {
                var name = MethodPart(s);
                var bare = name.Split('~')[0];
                if (bare.StartsWith("Pinned_Closed_", StringComparison.Ordinal) && !s.Closed) failures.Add($"{s.Method}: the analysis's pinned WRONG answer (closed) changed to open: the shape is fixed; turn this into an Open_ fixture and say so in the entry");
                if (bare.StartsWith("Closed_", StringComparison.Ordinal) && !s.Closed) failures.Add($"{s.Method}: expected closed, was open on {string.Join(", ", s.Opens)}");
                if (bare.StartsWith("Open_", StringComparison.Ordinal) && bare != "Open_CultureNumber" && s.Closed) failures.Add($"{s.Method}: expected open, was closed");
                if (bare == "Open_CultureNumber" && !s.Culture) failures.Add($"{s.Method}: expected a culture-formatted leaf, found none");
            }
            foreach (var n in declared)
            {
                if (n is "Open_Delegate_PutOwn" or "Open_StaticReadonlyStoredLater_Set" or "Open_AddressTaken_Caller" or "Open_AddressTaken_Take" or "Open_Property_Make" or "Open_OneCallerOpen_A" or "Open_OneCallerOpen_B" or "Closed_AllCallersClosed_A" or "Closed_AllCallersClosed_B" or "Closed_FieldAllWritersClosed" or "Closed_FieldAllWritersClosed_Other" or "Closed_Recursive") continue;
                if (!sinks.Any(s => MethodPart(s).Split('~')[0] == n)) failures.Add($"fixture {n}: no sink site found in its IL (the arm tests nothing)");
            }
            Assert.True(failures.Count == 0, string.Join("\n", failures));
            Assert.True(declared.Count(n => n.StartsWith("Closed_", StringComparison.Ordinal)) >= 12 && declared.Count(n => n.StartsWith("Open_", StringComparison.Ordinal)) >= 25, "the fixture list shrank");
        }

        [Fact(Timeout = 180_000)]
        public void SelfTest_ALdftnOfASinkIsSeen() => Assert.True(Fixture.Value.SinkLdftn >= 1, "Open_Delegate_PutOwn's method group was not seen");

        [Fact(Timeout = 180_000)]
        public void SelfTest_SetTextIsSeen() => Assert.True(Fixture.Value.SetTextCallers >= 1, "Open_With's set_Text was not seen");

        // ------------------------------------------------------------------ table arms
        private static OwnWordsRow Row(string key, string status = "read", int reaches = 2, string[] openAt = null, string guard = "-", string[] guardIn = null, string evidence = "OwnWordsRows.tsv#key", string reason = "closed: a local writer Foo.cs:1.", string[] debugExtra = null)
            => new(key, "F", reaches, status, openAt ?? ["A::W"], guard, guardIn ?? [], evidence, reason, debugExtra ?? []);

        private static (List<OwnWordsRow> Table, Dictionary<string, OwRow> Leaves) Baseline()
        {
            var table = new List<OwnWordsRow>();
            var leaves = new Dictionary<string, OwRow>();
            for (var i = 0; i < 20; i++)
            {
                var key = "T::K" + i;
                var guarded = i < OwnWordsTable.GuardIlFloor;
                table.Add(Row(key, guarded ? "guard-il" : "read", guard: guarded ? "set:a|b" : "-", guardIn: guarded ? ["T::G"] : []));
                leaves[key] = new OwRow(key, "F", 2, new SortedSet<string>(["A::W"], StringComparer.Ordinal));
            }
            return (table, leaves);
        }

        private static List<string> Run(List<OwnWordsRow> table, Dictionary<string, OwRow> leaves, Func<OwnWordsRow, string> guard = null, Func<OwnWordsRow, bool> evidence = null, bool debug = false)
            => OwnWordsTable.Verify(table, leaves, guard ?? (_ => null), evidence ?? (_ => true), debug);

        [Fact] public void Table_Baseline_IsGreen() => Assert.Empty(Run(Baseline().Table, Baseline().Leaves));

        [Fact]
        public void Table_StaleRow()
        {
            var (t, l) = Baseline(); l.Remove("T::K3");
            var f = Run(t, l); Assert.Single(f); Assert.Contains("T::K3: matches no open leaf: stale, remove it", f[0]);
        }

        [Fact]
        public void Table_ReachesDiffers()
        {
            var (t, l) = Baseline(); l["T::K4"] = l["T::K4"] with { Reaches = 3 };
            var f = Run(t, l); Assert.Single(f); Assert.Contains("row T::K4: reaches 3, table says 2", f[0]);
        }

        [Fact]
        public void Table_OpenAtGainsWriter()
        {
            var (t, l) = Baseline(); l["T::K15"] = new OwRow("T::K15", "F", 2, new SortedSet<string>(["A::W", "B::New"], StringComparer.Ordinal));
            var f = Run(t, l); Assert.Single(f); Assert.Contains("row T::K15: open_at differs: +B::New -", f[0]);
        }

        [Fact]
        public void Table_OpenAtLosesWriter()
        {
            var (t, l) = Baseline(); l["T::K16"] = new OwRow("T::K16", "F", 2, new SortedSet<string>(StringComparer.Ordinal));
            var f = Run(t, l); Assert.Single(f); Assert.Contains("row T::K16: open_at differs: + -A::W", f[0]);
        }

        private static List<string> RowFailures(OwnWordsRow row, string kind, string[] writers) =>
            Run([row with { Kind = kind }], new Dictionary<string, OwRow> { [row.Key] = new OwRow(row.Key, kind, 2, new SortedSet<string>(writers, StringComparer.Ordinal)) }).Where(x => x.StartsWith("row ", StringComparison.Ordinal)).ToList();

        /// <summary>Ruling 5 and H1: a guard-il row of kind P (the guard on the consumer or in the callee) records open_at and does not compare it: a writer gained or lost leaves it green.</summary>
        [Fact]
        public void Table_GuardIlRowWriterSetChangedStaysGreen()
        {
            var row = Row("T::P1", "guard-il", guard: "set:a|b", guardIn: ["T::G"]);
            Assert.Empty(RowFailures(row, "P", ["A::W", "B::New"]));
            Assert.Empty(RowFailures(row, "P", []));
        }

        /// <summary>H1: a guard-il row of kind F whose guard sits on the WRITER side compares open_at (a new writer outside the guarded method would pass a served value and stay green); a read row's writer set changed is red (the two arms above).</summary>
        [Fact]
        public void Table_GuardIlWriterSideFRowComparesItsWriterSet()
        {
            var row = Row("KeptActHeader::Digest", "guard-il", guard: "call:T::G", guardIn: ["T::G"]);
            var f = RowFailures(row, "F", ["A::W", "B::New"]);
            Assert.Single(f); Assert.Contains("open_at differs: +B::New", f[0]);
        }

        /// <summary>H1: the three consumer-guarded F rows (the guard is where the value is printed) only record open_at.</summary>
        [Fact]
        public void Table_GuardIlConsumerGuardedFRowStaysGreen()
        {
            foreach (var key in new[] { "BudgetEntryStanding::Name", "CitationDocument::State", "ForumJwk::Status" })
                Assert.Empty(RowFailures(Row(key, "guard-il", guard: "set:a|b", guardIn: ["T::G"]), "F", ["A::W", "B::New"]));
        }

        private const string DeltaReason = "closed: a local writer Foo.cs:1. Debug-only delta: a Debug build hoists locals into state-machine fields and the field walk merges them; not a flow.";

        private static List<string> DeltaFailures(OwnWordsRow row, string[] writers, bool debug) =>
            Run([row], new Dictionary<string, OwRow> { [row.Key] = new OwRow(row.Key, "F", 2, new SortedSet<string>(writers, StringComparer.Ordinal)) }, debug: debug)
                .Where(x => x.StartsWith("row ", StringComparison.Ordinal)).ToList();

        /// <summary>Second amendment: Release equals open_at exactly, Debug equals open_at union open_at_debug_extra exactly; a writer in only one of them is red in that configuration.</summary>
        [Fact]
        public void Table_DebugDeltaIsAppliedExactlyPerConfiguration()
        {
            var row = Row("T::D", "read", reason: DeltaReason, debugExtra: ["B::Hoisted"]);
            Assert.Empty(DeltaFailures(row, ["A::W"], debug: false));
            Assert.Empty(DeltaFailures(row, ["A::W", "B::Hoisted"], debug: true));
        }

        [Fact]
        public void Table_ADebugOnlyNewWriterIsRedInDebug()
        {
            var row = Row("T::D", "read", reason: DeltaReason, debugExtra: ["B::Hoisted"]);
            var f = DeltaFailures(row, ["A::W", "B::Hoisted", "C::New"], debug: true);
            Assert.Single(f); Assert.Contains("open_at differs: +C::New", f[0]);
        }

        [Fact]
        public void Table_AReleaseNewWriterIsRedInRelease_EvenWhenTheDebugExtraNamesIt()
        {
            var row = Row("T::D", "read", reason: DeltaReason, debugExtra: ["B::Hoisted"]);
            var f = DeltaFailures(row, ["A::W", "B::Hoisted"], debug: false);
            Assert.Single(f); Assert.Contains("open_at differs: +B::Hoisted", f[0]);
        }

        [Fact]
        public void Table_ADebugExtraOnAGuardIlRowIsRefused()
        {
            var row = Row("T::D", "guard-il", guard: "set:a|b", guardIn: ["T::G"], reason: DeltaReason, debugExtra: ["B::Hoisted"]);
            Assert.Contains(DeltaFailures(row, ["A::W"], debug: false), x => x.Contains("open_at_debug_extra", StringComparison.Ordinal) && x.Contains("read", StringComparison.Ordinal));
        }

        [Fact]
        public void Table_ADebugExtraOverlappingOpenAtIsRefused()
        {
            var row = Row("T::D", "read", reason: DeltaReason, debugExtra: ["A::W"]);
            Assert.Contains(DeltaFailures(row, ["A::W"], debug: false), x => x.Contains("open_at_debug_extra", StringComparison.Ordinal) && x.Contains("disjoint", StringComparison.Ordinal));
        }

        [Fact]
        public void Table_ADebugExtraWithoutItsReasonSentenceIsRefused()
        {
            var row = Row("T::D", "read", debugExtra: ["B::Hoisted"]);
            Assert.Contains(DeltaFailures(row, ["A::W"], debug: false), x => x.Contains("open_at_debug_extra", StringComparison.Ordinal) && x.Contains("Debug-only delta:", StringComparison.Ordinal));
        }

        /// <summary>G4: a shared-type row compares the client assemblies' writers by name and the rest by a pinned count.</summary>
        [Fact]
        public void Table_SharedRowComparesClientWritersAndCountsTheRest()
        {
            var row = Row("Check::Detail", "read", guard: "-", guardIn: []) with { OpenAt = ["ActaCheck::A", "#rest=2"] };
            var leaf = (string[] writers) => new Dictionary<string, OwRow> { ["Check::Detail"] = new OwRow("Check::Detail", "F", 2, new SortedSet<string>(writers, StringComparer.Ordinal)) };
            Assert.Empty(Run([row], leaf(["ActaCheck::A", "Curia.Api.X::Y", "Curia.Domain.Z::W"])).Where(x => x.StartsWith("row ", StringComparison.Ordinal)));
            var more = Run([row], leaf(["ActaCheck::A", "Curia.Api.X::Y", "Curia.Domain.Z::W", "Curia.Api.Q::R"])).Where(x => x.StartsWith("row ", StringComparison.Ordinal)).ToList();
            Assert.Single(more); Assert.Contains("writers outside the client assemblies: 3, table says #rest=2", more[0]);
            var client = Run([row], leaf(["ActaCheck::A", "ActaCheck::New", "Curia.Api.X::Y", "Curia.Domain.Z::W"])).Where(x => x.StartsWith("row ", StringComparison.Ordinal)).ToList();
            Assert.Single(client); Assert.Contains("open_at differs: +ActaCheck::New", client[0]);
        }

        private static OwnWordsRow GuardRow(string guard, string method) => Row("T::G", "guard-il", guard: guard, guardIn: [method]);

        [Fact]
        public void Table_GuardCalleeAbsent()
        {
            var flow = Fixture.Value;
            Assert.Null(OwnWordsTable.GuardInIl(flow, GuardRow("call:OwnWordsFixtures.FxCases::CalledByGuardSample", "OwnWordsFixtures.FxCases::GuardCallSample")));
            Assert.Equal("callee not called", OwnWordsTable.GuardInIl(flow, GuardRow("call:OwnWordsFixtures.FxCases::NotCalledAnywhere", "OwnWordsFixtures.FxCases::GuardCallSample")));
            var (t, l) = Baseline();
            var f = Run(t, l, guard: r => r.Key == "T::K1" ? "callee not called" : null);
            Assert.Single(f); Assert.Contains("row T::K1: guard set:a|b not found in T::G (IL)", f[0]);
        }

        [Fact]
        public void Table_GuardSetDiffers()
        {
            var flow = Fixture.Value;
            Assert.Null(OwnWordsTable.GuardInIl(flow, GuardRow("set:a|b", "OwnWordsFixtures.FxCases::GuardSample")));
            Assert.NotNull(OwnWordsTable.GuardInIl(flow, GuardRow("set:a", "OwnWordsFixtures.FxCases::GuardSample")));
            Assert.NotNull(OwnWordsTable.GuardInIl(flow, GuardRow("set:a|b|c", "OwnWordsFixtures.FxCases::GuardSample")));
            Assert.NotNull(OwnWordsTable.GuardInIl(flow, GuardRow("set:a|b", "OwnWordsFixtures.FxCases::NoSuchMethod")));
        }

        [Fact]
        public void Table_EvidenceLineMissing()
        {
            var (t, l) = Baseline();
            var f = Run(t, l, evidence: r => r.Key != "T::K7");
            Assert.Single(f); Assert.Contains("row T::K7: evidence line absent from its file", f[0]);
        }

        [Fact]
        public void Table_ReasonPrefixMissing()
        {
            var (t, l) = Baseline(); t[8] = t[8] with { Reason = "it is fine" };
            var f = Run(t, l); Assert.Single(f); Assert.Contains("row T::K8: reason blank, lacking its prefix", f[0]);
        }

        [Fact]
        public void Table_DuplicateKey()
        {
            var (t, l) = Baseline(); t.Add(t[0]);
            var f = Run(t, l); Assert.Single(f); Assert.Contains("row T::K0: duplicate key", f[0]);
        }

        [Fact]
        public void Table_OverBound()
        {
            var (t, l) = Baseline();
            for (var i = 20; i < OwnWordsTable.ReportBound + 1; i++) { var k = "T::K" + i; t.Add(Row(k)); l[k] = new OwRow(k, "F", 2, new SortedSet<string>(["A::W"], StringComparer.Ordinal)); }
            var f = Run(t, l); Assert.Single(f); Assert.Contains("above the bound", f[0]);
        }

        [Fact]
        public void Table_GuardIlBelowFloor()
        {
            var (t, l) = Baseline(); t[0] = t[0] with { Status = "read", Guard = "-", GuardIn = [] };
            var f = Run(t, l); Assert.Contains(f, x => x.Contains("below the floor"));
        }

        [Fact]
        public void Table_LeafWithNoRowPrintsAReadyLine()
        {
            var (t, l) = Baseline(); t.RemoveAt(19);
            var f = Run(t, l); Assert.Single(f); Assert.StartsWith("leaf T::K19 has no row; add: T::K19\tF\t2\tA::W", f[0]);
        }
    }
}
