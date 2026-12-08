# server-smoke.ps1 [-Wait SEC] [-Sneaker <SNEAKer.dll>] : headless dedicated-server smoke for Shadows of Midgard on WINDOWS.
# The Windows port (2026-12-08) of tools/server-smoke.sh, adapted from AwayFromHome's tools/server-smoke.ps1.
#
# ALWAYS through the machine's gate:
#   powershell -NoProfile -ExecutionPolicy Bypass -File $env:USERPROFILE\valheim-testbed\heavy.ps1 6G som-server <this file>
#
# Boots a private copy of the dedicated server (%USERPROFILE%\valheim-testbed\autotest-som\server-game) with BepInEx 5.4.2360 +
# Shadows of Midgard (bin\) and, when a SNEAKer.dll is given or found in a Gale profile, SNEAKer (it rewrites the same walking
# method). A fresh world; waits for it, lets zones settle 30 s, and stops it (a hidden Windows server cannot be sent Ctrl+C: it is
# killed; the shutdown save is not checked). The registry (HKCU\Software\IronGate) is exported before and put back after.
# Exit 0 PASS, 1 FAIL, 4 NOT ASSESSED, 2/3 could not run.
param([int]$Wait = 300, [string]$Sneaker = '')
$ErrorActionPreference = 'Stop'
$Mod = (Resolve-Path "$PSScriptRoot\..").Path
$LT = (Resolve-Path "$Mod\..\libs-Tools").Path
$Steam = 'C:\Program Files (x86)\Steam\steamapps\common\Valheim dedicated server'
$Base = "$env:USERPROFILE\valheim-testbed\autotest-som"
$Game = "$Base\server-game"
$Pack = "$Base\pack\BepInExPack_Valheim"
$Dll = "$Mod\bin\ShadowsOfMidgard.dll"
$Out = "$Base\server-" + (Get-Date -Format 'yyyyMMdd-HHmmss')

foreach ($f in @($Dll, "$LT\denikson-BepInExPack_Valheim-5.4.2360.zip", "$Steam\valheim_server.exe")) { if (-not (Test-Path $f)) { Write-Output "smoke: missing $f"; exit 2 } }
$v = [Reflection.AssemblyName]::GetAssemblyName($Dll).Version
$Version = "$($v.Major).$($v.Minor).$($v.Build)"
$newer = @(Get-ChildItem $Mod -Include *.cs -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj|tools|_legacy|HexiumDistrib)\\' -and $_.LastWriteTime -gt (Get-Item $Dll).LastWriteTime })
if ($newer.Count) { Write-Output "smoke: $($newer[0].Name) is newer than the DLL - rebuild first"; exit 2 }
if (@(Get-Process valheim_server -ErrorAction SilentlyContinue).Count -gt 0) { Write-Output 'smoke: a valheim_server is already running: not starting'; exit 3 }
if (-not $Sneaker) {
  $Sneaker = Get-ChildItem "$env:APPDATA\com.kesomannen.gale\valheim\profiles" -Directory -ErrorAction SilentlyContinue |
    ForEach-Object { Join-Path $_.FullName 'BepInEx\plugins\blacks7ar-SNEAKer\SNEAKer.dll' } | Where-Object { Test-Path $_ } | Select-Object -First 1
}
$withSneaker = [bool]$Sneaker -and (Test-Path $Sneaker)

New-Item -ItemType Directory -Force $Out, "$Out\saves" | Out-Null
robocopy $Steam $Game /MIR /XD BepInEx /XF winhttp.dll doorstop_config.ini /R:2 /W:5 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { Write-Output "smoke: copying the server failed (robocopy $LASTEXITCODE)"; exit 2 }
if (-not (Test-Path $Pack)) { Expand-Archive "$LT\denikson-BepInExPack_Valheim-5.4.2360.zip" (Split-Path $Pack) -Force }
Copy-Item "$Pack\winhttp.dll", "$Pack\doorstop_config.ini" $Game -Force

