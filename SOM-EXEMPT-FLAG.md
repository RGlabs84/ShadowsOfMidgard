# Opting a creature out of Shadows of Midgard

**The flag:** set the int ZDO key `SoMStealthExempt` to `1` on a creature's ZDO and Shadows of
Midgard will not simulate that creature at all — it keeps vanilla AI and vanilla perception.

This key is **frozen public API** (contract v1, unchanged since the first release). It will never be
renamed, moved, or reinterpreted.

---

## Writing it — no reference to SoM required

You do not need an assembly reference, a soft dependency, or reflection. Write the key as a bare
string literal from the creature's **owner**:

```csharp
ZDO zdo = character.m_nview?.GetZDO();   // or however you reach the creature's ZDO
if (zdo != null && zdo.IsOwner())
    zdo.Set("SoMStealthExempt", 1);      // int overload — 1 = exempt
```

If SoM is not installed, the key is inert: one small int on the ZDO, nothing reads it, nothing
breaks. Safe to write unconditionally.

### The semantics, precisely

| ZDO state | Meaning to SoM |
|---|---|
| `SoMStealthExempt == 1` | Exempt. SoM does not simulate this creature. |
| `SoMStealthExempt == 0` | **Not** exempt — an explicit opt-in to normal SoM behaviour. |
| Key absent | Not exempt (default). |

The test is `== 1` against a default of `0`, **never** an existence check. That means an explicit
`0` is a valid and meaningful write — for example, stamping `0` on wild variants and `1` on your
tamed/ally prefabs of the same creature.

Write it **owner-side** and as an absolute assignment. Don't toggle it every frame; stamp it once
when you spawn/claim the creature (or when ownership changes, if you care about that edge).

---

## Optional helpers, if you do reference SoM

All static, all null-safe, none of them throw:

```csharp
// Write through SoM (handles hashing + owner check):
SoMInterop.SetExempt(character, true);
SoMInterop.ClearExempt(character);       // removes the key entirely

// Verify your write round-tripped through the ZDO:
bool stamped = StealthExemption.IsExempt(character);

// The key name as a const, if you'd rather not repeat the literal:
string key = StealthExemption.ZDOKey;    // "SoMStealthExempt"
```

One subtlety worth knowing: `StealthExemption.IsExempt` answers **"is the flag set on the ZDO right
now"** — a live read, deliberately, so you can verify your own write the instant it lands. It does
*not* mean "SoM's brain is off for this creature"; for that resolved question use
`SoMInterop.IsBrainOff(character)`.

Via reflection (no compile-time reference), the same check is:
`AccessTools.TypeByName("ShadowsOfMidgard.StealthExemption")`, then invoke the static
`IsExempt(Character)` and cast the result to `bool`.

---

## Beyond the on/off switch

If exempting is too blunt, SoM has finer per-creature directives (`SoM_ForceAlert`,
`SoM_IgnoreLoS`, `SoM_SenseRangeMul`, `SoM_Profile`) — see *MIGRATION-for-mod-authors.md* in the
package, or ask in the [Discord](https://discord.gg/GTTCnGS6Ym).
