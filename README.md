# DotDeobfuscator

Static deobfuscator for .NET Framework / .NET assemblies protected with Dotfuscator. The target is parsed, never executed.

```
DotDeobfuscator.exe protected.exe                      writes protected-deobf.exe
DotDeobfuscator.exe protected.exe -o clean.exe -f
DotDeobfuscator.exe protected.exe --map Map.xml        original names, if you have the build's map
DotDeobfuscator.exe library.dll --no-rename            keeps a library usable by its callers
```

Build the standalone executable (no .NET needed to run it) into `dist`:

```
dotnet publish src -c Release -r win-x64 -o dist
```

Only use it on software you are entitled to analyse.

| Protection | Handling |
|---|---|
| Control flow | Removes opaque predicates (`switch (N == N)`), `if (true)` junk and switch-dispatched state machines |
| String encryption | Finds the classic `string(string, int)` decrypter, inlines plaintext at each call. Only tested on a synthetic sample |
| Renaming | Original names are not in the file. Infers names from designer code, event wiring, accessors and log messages, restores event and property metadata, and numbers the rest. `<output>.map.txt` lists token, old name, new name and the clue used |
| Renaming, with `--map` | Restores original names from the `Map.xml` Dotfuscator produced at build time |
| Watermark | Removes `DotfuscatorAttribute` |

Virtual members in class hierarchies that reach into other, non-framework assemblies keep their names: renaming them
could break overrides that live elsewhere. Code that other assemblies call by name should be processed with `--no-rename`.

Inferred names are guesses, not originals. Not handled: the newer string encryption and resource encryption of
Dotfuscator 7.x, tamper/debug/expiry checks, assembly merging, mixed-mode assemblies.

## Tests

- `tests/run.ps1` runs a synthetic obfuscated program before and after, and compares output.
- `tests/verify <original> <output of --no-rename>` proves each method equivalent by walking both versions in lockstep.
