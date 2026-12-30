<p align="center">
  <img src="docs/images/banner.webp" alt="DotDeobfuscator - Static .NET Assembly Deobfuscation" width="100%">
</p>

# DotDeobfuscator

[![CI](https://github.com/beograd011exe/DotDeobfuscator/actions/workflows/ci.yml/badge.svg)](https://github.com/beograd011exe/DotDeobfuscator/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Static deobfuscator for .NET assemblies protected with Dotfuscator. It writes a cleaned, working copy that decompilers
such as ILSpy and dnSpy can read. The target is only parsed, never executed.

Before:

```csharp
int num = 1;
while (true) {
    switch (num) {
        default: if (b.a(c)) { num = 0; continue; } goto case 2;
        case 0: break;
        case 2: switch (271828182 == 271828182) { /* ... */ }
    }
    d.e(c); num = 2;
}
```

After:

```csharp
if (stream_1.method_1(text_1)) {
    list_1.method_4(text_1);
}
```

## Usage

```
DotDeobfuscator.exe <input.exe|dll> [options]

  -o, --output <file>   where to write the result (default: <input>-deobf.<ext> next to the input)
  -m, --map <Map.xml>   restore original names from the map Dotfuscator wrote at build time
      --no-rename       leave all names as they are; use this for DLLs other programs link against
  -f, --force           overwrite an existing output file
  -h, --help            show this help
```

Renaming a library breaks the programs that link against it. Use `--no-rename` if you want to keep running it.

## What it handles

| Protection | Handling |
|---|---|
| Control flow | Removes opaque predicates (`switch (N == N)`), `if (true)` junk, constants hidden in arithmetic and switch-dispatched state machines |
| Renaming | Infers names from designer code, event wiring, accessors and log messages, restores event and property metadata, and numbers the rest |
| Renaming, with `--map` | Restores original names from the `Map.xml` Dotfuscator produced at build time |
| String encryption | Finds the classic `string(string, int)` decrypter, or the `string(string, int, string)` one of 7.x, inlines the plaintext at each call and removes the decrypter |
| Watermark | Removes `DotfuscatorAttribute` and the notice the evaluation edition adds to the assembly title |
| Injected runtime | Removes the native key derivation and hook detection of 7.x (`PreEmptive.Protection.Runtime`) if nothing uses it |

`<output>.map.txt` lists every renamed symbol: token, old name, new name and the clue used.

Tested on real assemblies protected with Dotfuscator 4.3, 4.10, 4.31, 6.5 and 7.10.

### Limitations

- Inferred names are guesses. Original names are not in the file.
- `--map` and the two-argument string decrypter are only tested on a synthetic sample so far.
  [Reports](https://github.com/beograd011exe/DotDeobfuscator/issues/new/choose) from real files are welcome.
- Not handled: the "V2" string encryption (keys from a native library) and resource encryption of Dotfuscator 7.x, tamper/debug/expiry checks,
  assembly merging, mixed-mode assemblies.
- Virtual members in class hierarchies that reach into other, non-framework assemblies keep their names, because
  renaming them could break overrides that live elsewhere.
- Strong-name and Authenticode signatures do not survive editing.

## Building

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet publish src -c Release -r win-x64 -o dist
```

This produces a single `dist/DotDeobfuscator.exe` that runs without .NET installed.

## Tests

- `tests/run.ps1` runs a synthetic obfuscated program before and after, and compares output.
- `tests/verify <original> <output of --no-rename>` checks every method of any assembly by walking the original and the
  cleaned version in lockstep. Use it on your own files: `dotnet run -c Release --project tests/verify -- a.dll a-deobf.dll`

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Please do not attach protected third-party binaries to issues.

## Credits

- [dnlib](https://github.com/0xd4d/dnlib) reads and writes the assemblies.
- [de4dot](https://github.com/de4dot/de4dot) documented how the classic string decrypter works.
- [Unfuscator](https://github.com/andersforsgren/unfuscator) documented the `Map.xml` format.

## Legal

[MIT](LICENSE). Only use this on software you wrote or are entitled to analyse. Not affiliated with or endorsed by
PreEmptive; Dotfuscator is their trademark.
Licenses of bundled components are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
