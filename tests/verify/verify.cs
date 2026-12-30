// verify <original> <output of --no-rename>
// verify --wrap <input> <output>: adds the constant wrapping and opaque predicates of Dotfuscator 4.31, to test against
// verify --wrap7 <input> <output>: the same in the style of Dotfuscator 7
// Encrypted strings are decrypted in the original first, so a wrongly inlined string shows up as a difference.
// Decrypters and the Dotfuscator runtime may be missing from the cleaned version, anything else may not.
// Walks both versions of every method in lockstep. Switch-state locals are tracked as constants, unknown branches fork,
// and each instruction with an effect must match in opcode, operand, symbolic inputs and enclosing exception blocks.
// Symbols are constants, "A1" (argument load), "V1" (local load) or null (anything computed).
using System.Collections.Concurrent;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Op = dnlib.DotNet.Emit.Code;

const int Limit = 200_000;
if (args[0] is "--wrap" or "--wrap7") { Wrap(args[1], args[2], args[0] == "--wrap7"); return 0; }
var a = Methods(args[0], true);
var b = Methods(args[1], false);
var problems = new ConcurrentBag<string>();
int same = 0, capped = 0;
Parallel.ForEach(a, pair => {
    if (!b.TryGetValue(pair.Key, out var other)) { problems.Add($"missing: {pair.Key}"); return; }
    string? r;
    try {
        var y = new Side(other);
        r = Compare(new Side(pair.Value, y), y);
    } catch (Exception e) { r = e.GetType().Name + " " + e.Message; }
    if (r == null) Interlocked.Increment(ref same);
    else if (r == "limit") { Interlocked.Increment(ref capped); Console.WriteLine($"undecided: {pair.Key}"); }
    else problems.Add($"{pair.Key}: {r}");
});
foreach (var p in problems.Take(15)) Console.WriteLine(p);
Console.WriteLine($"{a.Count} methods: {same} equivalent, {problems.Count} different, {capped} undecided (state limit)");
return problems.IsEmpty && capped == 0 ? 0 : 1;

static void Wrap(string from, string to, bool v7) {
    var module = ModuleDefMD.Load(File.ReadAllBytes(from));
    foreach (var body in module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).Select(m => m.Body)) {
        body.SimplifyBranches();
        var code = body.Instructions;
        var v = body.Variables.Add(new Local(v7 ? module.CorLibTypes.Int16 : module.CorLibTypes.Int32));
        body.InitLocals = true;
        // 7.x: junk in the high half and arithmetic without effect around an int16, all of it sprinkled with nops
        IEnumerable<Instruction> Through() => v7 ? [Instruction.CreateLdcI4(1234 << 16), Instruction.Create(OpCodes.Add), Instruction.CreateLdcI4(1), Instruction.Create(OpCodes.Div),
            Instruction.Create(OpCodes.Nop), Instruction.Create(OpCodes.Stloc, v), Instruction.Create(OpCodes.Nop), Instruction.Create(OpCodes.Ldloca, v),
            Instruction.Create(OpCodes.Nop), Instruction.Create(OpCodes.Ldind_I2), Instruction.Create(OpCodes.Conv_I2)] : [Instruction.Create(OpCodes.Stloc, v), Instruction.Create(OpCodes.Ldloca, v), Instruction.Create(OpCodes.Ldind_I4)];
        for (int i = code.Count - 1; i >= 0; i--)
            if (code[i].IsLdcI4() && (!v7 || code[i].GetLdcI4Value() is >= short.MinValue and <= short.MaxValue)) foreach (var x in Through().Reverse()) code.Insert(i + 1, x);
        // switch (N == N), then if (true)
        var first = code[0];
        Instruction[] junk = [Instruction.CreateLdcI4(-22517), .. Through(), Instruction.CreateLdcI4(-22517), .. Through(), Instruction.Create(OpCodes.Ceq),
            Instruction.Create(OpCodes.Switch, new[] { first, first, first }), Instruction.CreateLdcI4(1), .. Through(), Instruction.Create(OpCodes.Brfalse, first)];
        for (int i = 0; i < junk.Length; i++) code.Insert(i, junk[i]);
        body.OptimizeBranches();
    }
    module.Write(to);
}

