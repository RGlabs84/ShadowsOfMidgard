using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Which rule produced the target-side endpoint of a line-of-sight cast. Reported by the
    /// diagnostic <see cref="RaycastUtils.HasLineOfSight(Vector3, Character, out Vector3, out Vector3, out LosAimPoint)"/>
    /// overload so a debug line can say which point was aimed at, not merely whether the cast
    /// was clear - "blocked" against the wrong endpoint and "blocked" against the right one
    /// look identical in a log and mean completely different things.
    /// </summary>
    public enum LosAimPoint : byte
    {
        /// <summary>No endpoint could be resolved; there is no target. Never treated as "clear".</summary>
        None = 0,

        /// <summary>Vanilla's standing endpoint: <c>target.m_eye.position</c>.</summary>
        Eye = 1,

        /// <summary>Vanilla's crouching endpoint: <c>target.GetCenterPoint()</c>.</summary>
        Center = 2,

        /// <summary>
        /// Degraded fallback to <c>target.transform.position</c>, used only when the transform
        /// vanilla would have dereferenced is missing. Vanilla throws in this case; SoM cannot,
        /// because it runs inside a patch prefix. Seeing this in a log means a creature or
        /// player prefab is missing its eye transform or its capsule collider.
        /// </summary>
        Root = 3
    }

    /// <summary>
    /// Line-of-sight casts, sharing one mask with the rest of the mod.
    /// </summary>
    public static class RaycastUtils
    {
        // WHY THERE IS NO PRIVATE MASK HERE. v1 kept its own lazily-cached
        // LayerMask.GetMask("Default","static_solid","Default_small","piece","terrain",
        // "viewblock","vehicle") - a hand-copy of vanilla BaseAI.m_viewBlockMask (L4027). It
        // was correct on the day it was written and would have gone silently wrong the first
        // time the game edited that list, with SoM and vanilla then disagreeing about identical
        // geometry. LayerMasks.ViewBlock is now the single source of truth: it resolves lazily
        // (m_viewBlockMask is 0 until the first BaseAI.Awake runs, so an eager read is
        // deterministically wrong) and cross-checks the derivations against each other.
        //
        // WHY VEGETATION IS DELIBERATELY NOT IN THAT MASK. Bushes and grass already soften
        // detection through HidingSystem, and letting them hard-block sight as well
        // double-counted cover and left mobs blind in any forest - a creature standing in a
        // Black Forest could not see a player two metres away. Cover is modelled as a soft
        // visibility penalty, never as an occluder.
        //   Verified correction to the v1 comment, which claimed the mask "excludes the
        // vegetation layer": Valheim has no layer called "vegetation" (the only hit in the
        // decompile is a console command name, L36549). What the rule really means is that
        // nothing beyond vanilla's seven view-block layers may ever be added here - the
        // temptation to "fix" LOS by adding a vegetation-bearing layer is exactly the mistake
        // this note exists to prevent.

        // Endpoints closer together than this are treated as trivially clear. Vanilla casts a
        // zero-length ray in that situation (L4617 with a zero-magnitude delta); PhysX answers
        // "no hit" but the normalised direction is (0,0,0), which some Unity versions complain
        // about. Nothing can be between two coincident points, so answering directly is both
        // cheaper and quieter, and agrees with vanilla's result.
        private const float MIN_CAST_LENGTH = 1e-4f;

        /// <summary>
        /// True when nothing on the view-block mask lies between the two points.
        ///
        /// Deliberately shaped like vanilla's own cast (L4617): origin, normalised direction,
        /// explicit distance. Characters live on the "character" layer, which is not in the
        /// mask, so any hit at all is a genuine occluder rather than the target itself.
        /// </summary>
        public static bool HasLineOfSight(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float dist = delta.magnitude;

            if (dist <= MIN_CAST_LENGTH)
                return true;

            // delta / dist is delta.normalized, reusing the magnitude already computed.
            // Vanilla writes .normalized and .magnitude separately and pays for two square
            // roots; the ray is identical either way.
            return !Physics.Raycast(from, delta / dist, dist, LayerMasks.ViewBlock);
        }

        /// <summary>
        /// Line-of-sight from an observer's eye point to a target, aimed at exactly the point
        /// vanilla aims at, reporting the endpoints that were actually used.
        ///
        /// The reporting exists because a mismatched endpoint is the failure mode that looks
        /// like nothing: SoM and vanilla cast against the same geometry, disagree, and the only
        /// evidence is a creature that behaves inconsistently between FindEnemy and UpdateTarget.
        /// Logging the pair makes that visible in one line.
        /// </summary>
        /// <returns>False when there is no target - never "clear". Vanilla returns false for a
        /// null target at L4587, and the failure floor is vanilla.</returns>
        public static bool HasLineOfSight(Vector3 eyePoint, Character target,
                                          out Vector3 from, out Vector3 to, out LosAimPoint aim)
        {
            from = eyePoint;
            to = GetAimPoint(target, out aim);

            if (aim == LosAimPoint.None)
                return false;

            return HasLineOfSight(from, to);
        }

        /// <summary>
        /// The point vanilla's CanSeeTarget aims at:
        /// <c>target.IsCrouching() ? target.GetCenterPoint() : target.m_eye.position</c> (L4615).
        ///
        /// This is the one definition of the target-side endpoint in the mod - resolve it here
        /// rather than repeating the ternary, because a divergence of a few centimetres between
        /// SoM's endpoint and vanilla's is enough to make the two disagree about a doorway.
        ///
        /// Vanilla dereferences m_eye and m_collider unguarded and throws on a prefab that lacks
        /// them. SoM runs inside a patch prefix where a throw propagates into FindEnemy, so the
        /// dereferences are guarded and degrade toward the root transform instead, reporting the
        /// degradation through <paramref name="which"/>.
        /// </summary>
        public static Vector3 GetAimPoint(Character target, out LosAimPoint which)
        {
            if (target == null)
            {
                which = LosAimPoint.None;
                return Vector3.zero;
            }

            if (target.IsCrouching())
            {
                CapsuleCollider col = target.GetCollider();
                if (col != null)
                {
                    which = LosAimPoint.Center;
                    return col.bounds.center;
                }
            }
            else
            {
                Transform eye = target.m_eye;
                if (eye != null)
                {
                    which = LosAimPoint.Eye;
                    return eye.position;
                }
            }

            which = LosAimPoint.Root;
            return target.transform.position;
        }

        /// <summary>
        /// True when nothing on the view-block mask is overhead within 50 m - i.e. the point is
        /// outdoors rather than under a roof or an overhang.
        /// </summary>
        public static bool SkyVisible(Vector3 pos)
        {
            return !Physics.Raycast(pos, Vector3.up, 50f, LayerMasks.ViewBlock);
        }
    }
}
