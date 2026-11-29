# The BarrkBOT contract — read before renaming or reshaping anything

**BarrkBOT reads this mod's export off the server's local filesystem via its generic multi-mod
scanner. The filename and the field names below are an interface, not internal state.** Changing
either breaks a program running in another repo (`WindowsDEV/Discord-BarrkBOT`, v6) that has no way
to find out. The template for this file is `BlightedHeart/BARRKBOT_CONTRACT.md`; the scanner rules
(discovery regex, size cap, sweep cadence) are documented there and in the BarrkBOT repo.

| Path | Written by | BarrkBOT reads it as |
| :--- | :--- | :--- |
| `BepInEx/config/ShadowsOfMidgard/barrkbot_stealth.json` | `Net/MetricsExport.cs` | per-player stealth statistics for the current server session |

`config/wubarrk.ShadowsOfMidgard.cfg` is BepInEx's config file and is not part of this contract.

## The pipeline, in one paragraph

Stealth events happen on whichever peer owns the observing creature — during play that is normally
a player's client, **not** the dedicated server (the same topology fact BlightedHeart's contract
documents for kill hooks). So each client counts what only it can see (`Net/StealthMetrics.cs`):
its own player's sneak time and distance off the local pose, and detection events about any player,
counted by the peer that owns the creature. The counters ride to the server as one rarely-written
`byte[]` field (`SoM_Metrics`) on each player's own ZDO. The server delta-merges every reporter's
blob per subject (`Net/MetricsExport.cs`) and writes the file above once a minute, temp-then-rename.
The `TelemetryExport` config entry (section `1 - Systems`, server-synced, default on) switches the
whole pipeline off.

## Envelope

Top level: `generated_at` (ISO 8601 UTC, the staleness stamp), `source`
(`"Shadows of Midgard <version>"`), `schema_version` (1), `intervals.write_seconds` (60),
`session_started_at`, `counter_notes`, `players`.

**Totals are since `session_started_at` — a server restart resets them.** Deliberate: carrying
totals across restarts means parsing our own previous output back in, and a parse defect then
corrupts history silently forever (the armour store walked into that exact hole once — see the
2.0.1 changelog). BarrkBOT sweeps far more often than the server restarts and keeps its own history.

## Per-player rows

`players` is an object keyed by `Player.GetPlayerID()` (a stable per-character long — never a
ZDOID, which changes on every respawn). Each row:

| Field | Meaning |
| :--- | :--- |
| `name` | Last known character name, from the reporting peer's connection. May be `""` briefly for a player only observed by others. |
| `sneak_time_seconds` | Time spent crouched. Self-reported by that player's own client. |
| `sneak_distance_meters` | Distance covered while crouched. Unit is IN the name on purpose (the Njord `distance_sailed_meters` pattern) — this is the "sneaky steps" ask, shipped as a distance because SoM measures movement, not footfalls. |
| `times_seen` | Rising edges of a creature's sight of this player (couldn't see → can see). |
| `times_heard` | Rising edges of a creature's hearing of this player. |
| `alerts_caused` | Creatures whose alertness about this player crossed INTO Alerted. |
| `engagements` | Creatures whose alertness about this player crossed INTO Engaged. |
| `undetected_kills` | Modelled creatures this player killed while the creature's alertness about them was still at most Suspicious. |

## The never-compare rules — the part that keeps the sentences honest

1. **`times_seen`, `times_heard`, `alerts_caused` and `engagements` OVERLAP.** One approach that
   gets you seen typically also escalates the creature through Alerted into Engaged, incrementing
   up to all four. They must be presented individually and **never summed** — "detected 25 times"
   from 3+11+2+9 is the death-count-as-boss-count failure shape. The four counters are a funnel
   (perception edges → escalations), not disjoint buckets.
2. **`undetected_kills` is NOT a kill count** and must never be compared with any lifetime kill
   registry. It counts only kills of *SoM-modelled* creatures (exempt and tamed creatures never
   count), only while the mod was active, and only since the session started.
3. **A row exists only once something about that player was recorded.** An empty `players` map
   means "nothing recorded yet", never "nobody sneaks". Zero inside an existing row is a genuine
   fact ("engaged five times, never undetected-killed anything"). The two must stay distinguishable
   on the read side, always.
4. **The row count is not a headcount.** Players who have done nothing stealth-shaped have no row.

## Known imprecision, accepted, not bugs

- **`undetected_kills` counts at the killing blow on the creature-owning peer.** In multiplayer,
  the killer usually owns the creature they are fighting (ownership follows proximity), but a kill
  of a creature owned by a *different* peer is still counted — by that peer — so the count is
  complete; only the sneak-time fields are strictly self-reported.
- **Up to ~25 s of pipeline lag** (10 s client publish + 15 s server sweep) and up to 60 s of file
  lag. Events inside that window at a server crash are lost; a clean shutdown flushes.
- **One client session reports at most 16 distinct subjects** (`StealthMetrics.MaxRows`); beyond
  that, new subjects are dropped and a warning is logged once. Existing counters are unaffected.

## If you change any of this

1. **Say so in this file, in `HexiumDistrib/CHANGELOG.md`, and tell whoever works on BarrkBOT.**
2. **Prefer adding a field over renaming one.** A new field costs BarrkBOT nothing; a renamed one
   silently zeroes a feature.
3. **If you must rename, write both names for one release, then delete the old one — and never
   leave a dead file on disk.** A stale file that still parses is served as live data with zero
   errors anywhere; that is TheRavensCall's 2.4-day-stale lesson and MistsOfAvalor's lost-"maze"
   lesson, both already paid for.
4. The serializer is `MetricsExport.ComposeJson`, deliberately pure (no Unity, no clock, no
   filesystem) so it can be run in a standalone harness and its literal output validated against
   the live BarrkBOT reader before shipping. Do that when you change the shape.
