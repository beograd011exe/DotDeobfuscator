using dnlib.DotNet;
using dnlib.DotNet.Writer;

var mapFile = args.FirstOrDefault(a => a.StartsWith("--map="))?["--map=".Length..];
var paths = args.Where(a => !a.StartsWith("--")).ToArray();
var flags = args.Where(a => a.StartsWith("--") && !a.StartsWith("--map=")).ToHashSet();
if (paths.Length is < 1 or > 2 || flags.Except(["--no-rename"]).Any() || (mapFile != null && flags.Count > 0)) {
    Console.Error.WriteLine("usage: DotDeobfuscator <input.exe|dll> [output] [--no-rename | --map=<Dotfuscator Map.xml>]");
    return 2;
}
var input = Path.GetFullPath(paths[0]);
var output = Path.GetFullPath(paths.Length > 1 ? paths[1]
    : Path.Combine(Path.GetDirectoryName(input)!, Path.GetFileNameWithoutExtension(input) + "-deobf" + Path.GetExtension(input)));
if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase)) {
    Console.Error.WriteLine("output must differ from input");
    return 2;
}

// The target is only ever parsed, never loaded or executed.
using var module = ModuleDefMD.Load(File.ReadAllBytes(input), ModuleDef.CreateModuleContext());
if (!module.IsILOnly) {
    Console.Error.WriteLine("mixed-mode assemblies are not supported");
    return 1;
}

var marker = module.CustomAttributes.Concat(module.Assembly?.CustomAttributes ?? Enumerable.Empty<CustomAttribute>())
    .FirstOrDefault(a => a.TypeFullName == "DotfuscatorAttribute");
Console.WriteLine($"Dotfuscator marker: {marker?.ConstructorArguments.FirstOrDefault().Value ?? "not found (continuing anyway)"}");

var bodies = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToList();
int before = bodies.Sum(m => m.Body.Instructions.Count), failed = 0;
void CleanAll() {
    foreach (var m in bodies) {
        try { ControlFlow.Clean(m.Body); }
        catch (Exception e) { failed++; Console.Error.WriteLine($"control flow failed: {m.FullName}: {e.Message}"); }
    }
}
CleanAll();
var (decrypters, decrypted) = Strings.Decrypt(module, bodies);
if (decrypted > 0) CleanAll(); // drops the now unused key locals
Console.WriteLine($"Control flow: {before} -> {bodies.Sum(m => m.Body.Instructions.Count)} instructions in {bodies.Count} methods, {failed} failed");
Console.WriteLine($"Strings: {decrypted} decrypted, {decrypters} decrypter method(s)");

if (marker != null) {
    module.CustomAttributes.Remove(marker);
    module.Assembly?.CustomAttributes.Remove(marker);
    if (module.Find("DotfuscatorAttribute", false) is { } type) module.Types.Remove(type);
}

if (!flags.Contains("--no-rename")) {
    var map = Renamer.Rename(module, mapFile == null ? null : new DotfuscatorMap(mapFile, module));
    File.WriteAllLines(output + ".map.txt", map);
    Console.WriteLine($"Renamed: {map.Count} symbols, map in {output}.map.txt");
}

var options = new ModuleWriterOptions(module);
if (module.IsStrongNameSigned) {
    module.IsStrongNameSigned = false; // the old signature cannot survive editing
    Console.WriteLine("Note: strong-name signature is no longer valid");
}
module.Write(output, options);
Console.WriteLine($"Wrote {output}");
return failed == 0 ? 0 : 1;
