namespace ShadowsOfMidgard
{
    /// <summary>
    /// FROZEN PUBLIC API. Do not rename the type, do not move it out of the
    /// <c>ShadowsOfMidgard</c> namespace, do not change either overload's signature, and do not
    /// change what the answer MEANS.
    ///
    /// WHO IS HOLDING THIS. MistsofAvalor resolves the fully-qualified type name
    /// <c>ShadowsOfMidgard.StealthExemption</c> through <c>AccessTools.TypeByName</c>, then
    /// resolves <c>IsExempt</c> with exactly one <c>Character</c> parameter, invokes it with
    /// <c>Invoke(null, ...)</c> and hard-casts the result to <c>bool</c>
    /// (interop survey §2.1-2.2). So the type name, the namespace, the method name, the parameter
    /// list, the <c>static</c>-ness and the <c>bool</c> return are all load-bearing, and old builds
    /// of MistsofAvalor and DvergrAllies are in the wild and cannot be recompiled. The
    /// <c>BaseAI</c> overload is not probed by MistsofAvalor but is v1 public surface and is kept
    /// for the same reason.
    ///
    /// WHAT THE ANSWER MEANS, PRECISELY. "Does this creature's ZDO carry
    /// <c>SoMStealthExempt == 1</c> right now." It is NOT "is SoM's brain off for this creature".
    /// The distinction matters (interop survey §5.0 axiom 3): MistsofAvalor calls this immediately
    /// after stamping the flag, to verify its own write round-tripped through the ZDO. If this
    /// method were re-pointed at SoM's *resolved* opinion, a healthy SoM that decided to run
    /// anyway - or a creature SoM has not reached yet - would read as "the stamp did not take",
    /// and MistsofAvalor would start counting strikes against a working mod. The resolved question
    /// gets its own name on a different type; this one stays literal, forever.
    ///
    /// It is also deliberately a LIVE ZDO read, not a read of the cached
    /// <see cref="CreatureState.IsExempt"/> flag. The cached flag is refreshed on a period and is
    /// what SoM's own hot paths gate on; a verifier asking "did my write land" must see the write
    /// the instant it lands, not up to a second later.
    ///
    /// DvergrAllies writes an explicit <c>0</c> for wild Dvergr and <c>1</c> for its ally prefabs
    /// (DvergrAllies survey), so "present and 0" must keep meaning "not exempt". That is why the
    /// test is <c>== 1</c> against a default of <c>0</c> and never an existence check.
    /// </summary>
    public static class StealthExemption
    {
        /// <summary>
        /// The ZDO key, v1 spelling, frozen.
        ///
        /// It is defined as an alias of <see cref="SoMKeys.Exempt"/> so there is exactly one
        /// string literal in the assembly and the cached hash on <see cref="SoMKeys"/> provably
        /// belongs to the same key this class reads. The const must nevertheless keep its own name
        /// and stay on this type: it is source-compatible API - a consumer compiled against SoM
        /// would reference <c>StealthExemption.ZDOKey</c>, and a <c>const</c> is baked into the
        /// consumer's IL, so deleting it here is a build break there that no amount of runtime
        /// probing recovers from.
        /// </summary>
        public const string ZDOKey = SoMKeys.Exempt;

        // One error line, then silence. This is called from seven-plus patch sites at up to 20 Hz
        // per creature; an unthrottled log from here would be tens of thousands of lines a minute
        // and would bury the one stack trace that could be acted on.
        private static bool _reportedFailure;

        /// <summary>
        /// True when <paramref name="c"/>'s ZDO carries <see cref="ZDOKey"/> set to 1.
        ///
        /// Never throws. Returns <c>false</c> for anything it cannot resolve, which is both v1's
        /// behaviour and the conservative direction: <c>false</c> means "SoM is allowed to run
        /// here", and SoM's own failure floor is vanilla, so the worst case of a wrong <c>false</c>
        /// is vanilla perception - whereas a wrong <c>true</c> would silently opt a creature out of
        /// a mod the player installed.
        /// </summary>
        public static bool IsExempt(Character c)
        {
            // UnityEngine null semantics on purpose: a destroyed Character compares == null through
            // the overloaded operator while still being a live managed reference. Never write this
            // as `c is null`, `ReferenceEquals(c, null)` or `c?.` - all three bypass the operator
            // and would happily march on into a destroyed object.
            if (c == null) return false;

            try
            {
                ZNetView nview = ResolveView(c);
                return ReadExemptFlag(nview);
            }
            catch (System.Exception ex)
            {
                Report(ex);
                return false;
            }
        }

