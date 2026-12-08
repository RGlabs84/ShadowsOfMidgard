# run.ps1 [-GameLibs DIR] [-Sneaker DLL] [-ThunderFeet DLL] : offline check of the skill-scaled sneak speed rewrite (Check.cs).
# The Windows port (2026-12-08) of run.sh. No game is launched. Through the RAM gate:
#   powershell -NoProfile -ExecutionPolicy Bypass -File $env:USERPROFILE\valheim-testbed\heavy.ps1 4G som-sneak-check `
#       powershell -NoProfile -ExecutionPolicy Bypass -File tools\sneak-check\run.ps1
# -GameLibs picks the game assemblies: default the Steam client's Managed folder; ..\libs-Tools\1.0\server checks the dedicated
# server's. SNEAKer and ThunderFeet DLLs are optional: a case that needs one that was not given prints NOT ASSESSED.
# Exit 0 PASS, 1 FAIL, 4 NOT ASSESSED, 2 could not run.
param([string]$GameLibs = 'C:\Program Files (x86)\Steam\steamapps\common\Valheim\valheim_Data\Managed', [string]$Sneaker = '', [string]$ThunderFeet = '')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$mod = Join-Path $here '..\..\bin\ShadowsOfMidgard.dll'
$lt = (Resolve-Path (Join-Path $here '..\..\..\libs-Tools')).Path
if (-not (Test-Path $mod)) { Write-Output "sneak-check: NOT ASSESSED - $mod is missing; build the mod first"; exit 2 }
# Mono: the Unity editor's own (this machine has no other). The newest editor of the game's Unity line is taken first.
$mono = @(Get-Command mono -ErrorAction SilentlyContinue | ForEach-Object Source) + @(Get-ChildItem 'C:\Program Files\Unity\Hub\Editor\*\Editor\Data\MonoBleedingEdge\bin\mono.exe' -ErrorAction SilentlyContinue | Sort-Object FullName | ForEach-Object FullName) | Select-Object -First 1
if (-not $mono) { Write-Output 'sneak-check: NOT ASSESSED - no mono.exe (PATH, or a Unity editor under C:\Program Files\Unity\Hub\Editor): the .NET Framework and .NET 8 cannot run this check, see SneakCheck.csproj'; exit 2 }
if (-not (Test-Path "$GameLibs\assembly_valheim.dll")) { Write-Output "sneak-check: NOT ASSESSED - no assembly_valheim.dll in $GameLibs"; exit 2 }
if (-not $Sneaker) {
    $Sneaker = Get-ChildItem "$env:APPDATA\com.kesomannen.gale\valheim\profiles" -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { Join-Path $_.FullName 'BepInEx\plugins\blacks7ar-SNEAKer\SNEAKer.dll' } | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $ThunderFeet) { $tf = Join-Path $here '..\..\..\ThunderFeet\bin\Release\net48\ThunderFeet.dll'; if (Test-Path $tf) { $ThunderFeet = (Resolve-Path $tf).Path } }
Write-Output ("sneak-check: SoM {0}, assembly_valheim {1} ({2})" -f (Get-FileHash $mod -Algorithm MD5).Hash.Substring(0, 8).ToLower(), (Get-FileHash "$GameLibs\assembly_valheim.dll" -Algorithm MD5).Hash.Substring(0, 8).ToLower(), $GameLibs)
& dotnet build (Join-Path $here 'SneakCheck.csproj') -c Release -nologo -v quiet
if ($LASTEXITCODE -ne 0) { Write-Output 'sneak-check: NOT ASSESSED - the check did not build'; exit 2 }
# A work folder with the exe and every assembly the game's method refers to (run.sh does the same in a temp dir).
$work = Join-Path $here 'bin\work'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $work | Out-Null
foreach ($f in '0Harmony.dll', 'BepInEx.dll', 'MonoMod.Utils.dll', 'MonoMod.RuntimeDetour.dll', 'Mono.Cecil.dll', 'Mono.Cecil.Mdb.dll', 'Mono.Cecil.Pdb.dll', 'Mono.Cecil.Rocks.dll') { if (Test-Path "$lt\$f") { Copy-Item "$lt\$f" $work } }
Copy-Item "$GameLibs\*.dll" $work -Force
# As run.sh: the Mono that runs the check brings its own core assemblies.
Remove-Item "$work\mscorlib.dll", "$work\System.dll", "$work\System.Core.dll", "$work\netstandard.dll" -ErrorAction SilentlyContinue
Copy-Item (Join-Path $here 'bin\SneakCheck.exe') $work
Copy-Item $mod "$work\ShadowsOfMidgard.dll"
$s = '-'; $t = '-'
if ($Sneaker -and (Test-Path $Sneaker)) { Copy-Item $Sneaker "$work\SNEAKer.dll"; $s = "$work\SNEAKer.dll" }
if ($ThunderFeet -and (Test-Path $ThunderFeet)) { Copy-Item $ThunderFeet "$work\ThunderFeet.dll"; $t = "$work\ThunderFeet.dll" }
Push-Location $work
# The verdict is read from the VERDICT line, not from the exit code: the Unity editor's mono.exe printed every line and then died
# on its way out with 0xC0000005 (2026-12-08), which would report a finished check as a crash.
try { $out = @(& $mono "$work\SneakCheck.exe" "$work\ShadowsOfMidgard.dll" $s $t 2>&1 | ForEach-Object { "$_".TrimStart([char]0xFEFF, [char]0xEF, [char]0xBB, [char]0xBF) }) } finally { Pop-Location }
$out
$verdict = ($out | Select-String -Pattern '^VERDICT:(PASS|FAIL|NOT ASSESSED)' | Select-Object -Last 1)
if (-not $verdict) { Write-Output 'sneak-check: NOT ASSESSED - the check printed no VERDICT line'; exit 2 }
exit $(switch ($verdict.Matches[0].Groups[1].Value) { 'PASS' { 0 } 'FAIL' { 1 } default { 4 } })
