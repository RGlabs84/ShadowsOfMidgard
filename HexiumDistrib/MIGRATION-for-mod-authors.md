# Shadows of Midgard v2.0.1 — notes for mod authors

**Contract version 2.** Plugin GUID and Harmony id: `wubarrk.shadowsofmidgard` (unchanged since
1.0.0).

---

## TL;DR

**Nothing you have written against Shadows of Midgard 1.x is broken.** The public surface is frozen:
same type names, same namespace, same signatures, same semantics. Mists of Avalor and Dvergr Allies
run against 2.0.1 with zero changes.

> **One thing to be aware of if you tested against a 1.x build.** Every version before 2.0.0 was
> internal and none was ever released. Those builds compiled against a pre-publicized game assembly
> without the matching `IgnoresAccessChecksTo` attribute, so at runtime they could not read a single
> vanilla field: the registries stayed empty and every patch fell through to vanilla. If you probed
> SoM against one of those builds and concluded it was not doing anything, that is why —
> `SoMInterop.IsPresent()` answered honestly, but `SoM_Ack` was never written on any creature and
> nothing was ever simulated. 2.0.0 is the first build where any of this is observable.

What is new is that you no longer *have* to use reflection. `SoMInterop` gives you the same answers
as compiled calls, plus a few things reflection could never reach.

---

## 1. What is frozen and will not change

| Surface | Guarantee |
|---|---|
| `ShadowsOfMidgard.StealthExemption.IsExempt(Character)` | Static, returns `bool`. Means exactly "does this creature's ZDO carry `SoMStealthExempt == 1` **right now**". |
| `ShadowsOfMidgard.StealthExemption.IsExempt(BaseAI)` | Same. |
| `ShadowsOfMidgard.StealthExemption.ZDOKey` | `const string` = `"SoMStealthExempt"`. |
| `ShadowsOfMidgard.AwarenessSystem.GetData(Character)` | Never returns null, never throws — including on null input and for a creature SoM has never seen. |
| `AwarenessSystem.GetAllTrackedCharacters()`, `GetAllData()`, `Clear()`, `ClearAll()`, `HasLineOfSight(Character, Player)` | All present, all v1 signatures. |
| `AwarenessData` | Public, not sealed, all v1 field **names and types**, in v1 order. `AggressionLevel` added at the end. |
| Harmony id | `wubarrk.shadowsofmidgard`. Your `HarmonyBefore` / `HarmonyAfter` edges still resolve. |

### One important semantic clarification

`IsExempt` answers **"is the flag set"**, not **"is SoM's brain off for this creature"**. That
distinction is deliberate and load-bearing: Mists of Avalor calls it immediately after stamping the
flag, to verify its own write round-tripped through the ZDO. If it answered SoM's *resolved* opinion,
a healthy SoM that decided to run anyway — or a creature SoM has not reached yet — would read as
"the stamp did not take".

For the resolved question, use `SoMInterop.IsBrainOff(Character)`.

---

## 2. What changed underneath you (and why it is safe)

These are behaviour changes in SoM, not API changes. They matter because your mod may have been
compensating for them.

### `BaseAI.IsAlerted` is no longer patched

v1 patched it with a prefix at `int.MaxValue` and a postfix at `int.MinValue` and overrode the return
value. That neutered `Alert()` for **every** caller, including yours.

2.0.1 does not patch it at all. It drives the real `Alert()` / `SetAlerted()` instead.

**If you have a re-entrancy bracket around alert forcing** — Mists of Avalor's `SuppressAlertForce`
is the case we know about — it is now redundant. Harmless to keep, safe to delete.

### Sense patches yield instead of fighting

v1 used `int.MaxValue` prefixes **and** `int.MinValue` postfixes on `CanSeeTarget`, `CanHearTarget`
and `CanSenseTarget`, re-asserting its own answer after everyone else.

2.0.1 uses **prefix only, at `Priority.Low`, honouring `__runOriginal`**. A postfix at
`Priority.Last` with `HarmonyAfter("wubarrk.shadowsofmidgard")` now wins trivially. Anything that
wants the final say gets it.

### `Humanoid.StartAttack` gate narrowed

v1 blocked the attack when the creature had no `MonsterAI`. That silently disarmed every non-
`MonsterAI` attacker. 2.0.1 returns "no opinion" there and lets vanilla decide.

### The damage patches are gone

`Character.Damage(HitData)` and `Character.OnDamaged(HitData)` are no longer patched at all. SoM
subscribes to `Character.m_onDamaged` from a `BaseAI.Awake` postfix — where vanilla itself subscribes.

---

## 3. The new interop surface

`ShadowsOfMidgard.SoMInterop`, all static, all null-safe, none throwing.

### Presence and health

```csharp
SoMInterop.IsPresent()          // true
SoMInterop.GetContractVersion() // 2
SoMInterop.GetModVersion()      // "2.0.1"
SoMInterop.IsActive()           // SoM is simulating
SoMInterop.IsDegraded()         // a capability failed to bind; SoM is read-only
SoMInterop.GetDegradedReason()  // why
```

