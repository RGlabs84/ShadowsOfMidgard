<!--
  SOURCE of the store README (README schema v3.1). Edit THIS file, then forge:
    python3 -I -B ../libs-Tools/readme-forge/forge_readme.py README.src.md HexiumDistrib/README.md --check-badges
  The forge writes HexiumDistrib/README.md from it. Never edit that output.
  Defaults, ranges and start-up counts come from the code through readme_gen.py; the settings tables are generated
  whole, so a new or renamed setting stops the forge until readme_gen.DESCRIPTIONS has a line for it.
  Converted 2026-11-29 from the 2.0.10 store page (schema v2). The 1.x/1.9.x upgrade notes it carried are history and
  live in CHANGELOG.md only (v3.1: one what's-new section).
-->
# 🌙 Shadows of Midgard

{{rune ᛈ | SHADOWS OF MIDGARD | A STEALTH ENGINE FOR VALHEIM | 4a5d73}}
{{badge VERSION | {{version}} | 8b1e1e}}
{{badge SERVER & CLIENT | THE SERVER DECIDES | 1f4e79}}

| 👁️ **{{gen cone}}** | 🤫 **{{gen crouch_noise}}** | 🐾 **{{gen sneak_bonus}}** | 👥 **per player** |
|:-:|:-:|:-:|:-:|
| view cone, blind spot behind | noise when crouched | sneak speed at Sneak 100 | every player tracked apart |

> *"You think the dark hides you. The dark hides nothing; it only makes them work for it. Step off the gravel. Wait for dark. Let the rain do the rest, and the draugr will walk past close enough to touch."*

### Creatures that see, hear, remember and doubt, one player at a time.

Shadows of Midgard replaces Valheim's perception with one you can reason about. A creature has a vision cone with a real blind spot behind it, casts a real line-of-sight ray against the same layers the game uses, and hears you at a distance set by what you wear and how fast you move. It remembers where it last saw you, goes and looks, and gives up. And it does all of that **per player**: it can be hunting your friend and not know you are crouched two metres away.

It does not fight the game's AI. It answers the questions vanilla already asks, *can I see this, can I hear this*, and lets vanilla decide what to do about the answer.

---

{{rune ᛞ | NEW IN {{version}} | CREATURES CALL THEIR OWN KIND | 8b1e1e}}

**A call for help now goes to the caller's own kind, not to everything nearby.** In 2.1.0 a Neck called boars, bears and greydwarfs. A player reported it, and it is fixed.

| Question | Answer |
|---|---|
| 📣 **Who answers** | the caller's family: a Neck calls Necks; a Greydwarf calls Greydwarfs, Brutes and Shamans; a Fuling calls its shamans and berserkers |
| 🐗 **Another species nearby** | has a **{{gen noise_chance}}** chance to hear the commotion and come too ({{key OtherSpeciesCallChance}}), rolled once per minute of fighting, not once per shout |
| 🧍 **None of its kind in range** | it does not call at all |
| 🔧 **The switch** | {{key EnableCallForHelp}} off = no creature ever calls for help |

🔹 Both settings are server-synced: the server and its admins decide · 🔹 Sneak speed from 2.1.0 is unchanged · 🔹 **Update together:** server and every client run {{version}}

---

{{rune ᚾ | BEFORE YOU INSTALL | READ THIS | b8860b}}

| | If… | Then… |
|---|---|---|
| 🤝 | you play on a **server** | install it on the server **and** every player. A player without it cannot join: a client that judges sight differently is playing a different game. |
| 🎽 | it is your **first launch** | it sorts every wearable item in the game by weight and material and writes `BepInEx/config/SoM_ArmorData.json`. That takes a moment, once. |
| 🔒 | you run a **server** | leave {{key Lock Configuration}} on. Off lets any player push their own settings to everyone. |
| 🔄 | you **update** from an older version | your settings carry over; the file migrates itself and keeps a `.cfg.bak`. What changed is in the CHANGELOG. |
| 🐾 | you also run **SNEAKer** | nothing to do: this mod's sneak bonus switches itself off. |

---

{{rune ᚲ | I | LIGHT, SHADOW AND COVER | 4a5d73}}

**How visible you are starts with the light actually falling on you.**

| What | How it counts |
|---|---|
| 🌞 **The sun and the moon** | full daylight shows you most; a clear moonlit night well under half as much; a crypt's dark adds nothing |
| 🧱 **Shade** | a wall, rock face or roof between you and the sun or moon hides you more |
| 🌧️ **Weather** | rain and snow cut how far you are seen; fog cuts it harder |
| 🌿 **Cover** | bushes and tall grass, sampled from the real plants at your feet, not from the biome name |
| 🧎 **Crouching** | helps everywhere, and much more with something to crouch *in* |
| 🦎 **Camouflage** | ghillie, forest, swamp, wolf, lox and mist gear hide you in the biome they match |

<details>
<summary>📖 <b>Read the saga</b> — why torches do not count, and how cover stacks</summary>

None of this is a time-of-day switch. It is the game's own sun and moon, as bright as the hour and the weather make them, measured the way the game's own stealth check measures light: brightness **and** colour, because Valheim makes night by turning the sun into a dim blue moon, not by turning it off.

Torches, fires and forges are not counted. A torch in your hand is one more item you carry.

The three kinds of cover stack: crouched, in grass, inside a bush is a very different thing from crouched on bare rock.

</details>

---

{{rune ᚺ | II | NOISE AND ARMOUR | 4a5d73}}

**Moving makes noise, and so does what you wear.**

| What | How it counts |
|---|---|
| 🏃 **Speed** | noise rises with how fast you are actually moving; walking is not sprinting |
| ⚒️ **Armour** | plate is loud and easy to see; leather and cloth barely register |
| 🧎 **Crouching** | takes off **{{gen crouch_noise}}** |
| 🌧️ **Weather** | rain, snow and mist mask a share of what is left |
| 🧱 **Walls** | do not stop sound: a creature that cannot see you can still hear you clank past in iron |

<details>
<summary>📖 <b>Read the saga</b> — the armour file, and fixing a wrong guess</summary>

Every wearable item is sorted on first launch by weight and material into a **file you can edit**, `BepInEx/config/SoM_ArmorData.json`. Modded armour is picked up the same way.

The sorting reads item names, and names mislead: a modded chest called `Werewolfmail` does not match the `wolf` keyword, because matching is by whole word. Open the file, find the item, fix `Weight`, `Material` or `Camo`, and add `"Protected": true`. That makes your answer permanent: it survives a rebuild, a migration and every update.

After installing an armour mod, set {{key RebuildArmorData}} on and launch once. It backs the file up, rebuilds it, keeps every `Protected` entry and switches itself back off.

</details>

---

{{rune ᛇ | III | THE HUNT | 4a5d73}}

**A creature looks, can be blocked, remembers, and gives up.**

| What | How it works |
|---|---|
| 👁️ **The cone** | **{{gen cone}}** by default, with a real blind spot behind a creature that has not noticed you |
| 🚪 **Line of sight** | cast against the same layers vanilla uses: a shut door works, a rock works, and keeps working after it has seen you |
| 🌫️ **Mist** | blocks sight, except for creatures that see through it |
| 🪜 **Four rungs** | **Unaware → Suspicious → Alerted → Engaged**, rising fast when seen and falling slowly, so one glimpse does not commit a mob and one rock does not end a chase |
| 🔎 **Memory** | it walks to where it last sensed you, searches at a slower pace, then gives up on a timer |
| 📣 **Allies** | an alerted creature calls its own kind within 30 m (a Greydwarf calls Brutes and Shamans too); they come to where the one it is hunting was, search, and give up if they find nobody. Another species nearby has a **{{gen noise_chance}}** chance to hear it and come as well |
| 🩸 **Hurt** | badly hurt creatures may break off and retreat; bosses never do |
| 👥 **Per player** | one track per nearby player: Engaged with one, Unaware of another. Dying does not wipe what it knows about you |

<details>
<summary>📖 <b>Read the saga</b> — fights in the dark, and the animals</summary>

**The blind spot is for sneaking, not fighting.** Once a creature is alerted to you it sees all round, as vanilla creatures do, so stepping past its shoulder in a fight does not make you vanish. A creature that is fighting you sees you within {{key CloseQuartersRange}} whatever the light: darkness hides you from the hunt, not from the fight. Walls and shut doors still work at any range.

**Animals count too.** Deer, hares, chickens, boar piglets, wolf cubs and lox calves get the same senses as everything else, so a crouched, hidden player can walk up on a deer instead of watching the meadow scatter. What they do with it stays vanilla's: they flee or they do not. One thing is fixed: vanilla keeps an alarmed animal running for four seconds after it has lost you, with no sight check at all. Break cover properly and it settles on the spot. An animal you *hit* has not lost you, and is left alone.

**Backstabs.** The game pays the backstab bonus only on a creature that is not alerted. Shadows of Midgard drives the game's own alert state rather than faking it, so a backstab lands exactly when it should.

</details>

---

{{rune ᚱ | IV | SNEAK SPEED | 4a5d73}}

**The more you sneak, the faster you can do it.**

| Sneak skill | Sneak speed |
|---|---|
| 0 | the game's own |
| 50 | half of {{key MaxSneakSpeedBonus}} on top |
| 100 | **{{gen sneak_bonus}}** on top |
| over-encumbered | the game's own, at any level |

<details>
<summary>📖 <b>Read the saga</b> — how it sits beside SNEAKer and ThunderFeet</summary>

The bonus is added to the sneak speed at the moment the game reads it. Nothing is written to your character, so it cannot get stuck, and other mods that change walking speed the same way (SNEAKer, ThunderFeet's surface speeds) all add up cleanly, in any load order.

With SNEAKer installed and switched on, {{key StepAsideForSNEAKer}} (on by default) leaves sneak speed to SNEAKer and this mod adds nothing. Switch SNEAKer off in its own config and this mod gives the bonus instead. Turn {{key StepAsideForSNEAKer}} off and both bonuses add up.

Faster is louder: noise follows your real speed, so a quick sneak at level 100 is easier to hear than a slow one.

</details>

---

{{rune ᚨ | V | THE EYE AND THE BAR | 4a5d73}}

**Two widgets inside Valheim's own HUD.**

| Widget | What it shows |
|---|---|
| 👁️ **The eye** | its colour is how aware the world is *of you*: blue is unnoticed, dark red and pulsing means something has you. Its size is how visible you are right now |
| 📶 **The bar** | how much noise you are making |
| 🖱️ **Move them** | drag either one while a menu is open; the spot is remembered. Turn {{key AllowDrag}} off to lock them |
| 🫥 **Out of the way** | they scale and hide with the HUD, and never block or swallow a click |

---

{{rune ᛃ | THE LEDGER | THE NUMBERS OUT OF THE BOX | 3d3d3d}}

{{gen ledger}}

---

{{rune ᚠ | THE TOOLBOX | QUICK START · HOW-TO | 1b1b1b | 8b1e1e | e8c35a}}

**First ten minutes:** install it on the server and every player → launch once (the armour file is written) → wait for dark → crouch → go and look at a greydwarf. The eye tells you how you are doing.

<details>
<summary>🥷 <b>Actually sneak past something</b></summary>

Roughly in order of how much they matter:

- **Get off the metal.** Heavy gear shows you more than daylight does, and plate is loud too.
- **Crouch.** It cuts noise by {{gen crouch_noise}} and hides you on top. The more you sneak, the faster you can do it.
- **Wait for dark, and keep out of the sun or moon.** Shade takes more off on top.
- **Use the weather.** Rain, snow and fog cut sight; rain and snow mask sound.
- **Break line of sight, and keep it broken.** A wall works even against something already hunting you, but it re-checks about twice a second, so crossing straight back through a doorway buys nothing.
- **Watch the angle.** Behind a creature that has not noticed you is truly behind it; once it is alerted, it sees all round.

</details>

<details>
<summary>🖥️ <b>Set up a dedicated server</b></summary>

Put the DLL in the server's `BepInEx/plugins/` and in every player's. Launch the server once to make its config, then edit the server's copy: every 🔒 setting is pushed from there to all players and only admins can change it. The whole engine runs headless; nothing in it looks for a local player.

</details>

<details>
<summary>🐛 <b>Read the log when something is wrong</b></summary>

A healthy launch says it in two lines:

```
[SoM/VanillaBind] {{gen capabilities}}/{{gen capabilities}} vanilla capabilities bound, every gate open. Patch layer clear to install.
[SoM/Patches] {{gen patches}} applied, none failed. id=wubarrk.shadowsofmidgard
```

If a game update moves something the mod needs, those lines change and the **full table prints by itself**. {{key ShowPatchSaga}} prints it on a healthy launch too.

- **READ-ONLY mode:** something the perception layer needs did not bind, so the mod installed nothing and the game runs vanilla. The table names the member that changed.
- **DEGRADED:** something failed after start-up. The mod hands perception back to vanilla rather than guessing.

Both are planned outcomes, not crashes. When anything fails, the game falls back to vanilla.

</details>

---

{{rune ᚷ | MULTIPLAYER | THE SERVER'S RULES | 1f4e79}}

| Works on its own | Decided by the server | Yours alone |
|---|---|---|
| single player and dedicated servers, no extra setup | every sense, threshold, range and sneak-speed setting, pushed on connect and whenever an admin changes one, no restart | where your eye and bar sit, and your debug logging |

> ⚠️ **Everyone runs it.** Install on the server and every player, same version. The stealth stats ({{key TelemetryExport}}) are written by the server, for a Discord bot or anything else that reads JSON.

---

{{rune ᛗ | COMPATIBILITY | LIVING TOGETHER | 2e5e3a}}

| Mod | How it gets on |
|---|---|
| ✅ **Armour mods** | sorted automatically; set {{key RebuildArmorData}} once after installing one |
| ✅ **Creature mods** | anything built on the game's monster or animal AI is picked up automatically; any other AI gets the senses and nothing touches its behaviour |
| ✅ **SNEAKer, ThunderFeet** | sneak speeds add up cleanly; with SNEAKer installed this mod's sneak bonus switches itself off |
| ⚠️ **Other AI mods** | Shadows of Midgard yields on priority and never forces an answer. If something clashes, turn on {{key ShowPatchSaga}} to see exactly what it installed |

<details>
<summary>🔌 <b>For mod authors</b> — the frozen API</summary>

These names, signatures and meanings do not change between releases. The full guide ships in the zip as `MIGRATION-for-mod-authors.md`.

**Exempt a creature.** Set the ZDO key `SoMStealthExempt` to `1` and the mod leaves it to vanilla; every patch checks the flag.

```csharp
nview.GetZDO().Set("SoMStealthExempt".GetStableHashCode(), 1);   // owner-side
bool exempt = ShadowsOfMidgard.StealthExemption.IsExempt(character);
```

**Read what it knows.** `SoMInterop` gives a creature's detection state without reflection. The `SoM_Ack` key tells "says unaware" apart from "never reached this creature". `AwarenessSystem.GetData(Character)` keeps its 1.x signature and never returns null.

**Per-creature directives.** ZDO keys tune one creature: sense-range multiplier, force alert, ignore line of sight, or a named AI profile.

**Patching alongside it.** Harmony id `wubarrk.shadowsofmidgard`, unchanged since 1.0. The sense patches are prefix-only, at `Priority.Low`, and honour `__runOriginal`: anything that wants to win by priority, wins. It does not patch `BaseAI.IsAlerted`, `MonsterAI.UpdateTarget`, `Character.Damage` or `Character.OnDamaged`.

</details>

---

{{rune ᛚ | SETTINGS | CONFIGURATION MANAGER · F1 | b8860b}}

**Configuration Manager** (`F1`) in game, or `BepInEx/config/wubarrk.shadowsofmidgard.cfg`. Synced values push live, no restart. The file migrates itself between versions and keeps a `.cfg.bak`.

<details>
<summary>🔒 <b>Server-synced</b> — set on the server</summary>

| Section | Setting | Default | Range | What it does |
|---|---|---|---|---|
| 0 - General | {{key Lock Configuration}} | **on** | on / off | **Leave it on.** Only admins change settings; off lets any player push their own to everyone |

{{gen settings_synced}}

</details>

<details>
<summary>🖥️ <b>Local to your game</b> — yours alone</summary>

{{gen settings_local}}

</details>

---

{{rune ᛟ | CREDITS | THANK YOU | 1b1b1b | c9a227 | 1b1b1b}}

**Needs:** **BepInExPack Valheim** `5.4.2360`, and nothing else: no Jotunn, no shared framework, one DLL. Install with a mod manager, or unzip into `BepInEx/plugins`, on a dedicated server too.

- **`ServerSync.cs`** by Blaxxun is compiled into the DLL for server-synced settings. It is not covered by this mod's MIT grant and stays under its author's own terms.

> 🔗 Also by me: **TortalPortal** · **Mists of Avalor** · **StackIT** · **Fatty** · **LetItGrow** · **AwayFromHome** · **Njord** · **Dvergr Allies** · **Runic**

*Made by Wubarrk, [ravenirongames.com](https://ravenirongames.com/). Bug reports and suggestions genuinely wanted on [Discord](https://discord.gg/GTTCnGS6Ym).* **License:** MIT: use it, change it, share it, sell it; keep the copyright notice. Full text in `LICENSE.md`.

<details>
<summary>ᛟ <b>The runes on this page</b> — every banner is sealed with one</summary>

{{runes}}

</details>
