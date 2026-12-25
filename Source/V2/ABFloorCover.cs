using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Runs vanilla's snow and pollution steps on one floor at a time. The map's own pass covers
    /// the ground only, and floor dressing runs them on each upper floor once it is made. Basements get
    /// neither, like vanilla's underground maps.</summary>
    [HarmonyPatch]
    internal static class ABFloorCover
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GenStep_Snow), nameof(GenStep_Snow.Generate));
            yield return AccessTools.Method(typeof(GenStep_Pollution), nameof(GenStep_Pollution.Generate));
        }

        private static void Prefix(Map map, out bool __state)
        {
            __state = false;
            if (!ABBandScope.Active && ABRandomFloors.TryGenerationRect(map, out CellRect ground))
            {
                __state = true;
                ABBandScope.Push(map, ground, false);
            }
        }

        private static void Finalizer(bool __state)
        {
            if (__state)
            {
                ABBandScope.Pop();
            }
        }

        /// <summary>Runs the map's own steps of this kind on one floor, if it has any.</summary>
        internal static void Run<T>(Map map, int band, CellRect floor) where T : GenStep
        {
            foreach (GenStepWithParams step in ABBandDressing.CapturedSteps)
            {
                if (!(step.def.genStep is T genStep))
                {
                    continue;
                }
                ABBandScope.Push(map, floor, false);
                // Vanilla places pollution by its distance from the map's centre.
                ABBandScope.FloorIsMap = true;
                Rand.PushState(Gen.HashCombineInt(map.Tile.GetHashCode(), Gen.HashCombineInt(step.def.index, band * 7919)));
                try
                {
                    genStep.Generate(map, step.parms);
                }
                catch (Exception e)
                {
                    Log.Error(ABLog.Tag + " V2: " + step.def.defName + " failed on floor " + band + ": " + e);
                }
                finally
                {
                    Rand.PopState();
                    ABBandScope.Pop();
                }
            }
        }
    }

    // Pollution spreads from cell to cell and would run across the gap onto the next floor.
    [HarmonyPatch(typeof(PollutionGrid), nameof(PollutionGrid.EverPollutable))]
    internal static class Patch_PollutionGrid_ABFloorOnly
    {
        private static bool Prefix(Map ___map, IntVec3 cell) =>
            !ABBandScope.Active || !ABBandScope.AppliesTo(___map) || ABBandScope.Rect.Contains(cell);
    }
}
