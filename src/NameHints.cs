using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Op = dnlib.DotNet.Emit.Code;

/// <summary>
/// Clues to original names that survive renaming. Each one was checked against members whose real names are intact:
/// designer Name strings, event wiring and accessors are reliable, log messages only under the filters below.
/// </summary>
static partial class NameHints {
    /// <summary>"[LoadData] ...", "&lt;LoadData&gt; ...", "LoadData error: ..." or "LoadData: ..."</summary>
    [GeneratedRegex(@"^\s*(?:[<\[]\s*(?<n>[A-Z][a-z0-9]+[A-Z][A-Za-z0-9]*)\s*[>\]]|(?<n>[A-Z][a-z0-9]+[A-Z][A-Za-z0-9]*)(?:\(\)|\s*:|\s+(?:error|failed|exception|start|end|begin)\b))")]
    private static partial Regex LogPrefix();

    [GeneratedRegex("^(On|Get|Set|Load|Init|Check|Show|Hide|Start|Stop|Kill|Download|Upload|Extract|Update|Open|Close|Create|Handle|Add|Remove|Delete|Restart|Enabled?|Disable|Save|Print|Cancel|Trigger|Clear|Try|Send|Parse|Export|Import|Run|Install|Uninstall|Restore|Find|Copy|Move|Connect|Disconnect|Refresh|Reset|Convert|Decrypt|Encrypt|Execute|Process|Query|Request|Wait|Write|Read)(?=[A-Z])")]
    private static partial Regex Verb();

    [GeneratedRegex("(Task|Page|Form|Control|View|Item|Dialog|Manager|Helper|Service|Panel|Client|Device|Loader|Handler|Path|State|Status|Type)$")]
    private static partial Regex Noun();

    public static IEnumerable<IMethod> CalledMethods(MethodDef m) =>
        m.HasBody ? m.Body.Instructions.Select(i => i.Operand).OfType<IMethod>().Where(x => x.IsMethod) : [];

    static List<Instruction> Code(MethodDef m) => m.HasBody ? m.Body.Instructions.Where(i => i.OpCode.Code != Op.Nop).ToList() : [];

