using System;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Per-floor biome rules for a shared map.</summary>
    public static class ABBandEnv
    {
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
    }
}
