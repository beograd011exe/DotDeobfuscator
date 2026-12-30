using dnlib.DotNet;
using dnlib.DotNet.Writer;

const string Usage = """
    DotDeobfuscator - static deobfuscator for Dotfuscator-protected .NET assemblies

    usage: DotDeobfuscator <input.exe|dll> [options]

      -o, --output <file>   where to write the result (default: <input>-deobf.<ext> next to the input)
      -m, --map <Map.xml>   restore original names from the map Dotfuscator wrote at build time
          --no-rename       leave all names as they are; use this for DLLs other programs link against
      -f, --force           overwrite an existing output file
      -h, --help            show this help

    The input is only parsed, never run. Exit codes: 0 success, 1 failure, 2 bad arguments.
    """;

string? inputArg = null, outputArg = null, mapFile = null;
bool rename = true, force = false;
for (int i = 0; i < args.Length; i++) {
    var (key, value) = args[i].StartsWith("--") && args[i].IndexOf('=') is > 0 and var eq ? (args[i][..eq], args[i][(eq + 1)..]) : (args[i], null);
    switch (key) {
        case "-h" or "--help": Console.WriteLine(Usage); return 0;
        case "-o" or "--output" or "-m" or "--map":
            value ??= i + 1 < args.Length ? args[++i] : null;
            if (string.IsNullOrEmpty(value)) return Bad($"{key} needs a file");
            if (key is "-o" or "--output") outputArg = value; else mapFile = value;
            break;
        case "--no-rename" when value == null: rename = false; break;
        case "-f" or "--force" when value == null: force = true; break;
        case ['-', ..]: return Bad($"unknown option {args[i]}");
        default:
            if (inputArg != null) return Bad($"unexpected argument {args[i]}");
            inputArg = args[i];
            break;
    }
}
if (inputArg == null) return Bad("no input file");
if (!rename && mapFile != null) return Bad("--map and --no-rename exclude each other");
var input = Path.GetFullPath(inputArg);
var output = Path.GetFullPath(outputArg
    ?? Path.Combine(Path.GetDirectoryName(input)!, Path.GetFileNameWithoutExtension(input) + "-deobf" + Path.GetExtension(input)));
if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase)) return Bad("output must differ from input");
foreach (var file in new[] { input, mapFile })
    if (file != null && !File.Exists(file)) return Bad($"file not found: {file}");
if (File.Exists(output) && !force) return Bad($"{output} exists, use --force to overwrite");

try { return Run(); }
catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or System.Xml.XmlException or ModuleWriterException) {
    Console.Error.WriteLine(e is BadImageFormatException ? $"error: not a readable .NET assembly ({e.Message})" : $"error: {e.Message}");
    return 1;
}

static int Bad(string message) {
    Console.Error.WriteLine($"error: {message}\nTry --help.");
    return 2;
}

int Run() {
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
    if (Leftovers.RestoreTitle(module)) Console.WriteLine("Removed the evaluation notice from the assembly title");

    if (Leftovers.Remove(module) is > 0 and var leftovers) Console.WriteLine($"Removed {leftovers} unused type(s) of the Dotfuscator runtime");

    if (rename) {
        if (module.Kind is ModuleKind.Dll or ModuleKind.NetModule)
            Console.WriteLine("Note: renaming a library breaks programs that link against it; use --no-rename if you want to run it");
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
}
