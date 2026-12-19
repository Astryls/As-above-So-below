using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Per-floor biome and climate rules for a shared map.</summary>
    public static class ABBandEnv
    {
        /// <summary>Degrees offset from the map's outdoor temperature, per level.
        /// Underground is stable and cool.</summary>
        private const float BasementTempOffset = -6f;

        /// <summary>
        /// ⚠ THE LAPSE RATE IS NOT LINEAR, AND THE OLD COMMENT HERE WAS WRONG.
        ///
        /// It used to be a single -4/level constant, justified by "vanilla melts snow using
        /// each CELL's own temperature, so a cold high level keeps its snow". That is FALSE.
        /// <c>SteadyEnvironmentEffects.SteadyEnvironmentEffectsTick</c> computes
        /// <c>outdoorMeltAmount = MeltAmountAt(map.mapTemperature.OutdoorTemp)</c> ONCE PER
        /// TICK FOR THE WHOLE MAP and applies it to every outdoor cell. It never consults
        /// <c>GenTemperature.TryGetTemperatureForCell</c>, which is the only thing this
        /// offset patches - so the sky levels melted at exactly the surface's rate and the
        /// snow line has never once worked. Fixed by
        /// <see cref="Patch_SteadyEnvironmentEffects_ABBandSnow"/>, which is what finally
        /// makes these numbers mean something.
        ///
        /// The curve ACCELERATES rather than stepping evenly, because the three levels are
        /// meant to read as three different places rather than three equal increments:
        ///   +1  -7   a cool upland. Seasons unchanged, just brisker.
        ///   +2 -16   THE SEASONAL SNOW LINE - white in winter, bare in high summer. This
        ///            band straddling 0 across the year is the whole point; it is what makes
        ///            altitude legible at a glance.
        ///   +3 -35   a permanent cap in any ordinary biome. Chosen so a temperate summer
        ///            (~30) still lands at -5, while a desert (~45) or a heat wave DOES thaw
        ///            it - melting the cap is meant to be possible, just extreme.
        /// Deliberately NO ceiling clamp: the melt has to stay a consequence of real
        /// temperature, or an extreme biome could never overcome it.
        ///
        /// Levels beyond the table extrapolate at the last step so a taller stack stays
        /// monotonic instead of falling off the end of the array.
        /// </summary>
        public static readonly float[] DefaultSkyTempOffsets = { -7f, -16f, -35f };

        /// <summary>Deep rock does NOT keep getting colder - it converges on a stable
        /// temperature, and real caves warm again with depth. Flat by default; a geothermal
        /// or a freezing gradient is now the player's call rather than ours.</summary>
        public static readonly float[] DefaultDeepTempOffsets = { -6f, -6f, -6f };

        /// <summary>Wind multiplier by level. Exposed ridges catch more wind, and this is
        /// the one place altitude pays the player back for the cold. Applied to wind TURBINE
        /// output only (see <see cref="Patch_CompPowerPlantWind_ABAltitudeWind"/>), not to
        /// the map's wind speed itself, which is a single per-map value driving plant sway
        /// and weather visuals.
        ///
        /// Below the surface it is ZERO: there is no wind in a sealed basement. Vanilla's
        /// own roof check in RecalculateBlockages very likely zeroes a buried turbine
        /// already, but stating it here means the rule does not depend on that.</summary>
        public static readonly float[] DefaultSkyWindFactors = { 1.15f, 1.3f, 1.5f };

        /// <summary>
        /// CLIMATE IS SNAPSHOTTED PER COLONY, NOT READ LIVE FROM SETTINGS.
        ///
        /// <c>ABBandMap.SnapshotClimate</c> copies the settings onto the map component at
        /// generation and scribes them, exactly as the band layout itself is. Reading the
        /// live settings instead would re-climate every EXISTING save the moment a slider
        /// moved - dragging a settings bar would trigger global warming in a colony that had
        /// been running for three years, silently melting its snow line and killing its
        /// crops. A colony's climate is part of the world it was generated into.
        ///
        /// Falls back to the settings, then to the defaults above, so a map generated before
        /// snapshotting existed (or one mid-generation, before Setup runs) still answers
        /// sensibly.
        /// </summary>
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
            // Past the table: continue at the last step rather than clamping, so an eighth
            // level is colder than the seventh instead of identical to it.
            float last = table != null ? table[count - 1] : fallback[count - 1];
            float prev = count >= 2
                ? (table != null ? table[count - 2] : fallback[count - 2])
                : last;
            return last + (last - prev) * (index - count + 1);
        }

        /// <summary>
        /// True when this banded map's EFFECTIVE temperature offsets contain any nonzero
        /// entry - the demand test for ABPatchLifecycle, sited HERE so it can only mirror
        /// <see cref="FromTable"/>'s tier rule (snapshot if present, else live settings,
        /// else compiled defaults) rather than re-derive it and drift (rule 62).
        ///
        /// A null settings object returns true: FromTable would fall through to the
        /// compiled default tables, which are nonzero, so the patch must be on. All-zero
        /// tables extrapolate to zero past the end, so zero tables genuinely mean "off".
        /// </summary>
        public static bool AnyOffsetConfigured(ABBandMap bands)
        {
            ABSettings s = ABMod.Settings;
            List<float> sky = bands?.climateSky != null && bands.climateSky.Count > 0
                ? bands.climateSky
                : s?.skyTempOffsets;
            List<float> deep = bands?.climateDeep != null && bands.climateDeep.Count > 0
                ? bands.climateDeep
                : s?.deepTempOffsets;
            if (sky == null || sky.Count == 0 || deep == null || deep.Count == 0)
            {
                return true; // a missing tier falls back to the nonzero compiled defaults
            }
            for (int i = 0; i < sky.Count; i++)
            {
                if (sky[i] != 0f)
                {
                    return true;
                }
            }
            for (int i = 0; i < deep.Count; i++)
            {
                if (deep[i] != 0f)
                {
                    return true;
                }
            }
            return false;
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

        /// <summary>Temperature offset for a level, preferring the colony's own snapshot.
        /// Pass the band component wherever it is already in hand - the temperature patch
        /// alone runs this hundreds of thousands of times per sample.</summary>
        public static float TempOffsetForLevel(ABBandMap bands, int level)
        {
            if (level == 0)
            {
                return 0f;
            }
            ABSettings s = ABMod.Settings;
            if (level > 0)
            {
                return FromTable(bands?.climateSky, s?.skyTempOffsets,
                    DefaultSkyTempOffsets, level - 1);
            }
            return FromTable(bands?.climateDeep, s?.deepTempOffsets,
                DefaultDeepTempOffsets, -level - 1);
        }

        /// <summary>Settings-only overload, for callers with no map in hand (the settings
        /// preview, principally).</summary>
        public static float TempOffsetForLevel(int level)
        {
            return TempOffsetForLevel(null, level);
        }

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

    /// <summary>
    /// Per-band outdoor temperature. Only affects cells that are actually outdoors on a
    /// non-surface band; roofed interiors already get correct room temperature from
    /// vanilla, which is the majority of the basement.
    /// </summary>
    // ⚠ NO [HarmonyPatch] ATTRIBUTE, ON PURPOSE: this postfix is owned by
    // ABPatchLifecycle, which applies it only while a banded map with nonzero effective
    // offsets exists (and the master toggle is on) and removes it when none does.
    // HarmonyBoot's attribute scan must not see it or it would be double-applied.
    // Target: GenTemperature.TryGetTemperatureForCell.
    public static class Patch_GenTemperature_ABBandOffset
    {
        private static void Postfix(IntVec3 c, Map map, ref float tempResult, bool __result)
        {
            try
            {
                // Resolve the component ONCE. This postfix ran 719,002 times in a 2,000
                // frame sample, and asking ABBands for Banded and then LevelOf hit the
                // component lookup twice on every one of them.
                if (!__result || map == null)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                int level = bands.LevelOf(c);
                if (level == 0 || ABOrbitRules.InVacuum(map))
                {
                    return; // Odyssey supplies the outdoor temperature on every orbital level.
                }
                Room room = c.GetRoom(map);
                if (room != null && !room.UsesOutdoorTemperature)
                {
                    return; // a real interior; vanilla's room temperature is correct
                }
                tempResult += ABBandEnv.TempOffsetForLevel(bands, level);
            }
            catch (Exception e)
            {
                // Was a bare `catch {}` on a path measured at 719,002 calls per 2,000 frames.
                // A persistent fault here means every non-surface cell silently reports the
                // SURFACE temperature - crops living where they should freeze, no snow line,
                // and not one line in the log to connect it to. ErrorOnce is free on the
                // happy path and turns a permanently invisible failure into a reported one.
                Log.ErrorOnce(ABLog.Tag + " V2: band temperature offset threw: " + e, 118843305);
            }
        }
    }
}
