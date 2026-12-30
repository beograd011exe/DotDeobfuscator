using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.DotNet.Emit;

/// <summary>
/// Undoes Dotfuscator control-flow obfuscation by jump threading: whenever an edge leads into side-effect-free
/// code whose outcome is known (opaque constants, or "state = N; goto switch(state)"), the edge is
/// pointed straight at the outcome. Dispatchers and junk become unreachable and are dropped.
/// Instructions keep their order, so exception regions stay valid; see Splice for the one exception.
/// </summary>
static class ControlFlow {
    public static void Clean(CilBody body) {
        body.SimplifyBranches();
        // Dotfuscator 7 scatters nops inside the patterns below. The first pass drops them, along with unreachable code.
        if (body.HasInstructions) new Pass(body).Run();
        Unwrap(body);
        // Each pass either shrinks the body or shortens edges. The cap is only a safety net.
        for (int n = 0; n < 200 && (Fold(body) | new Pass(body).Run()); n++) { }
        // Deleting code can leave a block that is only reached from below with values on the stack. The CLR accepts that,
        // but linear stack calculators do not, so restore a conventional order. Only then: splicing can also cause it.
        if (!Measurable(body)) new Pass(body).Splice();
        body.OptimizeBranches();
        // The code never got deeper, so the original limit is still a safe one.
        if (!Measurable(body)) body.KeepOldMaxStack = true;
    }

    static IEnumerable<Instruction> Targets(Instruction x) => x.Operand switch {
        Instruction t => [t], IList<Instruction> ts => ts, _ => [],
    };

    /// <summary>Instructions control may reach other than by falling through from the one above.</summary>
    static HashSet<Instruction> Entered(CilBody body) => body.Instructions.SelectMany(Targets)
        .Concat(body.ExceptionHandlers.SelectMany(h => new[] { h.TryStart, h.TryEnd, h.FilterStart, h.HandlerStart, h.HandlerEnd }))
        .Where(x => x != null).ToHashSet();

    /// <summary>
    /// Dotfuscator 4.31 passes constants through "stloc v; ldloca v; ldind.i4", and 7.x does the same with ldind.i2 and an int16 local.
    /// Reading a local through its address is just ldloc, and when every read of v directly follows its own store, v carries nothing
    /// and both instructions can go. What is left of an int16 local is the truncation.
    /// </summary>
    static void Unwrap(CilBody body) {
        var code = body.Instructions;
        var entered = Entered(body);

        var wrappers = new HashSet<Local>();
        for (int i = 1; i < code.Count; i++) {
            ElementType? read = code[i].OpCode.Code switch { Code.Ldind_I4 => ElementType.I4, Code.Ldind_I2 => ElementType.I2, _ => null };
            if (read == null || entered.Contains(code[i]) || code[i - 1].OpCode.Code is not (Code.Ldloca or Code.Ldloca_S)
                || code[i - 1].GetLocal(body.Variables) is not { } v || v.Type.ElementType != read) continue;
            code[i - 1].OpCode = OpCodes.Ldloc;
            code[i].OpCode = OpCodes.Nop;
            wrappers.Add(v);
        }
        if (wrappers.Count == 0) return;
        // The code below and the later passes look at neighbouring instructions, so the nops have to go now.
        RemoveNops(code, entered);

        bool FollowsStore(int i, Local v) => i > 0 && code[i].IsLdloc() && !entered.Contains(code[i])
            && code[i - 1].IsStloc() && code[i - 1].GetLocal(body.Variables) == v;
        for (int i = 0; i < code.Count; i++)
            if ((code[i].IsLdloc() || code[i].OpCode.Code is Code.Ldloca or Code.Ldloca_S)
                && code[i].GetLocal(body.Variables) is { } v && !FollowsStore(i, v)) wrappers.Remove(v);
        for (int i = 1; i < code.Count; i++) {
            if (!code[i].IsLdloc() || code[i].GetLocal(body.Variables) is not { } v || !wrappers.Contains(v)) continue;
            Replace(code[i - 1], v.Type.ElementType == ElementType.I2 ? OpCodes.Conv_I2 : OpCodes.Nop);
            Replace(code[i], OpCodes.Nop);
        }
        RemoveNops(code, entered);
    }

