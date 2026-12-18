using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    // Direct component callers bypass MapGenUtility.BiomeAt.
    [HarmonyPatch(typeof(MixedBiomeMapComponent), nameof(MixedBiomeMapComponent.GetBiomeAt))]
    public static class Patch_MixedBiome_ABBandBiomeAt
    {
        // Publish the map and its component together so readers cannot mix two maps.
        private sealed class BandsMemo
        {
            public readonly Map map;

            public readonly ABBandMap bands;

            public BandsMemo(Map map, ABBandMap bands)
            {
                this.map = map;
                this.bands = bands;
            }
        }

        private static BandsMemo memo;

        private static ABBandMap BandsOf(Map map)
        {
            BandsMemo m = memo;
            if (m != null && ReferenceEquals(m.map, map))
            {
                return m.bands;
            }
            ABBandMap bands = ABBands.CompOf(map);
            memo = new BandsMemo(map, bands);
            return bands;
        }

        internal static void ForgetMap(Map map)
        {
            if (map == null || memo?.map == map)
            {
                Forget();
            }
        }

        public static void Forget()
        {
            memo = null;
        }

        private static bool Prefix(MixedBiomeMapComponent __instance, IntVec3 cell,
            ref BiomeDef __result)
        {
            try
            {
                Map map = __instance?.map;
                if (map == null)
                {
                    return true;
                }
                ABBandMap bands = BandsOf(map);
                if (bands == null || !bands.Banded)
                {
                    return true;
                }
                if (!cell.InBounds(map))
                {
                    return true; // vanilla's own out-of-bounds contract
                }
                BiomeDef band = ABBandEnv.BiomeOverride(map, bands, cell);
                if (band == null)
                {
                    return true;
                }
                __result = band;
                return false;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.LevelGen, e, "V2 per-band biome lookup");
            }
            return true;
        }
    }
}
