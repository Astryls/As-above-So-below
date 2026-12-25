using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Vanilla borders rock and platforms wherever a space map's tile isn't drawn, and hangs the
    /// asteroid's underside below them. That is right on the surface. Upper floors get the mod's
    /// rock lip and edge lines there, as on the ground, so vanilla's would double them.
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_TerrainEdges_ABUpperFloors
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(SectionLayer_TerrainEdges), "ShouldDrawRockEdges");
            yield return AccessTools.DeclaredMethod(typeof(SectionLayer_TerrainEdges), "ShouldDrawLoop");
        }

        private static void Postfix(Section ___section, IntVec3 c, ref bool __result)
        {
            if (__result && ABBands.LevelOf(___section.map, c) > 0 && ABGuard.On(ABGuard.Rendering))
            {
                __result = false;
            }
        }
    }
}