    /// <summary>
    /// Evaluates constant arithmetic in place. Dotfuscator 7 writes the state 1 as "ldc 13369345 + 2097152 - 2097152, conv.i2, conv.i".
    /// </summary>
    static bool Fold(CilBody body) {
        var code = body.Instructions;
        var entered = Entered(body);
        bool changed = false;
        for (int i = 1; i < code.Count; i++) {
            if (entered.Contains(code[i]) || !code[i - 1].IsLdcI4()) continue;
            int x = code[i - 1].GetLdcI4Value();
            int? result = null;
            int used = 1;
            if (Convert(code[i].OpCode.Code, x) is { } narrow) result = narrow;
            // Storing a native int in an int32 local truncates it again.
            else if (code[i].OpCode.Code == Code.Conv_I && i + 1 < code.Count && !entered.Contains(code[i + 1]) && code[i + 1].IsStloc()
                && code[i + 1].GetLocal(body.Variables)?.Type.ElementType == ElementType.I4) result = x;
            else if (i > 1 && !entered.Contains(code[i - 1]) && code[i - 2].IsLdcI4()) {
                result = Compute(code[i].OpCode.Code, code[i - 2].GetLdcI4Value(), x);
                used = 2;
            }
            if (result is not { } value) continue;
            // The first instruction may be a branch target, so that is the one to keep.
            var first = code[i - used];
            first.OpCode = OpCodes.Ldc_I4;
            first.Operand = value;
            for (int k = 0; k < used; k++) code.RemoveAt(i - used + 1);
            i = Math.Max(0, i - used - 1);
            changed = true;
        }
        return changed;
    }

    static void Replace(Instruction ins, OpCode op) { ins.OpCode = op; ins.Operand = null; }

    static void RemoveNops(IList<Instruction> code, HashSet<Instruction> entered) {
        for (int i = code.Count - 1; i >= 0; i--)
            if (code[i].OpCode.Code == Code.Nop && !entered.Contains(code[i])) code.RemoveAt(i);
    }

    /// <summary>Conversions whose result is still an int32 on the stack.</summary>
    static int? Convert(Code op, int x) => op switch {
        Code.Conv_I1 => (sbyte)x, Code.Conv_U1 => (byte)x, Code.Conv_I2 => (short)x, Code.Conv_U2 => (ushort)x, Code.Conv_I4 => x,
        _ => null,
    };

    static int? Compute(Code op, int x, int y) => op switch {
        Code.Ceq => x == y ? 1 : 0, Code.Cgt => x > y ? 1 : 0, Code.Clt => x < y ? 1 : 0,
        Code.Cgt_Un => (uint)x > (uint)y ? 1 : 0, Code.Clt_Un => (uint)x < (uint)y ? 1 : 0,
        Code.Add => unchecked(x + y), Code.Sub => unchecked(x - y), Code.Mul => unchecked(x * y),
        // Division that would throw at run time is left alone.
        Code.Div when y != 0 && !(x == int.MinValue && y == -1) => x / y,
        Code.Xor => x ^ y, Code.And => x & y, Code.Or => x | y,
        _ => null,
    };

    static bool Measurable(CilBody body) => MaxStackCalculator.GetMaxStack(body.Instructions, body.ExceptionHandlers, out _);

    sealed class Pass {
        readonly CilBody body;
        readonly IList<Instruction> code;
        readonly Dictionary<Instruction, int> index = [];
        readonly int[] region;
        readonly HashSet<Local> unread;
        readonly Dictionary<Local, int> tracked = []; // locals used as switch state -> slot
        readonly int?[]?[] entry;                     // known state values on entry; null = unreachable

        public Pass(CilBody body) {
            this.body = body;
            code = body.Instructions;
            for (int i = 0; i < code.Count; i++) index[code[i]] = i;
            region = Regions();

            unread = [.. body.Variables];
            var addressTaken = new HashSet<Local>();
            for (int i = 0; i < code.Count; i++) {
                bool address = code[i].OpCode.Code is Code.Ldloca or Code.Ldloca_S;
                if (!address && !code[i].IsLdloc()) continue;
                if (code[i].GetLocal(body.Variables) is not { } v) continue;
                unread.Remove(v);
                if (address) addressTaken.Add(v);
                else if (i + 1 < code.Count && code[i + 1].OpCode.Code == Code.Switch) tracked.TryAdd(v, tracked.Count);
            }
            foreach (var v in addressTaken) tracked.Remove(v);
            int slot = 0;
            foreach (var v in tracked.Keys.ToList()) tracked[v] = slot++;
            entry = new int?[]?[code.Count];
        }

