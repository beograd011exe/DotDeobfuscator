# Contributing

## Reporting a problem

Use the [issue forms](https://github.com/beograd011exe/DotDeobfuscator/issues/new/choose). The most useful report is a
small program of your own, protected with Dotfuscator, together with the unprotected original.

Do not attach or link third-party binaries you have no right to share. The IL of one affected method is usually enough:

```
ilspycmd -il -t Namespace.Type protected.dll
```

## Pull requests

1. Fork, and branch from `master`.
2. Run the tests: `powershell -File tests/run.ps1`
3. If you touched `src/ControlFlow.cs`, also run the verifier on a real protected file. It has to report 0 different:

   ```
   DotDeobfuscator.exe a.dll -o a-deobf.dll --no-rename
   dotnet run -c Release --project tests/verify -- a.dll a-deobf.dll
   ```
4. Add a case to `tests/fixture/fixture.cs` for new behaviour.

Keep changes small and focused, and use [Conventional Commits](https://www.conventionalcommits.org) for messages
(`fix: ...`, `feat: ...`).

## Where things are

| File | Purpose |
|---|---|
| `src/Program.cs` | Command line and overall sequence |
| `src/ControlFlow.cs` | Control flow cleanup by jump threading |
| `src/Strings.cs` | String decryption |
| `src/Leftovers.cs` | Evaluation notice and injected runtime |
| `src/NameHints.cs` | Clues to original names |
| `src/Renamer.cs` | Applies names, restores properties and events |
| `src/DotfuscatorMap.cs` | Reads `Map.xml` |
| `tests/verify` | Lockstep equivalence check |

## Rules that must hold

- Never execute the target.
- Never change behaviour. When unsure whether a transformation is safe, leave the code alone.
