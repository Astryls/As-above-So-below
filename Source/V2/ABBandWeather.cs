using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Shared-map precipitation helpers for banded maps.</summary>
    public static class ABBandWeather
    {
        // Matches vanilla SteadyEnvironmentEffects.MeltAmountAt.
        internal static float MeltAmountAt(float temperature)
        {
            if (temperature < 0f)
            {
                return 0f;
            }
            if (temperature < 10f)
            {
                return temperature * temperature * 0.0058f * 0.1f;
            }
            return temperature * 0.0058f;
        }

        /// <summary>Vanilla's own outdoor test from DoCellSteadyEffects, so the rain-to-snow
        /// pass covers exactly the cells vanilla would have rained on.</summary>
        internal static bool OutdoorAt(Map map, IntVec3 c)
        {
            Room room = c.GetRoom(map);
            return room == null || room.UsesOutdoorTemperature;
        }

        /// <summary>Our own snow overlay for the rain-to-snow substitution. NOT taken from
        /// WeatherPartPool: the pool hands out the instance the live weather system drives,
        /// and we need one we can colour and pan without fighting SkyManager over it. The
        /// underlying Material is a static shared asset either way, which is exactly why the
        /// colour must be cleared the moment we stop substituting.</summary>
        private static WeatherOverlay_SnowGentle snowOverlay;

        private static bool substituting;

        private static int lastPanTick = -1;

        internal static WeatherOverlay_SnowGentle SnowOverlay =>
            snowOverlay ?? (snowOverlay = new WeatherOverlay_SnowGentle());

        /// <summary>Drive the falling-snow animation ourselves, ONCE PER GAME TICK.
        /// TickOverlay only advances the material's texture offset, so calling it from the
        /// draw path would pan at frame rate instead of tick rate and the snow would fall
        /// visibly faster on a better machine.</summary>
        internal static void PanSnowOnce(Map map)
        {
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (now == lastPanTick)
            {
                return;
            }
            lastPanTick = now;
            SnowOverlay.TickOverlay(map, 1f);
        }

        /// <summary>Stop substituting and hand the shared material back in a clean state.
        /// Skipped when nothing was substituted, so this costs nothing on ordinary maps.</summary>
        internal static void EndSubstitution()
        {
            if (!substituting)
            {
                return;
            }
            substituting = false;
            SnowOverlay.SetOverlayColor(Color.clear);
        }

        internal static void BeginSubstitution()
        {
            substituting = true;
        }

        public static void SeedAltitudeSnow(Map map, ABBandMap bands)
        {
            if (map == null || bands == null || !bands.Banded || !ABGuard.On(ABGuard.Weather) || ABOrbitRules.InVacuum(map))
            {
                return;
            }

            float temperature;
            try
            {
                temperature = map.mapTemperature.OutdoorTemp;
            }
            catch
            {
                temperature = map.TileInfo?.temperature ?? 0f;
            }
            if (temperature >= 0f)
            {
                return;
            }
            float depth = Mathf.Clamp01(-temperature / 20f);
            if (depth <= 0.01f)
            {
                return;
            }

            int seededCells = 0;
            for (int band = bands.surfaceBand + 1; band < bands.bandCount; band++)
            {
                foreach (IntVec3 cell in bands.RectOfBand(band))
                {
                    if (cell.InBounds(map) && cell.GetTerrain(map)?.holdSnowOrSand == true && !cell.Roofed(map))
                    {
                        map.snowGrid.SetDepth(cell, depth);
                        seededCells++;
                    }
                }
            }

            if (seededCells > 0)
            {
                ABLog.Dev("Altitude snow seeded on " + seededCells + " cell(s) (" + temperature.ToString("0.0") + "C).");
            }
        }
    }

    /// <summary>Updates outdoor melt and converts rain to snow on freezing upper floors.</summary>
    public static class Patch_SteadyEnvironmentEffects_ABBandSnow
    {
        private static readonly AccessTools.FieldRef<SteadyEnvironmentEffects, Map> MapRef =
            AccessTools.FieldRefAccess<SteadyEnvironmentEffects, Map>("map");

        private static readonly AccessTools.FieldRef<SteadyEnvironmentEffects, float> MeltRef =
            AccessTools.FieldRefAccess<SteadyEnvironmentEffects, float>("outdoorMeltAmount");

        private static void Prefix(SteadyEnvironmentEffects __instance)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather))
                {
                    return;
                }
                Map map = MapRef(__instance);
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                MeltRef(__instance) = ABBandWeather.MeltAmountAt(map.mapTemperature.OutdoorTemp);
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: band melt prefix threw: " + e, 118843301);
            }
        }

        private static void Postfix(SteadyEnvironmentEffects __instance, IntVec3 c)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather))
                {
                    return;
                }
                Map map = MapRef(__instance);
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                int level = bands.LevelOf(c);
                if (level <= 0)
                {
                    return; // the surface gets vanilla's precipitation; below is roofed rock
                }
                float rain = map.weatherManager.RainRate;
                if (rain <= 0.001f)
                {
                    return;
                }
                if (map.mapTemperature.OutdoorTemp >= 0f)
                {
                    return; // warm enough up here for it to stay rain
                }
                // Match vanilla's own gates exactly, or snow appears indoors and under roofs.
                if (map.roofGrid.Roofed(c) || !ABBandWeather.OutdoorAt(map, c))
                {
                    return;
                }
                __instance.AddFallenSnowAt(c, 0.046f * rain);
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: band snow postfix threw: " + e, 118843302);
            }
        }
    }

    /// <summary>Installs the snow hooks when a banded map has snow or can convert rain to snow.</summary>
    public static class ABBandSnowPatchLifetime
    {
        private const int CheckIntervalTicks = 250;

        private const int UninstallStreak = 4;

        /// <summary>Trace-snow floor for the DEMAND flag only (§14: a threshold on a
        /// fast-path flag needs a minimum magnitude). A few float-dust cells left behind by
        /// a melt cannot flap the patch; the hysteresis handles the rest.</summary>
        private const float MinSnowDepth = 0.05f;

        private static int lastCheckTick = -1;

        private static int noDemandStreak;

        private static bool installed;

        private static bool broken;

        public static int installs;

        public static int uninstalls;

        public static bool Installed => installed;

        private static MethodBase target;

        private static MethodInfo prefixMI;

        private static MethodInfo postfixMI;

        [ABGameTick(90)]
        public static void Tick()
        {
            if (broken)
            {
                return;
            }
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (lastCheckTick >= 0 && now >= lastCheckTick && now - lastCheckTick < CheckIntervalTicks)
            {
                return;
            }
            lastCheckTick = now;
            if (AnyDemand())
            {
                noDemandStreak = 0;
                if (!installed)
                {
                    Install();
                }
            }
            else if (installed && ++noDemandStreak >= UninstallStreak)
            {
                Uninstall();
            }
        }

        private static bool AnyDemand()
        {
            if (!ABGuard.On(ABGuard.Weather))
            {
                return false;
            }
            List<Map> maps = Find.Maps;
            if (maps == null)
            {
                return false;
            }
            for (int i = 0; i < maps.Count; i++)
            {
                Map map = maps[i];
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    continue;
                }
                if (map.snowGrid != null && map.snowGrid.TotalDepth > MinSnowDepth)
                {
                    return true; // prefix demand: snow exists to melt
                }
                if (bands.surfaceBand < bands.bandCount - 1 && map.weatherManager != null
                    && map.weatherManager.RainRate > 0.001f && map.mapTemperature.OutdoorTemp < 0f)
                {
                    return true;
                }
            }
            return false;
        }

        private static void Install()
        {
            try
            {
                if (target == null)
                {
                    target = AccessTools.Method(typeof(SteadyEnvironmentEffects), "DoCellSteadyEffects");
                    prefixMI = AccessTools.Method(
                        typeof(Patch_SteadyEnvironmentEffects_ABBandSnow), "Prefix");
                    postfixMI = AccessTools.Method(
                        typeof(Patch_SteadyEnvironmentEffects_ABBandSnow), "Postfix");
                }
                HarmonyBoot.Harmony.Patch(target,
                    new HarmonyMethod(prefixMI), new HarmonyMethod(postfixMI));
                installed = true;
                installs++;
                ABLog.Dev("Band snow/melt patch INSTALLED (snow or cold rain present).");
            }
            catch (Exception e)
            {
                broken = true;
                Log.Error(ABLog.Tag + " V2: band snow/melt patch failed to install; falling"
                    + " back to vanilla map-wide melt for this session. " + e);
            }
        }

        private static void Uninstall()
        {
            try
            {
                HarmonyBoot.Harmony.Unpatch(target, prefixMI);
                HarmonyBoot.Harmony.Unpatch(target, postfixMI);
                installed = false;
                uninstalls++;
                noDemandStreak = 0;
                ABLog.Dev("Band snow/melt patch REMOVED (no snow, no cold rain).");
            }
            catch (Exception e)
            {
                broken = true;
                Log.Error(ABLog.Tag + " V2: band snow/melt patch failed to unpatch; leaving"
                    + " it installed for this session. " + e);
            }
        }
    }

    /// <summary>Hides underground precipitation and draws freezing rain as snow on upper floors.</summary>
    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.DrawAllWeather))]
    public static class Patch_WeatherManager_ABBandOverlays
    {
        private static bool Prefix(WeatherManager __instance)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather))
                {
                    return true;
                }
                Map map = Find.CurrentMap;
                ABBandMap bands = ABBands.CompOf(map);
                if (map == null || bands == null || !bands.Banded)
                {
                    ABBandWeather.EndSubstitution();
                    return true;
                }
                int level = ABBandView.CurrentLevel(map);
                if (level < 0)
                {
                    ABBandWeather.EndSubstitution();
                    return false; // (a) underground: no sky, no weather to see
                }
                bool freezing = level > 0
                    && map.mapTemperature.OutdoorTemp < 0f;
                if (!freezing || __instance.RainRate <= 0.001f)
                {
                    ABBandWeather.EndSubstitution();
                    return true; // ordinary weather for this level
                }
                DrawAsSnow(map, __instance);
                return false;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: band weather overlay threw: " + e, 118843303);
                ABBandWeather.EndSubstitution();
                return true;
            }
        }

        /// <summary>Draw everything the weather would have drawn EXCEPT its rain, then our
        /// snow in its place. Non-precipitation overlays (fog, overcast tint) are kept, so a
        /// foggy rain still reads as foggy up here.</summary>
        private static void DrawAsSnow(Map map, WeatherManager wm)
        {
            ABBandWeather.BeginSubstitution();
            Color tint = Color.white;
            bool gotTint = false;

            for (int pass = 0; pass < 2; pass++)
            {
                WeatherDef def = pass == 0 ? wm.curWeather : wm.lastWeather;
                if (def?.Worker?.overlays == null)
                {
                    continue;
                }
                List<SkyOverlay> overlays = def.Worker.overlays;
                for (int i = 0; i < overlays.Count; i++)
                {
                    SkyOverlay o = overlays[i];
                    if (o is WeatherOverlay_Rain)
                    {
                        // Skip it, and steal the colour SkyManager just set on it.
                        if (!gotTint && o is WeatherOverlayDualPanner panner
                            && panner.worldOverlayMat != null)
                        {
                            tint = panner.worldOverlayMat.color;
                            gotTint = true;
                        }
                        continue;
                    }
                    o.DrawOverlay(map);
                }
            }

            if (!gotTint)
            {
                // No rain overlay found but RainRate says it is raining (a modded weather).
                // Fall back to the transition factor so the snow still fades in properly.
                tint.a = wm.TransitionLerpFactor;
            }
            ABBandWeather.SnowOverlay.SetOverlayColor(tint);
            ABBandWeather.PanSnowOnce(map);
            ABBandWeather.SnowOverlay.DrawOverlay(map);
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
