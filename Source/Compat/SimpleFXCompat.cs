using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Filters SimpleFX splash and vapor effects on banded maps.</summary>
    [StaticConstructorOnStartup]
    public static class SimpleFXCompat
    {
        static SimpleFXCompat()
        {
            InstallSplashesGate();
            InstallVaporGate();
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

        /// <summary>Suppresses splashes when viewing an underground floor.</summary>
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
                return ABBandView.CurrentLevel(map) >= 0;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " splash gate threw: " + e, 0x2B10E2);
                return true;
            }
        }

        // ------------------------------------------------------------------ Vapor

        private static void InstallVaporGate()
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
                if (m == null)
                {
                    Log.WarningOnce(ABLog.Tag + " SimpleFX Vapor is present but"
                        + " ColdGlow was not found; vapor will ignore levels.", 0x2B10E3);
                    return;
                }
                HarmonyBoot.Harmony.Patch(m, prefix: new HarmonyMethod(
                    typeof(SimpleFXCompat), nameof(GateVaporColdGlow)));
                ABLog.Dev("SimpleFX Vapor level gate installed.");
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " SimpleFX Vapor gate failed to install: "
                    + e.Message, 0x2B10E4);
            }
        }

        /// <summary>Restricts Vapor to the current floor before it checks temperature and camera range.</summary>
        public static bool GateVaporColdGlow(IntVec3 c, Map map)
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
                return map == Find.CurrentMap && c.InBounds(map)
                    && !bands.InGutter(c) && bands.BandOf(c) == ABBandView.CurrentBand(map);
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " vapor gate threw: " + e, 0x2B10E5);
                return true;
            }
        }
    }
}
