#!/bin/bash
# Headless dedicated-server smoke test for Shadows of Midgard (no window). Boots the Steam 1.0 dedicated server in place
# (libs-Tools/DEDICATED-SERVER-TESTBED/run-linux-1.0-server.sh) with BepInEx 5.4.2360, Shadows of Midgard and, when found, SNEAKer
# (it rewrites the same walking method), waits for the world, stops with SIGTERM, then reads the logs.
#
#   ~/valheim-testbed/heavy.sh 6G som-server tools/server-smoke.sh [seconds]
set -u
TB="$HOME/valheim-testbed"
LT="${LIBS_TOOLS:-$HOME/WubarrkCODING/libs-Tools}"
MOD="$(cd "$(dirname "$(readlink -f "$0")")/.." && pwd)"
DLL="${SOM_SMOKE_DLL:-$MOD/bin/ShadowsOfMidgard.dll}"
SNEAKER="${SNEAKER_DLL:-$HOME/.local/share/com.kesomannen.gale/valheim/profiles/New Dawn - EndUser/BepInEx/plugins/blacks7ar-SNEAKer/SNEAKer.dll}"
export PROFILE="$TB/profile-som-server" SAVES="$TB/saves-som-server" DOORSTOP="$TB/doorstop_libs-5.4.2360"
export LOG="$TB/som-server-console.log" NAME="SoMSmoke" PORT=2546 WORLD="SoMDedi" PASSWORD="shadows123"
WAIT="${1:-300}"
BEPLOG="$PROFILE/BepInEx/LogOutput.log"

PACK="$TB/autotest-som/pack"
if [ ! -f "$PACK/BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll" ]; then
  mkdir -p "$PACK" && (cd "$PACK" && unzip -q -o "$LT/denikson-BepInExPack_Valheim-5.4.2360.zip") || { echo "cannot unpack the BepInEx pack"; exit 4; }
fi
rm -rf "${PROFILE:?}" "${SAVES:?}"
mkdir -p "$PROFILE/BepInEx/plugins/Wubarrk-ShadowsOfMidgard" "$PROFILE/BepInEx/patchers" "$PROFILE/BepInEx/config" "$SAVES"
cp -r "$PACK/BepInExPack_Valheim/BepInEx/core" "$PROFILE/BepInEx/"
cp "$PACK/BepInExPack_Valheim/BepInEx/config/BepInEx.cfg" "$PROFILE/BepInEx/config/"
cp "$DLL" "$PROFILE/BepInEx/plugins/Wubarrk-ShadowsOfMidgard/ShadowsOfMidgard.dll" || exit 4
cp -r "$MOD/icons" "$PROFILE/BepInEx/plugins/Wubarrk-ShadowsOfMidgard/"
if [ -f "$SNEAKER" ]; then mkdir -p "$PROFILE/BepInEx/plugins/blacks7ar-SNEAKer" && cp "$SNEAKER" "$PROFILE/BepInEx/plugins/blacks7ar-SNEAKer/"; fi
echo "smoke: ShadowsOfMidgard $(md5sum "$DLL" | cut -c1-8)$([ -f "$SNEAKER" ] && echo ', with SNEAKer')"
: > "$LOG"

"$LT/DEDICATED-SERVER-TESTBED/run-linux-1.0-server.sh" &
PID=$!
echo "smoke: server pid $PID, waiting up to ${WAIT}s"
ready=0
for ((i = 0; i < WAIT; i += 5)); do
  sleep 5
  kill -0 "$PID" 2>/dev/null || { echo "smoke: server exited early"; break; }
  if grep -q -E "Game server connected|Opened Steam server" "$LOG" 2>/dev/null; then
    ready=1; echo "smoke: server up after ~${i}s; letting it run 30 s"; sleep 30; break
  fi
done
if kill -0 "$PID" 2>/dev/null; then
  SRV=$(pgrep -f "valheim_server.x86_64.*-port $PORT" | head -1)
  [ -n "$SRV" ] && kill -TERM "$SRV"
  for ((i = 0; i < 60; i++)); do kill -0 "$PID" 2>/dev/null || break; sleep 1; done
  kill -0 "$PID" 2>/dev/null && { echo "smoke: still running after 60 s, SIGTERM again"; kill -TERM "$SRV" 2>/dev/null; sleep 10; }
fi

# the headless server's usual noise (video shaders, upload warnings, the intro film): on any server, with or without mods
NOISE="video decode shader|Hidden/Video|AsyncResourceUpload|intro cinematic|custom render path shader"
errors() { grep -a -E "\[(Error|Fatal)|Exception|Feature Lost" "$BEPLOG" 2>/dev/null | grep -a -v -E "$NOISE"; }
echo "==== ready=$ready"
echo "==== SoM lines"; grep -a -E "Shadows of Midgard|\[SoM" "$BEPLOG" 2>/dev/null | head -12
echo "==== errors (noise excluded)"; errors | head -20
LOADED=$(grep -a -c "Shadows of Midgard v.* is awake. The shadows" "$BEPLOG" 2>/dev/null); ATTACHED=$(grep -a -c "skill-scaled sneak speed attached" "$BEPLOG" 2>/dev/null)
NERR=$(errors | wc -l)
WHY=""
[ -f "$BEPLOG" ] || WHY="no BepInEx log: BepInEx never started"
[ -z "$WHY" ] && [ "$ready" = 0 ] && WHY="the world never came up within ${WAIT}s"
BAD=""
[ -z "$WHY" ] && [ "${LOADED:-0}" -eq 0 ] && BAD="Shadows of Midgard did not wake"
[ -z "$WHY" ] && [ "${ATTACHED:-0}" -eq 0 ] && BAD="${BAD:+$BAD; }the walking patch did not attach"
if [ "$NERR" -gt 0 ] || [ -n "$BAD" ]; then V=FAIL; elif [ -n "$WHY" ]; then V="NOT ASSESSED"; else V=PASS; fi
echo "==== VERDICT: $V  (loaded=${LOADED:-0}, attached=${ATTACHED:-0}, $NERR error lines; ready=$ready)${BAD:+  $BAD}${WHY:+  $WHY}"
case "$V" in PASS) exit 0 ;; FAIL) exit 1 ;; *) exit 4 ;; esac
