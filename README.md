# DotDeobfuscator

Static deobfuscator for .NET Framework / .NET assemblies protected with Dotfuscator. The target is parsed, never executed.

```
dotnet build src -c Release -o bin
bin\DotDeobfuscator.exe <input.exe|dll> [output] [--no-rename | --map=<Map.xml>]
```

Only use it on software you are entitled to analyse.

| Protection | Handling |
|---|---|
| Control flow | Removes opaque predicates (`switch (N == N)`), `if (true)` junk and switch-dispatched state machines |
| String encryption | Finds the `string(string, int)` decrypter, inlines plaintext at each call |
| Renaming | Original names are not in the file. Gives every obfuscated symbol a unique, typed name and writes `<output>.map.txt` (token, old, new) |
| Renaming, with `--map` | Restores original names from the `Map.xml` Dotfuscator produced at build time |
| Watermark | Removes `DotfuscatorAttribute` |

Virtual members in class hierarchies that reach into other, non-framework assemblies keep their names: renaming them
could break overrides that live elsewhere. Code that other assemblies call by name should be processed with `--no-rename`.

Not handled: tamper/debug/expiry checks, assembly merging, mixed-mode assemblies.

## Tests

- `tests/run.ps1` runs a synthetic obfuscated program before and after, and compares output.
- `tests/verify <original> <output of --no-rename>` proves each method equivalent by walking both versions in lockstep.