        public bool Run() {
            if (code.Count == 0) return false;
            Flow();
            bool changed = false;
            var inserts = new List<(int At, Instruction Target)>();
            var edits = new List<Action>();

            for (int i = 0; i < code.Count; i++) {
                if (entry[i] is not { } known) continue;
                var ins = code[i];
                var after = Transfer(i, known);

                if (ins.Operand is Instruction target) {
                    int t = Thread(i, index[target], after);
                    if (t != index[target]) { var to = code[t]; edits.Add(() => ins.Operand = to); }
                }
                else if (ins.Operand is IList<Instruction> targets) {
                    for (int k = 0; k < targets.Count; k++) {
                        int slot = k, t = Thread(i, index[targets[k]], after);
                        if (t != index[targets[k]]) { var to = code[t]; edits.Add(() => targets[slot] = to); }
                    }
                }
                else {
                    int t = Follow(i, known);
                    if (t != i && !IsNop(ins)) {
                        var to = code[t];
                        edits.Add(() => { ins.OpCode = OpCodes.Br; ins.Operand = to; });
                        continue;
                    }
                }

                // Falling into a dispatcher shared with other edges.
                if (FallsThrough(ins) && i + 1 < code.Count && region[i] == region[i + 1] && !IsNop(code[i + 1])) {
                    int t = Follow(i + 1, after);
                    if (t != i + 1 && Follow(i + 1, entry[i + 1]!) == i + 1) inserts.Add((i + 1, code[t]));
                }
            }

            foreach (var e in edits) { e(); changed = true; }
            var reachable = Enumerable.Range(0, code.Count).Where(i => entry[i] != null).Select(i => code[i]).ToHashSet();
            for (int k = inserts.Count - 1; k >= 0; k--) {
                var br = Instruction.Create(OpCodes.Br, inserts[k].Target);
                code.Insert(inserts[k].At, br);
                reachable.Add(br);
                changed = true;
            }
            return Compact(reachable) || changed;
        }

        /// <summary>
        /// Replaces "br X" with the block at X when nothing else reaches X. Stays within one exception region.
        /// </summary>
        public void Splice() {
            var refs = code.SelectMany(ControlFlow.Targets).CountBy(t => t).ToDictionary();
            var bounds = body.ExceptionHandlers
                .SelectMany(h => new[] { h.TryStart, h.TryEnd, h.FilterStart, h.HandlerStart, h.HandlerEnd }).Where(x => x != null).ToHashSet();
            var regionOf = code.Select((x, i) => (x, region[i])).ToDictionary();
            var next = new Dictionary<Instruction, Instruction>();
            var prev = new Dictionary<Instruction, Instruction>();
            for (int i = 1; i < code.Count; i++) { next[code[i - 1]] = code[i]; prev[code[i]] = code[i - 1]; }
            var first = code[0];
            void Join(Instruction? a, Instruction? b) {
                if (a != null) { if (b != null) next[a] = b; else next.Remove(a); }
                if (b != null) { if (a != null) prev[b] = a; else prev.Remove(b); }
            }

            foreach (var br in code.Where(x => x.OpCode.Code == Code.Br).ToList()) {
                var start = (Instruction)br.Operand;
                if (start == first || br == first || bounds.Contains(br) || refs.ContainsKey(br) || refs[start] != 1
                    || !prev.TryGetValue(start, out var above) || FallsThrough(above)) continue;
                var end = start;
                bool movable = true;
                for (; ; end = next[end]) {
                    movable = end != br && !bounds.Contains(end) && regionOf[end] == regionOf[br];
                    if (!movable || !FallsThrough(end)) break;
                }
                if (!movable) continue;
                Join(above, next.GetValueOrDefault(end));
                var before = prev[br];
                var after = next.GetValueOrDefault(br);
                Join(before, start);
                Join(end, after);
            }

            var order = new List<Instruction>();
            for (Instruction? x = first; x != null; x = next.GetValueOrDefault(x)) order.Add(x);
            code.Clear();
            foreach (var x in order) code.Add(x);
        }

        /// <summary>Forward constant propagation of the state locals; doubles as reachability.</summary>
        void Flow() {
            var work = new Stack<int>();
            void Enter(int i, int?[] state) {
                if (i >= code.Count) throw new InvalidOperationException("control falls off the end of the method");
                if (entry[i] is not { } old) entry[i] = (int?[])state.Clone();
                else {
                    bool lost = false;
                    for (int k = 0; k < old.Length; k++)
                        if (old[k] != null && old[k] != state[k]) { old[k] = null; lost = true; }
                    if (!lost) return;
                }
                work.Push(i);
            }
            var unknown = new int?[tracked.Count];
            Enter(0, unknown);
            var pending = body.ExceptionHandlers.ToList();
            while (work.Count > 0) {
                while (work.TryPop(out int i)) {
                    var ins = code[i];
                    var after = Transfer(i, entry[i]!);
                    if (ins.Operand is Instruction t) Enter(index[t], after);
                    else if (ins.Operand is IList<Instruction> ts) foreach (var x in ts) Enter(index[x], after);
                    if (FallsThrough(ins)) Enter(i + 1, after);
                }
                // Handlers are live once anything in their try block is.
                foreach (var h in pending.ToList()) {
                    if (!Enumerable.Range(index[h.TryStart], End(h.TryEnd) - index[h.TryStart]).Any(i => entry[i] != null)) continue;
                    pending.Remove(h);
                    Enter(index[h.HandlerStart], unknown);
                    if (h.FilterStart != null) Enter(index[h.FilterStart], unknown);
                }
            }
        }

