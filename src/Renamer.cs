using System.Text.RegularExpressions;
using dnlib.DotNet;

/// <summary>
/// Original names are gone from the file, so unless a Map.xml supplies them this replaces a/b/c, which Dotfuscator reuses across as many
/// overloads as it can, with unique names that say what kind of thing they are.
/// </summary>
static partial class Renamer {
    [GeneratedRegex("^[a-z][a-z0-9]{0,2}$")] private static partial Regex Short();

    public static List<string> Rename(ModuleDef module, DotfuscatorMap? original) {
        var types = module.GetTypes().ToList();
        var plan = new List<(IFullName Def, string Name)>();
        var pinned = ExternalHierarchies(types);
        var taken = types.Select(t => t.Name.String).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var counters = new Dictionary<string, int>();

        foreach (var t in types) {
            if (t.IsGlobalModuleType) continue;
            if (original?.Types.GetValueOrDefault(t) is { } typeName) {
                if (typeName != t.FullName) plan.Add((t, typeName));
            }
            else if (Short().IsMatch(BareName(t)) && t.Namespace.Length == 0) {
                string kind = t.IsInterface ? "Interface" : t.IsEnum ? "Enum" : t.IsDelegate ? "Delegate" : t.IsValueType ? "Struct"
                    : t.BaseType is { } b && b.FullName != "System.Object" && !Short().IsMatch(BareName(b)) ? Identifier(BareName(b)) : "Class";
                string name;
                do name = $"{kind}_{counters[kind] = counters.GetValueOrDefault(kind) + 1}"; while (!taken.Add(name));
                int tick = t.Name.String.IndexOf('`');
                plan.Add((t, tick < 0 ? name : name + t.Name.String[tick..]));
            }

            // Dotfuscator hands out a..z before two letter names, so "id" in a type without "a" is a real name.
            var members = t.Fields.Select(f => f.Name.String).Concat(t.Methods.Select(m => m.Name.String))
                .Concat(t.Properties.Select(p => p.Name.String)).Concat(t.Events.Select(e => e.Name.String)).ToHashSet();
            bool Obfuscated(UTF8String n) => Short().IsMatch(n) && (n.Length == 1 || members.Contains("a"));
            string Unique(string stem) {
                for (int n = 1; ; n++) if (members.Add($"{stem}_{n}")) return $"{stem}_{n}";
            }

            foreach (var f in t.Fields.Where(f => Obfuscated(f.Name) || original?.Members.ContainsKey(f) == true))
                if (original?.Members.GetValueOrDefault(f) is { } name) plan.Add((f, name));
                else plan.Add((f, Unique(t.IsEnum ? "Value" : Camel(f.FieldType))));
            foreach (var m in t.Methods) {
                if (original?.Members.GetValueOrDefault(m) is { } name) {
                    if (!m.IsVirtual || !pinned.Contains(t)) plan.Add((m, name));
                }
                else if (Obfuscated(m.Name) && !m.IsRuntimeSpecialName && !m.IsPinvokeImpl) {
                    // Overrides and implementations must keep matching: same old name, same new name.
                    if (!m.IsVirtual) plan.Add((m, Unique("method")));
                    else if (!pinned.Contains(t)) plan.Add((m, "vmethod_" + m.Name));
                }
                NameParameters(m);
            }
            if (t.BaseType?.FullName == "System.Attribute") continue; // named arguments refer to properties by name
            foreach (var p in t.Properties.Where(p => Obfuscated(p.Name))) plan.Add((p, Unique("Property")));
            foreach (var e in t.Events.Where(e => Obfuscated(e.Name))) plan.Add((e, Unique("Event")));
        }

        // References through generic instances carry their own copy of the name.
        var refs = new List<(MemberRef Ref, IMemberDef Def)>();
        void Link(object? o) {
            if (o is MethodSpec s) o = s.Method;
            if (o is MemberRef r && r.DeclaringType?.ScopeType is TypeDef)
                if ((IMemberDef?)(r.IsFieldRef ? r.ResolveField() : r.ResolveMethod()) is { } def) refs.Add((r, def));
        }
        foreach (var m in types.SelectMany(t => t.Methods)) {
            foreach (var o in m.Overrides) { Link(o.MethodBody); Link(o.MethodDeclaration); }
            if (m.HasBody) foreach (var i in m.Body.Instructions) Link(i.Operand);
        }

        var map = plan.Select(p => $"{((IMDTokenProvider)p.Def).MDToken.Raw:X8} {p.Def.FullName} => {p.Name}").ToList();
        var resources = types.ToLookup(t => t.ReflectionFullName + ".resources");
        var ownedResources = module.Resources.Select(r => (r, Type: resources[r.Name].FirstOrDefault())).Where(x => x.Type != null).ToList();
        foreach (var (def, name) in plan) {
            if (def is TypeDef type && original?.Types.ContainsKey(type) == true) {
                string own = name[(name.LastIndexOf('/') + 1)..];
                int dot = type.IsNested ? -1 : own.LastIndexOf('.');
                type.Namespace = dot < 0 ? "" : own[..dot];
                type.Name = own[(dot + 1)..];
            }
            else def.Name = name;
        }
        foreach (var (r, def) in refs) r.Name = def.Name;
        foreach (var (r, owner) in ownedResources) r.Name = owner!.ReflectionFullName + ".resources";
        return map;
    }

