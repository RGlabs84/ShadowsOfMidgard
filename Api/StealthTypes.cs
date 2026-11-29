using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // FROZEN PUBLIC ENUMS
    // =====================================================================================
    // These five enums are part of the v1 public surface. Sibling mods reflection-probe
    // ShadowsOfMidgard.AwarenessData and read these values off it, and SoM's own code
    // compares alertness with >= throughout, so BOTH the names AND the ordinal order are
    // load-bearing. Copied member-for-member from v1 Systems/UnifiedStealthTypes.cs.
    // Nothing may be inserted, reordered or renamed. Additions go on the end only.
    // =====================================================================================

    // ALERTNESS STATES
    public enum VanillaAlertness
    {
        Unaware,
        Suspicious,
        Alerted,
        Engaged
    }

    // BEHAVIORAL ACTIONS
    public enum AIBehaviorAction
    {
        Idle,
        Patrol,
        Search,
        Pursue,
        Flee,
        Attack,
        CallForHelp,
        Investigate,
        StrategicRetreat
    }

    // MOVEMENT STRATEGIES
    public enum MovementStrategy
    {
        None,
        TowardPlayer,
        TowardLastSeen,
        AwayFromPlayer,
        Evasive,
        StrategicDist
    }

    // TARGET PRIORITY
    public enum TargetPriority
    {
        None,
        Secondary,
        Confirmed,
        Immediate
    }

    // FLEE REASON
    public enum FleeReason
    {
        None,
        HealthCritical,
        StrategicRetreat,
        Overwhelming,
        Grouping
    }

    // =====================================================================================
    // FROZEN PUBLIC DIRECTIVE STRUCTS
    // =====================================================================================
    // Reachable from StealthDecision, which v1 exposed. Field names and types are frozen
    // for the same reason as the enums above.
    // =====================================================================================

    // MOVEMENT DIRECTIVE
    public struct MovementDirective
    {
        public Vector3 Direction;
        public float Speed;
        public bool ShouldRun;
        public MovementStrategy Strategy;
    }

    // COMBAT DIRECTIVE (VANILLA-INTEGRATED)
    public struct CombatDirective
    {
        public bool ShouldAttack;
        public bool ShouldKeepDistance;
        public float OptimalAttackRange;
        public float AggressionLevel;
        public bool FavorDefense;
        public float DamageThreshold;
    }

    // GROUP BEHAVIOR PACKET
    public struct GroupBehavior
    {
        public bool CallForHelp;
        public bool CoordinatedAttack;
        public float AlertRadius;
        public int MinAlliesForGroupAction;
    }

    // FLEE DIRECTIVE
    public struct FleeDirective
    {
        public bool ShouldFlee;
        public FleeReason Reason;
        public Vector3 FleeTarget;
        public float ReturnWaitTime;
        public float HealthThreshold;
        public bool IsStrategicRetreat;
    }
}