static Dictionary<string, MethodDef> Methods(string path, bool obfuscated) {
    var all = new Dictionary<string, MethodDef>();
    var module = ModuleDefMD.Load(File.ReadAllBytes(path));
    var bodies = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToList();
    if (obfuscated) {
        Strings.Decrypt(module, bodies);
        Leftovers.Remove(module);
    }
    foreach (var t in module.GetTypes().Where(t => t.FullName != "DotfuscatorAttribute"))
        for (int i = 0; i < t.Methods.Count; i++)
            if (t.Methods[i].HasBody) all[$"{t.FullName} #{i} {t.Methods[i].Name}"] = t.Methods[i];
    return all;
}

static string? Compare(Side x, Side y) {
    var seen = new HashSet<(string, string)>();
    var work = new Stack<(State, State)>();
    void Push(State s, State t) { s = x.Trim(s); t = y.Trim(t); if (seen.Add((s.Id(), t.Id()))) work.Push((s, t)); }
    Push(new State(0, new string?[x.Locals], []), new State(0, new string?[y.Locals], []));
    var hx = x.Body.ExceptionHandlers; var hy = y.Body.ExceptionHandlers;
    void Handlers() {
        // Handlers whose try block became live pair up in order.
        var lx = hx.Where(h => x.Live.Overlaps(x.Range(h))).ToList(); var ly = hy.Where(h => y.Live.Overlaps(y.Range(h))).ToList();
        if (lx.Count != ly.Count) throw new Exception($"handler count {lx.Count} vs {ly.Count}");
        for (int i = 0; i < lx.Count; i++) {
            var (p, q) = (lx[i], ly[i]);
            if (p.HandlerType != q.HandlerType || p.CatchType?.FullName != q.CatchType?.FullName) throw new Exception("handler kind");
            string?[] stack = p.IsCatch || p.IsFilter ? [null] : [];
            Push(new State(x.At[p.HandlerStart], new string?[x.Locals], stack), new State(y.At[q.HandlerStart], new string?[y.Locals], stack));
            if (p.IsFilter) Push(new State(x.At[p.FilterStart], new string?[x.Locals], stack), new State(y.At[q.FilterStart], new string?[y.Locals], stack));
        }
    }
    while (true) {
        while (work.TryPop(out var pair)) {
            if (seen.Count > Limit) return "limit";
            var s = x.Advance(pair.Item1); var t = y.Advance(pair.Item2);
            if (s == null || t == null) { if (s == null && t == null) continue; return "one side loops forever"; }
            var (i, j) = (x.Code[s.Pc], y.Code[t.Pc]);
            string where = $"at {i} / {j}";
            if (Side.Kind(i) != Side.Kind(j) || Side.Text(i) != Side.Text(j)) return "instruction " + where;
            if (x.Blocks(s.Pc) != y.Blocks(t.Pc)) return "exception blocks " + where;
            if (s.Stack.Length != t.Stack.Length) return "stack depth " + where;
            if (!s.Stack.SequenceEqual(t.Stack)) return "constant inputs " + where;
            var ns = x.Step(s); var nt = y.Step(t);
            if (ns.Count != nt.Count) return "successors " + where;
            for (int k = 0; k < ns.Count; k++) Push(ns[k], nt[k]);
        }
        int before = seen.Count;
        Handlers();
        if (seen.Count == before) return null;
    }
}

record State(int Pc, string?[] Locals, string?[] Stack) {
    public string Id() => Pc + "|" + string.Join(",", Locals) + "|" + string.Join(",", Stack);
}

sealed class Side {
    public readonly CilBody Body;
    public readonly IList<Instruction> Code;
    public readonly Dictionary<Instruction, int> At = [];
    public readonly HashSet<int> Live = [];
    public readonly int Locals;
    readonly bool returnsValue, hasFinally;
    readonly HashSet<int> tracked = [], dead = [];

