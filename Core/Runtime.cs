using System;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The one global switch, plus the guarded-call helpers every patch body uses.
    ///
    /// WHY A GLOBAL SWITCH. The acceptance criterion for the patch layer is that with
    /// <see cref="Active"/> false the game is byte-for-byte vanilla. That is only testable
    /// if there is exactly one flag, checked at the top of every prefix, that makes every
    /// patch return true and write nothing. Scattering per-system enable checks through the
    /// patch bodies gives you a dozen half-off states instead of one off state.
    /// </summary>
    public static class Runtime
    {
        /// <summary>
        /// False until the world is up and the registry has been initialised, and false again
        /// on teardown. Every patch prefix returns "no opinion" while this is false.
        /// </summary>
        public static bool Active;

        /// <summary>
        /// Set when a capability the patch layer depends on failed to bind. SoM stays loaded
        /// and keeps its read-only surfaces alive, but stops overriding perception - the
        /// failure floor is vanilla, and a degraded SoM must never perceive MORE than vanilla.
        /// </summary>
        public static bool Degraded;

        /// <summary>Human-readable reason for <see cref="Degraded"/>, surfaced in logs and the HUD.</summary>
        public static string DegradedReason = "";

        /// <summary>
        /// Trips the degraded flag once, loudly. Idempotent: repeated calls keep the FIRST
        /// reason, because the first failure is the cause and everything after it is fallout.
        /// </summary>
        public static void Degrade(string reason)
        {
            if (Degraded) return;
            Degraded = true;
            DegradedReason = reason ?? "unspecified";
            ShadowsOfMidgard.Log?.LogError(
                $"[SoM] DEGRADED - perception override disabled, falling back to vanilla. Reason: {DegradedReason}");
        }

        /// <summary>True when SoM is allowed to hold an opinion about perception.</summary>
        public static bool Perceiving => Active && !Degraded;

        /// <summary>
        /// Runs a patch body and swallows anything it throws.
        ///
        /// An exception escaping a prefix on BaseAI.CanSenseTarget propagates into
        /// MonsterAI.FindEnemy, which is called from FixedUpdate for every loaded creature -
        /// it is not recoverable and it is not rate-limited. Every patch body goes through
        /// here or through <see cref="GuardBool"/>.
        /// </summary>
        public static void Guard(string site, Action body)
        {
            try { body(); }
            catch (Exception ex) { Report(site, ex); }
        }

        /// <summary>
        /// Guarded call for a prefix that must return a __runOriginal value. On any exception
        /// the answer is <c>true</c> - run the original, let vanilla decide. Rule 9: there is no
        /// path where SoM skips the original and writes a value it is not confident about.
        /// </summary>
        public static bool GuardBool(string site, Func<bool> body)
        {
            try { return body(); }
            catch (Exception ex) { Report(site, ex); return true; }
        }

        /// <summary>
        /// The throttled reporter behind <see cref="Guard"/> and <see cref="GuardBool"/>, exposed
        /// for callers that must NOT allocate.
        ///
        /// WHY THIS IS PUBLIC AND WHY THE PATCH BODIES USE IT INSTEAD OF <see cref="Guard"/>.
        /// <c>Guard</c> takes an <c>Action</c> and <c>GuardBool</c> a <c>Func&lt;bool&gt;</c>. Every
        /// real patch body needs its own arguments - <c>__instance</c>, the target, the frame clock -
        /// so the lambda captures, and a capturing lambda is a heap allocation at the call site,
        /// every call. These run inside <c>FindEnemy</c> and <c>UpdateTarget</c>: up to 20 Hz per
        /// target-holding creature, per creature, forever. That is a steady-state allocation stream
        /// in the layer whose stated budget is zero, to save typing <c>try</c>.
        ///
        /// So a patch body writes the try/catch by hand and calls this from the catch. The GUARD is
        /// still universal - every body is wrapped - and the reporting POLICY stays in one place,
        /// which is the half that actually mattered. <c>Scheduler</c>, <c>CreatureRegistry</c> and
        /// <c>BehaviorSystem</c> each reached the same conclusion independently and each say so.
        /// </summary>
        public static void ReportFault(string site, Exception ex) => Report(site, ex);

        // One error line per site, then silence. A patch that throws throws every frame for
        // every creature; unthrottled that is tens of thousands of lines a minute and it buries
        // the stack trace that would let you fix it.
        private static readonly System.Collections.Generic.HashSet<string> _reported =
            new System.Collections.Generic.HashSet<string>();

        private static void Report(string site, Exception ex)
        {
            if (_reported.Add(site))
                ShadowsOfMidgard.Log?.LogError($"[SoM] Exception in {site} (further occurrences suppressed): {ex}");
        }

        /// <summary>Clears the suppression set so a reload reports fresh failures. Teardown only.</summary>
        public static void ResetErrorSuppression() => _reported.Clear();
    }
}
