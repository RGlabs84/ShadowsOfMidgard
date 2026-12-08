"""Generated blocks for README.src.md (called by libs-Tools/readme-forge/forge_readme.py, README schema v3.1).

Every default and range on the store page is read from Config/SOMConfig.cs, and the start-up counts from Bind/, so the
page shows what the DLL ships with. A setting with no description below, or a description for a setting the code no
longer has, stops the forge.
"""
import os
import re

HERE = os.path.dirname(os.path.abspath(__file__))

# What each rune seals on this page (the rune legend's last column).
RUNE_SEALS = {
    "ᛈ": "the name: the hidden thing, the secret kept",
    "ᛞ": "what is new",
    "ᚾ": "what you need to know first",
    "ᚲ": "light and shadow, cover and camouflage",
    "ᚺ": "noise, armour and weather",
    "ᛇ": "the hunt: sight, alertness and memory",
    "ᚱ": "the road: sneak speed",
    "ᚨ": "the message: the eye and the bar on your HUD",
    "ᛃ": "the ledger of numbers",
    "ᚠ": "the toolbox",
    "ᚷ": "multiplayer",
    "ᛗ": "compatibility",
    "ᛚ": "the settings",
    "ᛟ": "the credits",
}

# One short line per setting. Numbers are NOT written here: the default and range come from the code.
DESCRIPTIONS = {
    # 1 - Systems
    "EnableStealthOverride": "**The master switch.** Off makes the mod inert and the game vanilla: the first thing to try when you suspect the mod.",
    "EnableVisibilitySystem": "light, shadow, movement, armour and weather affect how visible you are",
    "EnableNoiseSystem": "movement and armour make noise; off means nothing can hear you",
    "EnableHidingSystem": "bushes, tall grass and crouching hide you",
    "EnableCamoSystem": "gear that matches the biome hides you",
    "EnableCallForHelp": "alerted creatures call their own kind for help; off = no creature ever calls",
    "DriveAnimals": "deer, hares, chickens, piglets, cubs and calves use the stealth model too; off gives them vanilla senses",
    "TelemetryExport": "per-player stealth stats, written by the server to `config/ShadowsOfMidgard/barrkbot_stealth.json` once a minute",
    # 2 - StealthBrain
    "VisionThreshold": "how visible you must be to count as seen; raise it to be harder to see",
    "HearingThreshold": "how loud you must be to count as heard",
    "SuspicionGain": "detection gained per second while heard but not seen",
    "AlertGain": "detection gained per second while seen",
    "DetectionDecay": "detection lost per second while neither seen nor heard; slow on purpose, so one rock does not end a chase",
    "SearchDuration": "seconds a creature searches your last known position",
    "GiveUpTime": "seconds before it gives up and goes back to what it was doing",
    "OtherSpeciesCallChance": "percent chance that another species within 30 m of a call for help comes too, rolled once per minute of fighting; 0 = own kind only, 100 = every creature friendly to the caller",
    "SearchSpeedFactor": "search pace, as a fraction of the creature's own chase speed",
    "FleeSpeedFactor": "flee pace, as a fraction of the creature's own speed",
    "AlertedLosRecheckInterval": "how often an alerted creature re-checks line of sight; a rate limit, never a skip",
    # 3 - Visibility
    "LightPenalty": "how much the sun or moon adds; torches and fires are not counted",
    "ShadowBonus": "how much standing in shadow takes off",
    "3 - Visibility/GrassBonus": "how much crouching in grass takes off your visibility",
    "MovementPenalty": "how much moving adds, scaled by your actual speed",
    "ArmorVisibility": "how much heavy gear adds, times the item's classified weight",
    "WeatherVisReduction": "how much rain or snow takes off",
    "FogVisReduction": "how much fog takes off",
    # 4 - Noise
    "MovementNoise": "noise from moving, scaled by speed",
    "ArmorNoise": "noise from heavy armour, times the item's classified weight",
    "CrouchNoiseReduction": "the share of your noise crouching removes; 1 is silent",
    "WeatherNoiseReduction": "the share masked by rain, snow or mist",
    # 5 - Hiding / 6 - Camo
    "5 - Hiding/GrassBonus": "cover from crouching in tall grass (a separate term from the one in 3 - Visibility)",
    "BushBonus": "cover from standing inside a bush, the strongest in the game",
    "CrouchBonus": "cover from crouching anywhere",
    "BiomeCamo": "cover while your gear matches the biome",
    "ArmorCamo": "cover from camouflage armour: ghillie, forest, swamp, wolf, lox and the rest",
    # 7 - Awareness
    "SuspiciousThreshold": "detection at which it knows something is there",
    "AlertedThreshold": "detection at which it is looking for you",
    "EngagedThreshold": "detection at which it has you and commits",
    # 8 - Detection Ranges
    "MaxVisualRange": "the furthest a creature can see you, in metres",
    "MaxHearingRange": "the furthest it can hear you, in metres; walls do not stop sound",
    "VisionConeHalfAngle": "half the view cone of a creature not yet alerted to you; 180 removes the blind spot",
    "CloseQuartersRange": "metres within which a creature fighting you sees you whatever the light; walls still block; 0 = off",
    "MaxTrackedPlayersPerCreature": "players one creature remembers at once; the main CPU lever on a busy server",
    # 10 - Sneak Speed
    "SkillScaledSneakSpeed": "sneak faster as your Sneak skill rises; no bonus while over-encumbered",
    "MaxSneakSpeedBonus": "extra sneak speed at Sneak 100, in m/s, rising evenly from level 0",
    "StepAsideForSNEAKer": "while SNEAKer is installed and on, leave sneak speed to it; off = both bonuses add up",
    # UI (local)
    "EnableStealthUI": "show the eye and the noise bar",
    "EyePosX": "saved eye position, from the HUD's bottom-left corner",
    "EyePosY": "saved eye position, from the HUD's bottom-left corner",
    "NoisePosX": "saved bar position, same corner",
    "NoisePosY": "saved bar position, same corner",
    "AllowDrag": "drag the eye and bar while a menu is open; off locks them",
    # 9 - Debug (local)
    "EnableVisionDebug": "log your own visibility and noise term by term; very loud",
    "EnableAIDebug": "log creature state changes and the reasons behind them",
    "ShowPatchSaga": "print the full start-up tables even on a healthy launch; failures always print",
    "DebugLogInterval": "seconds between repeated debug lines about one creature; 0 = unthrottled",
    "RebuildArmorData": "one shot: rebuild the armour file on the next launch, keeping `Protected` entries",
    "LogPerformance": "log sweep timing and budget use now and then",
}

