# Builds the fixture, deobfuscates it, and checks behaviour is unchanged and the obfuscation is gone.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $PSScriptRoot 'out'
function Assert($ok, $what) { if (-not $ok) { throw "FAIL: $what" }; "ok   $what" }

dotnet build "$root/src" -c Release -o "$root/bin" -v q --nologo; Assert ($LASTEXITCODE -eq 0) 'tool builds'
dotnet build "$PSScriptRoot/fixture" -c Release -o $out -v q --nologo; Assert ($LASTEXITCODE -eq 0) 'fixture builds'
$expected = (dotnet "$out/fixture.dll") -join "`n"
foreach ($case in @{ name = 'plain'; extra = @() }, @{ name = 'map'; extra = @("--map=$PSScriptRoot/map.xml") }) {
    $dll = "$out/$($case.name).dll"
    $extra = $case.extra
    $log = (& "$root/bin/DotDeobfuscator.exe" "$out/fixture.dll" $dll @extra) -join "`n"
    Assert ($LASTEXITCODE -eq 0) "$($case.name): tool succeeds"
    Copy-Item "$out/fixture.runtimeconfig.json" "$out/$($case.name).runtimeconfig.json"
    Assert ($log -match '1 decrypted, 1 decrypter') "$($case.name): string decrypted"
    Assert (((dotnet $dll) -join "`n") -ceq $expected) "$($case.name): same program output"
}
$names = Get-Content "$out/map.dll.map.txt" -Raw
foreach ($n in 'Acme.IShape', 'Acme.Circle', 'Describe', 'Label', 'size') { Assert ($names -match "=> $n") "map: restores $n" }