    /// <summary>WinForms designers write this.field.Name = "field".</summary>
    public static Dictionary<FieldDef, string> DesignerNames(IEnumerable<MethodDef> methods) {
        var found = new Dictionary<FieldDef, string>();
        foreach (var m in methods) {
            var c = Code(m);
            for (int i = 2; i < c.Count; i++)
                if (c[i].Operand is IMethod { Name.String: "set_Name" } && c[i - 1].Operand is string { Length: > 0 } name
                    && Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$") && (c[i - 2].Operand as IField)?.ResolveFieldDef() is { } f)
                    found.TryAdd(f, name);
        }
        return found;
    }

    public static MethodDef? InitializeComponent(TypeDef t) {
        var built = t.FindInstanceConstructors().SelectMany(CalledMethods).Select(x => x.ResolveMethodDef()).ToHashSet();
        return t.Methods.Where(m => !m.IsStatic && !m.IsVirtual && m.MethodSig.Params.Count == 0 && built.Contains(m))
            .Where(m => CalledMethods(m).Any(x => x.Name == "SuspendLayout") && CalledMethods(m).Any(x => x.Name == "ResumeLayout"))
            .MaxBy(m => m.Body.Instructions.Count);
    }

    /// <summary>The field a compiler-generated event accessor combines into, and whether it adds or removes.</summary>
    public static (FieldDef Field, bool Add)? EventAccessor(MethodDef m) {
        if (m.IsVirtual || m.MethodSig.Params.Count != 1 || m.MethodSig.RetType.ElementType != ElementType.Void || !m.HasBody) return null;
        var c = Code(m);
        var calls = c.Where(i => i.OpCode.FlowControl == FlowControl.Call).Select(i => ((IMethod)i.Operand)).ToList();
        if (calls.Count is < 1 or > 2 || calls[0].DeclaringType.FullName != "System.Delegate" || calls[0].Name.String is not ("Combine" or "Remove")) return null;
        if (calls.Count == 2 && calls[1].Name != "CompareExchange") return null;
        var fields = c.Select(i => i.Operand).OfType<IField>().Where(f => f.IsField).Select(f => f.ResolveFieldDef()).Distinct().ToList();
        if (fields.Count != 1 || fields[0] is not { } field || field.DeclaringType != m.DeclaringType || field.IsStatic != m.IsStatic) return null;
        if (field.FieldType.FullName != m.MethodSig.Params[0].FullName) return null;
        return (field, calls[0].Name == "Combine");
    }

    /// <summary>The field a method does nothing but return or assign.</summary>
    public static FieldDef? TrivialAccess(MethodDef m, bool setter) {
        if (!m.HasBody || m.HasGenericParameters || m.MethodSig.Params.Count != (setter ? 1 : 0)
            || m.MethodSig.RetType.ElementType == ElementType.Void != setter) return null;
        var c = Code(m);
        int n = (m.IsStatic ? 0 : 1) + (setter ? 1 : 0);
        if (c.Count != n + 2 || !c.Take(n).All(i => i.IsLdarg()) || c[^1].OpCode.Code != Op.Ret) return null;
        if (c[n].OpCode.Code != (setter ? m.IsStatic ? Op.Stsfld : Op.Stfld
                                        : m.IsStatic ? Op.Ldsfld : Op.Ldfld)) return null;
        var f = ((IField)c[n].Operand).ResolveFieldDef();
        return f?.DeclaringType == m.DeclaringType && f.FieldType.FullName == (setter ? m.MethodSig.Params[0] : m.MethodSig.RetType).FullName ? f : null;
    }

    /// <summary>handler method -> every (source, event) it is attached to. Source is a field, the enclosing type, or null.</summary>
    public static Dictionary<MethodDef, HashSet<(IMemberDef? Source, IMethod Add)>> EventWiring(IEnumerable<MethodDef> methods) {
        var found = new Dictionary<MethodDef, HashSet<(IMemberDef?, IMethod)>>();
        foreach (var m in methods) {
            var c = Code(m);
            for (int i = 3; i < c.Count; i++) {
                if (c[i].Operand is not IMethod add || add.MethodSig?.Params.Count != 1 || c[i - 1].OpCode.Code != Op.Newobj
                    || c[i - 2].OpCode.Code != Op.Ldftn || ((IMethod)c[i - 2].Operand).ResolveMethodDef() is not { } handler) continue;
                IMemberDef? source = null;
                if (i >= 4 && add.MethodSig.HasThis)
                    source = c[i - 4].IsLdarg() && !m.IsStatic && c[i - 4].GetParameterIndex() == 0 ? m.DeclaringType
                        : c[i - 4].OpCode.Code is Op.Ldfld or Op.Ldsfld ? ((IField)c[i - 4].Operand).ResolveFieldDef() : null;
                if (!found.TryGetValue(handler, out var set)) found[handler] = set = [];
                set.Add((source, add));
            }
        }
        return found;
    }

    /// <summary>
    /// Messages name the method they are in, its caller or its class. Only accept a verb-first name that one single
    /// method of the type uses, is not a type name, and does not come from a lambda.
    /// </summary>
    public static Dictionary<MethodDef, string> LoggedNames(TypeDef t, HashSet<string> typeNames) {
        if (Generated(t)) return [];
        return t.Methods.Where(m => m.HasBody && !Generated(m))
            .Select(m => (Method: m, Names: Logged(m).ToList())).Where(x => x.Names.Count > 0)
            .SelectMany(x => x.Names.Select(n => (x.Method, Name: n, Only: x.Names.Count == 1)))
            .GroupBy(x => x.Name).Where(g => g.Count() == 1 && g.First().Only)
            .Where(g => Verb().IsMatch(g.Key) && !Noun().IsMatch(g.Key) && !typeNames.Contains(g.Key))
            .ToDictionary(g => g.First().Method, g => g.Key);
    }

    /// <summary>A class whose messages all start with one and the same class-like name, used by no other class.</summary>
    public static Dictionary<TypeDef, string> LoggedTypeNames(List<TypeDef> types) =>
        types.Where(t => !Generated(t)).Select(t => (Type: t, Names: t.Methods.SelectMany(Logged).Distinct().ToList()))
            .SelectMany(x => x.Names.Select(n => (x.Type, Name: n, Only: x.Names.Count == 1)))
            .GroupBy(x => x.Name).Where(g => g.Count() == 1 && g.First().Only && Noun().IsMatch(g.Key) && !g.Key.StartsWith("On"))
            .ToDictionary(g => g.First().Type, g => g.Key);

    static IEnumerable<string> Logged(MethodDef m) => Code(m).Select(i => i.Operand).OfType<string>()
        .Select(s => LogPrefix().Match(s)).Where(x => x.Success).Select(x => x.Groups["n"].Value).Distinct();

    public static bool Generated(IHasCustomAttribute x) =>
        x.CustomAttributes.IsDefined("System.Runtime.CompilerServices.CompilerGeneratedAttribute");
}
