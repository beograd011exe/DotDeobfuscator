## What and why

<!-- What does this change, and what problem does it solve? Link the issue: Fixes #... -->

## How it was tested

<!-- Dotfuscator version(s) tried, verifier result if control flow changed -->

## Checklist

- [ ] `tests/run.ps1` passes
- [ ] Verifier reports 0 different on a real protected file (only if `ControlFlow.cs` changed)
- [ ] New behaviour has a case in `tests/fixture`
- [ ] README updated if usage or supported protections changed
- [ ] No third-party binaries or decompiled third-party code included