BIND = re.compile(r'Binder\.(?P<kind>[FIB])\(file,\s*(?P<sync>Sync|null),\s*"(?P<section>[^"]+)",\s*"(?P<key>[^"]+)",\s*'
                  r'(?P<rest>[^\n]+)')


def _read(rel):
    with open(os.path.join(HERE, rel), encoding="utf-8-sig") as fh:
        return fh.read()


def _num(raw):
    raw = raw.strip()
    if raw in ("true", "false"):
        return raw
    v = float(raw.rstrip("fF"))
    return f"{int(v)}" if v == int(v) else f"{v:g}"


def _settings():
    """(synced, section, key, default, min, max) for every Binder entry in SOMConfig.cs, in file order."""
    rows = []
    for m in BIND.finditer(_read("Config/SOMConfig.cs")):
        parts = [p.strip() for p in m.group("rest").split(",")]
        if m.group("kind") == "B":
            default, lo, hi = _num(parts[0]), None, None
        else:
            default, lo, hi = _num(parts[0]), _num(parts[1]), _num(parts[2])
        rows.append((m.group("sync") == "Sync", m.group("section"), m.group("key"), default, lo, hi))
    if not rows:
        raise SystemExit("readme_gen: no Binder entries found in Config/SOMConfig.cs")
    names = {r[2] for r in rows} | {f"{r[1]}/{r[2]}" for r in rows}
    missing = [f"{r[1]}/{r[2]}" for r in rows if _describe(r[1], r[2]) is None]
    stale = [k for k in DESCRIPTIONS if k not in names]
    if missing or stale:
        raise SystemExit(f"readme_gen: settings without a description {missing}; descriptions without a setting {stale}")
    return rows