`IsDegraded()` is worth checking. If Valheim changes underneath us, SoM stays loaded and answers
honestly rather than disappearing.

### Reading a creature

```csharp
int   alert = SoMInterop.GetCreatureAlertness(c); // -1 unknown, 0..3 Unaware..Engaged
float det   = SoMInterop.GetCreatureDetection(c); // -1 unknown, else 0..1
bool  off   = SoMInterop.IsBrainOff(c);           // exempt, or SoM otherwise not driving it
bool  ours  = SoMInterop.IsDriving(c);            // SoM holds an opinion about this creature
```

### Reading a creature's view of one specific player

This is the part reflection could not reach in 1.x, because 1.x had no per-player dimension at all.

```csharp
long id = SoMInterop.GetPlayerId(player);   // the stable long key. 0 = unusable

if (SoMInterop.IsTracking(creature, id))
{
    float detection = SoMInterop.GetTrackDetection(creature, id);
    int   rung      = SoMInterop.GetTrackAlertness(creature, id);
    int   canSee    = SoMInterop.GetTrackCanSee(creature, id);   // -1 unknown, 0 no, 1 yes
    float since     = SoMInterop.GetTrackTimeSinceSeen(creature, id);
}
```

Tri-state ints are `-1` unknown / `0` no / `1` yes. **Always handle `-1`** — it means SoM has not
measured that pair, which is different from measuring "no".

> ⚠️ **Never use `ZDOID` as a player identity.** It changes on every respawn. Use
> `SoMInterop.GetPlayerId(Player)`, which wraps `Player.GetPlayerID()` with the null traps handled.

### Verifying SoM reached a creature

```csharp
if (SoMInterop.HasAcknowledged(creature)) { /* SoM resolved this creature at contract >= 2 */ }
```

`SoM_Ack` is written owner-side, once per creature. It is a reflection-free proof that SoM saw the
creature — as opposed to merely being installed.

Three states, and the middle one is the reason this key exists:

| Result | Meaning |
| :--- | :--- |
| `HasAcknowledged() == true` | SoM reached this creature and is simulating it. Its answers mean what they say. |
| `false`, `IsPresent() == true` | SoM is loaded but has not reached this creature — not yet registered, exempt, owned by another peer, or degraded. **"Unaware" here is an absence of information, not a measurement.** |
| `IsPresent() == false` | SoM is not installed. |

**If you tested against a pre-2.0.0 build, you will have only ever seen the middle row.** The ack was
never written on any creature in any of those builds — the replication seam called only the digest
half of the write and skipped the acknowledgement entirely. Re-test against 2.0.1 before concluding
anything about your integration.

---

## 4. Per-creature directives

Set these on a creature's ZDO to steer SoM for that creature alone. Owner-side, absolute
assignment.

| Key | Type | Effect |
|---|---|---|
| `SoMStealthExempt` | `int` | `1` = SoM does not simulate this creature at all. `0` or absent = normal. |
| `SoM_ForceAlert` | `int` | `1` = the creature is treated as alerted regardless of detection. |
| `SoM_IgnoreLoS` | `int` | `1` = skip the line-of-sight requirement. The **only** thing that skips the LOS cast. |
| `SoM_SenseRangeMul` | `float` | Multiplies both sight and hearing range. Sanitised into a safe band. |
| `SoM_Profile` | `string` | Apply a named AI profile. |

Write them through the helpers rather than by hand — they handle the hashing, the owner check and the
sanitising:

```csharp
SoMInterop.SetExempt(creature, true);
SoMInterop.SetSenseRangeMul(creature, 1.5f);
SoMInterop.SetForceAlert(creature, true);
SoMInterop.ClearExempt(creature);
```

### Built-in profiles

`sentinel`, `hunter`, `ambusher`, `oblivious`, `mistwalker`.

Query at runtime rather than hardcoding:

```csharp
string[] profiles = SoMInterop.SupportedProfiles();
bool ok = SoMInterop.Supports("mistwalker");
```

`Supports(string)` accepts a key name **or** a profile name, so one call feature-detects either.

> **`SoM_Profile` may only ever grant mist vision, never revoke it.** A profile that could revoke it
> would let SoM perceive *less* than vanilla in one direction while hiding a vanilla behaviour in the
> other.

---

## 5. Migration paths

### Mists of Avalor

**Required: nothing.** Optional simplifications:

1. **Delete the reflection probe.** You resolve `ShadowsOfMidgard.StealthExemption` via
   `AccessTools.TypeByName` and invoke `IsExempt` with `Invoke(null, ...)`. That still works and
   always will. If you would rather take a hard reference, the call is now just
   `StealthExemption.IsExempt(character)`.
2. **Delete `SuppressAlertForce`.** SoM no longer patches `IsAlerted`, so there is no re-entrancy to
   bracket.
