using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Filters SimpleFX splash and vapor effects on banded maps.</summary>
    [StaticConstructorOnStartup]
    public static class SimpleFXCompat
    {
        private static FieldInfo fConsiderOutdoors;
        private static FleckDef coldGlow;
        private static FleckDef veryColdGlow;

        static SimpleFXCompat()
        {
            InstallSplashesGate();
            InstallVaporBandTemp();
        }

        // ------------------------------------------------------------------ Splashes

        private static void InstallSplashesGate()
        {
            Type t = AccessTools.TypeByName("SimpleFxSplashes.SplashesUtility");
            if (t == null)
            {
                return;
            }
            try
            {
                MethodInfo m = AccessTools.Method(t, "ProcessSplashes");
                if (m == null)
                {
                    Log.WarningOnce(ABLog.Tag + " SimpleFX Splashes is present but"
                        + " ProcessSplashes was not found; splashes will ignore levels.",
                        0x2B10E0);
                    return;
                }
                HarmonyBoot.Harmony.Patch(m, prefix: new HarmonyMethod(
                    typeof(SimpleFXCompat), nameof(GateSplashes)));
                ABLog.Dev("SimpleFX Splashes level gate installed.");
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " SimpleFX Splashes gate failed to install: "
                    + e.Message, 0x2B10E1);
            }
        }

        /// <summary>Suppresses splashes underground and where the overlay draws snow.</summary>
        public static bool GateSplashes(Map map)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather))
                {
                    return true;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (map == null || bands == null || !bands.Banded)
                {
                    return true;
                }
                int level = ABBandView.CurrentLevel(map);
                if (level < 0)
                {
                    return false; // underground: no rain to splash
                }
                if (level > 0 && map.mapTemperature.OutdoorTemp < 0f)
                {
                    return false; // the overlay patch is drawing this rain as snow
                }
                return true;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " splash gate threw: " + e, 0x2B10E2);
                return true;
            }
        }

        // ------------------------------------------------------------------ Vapor

        private static void InstallVaporBandTemp()
        {
            Type t = AccessTools.TypeByName("SimpleFxVapor.Patch_DoCellSteadyEffects");
            if (t == null)
            {
                return;
            }
            try
            {
                MethodInfo m = AccessTools.Method(t, "ColdGlow",
                    new[] { typeof(IntVec3), typeof(float), typeof(Map) });
                Type settingsT = AccessTools.TypeByName("SimpleFxVapor.ModSettings_SimpleFxVapor");
                fConsiderOutdoors = settingsT == null
                    ? null : AccessTools.Field(settingsT, "considerOutdoors");
                coldGlow = DefDatabase<FleckDef>.GetNamedSilentFail("Owl_ColdGlow");
                veryColdGlow = DefDatabase<FleckDef>.GetNamedSilentFail("Owl_VeryColdGlow");
                if (m == null || coldGlow == null || veryColdGlow == null)
                {
                    Log.WarningOnce(ABLog.Tag + " SimpleFX Vapor is present but changed"
                        + " shape; cold-air glow keeps tile-based temperature on banded"
                        + " maps.", 0x2B10E3);
                    return;
                }
                HarmonyBoot.Harmony.Patch(m, prefix: new HarmonyMethod(
                    typeof(SimpleFXCompat), nameof(VaporColdGlow)));
                ABLog.Dev("SimpleFX Vapor band-temperature bridge installed.");
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " SimpleFX Vapor bridge failed to install: "
                    + e.Message, 0x2B10E4);
            }
        }

        /// <summary>Applies the current-floor and camera gates before drawing vapor.</summary>
        public static bool VaporColdGlow(IntVec3 c, float temperature, Map map)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather))
                {
                    return true;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (map == null || bands == null || !bands.Banded)
                {
                    return true; // vanilla maps: their code, untouched
                }
                // From here on we own the verdict (returning false always).
                if (map != Find.CurrentMap || !c.InBounds(map))
                {
                    return false;
                }
                bool roofed = map.roofGrid.Roofed(c);
                if (temperature >= 0f && roofed)
                {
                    return false; // warm indoor cell - the overwhelmingly common sample
                }
                if (bands.InGutter(c) || bands.BandOf(c) != ABBandView.CurrentBand(map))
                {
                    return false; // their +64 rect expansion can cross the gutter
                }
                float outdoorTemperature = map.mapTemperature.OutdoorTemp;
                float eff = roofed ? temperature : outdoorTemperature;
                if (fConsiderOutdoors != null && fConsiderOutdoors.GetValue(null) is bool considerOutdoors
                    && considerOutdoors && outdoorTemperature >= 0f)
                {
                    return false;
                }
                if (eff >= 0f)
                {
                    return false;
                }
                CellRect view = Find.CameraDriver.CurrentViewRect.ExpandedBy(64);
                if (!view.Contains(c))
                {
                    return false;
                }
                FleckDef def = eff < -8f ? veryColdGlow : coldGlow;
                FleckCreationData d = FleckMaker.GetDataStatic(
                    new Vector3(c.x + Rand.Range(0.01f, 0.5f), 10.54054f,
                        c.z + Rand.Range(0.01f, 0.5f)),
                    map, def, Rand.Range(2f, 3f));
                d.rotationRate = Rand.Range(-3f, 3f);
                d.velocityAngle = Rand.Range(0, 360);
                d.velocitySpeed = 0.12f;
                map.flecks.CreateFleck(d);
                return false;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " vapor bridge threw: " + e, 0x2B10E5);
                return true;
            }
        }
    }
}