    /// <summary>Types related to a non-framework external type, whose virtual names we cannot see and must not break.</summary>
    static HashSet<TypeDef> ExternalHierarchies(List<TypeDef> types) {
        var links = types.ToDictionary(t => t, _ => new List<TypeDef>());
        var pinned = new HashSet<TypeDef>();
        foreach (var t in types)
            foreach (var parent in t.Interfaces.Select(i => i.Interface).Append(t.BaseType)) {
                if (parent == null) continue;
                if (parent.ScopeType is TypeDef d) { links[t].Add(d); links[d].Add(t); }
                else if (!parent.FullName.StartsWith("System.") && !parent.FullName.StartsWith("Microsoft.")) pinned.Add(t);
            }
        var work = new Stack<TypeDef>(pinned);
        while (work.TryPop(out var t))
            foreach (var other in links[t]) if (pinned.Add(other)) work.Push(other);
        return pinned;
    }

    static void NameParameters(MethodDef m) {
        var ps = m.Parameters.Where(p => p.IsNormalMethodParameter).ToList();
        var used = ps.Select(p => p.Name).ToHashSet();
        bool handler = ps.Count == 2 && ps[0].Type.FullName == "System.Object" && ps[1].Type.TypeName.EndsWith("EventArgs");
        foreach (var p in ps) {
            if (p.Name.Length > 0 && !p.Name.StartsWith("A_")) continue;
            string stem = handler ? (p.MethodSigIndex == 0 ? "sender" : "e") : Camel(p.Type), name = stem;
            for (int n = 2; !used.Add(name); n++) name = stem + n;
            p.CreateParamDef();
            p.ParamDef.Name = name;
        }
    }

    static string BareName(IFullName t) => t.Name.String.Split('`')[0];

    static string Identifier(string s) => Regex.Replace(s, "[^A-Za-z0-9_]", "");

    static string Camel(TypeSig type) {
        string suffix = "";
        while (type is SZArraySig or ArraySig or ByRefSig or PtrSig or ModifierSig or PinnedSig) {
            if (type is SZArraySig or ArraySig) suffix = "Array";
            type = type.Next;
        }
        string s = Identifier(type is GenericInstSig g ? BareName(g.GenericType) : type is GenericSig ? "value" : type.TypeName.Split('`')[0]);
        if (s.Length == 0 || Short().IsMatch(s)) s = "obj";
        if (s.Length > 1 && s[0] == 'I' && char.IsUpper(s[1])) s = s[1..];
        s = type.ElementType switch {
            ElementType.Boolean => "flag", ElementType.String => "text", ElementType.Object => "obj",
            >= ElementType.Char and <= ElementType.R8 => "num", _ => char.ToLowerInvariant(s[0]) + s[1..],
        } + suffix;
        return s is "object" or "string" or "event" or "delegate" or "lock" or "params" or "base" or "operator" ? s + "Value" : s;
    }
}