def _describe(section, key):
    return DESCRIPTIONS.get(f"{section}/{key}", DESCRIPTIONS.get(key))


def _default(key, section=None):
    for synced, sec, k, default, lo, hi in _settings():
        if k == key and (section is None or sec == section):
            return default
    raise SystemExit(f"readme_gen: no setting {key!r}")


def _table(synced):
    out = ["| Section | Setting | Default | Range | What it does |", "|---|---|---|---|---|"]
    for s, sec, key, default, lo, hi in _settings():
        if s != synced:
            continue
        default = {"true": "on", "false": "off"}.get(default, default)
        rng = f"{lo}–{hi}" if lo is not None else "on / off"
        out.append(f"| {sec} | `{key}` | **{default}** | {rng} | {_describe(sec, key)} |")
    return "\n".join(out)


def settings_synced(forge):
    return _table(True)


def settings_local(forge):
    return _table(False)


# ---- numbers quoted in the text ------------------------------------------------------------------------------------

def cone(forge):
    return f"{int(float(_default('VisionConeHalfAngle')) * 2)}°"


def crouch_noise(forge):
    return f"−{int(round(float(_default('CrouchNoiseReduction')) * 100))}%"


def sneak_bonus(forge):
    return f"+{_default('MaxSneakSpeedBonus')} m/s"


def noise_chance(forge):
    return f"{_default('OtherSpeciesCallChance')}%"


def capabilities(forge):
    """Rows in VanillaBind.Probe: one per vanilla member the mod touches, plus the canaries."""
    n = len(re.findall(r"^\s*(?:Method|Field|PropertyGetter)\(\w+_\w+,", _read("Bind/VanillaBind.cs"), re.M))
    if n == 0:
        raise SystemExit("readme_gen: no capability rows found in Bind/VanillaBind.cs")
    return str(n)


def patches(forge):
    n = len(re.findall(r"^\s*Apply\(typeof\(\w+\)\)", _read("Bind/PatchInstaller.cs"), re.M))
    if n == 0:
        raise SystemExit("readme_gen: no patches found in Bind/PatchInstaller.cs")
    return str(n)


def ledger(forge):
    rows = [
        ("👁️ View cone of an unaware creature", cone(forge), "behind it is a real blind spot; once alerted it sees all round"),
        ("🔭 Furthest it can see you", f"{_default('MaxVisualRange')} m", "less in rain, snow, fog, shade and the dark"),
        ("👂 Furthest it can hear you", f"{_default('MaxHearingRange')} m", "through walls; crouching and weather cut it"),
        ("🤫 Noise when crouched", crouch_noise(forge), "before weather takes its share"),
        ("⚔️ Close-quarters sight", f"{_default('CloseQuartersRange')} m", "a creature fighting you sees you this close in any light"),
        ("🔎 Search, then give up", f"{_default('SearchDuration')} s / {_default('GiveUpTime')} s", "at your last known position"),
        ("📣 Another species answers a call", noise_chance(forge), "the caller's own kind always answers; rolled once per minute of fighting"),
        ("🐾 Sneak speed at Sneak 100", sneak_bonus(forge), "on top of the game's own; no bonus when over-encumbered"),
        ("👥 Players one creature tracks", _default("MaxTrackedPlayersPerCreature"), "each with its own detection and memory"),
    ]
    out = ["| | Out of the box | |", "|---|:-:|---|"]
    out += [f"| {a} | **{b}** | {c} |" for a, b, c in rows]
    return "\n".join(out)
