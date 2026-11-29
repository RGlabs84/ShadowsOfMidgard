#!/bin/bash
# run.sh [ShadowsOfMidgard.dll] : offline check of the skill-scaled sneak speed rewrite (Check.cs). No game is launched.
# Adapted from ThunderFeet/tools/walking-check. GAME_LIBS=<folder> picks the game assemblies (default libs-Tools/1.0/client;
# $LT/1.0/server checks the dedicated server's). SNEAKER_DLL / THUNDERFEET_DLL point at those mods (defaults below).
set -u
HERE="$(cd "$(dirname "$(readlink -f "$0")")" && pwd)"
LT="${LIBS_TOOLS:-$HOME/WubarrkCODING/libs-Tools}"
GAMELIBS="${GAME_LIBS:-$LT/1.0/client}"
MOD_DLL="${1:-$HERE/../../bin/ShadowsOfMidgard.dll}"
SNEAKER="${SNEAKER_DLL:-$HOME/.local/share/com.kesomannen.gale/valheim/profiles/New Dawn - EndUser/BepInEx/plugins/blacks7ar-SNEAKer/SNEAKer.dll}"
THUNDER="${THUNDERFEET_DLL:-$HOME/WubarrkCODING/ThunderFeet/bin/Release/net48/ThunderFeet.dll}"
WORK="$(mktemp -d)"
trap 'rm -rf "${WORK:?}"' EXIT
echo "sneak-check: SoM $(md5sum "$MOD_DLL" | cut -c1-8), assembly_valheim $(md5sum "$GAMELIBS/assembly_valheim.dll" | cut -c1-8)"
for f in 0Harmony.dll BepInEx.dll MonoMod.Utils.dll MonoMod.RuntimeDetour.dll Mono.Cecil.dll Mono.Cecil.Mdb.dll Mono.Cecil.Pdb.dll Mono.Cecil.Rocks.dll; do cp "$LT/$f" "$WORK/" 2>/dev/null; done
MANAGED="${VALHEIM_MANAGED:-$HOME/.local/share/Steam/steamapps/common/Valheim/valheim_Data/Managed}"
cp "$MANAGED"/*.dll "$WORK/" 2>/dev/null
cp "$GAMELIBS"/*.dll "$WORK/" 2>/dev/null
rm -f "$WORK"/mscorlib.dll "$WORK"/System.dll "$WORK"/System.Core.dll "$WORK"/netstandard.dll
cp "$MOD_DLL" "$WORK/ShadowsOfMidgard.dll"
csc -nologo -langversion:latest -out:"$WORK/check.exe" -r:"$WORK/0Harmony.dll" -r:"$WORK/assembly_valheim.dll" -r:"$WORK/UnityEngine.dll" \
    -r:"$WORK/UnityEngine.CoreModule.dll" -r:/usr/lib/mono/4.5/Facades/netstandard.dll "$HERE/Check.cs" || exit 2
S=-; T=-
[ -f "$SNEAKER" ] && { cp "$SNEAKER" "$WORK/SNEAKer.dll"; S="$WORK/SNEAKer.dll"; }
[ -f "$THUNDER" ] && { cp "$THUNDER" "$WORK/ThunderFeet.dll"; T="$WORK/ThunderFeet.dll"; }
cd "$WORK" && mono check.exe "$WORK/ShadowsOfMidgard.dll" "$S" "$T"
