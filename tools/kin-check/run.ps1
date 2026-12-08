# run.ps1 : offline check of the 2.1.1 call-for-help rule (Check.cs) against the BUILT bin\ShadowsOfMidgard.dll and the
# spawn export in libs-Tools. No game is launched. Run it through the RAM gate:
#   powershell -NoProfile -ExecutionPolicy Bypass -File $env:USERPROFILE\valheim-testbed\heavy.ps1 4G som-kin-check `
#       powershell -NoProfile -ExecutionPolicy Bypass -File tools\kin-check\run.ps1
# Exit 0 PASS, 1 FAIL, 2 could not run (no DLL, no spawn export, or the check did not build).
param([string]$SpawnData = '')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$mod = Join-Path $here '..\..\bin\ShadowsOfMidgard.dll'
$lt = Join-Path $here '..\..\..\libs-Tools'
if (-not $SpawnData) {
    $SpawnData = Get-ChildItem (Join-Path $lt '1.0\ASSET-DATA') -Directory -Filter 'spawns-*' | Sort-Object Name | Select-Object -Last 1 |
        ForEach-Object { Get-ChildItem $_.FullName -Filter 'spawn_data_*.json' | Select-Object -First 1 -ExpandProperty FullName }
}
if (-not (Test-Path $mod)) { Write-Output "kin-check: NOT ASSESSED - $mod is missing; build the mod first"; exit 2 }
if (-not $SpawnData -or -not (Test-Path $SpawnData)) { Write-Output 'kin-check: NOT ASSESSED - no spawn_data_*.json under libs-Tools\1.0\ASSET-DATA\spawns-*'; exit 2 }
Write-Output ("kin-check: SoM {0}, spawn data {1}" -f (Get-FileHash $mod -Algorithm MD5).Hash.Substring(0, 8).ToLower(), (Split-Path $SpawnData -Leaf))
& dotnet build (Join-Path $here 'KinCheck.csproj') -c Release -nologo -v quiet
if ($LASTEXITCODE -ne 0) { Write-Output 'kin-check: NOT ASSESSED - the check did not build'; exit 2 }
& (Join-Path $here 'bin\KinCheck.exe') $SpawnData
exit $LASTEXITCODE
