using System;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The one physics query in the player-intrinsic set: how much foliage is standing between a
    /// player and everyone looking at them, plus which biome they are in. Sampled for ONE player
    /// per <see cref="Tick"/>, round-robin, so the per-frame cost is a constant no matter how many
    /// players are on the server.
    ///
    /// =====================================================================================
    /// WHY THIS IS NOT A COROUTINE, AND WHY THAT IS THE WHOLE POINT
    /// =====================================================================================
    /// v1 ran the identical query from <c>CoroutineManager.UpdatePlayerVegetationCoroutine</c>
    /// (survey §7). v2 deletes <c>CoroutineManager</c> outright, and cross-cutting rule 7's entire
    /// bug class goes with it. That rule exists because of the coroutine sitting directly below
    /// the vegetation one in the same v1 file: <c>UpdateNearbyAlliesCoroutine</c> had a REACHABLE
    /// INFINITE-LOOP HANG. Its only per-iteration <c>yield</c> lived at the bottom of the body,
    /// after four <c>continue</c> statements, and its fallback yield was gated on
    /// <c>allAIs.Count == 0</c> - so a tracked list that was non-empty but entirely dead, tamed or
    /// exempt re-entered <c>while (true)</c> inside the same frame and froze the game. It was
    /// fixed on 2026-07-31 by yielding unconditionally per lap.
    ///
    /// THIS STEPPER IS STRUCTURALLY INCAPABLE OF THAT SHAPE, and not by being careful:
    ///
    ///   - There is no loop. <see cref="Tick"/> examines exactly ONE roster slot and returns.
    ///   - The cursor is advanced BEFORE any of the early-outs, so no combination of skips can
    ///     leave it standing still. "Yield unconditionally at the bottom" becomes "advance
    ///     unconditionally at the top", which cannot be lost to a later <c>return</c> being
    ///     inserted above it.
    ///   - Work per call is bounded by one <c>OverlapSphereNonAlloc</c> into a fixed buffer.
    ///
    /// =====================================================================================
    /// WHAT IT FIXES FROM v1 BESIDES THE SHAPE
    /// =====================================================================================
    /// v1 wrote its results into two <c>Dictionary&lt;Player,int&gt;</c> statics, keyed on the
    /// Player object, and sampled ONLY <c>Player.m_localPlayer</c> (survey §7.1). Every remote
    /// player therefore read a permanent <c>bush=0, grass=0</c> and silently lost up to 0.65 of
    /// hiding and 0.6 of visibility reduction that the local player got for free. The dictionaries
    /// were also never pruned of destroyed Player keys (survey §7.2, §12.19), which pinned Unity
    /// wrappers for the process lifetime.
    ///
    /// Both go away here for the same structural reason: the results live on the
    /// <see cref="PlayerProfile"/>, which the registry creates and drops with the player, and the
    /// roster this walks is every tracked player rather than one privileged one.
    ///
    /// =====================================================================================
    /// STALENESS - AND WHY "NEVER SAMPLED" MUST MEAN NO COVER
    /// =====================================================================================
    /// A sample is a snapshot of where a player was standing at one instant. Grass and bushes
    /// HELP the player hide, so under cross-cutting rule 8 the answer that produces LESS
    /// perception for the observer - i.e. more concealment - is the UNSAFE one to guess. The
    /// direction is therefore inverted from most defaults in this codebase:
    ///
    ///   never sampled  -> ZERO cover (never "assume they are probably in a bush")
    ///   sample expired -> ZERO cover
    ///   sampler off    -> ZERO cover
    ///
    /// Zero cover is exactly vanilla, which has no foliage-concealment mechanic at all, so every
    /// failure mode here lands precisely on the floor rule 8 defines rather than below it.
    /// <see cref="PlayerProfile.ResetSenses"/> already zeroes the counts, so a profile that has
    /// never been visited answers correctly without any special case; the expiry below is what
    /// covers the harder case of a player who WAS in a bush four seconds ago and has since run
    /// into the open.
    ///
    /// The expiry window is self-tuning rather than a constant, because the correct value is a
    /// property of the roster size and the tick rate, not of the sampler: at one player per tick,
    /// a player is revisited every (roster count / tick rate) seconds, and a fixed window shorter
    /// than that would make cover blink off between visits on a busy server. See
    /// <see cref="CoverMaxAge"/>.
    ///
    /// =====================================================================================
    /// THREADING AND LIFETIME
    /// =====================================================================================
    /// Main thread only - it drives Unity physics and reads <c>Collider.name</c>. All state is
    /// static and is dropped by <see cref="Clear"/> on world unload; nothing here holds a
    /// reference to a Unity object between calls, which is what makes that safe.
    /// </summary>
    public static class VegetationSampler
    {
        // =============================================================================
        // v1 CONSTANTS - carried over exactly, because they are balance
        // =============================================================================

        /// <summary>
        /// Overlap radius in metres. v1 <c>CoroutineManager.cs:70</c> used <c>1f</c>, and the
        /// hiding and visibility bonuses were tuned against whatever that radius happened to catch.
        /// Widening it would silently make every player harder to see, which is a balance change
        /// and out of this package's scope.
        /// </summary>
        public const float SampleRadius = 1f;

        /// <summary>
        /// Floor on how often ONE player may be re-sampled, in seconds.
        ///
        /// The round-robin already bounds the cost per frame; this bounds it per player, which is
        /// the case the round-robin cannot help with - a single-player world would otherwise
        /// re-run the overlap query and the heightmap scan for the same person on every single
        /// frame. v1's coroutine effectively sampled every 6th frame (a fixed five-frame yield
        /// chain, <c>CoroutineManager.cs:84</c>), i.e. roughly 0.1 s at 60 fps; 0.25 s is slower
        /// than that on purpose, because the terms it feeds are both binary thresholds (see
        /// <see cref="HidingSystem"/>) and neither resolves anything finer.
        /// </summary>
        public const float MinResampleInterval = 0.25f;

        // =============================================================================
        // EXPIRY WINDOW
        // =============================================================================

        /// <summary>
        /// Shortest window a sample is ever trusted for. Must comfortably exceed
        /// <see cref="MinResampleInterval"/>, or a player would expire in the gap the resample
        /// floor deliberately leaves.
        /// </summary>
        public const float MinCoverMaxAge = 0.5f;

        /// <summary>
        /// Longest window a sample is ever trusted for, however slow the lap gets.
        ///
        /// This is the point at which the sampler stops papering over its own latency. Past three
        /// seconds a player has had time to sprint 15 m, so "they were in a bush when we last
        /// looked" is no longer evidence about where they are now, and continuing to grant cover
        /// on it would be granting concealment the world is not providing. When a lap is slow
        /// enough for this ceiling to bite, cover starts expiring between visits and
        /// <see cref="Tick"/> says so in the log rather than degrading quietly.
        /// </summary>
        public const float CoverMaxAgeCeiling = 3f;

        // How many revisit periods a sample stays trusted for. Two rather than one because a lap
        // is measured, not scheduled: the roster changes size, the scheduler's tick rate varies
        // with frame time, and a window equal to the last measured lap would expire samples on
        // every lap that ran slightly longer than the one before it.
        private const float LapsOfSlack = 2f;

        // =============================================================================
        // STATE
        // =============================================================================

        // The round-robin position. An INDEX into PlayerRegistry, and the one place in SoM where
        // that is legitimate: it is re-validated against the live Count on entry to every Tick and
        // is never carried across a frame as an identity. Everything that must survive a frame
        // boundary carries the long PlayerId instead.
        private static int _cursor;

        private static bool _lapOpen;
        private static float _lapStartTime;
        private static float _lastLapSeconds;
        private static float _coverMaxAge = MinCoverMaxAge;
        private static bool _warnedSlowLap;

        private static int _samplesTaken;
        private static int _lastHitCount;
        private static bool _lastSampleTruncated;
        private static int _truncatedSamples;
        private static long _lastTruncatedPlayerId;
        private static float _lastTruncationWarning = float.NegativeInfinity;

        // A truncated sample is a real, silent under-count, so it gets a line - but it is also a
        // per-sample condition that can persist for as long as a player stands in a dense hedge,
        // so it gets a long re-warn interval rather than one line per occurrence.
        private const float TruncationWarnInterval = 60f;

        // =============================================================================
        // QUERIES
        // =============================================================================

        /// <summary>
        /// How long a vegetation or biome sample stays trusted, in seconds. Self-tuned to
        /// <see cref="LapsOfSlack"/> times the last measured full-roster lap, clamped to
        /// [<see cref="MinCoverMaxAge"/>, <see cref="CoverMaxAgeCeiling"/>].
        ///
        /// It is a measured quantity rather than a config entry because the thing it has to track
        /// is the sampler's own revisit period, which nobody tuning a config file can know: it is
        /// the roster size divided by the scheduler's effective tick rate, and both move at
        /// runtime.
        /// </summary>
        public static float CoverMaxAge => _coverMaxAge;

        /// <summary>Seconds the last complete pass over the roster took. Zero before the first lap.</summary>
        public static float LastLapSeconds => _lastLapSeconds;

        /// <summary>Total samples taken this session. A flat counter means the sampler is not running.</summary>
        public static int SamplesTaken => _samplesTaken;

        /// <summary>Colliders returned by the most recent overlap query.</summary>
        public static int LastHitCount => _lastHitCount;

        /// <summary>
        /// True when the most recent overlap query filled its buffer, i.e. the counts it produced
        /// are LOWER BOUNDS rather than measurements. See <see cref="TruncatedSamples"/>.
        /// </summary>
        public static bool LastSampleTruncated => _lastSampleTruncated;

        /// <summary>
        /// How many samples this session came back truncated.
        ///
        /// WHY THIS IS COUNTED RATHER THAN SHRUGGED OFF. <c>Physics.OverlapSphereNonAlloc</c> fills
        /// the buffer, returns how many it wrote, and caps silently - there is no overflow signal
        /// (see <see cref="Pools.ColliderBufferSize"/>). A truncated query is not "close enough":
        /// the colliders that got dropped are the ones the query never wrote, and if the bush was
        /// among them then a player standing inside a hedge is reported as standing in the open.
        /// The count only ever comes out LOW, which is the rule-8-safe direction, but a persistent
        /// non-zero here means the bush and grass terms are measuring the buffer size rather than
        /// the world and no amount of config tuning will fix it.
        /// </summary>
        public static int TruncatedSamples => _truncatedSamples;

        /// <summary>
        /// This player's foliage counts, and whether they are current.
        ///
        /// THE OUTPUTS ARE ALWAYS SAFE TO USE. When the answer is false they are zero, not stale -
        /// a caller that ignores the return value gets the no-cover answer rather than a
        /// four-second-old one, which is the direction cross-cutting rule 8 requires (see the class
        /// remarks). Callers that want to distinguish "no foliage" from "no idea" - a HUD, a debug
        /// overlay - read the bool.
        /// </summary>
        public static bool TryGetCover(PlayerProfile profile, float now, out int grassHits, out int bushHits)
        {
            if (!CoverIsCurrent(profile, now))
            {
                grassHits = 0;
                bushHits = 0;
                return false;
            }

            grassHits = profile.GrassHits;
            bushHits = profile.BushHits;
            return true;
        }

        /// <summary>
        /// True when this profile's foliage counts came from a sample recent enough to still
        /// describe where the player is standing.
        ///
        /// A profile that has never been sampled answers false on the <c>&gt; 0f</c> test rather
        /// than on the age test. That is deliberate and not redundant: <c>Time.time</c> is small
        /// for the first seconds of a session, so an unstamped profile's "age" is small too, and
        /// without the explicit test a never-sampled player would read as freshly sampled during
        /// exactly the window where the world is still loading.
        /// </summary>
        public static bool CoverIsCurrent(PlayerProfile profile, float now)
        {
            if (profile == null) return false;

            float stamp = profile.LastVegetationTime;
            return stamp > 0f && now - stamp <= _coverMaxAge;
        }

        /// <summary>True when this profile's biome came from a recent enough sample.</summary>
        public static bool BiomeIsCurrent(PlayerProfile profile, float now)
        {
            if (profile == null) return false;

            float stamp = profile.LastBiomeTime;
            return stamp > 0f && now - stamp <= _coverMaxAge;
        }

        /// <summary>
        /// The player's biome, or <c>Biome.None</c> when SoM has no current reading.
        ///
        /// None is the right degraded answer rather than a special case: it is what
        /// <c>Heightmap.FindBiome</c> itself returns for a point with no loaded heightmap, it is
        /// what <see cref="PlayerProfile.ResetSenses"/> leaves behind, and every consumer already
        /// has to handle it. In <see cref="CamoSystem"/> it scores zero on both terms, which is
        /// vanilla - vanilla has no biome camouflage at all.
        /// </summary>
        public static Heightmap.Biome CurrentBiome(PlayerProfile profile, float now)
        {
            return BiomeIsCurrent(profile, now) ? profile.Biome : Heightmap.Biome.None;
        }

        // =============================================================================
        // THE STEPPER
        // =============================================================================

        /// <summary>
        /// One roster slot per call. The scheduler calls this once per frame, before the sensing
        /// systems read the profiles.
        ///
        /// Ordering within a frame does not matter for correctness - every consumer goes through
        /// the staleness gate above, so reading a profile the instant before its own visit yields
        /// the previous sample, which is exactly what it yields on all the other frames of the lap
        /// anyway.
        /// </summary>
        public static void Tick(float now)
        {
            int count = PlayerRegistry.Count;
            if (count <= 0)
            {
                // Nobody to sample. Reopen the lap so the first lap after players arrive is
                // measured from their arrival rather than from an empty stretch, which would
                // otherwise inflate CoverMaxAge to the ceiling for one lap.
                _cursor = 0;
                _lapOpen = false;
                return;
            }

            if (!_lapOpen)
            {
                _lapOpen = true;
                _lapStartTime = now;
            }

            // The roster shrank under us since the last call. Indices are not handles - see
            // PlayerRegistry.At - so the cursor is re-validated here rather than trusted.
            if (_cursor >= count) _cursor = 0;

            PlayerProfile profile = PlayerRegistry.At(_cursor);

            // ADVANCE FIRST, UNCONDITIONALLY. This is the structural guarantee described in the
            // class remarks: every early return below has already moved the cursor, so no
            // combination of unsampleable players can starve the rest of the roster, and no
            // future edit that adds another early-out can reintroduce the starvation. It is the
            // stepper's equivalent of cross-cutting rule 7's "yield unconditionally at the
            // bottom", moved to the top where it cannot be skipped past.
            _cursor++;
            if (_cursor >= count)
            {
                _cursor = 0;
                CloseLap(now);
            }

            if (profile == null) return;

            // No loaded body, or a corpse. There is no transform to sample around, and a dead
            // player is not hiding in anything. Their stamps age out and the cover expires to
            // zero on its own, which is the correct answer rather than a special case.
            if (!profile.IsPerceivable) return;

            // Nothing downstream would read the result. Checked here rather than at the top of
            // the method so that the cursor keeps turning while the systems are switched off -
            // re-enabling one mid-session then resumes at a sensible roster position instead of
            // parking on whoever happened to be at index 0.
            if (!AnyConsumerEnabled()) return;

            // The per-player floor. Prevents a small roster from turning the round-robin into a
            // per-frame query for the same person; see MinResampleInterval.
            float stamp = profile.LastVegetationTime;
            if (stamp > 0f && now - stamp < MinResampleInterval) return;

            Sample(profile, now);
        }

        /// <summary>
        /// Drops all sampler state. Called on world unload and plugin teardown, alongside
        /// <see cref="PlayerRegistry.Clear"/>.
        ///
        /// The cursor above all: it indexes a roster that is about to be emptied and refilled with
        /// different people, and a lap timed across a loading screen would push
        /// <see cref="CoverMaxAge"/> to its ceiling for the first lap of the new world.
        /// </summary>
        public static void Clear()
        {
            _cursor = 0;
            _lapOpen = false;
            _lapStartTime = 0f;
            _lastLapSeconds = 0f;
            _coverMaxAge = MinCoverMaxAge;
            _warnedSlowLap = false;

            _samplesTaken = 0;
            _lastHitCount = 0;
            _lastSampleTruncated = false;
            _truncatedSamples = 0;
            _lastTruncatedPlayerId = 0L;
            _lastTruncationWarning = float.NegativeInfinity;
        }

        // =============================================================================
        // INTERNALS
        // =============================================================================

        // Re-derives the trust window from the lap that just finished. Measured rather than
        // configured - see CoverMaxAge for why nobody editing a config file could know the value.
        private static void CloseLap(float now)
        {
            _lastLapSeconds = Mathf.Max(0f, now - _lapStartTime);
            _lapStartTime = now;

            // The window has to cover the worst gap between two SAMPLES, which is longer than the
            // gap between two VISITS: MinResampleInterval can turn one visit into a no-op and push
            // the sample to the following lap. Slack times the lap, plus that floor, is the
            // shortest window that cannot expire a player who is being sampled as fast as the
            // sampler is willing to sample them.
            float wanted = _lastLapSeconds * LapsOfSlack + MinResampleInterval;
            _coverMaxAge = Mathf.Clamp(wanted, MinCoverMaxAge, CoverMaxAgeCeiling);

            if (wanted > CoverMaxAgeCeiling && !_warnedSlowLap)
            {
                _warnedSlowLap = true;
                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM/VegetationSampler] a full pass over {PlayerRegistry.Count} player(s) took " +
                    $"{_lastLapSeconds:F2}s, which is longer than the {CoverMaxAgeCeiling:F1}s ceiling on how " +
                    "long a foliage sample is trusted. Bush and grass cover will expire between visits, so " +
                    "players lose their hiding bonus intermittently. That is the safe direction - it can only " +
                    "make them easier to see, never harder - but it means the scheduler is ticking far slower " +
                    "than once per frame or the roster is much larger than the sampler was sized for. " +
                    "Further occurrences are not logged.");
            }
        }

        // Nothing reads GrassHits, BushHits or Biome unless one of these three is on: the two
        // foliage counts feed HidingSystem's bush/grass terms and VisibilitySystem's grass term,
        // and the biome feeds CamoSystem's two terms. With all three off the query would be pure
        // cost. SOMConfig.Active is a readonly static initialised inline, so it is never null.
        private static bool AnyConsumerEnabled()
        {
            StealthConfigModel cfg = SOMConfig.Active;
            return cfg.EnableHidingSystem || cfg.EnableVisibilitySystem || cfg.EnableCamoSystem;
        }

        private static void Sample(PlayerProfile profile, float now)
        {
            // The pose PlayerRegistry.RefreshPoses wrote this same tick. Deliberately the root
            // position and not the aim point: v1 sampled around transform.position
            // (CoroutineManager.cs:70), and the sphere is about what is growing around the
            // player's feet, not about what their head can see.
            Vector3 at = profile.Position;

            // Heightmap.FindBiome IS v1's two-step: it calls FindHeightmap and then GetBiome and
            // answers Biome.None when there is no heightmap (decompile L111113). Same result, one
            // call instead of two, and - the reason it is preferred - it takes no optional
            // parameters. v1 called GetBiome(point) directly, and GetBiome's real signature is
            // GetBiome(Vector3, float = 0.02f, bool = false) (L110488), so the call site baked
            // today's defaults into SoM's assembly and would throw MissingMethodException if a
            // future build changed the arity (survey §12.14). FindBiome has no such exposure.
            //
            // v1 also resolved this TWICE per CamoSystem call, per observing creature (survey
            // §9C), and FindHeightmap is a linear scan of every loaded heightmap calling
            // IsPointInside per entry. Here it is once per player per lap.
            profile.SetBiome(Heightmap.FindBiome(at), now);

            int grass = 0;
            int bush = 0;
            bool truncated = false;
            int hits = 0;

            int mask = LayerMasks.Vegetation;
            if (mask != 0)
            {
                Collider[] buffer = Pools.RentColliders();
                try
                {
                    hits = Physics.OverlapSphereNonAlloc(at, SampleRadius, buffer, mask);

                    // Defensive clamp. The documented contract is 0..buffer.Length, but the count
                    // is used as a loop bound over a pooled array that other call sites share, and
                    // a bad value would read someone else's colliders rather than fail visibly.
                    if (hits < 0) hits = 0;
                    if (hits > buffer.Length) hits = buffer.Length;

                    // Buffer full means the physics query stopped writing, not that the world
                    // stopped having colliders in it. Tested against the array's own length rather
                    // than against Pools.ColliderBufferSize, which is the same number for every
                    // buffer the pool hands out but would be the wrong number to compare against if
                    // it were ever not. See TruncatedSamples.
                    truncated = hits >= buffer.Length;

                    for (int i = 0; i < hits; i++)
                    {
                        Collider collider = buffer[i];
                        if (collider == null) continue;

                        // UnityEngine.Object.name marshals a fresh string out of native code on
                        // every access, so this is the one allocation left on the sampling path
                        // and it is unavoidable while the classification is by name. It is bounded
                        // at (colliders within 1 m) x (one player per frame, at most 4 Hz each),
                        // which is a few short strings a second - against v1's two per collider,
                        // because v1 also called ToLowerInvariant on each one before searching it
                        // (CoroutineManager.cs:75). OrdinalIgnoreCase does the same job for these
                        // ASCII keywords without the second string.
                        string name = collider.name;
                        if (name == null) continue;

                        // v1 asked both questions of every name and did not else-chain them, so a
                        // collider called "grassbush" counted once in each bucket. Kept: the two
                        // counts feed different formulas and the balance was tuned on this.
                        if (name.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0) bush++;
                        if (name.IndexOf("grass", StringComparison.OrdinalIgnoreCase) >= 0) grass++;
                    }
                }
                finally
                {
                    // A pooled buffer leaked here is leaked for the process lifetime, and the pool
                    // silently starts allocating a fresh array per sample instead. Cheap insurance
                    // on a path that reads native strings.
                    Pools.ReturnColliders(ref buffer);
                }
            }

            // Written even when the mask is empty or the query found nothing. Zero counts with a
            // FRESH stamp is a real measurement - "we looked, there is nothing there" - and it is
            // materially different from an absent stamp, which means "we have not looked". Only
            // the first can be distinguished from stale data by the gates above.
            profile.SetVegetation(grass, bush, now);

            _samplesTaken++;
            _lastHitCount = hits;
            _lastSampleTruncated = truncated;

            if (truncated) NoteTruncation(profile, grass, bush, now);
        }

        private static void NoteTruncation(PlayerProfile profile, int grass, int bush, float now)
        {
            _truncatedSamples++;
            _lastTruncatedPlayerId = profile.PlayerId;

            if (now - _lastTruncationWarning < TruncationWarnInterval) return;
            _lastTruncationWarning = now;

            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM/VegetationSampler] overlap query for player {_lastTruncatedPlayerId} filled its " +
                $"{Pools.ColliderBufferSize}-collider buffer, so bush={bush} grass={grass} are LOWER BOUNDS, not " +
                $"counts - any foliage the query did not get to write is missing from them. {_truncatedSamples} " +
                "sample(s) so far this session. The under-count can only reduce the player's concealment, never " +
                "inflate it, so this is safe rather than exploitable; but if it persists, the counts are measuring " +
                $"the buffer rather than the world. Sampling {SampleRadius:F1} m on layers [" +
                LayerMasks.Describe(LayerMasks.Vegetation) + "]. Re-reported at most every " +
                $"{TruncationWarnInterval:F0}s.");
        }
    }
}
