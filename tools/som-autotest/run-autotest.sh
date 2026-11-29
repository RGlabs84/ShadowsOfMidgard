#!/bin/bash
# run-autotest.sh [outdir] : Shadows of Midgard 2.1.0 unattended in-game test: sneak speed + ally calls (SoMAutoTest, src/Phases.cs).
# Ported from ThunderFeet's tools/thunderfeet-autotest/run-autotest.sh (itself from Runic's, Better Continents' and DD's launchers):
# the Steam CLIENT with BepInEx 5.4.2360 injected by doorstop environment variables from a profile of its own, a fresh
# throwaway HOME (its own saves and prefs: the user's are never touched), windowed 1280 x 720, ONE client at a time.
#
# ALWAYS run it through the machine's RAM gate, from the mod folder:
#     ~/valheim-testbed/heavy.sh 10G som-client tools/som-autotest/run-autotest.sh
#
# Environment: SOM_AUTOTEST_TIMEOUT (seconds, default 900: the plugin quits by itself then, this script kills the game
# 180 s later), SOM_AUTOTEST_DISPLAY (default: $DISPLAY, else the Steam process's), SOM_DRY=1 (print the plan, start nothing).
# Results: ~/valheim-testbed/autotest-som/results-<stamp>/ (or [outdir]); .../latest points at it.
set -u
HERE="$(cd "$(dirname "$(readlink -f "$0")")" && pwd)"
MOD="$(cd "$HERE/../.." && pwd)"
TB="$HOME/valheim-testbed"
BASE="$TB/autotest-som"
LT="${LIBS_TOOLS:-$HOME/WubarrkCODING/libs-Tools}"          # the LOCAL mirror, never ~/ArchShare (the sandbox blocks it)
PACKZIP="$LT/denikson-BepInExPack_Valheim-5.4.2360.zip"
FAKEHOME_SH="$LT/DEDICATED-SERVER-TESTBED/fake-home.sh"
GAME="$HOME/.local/share/Steam/steamapps/common/Valheim"
MOD_DLL="$MOD/bin/ShadowsOfMidgard.dll"
DRIVER_DLL="$HERE/bin/SoMAutoTest.dll"
LIMIT="${SOM_AUTOTEST_TIMEOUT:-900}"
STAMP="$(date +%Y%m%d-%H%M%S)"
OUT="${1:-$BASE/results-$STAMP}"
OUT="$(realpath -m "$OUT")"
PROFILE="$BASE/profile"
FAKEHOME="$BASE/home"
PACK="$BASE/pack"

# Live clients only: Gale leaves valheim.x86_64 <defunct> zombies behind (FACTS, DDPlaytest).
live_clients() { for p in $(pgrep -x valheim.x86_64); do [ "$(awk '{print $3}' "/proc/$p/stat" 2>/dev/null)" != Z ] && echo "$p"; done; }

