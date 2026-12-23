// Errata G153 (R10.144): the own-words fence's analysis. A call-site fence over the IL of the twelve src assemblies:
// every OwnText made and every CellGrid.PutOwn and Box own-argument is given a constant, a closed form, a door's output,
// or a leaf that has a reasoned row. A parameter or a field is a closed form only if every call site or writer passes a
// closed form (a greatest fixpoint: zero callers is open). This is NOT data flow over values.
// The file is a port of a measuring program and keeps its shape; its analyzer warnings are disabled as a whole.
#nullable disable
// The whole file is silenced on purpose: it is a port of a measuring program, and AnalysisLevel latest-all (warnings as errors) otherwise rejects its naming (CA1707), culture (CA1305, CA1307, CA1309), null-check (CA1062) and static-member (CA1822) rules; the fence asserts behaviour, not style.
#pragma warning disable
using System.Diagnostics;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Curia.Architecture.Tests;

internal sealed record OwnWordsConfig(
    string[] SiteAssemblies, string OwnText, string Grid, string ShellWord, string Printed, string FrameBuilder, string FrameText,
    string[] Doors, Func<TypeDefinition, bool> TypeFilter);

internal sealed record OwSink(string Kind, string Assembly, string Method, int Offset, bool Closed, string[] Opens, bool Culture)
{
    /// <summary>The row keys of the open leaves the site reaches (generated display-class fields expanded to their writers).</summary>
    public List<string> RowKeys { get; } = new();
    public bool IsSink => Kind.StartsWith("S1", StringComparison.Ordinal) || Kind.StartsWith("S2", StringComparison.Ordinal) || Kind.StartsWith("S3-PutOwn", StringComparison.Ordinal) || Kind.StartsWith("S4", StringComparison.Ordinal);
}

internal sealed record OwRow(string Key, string Kind, int Reaches, SortedSet<string> OpenAt);

internal sealed record OwLeaf(string Cls, string Desc, string Where, int Off)
{
    public bool Open => Cls == "O";
    public override string ToString() => Cls switch { "O" or "N" => $"{Cls}[{Desc}]@{Where}+{Off:x}", "P" or "F" => $"{Cls}[{Desc}]", _ => Desc.Length == 0 ? Cls : $"{Cls}[{Desc}]" };
}

internal sealed class OwVal
{
    public TypeReference Type;
    public HashSet<OwLeaf> L = new();
    public int Local = -1;
    public HashSet<OwLeaf> KL = new(); // H3: the leaves of the KEYS written into a collection (tagged), read back only by Keys and enumeration
    public int ByRefParam = -1; // set when the value is a byref (out/ref) parameter of the method being read
    public string Prod = "?";
    public bool Inv;        // a CultureInfo.InvariantCulture value
    public bool NumBoxed;   // a culture-sensitive number boxed to object
    public string FieldKey; // set when the value was read from a shipped field (builders held in fields)
    public OwVal(TypeReference t, string prod) { Type = t; Prod = prod; }
    public OwVal With(IEnumerable<OwLeaf> l) { foreach (var x in l) L.Add(x); return this; }
}

internal sealed record OwSite(string Kind, MethodDefinition Method, int Off, OwVal Arg, string Extra);

internal sealed class OwnWordsFlow
{
    const string ConstantExpected = "System.Diagnostics.CodeAnalysis.ConstantExpectedAttribute";
    readonly OwnWordsConfig C;
    string[] SiteAssemblies => C.SiteAssemblies;
    readonly Dictionary<string, AssemblyDefinition> asms = new();
    readonly Dictionary<string, MethodDefinition> methods = new();
    readonly Dictionary<string, TypeDefinition> types = new();
    readonly DefaultAssemblyResolver resolver = new();
    Dictionary<string, HashSet<OwLeaf>> memo = new();
    Dictionary<string, HashSet<OwLeaf>> prevSum = new();
    HashSet<string> inProgress = new();
    List<OwSite> sites = new();
    public List<string> Failures = new();
    public Dictionary<string, int> OtherCounts = new();
    TypeReference pendingConstrained;
    // symbolic closure data (final round wins)
    Dictionary<string, List<(string Caller, HashSet<OwLeaf> Leaves)>> ParamFlows = new();
    Dictionary<string, int> CallCount = new();
    Dictionary<string, List<(string Writer, bool InCctor, HashSet<OwLeaf> Leaves)>> Writers = new();
    HashSet<string> AddrFields = new();
    HashSet<string> AddressTaken = new();
    public List<(string Caller, string File, string Callee, HashSet<OwLeaf> Command)> PrintedCommandCalls = new();
    public Dictionary<string, int> DoorUses = new();
    Dictionary<string, string> paramDesc = new();
    Dictionary<string, string> AutoSetter = new();

    string[] DoorOf => C.Doors;

