using System;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Lets `JobGiver_ExitMap` path to the dig exit it was just given. `FindPathNow` first asks
    /// vanilla's reachability, which in dig mode never takes a stair and so refuses an exit on
    /// another floor. While the job giver runs for a pawn, the one request that
    /// `ABFloorEdges.TryFindDigExit` has already proved for that pawn passes. Every other
    /// request, raiders' included, keeps vanilla's answer.
    /// </summary>
    internal static class ABDigExitPath
    {
        internal sealed class Search
        {
            internal Pawn Pawn;
            internal IntVec3 Spot = IntVec3.Invalid;
        }

        /// <summary>The job giver call in progress, or null outside one.</summary>
        [ThreadStatic]
        internal static Search Current;

        internal static void Forget(Pawn pawn)
        {
            if (Current != null && Current.Pawn == pawn)
            {
                Current.Spot = IntVec3.Invalid;
            }
        }

        internal static void Prove(Pawn pawn, TraverseMode mode, IntVec3 spot)
        {
            if (Current != null && Current.Pawn == pawn && mode == TraverseMode.PassAllDestroyableThings)
            {
                Current.Spot = spot;
            }
        }

        internal static bool IsProved(Map map, IntVec3 start, LocalTargetInfo dest, TraverseParms parms) =>
            Current is { } search && search.Spot.IsValid && parms.pawn == search.Pawn
            && parms.mode == TraverseMode.PassAllDestroyableThings && !dest.HasThing && dest.Cell == search.Spot
            && search.Pawn.Map == map && search.Pawn.Position == start;
    }

    [HarmonyPatch(typeof(JobGiver_ExitMap), "TryGiveJob")]
    public static class Patch_JobGiver_ExitMap_ABDigExitScope
    {
        private static void Prefix(Pawn pawn, out ABDigExitPath.Search __state)
        {
            __state = ABDigExitPath.Current;
            ABDigExitPath.Current = new ABDigExitPath.Search { Pawn = pawn };
        }

        private static void Finalizer(ABDigExitPath.Search __state)
        {
            ABDigExitPath.Current = __state;
        }
    }

    [HarmonyPatch(typeof(PathRequest), "ValidateInt")]
    public static class Patch_PathRequest_ABDigExit
    {
        private static void Postfix(Map ___map, IntVec3 ___start, LocalTargetInfo ___dest, TraverseParms ___traverseParms,
            ref bool __result)
        {
            if (!__result && ABDigExitPath.IsProved(___map, ___start, ___dest, ___traverseParms))
            {
                __result = true;
            }
        }
    }
}
