using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Per-floor biome and wind rules for a shared map.</summary>
    public static class ABBandEnv
    {
        /// <summary>Default wind turbine output multipliers above the surface.</summary>
        public static readonly float[] DefaultSkyWindFactors = { 1.15f, 1.3f, 1.5f };

        private static float FromTable(List<float> snapshot, List<float> configured,
            float[] fallback, int index)
        {
            List<float> table = snapshot != null && snapshot.Count > 0 ? snapshot : configured;
            if (table == null || table.Count == 0)
            {
                table = null;
            }
            int count = table != null ? table.Count : fallback.Length;
            if (index < count)
            {
                return table != null ? table[index] : fallback[index];
            }
            // Continue the last step above the configured levels.
            float last = table != null ? table[count - 1] : fallback[count - 1];
            float prev = count >= 2
                ? (table != null ? table[count - 2] : fallback[count - 2])
                : last;
            return last + (last - prev) * (index - count + 1);
        }

        private static BiomeDef undergroundBiome;

        private static BiomeDef skyBiome;

        public static BiomeDef BiomeOf(Map map, IntVec3 cell)
        {
            return BiomeOf(map, ABBands.CompOf(map), cell);
        }

        public static BiomeDef BiomeOf(Map map, ABBandMap bands, IntVec3 cell)
        {
            if (map == null)
            {
                return null;
            }
            if (bands == null || !bands.Banded)
            {
                return map.Biome;
            }
            return BiomeOverride(map, bands, cell) ?? map.Biome;
        }

        // Both prefixes leave the entire surface slot to vanilla or Geological Landforms.
        // Read the saved layout once per lookup. Older maps can have wider seams.
        internal static BiomeDef BiomeOverride(Map map, ABBandMap bands, IntVec3 cell)
        {
            int slot = bands.Slot;
            int surfaceStart = bands.surfaceBand * slot;
            // Match BandOf's clamping for BiomeOf callers outside the map.
            bool below = cell.z < surfaceStart && bands.surfaceBand > 0;
            bool above = cell.z >= surfaceStart + slot && bands.surfaceBand < bands.bandCount - 1;
            if (!below && !above)
            {
                return null;
            }

            if (ABOrbitRules.InVacuum(map))
            {
                return map.Biome;
            }
            if (below)
            {
                return BasementBiomeOf(map, bands);
            }
            if (ABMod.Settings != null && ABMod.Settings.skyBiomeInherit)
            {
                // Seam cells inherit the last playable row. Query the live surface grid.
                cell.z = surfaceStart + Math.Min(cell.z % slot, bands.bandHeight - 1);
                return (cell.InBounds(map) ? map.BiomeAt(cell) : null) ?? map.Biome;
            }

            return skyBiome ?? (skyBiome = DefDatabase<BiomeDef>.GetNamedSilentFail("AB_OpenSky")) ?? map.Biome;
        }

        internal static BiomeDef BasementBiomeOf(Map map, ABBandMap bands) =>
            bands.basementBiome ?? (undergroundBiome ??= DefDatabase<BiomeDef>.GetNamedSilentFail("AB_Underground"))
            ?? map.Biome;

        /// <summary>Wind turbine output multiplier for a level. 0 underground.</summary>
        public static float WindFactorForLevel(ABBandMap bands, int level)
        {
            if (level == 0)
            {
                return 1f;
            }
            if (level < 0)
            {
                return 0f;
            }
            return FromTable(bands?.climateWind, ABMod.Settings?.skyWindFactors,
                DefaultSkyWindFactors, level - 1);
        }

        public static float WindFactorForLevel(int level)
        {
            return WindFactorForLevel(null, level);
        }
    }

    // REMOVED 2026-07-28: Patch_WildPlantSpawner_ABBandDensity.
    //
    // It postfixed GetBaseDesiredPlantsCountAt to scale by the band biome's plantDensity
    // and to hard-zero the basement. Both jobs are now done correctly upstream by
    // ABBandBiome, and keeping it would actively cause bugs:
    //
    //  - DOUBLE COUNTING. GetBaseDesiredPlantsCountAt is FERTILITY only (it returns
    //    fertilityGrid.FertilityAt). Vanilla applies biome density separately, in
    //    CalculateDesiredPlants, as `map.BiomeAt(forCell).plantDensity * ...`. Once
    //    BiomeAt is band-aware that multiply is already band-correct, so scaling here too
    //    squared the density factor.
    //  - THE BASEMENT HARD-ZERO blocked the whole point of cavern support: flora would be
    //    seeded at generation and could then never regrow. Plain rock still yields no
    //    plants without it, because rough stone terrain has zero fertility.
    //    AB_Underground inherits vanilla's underground plant density.
    //
    // Net: one fewer patch, and the sky band's vegetation now regrows on its own.
}