3. **Replace your `AwarenessData` reflection with `SoMInterop`.** `AwarenessData` is still populated
   and still frozen, but it is a per-creature projection — `SoMInterop.GetTrackAlertness(creature,
   playerId)` answers the per-player question directly.
4. **Keep your patch ordering attributes.** They still resolve, and our sense prefixes at
   `Priority.Low` no longer contend with your `Priority.First` prefix or your `Priority.Last`
   postfix.

### Dvergr Allies

**Required: nothing.** You write `SoMStealthExempt` as `1` for ally prefabs and an explicit `0` for
wild Dvergr. Both still mean exactly what they meant: the test is `== 1` against a default of `0`,
never an existence check, so "present and 0" remains "not exempt".

Optionally swap the raw ZDO writes for `SoMInterop.SetExempt(creature, bool)`.

---

## 6. Coexistence rules we hold ourselves to

1. Every prefix takes `bool __runOriginal` and returns immediately, touching nothing, when it is
   `false`.
2. Prefix priority is `Priority.Low`. Anything that wants to win by priority alone, wins.
3. **No postfixes on sensing methods.** We cede the final say.
4. "No opinion" always means the original runs. There is no path where SoM skips the original and
   writes a value it is not confident about.
5. Explicit argument-type arrays on every patch target. No `PatchAll`.

We do **not** patch: `BaseAI.IsAlerted`, `MonsterAI.UpdateTarget`, `MonsterAI.FindEnemy`,
`Character.Damage`, `Character.OnDamaged`.

We **do** patch, and this is the complete list — ten, verifiable against your own log by setting
`ShowPatchSaga`:

| Target | Kind | Why |
| :--- | :--- | :--- |
| `BaseAI.CanSeeTarget(Character)` | prefix | perception |
| `BaseAI.CanHearTarget(Character)` | prefix | perception |
| `BaseAI.CanSenseTarget(Character)` | prefix | perception |
| `MonsterAI.UpdateAI(float)` | postfix | applies the decision through vanilla's own AI tick |
| `AnimalAI.UpdateAI(float)` | prefix | **new in 2.0.1.** Clears `m_target` when SoM is confident the animal has lost the player. Only ever clears — it never assigns a target. Never skips the original. |
| `Humanoid.StartAttack(Character, bool)` | prefix | the narrow attack gate |
| `Character.SetMoveDir(Vector3)` | prefix | search-pace scaling |
| `BaseAI.Awake()` | postfix | registration + damage subscription |
| `BaseAI.OnDestroy()` | prefix | deregistration |
| `Player.OnSpawned(bool)` | postfix | roster latency + armour classification trigger |
| `ZNetScene.Awake()` | postfix | armour classification trigger (early) |

The three sense prefixes install as an **atomic group** — all three or none. A partial install would
leave `FindEnemy` acquiring targets on one perception model while `UpdateTarget` retained them on
another, for the same creature in the same frame.

The last two touch no creature and no perception; they exist only to tell the armour classifier that
the item database is ready.

---

## 7. Scope — and what changed in 2.0.1

**`AnimalAI` is supported as of 2.0.1.** It was out of scope through 2.0.0; if you tested against
that build and concluded SoM ignores wildlife, that was true and is no longer.

What changed is a single condition in the creature registry. `AnimalAI` is a sibling of `MonsterAI`,
not a subclass, but both derive from `BaseAI` — and SoM's three sense prefixes patch `BaseAI`, which
`AnimalAI` routes through twice per tick (once inside `FindEnemy` to acquire a target, once directly
to retain it and alert). Those prefixes were firing for animals all along and answering "no opinion"
for the single reason that no registry record existed. Admitting the creature is the whole feature.

**What an animal gets:** the full sensing model — visibility, noise, hiding, camouflage, the
detection ramp, the line-of-sight cast, a per-player track, and a `SoM_Ack` write like any other
creature. `AwarenessSystem.GetData` answers for one exactly as it does for a monster.

**What an animal does not get:** the behaviour layer. No target hand-off, no ally call, no attack
gate, no search pacing. `AnimalAI` has no `m_targetCreature`, does not override
`GetTargetCreature()` — so it inherits `BaseAI`'s `return null` and will report no target in every
state — and has no group behaviour to drive. The one intervention is described in the patch table
above.

**A `BaseAI` subclass that is neither** — yours, if you wrote one — is now **admitted and driven by
sensing alone.** It gets the perception model; nothing in SoM touches its behaviour, because SoM has
no idea what its behaviour is. If that is not what you want, set `SoMStealthExempt` on it as before;
that flag still means exactly what it always meant and is still checked first.

**The off switch** is `DriveAnimals` in section `1 - Systems` (default on, server-synced). Off, an
`AnimalAI` is refused registration exactly as it was in 2.0.0.

---

## Questions

[Discord](https://discord.gg/GTTCnGS6Ym)
