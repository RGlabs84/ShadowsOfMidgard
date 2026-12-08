using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Single gate for all SoM debug output.
    ///
    /// THE PROBLEM IT SOLVES. A debug build once emitted 65k lines in one session, almost all
    /// of it the same AI re-reporting an unchanged state every frame. What is actually useful is
    /// the transition timeline, so everything here logs on *change* always, and otherwise falls
    /// back to a heartbeat capped at SOMConfig.DebugLogInterval per (object, message type) pair.
    /// Slots are per message type, so one creature's detection line and its movement line
    /// throttle independently.
    ///
    /// THE PROBLEM v1 STILL HAD, AND WHY THIS API LOOKS THE WAY IT DOES. Every v1 call site read
    ///
    ///     StealthDebugger.LogPlayerSensing(p, SLOT_VISIBILITY, "Visibility",
    ///         $"vis={vis:F2} (light={light:F2} shadow={shadow:F2} ...)");
    ///
    /// The interpolated string is an ARGUMENT. C# evaluates it at the call site, before the
    /// method gets a chance to check whether debugging is even on. On net472 there is no
    /// DefaultInterpolatedStringHandler, so $"..." lowers to string.Format(string, object[]) and
    /// every float is boxed. That was measured at roughly 46 allocations per AI-evaluation -
    /// about 14k allocations a second at 5 evaluations a frame - all of it discarded, all of it
    /// with debug switched OFF. Guarding the log WRITE is not enough; the string BUILDING is the
    /// cost.
    ///
    /// So no method here takes pre-formatted text. Callers pass values - floats, enums, bools,
    /// object references - and the formatting happens inside, after the early-out. Passing a
    /// float costs a register. The one deliberate exception is <see cref="LogCombatBlock"/>,
    /// whose reason must be a compile-time literal, and the <see cref="WantAI"/>/<see cref="Emit"/>
    /// pair, which exists for messages whose text only the caller can compose and which is
    /// explicitly a two-phase gate-then-build.
    /// </summary>
    public static class StealthDebugger
    {
        // =====================================================================
        // MESSAGE-TYPE DISCRIMINATORS
        // =====================================================================
        // Values are frozen at v1's numbering so ported call sites keep meaning the same thing,
        // and because a slot number can end up in a saved log that someone later greps. v1 kept
        // 0-6 private and 7-10 public; all are public now, since a new call site in another work
        // package needs to name the slot it belongs to. Additions go on the end only.

        public const int SLOT_DETECTION = 0;
        public const int SLOT_COMBAT = 1;
        public const int SLOT_UPDATE_AI = 2;
        public const int SLOT_COMBAT_BLOCK = 3;
        public const int SLOT_TARGET = 4;
        public const int SLOT_MOVEMENT = 5;
        public const int SLOT_ALLY_CALL = 6;

        // Player-global sensing, keyed on the player instead of an AI - these values are the
        // same no matter how many creatures are looking, so throttling them per observer would
        // print the identical line once per creature.
        public const int SLOT_VISIBILITY = 7;
        public const int SLOT_NOISE = 8;
        public const int SLOT_HIDING = 9;
        public const int SLOT_CAMO = 10;

        /// <summary>New in v2: line-of-sight results, including which endpoint pair was cast.</summary>
        public const int SLOT_LOS = 11;

        /// <summary>
        /// Passed as the transition discriminator when a message type has no meaningful state -
        /// heartbeat only. int.MinValue rather than 0 because 0 is a perfectly ordinary enum
        /// value and would make "Unaware" indistinguishable from "no state".
        /// </summary>
        public const int NoState = int.MinValue;

        // =====================================================================
        // THROTTLE STATE
        // =====================================================================

        private struct ThrottleKey
        {
            public readonly int InstanceId;
            public readonly int Slot;

            public ThrottleKey(int instanceId, int slot)
            {
                InstanceId = instanceId;
                Slot = slot;
            }

            public override bool Equals(object obj)
            {
                if (obj is ThrottleKey other)
                    return InstanceId == other.InstanceId && Slot == other.Slot;
                return false;
            }

            public override int GetHashCode()
            {
                unchecked { return (InstanceId * 397) ^ Slot; }
            }
        }

        // One entry per key rather than v1's two parallel dictionaries: one lookup instead of
        // two, and Prune only has to walk one map. Code and State are alternative transition
        // discriminators - a given slot uses one or the other consistently.
        private struct Entry
        {
            public float Time;
            public int Code;
            public string State;
        }

        private static readonly Dictionary<ThrottleKey, Entry> _throttle = new Dictionary<ThrottleKey, Entry>(64);

        // Reused across prunes. v1 allocated a fresh List every 30 s; the list is tiny but it is
        // also completely avoidable, and this class exists to not allocate.
        private static readonly List<ThrottleKey> _pruneBuffer = new List<ThrottleKey>();

        private static float _lastPruneTime;
        private const float PRUNE_INTERVAL = 30f;
        private const float PRUNE_STALE_AFTER = 60f;

        // =====================================================================
        // ENABLE GATES
        // =====================================================================
        // SOMConfig's entries are null until config Init runs, and a patch can fire before that
        // on a fast load, so every read is null-guarded and defaults to OFF.

        /// <summary>
        /// Both toggles must be on for AI logging - v1's behaviour, kept deliberately.
        /// DebugVision is the master switch; DebugAI adds the per-creature firehose on top of it.
        /// </summary>
        public static bool AIDebugEnabled =>
            SOMConfig.DebugVision != null && SOMConfig.DebugVision.Value &&
            SOMConfig.DebugAI != null && SOMConfig.DebugAI.Value;

        /// <summary>Master debug switch, also the gate for the player-global sensing lines.</summary>
        public static bool VisionDebugEnabled =>
            SOMConfig.DebugVision != null && SOMConfig.DebugVision.Value;

        private static float Interval =>
            SOMConfig.DebugLogInterval != null ? Mathf.Max(0f, SOMConfig.DebugLogInterval.Value) : 1f;

        // =====================================================================
        // TWO-PHASE API FOR CALLER-COMPOSED TEXT
        // =====================================================================

        /// <summary>
        /// Phase one of the only sanctioned way to log a message whose text the caller must
        /// build. Returns true only when the line will actually be emitted, so the string is
        /// built exclusively on the frames it is printed:
        ///
        /// <code>
        /// if (StealthDebugger.WantAI(caller, StealthDebugger.SLOT_ALLY_CALL))
        ///     StealthDebugger.Emit($"[CallNearbyAllies] caller={caller.name} names={JoinNames(allies)}");
        /// </code>
        ///
        /// Consumes the throttle slot, so call it once and act on the answer - a second call
        /// with the same key inside the interval answers false.
        /// </summary>
        public static bool WantAI(Object o, int slot, int stateCode = NoState)
        {
            if (!AIDebugEnabled) return false;
            return ShouldLog(IdOf(o), slot, stateCode);
        }

        /// <summary>As <see cref="WantAI"/>, but gated on the master vision switch alone.</summary>
        public static bool WantVision(Object o, int slot, int stateCode = NoState)
        {
            if (!VisionDebugEnabled) return false;
            return ShouldLog(IdOf(o), slot, stateCode);
        }

        /// <summary>
        /// Phase two. Writes a line that has already passed a <see cref="WantAI"/> or
        /// <see cref="WantVision"/> gate. Calling this outside such a gate bypasses both the
        /// enable check and the throttle - do not.
        /// </summary>
        public static void Emit(string line)
        {
            ShadowsOfMidgard.Log?.LogInfo(line);
        }

        // =====================================================================
        // AI LOGGING
        // =====================================================================

        public static void LogDetection(Character ai, Player player, VanillaAlertness state, float detectionLevel)
        {
            if (!AIDebugEnabled) return;

            // A mob that is fully unaware with nothing building up is not news, and at any
            // realistic creature count it is the overwhelming majority of every log.
            if (state == VanillaAlertness.Unaware && detectionLevel <= 0f) return;

            if (!ShouldLog(IdOf(ai), SLOT_DETECTION, (int)state)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[Detection] ai={IdOf(ai)} {NameOf(ai)}: State={state} Det={detectionLevel:F2} Target={NameOf(player)}");
        }

        public static void LogCombat(Character ai, bool shouldAttack, float aggression, bool favorDefense)
        {
            if (!AIDebugEnabled) return;

            // Only meaningful once the AI is actually willing to fight.
            if (!shouldAttack) return;

            if (!ShouldLog(IdOf(ai), SLOT_COMBAT, favorDefense ? 1 : 0)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[Combat] ai={IdOf(ai)} {NameOf(ai)}: ShouldAttack=True Aggression={aggression:F2} Stance={Stance(favorDefense)}");
        }

        /// <summary>
        /// Takes the three values rather than v1's AwarenessData reference, both to keep the
        /// caller off the frozen compat type on a hot path and because v1 built its transition
        /// key as $"{state}/{action}" - one interpolated string per creature per frame with
        /// debug off. The same discriminator is now two enum ordinals packed into an int.
        /// </summary>
        public static void LogUpdateAI(Character ai, VanillaAlertness state, float detectionLevel, AIBehaviorAction action)
        {
            if (!AIDebugEnabled) return;
            if (!ShouldLog(IdOf(ai), SLOT_UPDATE_AI, ((int)state << 8) | (int)action)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[UpdateAI] ai={IdOf(ai)} {NameOf(ai)}: State={state} Det={detectionLevel:F2} Action={action}");
        }

        /// <summary>
        /// <paramref name="reason"/> MUST be a compile-time literal or another string the caller
        /// already holds. Composing it at the call site puts the allocation back that this class
        /// exists to remove - use <see cref="WantAI"/> + <see cref="Emit"/> for a computed reason.
        /// </summary>
        public static void LogCombatBlock(Character ai, string reason)
        {
            if (!AIDebugEnabled) return;
            if (!ShouldLog(IdOf(ai), SLOT_COMBAT_BLOCK, reason)) return;

            ShadowsOfMidgard.Log?.LogInfo($"[Combat Block] ai={IdOf(ai)} {NameOf(ai)}: {reason}");
        }

        // Shares SLOT_COMBAT_BLOCK with LogCombatBlock on purpose: blocked -> allowed is the
        // transition worth seeing, and it is only detected if both write the same key. The two
        // stance strings are static literals so the shared key costs nothing to produce.
        private const string ALLOWED_DEFENSIVE = "ALLOWED:DEFENSIVE";
        private const string ALLOWED_OFFENSIVE = "ALLOWED:OFFENSIVE";

        public static void LogCombatAllowed(Character ai, float aggression, bool favorDefense)
        {
            if (!AIDebugEnabled) return;

            string state = favorDefense ? ALLOWED_DEFENSIVE : ALLOWED_OFFENSIVE;
            if (!ShouldLog(IdOf(ai), SLOT_COMBAT_BLOCK, state)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[Combat ALLOWED] ai={IdOf(ai)} {NameOf(ai)}: Aggression={aggression:F2} Stance={Stance(favorDefense)}");
        }

        /// <summary>
        /// Logs only when the target actually changes - re-asserting the same target every frame
        /// is not an event.
        ///
        /// The ZDOID here is a TARGET identity for a behaviour log line, not a player identity.
        /// Nothing keys off it, nothing stores it, nothing sends it. Player identity is the long
        /// from Player.GetPlayerID(), everywhere, always.
        /// </summary>
        public static void LogTargetChange(Object ai, ZDOID targetId)
        {
            if (!AIDebugEnabled) return;

            // ZDOID.ToString() allocates, so the raw uid is the transition discriminator instead.
            // Deliberately NOT ZDOID.GetHashCode() or .UserID: both resolve the user through a
            // static List<long> indexer (L64612), which puts a shared static on a path that can
            // run per creature per frame, and throws outright if the key was never registered.
            // Two peers' uids can collide; the cost of that is one suppressed debug line.
            if (!ShouldLog(IdOf(ai), SLOT_TARGET, unchecked((int)targetId.ID))) return;

            ShadowsOfMidgard.Log?.LogInfo($"[BehaviorSystem] ai={IdOf(ai)} SetAITarget: {NameOf(ai)} -> {targetId}");
        }

        /// <summary>Logs on movement-strategy change; the direction vector churns every frame.</summary>
        public static void LogMovement(Object ai, MovementStrategy strategy, Vector3 dir, float speed, bool run)
        {
            if (!AIDebugEnabled) return;
            if (!ShouldLog(IdOf(ai), SLOT_MOVEMENT, (int)strategy)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[BehaviorSystem] ai={IdOf(ai)} ApplyMovement: Strategy={strategy} Dir={dir} Speed={speed:F2} Run={run}");
        }

        /// <summary>
        /// Counts only. v1 also took a pre-joined list of ally names, which meant a string.Join
        /// ran on every ally call with debug off. A call site that genuinely wants the names
        /// uses <see cref="WantAI"/> + <see cref="Emit"/> and builds them inside the gate.
        /// </summary>
        public static void LogAllyCall(Character caller, Player target, float radius, int checkedCount, int affected)
            => LogAllyCall(caller, target, radius, checkedCount, affected, 0);

        /// <summary>
        /// 2.1.1: <paramref name="otherSpecies"/> is how many of <paramref name="affected"/> were not the
        /// caller's own kind and came on the noise roll. The rest are its family.
        /// </summary>
        public static void LogAllyCall(Character caller, Player target, float radius, int checkedCount, int affected,
                                       int otherSpecies)
        {
            if (!AIDebugEnabled) return;
            if (!ShouldLog(IdOf(caller), SLOT_ALLY_CALL, NoState)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[CallNearbyAllies] caller={NameOf(caller)} callerId={IdOf(caller)} target={NameOf(target)} " +
                $"radius={radius:F1} nearbyChecked={checkedCount} affected={affected} " +
                $"ownKind={affected - otherSpecies} otherSpecies={otherSpecies}");
        }

        /// <summary>
        /// Line-of-sight result including the endpoint pair actually cast, from
        /// <see cref="RaycastUtils.HasLineOfSight(Vector3, Character, out Vector3, out Vector3, out LosAimPoint)"/>.
        ///
        /// The aim point is in the line because "blocked" against the wrong endpoint and
        /// "blocked" against the right one are indistinguishable otherwise, and an endpoint that
        /// disagrees with vanilla's (L4615) is precisely how SoM and the base game end up with
        /// two perception models on one creature.
        /// </summary>
        public static void LogLineOfSight(Character ai, Player target, bool clear,
                                          Vector3 from, Vector3 to, LosAimPoint aim)
        {
            if (!AIDebugEnabled) return;

            // Transition key folds the result and the endpoint rule together, so a switch from
            // eye to centre (the player crouched) prints even while the answer stays the same.
            if (!ShouldLog(IdOf(ai), SLOT_LOS, (clear ? 1 : 0) | ((int)aim << 1))) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[LOS] ai={IdOf(ai)} {NameOf(ai)} -> {NameOf(target)}: clear={clear} aim={aim} from={from} to={to} dist={Vector3.Distance(from, to):F1}");
        }

        // =====================================================================
        // PLAYER-GLOBAL SENSING LOGGING
        // =====================================================================
        // One method per sensing system, taking the result and every term that produced it.
        // These replace v1's single LogPlayerSensing(p, slot, label, detail) - the detail string
        // was the single largest allocation source in the mod, and it was unavoidable while the
        // signature took text.

        public static void LogVisibility(Player p, float vis, float light, float shadow,
                                         float grass, float weather, float movement, float armor)
        {
            if (!VisionDebugEnabled) return;
            if (!ShouldLog(IdOf(p), SLOT_VISIBILITY, NoState)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[Visibility] {NameOf(p)}: vis={vis:F2} (light={light:F2} shadow={shadow:F2} grass={grass:F2} weather={weather:F2} move={movement:F2} armor={armor:F2})");
        }

        public static void LogNoise(Player p, float noise, float movement, float armor, float crouch, float weather)
        {
            if (!VisionDebugEnabled) return;
            if (!ShouldLog(IdOf(p), SLOT_NOISE, NoState)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[Noise] {NameOf(p)}: noise={noise:F2} (move={movement:F2} armor={armor:F2} crouch={crouch:F2} weather={weather:F2})");
        }

        public static void LogHiding(Player p, float hiding, float bush, float grass, float crouch)
        {
            if (!VisionDebugEnabled) return;
            if (!ShouldLog(IdOf(p), SLOT_HIDING, NoState)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[Hiding] {NameOf(p)}: hiding={hiding:F2} (bush={bush:F2} grass={grass:F2} crouch={crouch:F2})");
        }

        public static void LogCamo(Player p, float camo, float biome, float armor)
        {
            if (!VisionDebugEnabled) return;
            if (!ShouldLog(IdOf(p), SLOT_CAMO, NoState)) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[Camo] {NameOf(p)}: camo={camo:F2} (biome={biome:F2} armor={armor:F2})");
        }

        // =====================================================================
        // THROTTLE
        // =====================================================================

        /// <summary>
        /// True when this (object, slot) may log: either the transition discriminator changed
        /// since last time, or the heartbeat interval has elapsed.
        /// </summary>
        private static bool ShouldLog(int instanceId, int slot, int stateCode)
        {
            Prune();

            var key = new ThrottleKey(instanceId, slot);
            float now = Time.time;
            bool known = _throttle.TryGetValue(key, out Entry e);

            if (stateCode != NoState && (!known || e.Code != stateCode))
            {
                e.Code = stateCode;
                e.Time = now;
                _throttle[key] = e;
                return true; // transition: always interesting
            }

            return Heartbeat(key, ref e, known, now);
        }

        /// <summary>String-keyed variant, for message types whose state is a literal reason.</summary>
        private static bool ShouldLog(int instanceId, int slot, string state)
        {
            Prune();

            var key = new ThrottleKey(instanceId, slot);
            float now = Time.time;
            bool known = _throttle.TryGetValue(key, out Entry e);

            if (state != null && (!known || e.State != state))
            {
                e.State = state;
                e.Time = now;
                _throttle[key] = e;
                return true;
            }

            return Heartbeat(key, ref e, known, now);
        }

        private static bool Heartbeat(ThrottleKey key, ref Entry e, bool known, float now)
        {
            float interval = Interval;

            // Zero interval is the opt-in firehose. Still stamps the time so Prune can reclaim
            // the entry - v1 returned early here and left keys that never aged out.
            if (interval > 0f && known && now - e.Time < interval)
                return false;

            e.Time = now;
            _throttle[key] = e;
            return true;
        }

        private static void Prune()
        {
            float now = Time.time;
            if (now - _lastPruneTime < PRUNE_INTERVAL)
                return;
            _lastPruneTime = now;

            _pruneBuffer.Clear();

            // foreach over the Dictionary itself uses its struct enumerator - no allocation.
            // Removing during enumeration is not legal, hence the two passes.
            foreach (var kvp in _throttle)
            {
                if (now - kvp.Value.Time > PRUNE_STALE_AFTER)
                    _pruneBuffer.Add(kvp.Key);
            }

            for (int i = 0; i < _pruneBuffer.Count; i++)
                _throttle.Remove(_pruneBuffer[i]);

            _pruneBuffer.Clear();
        }

        /// <summary>
        /// Drops all throttle state. Called on teardown / world unload: instance IDs are reused
        /// across scene loads, so a stale entry would silently suppress the first line a brand
        /// new creature tries to print.
        /// </summary>
        public static void Clear()
        {
            _throttle.Clear();
            _pruneBuffer.Clear();
            _lastPruneTime = 0f;
        }

        // =====================================================================
        // HELPERS - all of these are reached only AFTER an enable check
        // =====================================================================

        private static int IdOf(Object o) => o != null ? o.GetInstanceID() : 0;

        // UnityEngine.Object.name is a native call that allocates a fresh string every time, so
        // it is never taken as a parameter and never touched before the gate has passed.
        private static string NameOf(Object o) => o != null ? o.name : "<null>";

        private static string Stance(bool favorDefense) => favorDefense ? "DEFENSIVE" : "OFFENSIVE";
    }
}
