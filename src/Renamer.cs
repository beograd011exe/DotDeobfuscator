using System.Text.RegularExpressions;
using dnlib.DotNet;

/// <summary>
/// Original names are gone from the file, so unless a Map.xml supplies them this replaces a/b/c, which Dotfuscator reuses across as many
/// overloads as it can, with unique names, using clues left in the code where there are any (see NameHints).
/// </summary>
static partial class Renamer {
    /// <summary>The evaluation edition of Dotfuscator 7 puts eval_ in front of its names.</summary>
    [GeneratedRegex("^(eval_)?[a-z][a-z0-9]{0,2}$")] private static partial Regex Short();

    public static List<string> Rename(ModuleDef module, DotfuscatorMap? original) {
        var types = module.GetTypes().Where(t => !t.IsGlobalModuleType).ToList();
        var methods = types.SelectMany(t => t.Methods).ToList();
        var pinned = ExternalHierarchies(types);
        var plan = new Dictionary<IMemberDef, (string Name, string Why)>();
        var members = types.ToDictionary(t => t, t => t.Fields.Select(f => f.Name.String).Concat(t.Methods.Select(m => m.Name.String))
            .Concat(t.Properties.Select(p => p.Name.String)).Concat(t.Events.Select(e => e.Name.String)).ToHashSet());
        var shortNames = types.ToDictionary(t => t, t => members[t].Count(n => Short().IsMatch(n)));
        string NameOf(IMemberDef d) => plan.TryGetValue(d, out var p) ? p.Name.Split('`')[0] : BareName((IFullName)d);

        // Exact unless taken, then numbered. Generic stems are always numbered.
        string Unique(TypeDef t, string stem, bool numbered) {
            if (!numbered && members[t].Add(stem)) return stem;
            for (int n = numbered ? 1 : 2; ; n++) if (members[t].Add($"{stem}_{n}")) return $"{stem}_{n}";
        }
        void Set(IMemberDef d, string stem, string why, bool numbered = false) {
            if (!plan.ContainsKey(d)) plan[d] = (Unique(d.DeclaringType, stem, numbered), why);
        }

        RenameTypes();
        if (original != null)
            foreach (var (d, name) in original.Members)
                if (d is not MethodDef { IsVirtual: true } || !pinned.Contains(d.DeclaringType)) plan[d] = (name, "map");

        // C# methods are not named like this, but fields can be ("id"). Dotfuscator counts a..z, a0..zz, so a field
        // name far beyond the number of members was never handed out by it.
        bool Obfuscated(IMemberDef d) => !plan.ContainsKey(d) && Short().IsMatch(d.Name)
            && (d is MethodDef || d.Name.StartsWith("eval_") || Ordinal(d.Name) <= 26 + 2 * shortNames[d.DeclaringType]);
        bool Free(MethodDef m) => Obfuscated(m) && !m.IsVirtual && !m.IsRuntimeSpecialName && !m.IsPinvokeImpl;

        if (original == null) {
            if (module.EntryPoint is { } main && Free(main)) Set(main, "Main", "entry point");
            foreach (var (f, name) in NameHints.DesignerNames(methods)) {
                if (f.Name == name) plan[f] = (name, "unchanged");
                else if (Obfuscated(f)) Set(f, name, "designer");
            }
            foreach (var t in types) {
                NameAccessors(t);
                RestoreEvents(t);
                RestoreProperties(t);
                var containers = t.Fields.Where(f => f.FieldType.FullName == "System.ComponentModel.IContainer").ToList();
                if (containers.Count == 1 && Obfuscated(containers[0]) && NameHints.InitializeComponent(t) != null) Set(containers[0], "components", "designer");
            }
        }
        foreach (var f in types.SelectMany(t => t.Fields).Where(Obfuscated))
            Set(f, f.DeclaringType.IsEnum ? "Value" : Camel(f.FieldType), "type", true);
        if (original == null) {
            var typeNames = types.Select(t => NameOf(t)).ToHashSet();
            foreach (var t in types) {
                if (NameHints.InitializeComponent(t) is { } init && Free(init)) Set(init, "InitializeComponent", "designer");
                foreach (var (m, name) in NameHints.LoggedNames(t, typeNames)) if (Free(m)) Set(m, name, "log message");
            }
            foreach (var (m, uses) in NameHints.EventWiring(methods)) {
                if (!Free(m)) continue;
                var events = uses.Select(u => EventName(u.Add)).Distinct().ToList();
                if (events.Count != 1 || events[0] is not { } e) continue;
                Set(m, uses.Count == 1 && uses.First().Source is { } source ? $"{NameOf(source)}_{e}" : "Handle" + e, "event wiring");
            }
        }
        foreach (var m in methods.Where(Obfuscated)) {
            // Overrides and implementations must keep matching: same old name, same new name.
            if (Free(m)) Set(m, "method", "-", true);
            else if (m.IsVirtual && !pinned.Contains(m.DeclaringType)) plan[m] = ("vmethod_" + m.Name, "-");
        }
        foreach (var m in methods) NameParameters(m);

        // References through generic instances carry their own copy of the name.
        var refs = new List<(MemberRef Ref, IMemberDef Def)>();
        void Link(object? o) {
            if (o is MethodSpec s) o = s.Method;
            if (o is MemberRef r && r.DeclaringType?.ScopeType is TypeDef)
                if ((IMemberDef?)(r.IsFieldRef ? r.ResolveField() : r.ResolveMethod()) is { } def) refs.Add((r, def));
        }
        foreach (var m in methods) {
            foreach (var o in m.Overrides) { Link(o.MethodBody); Link(o.MethodDeclaration); }
            if (m.HasBody) foreach (var i in m.Body.Instructions) Link(i.Operand);
        }

        var map = plan.Where(p => p.Value.Why != "unchanged")
            .Select(p => $"{((IMDTokenProvider)p.Key).MDToken.Raw:X8} {((IFullName)p.Key).FullName} => {p.Value.Name} [{p.Value.Why}]").ToList();
        var resources = types.ToLookup(t => t.ReflectionFullName + ".resources");
        var ownedResources = module.Resources.Select(r => (r, Type: resources[r.Name].FirstOrDefault())).Where(x => x.Type != null).ToList();
        foreach (var (def, (name, _)) in plan) {
            if (def is TypeDef type && original?.Types.ContainsKey(type) == true) {
                string own = name[(name.LastIndexOf('/') + 1)..];
                int dot = type.IsNested ? -1 : own.LastIndexOf('.');
                type.Namespace = dot < 0 ? "" : own[..dot];
                type.Name = own[(dot + 1)..];
            }
            else ((IFullName)def).Name = name;
        }
        foreach (var (r, def) in refs) r.Name = def.Name;
        foreach (var (r, owner) in ownedResources) r.Name = owner!.ReflectionFullName + ".resources";
        return map;

        void RenameTypes() {
            var taken = types.Select(t => BareName(t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var counters = new Dictionary<string, int>();
            var logged = original == null ? NameHints.LoggedTypeNames(types) : [];
            foreach (var t in types) {
                if (original?.Types.GetValueOrDefault(t) is { } typeName) {
                    if (typeName != t.FullName) plan[t] = (typeName, "map");
                    continue;
                }
                if (!Short().IsMatch(BareName(t)) || t.Namespace.Length > 0) continue;
                int tick = t.Name.String.IndexOf('`');
                string arity = tick < 0 ? "" : t.Name.String[tick..];
                if (logged.GetValueOrDefault(t) is { } said && taken.Add(said)) { plan[t] = (said + arity, "log message"); continue; }
                if (original == null && t == module.EntryPoint?.DeclaringType && taken.Add("Program")) { plan[t] = ("Program" + arity, "entry point"); continue; }
                string kind = t.IsInterface ? "Interface" : t.IsEnum ? "Enum" : t.IsDelegate ? "Delegate" : t.IsValueType ? "Struct"
                    : t.BaseType is { } b && b.FullName != "System.Object" && !Short().IsMatch(BareName(b)) ? Identifier(BareName(b))
                    : t.IsNested && NameHints.Generated(t) ? "Closure" : "Class";
                string name;
                do name = $"{kind}_{counters[kind] = counters.GetValueOrDefault(kind) + 1}"; while (!taken.Add(name));
                plan[t] = (name + arity, "-");
            }
        }

        // Where property and event metadata survived, it still names the accessors.
        void NameAccessors(TypeDef t) {
            foreach (var p in t.Properties) {
                foreach (var get in p.GetMethods.Where(Free)) Set(get, "get_" + p.Name, "property");
                foreach (var set in p.SetMethods.Where(Free)) Set(set, "set_" + p.Name, "property");
            }
            foreach (var e in t.Events) {
                if (e.AddMethod is { } add && Free(add)) Set(add, "add_" + e.Name, "event");
                if (e.RemoveMethod is { } remove && Free(remove)) Set(remove, "remove_" + e.Name, "event");
            }
        }

        // Dotfuscator drops property and event metadata, leaving bare accessor methods. Put it back.
        void RestoreEvents(TypeDef t) {
            foreach (var g in t.Methods.Where(Free).Select(m => (m, Hint: NameHints.EventAccessor(m))).Where(x => x.Hint != null)
                         .GroupBy(x => x.Hint!.Value.Field).ToList()) {
                var add = g.Where(x => x.Hint!.Value.Add).Select(x => x.m).ToList();
                var remove = g.Where(x => !x.Hint!.Value.Add).Select(x => x.m).ToList();
                if (add.Count != 1 || remove.Count != 1 || g.Key.FieldType.ToTypeDefOrRef() is not { } handler) continue;
                bool known = !Obfuscated(g.Key);
                string name = known ? NameOf(g.Key) : Unique(t, "Event", true);
                if (known && t.Events.Any(e => e.Name == name)) continue;
                if (!known) plan[g.Key] = (name, "event"); // same name as its event, as the compiler does it
                Set(add[0], "add_" + name, "event");
                Set(remove[0], "remove_" + name, "event");
                add[0].IsSpecialName = remove[0].IsSpecialName = true;
                t.Events.Add(new EventDefUser(name, handler) { AddMethod = add[0], RemoveMethod = remove[0] });
            }
        }

        void RestoreProperties(TypeDef t) {
            // Fields behind properties that kept their names.
            foreach (var p in t.Properties)
                if (p.GetMethod is { } get && !Short().IsMatch(p.Name) && NameHints.TrivialAccess(get, false) is { } f && Obfuscated(f))
                    Set(f, NameHints.Generated(f) ? $"<{p.Name}>k__BackingField" : LowerFirst(p.Name), "property");
            var getters = Accessors(false);
            var setters = Accessors(true);
            foreach (var field in getters.Keys) {
                var get = getters[field];
                var set = setters.GetValueOrDefault(field);
                bool known = !Obfuscated(field) && !NameOf(field).StartsWith('<');
                string name = Unique(t, UpperFirst(known ? NameOf(field).TrimStart('_') : Camel(field.FieldType)), !known);
                if (!known) Set(field, NameHints.Generated(field) ? $"<{name}>k__BackingField" : LowerFirst(name), "property");
                Set(get, "get_" + name, "property");
                var property = new PropertyDefUser(name, get.IsStatic ? PropertySig.CreateStatic(field.FieldType) : PropertySig.CreateInstance(field.FieldType)) { GetMethod = get };
                get.IsSpecialName = true;
                if (set != null) {
                    Set(set, "set_" + name, "property");
                    set.IsSpecialName = true;
                    property.SetMethod = set;
                }
                t.Properties.Add(property);
            }

            Dictionary<FieldDef, MethodDef> Accessors(bool setter) => t.Methods.Where(Free)
                .Select(m => (m, Field: NameHints.TrivialAccess(m, setter))).Where(x => x.Field != null)
                .GroupBy(x => x.Field!).ToDictionary(g => g.Key, g => g.First().m);
        }

        string? EventName(IMethod add) {
            string name = add.ResolveMethodDef() is { } d ? NameOf(d) : add.Name;
            return name.StartsWith("add_") ? name["add_".Length..] : null;
        }
    }

    static int Ordinal(string s) => s.Skip(1).Aggregate(s[0] - 'a', (v, c) => (v + 1) * 36 + (char.IsDigit(c) ? c - '0' : c - 'a' + 10));

    static string UpperFirst(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    static string LowerFirst(string s) => s == "Default" ? "defaultInstance" : char.ToLowerInvariant(s[0]) + s[1..]; // as in Settings.Default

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
            >= ElementType.Char and <= ElementType.R8 => "num", _ => LowerFirst(s),
        } + suffix;
        return s is "object" or "string" or "event" or "delegate" or "lock" or "params" or "base" or "operator" ? s + "Value" : s;
    }
}
