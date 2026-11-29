using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The set of players SoM currently models, one <see cref="PlayerProfile"/> each, keyed on the
    /// stable <c>long</c> identity from <c>Player.GetPlayerID()</c>.
    ///
    /// =====================================================================================
    /// WHY THE IDENTITY IS A long AND NOT A ZDOID
    /// =====================================================================================
    /// Facts §3, verified in the decompile at L15975:
    ///
    /// <code>
    /// public long GetPlayerID() {
    ///     if (!m_nview.IsValid()) return 0L;
    ///     return m_nview.GetZDO().GetLong(ZDOVars.s_playerID, 0L);
    /// }
    /// </code>
    ///
    /// It is read straight off the character ZDO, so it resolves for a REMOTE player from a
    /// replicated ZDO with no loaded <c>Player</c> instance at all. The value originates in the
    /// character save file - vanilla's own <c>PlayerProfile.GetPlayerID()</c> at L91545 - and is
    /// re-applied to every freshly spawned body at L91099, so it is stable across death, respawn,
    /// zone unload and ownership handover. Everything a <c>ZDOID</c> is not: facts §1.6 records
    /// that <c>Game.SpawnPlayer</c> instantiates a brand new Player prefab on every respawn, which
    /// changes the ZDOID and would orphan every track keyed on it - the creature would forget who
    /// it was hunting the instant it killed them.
    ///
    /// Cross-cutting rule 4: <c>ZDOID</c> is NEVER a player identity - not in a track, not in a
    /// decision, not on the wire, not in a save. This class is where that rule is enforced.
    ///
    /// =====================================================================================
    /// THE ZERO-ID TRAP
    /// =====================================================================================
    /// <c>GetPlayerID()</c> returns <c>0L</c> whenever the ZNetView is invalid - which is the
    /// normal state of a Player object for the first frames of its life, before its ZDO resolves.
    /// Zero is filtered HERE so that no caller has to remember to do it, because getting it wrong
    /// fails in two different ways at once:
    ///
    ///   1. <c>TrackTable.GetOrAdd</c> THROWS on a zero id, and the throw would surface inside a
    ///      sense patch prefix, i.e. inside <c>MonsterAI.FindEnemy</c>.
    ///   2. Far worse if it did not throw: every not-yet-initialised player would collapse into
    ///      ONE shared track. One player's detection level would be applied to all of them, and
    ///      the symptom - "sometimes a creature reacts to me when someone else is spotted" - looks
    ///      exactly like the multiplayer bug this entire overhaul exists to fix, so it would be
    ///      diagnosed as a regression in the new code rather than as a missing guard.
    ///
    /// A player skipped for a zero id is picked up by the next roster refresh, a fraction of a
    /// second later, once their network view has resolved.
    ///
    /// =====================================================================================
    /// WHERE THE ROSTER COMES FROM, AND THE WINDOW IT DOES NOT COVER
    /// =====================================================================================
    /// <c>Player.GetAllPlayers()</c> (static, L20432) returns the live static <c>s_players</c>
    /// list - every Player object instantiated on THIS peer, added in <c>Player.Awake</c> (L15875)
    /// and removed in <c>OnDestroy</c> (L16022). The list itself is never copied, mutated or held
    /// across a frame here; it is walked and released.
    ///
    /// That list is sufficient FOR CREATURES WE OWN, because a player's character object is
    /// instantiated on this peer precisely when their ZDO is in a zone this peer has loaded, which
    /// is broadly the same condition under which this peer owns nearby creatures.
    ///
    /// THE WINDOW, STATED EXPLICITLY BECAUSE THE PLAN REQUIRES IT BE WRITTEN DOWN RATHER THAN
    /// SILENTLY ACCEPTED. Ownership is not reassigned continuously. <c>ZDOMan.ReleaseZDOS</c>
    /// (L65123) runs on a 2-second timer and only then hands nearby ZDOs to whichever peer has
    /// them in its active area, using peer reference positions that are themselves replicated on
    /// their own periodic send. Add the round trip and the practical settling time is around two
    /// and a half seconds. During that window this peer can still own a creature standing next to
    /// a player whose <c>Player</c> object has not been instantiated locally - and that creature
    /// will not have a track for them, so SoM answers "no opinion" and vanilla's own perception
    /// runs for that pair. The failure mode is therefore vanilla behaviour for at most ~2.5 s
    /// after a zone boundary crossing, which satisfies cross-cutting rule 8 (the failure floor is
    /// vanilla) and is the reason this is acceptable rather than merely tolerated.
    ///
    /// THE WIDER ALTERNATIVE, AND WHY IT IS NOT USED PER TICK.
    /// <c>ZNet.instance.GetAllCharacterZDOS()</c> (L68491) returns the character ZDO of the local
    /// character plus one per ready peer, regardless of what this peer has loaded, so it closes
    /// the window completely. It is not used on the refresh path for two reasons, both structural:
    /// it is an INSTANCE method on <c>ZNet</c>, not a static (corrected in API-CORRECTIONS §2 -
    /// call it as <c>ZNet.instance.GetAllCharacterZDOS()</c>); and its body allocates a fresh
    /// <c>List&lt;ZDO&gt;</c> and performs a <c>ZDOMan.GetZDO</c> lookup per peer on every call.
    /// A per-tick allocation is exactly what v2's zero-steady-state-allocation budget forbids. If
    /// the window is ever measured to matter, that call is the escape hatch, on a multi-second
    /// cadence of its own - not folded into this one.
    ///
    /// =====================================================================================
    /// THREADING AND LIFETIME
    /// =====================================================================================
    /// Main thread only. Profiles are NOT pooled: player join and leave are human-speed events, a
    /// handful per session, so pooling would buy nothing measurable while introducing the one
    /// hazard this design cannot afford - a recycled profile silently rebinding under a consumer
    /// that is still holding the reference. A dropped profile is simply garbage, once.
    /// </summary>
    public static class PlayerRegistry
    {
        // =============================================================================
        // REFRESH CADENCE
        // =============================================================================

        /// <summary>
        /// Default seconds between roster refreshes. Well under a second on purpose: this is how
        /// long a player who has just walked into range waits before any creature can build a
        /// track for them, and how long a profile lingers after its owner has left.
        ///
        /// It is deliberately NOT the pose cadence. Poses are refreshed on every
        /// <see cref="Tick"/>; see <see cref="RefreshPoses"/>.
        /// </summary>
        public const float DefaultRefreshInterval = 0.25f;

        /// <summary>Floor. Below this the roster walk becomes per-frame work for no benefit.</summary>
        public const float MinRefreshInterval = 0.05f;

        /// <summary>
        /// Ceiling. Above a second, a player crossing into a creature's range would be invisible to
        /// SoM for long enough to be noticed as a hitch in when creatures start reacting.
        /// </summary>
        public const float MaxRefreshInterval = 1f;

        private static float _refreshInterval = DefaultRefreshInterval;

        /// <summary>Seconds between roster refreshes.</summary>
        public static float RefreshInterval => _refreshInterval;

        /// <summary>
        /// Pushes a new roster cadence, clamped. Shaped like
        /// <c>TrackTable.SetConfiguredCapacity</c> and for the same reason: this file has no
        /// compile-time dependency on the config layer, so the value is pushed in rather than read
        /// out, and the registry keeps working with a sane default if config never binds at all.
        ///
        /// Clamped rather than rejected. A hostile or fat-fingered value must degrade to something
        /// workable; a zero interval would turn the roster walk into per-frame work and a huge one
        /// would make SoM blind to new arrivals for as long as the number says.
        /// </summary>
        public static void SetRefreshInterval(float seconds)
        {
            float clamped = Mathf.Clamp(seconds, MinRefreshInterval, MaxRefreshInterval);
            if (!Mathf.Approximately(clamped, seconds))
                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM] PlayerRegistry refresh interval {seconds} is outside [{MinRefreshInterval}, {MaxRefreshInterval}]; using {clamped}.");
            _refreshInterval = clamped;
        }

        // =============================================================================
        // STORAGE
        // =============================================================================
        // A List for ordered, index-addressable, allocation-free iteration by the scheduler, and a
        // Dictionary for the by-id lookup the sense patches need. Both hold the SAME profile
        // objects, so there is no copying and no synchronisation problem between them - only the
        // discipline that every add and every remove touches both.
        //
        // Deliberately not a Dictionary alone: the scheduler walks the whole set every tick, and
        // foreach over Dictionary.Values allocates unless it is done through the concrete struct
        // enumerator, which is easy to lose to a later refactor. An indexable List cannot regress.

        private static readonly List<PlayerProfile> _live = new List<PlayerProfile>(8);
        private static readonly Dictionary<long, PlayerProfile> _byId = new Dictionary<long, PlayerProfile>(8);

        // Negative infinity so the very first Tick always refreshes, whatever Time.time is at the
        // moment the world comes up.
        private static float _lastRosterRefresh = float.NegativeInfinity;

        // Marks profiles seen in the current roster walk. Compared, never arithmetically ordered,
        // so wrapping after 2^31 refreshes - about 17 years at the default cadence - is harmless.
        private static int _epoch;

        private static long _localPlayerId;

        // One line, once, per session. A player sitting at zero forever means their ZNetView never
        // resolved, which is worth knowing about but is not worth a line per refresh.
        private static bool _warnedZeroId;

        // =============================================================================
        // QUERIES
        // =============================================================================

        /// <summary>Number of profiles. Valid indices for <see cref="At"/> are <c>[0, Count)</c>.</summary>
        public static int Count => _live.Count;

        /// <summary>
        /// The profile at <paramref name="index"/>. The scheduler's allocation-free iteration is
        /// <c>for (int i = 0; i &lt; PlayerRegistry.Count; i++) { PlayerProfile p = PlayerRegistry.At(i); }</c>.
        ///
        /// INDICES ARE NOT HANDLES - the same rule as <see cref="TrackTable"/>'s slots. A refresh
        /// may remove a profile and renumber everything after it, so never carry an index across a
        /// frame boundary; carry the <see cref="PlayerProfile.PlayerId"/>.
        /// </summary>
        public static PlayerProfile At(int index) => _live[index];

        /// <summary>
        /// Finds a player's profile. Returns false for an unknown id and for zero, which is never a
        /// key in the table.
        /// </summary>
        public static bool TryGet(long playerId, out PlayerProfile profile)
        {
            if (playerId == 0L)
            {
                profile = null;
                return false;
            }

            return _byId.TryGetValue(playerId, out profile);
        }

        /// <summary>The profile for this id, or null. Convenience over <see cref="TryGet"/>.</summary>
        public static PlayerProfile Get(long playerId)
        {
            TryGet(playerId, out PlayerProfile profile);
            return profile;
        }

        /// <summary>True when this player is on the roster.</summary>
        public static bool Contains(long playerId) => playerId != 0L && _byId.ContainsKey(playerId);

        /// <summary>
        /// The local player's id, or 0 when there is no local player - which is the permanent state
        /// on a dedicated server.
        ///
        /// The ONLY sanctioned consumers are the HUD and other genuinely client-side surfaces: the
        /// stealth gem shows YOU how well YOU are hidden, so it looks up its own track by this id.
        /// Nothing in the simulation may branch on it. See <see cref="TryGetNearest"/>.
        /// </summary>
        public static long LocalPlayerId => _localPlayerId;

        /// <summary><c>Time.time</c> of the last roster refresh.</summary>
        public static float LastRosterRefreshTime => _lastRosterRefresh;

        // =============================================================================
        // NEAREST-PLAYER QUERY - what the scheduler tiers on
        // =============================================================================

        /// <summary>
        /// The perceivable player nearest to <paramref name="point"/>, with the SQUARED distance to
        /// them. Squared because the caller is comparing against tier radii, and comparing squares
        /// is the same comparison without the square root - this runs once per creature per tick.
        ///
        /// TIER BY THIS, NEVER BY <c>Player.m_localPlayer</c>. v1 measured everything from the
        /// local player: <c>StealthOvermind.EvaluateLoop</c> took <c>Player.m_localPlayer</c> as
        /// the only player in the world and slept for a whole second if it was null (survey
        /// §10.1). On a dedicated server <c>m_localPlayer</c> is null forever, so that loop never
        /// evaluated anything at all, and on a client it meant a creature chasing a remote player
        /// across the map was tiered by how far it was from YOU. Distance to the nearest TRACKED
        /// player is the only measure that is correct on every peer, including headless ones.
        ///
        /// Dead players and profiles with no loaded body are skipped: there is nothing there to
        /// perceive, so a creature standing over a corpse correctly falls to a far tier.
        /// </summary>
        /// <returns>False when no player is currently perceivable, in which case
        /// <paramref name="sqrDistance"/> is <c>float.PositiveInfinity</c> - a value that loses
        /// every "is this closer than the near-tier radius" comparison, which is the right answer
        /// when there is nobody to be near.</returns>
        public static bool TryGetNearest(Vector3 point, out PlayerProfile nearest, out float sqrDistance)
        {
            nearest = null;
            sqrDistance = float.PositiveInfinity;

            for (int i = 0; i < _live.Count; i++)
            {
                PlayerProfile profile = _live[i];
                if (!profile.IsPerceivable) continue;

                // Manual component subtraction rather than (a - b).sqrMagnitude: identical maths,
                // but it does not construct the intermediate Vector3 that the JIT is not always
                // willing to elide, on a path that runs per creature per tick.
                float dx = profile.Position.x - point.x;
                float dy = profile.Position.y - point.y;
                float dz = profile.Position.z - point.z;
                float sqr = dx * dx + dy * dy + dz * dz;

                if (sqr < sqrDistance)
                {
                    sqrDistance = sqr;
                    nearest = profile;
                }
            }

            return nearest != null;
        }

        /// <summary>
        /// Squared distance from <paramref name="point"/> to the nearest perceivable player, or
        /// <c>float.PositiveInfinity</c> when there is none. The form the tiering code wants when
        /// it does not care who the nearest player actually is.
        /// </summary>
        public static float SqrDistanceToNearest(Vector3 point)
        {
            TryGetNearest(point, out _, out float sqr);
            return sqr;
        }

        // =============================================================================
        // IDENTITY HELPER
        // =============================================================================

        /// <summary>
        /// This peer's answer for "who is this Player", with both traps handled: a null or
        /// destroyed object, and a null <c>m_nview</c>, either of which would make vanilla's own
        /// <c>GetPlayerID()</c> throw rather than return 0.
        ///
        /// Returns 0 for "no usable identity". Zero is never a valid player identity anywhere in
        /// SoM - see the class remarks - so every caller can treat 0 as "skip this one".
        /// </summary>
        public static long IdOf(Player player)
        {
            if (player == null) return 0L;

            // GetPlayerID's own first statement is m_nview.IsValid(), which NREs on a null field.
            // Character.Awake resolves m_nview with GetComponent (L7312) and a prefab without a
            // ZNetView leaves it null.
            if (player.m_nview == null) return 0L;

            return player.GetPlayerID();
        }

        // =============================================================================
        // REFRESH
        // =============================================================================

        /// <summary>
        /// One call per scheduler <c>Update</c>. Refreshes the roster on its cadence and the poses
        /// every time.
        ///
        /// THE TWO CADENCES ARE DIFFERENT ON PURPOSE. Rebuilding the roster means walking the
        /// player list and touching a dictionary, so it runs a few times a second. Refreshing a
        /// pose is a transform read, a ZDO vector read and a frame-cached animator hash, times the
        /// handful of players present - so it runs every tick, because vanilla computes range and
        /// bearing from the LIVE transform (L4597, L4608) and a pose a quarter of a second stale is
        /// a running player more than a metre from where vanilla thinks they are. SoM and vanilla
        /// disagreeing about identical geometry is the failure this whole layer is built to avoid.
        /// </summary>
        public static void Tick(float now)
        {
            if (now - _lastRosterRefresh >= _refreshInterval)
                RefreshRoster(now);

            RefreshPoses(now);
        }

        /// <summary>
        /// Rebuilds the roster from <c>Player.GetAllPlayers()</c>: adds profiles for players that
        /// appeared, rebinds ones whose body object was replaced, drops ones that went away.
        ///
        /// Mark-and-sweep on an epoch counter rather than a set-difference, so nothing is allocated
        /// and nothing is enumerated twice.
        /// </summary>
        public static void RefreshRoster(float now)
        {
            _lastRosterRefresh = now;
            unchecked { _epoch++; }

            // The LIVE static list (L20433 returns s_players itself, not a copy). Never mutated,
            // never retained past this method - vanilla adds and removes from it in Player.Awake
            // and Player.OnDestroy, so a held reference would be a moving target.
            List<Player> players = Player.GetAllPlayers();
            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    Player p = players[i];
                    if (p == null) continue;

                    long id = IdOf(p);

                    // THE ZERO GUARD. See the class remarks - this is the single line that stops
                    // every not-yet-initialised player collapsing into one shared track.
                    if (id == 0L)
                    {
                        if (!_warnedZeroId)
                        {
                            _warnedZeroId = true;
                            ShadowsOfMidgard.Log?.LogInfo(
                                "[SoM] PlayerRegistry skipped a player whose GetPlayerID() is 0 (ZNetView not yet valid). " +
                                "This is normal for the first frames after a spawn; it is only a problem if a player is " +
                                "never tracked at all. Further occurrences are not logged.");
                        }

                        continue;
                    }

                    if (_byId.TryGetValue(id, out PlayerProfile profile))
                    {
                        if (profile.RosterEpoch == _epoch)
                        {
                            // Two live Player objects claiming one identity. This is not
                            // theoretical: on respawn the replacement body is instantiated before
                            // the old one's OnDestroy has necessarily run, so both are briefly in
                            // s_players. Prefer whichever body is actually alive - the corpse is
                            // about to be destroyed and its pose is not what anyone should be
                            // hunting.
                            if (profile.Player == null || profile.IsDead)
                            {
                                profile.Bind(p, id);
                                profile.RefreshPose(now);
                            }

                            continue;
                        }

                        // Same human being, possibly a new body. ReferenceEquals rather than !=
                        // because Unity's operator treats a destroyed object as null, and "the
                        // reference we hold has been destroyed" is precisely the case that must
                        // rebind rather than be mistaken for "unchanged".
                        //
                        // The pose is re-read immediately on a rebind: the new body is somewhere
                        // else entirely - a respawn puts it at a bed or at the world spawn - and
                        // leaving the dead body's position in place until the next RefreshPoses
                        // would point every distance and tiering query at a corpse.
                        if (!ReferenceEquals(profile.Player, p))
                        {
                            profile.Bind(p, id);
                            profile.RefreshPose(now);
                        }
                    }
                    else
                    {
                        profile = new PlayerProfile();
                        profile.Bind(p, id);

                        // Poses are normally refreshed by RefreshPoses immediately after this
                        // method, but a brand new profile is stamped here as well so that a caller
                        // invoking RefreshRoster on its own can never observe a profile that is on
                        // the roster and pose-invalid at the same time.
                        profile.RefreshPose(now);

                        _byId.Add(id, profile);
                        _live.Add(profile);
                    }

                    profile.MarkPresent(_epoch);
                }
            }

            // Sweep. Backwards, because RemoveAt shifts the tail down and a forward walk would skip
            // whichever profile slid into the vacated index.
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                PlayerProfile profile = _live[i];
                if (profile.RosterEpoch == _epoch) continue;

                _byId.Remove(profile.PlayerId);
                _live.RemoveAt(i);
            }

            RefreshLocalPlayerId();
        }

        /// <summary>
        /// Re-reads pose from every profile's live <c>Player</c>. Cheap enough to run every tick;
        /// see <see cref="Tick"/> for why it must.
        /// </summary>
        public static void RefreshPoses(float now)
        {
            for (int i = 0; i < _live.Count; i++)
                _live[i].RefreshPose(now);
        }

        // Resolved on the roster cadence rather than on demand, so nothing in the simulation is
        // tempted to reach for Player.m_localPlayer directly. It is null on a dedicated server and
        // during every loading screen, and a null here means 0, which no lookup will ever match.
        private static void RefreshLocalPlayerId()
        {
            _localPlayerId = IdOf(Player.m_localPlayer);
        }

        // =============================================================================
        // TEARDOWN
        // =============================================================================

        /// <summary>
        /// Drops every profile. Called on world unload and plugin teardown.
        ///
        /// Not optional hygiene: a profile holds a <c>Player</c> reference, and a retained
        /// reference to a destroyed Unity wrapper keeps it alive for as long as the static field
        /// does - which is the process. That is the exact leak shape survey §7.2 found in v1's
        /// never-pruned <c>Dictionary&lt;Player,int&gt;</c> vegetation maps.
        /// </summary>
        public static void Clear()
        {
            _live.Clear();
            _byId.Clear();
            _lastRosterRefresh = float.NegativeInfinity;
            _epoch = 0;
            _localPlayerId = 0L;
            _warnedZeroId = false;
        }
    }
}