    /// <param name="cleaned">The other side. Locals it never reads are dead: a read here would then show up as a mismatch.</param>
    public Side(MethodDef m, Side? cleaned = null) {
        Body = m.Body;
        Body.SimplifyBranches();
        Code = Body.Instructions;
        // Nops nothing jumps to only get in the way of looking at neighbours.
        var entered = Code.SelectMany(x => x.Operand switch { Instruction t => [t], IList<Instruction> ts => ts, _ => Enumerable.Empty<Instruction>() })
            .Concat(Body.ExceptionHandlers.SelectMany(h => new[] { h.TryStart, h.TryEnd, h.FilterStart, h.HandlerStart, h.HandlerEnd })).ToHashSet();
        for (int i = Code.Count - 1; i >= 0; i--) if (Code[i].OpCode.Code == Op.Nop && !entered.Contains(Code[i])) Code.RemoveAt(i);
        // Reading an int through its address is just reading it.
        var wrapped = new HashSet<int>();
        for (int i = 1; i < Code.Count; i++) {
            if (Code[i].OpCode.Code is not (Op.Ldind_I4 or Op.Ldind_I2) || Code[i - 1].OpCode.Code is not (Op.Ldloca or Op.Ldloca_S)) continue;
            var v = Code[i - 1].GetLocal(Body.Variables);
            if (v.Type.ElementType != (Code[i].OpCode.Code == Op.Ldind_I4 ? ElementType.I4 : ElementType.I2)) continue;
            Code[i - 1].OpCode = OpCodes.Ldloc;
            Code[i].OpCode = OpCodes.Nop;
            wrapped.Add(v.Index);
        }
        for (int i = Code.Count - 1; i >= 0; i--) if (Code[i].OpCode.Code == Op.Nop && !entered.Contains(Code[i])) Code.RemoveAt(i);
        tracked.UnionWith(wrapped);
        Locals = Body.Variables.Count;
        returnsValue = m.MethodSig.RetType.ElementType != ElementType.Void;
        hasFinally = Body.ExceptionHandlers.Any(h => h.IsFinally);
        for (int i = 0; i < Code.Count; i++) {
            At[Code[i]] = i;
        }
        var addressed = new HashSet<int>();
        dead = Enumerable.Range(0, Locals).ToHashSet();
        for (int i = 0; i < Code.Count; i++) {
            bool address = Code[i].OpCode.Code == Op.Ldloca || Code[i].OpCode.Code == Op.Ldloca_S;
            if (!address && !Code[i].IsLdloc()) continue;
            int v = Code[i].GetLocal(Body.Variables).Index;
            dead.Remove(v);
            if (address) addressed.Add(v);
            else if (i + 1 < Code.Count && Code[i + 1].OpCode.Code == Op.Switch) tracked.Add(v);
        }
        tracked.ExceptWith(addressed);
        if (cleaned != null) { dead = cleaned.dead; cleaned.tracked.Clear(); cleaned.tracked.UnionWith(tracked); }
    }

    int End(Instruction? i) => i == null ? Code.Count : At[i];
    public IEnumerable<int> Range(ExceptionHandler h) => Enumerable.Range(At[h.TryStart], End(h.TryEnd) - At[h.TryStart]);
    public string Blocks(int p) => string.Join(";", Body.ExceptionHandlers.Select(h =>
        p >= At[h.TryStart] && p < End(h.TryEnd) ? $"try {h.HandlerType} {h.CatchType?.FullName}" :
        p >= At[h.HandlerStart] && p < End(h.HandlerEnd) ? $"in {h.HandlerType} {h.CatchType?.FullName}" :
        h.FilterStart != null && p >= At[h.FilterStart] && p < At[h.HandlerStart] ? "filter" : null).Where(s => s != null));

    public static string Kind(Instruction i) => i.IsLdarg() ? "ldarg" : i.IsStarg() ? "starg" : i.OpCode.Name;
    public static string Text(Instruction i) => i.Operand switch {
        Instruction or IList<Instruction> or null => "",
        Local l => "V" + l.Index,
        Parameter p => "A" + p.Index,
        IMDTokenProvider and IFullName f => f.FullName,
        var o => o.ToString()!,
    };