    public OwnWordsFlow(OwnWordsConfig config, IEnumerable<string> dllPaths)
    {
        C = config;
        var dirs = dllPaths.Select(Path.GetDirectoryName).Distinct().ToList();
        foreach (var d in dirs) resolver.AddSearchDirectory(d);
        resolver.AddSearchDirectory(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
        foreach (var f in dllPaths)
        {
            var n = Path.GetFileNameWithoutExtension(f);
            var bytes = File.ReadAllBytes(f);
            var p = new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false };
            var ad = AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), p);
            var pdb = Path.ChangeExtension(f, ".pdb");
            asms[n] = ad;
            foreach (var t in ad.MainModule.GetTypes())
            {
                if (!C.TypeFilter(t)) continue;
                types[t.FullName] = t;
                foreach (var m in t.Methods) methods[m.FullName] = m;
            }
        }
    }

    /// <summary>The number of analyses made in this process (OW4 holds the real one at one).</summary>
    public static int Analyses;
    // ------------------------------------------------------------ type helpers
    static readonly HashSet<string> NumericNames = new()
    {
        "System.Int32","System.UInt32","System.Int64","System.UInt64","System.Int16","System.UInt16","System.Byte","System.SByte",
        "System.Boolean","System.Double","System.Single","System.Decimal","System.DateTimeOffset","System.TimeSpan","System.DateTime","System.IntPtr","System.UIntPtr",
        "System.Guid","System.DateOnly","System.TimeOnly",
    };
    bool IsEnumT(TypeReference t)
    {
        if (t == null) return false;
        try { if (types.TryGetValue(t.FullName, out var td)) return td.IsEnum; var d = t.Resolve(); return d != null && d.IsEnum; } catch { return false; }
    }
    bool Numeric(TypeReference t)
    {
        if (t == null) return false;
        if (t is ByReferenceType br) return Numeric(br.ElementType);
        if (t is GenericInstanceType g && g.ElementType.FullName == "System.Nullable`1") return Numeric(g.GenericArguments[0]);
        if (NumericNames.Contains(t.FullName)) return true;
        if (t is GenericParameter) return false;
        if (t.IsPrimitive && t.FullName != "System.Char") return true;
        return IsEnumT(t);
    }
    // a number whose string form depends on the current culture (not enums, bool, Guid)
    bool CultureSensitive(TypeReference t)
    {
        if (t == null) return false;
        if (t is ByReferenceType br) return CultureSensitive(br.ElementType);
        if (t is GenericInstanceType g && g.ElementType.FullName == "System.Nullable`1") return CultureSensitive(g.GenericArguments[0]);
        if (t is GenericParameter) return false;
        if (IsEnumT(t)) return false;
        var n = t.FullName;
        if (n == "System.Boolean" || n == "System.Guid") return false;
        return NumericNames.Contains(n) || (t.IsPrimitive && n != "System.Char");
    }
    static bool IsVoidT(TypeReference t) => t.MetadataType == MetadataType.Void || (t is IModifierType mt && IsVoidT(mt.ElementType));
    bool IsString(TypeReference t) => t != null && (t.FullName == "System.String" || (t is ByReferenceType b && b.ElementType.FullName == "System.String"));
    bool Carries(TypeReference t)
    {
        if (t == null) return true;
        if (t is ByReferenceType br) return Carries(br.ElementType);
        if (t is GenericParameter) return true;
        var n = t.FullName;
        if (n == "System.String" || n == "System.Object" || n == "System.Char" || n == "System.Text.Rune" || n == "System.Text.StringBuilder") return true;
        if (t is ArrayType at) return Carries(at.ElementType);
        if (t is GenericInstanceType g) return g.GenericArguments.Any(Carries);
        if (t is PointerType) return false;
        if (n.StartsWith("System.Collections.") || n == "System.ValueType" || n == "System.Delegate") return true;
        return false;
    }
    static string Norm(string n) => n.StartsWith("<") && n.EndsWith(">k__BackingField") ? n.Substring(1, n.Length - 1 - ">k__BackingField".Length) : n;
    static bool GenName(string n) => n.Contains('<') || n.Contains('>');
    bool Shipped(MethodReference m) => methods.ContainsKey(m.GetElementMethod().FullName);
    static string Short(TypeReference t) => t.FullName.Replace("Curia.Client.Cli.", "").Replace("Curia.Client.", "").Replace("Curia.", "");
    static string OuterName(TypeDefinition t) { while (t.DeclaringType != null) t = t.DeclaringType; return t.FullName; }
    static string SrcMethodName(MethodDefinition m)
    {
        var dt = m.DeclaringType; var n = m.Name;
        if (n.StartsWith("<") && n.Contains('>')) { var i = n.IndexOf('>'); return n.Substring(1, i - 1) + (n.Contains("b__") ? "~lambda" : ""); }
        if (dt.Name.StartsWith("<") && dt.Name.Contains('>')) { var s = dt.Name; return s.Substring(1, s.IndexOf('>') - 1) + (n == "MoveNext" ? "~async" : ""); }
        return n;
    }
    readonly Dictionary<MethodDefinition, string> keyCache = new();
    readonly Dictionary<string, MethodDefinition> keyMethod = new();
    string Key(MethodDefinition m) { if (!keyCache.TryGetValue(m, out var k)) { keyCache[m] = k = OuterName(m.DeclaringType).Replace("Curia.Client.Cli.", "").Replace("Curia.Client.", "") + "::" + SrcMethodName(m); keyMethod.TryAdd(k, m); } return k; }
    static string FileLine(MethodDefinition m, int off)
    {
        try
        {
            if (!m.DebugInformation.HasSequencePoints) return "";
            SequencePoint best = null;
            foreach (var sp in m.DebugInformation.SequencePoints) { if (sp.IsHidden) continue; if (sp.Offset <= off) best = sp; else break; }
            return best == null ? "" : Path.GetFileName(best.Document.Url) + ":" + best.StartLine;
        }
        catch { return ""; }
    }

    // ------------------------------------------------------------ interpreter
    static Instruction[] Succ(Instruction i, Instruction next)
    {
        var c = i.OpCode;
        switch (c.FlowControl)
        {
            case FlowControl.Branch: return new[] { (Instruction)i.Operand };
            case FlowControl.Cond_Branch:
                if (i.Operand is Instruction[] sw) return sw.Append(next).Where(x => x != null).ToArray();
                return new[] { (Instruction)i.Operand, next }.Where(x => x != null).ToArray();
            case FlowControl.Return: case FlowControl.Throw: return Array.Empty<Instruction>();
            default:
                if (c.Code == Code.Leave || c.Code == Code.Leave_S) return new[] { (Instruction)i.Operand };
                if (c.Code == Code.Endfinally || c.Code == Code.Endfilter || c.Code == Code.Rethrow || c.Code == Code.Jmp) return Array.Empty<Instruction>();
                return next == null ? Array.Empty<Instruction>() : new[] { next };
        }
    }

    // G1 (gate B): what a method writes through its byref (out/ref) parameters, by parameter index; read back by the caller as the leaves of the argument's local.
    Dictionary<int, HashSet<OwLeaf>> curOut = new();
    Dictionary<int, HashSet<OwLeaf>> lastOut = new();
    HashSet<OwLeaf> OutOf(int pi) { if (!curOut.TryGetValue(pi, out var set)) curOut[pi] = set = new(); return set; }

    /// <summary>The leaves the callee writes through its byref parameter <paramref name="pi"/> (the summary of the callee's last read; the previous round's while it is being read).</summary>
    HashSet<OwLeaf> OutSummary(MethodDefinition def, int pi)
    {
        Summary(def);
        var key = def.FullName + "#out" + pi;
        if (memo.TryGetValue(key, out var r)) return r;
        return prevSum.TryGetValue(key, out var pv) ? pv : new HashSet<OwLeaf>();
    }

    static bool IsKeyLeaf(OwLeaf l) => l.Where.EndsWith("#key", StringComparison.Ordinal);
    static OwLeaf KeyOf(OwLeaf l) => IsKeyLeaf(l) ? l : l with { Where = l.Where + "#key" };

    HashSet<OwLeaf> Summary(MethodDefinition m)
    {
        var k = m.FullName;
        if (memo.TryGetValue(k, out var r)) return r;
        if (!inProgress.Add(k)) return prevSum.TryGetValue(k, out var pv) ? pv : new HashSet<OwLeaf>();
        var sv = (curFlows, curWrites, curCalls, curPC, curAddr, pendingConstrained, curOut);
        try { r = Run(m, record: false); } finally { inProgress.Remove(k); (curFlows, curWrites, curCalls, curPC, curAddr, pendingConstrained, curOut) = sv; }
        memo[k] = r;
        foreach (var (pi, set) in lastOut) memo[k + "#out" + pi] = set;
        return r;
    }

    HashSet<OwLeaf> Run(MethodDefinition m, bool record)
    {
        var ret = new HashSet<OwLeaf>();
        if (!m.HasBody) return new HashSet<OwLeaf> { new OwLeaf("O", "nobody " + Key(m), Key(m), 0) };
        var body = m.Body; var ins = body.Instructions;
        if (ins.Count == 0) return ret;
        var locals = new HashSet<OwLeaf>[body.Variables.Count];
        for (int i = 0; i < locals.Length; i++) locals[i] = new HashSet<OwLeaf>();
        var invLocal = new bool[body.Variables.Count];
        List<OwSite> localSites = null;
        List<(string, HashSet<OwLeaf>, string, int)> localFlows = null;
        for (int pass = 0; pass < 6; pass++)
        {
            var before = locals.Select(s => s.Count).ToArray();
            ret = new HashSet<OwLeaf>();
            localSites = new List<OwSite>();
            curFlows = new List<(string, string, HashSet<OwLeaf>)>();
            curWrites = new List<(string, string, bool, HashSet<OwLeaf>)>();
            curCalls = new List<string>();
            curPC = new List<(string, string, string, HashSet<OwLeaf>)>();
            curAddr = new List<string>();
            curOut = new();
            var index = new Dictionary<Instruction, int>();
            for (int i = 0; i < ins.Count; i++) index[ins[i]] = i;
            var state = new Dictionary<int, OwVal[]>();
            var work = new Stack<int>();
            void Enter(int i, OwVal[] st)
            {
                if (!state.TryGetValue(i, out var old)) { state[i] = st; work.Push(i); return; }
                if (old.Length != st.Length) return;
                bool changed = false;
                var merged = new OwVal[old.Length];
                for (int k = 0; k < old.Length; k++)
                {
                    var nv = new OwVal(old[k].Type ?? st[k].Type, old[k].Prod == st[k].Prod ? old[k].Prod : "join") { Local = old[k].Local == st[k].Local ? old[k].Local : -1, ByRefParam = old[k].ByRefParam == st[k].ByRefParam ? old[k].ByRefParam : -1, Inv = old[k].Inv && st[k].Inv, NumBoxed = old[k].NumBoxed || st[k].NumBoxed };
                    nv.L.UnionWith(old[k].L); nv.L.UnionWith(st[k].L); nv.KL.UnionWith(old[k].KL); nv.KL.UnionWith(st[k].KL);
                    if (nv.L.Count != old[k].L.Count || nv.Prod != old[k].Prod) changed = true;
                    merged[k] = nv;
                }
                if (changed) { state[i] = merged; work.Push(i); }
            }
            Enter(0, Array.Empty<OwVal>());
            foreach (var h in body.ExceptionHandlers)
            {
                var ex = new OwVal(h.CatchType, "exception").With(new[] { new OwLeaf("O", "exception", Key(m), h.HandlerStart.Offset) });
                if (h.HandlerType == ExceptionHandlerType.Catch || h.HandlerType == ExceptionHandlerType.Filter) Enter(index[h.HandlerStart], new[] { ex });
                else Enter(index[h.HandlerStart], Array.Empty<OwVal>());
                if (h.FilterStart != null) Enter(index[h.FilterStart], new[] { ex });
            }
            int guard = 0;
            while (work.Count > 0)
            {
                if (++guard > 200000) { Failures.Add("guard " + Key(m)); break; }
                var i0 = work.Pop();
                var st = new List<OwVal>(state[i0]);
                int i = i0;
                while (true)
                {
                    var ins1 = ins[i];
                    try { Step(m, ins1, st, locals, invLocal, ret, localSites); }
                    catch (Exception e) { Failures.Add($"{Key(m)}@{ins1.Offset:x} {ins1.OpCode}: {e.GetType().Name} {e.Message}"); break; }
                    var next = i + 1 < ins.Count ? ins[i + 1] : null;
                    var succ = Succ(ins1, next);
                    if (succ.Length == 0) break;
                    bool fall = succ.Length == 1 && succ[0] == next && ins1.OpCode.FlowControl != FlowControl.Branch && ins1.OpCode.Code != Code.Leave && ins1.OpCode.Code != Code.Leave_S;
                    if (ins1.OpCode.Code == Code.Leave || ins1.OpCode.Code == Code.Leave_S) st.Clear();
                    if (fall && !state.ContainsKey(i + 1)) { state[i + 1] = st.ToArray(); i++; continue; }
                    foreach (var s in succ) Enter(index[s], st.ToArray());
                    break;
                }
            }
            if (before.SequenceEqual(locals.Select(s => s.Count))) break;
        }
        
        if (record)
        {
            var dd = new Dictionary<(string, int, string), OwSite>();
            foreach (var x in localSites) dd[(x.Method.FullName, x.Off, x.Kind)] = x;
            sites.AddRange(dd.Values);
            // flows are recorded only from the top-level run of each method (final pass), de-duplicated by call site
            foreach (var (k, caller, lv) in curFlows)
            {
                if (!ParamFlows.TryGetValue(k, out var l)) ParamFlows[k] = l = new();
                l.RemoveAll(x => x.Caller == caller);
                l.Add((caller, lv));
            }
            var seenW = new Dictionary<(string, string), (string, string, bool, HashSet<OwLeaf>)>();
            foreach (var w in curWrites) seenW[(w.Item1, w.Item2)] = w;
            foreach (var w in seenW.Values)
            {
                if (!Writers.TryGetValue(w.Item1, out var l)) Writers[w.Item1] = l = new();
                l.RemoveAll(x => x.Writer == w.Item2);
                l.Add((w.Item2, w.Item3, w.Item4));
            }
            foreach (var c in curCalls.Distinct()) { }
            var seenCalls = new HashSet<string>(curCalls);
            foreach (var c in seenCalls) CallCount[c] = CallCount.GetValueOrDefault(c) + 1;
            foreach (var a in curAddr) AddrFields.Add(a);
            var seenPc = new Dictionary<string, (string, string, string, HashSet<OwLeaf>)>();
            foreach (var pc in curPC) seenPc[pc.Item1 + "|" + pc.Item2] = pc;
            foreach (var pc in seenPc.Values) PrintedCommandCalls.Add((pc.Item1, pc.Item2, pc.Item3, pc.Item4));
        }
        lastOut = curOut;
        return ret;
    }

    List<(string, string, HashSet<OwLeaf>)> curFlows;                 // (param key, caller key+off, leaves)
    List<(string, string, bool, HashSet<OwLeaf>)> curWrites;          // (field key, writer key+off, in cctor, leaves)
    List<string> curCalls;                                          // callee full name per call site (counted per site)
    List<(string, string, string, HashSet<OwLeaf>)> curPC;            // (caller+off, file:line, callee, command leaves)
    List<string> curAddr;

    static int ArgIndex(MethodDefinition m, Instruction i)
    {
        switch (i.OpCode.Code) { case Code.Ldarg_0: return 0; case Code.Ldarg_1: return 1; case Code.Ldarg_2: return 2; case Code.Ldarg_3: return 3; }
        if (i.Operand is ParameterDefinition p) return p == m.Body.ThisParameter ? 0 : p.Index + (m.HasThis ? 1 : 0);
        if (i.Operand is int n) return n;
        return 0;
    }
    static int LocIndex(Instruction i)
    {
        switch (i.OpCode.Code)
        {
            case Code.Ldloc_0: case Code.Stloc_0: return 0; case Code.Ldloc_1: case Code.Stloc_1: return 1;
            case Code.Ldloc_2: case Code.Stloc_2: return 2; case Code.Ldloc_3: case Code.Stloc_3: return 3;
        }
        return ((VariableDefinition)i.Operand).Index;
    }
    OwVal Num(string prod) => new OwVal(null, prod).With(new[] { new OwLeaf("C3", "", "", 0) });
    HashSet<OwLeaf> Clean(TypeReference t, IEnumerable<OwLeaf> l)
    {
        if (Numeric(t)) return new HashSet<OwLeaf> { new OwLeaf("C3", "", "", 0) };
        if (t != null && t.FullName == C.ShellWord) return new HashSet<OwLeaf> { new OwLeaf("C4", "ShellWord", "", 0) };
        return new HashSet<OwLeaf>(l);
    }
    string ParamKey(MethodDefinition m, int k) => m.FullName + "#" + k;
    string ParamLabel(MethodDefinition m, int k) => Short(m.DeclaringType) + "::" + m.Name + "(" + m.Parameters[k].Name + ")";

    void Step(MethodDefinition m, Instruction ins, List<OwVal> st, HashSet<OwLeaf>[] locals, bool[] invLocal, HashSet<OwLeaf> ret, List<OwSite> localSites)
    {
        var code = ins.OpCode.Code;
        OwVal Pop() { var v = st[^1]; st.RemoveAt(st.Count - 1); return v; }
        void Push(OwVal v) => st.Add(v);
        var where = Key(m);
        switch (code)
        {
            case Code.Constrained: pendingConstrained = (TypeReference)ins.Operand; return;
            case Code.Nop: case Code.Break: case Code.Tail: case Code.Volatile: case Code.Unaligned: case Code.Readonly: return;
            case Code.Ldnull: Push(new OwVal(null, "ldnull").With(new[] { new OwLeaf("C1", "null", "", 0) })); return;
            case Code.Ldstr: Push(new OwVal(m.Module.TypeSystem.String, "ldstr").With(new[] { new OwLeaf("C1", "", "", 0) })); return;
            case Code.Ldc_I4: case Code.Ldc_I4_S: case Code.Ldc_I8: case Code.Ldc_R4: case Code.Ldc_R8:
            case Code.Ldc_I4_0: case Code.Ldc_I4_1: case Code.Ldc_I4_2: case Code.Ldc_I4_3: case Code.Ldc_I4_4: case Code.Ldc_I4_5: case Code.Ldc_I4_6: case Code.Ldc_I4_7: case Code.Ldc_I4_8: case Code.Ldc_I4_M1:
                Push(Num("ldc")); return;
            case Code.Ldtoken: Push(Num("ldtoken")); return;
            case Code.Dup: { var v = st[^1]; Push(v); return; }
            case Code.Pop: Pop(); return;
            case Code.Ldarg: case Code.Ldarg_S: case Code.Ldarg_0: case Code.Ldarg_1: case Code.Ldarg_2: case Code.Ldarg_3: case Code.Ldarga: case Code.Ldarga_S:
            {
                var ix = ArgIndex(m, ins);
                if (m.HasThis && ix == 0) { Push(new OwVal(m.DeclaringType, "ldarg this")); return; }
                var pi = ix - (m.HasThis ? 1 : 0);
                var p = m.Parameters[pi];
                var v = new OwVal(p.ParameterType, "ldarg " + p.Name);
                if (p.ParameterType is ByReferenceType) v.ByRefParam = pi;
                bool constExp = p.CustomAttributes.Any(a => a.AttributeType.FullName == ConstantExpected);
                bool ownWord = m.DeclaringType.FullName == C.Grid && m.Name == "Box" && (p.Name == "ownTitle" || p.Name == "ownRight");
                if (Numeric(p.ParameterType)) v.L.Add(new OwLeaf("C3", "", "", 0));
                else if (constExp || ownWord) v.L.Add(new OwLeaf("C5", ownWord ? "own-word param " + p.Name : "ConstantExpected " + p.Name, "", 0));
                else if (Carries(p.ParameterType)) { var key = ParamKey(m, pi); paramDesc[key] = ParamLabel(m, pi); v.L.Add(new OwLeaf("P", key, "", 0)); }
                if (CultureSensitive(p.ParameterType)) { /* number: formatting decides */ }
                Push(v); return;
            }
            case Code.Starg: case Code.Starg_S: Pop(); return;
            case Code.Ldloc: case Code.Ldloc_S: case Code.Ldloc_0: case Code.Ldloc_1: case Code.Ldloc_2: case Code.Ldloc_3: case Code.Ldloca: case Code.Ldloca_S:
            {
                var ix = LocIndex(ins); var t = m.Body.Variables[ix].VariableType;
                var v = new OwVal(t, "ldloc") { Local = ix };
                v.L = Clean(t, new HashSet<OwLeaf>(locals[ix].Where(l => !IsKeyLeaf(l))));
                v.KL = new HashSet<OwLeaf>(locals[ix].Where(IsKeyLeaf));
                if (invLocal[ix] && (t.FullName.Contains("CultureInfo") || t.FullName.Contains("IFormatProvider"))) v.Inv = true;
                Push(v); return;
            }
            case Code.Stloc: case Code.Stloc_S: case Code.Stloc_0: case Code.Stloc_1: case Code.Stloc_2: case Code.Stloc_3:
            { var ix = LocIndex(ins); var v = Pop(); locals[ix].UnionWith(Clean(m.Body.Variables[ix].VariableType, v.L)); locals[ix].UnionWith(v.KL); if (v.Inv) invLocal[ix] = true; return; }
            case Code.Ret: if (!IsVoidT(m.ReturnType)) ret.UnionWith(Clean(m.ReturnType, Pop().L)); return;
            case Code.Throw: Pop(); return;
            case Code.Call: case Code.Callvirt: case Code.Newobj: Call(m, ins, st, locals, invLocal, localSites); return;
            case Code.Calli: { var sig = (CallSite)ins.Operand; Pop(); for (int k = 0; k < sig.Parameters.Count; k++) Pop(); if (sig.HasThis) Pop(); if (!IsVoidT(sig.ReturnType)) Push(new OwVal(sig.ReturnType, "calli").With(new[] { new OwLeaf("O", "calli", where, ins.Offset) })); return; }
            case Code.Ldftn: case Code.Ldvirtftn:
            {
                if (code == Code.Ldvirtftn) Pop();
                var mr = (MethodReference)ins.Operand; var d = mr.DeclaringType.FullName;
                if ((d == C.OwnText && (mr.Name == ".ctor" || mr.Name == "set_Text")) || (d == C.Grid && (mr.Name == "PutOwn" || mr.Name == "Box")))
                    localSites.Add(new OwSite("S3-ldftn:" + d + "::" + mr.Name, m, ins.Offset, new OwVal(null, "ldftn"), ""));
                var v = new OwVal(null, "ldftn " + mr.Name);
                if (IsDoorM(mr, out _)) v.L.Add(new OwLeaf("C4", DoorName(mr), "", 0));
                else if (Shipped(mr)) { var def = methods[mr.GetElementMethod().FullName]; foreach (var l in Summary(def)) v.L.Add(l); }
                else v.L.Add(new OwLeaf("O", "delegate-bcl " + mr.DeclaringType.Name + "::" + mr.Name, where, ins.Offset));
                Push(v); return;
            }
            case Code.Ldfld: case Code.Ldflda:
            {
                var obj = Pop(); var f = (FieldReference)ins.Operand;
                var v = new OwVal(f.FieldType, "ldfld " + Short(f.DeclaringType) + "." + Norm(f.Name));
                                if (types.ContainsKey(f.DeclaringType.FullName))
                {
                    if (Numeric(f.FieldType)) v.L.Add(new OwLeaf("C3", "", "", 0));
                    else if (Carries(f.FieldType)) v.L.Add(new OwLeaf("F", f.FullName, "", 0));
                    v.FieldKey = f.FullName;
                }
                else v.L.UnionWith(Clean(f.FieldType, obj.L));
                Push(v); return;
            }
            case Code.Ldsfld: case Code.Ldsflda:
            {
                var f = (FieldReference)ins.Operand;
                var v = new OwVal(f.FieldType, "ldsfld " + Short(f.DeclaringType) + "." + f.Name);
                if (code == Code.Ldsflda) curAddr.Add(f.FullName);
                if (f.DeclaringType.FullName == "System.String" && f.Name == "Empty") v.L.Add(new OwLeaf("C1", "String.Empty", "", 0));
                else if (f.DeclaringType.FullName == "System.Globalization.CultureInfo" && f.Name == "InvariantCulture") v.Inv = true;
                else if (Numeric(f.FieldType)) v.L.Add(new OwLeaf("C3", "", "", 0));
                else if (types.ContainsKey(f.DeclaringType.FullName)) { if (Carries(f.FieldType)) v.L.Add(new OwLeaf("F", f.FullName, "", 0)); }
                else if (Carries(f.FieldType) && !(f.DeclaringType.Name == "ImmutableArray`1" && f.Name == "Empty")) v.L.Add(new OwLeaf("O", "ldsfld-bcl " + Short(f.DeclaringType) + "." + f.Name, where, ins.Offset));
                Push(v); return;
            }
            case Code.Stfld: { var val = Pop(); var obj = Pop(); var f = (FieldReference)ins.Operand; if (types.ContainsKey(f.DeclaringType.FullName) && !AutoSetter.ContainsKey(m.FullName)) curWrites.Add((f.FullName, where + "+" + ins.Offset.ToString("x"), m.Name == ".cctor", Clean(f.FieldType, val.L))); return; }
            case Code.Stsfld: { var val = Pop(); var f = (FieldReference)ins.Operand; if (types.ContainsKey(f.DeclaringType.FullName)) curWrites.Add((f.FullName, where + "+" + ins.Offset.ToString("x"), m.Name == ".cctor", Clean(f.FieldType, val.L))); return; }
            case Code.Box: case Code.Unbox_Any: case Code.Castclass: case Code.Isinst: case Code.Unbox:
            {
                var v = Pop(); var t = (TypeReference)ins.Operand;
                var nv = new OwVal(t, code.ToString().ToLower() + " " + v.Prod) { Local = v.Local, Inv = v.Inv };
                if (code == Code.Box && CultureSensitive(v.Type ?? t)) nv.NumBoxed = true;
                nv.L = Numeric(t) || (code == Code.Box && Numeric(v.Type)) ? new HashSet<OwLeaf> { new OwLeaf("C3", "", "", 0) } : new HashSet<OwLeaf>(v.L);
                Push(nv); return;
            }
            case Code.Newarr: { Pop(); Push(new OwVal(null, "newarr")); return; }
            case Code.Ldlen: Pop(); Push(Num("ldlen")); return;
            case Code.Ldelem_Any: case Code.Ldelem_Ref: case Code.Ldelem_I: case Code.Ldelem_I1: case Code.Ldelem_I2: case Code.Ldelem_I4: case Code.Ldelem_I8:
            case Code.Ldelem_U1: case Code.Ldelem_U2: case Code.Ldelem_U4: case Code.Ldelem_R4: case Code.Ldelem_R8: case Code.Ldelema:
            {
                Pop(); var arr = Pop(); var v = new OwVal(null, "ldelem");
                bool numericElem = code != Code.Ldelem_Ref && code != Code.Ldelem_Any && code != Code.Ldelema;
                if (numericElem) v.L.Add(new OwLeaf("C3", "", "", 0));
                else if (code == Code.Ldelem_Any && ins.Operand is TypeReference te && Numeric(te)) v.L.Add(new OwLeaf("C3", "", "", 0));
                else v.L.UnionWith(arr.L);
                Push(v); return;
            }
            case Code.Stelem_Any: case Code.Stelem_Ref: case Code.Stelem_I: case Code.Stelem_I1: case Code.Stelem_I2: case Code.Stelem_I4: case Code.Stelem_I8: case Code.Stelem_R4: case Code.Stelem_R8:
            { var val = Pop(); Pop(); var arr = Pop(); arr.L.UnionWith(val.L); if (arr.Local >= 0) locals[arr.Local].UnionWith(val.L); return; }
            case Code.Ldind_Ref: case Code.Ldind_I: case Code.Ldobj: { var a = Pop(); var v = new OwVal(null, "ldind"); v.L.UnionWith(a.L); Push(v); return; }
            case Code.Ldind_I1: case Code.Ldind_I2: case Code.Ldind_I4: case Code.Ldind_I8: case Code.Ldind_U1: case Code.Ldind_U2: case Code.Ldind_U4: case Code.Ldind_R4: case Code.Ldind_R8: Pop(); Push(Num("ldind")); return;
            case Code.Stind_Ref: case Code.Stind_I: case Code.Stind_I1: case Code.Stind_I2: case Code.Stind_I4: case Code.Stind_I8: case Code.Stind_R4: case Code.Stind_R8: case Code.Stobj:
            { var val = Pop(); var a = Pop(); a.L.UnionWith(val.L); if (a.Local >= 0) locals[a.Local].UnionWith(val.L); if (a.ByRefParam >= 0) OutOf(a.ByRefParam).UnionWith(val.L); return; }
            case Code.Initobj: Pop();
                if (((TypeReference)ins.Operand).FullName == C.OwnText) localSites.Add(new OwSite("initobj-OwnText", m, ins.Offset, new OwVal(null, "initobj"), "")); return;
            case Code.Endfilter: Pop(); return;
            case Code.Switch: Pop(); return;
            case Code.Brtrue: case Code.Brtrue_S: case Code.Brfalse: case Code.Brfalse_S: Pop(); return;
            case Code.Beq: case Code.Beq_S: case Code.Bne_Un: case Code.Bne_Un_S: case Code.Bge: case Code.Bge_S: case Code.Bgt: case Code.Bgt_S: case Code.Ble: case Code.Ble_S: case Code.Blt: case Code.Blt_S:
            case Code.Bge_Un: case Code.Bge_Un_S: case Code.Bgt_Un: case Code.Bgt_Un_S: case Code.Ble_Un: case Code.Ble_Un_S: case Code.Blt_Un: case Code.Blt_Un_S: Pop(); Pop(); return;
            case Code.Br: case Code.Br_S: case Code.Leave: case Code.Leave_S: case Code.Endfinally: case Code.Rethrow: return;
            case Code.Sizeof: Push(Num("sizeof")); return;
            case Code.Mkrefany: Pop(); Push(Num("mkrefany")); return;
        }
        int pops = PopCount(ins.OpCode.StackBehaviourPop), pushes = PushCount(ins.OpCode.StackBehaviourPush);
        for (int k = 0; k < pops; k++) Pop();
        for (int k = 0; k < pushes; k++) Push(Num(code.ToString()));
        if (pops > 0 || pushes > 0) OtherCounts["generic " + code] = OtherCounts.GetValueOrDefault("generic " + code) + 1;
    }
    static int PopCount(StackBehaviour b) => b switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref => 3,
        _ => 0,
    };
    static int PushCount(StackBehaviour b) => b switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
        StackBehaviour.Push1_push1 => 2,
        _ => 0,
    };

    // door table (section 12 R5): by callee. quotedParams = argument positions whose value the door quotes (null: the callee is a door for every argument)
    bool IsDoorM(MethodReference mr, out int[] quotedParams)
    {
        quotedParams = null;
        var d = mr.DeclaringType.FullName + "::" + mr.Name + "(";
        foreach (var x in DoorOf) if (d.StartsWith(x)) return true;
        if (mr.DeclaringType.FullName == C.Printed && (mr.Name == "Span" || mr.Name == "AsAgent")) { quotedParams = new[] { 1 }; return true; }
        return false;
    }
    static string DoorName(MethodReference mr) => Short(mr.DeclaringType) + "::" + mr.Name;

    static readonly HashSet<string> FormatNames = new() { "ToString", "Format", "Concat", "AppendFormatted", "ToStringAndClear" };

    void Call(MethodDefinition m, Instruction ins, List<OwVal> st, HashSet<OwLeaf>[] locals, bool[] invLocal, List<OwSite> localSites)
    {
        var code = ins.OpCode.Code;
        var mr = (MethodReference)ins.Operand;
        OwVal Pop() { var v = st[^1]; st.RemoveAt(st.Count - 1); return v; }
        var args = new OwVal[mr.Parameters.Count];
        for (int k = args.Length - 1; k >= 0; k--) args[k] = Pop();
        OwVal recv = null;
        if (mr.HasThis && code != Code.Newobj) recv = Pop();
        var decl = mr.DeclaringType.FullName;
        MethodDefinition constrainedDef = null;
        if (pendingConstrained != null && decl == "System.Object" && mr.Name == "ToString")
        {
            decl = pendingConstrained.FullName;
            if (types.TryGetValue(decl, out var ctd)) constrainedDef = ctd.Methods.FirstOrDefault(x => x.Name == "ToString" && x.Parameters.Count == 0 && x.HasBody);
        }
        var constrainedType = pendingConstrained; pendingConstrained = null;
        var where = Key(m);
        var ret = mr.ReturnType;
        bool isVoid = IsVoidT(ret);
        var here = where + "+" + ins.Offset.ToString("x");

        // flows into shipped parameters and call counts
        MethodDefinition flowDef = null;
        if (methods.TryGetValue(mr.GetElementMethod().FullName, out var fd) && fd.Parameters.Count == args.Length) flowDef = fd;
        if (flowDef != null && AutoSetter.TryGetValue(flowDef.FullName, out var setField) && args.Length == 1)
            curWrites.Add((setField, here, false, Clean(flowDef.Parameters[0].ParameterType, args[0].L)));
        if (flowDef != null)
        {
            curCalls.Add(flowDef.FullName);
            for (int k = 0; k < args.Length; k++) curFlows.Add((ParamKey(flowDef, k), here, new HashSet<OwLeaf>(args[k].L)));
        }

        // sinks
        if (decl == C.OwnText)
        {
            if (mr.Name == ".ctor") localSites.Add(new OwSite(code == Code.Newobj ? "S1-newobj" : "S1-call", m, ins.Offset, args[0], ""));
            else if (mr.Name == "set_Text") localSites.Add(new OwSite("S2-set_Text", m, ins.Offset, args[0], ""));
        }
        if (decl == C.Grid && mr.Name == "PutOwn") localSites.Add(new OwSite("S3-PutOwn", m, ins.Offset, args[2], ""));
        if (decl == C.Grid && mr.Name == "Box")
            for (int k = 0; k < mr.Parameters.Count; k++)
                if (mr.Parameters[k].Name == "ownTitle" || mr.Parameters[k].Name == "ownRight")
                    localSites.Add(new OwSite("S4-Box:" + mr.Parameters[k].Name, m, ins.Offset, args[k], ""));

        // G1: a value written through an out/ref argument reaches the caller's local (a shipped callee: its own writes; a BCL callee: what flowed in).
        for (int k = 0; k < args.Length; k++)
        {
            if (mr.Parameters[k].ParameterType is not ByReferenceType brt || !Carries(brt.ElementType) || Numeric(brt.ElementType)) continue;
            HashSet<OwLeaf> written;
            if (IsDoorM(mr, out _)) continue;
            if (Shipped(mr) && methods[mr.GetElementMethod().FullName] is { } cdef)
                written = cdef.IsAbstract || !cdef.HasBody ? new HashSet<OwLeaf> { new OwLeaf("O", "abstract out " + Short(mr.DeclaringType) + "::" + mr.Name, where, ins.Offset) } : OutSummary(cdef, k - 0);
            else
            {
                // a BCL instance method hands out what its receiver holds (Dictionary.TryGetValue's key is not what comes out); a static one, what its other arguments hold
                written = new HashSet<OwLeaf>();
                if (recv != null) written.UnionWith(recv.L);
                // Amendment to H4: an INSTANCE Try* method of a System.Collections.* type (and ConditionalWeakTable.TryGetValue) hands out its RECEIVER's leaves only (a lookup's key is never the value that comes out);
                // every other BCL out-method unions its receiver and all its other arguments (static parsers, converters, instance methods of other types, ImmutableInterlocked.Try*)
                var collectionLookup = recv != null && mr.Name.StartsWith("Try", StringComparison.Ordinal)
                    && (decl.StartsWith("System.Collections.", StringComparison.Ordinal) || (decl == "System.Runtime.CompilerServices.ConditionalWeakTable`2" && mr.Name == "TryGetValue"));
                if (!collectionLookup)
                    for (int j = 0; j < args.Length; j++) if (j != k) written.UnionWith(args[j].L);
            }

            if (args[k].Local >= 0) locals[args[k].Local].UnionWith(written);
            if (args[k].ByRefParam >= 0) OutOf(args[k].ByRefParam).UnionWith(written);
            if (args[k].FieldKey != null && args[k].Local < 0) curWrites.Add((args[k].FieldKey, here, false, new HashSet<OwLeaf>(written)));   // a local hoisted into a state machine's field (ldflda), as a Debug build does
        }

        if (code == Code.Newobj)
        {
            var v = new OwVal(mr.DeclaringType, "newobj " + mr.DeclaringType.Name);
            if (decl == C.OwnText) v.L.UnionWith(args[0].L);
            else if (types.TryGetValue(decl, out var gen) && gen.Name.StartsWith("<") && gen.Name.Contains(">d__") && gen.Fields.FirstOrDefault(x => x.Name == "<>2__current") is { } cf) v.L.Add(new OwLeaf("F", cf.FullName, "", 0));
            else if (!types.ContainsKey(decl)) foreach (var a in args) v.L.UnionWith(a.L);
            st.Add(v); return;
        }

        OwVal res = null;
        if (decl == C.OwnText && mr.Name == ".ctor" && recv != null) { if (recv.Local >= 0) locals[recv.Local].UnionWith(args[0].L); return; }
        if (decl == "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler" && mr.Name == ".ctor" && recv != null && recv.Local >= 0)
        { if (args.Any(a => a.Inv)) invLocal[recv.Local] = true; return; }

        if (IsDoorM(mr, out var quoted))
        {
            var dn = DoorName(mr); DoorUses[dn] = DoorUses.GetValueOrDefault(dn) + 1;
            res = new OwVal(ret, "door " + dn);
            res.L.Add(new OwLeaf("C4", dn, "", 0));
            if (quoted != null)
            {
                // PrintedCommand: the slug (position 1) is quoted; command (position 0) is concatenated raw
                curPC.Add((here, FileLine(m, ins.Offset), dn, new HashSet<OwLeaf>(args[0].L)));
                res.L.UnionWith(args[0].L);
            }
        }
        else if (decl == C.OwnText && mr.Name == "get_Text")
            res = new OwVal(ret, "OwnText.Text").With(new[] { new OwLeaf("C7", "OwnText.Text", "", 0) });
        else if ((decl == C.FrameBuilder || decl == C.FrameText || (decl == "System.Object" && recv?.Type != null && (recv.Type.FullName == C.FrameBuilder || recv.Type.FullName == C.FrameText))) && mr.Name == "ToString")
            res = new OwVal(ret, "frame.ToString").With(new[] { new OwLeaf("C8", Short(mr.DeclaringType) + ".ToString", "", 0) });
        else if (decl == "System.Globalization.CultureInfo" && mr.Name == "get_InvariantCulture")
            res = new OwVal(ret, "Invariant") { Inv = true };
        else if (Shipped(mr) || constrainedDef != null)
        {
            var def = constrainedDef ?? methods[mr.GetElementMethod().FullName];
            if (!isVoid)
            {
                var v = new OwVal(ret, "call " + Short(mr.DeclaringType) + "::" + mr.Name);
                bool isAbstract = def.IsAbstract || !def.HasBody;
                if (Numeric(ret)) v.L.Add(new OwLeaf("C3", "", "", 0));
                else if (isAbstract) v.L.Add(new OwLeaf("O", "abstract " + Short(mr.DeclaringType) + "::" + mr.Name, where, ins.Offset));
                else v.L.UnionWith(Summary(def));
                res = v;
            }
        }
        else
        {
            var u = new HashSet<OwLeaf>();
            bool recvNumeric = recv != null && Numeric(recv.Type);
            bool selectLike = (decl == "System.Linq.Enumerable" || decl == "System.Linq.ImmutableArrayExtensions") && (mr.Name == "Select" || mr.Name == "SelectMany") && args.Length >= 2;
            bool invokeLike = mr.Name == "Invoke" && recv?.Type != null && (recv.Type.FullName.StartsWith("System.Func`") || recv.Type.FullName.StartsWith("System.Action`") || recv.Type.FullName.StartsWith("System.Converter`"));
            if (recv != null && !recvNumeric) u.UnionWith(recv.L);
            // H3: Keys and enumeration (every call but the by-key reads) read the keys too
            bool conversion = mr.Name.StartsWith("ToImmutable", StringComparison.Ordinal) || mr.Name.StartsWith("ToDictionary", StringComparison.Ordinal);
            if (!conversion && !(mr.Name is "get_Item" or "TryGetValue" or "ContainsKey" or "get_Values" or "get_Count" or "Remove" or "Contains"))
            { if (recv != null) u.UnionWith(recv.KL); else if (args.Length > 0) u.UnionWith(args[0].KL); }
            if (invokeLike) { }
            else if (selectLike) u.UnionWith(args[^1].L);
            // H2: a conversion with a selector unions ALL its arguments (a selector's output is what comes out; the comparer carries no leaf)
            else foreach (var a in args) u.UnionWith(a.L);
            // ruling 2 (shape 3), H3 and H4: set_Item, a two-argument Add, TryAdd and GetOrAdd give a collection the leaves of the LAST argument (a value read by key takes only those); a non-numeric KEY is
            // kept apart (tagged) and read back by Keys and enumeration; on the stack (a collection initialiser's dup) the receiver value itself carries them
            bool keyed = args.Length >= 2 && (mr.Name == "set_Item" || (args.Length == 2 && mr.Name is "Add" or "TryAdd" or "GetOrAdd"));
            var keyLeaves = keyed && !Numeric(args[0].Type) ? new HashSet<OwLeaf>(args[0].L.Select(KeyOf)) : new HashSet<OwLeaf>();
            if (recv != null && recv.Local < 0 && recv.FieldKey == null && keyed) { if (!Numeric(args[^1].Type)) recv.L.UnionWith(args[^1].L); recv.KL.UnionWith(keyLeaves); }
            // a collection or builder that stays on the stack (Roslyn leaves a chained builder there): the receiver value itself carries what is added
            if (recv != null && recv.Local < 0 && recv.FieldKey == null && !keyed)
            {
                var n0 = mr.Name;
                if (n0.StartsWith("Append") || n0.StartsWith("Add") || n0.StartsWith("Insert") || n0.StartsWith("Write") || n0.StartsWith("Push") || n0.StartsWith("Enqueue") || n0.StartsWith("Set") || n0 is "UnionWith" || (n0 == "Replace" && decl == "System.Text.StringBuilder"))
                    foreach (var a in args) if (!Numeric(a.Type)) recv.L.UnionWith(a.L);
            }
            if (recv != null && recv.Local >= 0)
            {
                var n = mr.Name;
                if (keyed) { if (!Numeric(args[^1].Type)) locals[recv.Local].UnionWith(args[^1].L); locals[recv.Local].UnionWith(keyLeaves); }
                else if (n.StartsWith("Append") || n.StartsWith("Add") || n.StartsWith("Insert") || n.StartsWith("Write") || n.StartsWith("Push") || n.StartsWith("Enqueue") || n.StartsWith("Set") || n is "UnionWith" || (n == "Replace" && decl == "System.Text.StringBuilder"))
                    foreach (var a in args) { if (!Numeric(a.Type)) locals[recv.Local].UnionWith(a.L); else locals[recv.Local].Add(new OwLeaf("C3", "", "", 0)); }
            }
            else if (recv != null && recv.FieldKey != null)
            {
                var n = mr.Name;
                if (keyed) { if (!Numeric(args[^1].Type)) curWrites.Add((recv.FieldKey, here, false, new HashSet<OwLeaf>(args[^1].L))); if (keyLeaves.Count > 0) curWrites.Add((recv.FieldKey, here + "k", false, keyLeaves)); }
                else if (n.StartsWith("Append") || n.StartsWith("Add") || n.StartsWith("Insert") || n.StartsWith("Write") || n.StartsWith("Push") || n.StartsWith("Enqueue") || n.StartsWith("Set") || n is "UnionWith" || (n == "Replace" && decl == "System.Text.StringBuilder"))
                    foreach (var a in args) curWrites.Add((recv.FieldKey, here, false, Numeric(a.Type) ? new HashSet<OwLeaf> { new OwLeaf("C3", "", "", 0) } : new HashSet<OwLeaf>(a.L)));
            }
            // culture: a culture-sensitive number turned into text without the invariant culture is open (finding class N)
            bool fmt = FormatNames.Contains(mr.Name);
            bool numArg = (recv != null && CultureSensitive(recv.Type ?? constrainedType)) || args.Any(a => a.NumBoxed || (mr.Name == "AppendFormatted" && CultureSensitive(a.Type)));
            bool invOk = args.Any(a => a.Inv) || (recv != null && recv.Local >= 0 && invLocal[recv.Local] && mr.Name == "AppendFormatted");
            if (!isVoid)
            {
                var v = new OwVal(ret, "bcl " + Short(mr.DeclaringType) + "::" + mr.Name) { Inv = false };
                if (conversion) { if (recv != null) v.KL.UnionWith(recv.KL); else if (args.Length > 0) v.KL.UnionWith(args[0].KL); }
                if (decl == "System.Enum" && (mr.Name == "Parse" || mr.Name == "TryParse")) v.L.Add(new OwLeaf("O", "enum-parse", where, ins.Offset));
                else if (Numeric(ret)) v.L.Add(new OwLeaf("C3", "", "", 0));
                else
                {
                    v.L.UnionWith(u);
                    if (fmt && numArg && !invOk && (IsString(ret) || ret.FullName == "System.Object")) v.L.Add(new OwLeaf("N", "number-current-culture " + mr.DeclaringType.Name + "::" + mr.Name, where, ins.Offset));
                    if ((u.Count == 0 || IoSource(decl, mr.Name)) && Carries(ret) && !EmptyContainer(mr, decl, ret) && !(fmt && numArg) && mr.Name != "ToStringAndClear")
                        v.L.Add(new OwLeaf("O", "bcl-source " + mr.DeclaringType.Name + "::" + mr.Name + " -> " + Short(ret), where, ins.Offset));
                }
                if (recv != null && recv.Local >= 0 && !IsString(ret)) v.Local = recv.Local;
                res = v;
            }
            else if (fmt && numArg && !invOk && recv != null && recv.Local >= 0 && mr.Name == "AppendFormatted")
                locals[recv.Local].Add(new OwLeaf("N", "number-current-culture handler", where, ins.Offset));
        }
        if (res != null) st.Add(res);
    }

    // SPEC 12 (b): a BCL call that reads the world (files, directories, the environment, the console, a process, the network)
    // is a string source whatever its arguments (a closed, non-constant path is no more a closed result than a constant one): File.ReadAllText(Quote(x)). The list is of declaring types, not a type gate on the result.
    static bool IoSource(string decl, string name) =>
        decl is "System.IO.File" or "System.IO.Directory" or "System.IO.DirectoryInfo" or "System.IO.FileInfo" or "System.IO.FileSystemInfo" or "System.IO.FileStream"
            or "System.IO.StreamReader" or "System.IO.TextReader" or "System.IO.BinaryReader" or "System.Environment" or "System.Console" or "System.Diagnostics.Process"
        || (decl == "System.IO.Path" && name == "GetFullPath")
        || decl.StartsWith("System.Net.", StringComparison.Ordinal) || decl.StartsWith("System.Resources.", StringComparison.Ordinal);

    // R2 (b): the named list of BCL members that return an empty or caller-filled container and no string
    bool EmptyContainer(MethodReference mr, string decl, TypeReference ret)
    {
        var n = mr.Name;
        if (decl == "System.Array" && n == "Empty") return true;
        if (decl == "System.Collections.Immutable.ImmutableArray" && (n == "CreateBuilder" || (n == "Create" && mr.Parameters.Count == 0))) return true;
        if ((decl.StartsWith("System.Runtime.CompilerServices.Async") || decl.StartsWith("System.Threading.Tasks.") || decl.Contains("TaskAwaiter") || decl.Contains("ConfiguredTaskAwaitable")) && n != "GetResult" && n != "get_Result") return true; // async machinery with no result value
        return false;
    }

    // ------------------------------------------------------------ closure
    bool ParamIsEntry(MethodDefinition d)
    {
        if (d.Name == "Main" || d.Name == "<Main>$") return true;
        foreach (var a in d.CustomAttributes)
        {
            var n = a.AttributeType.FullName;
            if (n.StartsWith("System.Runtime.CompilerServices.") || n.StartsWith("System.Diagnostics.") || n.StartsWith("System.Runtime.InteropServices.") || n.Contains("NullableContext") || n.Contains("Nullable")) continue;
            return true;
        }
        return false;
    }
    string OpenReason(string paramKey)
    {
        // returns null when the parameter is structurally closed-able
        var i = paramKey.LastIndexOf('#');
        var mk = paramKey.Substring(0, i);
        if (!methods.TryGetValue(mk, out var d)) return "unknown method";
        if (d.IsAbstract || d.IsVirtual) return "virtual/abstract/override/interface";
        if (AddressTaken.Contains(mk)) return "address taken (ldftn/ldvirtftn/ldtoken)";
        if (ParamIsEntry(d)) return "entry point or attribute";
        if (!CallCount.TryGetValue(mk, out var c) || c == 0) return "no caller";
        if (d.Name == ".cctor") return "no caller";
        return null;
    }

    public Dictionary<string, bool> NodeClosed = new();
    public Dictionary<string, string> NodeWhy = new();
    public int FixRounds;

    void SolveFixpoint(IEnumerable<OwSite> sinkSites)
    {
        // nodes: every P and F key referenced anywhere
        var nodes = new HashSet<string>();
        foreach (var k in ParamFlows.Keys) nodes.Add("P:" + k);
        foreach (var k in Writers.Keys) nodes.Add("F:" + k);
        foreach (var s in sinkSites) foreach (var l in s.Arg.L) if (l.Cls == "P" || l.Cls == "F") nodes.Add(l.Cls + ":" + l.Desc);
        foreach (var w in Writers.Values) foreach (var x in w) foreach (var l in x.Leaves) if (l.Cls == "P" || l.Cls == "F") nodes.Add(l.Cls + ":" + l.Desc);
        foreach (var f in ParamFlows.Values) foreach (var x in f) foreach (var l in x.Leaves) if (l.Cls == "P" || l.Cls == "F") nodes.Add(l.Cls + ":" + l.Desc);
        foreach (var n in nodes) NodeClosed[n] = true;
        // structural opens
        foreach (var n in nodes.ToList())
        {
            if (n[0] == 'P') { var r = OpenReason(n.Substring(2)); if (r != null) { NodeClosed[n] = false; NodeWhy[n] = r; } }
            else
            {
                var key = n.Substring(2);
                if (!Writers.TryGetValue(key, out var ws) || ws.Count == 0) { NodeClosed[n] = false; NodeWhy[n] = "no writer"; continue; }
                if (AddrFields.Contains(key)) { NodeClosed[n] = false; NodeWhy[n] = "address taken (ldflda/ldsflda)"; continue; }
                // static: closed only if stored in the .cctor alone and from literals (C1/C3 classes only)
                bool isStatic = false;
                foreach (var t in types.Values) { var fdef = t.Fields.FirstOrDefault(x => x.FullName == key); if (fdef != null) { isStatic = fdef.IsStatic; break; } }
                if (isStatic && !key.Contains("<>") && (ws.Any(w => !w.InCctor) || ws.Any(w => w.Leaves.Any(l => l.Cls == "P" || l.Cls == "F" || l.Cls == "O" || l.Cls == "N"))))
                { NodeClosed[n] = false; NodeWhy[n] = "static not literal-initialised in .cctor alone"; }
            }
        }
        bool changed = true;
        while (changed)
        {
            changed = false; FixRounds++;
            foreach (var n in nodes)
            {
                if (!NodeClosed[n]) continue;
                var key = n.Substring(2);
                IEnumerable<HashSet<OwLeaf>> inputs = n[0] == 'P'
                    ? (ParamFlows.TryGetValue(key, out var fl) ? fl.Select(x => x.Leaves) : Enumerable.Empty<HashSet<OwLeaf>>())
                    : (Writers.TryGetValue(key, out var ws) ? ws.Select(x => x.Leaves) : Enumerable.Empty<HashSet<OwLeaf>>());
                foreach (var set in inputs)
                    if (!LeavesClosed(set, out var why)) { NodeClosed[n] = false; NodeWhy[n] = why; changed = true; break; }
            }
        }
    }
    public bool LeavesClosed(IEnumerable<OwLeaf> set, out string why)
    {
        why = null;
        foreach (var l in set)
        {
            if (l.Cls == "O") { why = l.ToString(); return false; }
            if (l.Cls == "P" || l.Cls == "F") { if (NodeClosed.TryGetValue(l.Cls + ":" + l.Desc, out var c) && !c) { why = (l.Cls == "P" ? (paramDesc.TryGetValue(l.Desc, out var pd) ? pd : l.Desc) : FieldLabel(l.Desc)) + " is open"; return false; } }
        }
        return true;
    }
    static string FieldLabel(string full)
    {
        // "System.String Curia.Client.Foo::<Bar>k__BackingField"
        var i = full.IndexOf(' '); var s = i >= 0 ? full.Substring(i + 1) : full;
        var j = s.IndexOf("::"); var t = j >= 0 ? s.Substring(0, j) : s; var f = j >= 0 ? s.Substring(j + 2) : "";
        return Short(new TypeReference("", t.Replace("Curia.Client.Cli.", "").Replace("Curia.Client.", ""), null, null)).Replace("Curia.", "") + "::" + Norm(f);
    }

    // ------------------------------------------------------------ driver
    public Action<string> Log = _ => { };
    public List<OwSink> SinkResults = new();
    readonly Dictionary<OwSite, OwSink> sinkOf = new();
    public SortedDictionary<string, OwRow> RowResults = new(StringComparer.Ordinal);
    /// <summary>Every <c>set_Text</c> call site and every <c>ldftn</c> of a sink, over all loaded assemblies.</summary>
    public int SetTextCallers => sites.Count(s => s.Kind.StartsWith("S2"));
    public int SinkLdftn => sites.Count(s => s.Kind.StartsWith("S3-ldftn"));
    public int CultureSites => SinkResults.Count(s => s.Culture);
    public IReadOnlyList<OwSite> AllSites => sites;
    public int ClosureSweeps => FixRounds;
    public long Milliseconds;
    public string KeyOf(MethodDefinition m) => Key(m);
    public string ShortName(TypeReference t) => Short(t);
    /// <summary>The shipped methods whose source key is <paramref name="key"/> or one of its lambdas and state machines.</summary>
    public IEnumerable<MethodDefinition> MethodsKeyed(string key) => methods.Values.Where(m => { var k = Key(m); return k == key || k.StartsWith(key + "~", StringComparison.Ordinal); });
    public bool Finished;
    /// <summary>The source keys of the shipped methods that call <paramref name="callee"/> (<c>Type::Method</c> in <see cref="ShortName"/>'s form).</summary>
    public SortedSet<string> CallersOf(string callee)
    {
        var r = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var m in methods.Values)
        {
            if (!m.HasBody) continue;
            foreach (var i in m.Body.Instructions)
                if ((i.OpCode.Code == Code.Call || i.OpCode.Code == Code.Callvirt || i.OpCode.Code == Code.Newobj) && i.Operand is MethodReference mr && Short(mr.DeclaringType) + "::" + mr.Name == callee) { r.Add(Key(m)); break; }
        }
        return r;
    }
    static readonly HashSet<string> CompareNames = new() { "op_Equality", "op_Inequality", "Equals", "Add", "Contains", "StartsWith", "EndsWith", "CompareOrdinal", "TryGetValue" };
    /// <summary>The string literals of <paramref name="m"/> that are compared, added to a set, or stored in an array initialiser: the literals a guard holds.</summary>
    public IEnumerable<string> GuardLiterals(MethodDefinition m)
    {
        if (!m.HasBody) yield break;
        var ins = m.Body.Instructions;
        for (var i = 0; i < ins.Count; i++)
        {
            if (ins[i].OpCode.Code != Code.Ldstr) continue;
            for (var j = i + 1; j <= i + 2 && j < ins.Count; j++)
            {
                var o = ins[j];
                if ((o.OpCode.Code == Code.Call || o.OpCode.Code == Code.Callvirt) && o.Operand is MethodReference mr && CompareNames.Contains(mr.Name)) { yield return (string)ins[i].Operand; break; }
                if (o.OpCode.Code is Code.Stelem_Ref or Code.Stind_Ref or Code.Beq or Code.Beq_S or Code.Bne_Un or Code.Bne_Un_S) { yield return (string)ins[i].Operand; break; }
                if (o.OpCode.FlowControl != FlowControl.Next) break;
            }
        }
    }
    /// <summary>The <c>Type::Method</c> (outer type, short form) of every call in <paramref name="m"/>.</summary>
    public HashSet<string> Calls(MethodDefinition m)
    {
        var r = new HashSet<string>(StringComparer.Ordinal);
        if (!m.HasBody) return r;
        foreach (var i in m.Body.Instructions)
            if ((i.OpCode.Code == Code.Call || i.OpCode.Code == Code.Callvirt || i.OpCode.Code == Code.Newobj) && i.Operand is MethodReference mr)
            {
                var t = mr.DeclaringType; while (t.DeclaringType != null) t = t.DeclaringType;
                r.Add(Short(t) + "::" + mr.Name);
            }
        return r;
    }
    public IEnumerable<MethodDefinition> ShippedMethods => methods.Values;
    public Dictionary<string, int> DoorUseCounts => DoorUses;
    static StreamWriter Open(string outp, string ext) => outp == null ? StreamWriter.Null : new StreamWriter(outp + ext);
    public void RunRows(string outp = null)
    {
        var sw = Stopwatch.StartNew();
        var allTargets = asms.Values.SelectMany(a => a.MainModule.GetTypes()).Where(t => C.TypeFilter(t)).SelectMany(t => t.Methods).Where(x => x.HasBody).ToList();
        // address-taken pre-pass
        foreach (var mm in allTargets)
            foreach (var i in mm.Body.Instructions)
                if ((i.OpCode.Code == Code.Ldftn || i.OpCode.Code == Code.Ldvirtftn || i.OpCode.Code == Code.Ldtoken) && i.Operand is MethodReference r) AddressTaken.Add(r.GetElementMethod().FullName);
        foreach (var mm in allTargets)
            if ((mm.Name.StartsWith("set_") || mm.Name.StartsWith("init_")) && mm.Body.Instructions.Count <= 8)
            {
                var sf = mm.Body.Instructions.Where(i => i.OpCode.Code == Code.Stfld).ToList();
                if (sf.Count == 1 && sf[0].Operand is FieldReference fr) AutoSetter[mm.FullName] = fr.FullName;
            }
        Log($"auto setters {AutoSetter.Count}");
        Log($"methods {allTargets.Count}; address-taken {AddressTaken.Count}; prepass {sw.ElapsedMilliseconds} ms");
        int summaryRounds = 0;
        for (int round = 0; round < 8; round++)
        {
            summaryRounds++;
            memo = new(); inProgress = new(); sites = new(); ParamFlows = new(); Writers = new(); CallCount = new(); AddrFields = new(); PrintedCommandCalls = new(); DoorUses = new(); Failures = new(); OtherCounts = new();
            foreach (var mm in allTargets)
            {
                bool rec = true; // flows are needed from every assembly; sinks are filtered to the four site assemblies below
                try { Run(mm, rec); } catch (Exception e) { Failures.Add("fatal " + Key(mm) + " " + e.Message); }
            }
            bool same = prevSum.Count == memo.Count && memo.All(k => prevSum.TryGetValue(k.Key, out var o) && o.SetEquals(k.Value));
            Log($"summary round {round}: sites {sites.Count}, summaries {memo.Count}, stable={same}, {sw.ElapsedMilliseconds} ms");
            prevSum = memo;
            if (same) break;
        }
        var sinkSites = sites.Where(s => SiteAssemblies.Contains(s.Method.Module.Assembly.Name.Name) && (s.Kind.StartsWith("S1") || s.Kind.StartsWith("S3-PutOwn") || s.Kind.StartsWith("S4") || s.Kind.StartsWith("S2"))).ToList();
        SolveFixpoint(sinkSites);
        Log($"closure fixpoint: {FixRounds} sweeps, {NodeClosed.Count} nodes ({NodeClosed.Count(k => k.Value)} closed); total {sw.ElapsedMilliseconds} ms; failures {Failures.Count}");
        // sites
        using (var w = Open(outp, ".sites.tsv"))
        {
            w.WriteLine("asm\tfile\tsrcmethod\toff\tkind\tstatus\topen\tN(culture)");
            foreach (var s in sites.Where(s => SiteAssemblies.Contains(s.Method.Module.Assembly.Name.Name)).OrderBy(x => x.Method.Module.Assembly.Name.Name).ThenBy(x => Key(x.Method)).ThenBy(x => x.Off))
            {
                bool closed = LeavesClosed(s.Arg.L, out var why);
                var opens = new List<string>();
                var ns = new List<string>();
                foreach (var l in s.Arg.L)
                {
                    if (l.Cls == "O") opens.Add(l.ToString());
                    else if ((l.Cls == "P" || l.Cls == "F") && NodeClosed.TryGetValue(l.Cls + ":" + l.Desc, out var c) && !c) opens.Add(NodeLabel(l));
                }
                var nset = new HashSet<string>(); NReach(s.Arg.L, new HashSet<string>(), nset); ns.AddRange(nset.Select(x => { var mm = System.Text.RegularExpressions.Regex.Match(x, @"@(.*)\+([0-9a-f]+)$"); return mm.Success && keyMethod.TryGetValue(mm.Groups[1].Value, out var km) ? x + " " + FileLine(km, Convert.ToInt32(mm.Groups[2].Value, 16)) : x; }));
                var sr = new OwSink(s.Kind, s.Method.Module.Assembly.Name.Name, Key(s.Method), s.Off, closed, opens.OrderBy(x => x, StringComparer.Ordinal).ToArray(), nset.Count > 0); SinkResults.Add(sr); sinkOf[s] = sr;
                w.WriteLine(string.Join("\t", s.Method.Module.Assembly.Name.Name, FileLine(s.Method, s.Off), Key(s.Method), s.Off.ToString("x"), s.Kind, closed ? "closed" : "open", string.Join(" | ", opens.OrderBy(x => x)), string.Join(" | ", ns.OrderBy(x => x))));
            }
        }
        // rows: open nodes / O leaves directly in a sink leaf set (N leaves are findings, not rows)
        var rows = new Dictionary<string, (string Kind, HashSet<string> Sites, HashSet<string> Offs)>();
        bool Gen(OwLeaf l)
        {
            if (l.Cls != "F") return false;
            var fn = l.Desc.Substring(l.Desc.LastIndexOf("::") + 2);
            return l.Desc.Contains("<>c__DisplayClass") || l.Desc.Contains(">d__") || l.Desc.Contains("<>c::") || l.Desc.Contains("<>O::") || (fn.StartsWith("<") && !fn.EndsWith(">k__BackingField"));
        }
        IEnumerable<OwLeaf> Expand(IEnumerable<OwLeaf> ls, HashSet<string> seen)
        {
            foreach (var l in ls)
            {
                if (Gen(l) && NodeClosed.TryGetValue(l.Cls + ":" + l.Desc, out var gc) && !gc)
                {
                    if (!seen.Add(l.Desc)) continue;
                    if (Writers.TryGetValue(l.Desc, out var wsx)) foreach (var x in wsx) foreach (var e in Expand(x.Leaves, seen)) yield return e;
                }
                else yield return l;
            }
        }
        foreach (var s in sinkSites.Where(s => !s.Kind.StartsWith("S2") || true))
        {
            foreach (var l in Expand(s.Arg.L, new HashSet<string>()))
            {
                string key = null, kind = null;
                if (l.Cls == "O") { key = l.Desc + " @" + l.Where; kind = "O"; }
                else if ((l.Cls == "P" || l.Cls == "F") && NodeClosed.TryGetValue(l.Cls + ":" + l.Desc, out var c) && !c) { key = NodeLabel(l); kind = l.Cls; }
                if (key == null) continue;
                if (!rows.TryGetValue(key, out var r)) rows[key] = r = (kind, new HashSet<string>(), new HashSet<string>());
                r.Sites.Add(Key(s.Method) + "+" + s.Off.ToString("x"));
                if (sinkOf.TryGetValue(s, out var sro)) sro.RowKeys.Add(key);
                if (l.Cls == "O") r.Offs.Add(l.Where + "+" + l.Off.ToString("x"));
            }
        }
        using (var w = Open(outp, ".rows.tsv"))
        {
            w.WriteLine("key\tkind\treaches\tintrinsic-offsets\topen-because\topen-at (open callers/writers and what each passes)");
            foreach (var kv in rows.OrderBy(k => k.Value.Kind).ThenBy(k => k.Key))
            {
                string nodeKey = null;
                foreach (var n in NodeClosed.Keys) { if (!NodeClosed[n]) { var lab = n[0] == 'P' ? (paramDesc.TryGetValue(n.Substring(2), out var d) ? d : n) : FieldLabel(n.Substring(2)); if (lab == kv.Key) { nodeKey = n; break; } } }
                string because = nodeKey != null && NodeWhy.TryGetValue(nodeKey, out var wy) ? wy : "(direct leaf)";
                var openAt = new List<string>();
                if (nodeKey != null) { var cs = new List<string>(); Causes(nodeKey, new HashSet<string>(), cs, 0); openAt.AddRange(cs.Distinct().OrderBy(x => x)); }
                var oa = new SortedSet<string>(StringComparer.Ordinal);
                if (nodeKey != null) OpenAtOf(nodeKey, new HashSet<string>(), oa);
                RowResults[kv.Key] = new OwRow(kv.Key, kv.Value.Kind, kv.Value.Sites.Count, oa);
                w.WriteLine(string.Join("\t", kv.Key, kv.Value.Kind, kv.Value.Sites.Count, kv.Value.Offs.Count, because, string.Join(" ;; ", openAt.Take(12)) + (openAt.Count > 12 ? $" ;; (+{openAt.Count - 12} more)" : "")));
            }
        }
        Log($"rows: {rows.Count} (P {rows.Count(r => r.Value.Kind == "P")}, F {rows.Count(r => r.Value.Kind == "F")}, O {rows.Count(r => r.Value.Kind == "O")})");
        // printed command calls
        using (var w = Open(outp, ".printedcommand.tsv"))
        {
            w.WriteLine("caller+off\tfile:line\tcallee\tcommand-closed\twhy");
            foreach (var pc in PrintedCommandCalls.OrderBy(x => x.Caller))
            {
                bool c = LeavesClosed(pc.Command, out var why);
                w.WriteLine(string.Join("\t", pc.Caller, pc.File, pc.Callee, c ? "closed" : "OPEN", why ?? ""));
            }
        }
        if (outp != null) { File.WriteAllLines(outp + ".failures", Failures); File.WriteAllLines(outp + ".doors", DoorUses.Select(k => $"{k.Value}\t{k.Key}")); }
        // closure nodes dump (open ones with reasons)
        if (outp != null) File.WriteAllLines(outp + ".opennodes", NodeClosed.Where(k => !k.Value).Select(k => (k.Key[0] == 'P' ? (paramDesc.TryGetValue(k.Key.Substring(2), out var d) ? d : k.Key) : FieldLabel(k.Key.Substring(2))) + "\t" + (NodeWhy.TryGetValue(k.Key, out var y) ? y : "")).OrderBy(x => x));
        Milliseconds = sw.ElapsedMilliseconds; Log($"timing: total {sw.ElapsedMilliseconds} ms ({summaryRounds} summary round(s), {FixRounds} closure sweeps)");
    }

    void Causes(string nodeKey, HashSet<string> seen, List<string> outc, int depth, string path = "")
    {
        if (!seen.Add(nodeKey) || depth > 12) return;
        var key = nodeKey.Substring(2);
        var here = (nodeKey[0] == 'P' ? (paramDesc.TryGetValue(key, out var hp) ? hp : key) : FieldLabel(key));
        path = path.Length == 0 ? here : path + " <- " + here;
        if (NodeWhy.TryGetValue(nodeKey, out var why0) && (why0.StartsWith("no ") || why0.StartsWith("virtual") || why0.StartsWith("address") || why0.StartsWith("entry") || why0.StartsWith("static")))
        { outc.Add(path + " : " + why0); return; }
        IEnumerable<(string who, HashSet<OwLeaf> set)> inputs = nodeKey[0] == 'P'
            ? (ParamFlows.TryGetValue(key, out var fl) ? fl.Select(x => (x.Caller, x.Leaves)) : Enumerable.Empty<(string, HashSet<OwLeaf>)>())
            : (Writers.TryGetValue(key, out var ws) ? ws.Select(x => (x.Writer, x.Leaves)) : Enumerable.Empty<(string, HashSet<OwLeaf>)>());
        foreach (var (who, set) in inputs)
            foreach (var l in set)
            {
                if (l.Cls == "O") outc.Add(path + " <- " + who + " passes " + l.ToString());
                else if ((l.Cls == "P" || l.Cls == "F") && NodeClosed.TryGetValue(l.Cls + ":" + l.Desc, out var c) && !c)
                {
                    var lab = l.Cls == "P" ? (paramDesc.TryGetValue(l.Desc, out var pd2) ? pd2 : l.Desc) : FieldLabel(l.Desc);
                    if (lab.Contains("JsonValue")) outc.Add(path + " <- " + who + " passes JSON string (" + lab + ")");
                    else Causes(l.Cls + ":" + l.Desc, seen, outc, depth + 1, path);
                }
            }
    }
    public void NReach(IEnumerable<OwLeaf> set, HashSet<string> seen, HashSet<string> outN)
    {
        foreach (var l in set)
        {
            if (l.Cls == "N") outN.Add(l.ToString());
            else if ((l.Cls == "P" || l.Cls == "F") && seen.Add(l.Cls + ":" + l.Desc))
            {
                var key = l.Desc;
                if (l.Cls == "P" && ParamFlows.TryGetValue(key, out var fl)) foreach (var x in fl) NReach(x.Leaves, seen, outN);
                if (l.Cls == "F" && Writers.TryGetValue(key, out var ws)) foreach (var x in ws) NReach(x.Leaves, seen, outN);
            }
        }
    }
    static string Method(string who) => who.Substring(0, who.LastIndexOf('+'));
    static readonly string[] Structural = { "no ", "virtual", "address", "entry", "static" };
    /// <summary>
    /// The methods that pass an open value into <paramref name="nodeKey"/>, followed through open intermediate parameters and fields to where the value
    /// enters: the sorted set a row pins as <c>open_at</c>. A structurally open node (no caller, virtual, address taken, an entry point) contributes the
    /// method that owns it, or its writers.
    /// </summary>
    void OpenAtOf(string nodeKey, HashSet<string> seen, SortedSet<string> acc)
    {
        if (!seen.Add(nodeKey)) return;
        if (seen.Count > 2000) throw new InvalidOperationException($"open_at of {nodeKey} grew past 2000 hops: widen the cap on purpose, a silent stop would hide writers");
        var key = nodeKey.Substring(2);
        if (NodeWhy.TryGetValue(nodeKey, out var why) && Structural.Any(w => why.StartsWith(w, StringComparison.Ordinal)))
        {
            if (nodeKey[0] == 'P') { var i = key.LastIndexOf('#'); if (methods.TryGetValue(key.Substring(0, i), out var d)) acc.Add(Key(d)); }
            else if (Writers.TryGetValue(key, out var sw)) foreach (var x in sw) acc.Add(Method(x.Writer));
            return;
        }
        IEnumerable<(string who, HashSet<OwLeaf> set)> inputs = nodeKey[0] == 'P'
            ? (ParamFlows.TryGetValue(key, out var fl) ? fl.Select(x => (x.Caller, x.Leaves)) : Enumerable.Empty<(string, HashSet<OwLeaf>)>())
            : (Writers.TryGetValue(key, out var ws) ? ws.Select(x => (x.Writer, x.Leaves)) : Enumerable.Empty<(string, HashSet<OwLeaf>)>());
        foreach (var (who, set) in inputs)
            foreach (var l in set)
            {
                if (l.Cls == "O") acc.Add(Method(who));
                else if ((l.Cls == "P" || l.Cls == "F") && NodeClosed.TryGetValue(l.Cls + ":" + l.Desc, out var c) && !c)
                {
                    // every hop that passes an open value is a member: a new caller of an open parameter changes the set even where the producer behind it does not
                    acc.Add(Method(who));
                    if (!NodeLabel(l).Contains("JsonValue", StringComparison.Ordinal)) OpenAtOf(l.Cls + ":" + l.Desc, seen, acc);
                }
            }
    }
    string NodeLabel(OwLeaf l) => l.Cls == "P" ? (paramDesc.TryGetValue(l.Desc, out var d) ? d : l.Desc) : FieldLabel(l.Desc);
}



