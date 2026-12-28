# Builds the fixture, deobfuscates it, and checks behaviour is unchanged and the obfuscation is gone.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $PSScriptRoot 'out'
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }

dotnet build "$root/src" -c Release -o "$root/bin" -v q --nologo; Assert ($LASTEXITCODE -eq 0) 'tool builds'
dotnet build "$PSScriptRoot/fixture" -c Release -o $out -v q --nologo; Assert ($LASTEXITCODE -eq 0) 'fixture builds'
$expected = (dotnet "$out/fixture.dll") -join "`n"
foreach ($case in @{ name = 'plain'; extra = @() }, @{ name = 'map'; extra = @('--map', "$PSScriptRoot/map.xml") }) {
    $dll = "$out/$($case.name).dll"
    $extra = $case.extra
    $log = (& "$root/bin/DotDeobfuscator.exe" "$out/fixture.dll" -o $dll --force @extra) -join "`n"
    Assert ($LASTEXITCODE -eq 0) "$($case.name): tool succeeds"
    Copy-Item "$out/fixture.runtimeconfig.json" "$out/$($case.name).runtimeconfig.json"
    Assert ($log -match '1 decrypted, 1 decrypter') "$($case.name): string decrypted"
    Assert (((dotnet $dll) -join "`n") -ceq $expected) "$($case.name): same program output"
}
& "$root/bin/DotDeobfuscator.exe" "$out/fixture.dll" -o "$out/same-names.dll" --force --no-rename | Out-Null
dotnet build "$PSScriptRoot/verify" -c Release -o "$out/verify" -v q --nologo; Assert ($LASTEXITCODE -eq 0) 'verifier builds'
# Decryption changes strings on purpose, so exactly the one method that prints the encrypted string may differ.
$verdict = (& "$out/verify/verify.exe" "$out/fixture.dll" "$out/same-names.dll") -join "`n"
Assert ($verdict -match ' 1 different, 0 undecided' -and $verdict -match 'Program #0 Main') 'verifier: only the decrypted call differs'
# Dotfuscator 4.31 passes every constant through "stloc v; ldloca v; ldind.i4". It must clean up to the same code.
& "$out/verify/verify.exe" --wrap "$out/fixture.dll" "$out/wrapped.dll"; Assert ($LASTEXITCODE -eq 0) 'wrapped: fixture written'
$counts = foreach ($name in 'fixture', 'wrapped') {
    $log = (& "$root/bin/DotDeobfuscator.exe" "$out/$name.dll" -o "$out/$name-clean.dll" --force --no-rename) -join "`n"
    if ($log -match '-> (\d+) instructions') { $Matches[1] }
}
Assert ($counts.Count -eq 2 -and $counts[0] -eq $counts[1]) "wrapped: nothing left of the wrapping ($($counts -join ' vs ') instructions)"
foreach ($name in 'wrapped', 'wrapped-clean') {
    Copy-Item "$out/fixture.runtimeconfig.json" "$out/$name.runtimeconfig.json"
    Assert (((dotnet "$out/$name.dll") -join "`n") -ceq $expected) "${name}: same program output"
}
$verdict = (& "$out/verify/verify.exe" "$out/wrapped.dll" "$out/wrapped-clean.dll") -join "`n"
Assert ($verdict -match ' 1 different, 0 undecided' -and $verdict -match 'Program #0 Main') 'wrapped: only the decrypted call differs'
$names = Get-Content "$out/map.dll.map.txt" -Raw
foreach ($n in 'Acme.IShape', 'Acme.Circle', 'Describe', 'Label', 'size') { Assert ($names -match "=> $n") "map: restores $n" }
$names = Get-Content "$out/plain.dll.map.txt" -Raw
foreach ($n in 'btnOk \[designer', 'btnOk_Click \[event wiring|LoadData \[log', 'get_Num_1 \[property', 'set_Num_1 \[property', 'add_Event_1 \[event', 'remove_Event_1 \[event') {
    Assert ($names -match "=> ($n)") "plain: infers $n"
}
Assert ($names -notmatch 'f::id ') 'plain: leaves a real short field name alone'
$exe = "$root/bin/DotDeobfuscator.exe"
$ErrorActionPreference = 'Continue'
foreach ($bad in @(), @('nope.dll'), @('--what'), @("$out/fixture.dll", '-o'), @("$out/fixture.dll", '-o', "$out/plain.dll")) {
    & $exe @bad 2>$null; Assert ($LASTEXITCODE -eq 2) "rejects arguments: $bad"
}
& $exe "$PSScriptRoot/map.xml" -o "$out/x.dll" 2>$null; Assert ($LASTEXITCODE -eq 1) 'reports a non-assembly without crashing'
exit 0 # not the exit code of the last command, which was meant to fail