    HashSet<int>[]? live;

    /// <summary>Forgets constants that are never read again. Without this, stale state variables multiply the states.</summary>
    public State Trim(State s) {
        if (s.Locals.All(v => v == null)) return s;
        live ??= Liveness();
        return s with { Locals = s.Locals.Select((v, i) => live[s.Pc].Contains(i) ? v : null).ToArray() };
    }

    /// <summary>Tracked locals that may be read before being overwritten. Handlers start with unknown locals, so they do not count.</summary>
    HashSet<int>[] Liveness() {
        var result = Code.Select(_ => new HashSet<int>()).ToArray();
        for (bool changed = true; changed;) {
            changed = false;
            for (int p = Code.Count - 1; p >= 0; p--) {
                var i = Code[p];
                var now = new HashSet<int>();
                if (i.Operand is Instruction t) now.UnionWith(result[At[t]]);
                else if (i.Operand is IList<Instruction> ts) foreach (var x in ts) now.UnionWith(result[At[x]]);
                if (i.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw) && p + 1 < Code.Count) now.UnionWith(result[p + 1]);
                if (i.IsStloc()) now.Remove(i.GetLocal(Body.Variables).Index);
                if (i.IsLdloc() && tracked.Contains(i.GetLocal(Body.Variables).Index)) now.Add(i.GetLocal(Body.Variables).Index);
                if (now.Count != result[p].Count) { result[p] = now; changed = true; }
            }
        }
        return result;
    }

    bool Literal(int p) => LiteralStart(p) >= 0;

    /// <summary>Where the literal ending at p starts, -1 if it is not one. Arithmetic on literals is still literal.</summary>
    int LiteralStart(int p) {
        if (p < 0) return -1;
        if (Code[p].IsLdcI4()) return p;
        if (Code[p].OpCode.Code is Op.Conv_I4 or Op.Conv_Ovf_I4 or Op.Conv_I2 or Op.Conv_I or Op.Nop) return LiteralStart(p - 1);
        if (Code[p].OpCode.Code is Op.Add or Op.Sub or Op.Mul or Op.Div) return LiteralStart(p - 1) is >= 0 and var right ? LiteralStart(right - 1) : -1;
        // "N; stloc v; ldloc v" is still the literal N
        return p > 1 && Code[p].IsLdloc() && Code[p - 1].IsStloc() && Code[p].GetLocal(Body.Variables) == Code[p - 1].GetLocal(Body.Variables) ? LiteralStart(p - 2) : -1;
    }

    static int? Const(string? s) => int.TryParse(s, out int n) ? n : null;

    /// <summary>Runs constant bookkeeping up to the next instruction that matters; null if it never gets to one.</summary>
    public State? Advance(State s) {
        var (pc, locals, stack) = (s.Pc, (string?[])s.Locals.Clone(), new Stack<string?>(s.Stack));
        for (int n = 0; n < 100_000; n++) {
            Live.Add(pc);
            var i = Code[pc];
            var c = i.OpCode.Code;
            string? top = stack.Count > 0 ? stack.Peek() : null;
            string? second = stack.Count > 1 ? stack.ElementAt(1) : null;
            int next = pc + 1;
            if (i.IsLdcI4()) stack.Push(i.GetLdcI4Value().ToString());
            else if (i.IsLdarg()) stack.Push(Text(i));
            else if (i.IsLdloc()) stack.Push(locals[i.GetLocal(Body.Variables).Index] ?? Text(i));
            // Literals only: following computed values would unroll counting loops.
            else if (i.IsStloc() && Const(top) != null && Literal(pc - 1) && tracked.Contains(i.GetLocal(Body.Variables).Index))
                locals[i.GetLocal(Body.Variables).Index] = i.GetLocal(Body.Variables).Type.ElementType == ElementType.I2
                    ? ((short)Const(stack.Pop())!.Value).ToString() : stack.Pop();
            else if (i.IsStloc() && top != null && dead.Contains(i.GetLocal(Body.Variables).Index)) stack.Pop();
            else if (c == Op.Nop) { }
            // The unused key argument of 7.x string decryption.
            else if (c == Op.Ldstr && Code[pc + 1].IsStloc() && dead.Contains(Code[pc + 1].GetLocal(Body.Variables).Index)) next = pc + 2;
            else if (Const(top) is { } wide && Narrow(c, wide) is { } narrow) { stack.Pop(); stack.Push(narrow.ToString()); }
            else if (c == Op.Conv_I && Const(top) != null && Code[pc + 1].IsStloc()
                && Code[pc + 1].GetLocal(Body.Variables).Type.ElementType == ElementType.I4) { }
            else if ((c == Op.Conv_I4 || c == Op.Conv_Ovf_I4) && Const(top) != null) { }
            else if (c == Op.Pop && top != null) stack.Pop();
            else if (c == Op.Br) next = At[(Instruction)i.Operand];
            else if ((c == Op.Brtrue || c == Op.Brfalse) && Const(top) is { } b) {
                stack.Pop();
                if (b != 0 == (c == Op.Brtrue)) next = At[(Instruction)i.Operand];
            }
            else if (c == Op.Switch && Const(top) is { } k) {
                stack.Pop();
                var ts = (IList<Instruction>)i.Operand;
                if ((uint)k < (uint)ts.Count) next = At[ts[k]];
            }
            else if (Const(second) is { } l && Const(top) is { } r && Evaluate(c, l, r) is { } value) {
                stack.Pop();
                stack.Pop();
                if (i.Operand is Instruction t) { if (value != 0) next = At[t]; }
                else stack.Push(value.ToString());
            }
            else return new State(pc, locals, [.. stack.Reverse()]);
            pc = next;
        }
        return null;
    }

    static int? Evaluate(Op c, int l, int r) => c switch {
        Op.Ceq or Op.Beq => l == r ? 1 : 0,
        Op.Bne_Un => l != r ? 1 : 0,
        Op.Cgt or Op.Bgt => l > r ? 1 : 0,
        Op.Clt or Op.Blt => l < r ? 1 : 0,
        Op.Bge => l >= r ? 1 : 0,
        Op.Ble => l <= r ? 1 : 0,
        Op.Add => unchecked(l + r), Op.Sub => unchecked(l - r), Op.Mul => unchecked(l * r),
        Op.Div when r != 0 && !(l == int.MinValue && r == -1) => l / r,
        Op.Xor => l ^ r, Op.And => l & r, Op.Or => l | r,
        _ => null,
    };

    static int? Narrow(Op c, int x) => c switch {
        Op.Conv_I1 => (sbyte)x, Op.Conv_U1 => (byte)x, Op.Conv_I2 => (short)x, Op.Conv_U2 => (ushort)x, _ => null,
    };

    public List<State> Step(State s) {
        var i = Code[s.Pc];
        var c = i.OpCode.Code;
        var locals = s.Locals;
        if (i.IsStloc()) { locals = (string?[])locals.Clone(); locals[i.GetLocal(Body.Variables).Index] = null; }
        if (c is Op.Leave && hasFinally) locals = new string?[Locals];
        i.CalculateStackUsage(returnsValue, out int push, out int pop);
        var stack = pop == -1 ? [] : s.Stack[..^pop];
        if (c == Op.Dup) stack = [.. stack, s.Stack[^1], s.Stack[^1]];
        else stack = [.. stack, .. new string?[push]];
        var next = new List<State>();
        if (i.Operand is Instruction t) next.Add(new State(At[t], locals, stack));
        else if (i.Operand is IList<Instruction> ts) next.AddRange(ts.Select(x => new State(At[x], locals, stack)));
        if (i.OpCode.FlowControl is not (FlowControl.Branch or FlowControl.Return or FlowControl.Throw)) next.Add(new State(s.Pc + 1, locals, stack));
        return next;
    }
}