case "$OUT" in "$GAME"|"$GAME"/*|"$HOME/.config/unity3d"*|*com.kesomannen.gale*) echo "refusing an output folder in $OUT"; exit 2 ;; esac

# The display: never Wayland (Unity 6 picks its Wayland backend and dies before BepInEx, FACTS 2026-11-16).
DISP="${SOM_AUTOTEST_DISPLAY:-${DISPLAY:-}}"
XAUTH="${XAUTHORITY:-}"
SPID="$(pgrep -x steam | head -1)"
if [ -n "$SPID" ] && { [ -z "$DISP" ] || [ -z "$XAUTH" ]; }; then
  [ -z "$DISP" ] && DISP="$(tr '\0' '\n' < "/proc/$SPID/environ" 2>/dev/null | sed -n 's/^DISPLAY=//p' | head -1)"
  [ -z "$XAUTH" ] && XAUTH="$(tr '\0' '\n' < "/proc/$SPID/environ" 2>/dev/null | sed -n 's/^XAUTHORITY=//p' | head -1)"
fi

echo "run-autotest.sh: ShadowsOfMidgard $(md5sum "$MOD_DLL" 2>/dev/null | cut -c1-8) ($MOD_DLL), driver $(md5sum "$DRIVER_DLL" 2>/dev/null | cut -c1-8) ($DRIVER_DLL)"
echo "  out $OUT; profile $PROFILE; fake HOME $FAKEHOME (fresh); display ${DISP:-none}; time limit $LIMIT s"
if [ "${SOM_DRY:-}" = 1 ]; then
  [ -f "$MOD_DLL" ] && echo "  ShadowsOfMidgard.dll ok" || echo "  MISSING $MOD_DLL (build ShadowsOfMidgard.csproj -c Release)"
  [ -f "$DRIVER_DLL" ] && echo "  driver ok" || echo "  MISSING $DRIVER_DLL (build tools/som-autotest/SoMAutoTest.csproj)"
  [ -f "$PACKZIP" ] && echo "  BepInEx pack ok" || echo "  MISSING $PACKZIP"
  [ -f "$FAKEHOME_SH" ] && echo "  fake-home.sh ok" || echo "  MISSING $FAKEHOME_SH"
  [ -x "$GAME/valheim.x86_64" ] && echo "  game ok" || echo "  MISSING $GAME/valheim.x86_64"
  [ -n "$SPID" ] && echo "  steam is running (pid $SPID)" || echo "  the Steam client is NOT running: it would refuse"
  [ -n "$(live_clients)" ] && echo "  a Valheim client is running: it would refuse" || echo "  no Valheim client is running"
  echo "(SOM_DRY: nothing started)"; exit 0
fi

[ -n "$(live_clients)" ] && { echo "a Valheim client is already running (pid $(live_clients | tr '\n' ' ')): not starting another"; exit 3; }
[ -n "$SPID" ] || { echo "the Steam client is not running: start Steam first (the game logs in through it)"; exit 3; }
[ -n "$DISP" ] || { echo "no X display (set RUNIC_AUTOTEST_DISPLAY)"; exit 3; }
for f in "$MOD_DLL" "$DRIVER_DLL" "$PACKZIP" "$FAKEHOME_SH" "$GAME/valheim.x86_64"; do [ -e "$f" ] || { echo "missing $f"; exit 2; }; done
mkdir -p "$OUT" "$BASE"
ln -sfn "$OUT" "$BASE/latest"

# ---- the BepInEx pack (unpacked once), a fresh profile, a fresh HOME
if [ ! -f "$PACK/BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll" ]; then
  rm -rf "$PACK"; mkdir -p "$PACK"
  (cd "$PACK" && unzip -q -o "$PACKZIP") || { echo "cannot unpack $PACKZIP"; exit 2; }
fi
DOORSTOP="$PACK/BepInExPack_Valheim/doorstop_libs"
rm -rf "${PROFILE:?}" "${FAKEHOME:?}"
mkdir -p "$PROFILE/BepInEx/plugins/Wubarrk-ShadowsOfMidgard" "$PROFILE/BepInEx/plugins/SoMAutoTest" "$PROFILE/BepInEx/patchers" "$PROFILE/BepInEx/config"
cp -r "$PACK/BepInExPack_Valheim/BepInEx/core" "$PROFILE/BepInEx/"
cp "$PACK/BepInExPack_Valheim/BepInEx/config/BepInEx.cfg" "$PROFILE/BepInEx/config/"
cp "$MOD_DLL" "$PROFILE/BepInEx/plugins/Wubarrk-ShadowsOfMidgard/"
cp "$DRIVER_DLL" "$PROFILE/BepInEx/plugins/SoMAutoTest/"
# SNEAKer, as New Dawn runs it: the sneak phase measures SoM beside it. Read-only copy from the Gale profile.
SNEAKER_DIR="${SOM_SNEAKER_DIR:-$HOME/.local/share/com.kesomannen.gale/valheim/profiles/New Dawn - EndUser/BepInEx/plugins/blacks7ar-SNEAKer}"
[ -f "$SNEAKER_DIR/SNEAKer.dll" ] || { echo "missing SNEAKer.dll in $SNEAKER_DIR"; exit 2; }
mkdir -p "$PROFILE/BepInEx/plugins/blacks7ar-SNEAKer" && cp "$SNEAKER_DIR/SNEAKer.dll" "$PROFILE/BepInEx/plugins/blacks7ar-SNEAKer/"
# Compat runs: SOM_AUTOTEST_PROFILE=<a mod-manager profile's BepInEx folder> COPIES its plugins (all but its own ShadowsOfMidgard),
# patchers and configs into the throwaway profile, so the test runs beside the same mods and settings a player has.
# The source profile is only read. (Runic's RUNIC_AUTOTEST_EXTRA / _CONFIG, made one variable so a path with spaces works.)
if [ -n "${SOM_AUTOTEST_PROFILE:-}" ]; then
  SRC="$SOM_AUTOTEST_PROFILE"
  [ -d "$SRC/plugins" ] || { echo "SOM_AUTOTEST_PROFILE: no plugins folder in $SRC"; exit 2; }
  find "$SRC/plugins" -mindepth 1 -maxdepth 1 ! -iname '*ShadowsOfMidgard*' -exec cp -r {} "$PROFILE/BepInEx/plugins/" \;
  [ -d "$SRC/patchers" ] && cp -r "$SRC/patchers/." "$PROFILE/BepInEx/patchers/"
  [ -d "$SRC/config" ] && cp -r "$SRC/config/." "$PROFILE/BepInEx/config/"
  echo "compat profile: $SRC ($(find "$SRC/plugins" -mindepth 1 -maxdepth 1 ! -iname '*ShadowsOfMidgard*' | wc -l) plugin folders + patchers + config)" | tee "$OUT/extra.txt"
fi
md5sum "$PROFILE/BepInEx/plugins/Wubarrk-ShadowsOfMidgard/ShadowsOfMidgard.dll" "$PROFILE/BepInEx/plugins/SoMAutoTest/SoMAutoTest.dll" "$PROFILE/BepInEx/plugins/blacks7ar-SNEAKer/SNEAKer.dll" | tee "$OUT/dlls.md5"
# shellcheck source=/dev/null
source "$FAKEHOME_SH"
fake_home "$FAKEHOME"
SAVEDATA="$FAKEHOME/.config/unity3d/IronGate/Valheim"

# ---- the game
rm -f "$OUT/done.txt"   # a stale flag would end the wait at once (DDPlaytest)
export SOM_AUTOTEST_OUT="$OUT" SOM_AUTOTEST_TIMEOUT="$LIMIT"
(
  cd "$GAME" || exit 1
  unset WAYLAND_DISPLAY
  export DISPLAY="$DISP"
  [ -n "$XAUTH" ] && export XAUTHORITY="$XAUTH"
  export DOORSTOP_ENABLED=1 DOORSTOP_TARGET_ASSEMBLY="$PROFILE/BepInEx/core/BepInEx.Preloader.dll"
  export LD_LIBRARY_PATH="$DOORSTOP:${LD_LIBRARY_PATH:-}" LD_PRELOAD="libdoorstop_x64.so${LD_PRELOAD:+:$LD_PRELOAD}" SteamAppId=892970
  fake_home_env
  exec ./valheim.x86_64 -screen-fullscreen 0 -screen-width 1280 -screen-height 720 > "$OUT/game.out" 2>&1 < /dev/null
) &
PID=$!
echo "$PID" > "$OUT/pid"
echo "game started (pid $PID); waiting for $OUT/done.txt (up to $((LIMIT + 180)) s)"

END=$((SECONDS + LIMIT + 180))
DONE_AT=""
echo "t_s,rss_kb" > "$OUT/mem.csv"
while kill -0 "$PID" 2>/dev/null && [ $SECONDS -lt $END ]; do
  GP="$(live_clients | head -1)"
  [ -n "$GP" ] && echo "$SECONDS,$(awk '/^VmRSS:/{print $2}' "/proc/$GP/status" 2>/dev/null)" >> "$OUT/mem.csv"
  if [ -f "$OUT/done.txt" ] && [ -z "$DONE_AT" ]; then DONE_AT=$SECONDS; echo "results written after ${SECONDS} s; letting the game log out and quit"; fi
  # After done.txt the plugin logs out, quits, and kills itself 30 s after Quit: give it 120 s in all.
  if [ -n "$DONE_AT" ] && [ $((SECONDS - DONE_AT)) -gt 120 ]; then echo "the game did not quit 120 s after its results: stopping it"; break; fi
  sleep 2
done
if kill -0 "$PID" 2>/dev/null; then
  [ -z "$DONE_AT" ] && echo "no results after $((LIMIT + 180)) s: stopping the game"
  kill -TERM "$PID" 2>/dev/null
  sleep 10
  kill -9 "$PID" 2>/dev/null
fi
wait "$PID" 2>/dev/null
for _ in 1 2 3 4 5 6; do [ -z "$(live_clients)" ] && break; sleep 5; done

# ---- collect and report
cp -p "$PROFILE/BepInEx/LogOutput.log" "$OUT/" 2>/dev/null
cp -p "$SAVEDATA/Player.log" "$OUT/" 2>/dev/null
fake_home_verdict | tee "$OUT/prefs-check.txt"
echo
echo "==== $(cat "$OUT/done.txt" 2>/dev/null || echo "NO done.txt: the run did not finish (see $OUT/driver.log, game.out)")"
echo "==== results ($OUT/results.txt)"
if [ -f "$OUT/results.txt" ]; then cat "$OUT/results.txt"; else echo "(none)"; fi
echo
echo "==== error lines in LogOutput.log"
grep -a -n -E "\[(Error|Fatal)|Exception|Feature Lost" "$OUT/LogOutput.log" 2>/dev/null | grep -v "RESULT" | head -60 || true
echo
echo "screenshots: $(ls "$OUT/img" 2>/dev/null | tr '\n' ' ')"
echo "all output: $OUT (latest: $BASE/latest)"

# ---- the verdict: PASS, FAIL or NOT ASSESSED, never a silent pass (studio rule, 2026-11-17: "a check that cannot report
# that it did not run is not a check"). Ranked FAIL > NOT ASSESSED > PASS. Exit 0 PASS, 1 FAIL, 4 NOT ASSESSED.
NPASS=$(grep -c '^PASS' "$OUT/results.txt" 2>/dev/null); NFAIL=$(grep -c '^FAIL' "$OUT/results.txt" 2>/dev/null)
NERR=$(grep -a -E "\[(Error|Fatal)|Exception|Feature Lost" "$OUT/LogOutput.log" 2>/dev/null | grep -v -c "RESULT")   # the driver's own RESULT lines (e.g. "no Feature Lost") are not errors
WHY=""
[ -f "$OUT/done.txt" ] || WHY="no done.txt: the run never finished"
grep -q "overall timeout" "$OUT/done.txt" 2>/dev/null && WHY="the run hit its overall timeout"
[ -z "$WHY" ] && [ $(( ${NPASS:-0} + ${NFAIL:-0} )) -eq 0 ] && WHY="0 tests reported a result"
NEWER=$(find "$MOD" -name '*.cs' -newer "$MOD_DLL" -not -path '*/tools/*' -not -path '*/Tests/*' -not -path '*/obj/*' 2>/dev/null | head -3 | tr '\n' ' ')
echo
if [ "${NFAIL:-0}" -gt 0 ]; then V=FAIL; elif [ -n "$WHY" ]; then V="NOT ASSESSED"; else V=PASS; fi
echo "==== VERDICT: $V  (${NPASS:-0} pass, ${NFAIL:-0} fail of $(( ${NPASS:-0} + ${NFAIL:-0} )) tests; ${NERR:-0} error lines in LogOutput.log)"
[ -n "$WHY" ] && echo "     not assessed because: $WHY"
[ -n "$NEWER" ] && echo "     WARNING: source is newer than the tested ShadowsOfMidgard.dll (e.g. $NEWER): this run did not test the current code"
echo "VERDICT: $V" >> "$OUT/results.txt"
case "$V" in PASS) exit 0 ;; FAIL) exit 1 ;; *) exit 4 ;; esac