        int?[] Transfer(int i, int?[] state) {
            var ins = code[i];
            // A finally block may run in between and overwrite state.
            if (ins.OpCode.Code is Code.Leave or Code.Leave_S && body.ExceptionHandlers.Any(h => h.IsFinally))
                return new int?[state.Length];
            if (!ins.IsStloc() || ins.GetLocal(body.Variables) is not { } v || !tracked.TryGetValue(v, out int slot)) return state;
            var next = (int?[])state.Clone();
            next[slot] = i > 0 && !Targets.Contains(i) && code[i - 1].IsLdcI4() ? code[i - 1].GetLdcI4Value() : null;
            return next;
        }

        HashSet<int>? targetsCache;
        HashSet<int> Targets => targetsCache ??= code.SelectMany(ControlFlow.Targets).Select(t => index[t]).ToHashSet();

        /// <summary>Best destination for the edge from -> to.</summary>
        int Thread(int from, int to, int?[] state) {
            bool leave = code[from].OpCode.Code is Code.Leave or Code.Leave_S;
            // A try block may only be entered at its first instruction.
            if (leave ? body.ExceptionHandlers.Any(h => index[h.TryStart] == to) : region[from] != region[to]) return to;
            return Follow(to, state);
        }

        /// <summary>
        /// Evaluates pure code from start and returns the furthest point where it has left no trace:
        /// nothing on the stack, no live local written.
        /// </summary>
        int Follow(int start, int?[] state) {
            int p = start, last = start;
            var stack = new Stack<(int? Value, bool Local)>();
            for (int steps = 0; steps < 2000; steps++) {
                if (p >= code.Count || region[p] != region[start]) return last;
                var ins = code[p];
                int next = p + 1;
                if (ins.IsLdcI4()) stack.Push((ins.GetLdcI4Value(), false));
                else if (ins.IsLdloc() && ins.GetLocal(body.Variables) is { } v)
                    stack.Push((tracked.TryGetValue(v, out int slot) ? state[slot] : null, true));
                else if (ins.IsLdarg()) stack.Push((null, true));
                else if (ins.OpCode.Code == Code.Ldstr) stack.Push((null, false)); // the unused key of 7.x string decryption
                else if (ins.IsStloc()) {
                    if (stack.Count == 0 || ins.GetLocal(body.Variables) is not { } d || !unread.Contains(d)) return last;
                    stack.Pop();
                }
                else switch (ins.OpCode.Code) {
                    case Code.Nop: break;
                    case Code.Br: case Code.Br_S: next = index[(Instruction)ins.Operand]; break;
                    case Code.Pop:
                        if (!stack.TryPop(out _)) return last;
                        break;
                    case Code.Conv_I1: case Code.Conv_U1: case Code.Conv_I2: case Code.Conv_U2: {
                        if (stack.Count == 0 || stack.Peek().Value is not { } wide) return last;
                        stack.Push((Convert(ins.OpCode.Code, wide), stack.Pop().Local));
                        break;
                    }
                    case Code.Conv_I4: case Code.Conv_Ovf_I4:
                        // Only an identity on int32, so the value has to be known.
                        if (stack.Count == 0 || stack.Peek().Value == null) return last;
                        break;
                    case Code.Switch: {
                        if (!stack.TryPop(out var s) || s.Value is not { } n) return last;
                        var ts = (IList<Instruction>)ins.Operand;
                        if ((uint)n < (uint)ts.Count) next = index[ts[n]];
                        break;
                    }
                    case Code.Brtrue: case Code.Brfalse: {
                        // Not through locals: that would peel the first test off ordinary loops.
                        if (!stack.TryPop(out var c) || c.Local || c.Value is not { } n) return last;
                        if (n != 0 == (ins.OpCode.Code == Code.Brtrue)) next = index[(Instruction)ins.Operand];
                        break;
                    }
                    default: {
                        if (stack.Count < 2) return last;
                        var b = stack.Pop();
                        var a = stack.Pop();
                        if (a.Local || b.Local || a.Value is not { } x || b.Value is not { } y) return last;
                        if (Compare(ins.OpCode.Code, x, y) is { } taken) {
                            if (taken) next = index[(Instruction)ins.Operand];
                        }
                        else if (Compute(ins.OpCode.Code, x, y) is { } r) stack.Push((r, false));
                        else return last;
                        break;
                    }
                }
                p = next;
                if (stack.Count == 0) last = p;
            }
            return start; // a genuine empty infinite loop
        }

