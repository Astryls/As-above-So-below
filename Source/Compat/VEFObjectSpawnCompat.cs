using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>VEF scatters its <c>ObjectSpawnsDef</c> things over every cell of the map once
    /// generation is done. Keep them on the ground: the ground floor and the mountaintops
    /// above it, not open air, rooftops, wall tops, basements or the gaps between floors.</summary>
    [HarmonyPatch]
    internal static class Patch_VEFObjectSpawns_ABGroundCells
    {
        private static MethodInfo TargetMethod()
        {
            Type spawner = AccessTools.TypeByName("VEF.Maps.VanillaExpandedFramework_MapGenerator_GenerateMap_Patch");
            Type def = AccessTools.TypeByName("VEF.Maps.ObjectSpawnsDef");
            return spawner == null || def == null ? null
                : AccessTools.DeclaredMethod(spawner, "CanSpawnAt", new[] { typeof(IntVec3), typeof(Map), def });
        }

        private static bool Prepare() => TargetMethod()?.ReturnType == typeof(bool);

        private static void Postfix(IntVec3 __0, Map __1, ref bool __result)
        {
            if (!__result)
            {
                return;
            }
            ABBandMap bands = ABBands.CompOf(__1);
            if (bands == null || !bands.Banded)
            {
                return;
            }
            int band = bands.BandOf(__0);
            TerrainDef terrain = __1.terrainGrid.TerrainAt(__0);
            __result = band >= bands.surfaceBand && !bands.InGutter(__0)
                && !ABBands.OpenOnFloor(bands, band, terrain) && terrain != ABDefOf.AB_WallTop
                && !ABBands.IsRooftop(terrain);
        }
    }
}
