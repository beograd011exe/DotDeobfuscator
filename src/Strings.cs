using dnlib.DotNet;
using dnlib.DotNet.Emit;

/// <summary>Inlines Dotfuscator encrypted strings: ldstr cipher; key; call string D(string, int).</summary>
static class Strings {
    public static (int Decrypters, int Decrypted) Decrypt(ModuleDef module, List<MethodDef> bodies) {
        var magics = new Dictionary<MethodDef, int>();
        foreach (var m in bodies)
            if (Magic(m) is { } magic) magics[m] = magic;
        if (magics.Count == 0) return (0, 0);

        int done = 0, missed = 0;
        foreach (var m in bodies) {
            var code = m.Body.Instructions;
            for (int i = 0; i < code.Count; i++) {
                if (code[i].OpCode.Code != Code.Call || code[i].Operand is not IMethod callee
                    || callee.ResolveMethodDef() is not { } def || !magics.TryGetValue(def, out int magic)) continue;
                if (i < 2 || code[i - 2].OpCode.Code != Code.Ldstr || Constant(m.Body, code[i - 1]) is not { } key) { missed++; continue; }
                code[i - 2].Operand = Decode((string)code[i - 2].Operand, magic + key);
                foreach (var dead in new[] { code[i - 1], code[i] }) { dead.OpCode = OpCodes.Nop; dead.Operand = null; }
                done++;
            }
        }
        if (missed > 0) Console.Error.WriteLine($"warning: {missed} encrypted string call(s) had an unexpected shape and were left alone");
        return (magics.Count, done);
    }

    /// <summary>Each char is two bytes, high/low swapped, XORed with a key byte that increments per byte.</summary>
    public static string Decode(string s, int seed) {
        byte key = unchecked((byte)seed);
        return string.Create(s.Length, (s, key), static (output, state) => {
            var (text, k) = state;
            for (int i = 0; i < output.Length; i++) {
                int high = (byte)text[i] ^ k++;
                int low = (byte)(text[i] >> 8) ^ k++;
                output[i] = (char)(high << 8 | low);
            }
        });
    }

    /// <summary>The seed is arg1 plus constants, computed right after arg0.ToCharArray().</summary>
    static int? Magic(MethodDef m) {
        if (!m.IsStatic || m.MethodSig.ToString() != "System.String (System.String,System.Int32)") return null;
        var code = m.Body.Instructions;
        bool Calls(string name) => code.Any(i => i.Operand is IMethod c && c.DeclaringType.FullName == "System.String" && c.Name == name);
        if (!Calls("ToCharArray") || !Calls("Intern")) return null;

        int p = code.TakeWhile(i => !(i.Operand is IMethod c && c.Name == "ToCharArray")).Count() + 1;
        if (p < code.Count && code[p].IsStloc()) p++;
        int sum = 0, args = 0;
        for (; p < code.Count && !code[p].IsStloc(); p++) {
            if (code[p].IsLdcI4()) sum = unchecked(sum + code[p].GetLdcI4Value());
            else if (code[p].IsLdarg() && code[p].GetParameterIndex() == 1) args++;
            else if (code[p].OpCode.Code != Code.Add) return null;
        }
        return args == 1 ? sum : null;
    }

    /// <summary>Keys are a literal, or a local that is only ever assigned one literal.</summary>
    static int? Constant(CilBody body, Instruction ins) {
        if (ins.IsLdcI4()) return ins.GetLdcI4Value();
        if (!ins.IsLdloc() || ins.GetLocal(body.Variables) is not { } v) return null;
        int? value = null;
        var code = body.Instructions;
        for (int i = 0; i < code.Count; i++) {
            if (code[i].OpCode.Code is Code.Ldloca or Code.Ldloca_S && code[i].GetLocal(body.Variables) == v) return null;
            if (!code[i].IsStloc() || code[i].GetLocal(body.Variables) != v) continue;
            if (i == 0 || !code[i - 1].IsLdcI4()) return null;
            int x = code[i - 1].GetLdcI4Value();
            if (value != null && value != x) return null;
            value = x;
        }
        return value;
    }
}
