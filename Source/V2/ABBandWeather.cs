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
    /// WIND SCALES WITH ALTITUDE - the one way the sky levels pay the player back.
    ///
    /// Patched on the <c>DesiredPowerOutput</c> GETTER, not on CompTick, and that choice is
    /// load-bearing: <c>CompPowerPlantWind.CompTick</c> only recomputes
    /// <c>cachedPowerOutput</c> every 250 ticks, so a postfix there would multiply the same
    /// stored field again on every one of the 249 ticks in between and the turbine's output
    /// would run away exponentially. The getter is a pure read of that field and
    /// <c>CompPowerPlant.UpdateDesiredPowerOutput</c> calls it fresh each tick, so scaling
    /// there is idempotent by construction.
    ///
    /// Applied AFTER vanilla's <c>Mathf.Min(WindSpeed, 1.5f)</c> cap, deliberately: the cap
    /// is a limit on how hard the weather can blow, and altitude is a separate multiplier on
    /// top of it. A ridge turbine at +3 therefore can exceed the sea-level ceiling, which is
    /// the entire point of hauling one up there.
    /// </summary>
    [HarmonyPatch(typeof(CompPowerPlantWind), "DesiredPowerOutput", MethodType.Getter)]
    public static class Patch_CompPowerPlantWind_ABAltitudeWind
    {
        private static void Postfix(CompPowerPlantWind __instance, ref float __result)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather) || __result == 0f)
                {
                    return;
                }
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
                __result *= ABBandEnv.WindFactorForLevel(bands, bands.LevelOf(parent.Position));
            }
            catch
            {
                // Power output must never be the thing that throws.
            }
        }
    }

    /// <summary>
    /// A TURBINE'S WIND PATH MUST NOT LEAVE ITS OWN LEVEL.
    ///
    /// Reported: turbines show the altitude note but read as roof-blocked even at +3.
    /// <c>WindTurbineUtility.CalculateWindCells</c> builds two rects reaching from
    /// <c>center.z - 10</c> to <c>center.z + 11</c> - **22 rows** - and
    /// <c>RecalculateBlockages</c> then tests <c>roofGrid.Roofed</c> on every one with no
    /// notion of bands. The gutter is only 2 rows, so any turbine within ~11 rows of a band
    /// edge reaches straight across the seam into the NEXT band, which for a sky level is
    /// solid RoofRockThick mountain mass. The turbine was being blocked by a mountain on a
    /// different level, hundreds of cells away in world space.
    ///
    /// Filtering the BLOCKED lists (rather than the wind-path list) keeps vanilla's own
    /// geometry untouched and stays correct if the path calculation ever changes. The two
    /// lists are appended in lockstep, so they are trimmed at the same index.
    ///
    /// NOTE FOR TRIAGE: a turbine genuinely adjacent to this level's own mountain mass is
    /// still blocked, and that is correct - it is exactly what vanilla does next to a
    /// mountain. Only cross-band blocking is a bug.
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

    /// <summary>Tells the player WHY the turbine on the ridge is out-performing the one in
    /// the valley. An unexplained multiplier reads as a bug.</summary>
    [HarmonyPatch(typeof(CompPowerPlantWind), nameof(CompPowerPlantWind.CompInspectStringExtra))]
    public static class Patch_CompPowerPlantWind_ABInspectString
    {
        private static void Postfix(CompPowerPlantWind __instance, ref string __result)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather))
                {
                    return;
                }
                Thing parent = __instance.parent;
                if (parent == null || !parent.Spawned)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(parent.Map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                int level = bands.LevelOf(parent.Position);
                float factor = ABBandEnv.WindFactorForLevel(bands, level);
                if (Mathf.Approximately(factor, 1f))
                {
                    return;
                }
                string line = level < 0
                    ? "AB_WindNoneUnderground".Translate()
                    : "AB_WindAltitudeBonus".Translate(
                        Mathf.RoundToInt((factor - 1f) * 100f).ToString());
                __result = __result.NullOrEmpty() ? line : __result + "\n" + line;
            }
            catch
            {
            }
        }
    }
}
