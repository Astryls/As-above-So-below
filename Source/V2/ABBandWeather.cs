using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    [HarmonyPatch(typeof(SteadyEnvironmentEffects), nameof(SteadyEnvironmentEffects.AddFallenSnowAt))]
    public static class Patch_SteadyEnvironmentEffects_ABSnowCoverage
    {
        private static bool Prefix(IntVec3 c, Map ___map)
        {
            if (!ABGuard.On(ABGuard.Weather))
            {
                return true;
            }
            ABBandMap bands = ABBands.CompOf(___map);
            if (bands == null || !bands.Banded)
            {
                return true;
            }
            int band = bands.BandOf(c);
            if (band < bands.surfaceBand)
            {
                return false;
            }

            // Vanilla has already checked the local roof. Check the rest of the column
            // for solid floors, including floors beyond a gap in the deck immediately above.
            for (int above = band + 1; above < bands.bandCount; above++)
            {
                if (ABBands.IsSolid(bands, ___map.terrainGrid, bands.Translate(c, above)))
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>Hides weather overlays when viewing an underground floor.</summary>
    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.DrawAllWeather))]
    public static class Patch_WeatherManager_ABBandOverlays
    {
        private static bool Prefix()
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather))
                {
                    return true;
                }
                Map map = Find.CurrentMap;
                ABBandMap bands = ABBands.CompOf(map);
                return bands == null || !bands.Banded || ABBandView.CurrentLevel(map) >= 0;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: band weather overlay threw: " + e, 118843303);
                return true;
            }
        }
    }

    /// <summary>
    /// Keeps a turbine's wind path on its own floor. The path reaches up to 11 rows from the
    /// turbine and the seam between floors is narrower, so roofs and buildings on the next
    /// floor would block it. Obstacles on the turbine's own floor block it as in vanilla.
    /// Vanilla fills the two lists together, so they are trimmed at the same index.
    /// </summary>
    [HarmonyPatch(typeof(CompPowerPlantWind), "RecalculateBlockages")]
    public static class Patch_CompPowerPlantWind_ABWindPathBand
    {
        private static readonly AccessTools.FieldRef<CompPowerPlantWind, List<IntVec3>> BlockedCells =
            AccessTools.FieldRefAccess<CompPowerPlantWind, List<IntVec3>>("windPathBlockedCells");

        private static readonly AccessTools.FieldRef<CompPowerPlantWind, List<Thing>> BlockedThings =
            AccessTools.FieldRefAccess<CompPowerPlantWind, List<Thing>>("windPathBlockedByThings");

        private static void Postfix(CompPowerPlantWind __instance)
        {
            try
            {
                Thing parent = __instance.parent;
                if (parent == null || !parent.Spawned)
                {
                    return;
                }
                Map map = parent.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                List<IntVec3> cells = BlockedCells(__instance);
                List<Thing> things = BlockedThings(__instance);
                if (cells == null || cells.Count == 0)
                {
                    return;
                }
                int band = bands.BandOf(parent.Position);
                for (int i = cells.Count - 1; i >= 0; i--)
                {
                    IntVec3 c = cells[i];
                    if (c.InBounds(map) && !bands.InGutter(c) && bands.BandOf(c) == band)
                    {
                        continue; // a real obstacle on this level
                    }
                    cells.RemoveAt(i);
                    if (things != null && i < things.Count)
                    {
                        things.RemoveAt(i);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