        /// <summary>
        /// The <see cref="BaseAI"/> overload. v1 implemented this as
        /// <c>IsExempt(ai.GetComponent&lt;Character&gt;())</c>; this reaches the same ZDO without
        /// the component hop, because <see cref="BaseAI"/> and <see cref="Character"/> live on the
        /// same GameObject and therefore share one <see cref="ZNetView"/>.
        ///
        /// The Character is still required to exist, purely to keep the frozen semantics
        /// bit-identical: v1 answered <c>false</c> for a BaseAI with no Character (because
        /// <c>IsExempt(null)</c> is <c>false</c>), and that must not quietly become <c>true</c>.
        /// In practice the case is unreachable - <c>BaseAI.Awake</c> dereferences
        /// <c>m_character.m_onDamaged</c> (decompile L4079) and would have thrown long before -
        /// but "unreachable" is not a reason to change a frozen answer.
        /// </summary>
        public static bool IsExempt(BaseAI ai)
        {
            if (ai == null) return false;

            try
            {
                if (ResolveCharacter(ai) == null) return false;
                return ReadExemptFlag(ResolveView(ai));
            }
            catch (System.Exception ex)
            {
                Report(ex);
                return false;
            }
        }

        // =================================================================================
        // THE PERFORMANCE FIX
        // =================================================================================
        //
        // v1 called GetComponent<ZNetView>() on EVERY invocation, from seven patch sites, at up to
        // 20 Hz per creature (brain survey §9). The reviewer measured the component lookup at
        // ~150 ns against ~20 ns for the string hash - so the component lookup, not the hashing,
        // was the real cost, and caching only the hash would have fixed the smaller half.
        //
        // Both halves are fixed here. The hash comes from SoMKeys.ExemptHash and the ZNetView
        // comes off a cached reference, resolved through a three-rung ladder, cheapest first:
        //
        //   1. Character.m_nview / BaseAI.m_nview. SoM compiles against the publicized assembly, so
        //      vanilla's own cached handle - assigned in Awake, identical to what GetComponent
        //      would return - is a plain field load, on the order of a nanosecond. Nothing SoM can
        //      build beats reading the cache the engine already keeps.
        //   2. CreatureState.View from the registry. One dictionary probe (~30 ns). This rung is
        //      not redundant: component Awake order within one GameObject is undefined, so there is
        //      a real window in which BaseAI.Awake has run and assigned its m_nview while
        //      Character.Awake has not, and the registry - which resolves from the BaseAI side -
        //      holds a usable handle when rung 1 does not.
        //   3. GetComponent<ZNetView>(). v1's path, kept only for a creature that is in neither of
        //      the above, i.e. one whose Awake has not run at all. It is correct, it is just slow,
        //      and it is now the rare case rather than every case.
        //
        // All three rungs return the same component for the same GameObject, so the ladder changes
        // only the cost, never the answer.

        private static ZNetView ResolveView(Character c)
        {
            ZNetView nview = c.m_nview;
            if (nview != null) return nview;

            if (CreatureRegistry.TryGet(c, out CreatureState state) && state.View != null)
                return state.View;

            return c.GetComponent<ZNetView>();
        }

        private static ZNetView ResolveView(BaseAI ai)
        {
            ZNetView nview = ai.m_nview;
            if (nview != null) return nview;

            if (CreatureRegistry.TryGet(ai, out CreatureState state) && state.View != null)
                return state.View;

            return ai.GetComponent<ZNetView>();
        }

        private static Character ResolveCharacter(BaseAI ai)
        {
            Character c = ai.m_character;
            if (c != null) return c;

            if (CreatureRegistry.TryGet(ai, out CreatureState state) && state.Creature != null)
                return state.Creature;

            return ai.GetComponent<Character>();
        }

        private static bool ReadExemptFlag(ZNetView nview)
        {
            // IsValid() is m_zdo != null && m_zdo.IsValid() (decompile L70205), so it covers the
            // un-networked and the already-destroyed ZDO in one call. The separate `== null` in
            // front of it is the Unity-destroyed-component check, which IsValid() does not do.
            if (nview == null || !nview.IsValid()) return false;

            ZDO zdo = nview.GetZDO();
            if (zdo == null) return false;

            // The int overload with the pre-hashed key. GetInt(string, ...) re-walks the 16
            // characters of "SoMStealthExempt" through GetStableHashCode on every call
            // (decompile L62563).
            return zdo.GetInt(SoMKeys.ExemptHash, 0) == 1;
        }

        private static void Report(System.Exception ex)
        {
            if (_reportedFailure) return;
            _reportedFailure = true;
            ShadowsOfMidgard.Log?.LogError(
                "[SoM] StealthExemption.IsExempt threw and answered 'not exempt' (further occurrences " +
                $"suppressed). A creature another mod marked exempt may be simulated by SoM: {ex}");
        }
    }
}
