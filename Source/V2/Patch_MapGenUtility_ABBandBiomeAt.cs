using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow;
[HarmonyPatch(typeof(MapGenUtility), "BiomeAt")]
// Run before Geological Landforms (600), which can skip the component lookup.
[HarmonyPriority(700)]
public static class Patch_MapGenUtility_ABBandBiomeAt
{
    private static bool Prefix(Map map, IntVec3 c, ref BiomeDef __result)
    {
        try
        {
            if (map == null)
            {
                return true;
            }

            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !c.InBounds(map))
            {
                return true;
            }

            BiomeDef biomeDef = ABBandEnv.BiomeOverride(map, bands, c);
            if (biomeDef == null)
            {
                return true;
            }

            __result = biomeDef;
            return false;
        }
        catch (Exception e)
        {
            ABGuard.Disable(ABGuard.LevelGen, e, "V2 per-band MapGenUtility.BiomeAt");
        }

        return true;
    }
}
