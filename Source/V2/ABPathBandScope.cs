using System;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>Pathing diagnostics (request counts) and heuristic tuning.</summary>
    public static class ABPathBandScope
    {
        // ---- diagnostics ----------------------------------------------------

        public static void ResetStats()
        {
            ABPerfStats.ResetPath();
        }

        public static string Report()
        {
            var sb = new StringBuilder();
            sb.AppendLine("AB2 PATHING REPORT");
            sb.AppendLine("  heuristic multiplier: " + HeuristicBoost().ToString("0.00")
                + (Mathf.Approximately(HeuristicBoost(), 1f) ? " (off, vanilla accuracy)" : ""));
            sb.AppendLine("  same-island-first: "
                + Patch_GenClosest_ABSameIslandFirst.localHits + " local picks, "
                + Patch_GenClosest_ABSameIslandFirst.fallbacks + " cross-island fallbacks");
            sb.AppendLine("  mech command range: "
                + Patch_MechanitorTracker_ABBandLocalRange.rescued
                + " cross-band orders permitted (0 with no mechanitor, or if no order was "
                + "ever aimed at another level)");
            sb.Append(ABPerfStats.PathReport());
            return sb.ToString();
        }


        internal static float HeuristicBoost()
        {
            ABSettings s = ABMod.Settings;
            return s == null ? 1f : Mathf.Clamp(s.pathHeuristic, MinHeuristic, MaxHeuristic);
        }

        public const float MinHeuristic = 1f;

        public const float MaxHeuristic = 2.5f;
    }

    /// <summary>Counts synchronous path requests (FindPathNow) for the pathing report.</summary>
    [HarmonyPatch]
    public static class Patch_PathFinder_ABCountSyncRequest
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(PathFinder), nameof(PathFinder.FindPathNow), new[]
            {
                typeof(IntVec3),
                typeof(LocalTargetInfo),
                typeof(TraverseParms),
                typeof(PathFinderCostTuning?),
                typeof(PathEndMode),
                typeof(PathRequest.IPathGridCustomizer)
            });
        }
        private static void Prefix(Map ___map)
        {
            ABPerfStats.NoteRequest(___map, sync: true);
        }

    }

    /// <summary>Counts asynchronous path requests for the pathing report.</summary>
    [HarmonyPatch(typeof(PathFinder), nameof(PathFinder.PushRequest))]
    public static class Patch_PathFinder_ABCountAsyncRequest
    {
        private static bool Prefix(PathRequest request)
        {
            if (request == null || request.ResultIsReady || request.Cancelled)
            {
                return true;
            }

            ABPerfStats.NoteRequest(request.map, sync: false);
            return true;
        }
    }

    /// <summary>Applies the pathfinding slider on maps with floors. Above 1, a search visits fewer cells but may return
    /// a slightly longer path. Vanilla does the same for animals (1.75). A search without a pawn, as in map generation, is unchanged.</summary>
    [HarmonyPatch(typeof(PathFinder), "DetermineHeuristicStrength")]
    public static class Patch_PathFinder_ABHeuristicStrength
    {
        private static void Postfix(Pawn pawn, ref float __result)
        {
            if (pawn == null)
            {
                return;
            }

            Map map = pawn.Map;
            if (map != null && ABBands.Banded(map))
            {
                float num = ABPathBandScope.HeuristicBoost();

                if (!(num <= 1f))
                {
                    __result = Mathf.Max(__result, num);
                }
            }
        }
    }
}
