using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Everything about ONE player that does not depend on who is looking at them, computed once
    /// per player per tick and read by every creature that cares.
    ///
    /// =====================================================================================
    /// THE CENTRAL IDEA - this is the main performance win in the whole overhaul
    /// =====================================================================================
    /// v1 recomputed visibility, noise, hiding and camo once per OBSERVING AI. Survey §0 checked
    /// every term in all four getters and found not one observer-dependent input among them: sun
    /// exposure, the shadow raycast, velocity, crouch, equipped armour, biome, weather and grass
    /// are properties of the PLAYER alone. At the design ceiling of 200 creatures that is 200
    /// identical computations of the same four numbers, each one carrying a
    /// <c>Physics.Raycast</c> for the shadow term (survey §9F), three <c>Inventory.GetEquippedItems()</c>
    /// walks that each allocate a <c>List</c> (§9B), two <c>Heightmap.FindHeightmap</c> linear
    /// scans (§9C) and four <c>ToLowerInvariant()</c> allocations for the weather terms (§9E).
    ///
    /// This type computes them ONCE PER PLAYER PER TICK. Going from N creatures x 1 player to
    /// N creatures x M players then costs one extra row of floats per player rather than one
    /// extra full sensing pass per pair.
    ///
    /// WHAT DELIBERATELY STAYS PER-CREATURE. Distance falloff, the field-of-view cone, the
    /// line-of-sight cast and the mist gate genuinely depend on who is looking, so they live in
    /// <see cref="Track"/> and in the per-creature sensing pass. That is roughly fifteen flops
    /// plus one raycast per pair - the irreducible part.
    ///
    /// =====================================================================================
    /// A NOTE ON THE TYPE NAME
    /// =====================================================================================
    /// Valheim has its own <c>PlayerProfile</c> (assembly_valheim L90936) - the character save
    /// file, holder of the persisted <c>m_playerID</c> that <see cref="PlayerId"/> ultimately
    /// comes from (L91545, re-applied to every freshly spawned Player at L91099). It lives in the
    /// global namespace, so inside <c>namespace ShadowsOfMidgard</c> an unqualified
    /// <c>PlayerProfile</c> always means THIS type; the nearer scope wins. Any SoM file that
    /// genuinely wants the save-file type must write <c>global::PlayerProfile</c>, and will get a
    /// compile error rather than a silent mix-up if it forgets.
    ///
    /// =====================================================================================
    /// OWNERSHIP - who is allowed to write what
    /// =====================================================================================
    /// CONSUMERS MUST NOT MUTATE THIS OBJECT. Every field is behind a private setter and the only
    /// way in is one of the named mutators at the bottom of the file, each of which says in its
    /// own comment which package owns it. Call sites should take it as <c>in PlayerProfile</c>
    /// (the shape plan WP-5 specifies for the evaluators) to state the intent; the compiler
    /// cannot enforce depth-immutability through a class reference, which is exactly why the
    /// private setters are doing the real work.
    ///
    ///   - <see cref="Bind"/>, <see cref="MarkPresent"/>, <see cref="RefreshPose"/> belong to
    ///     <see cref="PlayerRegistry"/>. Nothing else calls them.
    ///   - <see cref="SetVisibility"/>, <see cref="SetNoise"/>, <see cref="SetHiding"/>,
    ///     <see cref="SetCamo"/>, <see cref="SetBiome"/>, <see cref="SetVegetation"/> and
    ///     <see cref="MarkSensed"/> belong to the Sensing package (plan WP-4). The four formulas
    ///     are NOT written here - this file owns the storage, the freshness stamps and the
    ///     accessors, and WP-4 ports the v1 arithmetic term for term into the mutators' arguments.
    ///
    /// DO NOT HAND THIS TO AN EXTERNAL MOD. Cross-cutting rule 10: a shared mutable object that
    /// escapes into another mod is a use-after-free waiting to happen. The frozen public surface
    /// is <c>AwarenessData</c>, which is projected and copied, never aliased.
    ///
    /// LIFETIME. One instance per player for as long as that player is on the roster; dropped when
    /// they leave. Profiles are deliberately NOT pooled - see the note on <see cref="PlayerRegistry"/>.
    /// Even so, treat a reference as valid for the current frame only and carry the
    /// <see cref="PlayerId"/> across frame boundaries, exactly as with a <see cref="TrackTable"/>
    /// slot index. A holder that must be certain can compare <see cref="PlayerId"/>.
    ///
    /// THREADING. Main thread only. It reads <c>Transform.position</c> and other Unity state.
    /// </summary>
    public sealed class PlayerProfile
    {
        // =============================================================================
        // IDENTITY
        // =============================================================================

        /// <summary>
        /// The player's <c>Player.GetPlayerID()</c> - a <c>long</c> read straight off the character
        /// ZDO (facts §3, decompile L15975). Never a <c>ZDOID</c>: cross-cutting rule 4, and facts
        /// §1.6 - <c>Game.SpawnPlayer</c> instantiates a fresh Player prefab on every respawn, so a
        /// ZDOID-keyed identity orphans the moment its owner dies.
        ///
        /// Never zero. <see cref="PlayerRegistry"/> refuses to build a profile for a zero id, which
        /// is what <c>GetPlayerID()</c> returns for an invalid ZNetView.
        /// </summary>
        public long PlayerId { get; private set; }

        /// <summary>
        /// The loaded <c>Player</c> component, or null when that player's character object is not
        /// instantiated on this peer. Use <see cref="IsLoaded"/> rather than comparing this to null
        /// by hand - it is a Unity object reference and a destroyed one is not a CLR null.
        ///
        /// Cached rather than re-resolved because <c>Player.GetAllPlayers()</c> would otherwise be
        /// walked per creature per player per tick to find the same object again.
        /// </summary>
        public Player Player { get; private set; }

        /// <summary>
        /// <see cref="PlayerRegistry"/>'s roster-sweep marker. A profile whose epoch is not the
        /// current one was not present in the last roster walk and is about to be dropped. Public
        /// only because the registry lives in another file; nothing else has any business reading
        /// it, and nothing at all may write it except <see cref="MarkPresent"/>.
        /// </summary>
        public int RosterEpoch { get; private set; }

        // =============================================================================
        // POSE - refreshed by PlayerRegistry, every tick
        // =============================================================================
        // These are cheap (a transform read, a ZDO vector read, a frame-cached animator hash) and
        // they are refreshed EVERY tick rather than on the roster cadence, because vanilla computes
        // its distance and its angle from the live transform. A pose a quarter of a second stale is
        // a player 1.25 m from where vanilla thinks they are, and SoM and vanilla then disagree
        // about whether someone is inside a doorway.

        /// <summary>
        /// <c>transform.position</c>. This is the point vanilla measures range and bearing from -
        /// <c>Vector3.Distance(target.transform.position, me.position)</c> at L4597 and
        /// <c>Vector3.Angle(target.transform.position - me.position, me.forward)</c> at L4608 - so
        /// it is deliberately the root position and NOT the aim point.
        ///
        /// Meaningless while <see cref="PoseValid"/> is false; it holds the last known value rather
        /// than being zeroed, because <c>Vector3.zero</c> is a real, reachable place in the world
        /// and a consumer that forgets to check would silently steer at the origin.
        /// </summary>
        public Vector3 Position { get; private set; }

        /// <summary>
        /// The point vanilla's line-of-sight cast aims at:
        /// <c>IsCrouching() ? GetCenterPoint() : m_eye.position</c> (verified at L4614). Resolved
        /// through <see cref="RaycastUtils.GetAimPoint"/> so there is exactly one implementation of
        /// that rule in the mod - a divergence of a few centimetres is enough to make SoM and
        /// vanilla disagree about a doorway, and a second copy of the ternary is how such a
        /// divergence gets introduced later without anyone noticing.
        /// </summary>
        public Vector3 AimPoint { get; private set; }

        /// <summary>
        /// Which rule produced <see cref="AimPoint"/>. <c>Root</c> means the eye transform or the
        /// capsule collider was missing and the position degraded to the root transform; seeing it
        /// in a log means a player prefab is malformed. <c>None</c> means there is no pose at all.
        /// </summary>
        public LosAimPoint AimRule { get; private set; }

        /// <summary>
        /// <c>Character.GetVelocity()</c> (L10271). Remote-safe by construction: the owner reads
        /// the rigidbody, everyone else reads <c>ZDOVars.s_bodyVelocity</c> off the ZDO. Note the
        /// one trap recorded in survey §10.6 - an invalid ZNetView answers <c>Vector3.zero</c>, so
        /// a player whose network view has not resolved reads as motionless rather than throwing.
        /// </summary>
        public Vector3 Velocity { get; private set; }

        /// <summary>
        /// <c>Velocity.magnitude</c>, computed once. v1 called <c>GetVelocity().magnitude</c>
        /// separately in <c>VisibilitySystem.MovementPenalty</c> and <c>NoiseSystem.MovementNoise</c>
        /// (survey Tier 1: "compute once, reuse for both"), paying two ZDO reads and two square
        /// roots per observing AI for one number.
        /// </summary>
        public float Speed { get; private set; }

        /// <summary>
        /// <c>Player.IsCrouching()</c> (L21120), which is a frame-cached animator tag comparison and
        /// replicates for remote players through ZSyncAnimation. Read three times per v1 evaluation
        /// - the noise reduction, the hiding bonus and the aim-point rule - so it is sampled once
        /// here.
        /// </summary>
        public bool IsCrouching { get; private set; }

        /// <summary>
        /// <c>Player.IsDead()</c> (L20714), which reads <c>ZDOVars.s_dead</c> and is therefore
        /// remote-safe. True is also the answer for a player whose character object has gone away:
        /// "cannot currently be perceived" is the vanilla-floor direction (rule 8 forbids producing
        /// MORE perception than vanilla, never less).
        /// </summary>
        public bool IsDead { get; private set; }

        /// <summary>
        /// False when the pose fields do not describe anything real - no loaded <c>Player</c> at the
        /// last refresh. Anything that consumes <see cref="Position"/> or <see cref="AimPoint"/>
        /// must gate on this or on <see cref="IsPerceivable"/>.
        /// </summary>
        public bool PoseValid { get; private set; }

        /// <summary><c>Time.time</c> of the last <see cref="RefreshPose"/>.</summary>
        public float LastPoseTime { get; private set; }

        // =============================================================================
        // THE FOUR INTRINSIC FACTORS - storage only; the Sensing package (WP-4) fills these
        // =============================================================================
        // Sub-terms are kept alongside each factor because they are what makes a wrong number
        // diagnosable: "vis=0.62" tells you nothing, "vis=0.62 (light=0.50 shadow=0.00 grass=0.00
        // weather=0.00 move=0.12 armor=0.00)" tells you the shadow raycast is not hitting. The
        // field sets below match StealthDebugger.LogVisibility / LogNoise / LogHiding / LogCamo
        // parameter for parameter, which is what EmitSenseDebug() relies on.

        /// <summary>
        /// How visible this player is, 0..1. v1 <c>VisibilitySystem.GetVisibility</c>:
        /// <c>Clamp01(light - shadow - grass - weather + movement + armor)</c>.
        /// </summary>
        public float Visibility { get; private set; }

        /// <summary>Ambient light term. World-global in v1 - the player argument was unused.</summary>
        public float VisLight { get; private set; }

        /// <summary>Shadow term. The single raycast in the player-intrinsic set.</summary>
        public float VisShadow { get; private set; }

        /// <summary>Grass term of the visibility formula, driven by <see cref="GrassHits"/>.</summary>
        public float VisGrass { get; private set; }

        /// <summary>Weather term. World-global; rain, snow, mist and fog density.</summary>
        public float VisWeather { get; private set; }

        /// <summary>Movement term, from <see cref="Speed"/>.</summary>
        public float VisMovement { get; private set; }

        /// <summary>Armour term, from the equipped-item walk.</summary>
        public float VisArmor { get; private set; }

        /// <summary>
        /// How much noise this player is making, 0..1.
        /// <c>Clamp01((movement + armor) * (1 - crouch) * (1 - weather))</c>. Note the polarity is
        /// the opposite of <see cref="Visibility"/>'s - the disabled path returns 0 here and 1
        /// there, and both are preserved in <see cref="ResetSenses"/>.
        ///
        /// The two reductions used to SUBTRACT, and with the shipped defaults they summed to the
        /// exact ceiling of the additive half, so a crouching player in weather was pinned at 0
        /// forever. <see cref="NoiseSystem"/>'s type comment carries the measurement and the
        /// argument; this is only the storage.
        /// </summary>
        public float Noise { get; private set; }

        /// <summary>Movement term of the noise formula, from <see cref="Speed"/>. Additive.</summary>
        public float NoiseMovement { get; private set; }

        /// <summary>Armour term of the noise formula. Additive.</summary>
        public float NoiseArmor { get; private set; }

        /// <summary>Crouch reduction, from <see cref="IsCrouching"/>. A FRACTION of the total
        /// removed, not an absolute subtracted: 0.6 means 60% quieter.</summary>
        public float NoiseCrouch { get; private set; }

        /// <summary>Weather masking. A fraction, like <see cref="NoiseCrouch"/>.</summary>
        public float NoiseWeather { get; private set; }

        /// <summary>
        /// Environmental cover, 0..1. v1 <c>HidingSystem.GetHidingFactor</c>:
        /// <c>Clamp01(bush + grass + crouch)</c>.
        /// </summary>
        public float Hiding { get; private set; }

        /// <summary>Bush term, driven by <see cref="BushHits"/>.</summary>
        public float HideBush { get; private set; }

        /// <summary>
        /// Grass term of the hiding formula. Survey §3 records that the same grass sample feeds
        /// both this and <see cref="VisGrass"/>, and that the two are then multiplied together, so
        /// one grass collider reduces effective visibility twice. That double-count is a known v1
        /// quirk being carried forward deliberately (plan WP-4: "known quirks stay, documented");
        /// it is a 2.1 item, changed one behavioural variable at a time.
        /// </summary>
        public float HideGrass { get; private set; }

        /// <summary>Crouch cover, from <see cref="IsCrouching"/>.</summary>
        public float HideCrouch { get; private set; }

        /// <summary>
        /// Camouflage, 0..1. v1 <c>CamoSystem.GetCamoFactor</c>: <c>Clamp01(biome + armor)</c>.
        /// </summary>
        public float Camo { get; private set; }

        /// <summary>Biome-match term, from <see cref="Biome"/>.</summary>
        public float CamoBiome { get; private set; }

        /// <summary>Armour-match term.</summary>
        public float CamoArmor { get; private set; }

        // =============================================================================
        // INTRINSIC INPUTS SHARED BY SEVERAL TERMS
        // =============================================================================

        /// <summary>
        /// The biome the player is standing in. Cached here because resolving it costs
        /// <c>Heightmap.FindHeightmap</c> - a linear scan of every loaded heightmap calling
        /// <c>IsPointInside</c> per entry (L111624) - and v1's <c>CamoSystem</c> paid for it TWICE
        /// per call (survey §9C), per observing AI.
        /// </summary>
        public Heightmap.Biome Biome { get; private set; }

        /// <summary><c>Time.time</c> of the last <see cref="SetBiome"/>, for the sampler's own cadence.</summary>
        public float LastBiomeTime { get; private set; }

        /// <summary>
        /// Grass colliders overlapping the player at the last vegetation sample.
        ///
        /// v1 kept this in <c>CoroutineManager.PlayerGrassHitCount</c>, a
        /// <c>Dictionary&lt;Player,int&gt;</c> that was written ONLY for <c>Player.m_localPlayer</c>
        /// (survey §7). Every remote player therefore read a permanent zero and lost up to 0.6 of
        /// visibility reduction and 0.65 of hiding that the local player got for free. Moving it
        /// onto the per-player profile is what fixes that, and it also removes a dictionary that
        /// was never pruned of destroyed Player keys.
        ///
        /// Survey §7.4 also warns that vanilla ground clutter is instanced rendering with no
        /// colliders at all, so this may legitimately be 0 everywhere until WP-4's sampler is
        /// measured in game. Zero is the safe reading: no cover claimed.
        /// </summary>
        public int GrassHits { get; private set; }

        /// <summary>Bush colliders overlapping the player at the last vegetation sample. See <see cref="GrassHits"/>.</summary>
        public int BushHits { get; private set; }

        /// <summary><c>Time.time</c> of the last <see cref="SetVegetation"/>.</summary>
        public float LastVegetationTime { get; private set; }

        // =============================================================================
        // FRESHNESS
        // =============================================================================

        /// <summary>
        /// <c>Time.time</c> of the last <see cref="MarkSensed"/>, i.e. the last time the four
        /// factors were recomputed. Zero means they never have been.
        /// </summary>
        public float LastSenseTime { get; private set; }

        /// <summary>
        /// Whether the four factors mean anything yet. A consumer that finds this false has NO
        /// OPINION and must let vanilla answer (cross-cutting rule 9) - it must not treat the
        /// defaults as a measurement. See <see cref="ResetSenses"/> for why the defaults are shaped
        /// the way they are.
        /// </summary>
        public bool SensesValid => LastSenseTime > 0f;

        /// <summary>Seconds since the four factors were last recomputed.</summary>
        public float SenseAge(float now) => now - LastSenseTime;

        /// <summary>Seconds since the pose was last refreshed.</summary>
        public float PoseAge(float now) => now - LastPoseTime;

        // =============================================================================
        // DERIVED
        // =============================================================================

        /// <summary>True when this player's character object is instantiated on this peer.</summary>
        public bool IsLoaded => Player != null;

        /// <summary>
        /// True when there is a live, non-dead player at a known position - i.e. when it is
        /// meaningful for a creature to have an opinion about them at all.
        /// </summary>
        public bool IsPerceivable => PoseValid && !IsDead;

        /// <summary>
        /// Visibility after the player's own concealment is applied:
        /// <c>Visibility * (1 - Hiding) * (1 - Camo)</c>, which is v1
        /// <c>SensingEvaluator.cs:15</c> unchanged.
        ///
        /// It lives here, and is a computed property rather than a stored field, for two reasons.
        /// It is intrinsic - survey §11 classifies this combine as Tier 1, so computing it per
        /// observer was pure waste. And deriving it on read means it can never be stale with
        /// respect to the three inputs, which a cached copy updated by one of four separate
        /// mutators certainly could be. All three inputs are clamped to 0..1 by their own formulas,
        /// so the product is already in range and v1's absence of a clamp here is preserved.
        ///
        /// The per-observer distance falloff and cone attenuation are then applied to THIS value by
        /// the sensing pass, which is where the observer-relative half of the model starts.
        /// </summary>
        public float EffectiveVisibility => Visibility * (1f - Hiding) * (1f - Camo);

        // =============================================================================
        // CONSTRUCTION
        // =============================================================================

        /// <summary>
        /// A profile with no identity and the vanilla-floor sensing defaults.
        /// <see cref="PlayerRegistry"/> calls <see cref="Bind"/> immediately afterwards.
        /// </summary>
        public PlayerProfile()
        {
            ResetSenses();
        }

        // =============================================================================
        // MUTATORS - PlayerRegistry only
        // =============================================================================

        /// <summary>
        /// Attaches this profile to a player. Called by <see cref="PlayerRegistry"/> when a player
        /// joins the roster, and again if their <c>Player</c> object is replaced - which happens on
        /// every death, because <c>Game.SpawnPlayer</c> instantiates a brand new prefab (facts
        /// §1.6) while <see cref="PlayerId"/> stays exactly the same.
        ///
        /// That last sentence is the whole reason the identity is a <c>long</c>: rebinding the
        /// object reference here costs nothing and the creature's accumulated memory of this human
        /// being survives untouched, whereas a ZDOID-keyed model would have orphaned every track.
        ///
        /// The sensing factors are NOT reset. They describe the player, not the object: the same
        /// person, wearing the same armour, in the same weather. Clearing them on respawn would
        /// hand every creature one tick of "no opinion" for no reason. A respawned player's pose
        /// is refreshed by the very next <see cref="RefreshPose"/> anyway.
        /// </summary>
        public void Bind(Player player, long playerId)
        {
            PlayerId = playerId;
            Player = player;
        }

        /// <summary>
        /// Stamps the registry's current roster epoch, marking this profile as still present.
        /// <see cref="PlayerRegistry"/> only.
        /// </summary>
        public void MarkPresent(int epoch)
        {
            RosterEpoch = epoch;
        }

        /// <summary>
        /// Re-reads position, aim point, velocity, crouch and death state from the live
        /// <c>Player</c>. <see cref="PlayerRegistry"/> calls this every tick, not on the roster
        /// cadence - see the POSE section comment for why staleness here is not acceptable.
        ///
        /// Every vanilla dereference below is guarded. Vanilla itself is not: <c>GetVelocity</c>
        /// goes through <c>m_nview</c>, <c>IsCrouching</c> through <c>m_animator</c> and
        /// <c>IsDead</c> through <c>m_nview.GetZDO()</c>, and all three are null-checked here
        /// because <c>Character.Awake</c> resolves them with <c>GetComponent</c>/<c>GetComponentInChildren</c>
        /// (L7308-7316) and a malformed or modded player prefab can leave any of them null. An
        /// exception thrown out of the registry refresh would take the whole sweep with it.
        /// </summary>
        public void RefreshPose(float now)
        {
            LastPoseTime = now;

            Player p = Player;
            if (p == null)
            {
                // Position and AimPoint keep their last values on purpose. Zeroing them would put
                // the player at the world origin for anything that reads them without checking
                // PoseValid, and the origin is a real place a creature can walk to.
                PoseValid = false;
                AimRule = LosAimPoint.None;
                Velocity = Vector3.zero;
                Speed = 0f;
                IsCrouching = false;
                IsDead = true;
                return;
            }

            PoseValid = true;
            Position = p.transform.position;

            // Vanilla answers Vector3.zero for an invalid ZNetView rather than throwing, so the
            // guard here only covers m_nview itself being null, which vanilla does not survive.
            Velocity = p.m_nview != null ? p.GetVelocity() : Vector3.zero;
            Speed = Velocity.magnitude;

            IsDead = p.m_nview != null && p.IsDead();

            if (p.m_animator != null)
            {
                IsCrouching = p.IsCrouching();

                // One implementation of vanilla's endpoint rule, in RaycastUtils. Reached only
                // once the animator guard has passed, because GetAimPoint's first act is to call
                // IsCrouching() and it does not guard the animator itself.
                AimPoint = RaycastUtils.GetAimPoint(p, out LosAimPoint aim);
                AimRule = aim;
            }
            else
            {
                // No animator means no crouch tag can ever be read, and "not crouching" is the
                // vanilla-floor answer: it forfeits the crouch noise reduction and the crouch
                // hiding bonus rather than granting them for free.
                IsCrouching = false;

                // RaycastUtils' own declared degradation for a target it cannot resolve an eye or
                // a collider for, reused rather than re-derived. This is not a second copy of the
                // crouch ternary - it is the documented Root fallback of the one implementation.
                AimPoint = p.transform.position;
                AimRule = LosAimPoint.Root;
            }
        }

        // =============================================================================
        // MUTATORS - the Sensing package (plan WP-4) only
        // =============================================================================
        // Each takes the result AND every term that produced it, in the same order as the matching
        // StealthDebugger.Log* method. Passing the terms rather than only the result costs a few
        // registers and is what makes EmitSenseDebug() possible without the sensing systems having
        // to hold onto their locals or rebuild a string (see StealthDebugger's class comment for
        // the 46-allocations-per-evaluation problem that shaped this).

        /// <summary>
        /// Publishes the visibility factor and its six terms. WP-4's <c>VisibilitySystem</c> owns
        /// the arithmetic; this file owns only the storage.
        /// </summary>
        public void SetVisibility(float visibility, float light, float shadow, float grass,
                                  float weather, float movement, float armor)
        {
            Visibility = visibility;
            VisLight = light;
            VisShadow = shadow;
            VisGrass = grass;
            VisWeather = weather;
            VisMovement = movement;
            VisArmor = armor;
        }

        /// <summary>Publishes the noise factor and its four terms. WP-4's <c>NoiseSystem</c> owns the arithmetic.</summary>
        public void SetNoise(float noise, float movement, float armor, float crouch, float weather)
        {
            Noise = noise;
            NoiseMovement = movement;
            NoiseArmor = armor;
            NoiseCrouch = crouch;
            NoiseWeather = weather;
        }

        /// <summary>Publishes the hiding factor and its three terms. WP-4's <c>HidingSystem</c> owns the arithmetic.</summary>
        public void SetHiding(float hiding, float bush, float grass, float crouch)
        {
            Hiding = hiding;
            HideBush = bush;
            HideGrass = grass;
            HideCrouch = crouch;
        }

        /// <summary>Publishes the camo factor and its two terms. WP-4's <c>CamoSystem</c> owns the arithmetic.</summary>
        public void SetCamo(float camo, float biome, float armor)
        {
            Camo = camo;
            CamoBiome = biome;
            CamoArmor = armor;
        }

        /// <summary>
        /// Publishes the player's biome. Separate from <see cref="SetCamo"/> because it is an
        /// INPUT to the camo formula that is expensive enough to want its own, slower cadence -
        /// a player's biome changes on the scale of minutes, and resolving it is a linear scan.
        /// </summary>
        public void SetBiome(Heightmap.Biome biome, float now)
        {
            Biome = biome;
            LastBiomeTime = now;
        }

        /// <summary>
        /// Publishes the vegetation overlap counts. Separate from the visibility and hiding
        /// setters for the same reason as <see cref="SetBiome"/>: one physics query feeds terms in
        /// two different formulas, and it runs on its own low cadence.
        /// </summary>
        public void SetVegetation(int grassHits, int bushHits, float now)
        {
            GrassHits = grassHits;
            BushHits = bushHits;
            LastVegetationTime = now;
        }

        /// <summary>
        /// Stamps the four factors as freshly computed. Call it once, after the four setters, so
        /// that a half-updated profile is never visible as valid: <see cref="SensesValid"/> is what
        /// consumers gate on, and it must not flip true until every term behind it has been written.
        /// </summary>
        public void MarkSensed(float now)
        {
            LastSenseTime = now;
        }

        /// <summary>
        /// Returns the four factors and their terms to the "SoM has no opinion" state and clears
        /// <see cref="SensesValid"/>.
        ///
        /// THE DEFAULTS ARE NOT ALL ZERO, AND THAT IS DELIBERATE. They are v1's disabled-system
        /// values: visibility 1 (fully visible), noise 0, hiding 0, camo 0. Note the opposite
        /// polarities - <c>VisibilitySystem</c> returns 1f when switched off and <c>NoiseSystem</c>
        /// returns 0f. Both choices point the same way under cross-cutting rule 8: the failure
        /// floor is vanilla, and no default may produce MORE perception than vanilla. Visibility 1
        /// grants no stealth, which is what an unmodded game grants; visibility 0 would blind every
        /// creature on the server the first time a sensing pass was skipped, which is not a floor
        /// but a cheat.
        ///
        /// None of that is an excuse to read them. A consumer that finds <see cref="SensesValid"/>
        /// false has no opinion and must return true so the original runs (rule 9).
        /// </summary>
        public void ResetSenses()
        {
            Visibility = 1f;
            VisLight = 0f;
            VisShadow = 0f;
            VisGrass = 0f;
            VisWeather = 0f;
            VisMovement = 0f;
            VisArmor = 0f;

            Noise = 0f;
            NoiseMovement = 0f;
            NoiseArmor = 0f;
            NoiseCrouch = 0f;
            NoiseWeather = 0f;

            Hiding = 0f;
            HideBush = 0f;
            HideGrass = 0f;
            HideCrouch = 0f;

            Camo = 0f;
            CamoBiome = 0f;
            CamoArmor = 0f;

            Biome = Heightmap.Biome.None;
            LastBiomeTime = 0f;

            GrassHits = 0;
            BushHits = 0;
            LastVegetationTime = 0f;

            LastSenseTime = 0f;
        }

        // =============================================================================
        // DIAGNOSTICS
        // =============================================================================

        /// <summary>
        /// Emits the four player-global sensing lines through <see cref="StealthDebugger"/>, each
        /// individually gated and throttled there.
        ///
        /// This exists so the four lines are printed ONCE PER PLAYER PER TICK, which is what they
        /// describe. v1 printed them from inside the getters, so at 200 observing creatures the
        /// same four identical lines were produced 200 times and then thrown away by the throttle -
        /// after the interpolated strings had already been built and every float boxed.
        ///
        /// Skipped entirely when no <c>Player</c> is loaded: the debugger keys its throttle on the
        /// object's instance id, and every null would share the key 0 and suppress each other.
        /// </summary>
        public void EmitSenseDebug()
        {
            Player p = Player;
            if (p == null) return;

            StealthDebugger.LogVisibility(p, Visibility, VisLight, VisShadow, VisGrass, VisWeather, VisMovement, VisArmor);
            StealthDebugger.LogNoise(p, Noise, NoiseMovement, NoiseArmor, NoiseCrouch, NoiseWeather);
            StealthDebugger.LogHiding(p, Hiding, HideBush, HideGrass, HideCrouch);
            StealthDebugger.LogCamo(p, Camo, CamoBiome, CamoArmor);
        }
    }
}
