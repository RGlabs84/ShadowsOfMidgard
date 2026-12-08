<!-- README schema v3 -->
<!-- README schema v3.1 -->
# 🌙 Shadows of Midgard

![ᛈ SHADOWS OF MIDGARD · A STEALTH ENGINE FOR VALHEIM](https://img.shields.io/badge/SHADOWS_OF_MIDGARD-A_STEALTH_ENGINE_FOR_VALHEIM-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxVjEzTTMgMUw2IDRMOSAxTTMgMTNMNiAxMEw5IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)
![VERSION · 2.1.1](https://img.shields.io/badge/VERSION-2.1.1-8b1e1e?style=for-the-badge&labelColor=1b1b1b)
![SERVER & CLIENT · THE SERVER DECIDES](https://img.shields.io/badge/SERVER_%26_CLIENT-THE_SERVER_DECIDES-1f4e79?style=for-the-badge&labelColor=1b1b1b)

| 👁️ **120°** | 🤫 **−60%** | 🐾 **+3 m/s** | 👥 **per player** |
|:-:|:-:|:-:|:-:|
| view cone, blind spot behind | noise when crouched | sneak speed at Sneak 100 | every player tracked apart |

> *"You think the dark hides you. The dark hides nothing; it only makes them work for it. Step off the gravel. Wait for dark. Let the rain do the rest, and the draugr will walk past close enough to touch."*

### Creatures that see, hear, remember and doubt, one player at a time.

Shadows of Midgard replaces Valheim's perception with one you can reason about. A creature has a vision cone with a real blind spot behind it, casts a real line-of-sight ray against the same layers the game uses, and hears you at a distance set by what you wear and how fast you move. It remembers where it last saw you, goes and looks, and gives up. And it does all of that **per player**: it can be hunting your friend and not know you are crouched two metres away.

It does not fight the game's AI. It answers the questions vanilla already asks, *can I see this, can I hear this*, and lets vanilla decide what to do about the answer.

---

![ᛞ NEW IN 2.1.1 · CREATURES CALL THEIR OWN KIND](https://img.shields.io/badge/NEW_IN_2.1.1-CREATURES_CALL_THEIR_OWN_KIND-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAyVjEyTDkgMlYxMkwxIDIiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2JmODM4MyIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

**A call for help now goes to the caller's own kind, not to everything nearby.** In 2.1.0 a Neck called boars, bears and greydwarfs. A player reported it, and it is fixed.

| Question | Answer |
|---|---|
| 📣 **Who answers** | the caller's family: a Neck calls Necks; a Greydwarf calls Greydwarfs, Brutes and Shamans; a Fuling calls its shamans and berserkers |
| 🐗 **Another species nearby** | has a **10%** chance to hear the commotion and come too (`OtherSpeciesCallChance`), rolled once per minute of fighting, not once per shout |
| 🧍 **None of its kind in range** | it does not call at all |
| 🔧 **The switch** | `EnableCallForHelp` off = no creature ever calls for help |

🔹 Both settings are server-synced: the server and its admins decide · 🔹 Sneak speed from 2.1.0 is unchanged · 🔹 **Update together:** server and every client run 2.1.1

---

![ᚾ BEFORE YOU INSTALL · READ THIS](https://img.shields.io/badge/BEFORE_YOU_INSTALL-READ_THIS-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTIgNUw4IDkiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2Q3YmM3OCIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

| | If… | Then… |
|---|---|---|
| 🤝 | you play on a **server** | install it on the server **and** every player. A player without it cannot join: a client that judges sight differently is playing a different game. |
| 🎽 | it is your **first launch** | it sorts every wearable item in the game by weight and material and writes `BepInEx/config/SoM_ArmorData.json`. That takes a moment, once. |
| 🔒 | you run a **server** | leave `Lock Configuration` on. Off lets any player push their own settings to everyone. |
| 🔄 | you **update** from an older version | your settings carry over; the file migrates itself and keeps a `.cfg.bak`. What changed is in the CHANGELOG. |
| 🐾 | you also run **SNEAKer** | nothing to do: this mod's sneak bonus switches itself off. |

---

![ᚲ I · LIGHT, SHADOW AND COVER](https://img.shields.io/badge/I-LIGHT%2C_SHADOW_AND_COVER-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNOCAyTDMgN0w4IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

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

![ᚺ II · NOISE AND ARMOUR](https://img.shields.io/badge/II-NOISE_AND_ARMOUR-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxVjEzTTggMVYxM00yIDVMOCA5IiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Moving makes noise, and so does what you wear.**

| What | How it counts |
|---|---|
| 🏃 **Speed** | noise rises with how fast you are actually moving; walking is not sprinting |
| ⚒️ **Armour** | plate is loud and easy to see; leather and cloth barely register |
| 🧎 **Crouching** | takes off **−60%** |
| 🌧️ **Weather** | rain, snow and mist mask a share of what is left |
| 🧱 **Walls** | do not stop sound: a creature that cannot see you can still hear you clank past in iron |

<details>
<summary>📖 <b>Read the saga</b> — the armour file, and fixing a wrong guess</summary>

Every wearable item is sorted on first launch by weight and material into a **file you can edit**, `BepInEx/config/SoM_ArmorData.json`. Modded armour is picked up the same way.

The sorting reads item names, and names mislead: a modded chest called `Werewolfmail` does not match the `wolf` keyword, because matching is by whole word. Open the file, find the item, fix `Weight`, `Material` or `Camo`, and add `"Protected": true`. That makes your answer permanent: it survives a rebuild, a migration and every update.

After installing an armour mod, set `RebuildArmorData` on and launch once. It backs the file up, rebuilds it, keeps every `Protected` entry and switches itself back off.

</details>

---

![ᛇ III · THE HUNT](https://img.shields.io/badge/III-THE_HUNT-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTUgMUw4IDRNNSAxM0wyIDEwIiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**A creature looks, can be blocked, remembers, and gives up.**

| What | How it works |
|---|---|
| 👁️ **The cone** | **120°** by default, with a real blind spot behind a creature that has not noticed you |
| 🚪 **Line of sight** | cast against the same layers vanilla uses: a shut door works, a rock works, and keeps working after it has seen you |
| 🌫️ **Mist** | blocks sight, except for creatures that see through it |
| 🪜 **Four rungs** | **Unaware → Suspicious → Alerted → Engaged**, rising fast when seen and falling slowly, so one glimpse does not commit a mob and one rock does not end a chase |
| 🔎 **Memory** | it walks to where it last sensed you, searches at a slower pace, then gives up on a timer |
| 📣 **Allies** | an alerted creature calls its own kind within 30 m (a Greydwarf calls Brutes and Shamans too); they come to where the one it is hunting was, search, and give up if they find nobody. Another species nearby has a **10%** chance to hear it and come as well |
| 🩸 **Hurt** | badly hurt creatures may break off and retreat; bosses never do |
| 👥 **Per player** | one track per nearby player: Engaged with one, Unaware of another. Dying does not wipe what it knows about you |

<details>
<summary>📖 <b>Read the saga</b> — fights in the dark, and the animals</summary>

**The blind spot is for sneaking, not fighting.** Once a creature is alerted to you it sees all round, as vanilla creatures do, so stepping past its shoulder in a fight does not make you vanish. A creature that is fighting you sees you within `CloseQuartersRange` whatever the light: darkness hides you from the hunt, not from the fight. Walls and shut doors still work at any range.

**Animals count too.** Deer, hares, chickens, boar piglets, wolf cubs and lox calves get the same senses as everything else, so a crouched, hidden player can walk up on a deer instead of watching the meadow scatter. What they do with it stays vanilla's: they flee or they do not. One thing is fixed: vanilla keeps an alarmed animal running for four seconds after it has lost you, with no sight check at all. Break cover properly and it settles on the spot. An animal you *hit* has not lost you, and is left alone.

**Backstabs.** The game pays the backstab bonus only on a creature that is not alerted. Shadows of Midgard drives the game's own alert state rather than faking it, so a backstab lands exactly when it should.

</details>

---

![ᚱ IV · SNEAK SPEED](https://img.shields.io/badge/IV-SNEAK_SPEED-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNEwzIDdMOCAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOWJhNWIyIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**The more you sneak, the faster you can do it.**

| Sneak skill | Sneak speed |
|---|---|
| 0 | the game's own |
| 50 | half of `MaxSneakSpeedBonus` on top |
| 100 | **+3 m/s** on top |
| over-encumbered | the game's own, at any level |

<details>
<summary>📖 <b>Read the saga</b> — how it sits beside SNEAKer and ThunderFeet</summary>

The bonus is added to the sneak speed at the moment the game reads it. Nothing is written to your character, so it cannot get stuck, and other mods that change walking speed the same way (SNEAKer, ThunderFeet's surface speeds) all add up cleanly, in any load order.

With SNEAKer installed and switched on, `StepAsideForSNEAKer` (on by default) leaves sneak speed to SNEAKer and this mod adds nothing. Switch SNEAKer off in its own config and this mod gives the bonus instead. Turn `StepAsideForSNEAKer` off and both bonuses add up.

Faster is louder: noise follows your real speed, so a quick sneak at level 100 is easier to hear than a slow one.

</details>

---

![ᚨ V · THE EYE AND THE BAR](https://img.shields.io/badge/V-THE_EYE_AND_THE_BAR-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTTMgMUw4IDVNMyA1TDggOSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOWJhNWIyIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Two widgets inside Valheim's own HUD.**

| Widget | What it shows |
|---|---|
| 👁️ **The eye** | its colour is how aware the world is *of you*: blue is unnoticed, dark red and pulsing means something has you. Its size is how visible you are right now |
| 📶 **The bar** | how much noise you are making |
| 🖱️ **Move them** | drag either one while a menu is open; the spot is remembered. Turn `AllowDrag` off to lock them |
| 🫥 **Out of the way** | they scale and hide with the HUD, and never block or swallow a click |

---

![ᛃ THE LEDGER · THE NUMBERS OUT OF THE BOX](https://img.shields.io/badge/THE_LEDGER-THE_NUMBERS_OUT_OF_THE_BOX-3d3d3d?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNCAyTDEgNUw0IDhNNiA2TDkgOUw2IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiM5NDk0OTQiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

| | Out of the box | |
|---|:-:|---|
| 👁️ View cone of an unaware creature | **120°** | behind it is a real blind spot; once alerted it sees all round |
| 🔭 Furthest it can see you | **40 m** | less in rain, snow, fog, shade and the dark |
| 👂 Furthest it can hear you | **25 m** | through walls; crouching and weather cut it |
| 🤫 Noise when crouched | **−60%** | before weather takes its share |
| ⚔️ Close-quarters sight | **4 m** | a creature fighting you sees you this close in any light |
| 🔎 Search, then give up | **5 s / 8 s** | at your last known position |
| 📣 Another species answers a call | **10%** | the caller's own kind always answers; rolled once per minute of fighting |
| 🐾 Sneak speed at Sneak 100 | **+3 m/s** | on top of the game's own; no bonus when over-encumbered |
| 👥 Players one creature tracks | **10** | each with its own detection and memory |

---

![ᚠ THE TOOLBOX · QUICK START · HOW-TO](https://img.shields.io/badge/THE_TOOLBOX-QUICK_START_%C2%B7_HOW--TO-1b1b1b?style=for-the-badge&labelColor=8b1e1e&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTTMgNUw4IDFNMyA5TDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZThjMzVhIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**First ten minutes:** install it on the server and every player → launch once (the armour file is written) → wait for dark → crouch → go and look at a greydwarf. The eye tells you how you are doing.

<details>
<summary>🥷 <b>Actually sneak past something</b></summary>

Roughly in order of how much they matter:

- **Get off the metal.** Heavy gear shows you more than daylight does, and plate is loud too.
- **Crouch.** It cuts noise by −60% and hides you on top. The more you sneak, the faster you can do it.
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
[SoM/VanillaBind] 31/31 vanilla capabilities bound, every gate open. Patch layer clear to install.
[SoM/Patches] 12 applied, none failed. id=wubarrk.shadowsofmidgard
```

If a game update moves something the mod needs, those lines change and the **full table prints by itself**. `ShowPatchSaga` prints it on a healthy launch too.

- **READ-ONLY mode:** something the perception layer needs did not bind, so the mod installed nothing and the game runs vanilla. The table names the member that changed.
- **DEGRADED:** something failed after start-up. The mod hands perception back to vanilla rather than guessing.

Both are planned outcomes, not crashes. When anything fails, the game falls back to vanilla.

</details>

---

![ᚷ MULTIPLAYER · THE SERVER'S RULES](https://img.shields.io/badge/MULTIPLAYER-THE_SERVER%27S_RULES-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxTDkgMTNNOSAxTDEgMTMiIGZpbGw9Im5vbmUiIHN0cm9rZT0iIzgzOWRiNSIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D)

| Works on its own | Decided by the server | Yours alone |
|---|---|---|
| single player and dedicated servers, no extra setup | every sense, threshold, range and sneak-speed setting, pushed on connect and whenever an admin changes one, no restart | where your eye and bar sit, and your debug logging |

> ⚠️ **Everyone runs it.** Install on the server and every player, same version. The stealth stats (`TelemetryExport`) are written by the server, for a Discord bot or anything else that reads JSON.

---

![ᛗ COMPATIBILITY · LIVING TOGETHER](https://img.shields.io/badge/COMPATIBILITY-LIVING_TOGETHER-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxM1YxTDkgN005IDEzVjFMMSA3IiBmaWxsPSJub25lIiBzdHJva2U9IiM4Y2E2OTIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

| Mod | How it gets on |
|---|---|
| ✅ **Armour mods** | sorted automatically; set `RebuildArmorData` once after installing one |
| ✅ **Creature mods** | anything built on the game's monster or animal AI is picked up automatically; any other AI gets the senses and nothing touches its behaviour |
| ✅ **SNEAKer, ThunderFeet** | sneak speeds add up cleanly; with SNEAKer installed this mod's sneak bonus switches itself off |
| ⚠️ **Other AI mods** | Shadows of Midgard yields on priority and never forces an answer. If something clashes, turn on `ShowPatchSaga` to see exactly what it installed |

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

![ᛚ SETTINGS · CONFIGURATION MANAGER · F1](https://img.shields.io/badge/SETTINGS-CONFIGURATION_MANAGER_%C2%B7_F1-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZDdiYzc4IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B)

**Configuration Manager** (`F1`) in game, or `BepInEx/config/wubarrk.shadowsofmidgard.cfg`. Synced values push live, no restart. The file migrates itself between versions and keeps a `.cfg.bak`.

<details>
<summary>🔒 <b>Server-synced</b> — set on the server</summary>

| Section | Setting | Default | Range | What it does |
|---|---|---|---|---|
| 0 - General | `Lock Configuration` | **on** | on / off | **Leave it on.** Only admins change settings; off lets any player push their own to everyone |

| Section | Setting | Default | Range | What it does |
|---|---|---|---|---|
| 1 - Systems | `EnableStealthOverride` | **on** | on / off | **The master switch.** Off makes the mod inert and the game vanilla: the first thing to try when you suspect the mod. |
| 1 - Systems | `EnableVisibilitySystem` | **on** | on / off | light, shadow, movement, armour and weather affect how visible you are |
| 1 - Systems | `EnableNoiseSystem` | **on** | on / off | movement and armour make noise; off means nothing can hear you |
| 1 - Systems | `EnableHidingSystem` | **on** | on / off | bushes, tall grass and crouching hide you |
| 1 - Systems | `EnableCamoSystem` | **on** | on / off | gear that matches the biome hides you |
| 1 - Systems | `EnableCallForHelp` | **on** | on / off | alerted creatures call their own kind for help; off = no creature ever calls |
| 1 - Systems | `DriveAnimals` | **on** | on / off | deer, hares, chickens, piglets, cubs and calves use the stealth model too; off gives them vanilla senses |
| 1 - Systems | `TelemetryExport` | **on** | on / off | per-player stealth stats, written by the server to `config/ShadowsOfMidgard/barrkbot_stealth.json` once a minute |
| 2 - StealthBrain | `VisionThreshold` | **0.25** | 0–1 | how visible you must be to count as seen; raise it to be harder to see |
| 2 - StealthBrain | `HearingThreshold` | **0.15** | 0–1 | how loud you must be to count as heard |
| 2 - StealthBrain | `SuspicionGain` | **2.5** | 0–5 | detection gained per second while heard but not seen |
| 2 - StealthBrain | `AlertGain` | **3** | 0–5 | detection gained per second while seen |
| 2 - StealthBrain | `DetectionDecay` | **0.5** | 0–5 | detection lost per second while neither seen nor heard; slow on purpose, so one rock does not end a chase |
| 2 - StealthBrain | `SearchDuration` | **5** | 1–30 | seconds a creature searches your last known position |
| 2 - StealthBrain | `GiveUpTime` | **8** | 1–60 | seconds before it gives up and goes back to what it was doing |
| 2 - StealthBrain | `OtherSpeciesCallChance` | **10** | 0–100 | percent chance that another species within 30 m of a call for help comes too, rolled once per minute of fighting; 0 = own kind only, 100 = every creature friendly to the caller |
| 2 - StealthBrain | `SearchSpeedFactor` | **0.5** | 0.1–1 | search pace, as a fraction of the creature's own chase speed |
| 2 - StealthBrain | `FleeSpeedFactor` | **0.6** | 0.1–1 | flee pace, as a fraction of the creature's own speed |
| 2 - StealthBrain | `AlertedLosRecheckInterval` | **0.5** | 0.1–5 | how often an alerted creature re-checks line of sight; a rate limit, never a skip |
| 3 - Visibility | `LightPenalty` | **0.35** | 0–2 | how much the sun or moon adds; torches and fires are not counted |
| 3 - Visibility | `ShadowBonus` | **0.25** | 0–1 | how much standing in shadow takes off |
| 3 - Visibility | `GrassBonus` | **0.2** | 0–1 | how much crouching in grass takes off your visibility |
| 3 - Visibility | `MovementPenalty` | **0.8** | 0–3 | how much moving adds, scaled by your actual speed |
| 3 - Visibility | `ArmorVisibility` | **0.6** | 0–3 | how much heavy gear adds, times the item's classified weight |
| 3 - Visibility | `WeatherVisReduction` | **0.2** | 0–1 | how much rain or snow takes off |
| 3 - Visibility | `FogVisReduction` | **0.3** | 0–1 | how much fog takes off |
| 4 - Noise | `MovementNoise` | **0.7** | 0–3 | noise from moving, scaled by speed |
| 4 - Noise | `ArmorNoise` | **0.6** | 0–3 | noise from heavy armour, times the item's classified weight |
| 4 - Noise | `CrouchNoiseReduction` | **0.6** | 0–1 | the share of your noise crouching removes; 1 is silent |
| 4 - Noise | `WeatherNoiseReduction` | **0.4** | 0–1 | the share masked by rain, snow or mist |
| 5 - Hiding | `BushBonus` | **0.4** | 0–1 | cover from standing inside a bush, the strongest in the game |
| 5 - Hiding | `GrassBonus` | **0.25** | 0–1 | cover from crouching in tall grass (a separate term from the one in 3 - Visibility) |
| 5 - Hiding | `CrouchBonus` | **0.15** | 0–1 | cover from crouching anywhere |
| 6 - Camo | `BiomeCamo` | **0.15** | 0–1 | cover while your gear matches the biome |
| 6 - Camo | `ArmorCamo` | **0.1** | 0–1 | cover from camouflage armour: ghillie, forest, swamp, wolf, lox and the rest |
| 7 - Awareness | `SuspiciousThreshold` | **0.15** | 0–1 | detection at which it knows something is there |
| 7 - Awareness | `AlertedThreshold` | **0.4** | 0–1 | detection at which it is looking for you |
| 7 - Awareness | `EngagedThreshold` | **0.75** | 0–1 | detection at which it has you and commits |
| 8 - Detection Ranges | `MaxVisualRange` | **40** | 5–100 | the furthest a creature can see you, in metres |
| 8 - Detection Ranges | `MaxHearingRange` | **25** | 5–80 | the furthest it can hear you, in metres; walls do not stop sound |
| 8 - Detection Ranges | `VisionConeHalfAngle` | **60** | 15–180 | half the view cone of a creature not yet alerted to you; 180 removes the blind spot |
| 8 - Detection Ranges | `CloseQuartersRange` | **4** | 0–10 | metres within which a creature fighting you sees you whatever the light; walls still block; 0 = off |
| 8 - Detection Ranges | `MaxTrackedPlayersPerCreature` | **10** | 1–64 | players one creature remembers at once; the main CPU lever on a busy server |
| 10 - Sneak Speed | `SkillScaledSneakSpeed` | **on** | on / off | sneak faster as your Sneak skill rises; no bonus while over-encumbered |
| 10 - Sneak Speed | `MaxSneakSpeedBonus` | **3** | 0–5 | extra sneak speed at Sneak 100, in m/s, rising evenly from level 0 |
| 10 - Sneak Speed | `StepAsideForSNEAKer` | **on** | on / off | while SNEAKer is installed and on, leave sneak speed to it; off = both bonuses add up |

</details>

<details>
<summary>🖥️ <b>Local to your game</b> — yours alone</summary>

| Section | Setting | Default | Range | What it does |
|---|---|---|---|---|
| UI | `EnableStealthUI` | **on** | on / off | show the eye and the noise bar |
| UI | `EyePosX` | **80** | -4000–4000 | saved eye position, from the HUD's bottom-left corner |
| UI | `EyePosY` | **80** | -4000–4000 | saved eye position, from the HUD's bottom-left corner |
| UI | `NoisePosX` | **80** | -4000–4000 | saved bar position, same corner |
| UI | `NoisePosY` | **40** | -4000–4000 | saved bar position, same corner |
| UI | `AllowDrag` | **on** | on / off | drag the eye and bar while a menu is open; off locks them |
| 9 - Debug | `EnableVisionDebug` | **off** | on / off | log your own visibility and noise term by term; very loud |
| 9 - Debug | `EnableAIDebug` | **off** | on / off | log creature state changes and the reasons behind them |
| 9 - Debug | `ShowPatchSaga` | **off** | on / off | print the full start-up tables even on a healthy launch; failures always print |
| 9 - Debug | `DebugLogInterval` | **1** | 0–60 | seconds between repeated debug lines about one creature; 0 = unthrottled |
| 9 - Debug | `RebuildArmorData` | **off** | on / off | one shot: rebuild the armour file on the next launch, keeping `Protected` entries |
| 9 - Debug | `LogPerformance` | **off** | on / off | log sweep timing and budget use now and then |

</details>

---

![ᛟ CREDITS · THANK YOU](https://img.shields.io/badge/CREDITS-THANK_YOU-1b1b1b?style=for-the-badge&labelColor=c9a227&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxM0w4IDZMNSAyTDIgNkw4IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiMxYjFiMWIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D)

**Needs:** **BepInExPack Valheim** `5.4.2360`, and nothing else: no Jotunn, no shared framework, one DLL. Install with a mod manager, or unzip into `BepInEx/plugins`, on a dedicated server too.

- **`ServerSync.cs`** by Blaxxun is compiled into the DLL for server-synced settings. It is not covered by this mod's MIT grant and stays under its author's own terms.

> 🔗 Also by me: **TortalPortal** · **Mists of Avalor** · **StackIT** · **Fatty** · **LetItGrow** · **AwayFromHome** · **Njord** · **Dvergr Allies** · **Runic**

*Made by Wubarrk, [ravenirongames.com](https://ravenirongames.com/). Bug reports and suggestions genuinely wanted on [Discord](https://discord.gg/GTTCnGS6Ym).* **License:** MIT: use it, change it, share it, sell it; keep the copyright notice. Full text in `LICENSE.md`.

<details>
<summary>ᛟ <b>The runes on this page</b> — every banner is sealed with one</summary>

| Rune | Means | Seals |
|---|---|---|
| ![ᛈ Perthro](https://img.shields.io/badge/-PERTHRO-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxVjEzTTMgMUw2IDRMOSAxTTMgMTNMNiAxMEw5IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the lot cup, chance | the name: the hidden thing, the secret kept |
| ![ᛞ Dagaz](https://img.shields.io/badge/-DAGAZ-8b1e1e?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAyVjEyTDkgMlYxMkwxIDIiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2JmODM4MyIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | dawn, a new day | what is new |
| ![ᚾ Nauthiz](https://img.shields.io/badge/-NAUTHIZ-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTIgNUw4IDkiIGZpbGw9Im5vbmUiIHN0cm9rZT0iI2Q3YmM3OCIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | need, what must be | what you need to know first |
| ![ᚲ Kenaz](https://img.shields.io/badge/-KENAZ-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNOCAyTDMgN0w4IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the torch, light in the dark | light and shadow, cover and camouflage |
| ![ᚺ Hagalaz](https://img.shields.io/badge/-HAGALAZ-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxVjEzTTggMVYxM00yIDVMOCA5IiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | hail, the storm | noise, armour and weather |
| ![ᛇ Eihwaz](https://img.shields.io/badge/-EIHWAZ-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNSAxVjEzTTUgMUw4IDRNNSAxM0wyIDEwIiBmaWxsPSJub25lIiBzdHJva2U9IiM5YmE1YjIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the yew, endurance | the hunt: sight, alertness and memory |
| ![ᚱ Raidho](https://img.shields.io/badge/-RAIDHO-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNEwzIDdMOCAxMyIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOWJhNWIyIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | the ride, the road | the road: sneak speed |
| ![ᚨ Ansuz](https://img.shields.io/badge/-ANSUZ-4a5d73?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTTMgMUw4IDVNMyA1TDggOSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjOWJhNWIyIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | Odin's word, a message | the message: the eye and the bar on your HUD |
| ![ᛃ Jera](https://img.shields.io/badge/-JERA-3d3d3d?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNNCAyTDEgNUw0IDhNNiA2TDkgOUw2IDEyIiBmaWxsPSJub25lIiBzdHJva2U9IiM5NDk0OTQiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the harvest, the year's reckoning | the ledger of numbers |
| ![ᚠ Fehu](https://img.shields.io/badge/-FEHU-1b1b1b?style=for-the-badge&labelColor=8b1e1e&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTTMgNUw4IDFNMyA5TDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZThjMzVhIiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | cattle, wealth earned | the toolbox |
| ![ᚷ Gebo](https://img.shields.io/badge/-GEBO-1f4e79?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxTDkgMTNNOSAxTDEgMTMiIGZpbGw9Im5vbmUiIHN0cm9rZT0iIzgzOWRiNSIgc3Ryb2tlLXdpZHRoPSIyLjQiIHN0cm9rZS1saW5lY2FwPSJyb3VuZCIgc3Ryb2tlLWxpbmVqb2luPSJyb3VuZCIvPjwvc3ZnPg%3D%3D) | the gift, give and take | multiplayer |
| ![ᛗ Mannaz](https://img.shields.io/badge/-MANNAZ-2e5e3a?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMSAxM1YxTDkgN005IDEzVjFMMSA3IiBmaWxsPSJub25lIiBzdHJva2U9IiM4Y2E2OTIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | humankind, the folk | compatibility |
| ![ᛚ Laguz](https://img.shields.io/badge/-LAGUZ-b8860b?style=for-the-badge&labelColor=1b1b1b&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMyAxM1YxTDggNSIgZmlsbD0ibm9uZSIgc3Ryb2tlPSIjZDdiYzc4IiBzdHJva2Utd2lkdGg9IjIuNCIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIi8%2BPC9zdmc%2B) | water, the flow | the settings |
| ![ᛟ Othala](https://img.shields.io/badge/-OTHALA-1b1b1b?style=for-the-badge&labelColor=c9a227&logo=data:image/svg%2Bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9Ii0xIC0xIDEyIDE2Ij48cGF0aCBkPSJNMiAxM0w4IDZMNSAyTDIgNkw4IDEzIiBmaWxsPSJub25lIiBzdHJva2U9IiMxYjFiMWIiIHN0cm9rZS13aWR0aD0iMi40IiBzdHJva2UtbGluZWNhcD0icm91bmQiIHN0cm9rZS1saW5lam9pbj0icm91bmQiLz48L3N2Zz4%3D) | the homestead, heritage | the credits |

</details>