$Prof = "$Out\profile"
foreach ($d in 'BepInEx\plugins\Wubarrk-ShadowsOfMidgard', 'BepInEx\patchers', 'BepInEx\config') { New-Item -ItemType Directory -Force "$Prof\$d" | Out-Null }
Copy-Item "$Pack\BepInEx\core" "$Prof\BepInEx\" -Recurse
Copy-Item "$Pack\BepInEx\config\BepInEx.cfg" "$Prof\BepInEx\config\"
Copy-Item $Dll "$Prof\BepInEx\plugins\Wubarrk-ShadowsOfMidgard\"
if (Test-Path "$Mod\bin\ShadowsOfMidgard.pdb") { Copy-Item "$Mod\bin\ShadowsOfMidgard.pdb" "$Prof\BepInEx\plugins\Wubarrk-ShadowsOfMidgard\" }
if ($withSneaker) { New-Item -ItemType Directory -Force "$Prof\BepInEx\plugins\blacks7ar-SNEAKer" | Out-Null; Copy-Item $Sneaker "$Prof\BepInEx\plugins\blacks7ar-SNEAKer\" }
# The upgrade a server owner makes: a config file from the version before. tools\fixtures\config-2.1.0-shaped.cfg is 2.1.1's own
# file with the two 2.1.1 keys taken out and SearchDuration set to 7 (not a file 2.1.0 wrote: no 2.1.0 server ran on this machine).
# The owner's value must be kept and the new keys must appear at their defaults.
$Fixture = "$Mod\tools\fixtures\config-2.1.0-shaped.cfg"
$seeded = Test-Path $Fixture
if ($seeded) { Copy-Item $Fixture "$Prof\BepInEx\config\wubarrk.shadowsofmidgard.cfg" }

$RegKey = 'HKCU\Software\IronGate'
cmd /c "reg export `"$RegKey`" `"$Out\registry-before.reg`" /y >nul 2>&1"
$used = @(Get-NetUDPEndpoint -ErrorAction SilentlyContinue | ForEach-Object LocalPort)
$Port = @(2546, 2548, 2550, 2552) | Where-Object { $used -notcontains $_ -and $used -notcontains ($_ + 1) } | Select-Object -First 1
if (-not $Port) { Write-Output 'smoke: ports 2546-2553 are all in use'; exit 3 }
"date $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss'); ShadowsOfMidgard $Version sha256 $((Get-FileHash $Dll).Hash.ToLower()); port $Port; SNEAKer $(if ($withSneaker) { 'yes' } else { 'no (none found)' })" | Tee-Object "$Out\run-info.txt"

$env:SteamAppId = '892970'
$p = Start-Process -FilePath "$Game\valheim_server.exe" -WorkingDirectory $Game -PassThru -WindowStyle Hidden -ArgumentList @(
  '--doorstop-enabled', 'true', '--doorstop-target-assembly', "`"$Prof\BepInEx\core\BepInEx.Preloader.dll`"",
  '-nographics', '-batchmode', '-name', 'SoMSmoke', '-port', "$Port", '-world', 'SoMDedi', '-password', 'shadows1234',
  '-public', '0', '-savedir', "`"$Out\saves`"", '-logFile', "`"$Out\console.log`"")
Write-Output "smoke: server pid $($p.Id), port $Port, waiting up to ${Wait}s"
$ready = $false; $t0 = Get-Date
while (-not $p.HasExited -and ((Get-Date) - $t0).TotalSeconds -lt $Wait) {
  Start-Sleep -Seconds 5
  if (Select-String -Path "$Out\console.log" -Pattern 'Game server connected|Done generating locations|Opened Steam server' -Quiet -ErrorAction SilentlyContinue) {
    $ready = $true; Write-Output "smoke: server up after ~$([int]((Get-Date) - $t0).TotalSeconds) s; letting zones settle 30 s"; Start-Sleep -Seconds 30; break
  }
}
$exitedEarly = $p.HasExited
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; Start-Sleep -Seconds 3 }
Remove-Item Env:\SteamAppId -ErrorAction SilentlyContinue
cmd /c "reg export `"$RegKey`" `"$Out\registry-after.reg`" /y >nul 2>&1"
$regDiff = @(Compare-Object (Get-Content "$Out\registry-before.reg") (Get-Content "$Out\registry-after.reg") | ForEach-Object { $_.InputObject })
$regKeys = @($regDiff | Where-Object { $_ -match '^"' } | ForEach-Object { ($_ -split '=')[0].Trim('"') } | Sort-Object -Unique)
$regForeign = @($regKeys | Where-Object { $_ -notmatch '^(unity\.player_session|unity_connect\.)' })
if ($regDiff.Count -gt 0) { cmd /c "reg delete `"$RegKey`" /f >nul 2>&1"; cmd /c "reg import `"$Out\registry-before.reg`" >nul 2>&1" }
cmd /c "reg export `"$RegKey`" `"$Out\registry-restored.reg`" /y >nul 2>&1"
$regRestored = -not (Compare-Object (Get-Content "$Out\registry-before.reg") (Get-Content "$Out\registry-restored.reg"))

$log = "$Prof\BepInEx\LogOutput.log"
$L = if (Test-Path $log) { Get-Content $log -Encoding utf8 } else { @() }
Write-Output '==== Shadows of Midgard lines (BepInEx log)'
$L | Where-Object { $_ -match 'Shadows of Midgard|\[SoM' } | Select-Object -First 14
# the headless server's usual noise (video shaders, upload warnings, the intro film): on any server, with or without mods
$noise = 'video decode shader|Hidden/Video|AsyncResourceUpload|intro cinematic|custom render path shader'
$allErrs = @($L | Where-Object { $_ -match '\[(Error|Fatal)|Exception|Feature Lost' -and $_ -notmatch $noise })
Write-Output "==== $($allErrs.Count) error / exception line(s), noise excluded"
$allErrs | Group-Object | ForEach-Object { "  $($_.Count)x $($_.Name)" } | Select-Object -First 20

$nMod = @($L | Where-Object { $_ -match "Shadows of Midgard v$([regex]::Escape($Version)) is awake\. The shadows" }).Count
$attached = @($L | Where-Object { $_ -match 'skill-scaled sneak speed attached' }).Count
$cfgFile = "$Prof\BepInEx\config\wubarrk.shadowsofmidgard.cfg"
$cfg = if (Test-Path $cfgFile) { Get-Content $cfgFile -Raw } else { '' }
$switchOk = $cfg -match '(?m)^EnableCallForHelp = true\s*$'
$chanceOk = $cfg -match '(?m)^OtherSpeciesCallChance = 10\s*$'
$keptOk = $cfg -match '(?m)^SearchDuration = 7\s*$'

$why = ''
if (-not (Test-Path $log)) { $why = 'no BepInEx log: BepInEx never started' }
elseif ($exitedEarly) { $why = 'the server exited by itself before it was stopped' }
elseif (-not $ready) { $why = "the world never came up within ${Wait}s" }
$checks = @(
  @("Shadows of Midgard $Version woke on a dedicated server$(if ($withSneaker) { ', beside SNEAKer' } else { '' })", ($nMod -eq 1)),
  @("the walking patch attached ($attached)", ($attached -ge 1)),
  @("config: 1 - Systems / EnableCallForHelp written, default on$(if ($seeded) { ' (added to the 2.1.0-shaped file)' })", [bool]$switchOk),
  @("config: 2 - StealthBrain / OtherSpeciesCallChance written, default 10$(if ($seeded) { ' (added to the 2.1.0-shaped file)' })", [bool]$chanceOk),
  @("config upgrade: the owner's own value in the 2.1.0-shaped file is kept (SearchDuration = 7)$(if (-not $seeded) { ' - NOT RUN: no fixture' })", ([bool]$keptOk -and $seeded)),
  @("0 error / exception lines, noise excluded ($($allErrs.Count))", ($allErrs.Count -eq 0)),
  @("registry $RegKey exactly as before ($(if ($regKeys.Count) { "the run wrote $($regKeys -join ', '); put back" } else { 'untouched' }))", $regRestored),
  @("registry: no player setting written ($(if ($regForeign.Count) { $regForeign -join ', ' } else { 'only Unity session bookkeeping' }))", ($regForeign.Count -eq 0))
)
$nf = 0
foreach ($c in $checks) { if (-not $c[1]) { $nf++ }; Write-Output ("{0}  {1}" -f $(if ($c[1]) { 'PASS' } else { 'FAIL' }), $c[0]) }
$verdict = if ($nf -gt 0) { 'FAIL' } elseif ($why) { 'NOT ASSESSED' } else { 'PASS' }
Write-Output "==== VERDICT: $verdict  ($nf failed of $($checks.Count) checks; ready=$ready)"
if ($why) { Write-Output "     not assessed because: $why" }
Write-Output "     note: the shutdown save is not checked on Windows (the hidden server is killed); no client joined$(if (-not $withSneaker) { '; SNEAKer was not present, so the beside-SNEAKer case was not run' } else { '' })"
Write-Output "all output: $Out"
exit $(switch ($verdict) { 'PASS' { 0 } 'FAIL' { 1 } default { 4 } })