/// <summary>The real configuration, and the one analysis of it every fact in this process shares.</summary>
internal static class OwnWords
{
    internal static readonly OwnWordsConfig Real = new(
        SiteAssemblies: ["Curia.Client", "curia", "curia-mcp", "curia-operator"],
        OwnText: "Curia.Client.OwnText",
        Grid: "Curia.Client.Cli.CellGrid",
        ShellWord: "Curia.Client.ShellWord",
        Printed: "Curia.Client.PrintedCommand",
        FrameBuilder: "Curia.Client.FrameBuilder",
        FrameText: "Curia.Client.FrameText",
        Doors: ["Curia.Canon.Json.DisplayLiteral::Of(", "Curia.Client.ShellWord::ToString(", "Curia.Client.ShellWord::TryOf("],
        TypeFilter: _ => true);

    /// <summary>How many times the real analysis ran in this process (OW4 asserts one).</summary>
    internal static int RealRuns;

    private static readonly Lazy<OwnWordsFlow> Shared = new(() =>
    {
        Interlocked.Increment(ref RealRuns);
        var dir = AppContext.BaseDirectory;
        var dlls = Directory.GetFiles(dir, "*.dll")
            .Where(f => { var n = Path.GetFileNameWithoutExtension(f); return (n.StartsWith("Curia.", StringComparison.Ordinal) || n.StartsWith("curia", StringComparison.Ordinal)) && !n.Contains(".Tests", StringComparison.Ordinal); })
            .OrderBy(f => f, StringComparer.Ordinal).ToList();
        var flow = new OwnWordsFlow(Real, dlls);
        flow.RunRows();
        return flow;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static OwnWordsFlow Analysis => Shared.Value;

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Curia.sln not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>One line of <c>OwnWordsRows.tsv</c>.</summary>
internal sealed record OwnWordsRow(string Key, string Kind, int Reaches, string Status, string[] OpenAt, string Guard, string[] GuardIn, string Evidence, string Reason, string[] DebugExtra);

/// <summary>
/// The row table's verifier (errata G153, R10.144; SPEC 15.2). Pure over its inputs, so the self-test can run it on synthetic tables.
/// </summary>
internal static class OwnWordsTable
{
    internal const int GuardIlFloor = 14;
    internal const int ReportBound = 45;
    internal const int ReadMargin = 6;
    internal const int ReasonMax = 400;

    internal static List<OwnWordsRow> Parse(string text, List<string> failures)
    {
        var rows = new List<OwnWordsRow>();
        var header = true;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') continue;
            if (header) { header = false; continue; }
            var f = line.Split('\t');
            if (f.Length != 10) { failures.Add($"table line '{line[..Math.Min(40, line.Length)]}': {f.Length} fields, expected 10"); continue; }
            if (!int.TryParse(f[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var reaches)) { failures.Add($"row {f[0]}: reaches '{f[2]}' is not an integer"); continue; }
            rows.Add(new OwnWordsRow(f[0], f[1], reaches, f[4], Split(f[3]), f[5], Split(f[6]), f[7], f[8], Split(f[9])));
        }
        return rows;
    }

    /// <summary>The two rows of the type every assembly writes (about 400 writers each): their writers in <c>Curia.Client</c>, <c>curia</c> and <c>curia-mcp</c> are pinned by name, the rest by count.</summary>
    internal static readonly HashSet<string> SharedRows = new(StringComparer.Ordinal) { "Check::Detail", "Domain.Primitives.Error::Detail" };

    /// <summary>H1: the F rows whose guard sits where the value is PRINTED (a consumer) or in the callee, so a new writer cannot widen what is printed: they only record open_at. Every other guard-il row of kind F has a WRITER-side guard and compares open_at.</summary>
    internal static readonly HashSet<string> ConsumerGuardedF = new(StringComparer.Ordinal) { "BudgetEntryStanding::Name", "CitationDocument::State", "ForumJwk::Status" };

    private static readonly string[] OtherAssemblyPrefixes = ["Curia.Api.", "Curia.Application.", "Curia.Infrastructure.", "Curia.Domain.", "Curia.AuthN.", "Curia.Canon.", "Curia.Operator."];

    internal static bool OutsideTheClientAssemblies(string writer) => OtherAssemblyPrefixes.Any(p => writer.StartsWith(p, StringComparison.Ordinal));

    private static string[] Split(string s) => s is "" or "-" ? [] : s.Split(';');

    /// <summary>Every failure of the table against the leaves the analysis found. <paramref name="guardCheck"/> returns null when the row's guard holds in IL, else why not.</summary>
    internal static List<string> Verify(
        IReadOnlyList<OwnWordsRow> table,
        IReadOnlyDictionary<string, OwRow> leaves,
        Func<OwnWordsRow, string?> guardCheck,
        Func<OwnWordsRow, bool> evidenceExists,
        bool debug)
    {
        var failures = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in table)
        {
            if (!seen.Add(row.Key)) { failures.Add($"row {row.Key}: duplicate key"); continue; }
            if (row.Key.Length == 0 || row.Key.Contains('\t', StringComparison.Ordinal)) failures.Add($"row '{row.Key}': key is not a leaf key");
            if (!leaves.TryGetValue(row.Key, out var leaf)) { failures.Add($"row {row.Key}: matches no open leaf: stale, remove it"); continue; }
            if (leaf.Reaches != row.Reaches) failures.Add($"row {row.Key}: reaches {leaf.Reaches}, table says {row.Reaches}");
            // ruling 5: a guard-il row compares the leaf, `reaches` and the guard in IL and only RECORDS open_at (a new writer cannot widen what the guard admits; the probe holds the guard);
            // a read row keeps open_at equality. The two shared-type rows compare the writers in the client assemblies and a pinned COUNT of the rest (`#rest=<n>` in the field).
            if (row.Status != "guard-il" || (row.Kind == "F" && !ConsumerGuardedF.Contains(row.Key)))
            {
                var actual = leaf.OpenAt.AsEnumerable();
                // second amendment: Release equals open_at exactly; Debug equals open_at union open_at_debug_extra exactly
                var pinned = row.OpenAt.Where(x => !x.StartsWith("#rest=", StringComparison.Ordinal)).Concat(debug ? row.DebugExtra : []).AsEnumerable();
                if (SharedRows.Contains(row.Key))
                {
                    var restPin = row.OpenAt.FirstOrDefault(x => x.StartsWith("#rest=", StringComparison.Ordinal));
                    var rest = leaf.OpenAt.Count(OutsideTheClientAssemblies);
                    if (restPin is null || restPin != "#rest=" + rest.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        failures.Add($"row {row.Key}: writers outside the client assemblies: {rest}, table says {restPin ?? "none"}");
                    actual = leaf.OpenAt.Where(x => !OutsideTheClientAssemblies(x));
                }

                var added = actual.Except(pinned, StringComparer.Ordinal).ToList();
                var removed = pinned.Except(actual, StringComparer.Ordinal).ToList();
                if (added.Count + removed.Count > 0) failures.Add($"row {row.Key}: open_at differs: +{string.Join(";", added)} -{string.Join(";", removed)}");
            }
            if (row.Kind != leaf.Kind) failures.Add($"row {row.Key}: kind {leaf.Kind}, table says {row.Kind}");
            if (!(row.Reason.StartsWith("closed:", StringComparison.Ordinal) || row.Reason.StartsWith("quoted:", StringComparison.Ordinal) || row.Reason.StartsWith("closed/quoted:", StringComparison.Ordinal)) || row.Reason.Length > ReasonMax)
                failures.Add($"row {row.Key}: reason blank, lacking its prefix, or over {ReasonMax} characters");
            if (row.DebugExtra.Length > 0)
            {
                if (row.Status != "read") failures.Add($"row {row.Key}: open_at_debug_extra is allowed only on a read row");
                if (!row.Reason.Contains("Debug-only delta:", StringComparison.Ordinal)) failures.Add($"row {row.Key}: open_at_debug_extra needs a reason sentence that begins \"Debug-only delta:\"");
                if (row.DebugExtra.Intersect(row.OpenAt, StringComparer.Ordinal).Any()) failures.Add($"row {row.Key}: open_at_debug_extra must be disjoint from open_at");
            }
            if (row.Status == "guard-il")
            {
                var why = guardCheck(row);
                if (why is not null) failures.Add($"row {row.Key}: guard {row.Guard} not found in {string.Join(";", row.GuardIn)} (IL): {why}");
            }
            else if (row.Status != "read") failures.Add($"row {row.Key}: status '{row.Status}' is neither guard-il nor read");
            if (!evidenceExists(row)) failures.Add($"row {row.Key}: evidence line absent from its file: {row.Evidence}");
        }
        foreach (var (key, leaf) in leaves)
            if (!seen.Contains(key))
                failures.Add($"leaf {key} has no row; add: {key}\t{leaf.Kind}\t{leaf.Reaches}\t{string.Join(";", leaf.OpenAt)}");
        if (table.Count > ReportBound) failures.Add($"table has {table.Count} rows, above the bound {ReportBound}: report");
        var guardIl = table.Count(r => r.Status == "guard-il");
        if (guardIl < GuardIlFloor) failures.Add($"guard-il rows {guardIl}, below the floor {GuardIlFloor}");
        if (table.Count(r => r.Status == "read") > table.Count - ReadMargin) failures.Add($"read rows {table.Count(r => r.Status == "read")} above total minus {ReadMargin}");
        return failures;
    }

    /// <summary>Whether <c>path#line</c> names a line, trimmed, that occurs in the file at that repo-relative path.</summary>
    internal static bool EvidenceExists(string evidence, string root)
    {
        var i = evidence.IndexOf('#', StringComparison.Ordinal);
        if (i <= 0) return false;
        var file = Path.Combine(root, evidence[..i]);
        var want = evidence[(i + 1)..].Trim();
        return want.Length > 0 && File.Exists(file) && File.ReadLines(file).Any(l => l.Trim() == want);
    }

    /// <summary>
    /// A guard re-checked in IL: <c>set:a|b</c> (the literals compared or added in the guard methods, set-equal) or <c>call:Type::Method</c> (called there).
    /// This is a presence check, not a dominance check.
    /// </summary>
    internal static string? GuardInIl(OwnWordsFlow flow, OwnWordsRow row)
    {
        var methods = row.GuardIn.SelectMany(g => flow.MethodsKeyed(g).Select(m => (g, m))).ToList();
        foreach (var g in row.GuardIn) if (!methods.Any(x => x.g == g)) return $"method {g} not found";
        if (row.Guard.StartsWith("set:", StringComparison.Ordinal))
        {
            var want = new SortedSet<string>(row.Guard[4..].Split('|'), StringComparer.Ordinal);
            var got = new SortedSet<string>(methods.SelectMany(x => flow.GuardLiterals(x.m)), StringComparer.Ordinal);
            return want.SetEquals(got) ? null : $"literal set is {{{string.Join("|", got)}}}";
        }
        if (row.Guard.StartsWith("call:", StringComparison.Ordinal))
        {
            var callee = row.Guard[5..];
            return methods.Any(x => flow.Calls(x.m).Contains(callee)) ? null : "callee not called";
        }
        return "guard is neither set: nor call:";
    }
}
