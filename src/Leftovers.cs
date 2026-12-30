using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

/// <summary>Removes what Dotfuscator 7 adds to an assembly besides obfuscation.</summary>
static partial class Leftovers {
    [GeneratedRegex(@"\s*Obfuscated with Dotfuscator .*Evaluation\. Illegal to use on software for general release\.$")]
    private static partial Regex Notice();

    /// <summary>The evaluation edition appends a notice to the assembly title.</summary>
    public static bool RestoreTitle(ModuleDef module) {
        if (module.Assembly?.CustomAttributes.Find("System.Reflection.AssemblyTitleAttribute") is not { ConstructorArguments.Count: 1 } title) return false;
        string text = title.ConstructorArguments[0].Value?.ToString() ?? "", clean = Notice().Replace(text, "");
        if (clean == text) return false;
        title.ConstructorArguments[0] = new CAArgument(module.CorLibTypes.String, new UTF8String(clean));
        return true;
    }

    /// <summary>
    /// Native key derivation and hook detection are injected even when nothing uses them. Only removed if nothing refers to them.
    /// </summary>
    public static int Remove(ModuleDef module) {
        bool Injected(TypeDef t) => t.Namespace.StartsWith("PreEmptive.Protection.Runtime");
        var injected = module.Types.Where(Injected).ToList();
        if (injected.Count == 0) return 0;

        // Full names of generic instances and signatures contain those of the types they are made of.
        var names = injected.SelectMany(t => t.GetTypes().Prepend(t)).Select(t => t.FullName).ToList();
        bool Mentions(string? s) => s != null && names.Any(s.Contains);
        bool Marked(IHasCustomAttribute x) => x.CustomAttributes.Any(a => Mentions(a.TypeFullName)
            || a.ConstructorArguments.Any(c => Mentions(c.Value?.ToString())) || a.NamedArguments.Any(c => Mentions(c.Value?.ToString())));
        bool Uses(MethodDef m) => Mentions(m.FullName) || Marked(m) || m.Overrides.Any(o => Mentions(o.MethodDeclaration.FullName))
            || m.HasBody && (m.Body.Variables.Any(v => Mentions(v.Type.FullName))
                || m.Body.ExceptionHandlers.Any(h => Mentions(h.CatchType?.FullName))
                || m.Body.Instructions.Any(i => Mentions(i.Operand switch { string s => s, IFullName f => f.FullName, MethodSig s => s.ToString(), _ => null })));
        bool Needs(TypeDef t) => Mentions(t.BaseType?.FullName) || Marked(t) || t.Interfaces.Any(i => Mentions(i.Interface.FullName))
            || t.GenericParameters.Any(g => g.GenericParamConstraints.Any(c => Mentions(c.Constraint.FullName)))
            || t.Fields.Any(f => Mentions(f.FieldType.FullName) || Marked(f)) || t.Methods.Any(Uses);
        if (Marked(module) || module.Assembly is { } a && Marked(a)
            || module.Types.Except(injected).SelectMany(t => t.GetTypes().Prepend(t)).Any(Needs)) return 0;
        foreach (var t in injected) module.Types.Remove(t);
        return injected.Count;
    }
}
