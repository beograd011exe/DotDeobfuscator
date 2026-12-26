using System.Text.RegularExpressions;
using System.Xml.Linq;
using dnlib.DotNet;

/// <summary>
/// Original names from the Map.xml Dotfuscator writes at build time:
/// type { name, newname?, methodlist/method { signature, name, newname? }, fieldlist/field { signature, name, newname? } }.
/// Members sharing a new name are told apart by signature, which the map states in original type names.
/// </summary>
sealed class DotfuscatorMap {
    public readonly Dictionary<TypeDef, string> Types = [];
    public readonly Dictionary<IMemberDef, string> Members = [];

    public DotfuscatorMap(string path, ModuleDef module) {
        var byName = module.GetTypes().ToDictionary(t => t.FullName);
        var entries = new List<(TypeDef Type, XElement Xml)>();
        foreach (var x in XDocument.Load(path).Descendants("type")) {
            if (Text(x, "name") is not { } name) continue;
            string now = Slashes(Text(x, "newname") ?? name);
            if (!byName.TryGetValue(now, out var type)) continue;
            Types[type] = Slashes(name);
            entries.Add((type, x));
        }
        int ambiguous = 0;
        foreach (var (type, xml) in entries) {
            foreach (var x in xml.Descendants("method"))
                Match(x, type.Methods.Where(m => !m.IsRuntimeSpecialName), m =>
                    Key(m.MethodSig.RetType) + "(" + string.Join(",", m.MethodSig.Params.Select(Key)) + ")");
            foreach (var x in xml.Descendants("field"))
                Match(x, type.Fields, f => Key(f.FieldType));
        }
        if (ambiguous > 0) Console.Error.WriteLine($"warning: {ambiguous} map entries matched several members and were skipped");
        Console.WriteLine($"Map: {Types.Count} types, {Members.Count} members matched");

        void Match<T>(XElement x, IEnumerable<T> candidates, Func<T, string> key) where T : IMemberDef {
            if (Text(x, "name") is not { } name || Text(x, "newname") is not { } now || Text(x, "signature") is not { } signature) return;
            var hits = candidates.Where(c => c.Name == now).ToList();
            if (hits.Count > 1) hits = hits.Where(c => key(c) == Key(signature)).ToList();
            if (hits.Count == 1) Members[hits[0]] = name;
            else if (hits.Count > 1) ambiguous++;
        }
    }

    static string? Text(XElement x, string child) => x.Element(child)?.Value.Trim() is { Length: > 0 } s ? s : null;
    static string Slashes(string s) => s.Replace('+', '/');

    string Key(TypeSig t) => t switch {
        SZArraySig => Key(t.Next) + "[]",
        ByRefSig => Key(t.Next) + "&",
        PtrSig => Key(t.Next) + "*",
        ModifierSig or PinnedSig => Key(t.Next),
        GenericInstSig g => Key(g.GenericType),
        TypeDefOrRefSig { TypeDefOrRef: TypeDef d } when Types.TryGetValue(d, out var name) => Key(name),
        _ => Key(t.FullName),
    };

    /// <summary>Reduces a type or signature to simple lower-case type names without generic arguments.</summary>
    static string Key(string s) {
        s = Regex.Replace(s, @"\b(class|valuetype|instance)\s+", "");
        while (Regex.Replace(s, "<[^<>]*>", "") is var shorter && shorter != s) s = shorter;
        s = Regex.Replace(s, @"`\d+|\s", "");
        s = Regex.Replace(s, @"[\w.$]*[./+](?=\w)", "").ToLowerInvariant();
        return Regex.Replace(s, @"\w+", m => m.Value switch {
            "bool" => "boolean", "float32" or "float" => "single", "float64" => "double", "unsignedint8" or "uint8" => "byte",
            "int" => "int32", "long" => "int64", "short" => "int16", "int8" => "sbyte", _ => m.Value,
        });
    }
}