        static bool? Compare(Code op, int x, int y) => op switch {
            Code.Beq => x == y, Code.Bne_Un => x != y,
            Code.Bgt => x > y, Code.Bge => x >= y, Code.Blt => x < y, Code.Ble => x <= y,
            Code.Bgt_Un => (uint)x > (uint)y, Code.Bge_Un => (uint)x >= (uint)y,
            Code.Blt_Un => (uint)x < (uint)y, Code.Ble_Un => (uint)x <= (uint)y,
            _ => null,
        };

        /// <summary>Removes unreachable code, nops, no-op casts and branches to the next instruction.</summary>
        bool Compact(HashSet<Instruction> reachable) {
            var targets = code.SelectMany(ControlFlow.Targets).ToHashSet();
            var keep = new bool[code.Count];
            var next = new Instruction?[code.Count + 1]; // first surviving instruction at or after i
            for (int i = code.Count - 1; i >= 0; i--) {
                var ins = code[i];
                index[ins] = i;
                bool drop = !reachable.Contains(ins) || IsNop(ins)
                    || ins.OpCode.Code is Code.Conv_Ovf_I4 or Code.Conv_I4 && i > 0 && code[i - 1].IsLdcI4()
                       && reachable.Contains(code[i - 1]) && !targets.Contains(ins)
                    || ins.OpCode.Code == Code.Br && next[i + 1] != null && index[(Instruction)ins.Operand] > i
                       && next[index[(Instruction)ins.Operand]] == next[i + 1];
                keep[i] = !drop;
                next[i] = drop ? next[i + 1] : ins;
            }
            if (keep.All(k => k)) return false;

            Instruction? Map(Instruction? x) => x == null ? null : next[index[x]];
            var kept = code.Where((_, i) => keep[i]).ToList();
            foreach (var ins in kept) {
                if (ins.Operand is Instruction t) ins.Operand = Map(t) ?? throw new InvalidOperationException("dangling branch");
                else if (ins.Operand is IList<Instruction> ts)
                    for (int k = 0; k < ts.Count; k++) ts[k] = Map(ts[k]) ?? throw new InvalidOperationException("dangling switch");
            }
            foreach (var h in body.ExceptionHandlers.ToList()) {
                h.TryStart = Map(h.TryStart);
                h.TryEnd = Map(h.TryEnd);
                h.FilterStart = Map(h.FilterStart);
                h.HandlerStart = Map(h.HandlerStart);
                h.HandlerEnd = Map(h.HandlerEnd);
                if (h.TryStart == null || h.TryStart == h.TryEnd) body.ExceptionHandlers.Remove(h);
            }
            code.Clear();
            foreach (var ins in kept) code.Add(ins);
            return true;
        }

        int End(Instruction? end) => end == null ? code.Count : index[end];

        /// <summary>Gives instructions the same id iff they sit in exactly the same try/filter/handler blocks.</summary>
        int[] Regions() {
            var ids = new int[code.Count];
            foreach (var h in body.ExceptionHandlers) {
                Split(index[h.TryStart], End(h.TryEnd));
                Split(index[h.HandlerStart], End(h.HandlerEnd));
                if (h.FilterStart != null) Split(index[h.FilterStart], index[h.HandlerStart]);
            }
            return ids;

            void Split(int from, int to) {
                int fresh = ids.Max() + 1;
                var map = new Dictionary<int, int>();
                for (int i = from; i < to; i++) {
                    if (!map.TryGetValue(ids[i], out int id)) map[ids[i]] = id = fresh++;
                    ids[i] = id;
                }
            }
        }

        static bool IsNop(Instruction i) => i.OpCode.Code == Code.Nop;

        static bool FallsThrough(Instruction i) => i.OpCode.FlowControl is not
            (FlowControl.Branch or FlowControl.Return or FlowControl.Throw) && i.OpCode.Code != Code.Jmp;
    }
}
