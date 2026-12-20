using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// §95 TIER A - SKY-SPACE FX MODS, GATED AND REMAPPED TO THE VIEWED LEVEL.
    ///
    /// Two mods draw "the sky" over a map that is secretly seven maps tall:
    ///
    /// 1. SUN &amp; MOON BEAMS (yuexiatingsong.sunandmoonbeams). Effecter god-rays. THREE
    ///    defects on a banded map, each with its own patch:
    ///    (a) The anchor Thing (`SmallPitLight_Sun`) spawns at MAP CENTER with a Standable
    ///        check and 10 retries. The center of a stack is some band's rock (or the
    ///        gutter), so on most banded maps the mod silently dies at boot.
    ///        → PlaceAnchorOnSurface re-homes it to a standable surface-band cell.
    ///    (b) Beams scatter over 1.5x the WHOLE map (their coverageMode 1), i.e. across
    ///        every band; only thick roof is rejected, so thin-roofed underground carves
    ///        get god-rays. → RescaleToBand + RemapBeam. See THE RATE LIMITER below -
    ///        this clause is why sunbeams stacked into an unplayable glare.
    ///
    /// ⚠ THE RATE LIMITER IS THE SCATTER, NOT A BEAM BUDGET. Sun &amp; Moon Beams never
    /// counts its beams. FindValidSpawnPosition throws each one at basePosition ± 0.75x
    /// the map in BOTH axes, and CreateSingleBeam then discards whatever fails
    /// GenView.ShouldSpawnMotesAt. SunLightshaft does not set drawOffscreen, so that test
    /// is THE CAMERA VIEW RECT. "Scatter wide, keep what landed on screen" IS the density
    /// control, and its calibration is (camera rect) / (scatter window).
    ///
    /// Folding every scatter position into the viewed band destroyed that ratio: their
    /// window is sized off map.Size.z (the whole seven-band stack, ~1440 rows), so ~0.37%
    /// of beams should reach the camera - but a fold into the band the camera is ON let
    /// ~3.2% through. Nine times the beams, each a drawSize-20 additive Lightshaft at
    /// beamScaleMultiplier 3, each looping 4-12 times at 139-tick intervals against a
    /// 294-tick lifetime so ~2 copies overlap by design. They stacked into white-out.
    ///
    /// So: TREAT THE BAND AS THE MAP, in two places that MUST move together.
    ///   RescaleToBand sizes coverageHeight off bandHeight instead of the stack, and
    ///   RemapBeam translates bands WITHOUT a modulo wrap, so scatter that misses the map
    ///   is rejected exactly as vanilla rejects it. Fixing either alone is worse than
    ///   fixing neither: band-local rejection against a stack-tall window starves the
    ///   effect (~4x too few), and a band-tall window that still wraps keeps the glare.
    ///    (c) Underground there is no sky at all. → GateSubEffectTick skips the whole
    ///        effecter tick when the view level is below the surface - same verdict, same
    ///        shape, as Patch_WeatherManager_ABBandOverlays' clause (a).
    ///
    /// 2. [LBY]云 (Araneid.cloud, CloudSkyOverlay.dll). One draw seam,
    ///    CloudSkyRenderer.DrawNow → one underground gate. (The user's ICW suppresses
    ///    DrawNow itself when active - explicitly OUT OF SCOPE per user, w17 - so this
    ///    entry only matters for LBY running standalone, and coexists with ICW's prefix.)
    ///
    /// House rules honored: foreign-type-free (TypeByName + reflection only), absent mod =
    /// silent skip, present-but-changed mod = WarningOnce and fail open, every prefix
    /// wrapped so a throw returns control to the original (ABGuard discipline).
    /// Sky semantics per user ruling (w17): beams/clouds show on ALL non-underground
    /// views - surface AND sky bands; only level &lt; 0 suppresses.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class SkyFXCompat
    {
        private static FieldInfo fSunLightThing;
        private static FieldInfo fInitialized;
        private static FieldInfo fCreationAttempted;
        private static FieldInfo fCreationAttemptCount;
        private static FieldInfo fCoverageMode;
        private static FieldInfo fCoverageHeight;
        private static FieldInfo fDynamicBurstCount;

        static SkyFXCompat()
        {
            InstallSunAndMoonBeams();
            InstallLbyClouds();
        }

        // ------------------------------------------------------------------ Sun & Moon

        private static void InstallSunAndMoonBeams()
        {
            Type effecterT = AccessTools.TypeByName("SunAndMoonBeams.SubEffecter_SunLightBeam");
            if (effecterT == null)
            {
                return; // mod not installed - the normal case, no noise
            }
            try
            {
                MethodInfo tick = AccessTools.Method(effecterT, "SubEffectTick");
                MethodInfo beam = AccessTools.Method(effecterT, "CreateSingleBeam");
                if (tick == null || beam == null)
                {
                    Log.WarningOnce(ABLog.Tag + " Sun & Moon Beams is present but its"
                        + " effecter changed shape; sunbeams will ignore levels this"
                        + " session.", 0x2B10D0);
                    return;
                }
                HarmonyBoot.Harmony.Patch(tick, prefix: new HarmonyMethod(
                    typeof(SkyFXCompat), nameof(GateSubEffectTick)));
                HarmonyBoot.Harmony.Patch(beam, prefix: new HarmonyMethod(
                    typeof(SkyFXCompat), nameof(RemapBeam)));

                // Clause (b), half one: re-size their scatter window to the band. Without
                // this the remap below starves the effect instead of flooding it.
                MethodInfo setMap = AccessTools.Method(effecterT, "SetMap");
                fCoverageMode = AccessTools.Field(effecterT, "coverageMode");
                fCoverageHeight = AccessTools.Field(effecterT, "coverageHeight");
                fDynamicBurstCount = AccessTools.Field(effecterT, "dynamicBurstCount");
                if (setMap != null && fCoverageMode != null && fCoverageHeight != null
                    && fDynamicBurstCount != null)
                {
                    HarmonyBoot.Harmony.Patch(setMap, postfix: new HarmonyMethod(
                        typeof(SkyFXCompat), nameof(RescaleToBand)));
                }
                else
                {
                    Log.WarningOnce(ABLog.Tag + " Sun & Moon Beams' beam coverage changed"
                        + " shape; beams keep whole-stack density and may look too dense"
                        + " on a banded map.", 0x2B10D9);
                }

                Type managerT = AccessTools.TypeByName("SunAndMoonBeams.SunLightManager");
                MethodInfo create = managerT == null
                    ? null : AccessTools.Method(managerT, "CreateSunLight");
                fSunLightThing = managerT == null
                    ? null : AccessTools.Field(managerT, "sunLightThing");
                fInitialized = managerT == null
                    ? null : AccessTools.Field(managerT, "initialized");
                fCreationAttempted = managerT == null
                    ? null : AccessTools.Field(managerT, "creationAttempted");
                fCreationAttemptCount = managerT == null
                    ? null : AccessTools.Field(managerT, "creationAttemptCount");
                if (create != null && fSunLightThing != null && fInitialized != null
                    && fCreationAttempted != null && fCreationAttemptCount != null)
                {
                    HarmonyBoot.Harmony.Patch(create, prefix: new HarmonyMethod(
                        typeof(SkyFXCompat), nameof(PlaceAnchorOnSurface)));
                }
                else
                {
                    Log.WarningOnce(ABLog.Tag + " Sun & Moon Beams' manager changed shape;"
                        + " its sun anchor keeps vanilla placement (may fail to spawn on"
                        + " banded maps, leaving no beams).", 0x2B10D1);
                }
                ABLog.Dev("Sun & Moon Beams bridge installed (gate + remap + anchor).");
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " Sun & Moon Beams bridge failed to install: "
                    + e.Message, 0x2B10D2);
            }
        }

        /// <summary>Clause (c): no sky underground. Runs per effecter tick - the guard
        /// chain is bool + memoized comp + int compare before any work.</summary>
        public static bool GateSubEffectTick()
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
                    return true;
                }
                return ABBandView.CurrentLevel(map) >= 0;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " sunbeam gate threw: " + e, 0x2B10D3);
                return true;
            }
        }

        /// <summary>Clause (b), half two: translate the scatter position's BAND onto the
        /// viewed band, and reject anything that missed the map.
        ///
        /// ⚠ NO MODULO WRAP HERE. Wrapping is what stacked the beams: it recycled every
        /// off-map throw into a live on-screen one, turning their ~1-in-70 hit rate into
        /// ~1-in-8. A throw that lands off the map must DIE here, exactly as it dies in
        /// GenView.ShouldSpawnMotesAt on a flat map. All we are entitled to do is decide
        /// which band a surviving throw belongs to.
        ///
        /// Their looping beams store the position we hand back, so loops inherit the
        /// translation; a view-band switch mid-loop is re-translated on the next loop
        /// spawn, and re-translating an already-correct position is a no-op. When we do
        /// move a position we re-run the thick-roof verdict ourselves, because their test
        /// ran on the RAW cell and its answer does not survive the move.</summary>
        public static bool RemapBeam(ref Vector3 position, Map map)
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
                if (ABBandView.CurrentLevel(map) < 0)
                {
                    return false; // belt + braces under the tick gate
                }
                IntVec3 cell = position.ToIntVec3();
                if (!cell.InBounds(map) || bands.InGutter(cell))
                {
                    return false; // their throw missed - let it miss
                }
                int viewBand = ABBandView.CurrentBand(map);
                int srcBand = bands.BandOf(cell);
                if (srcBand == viewBand)
                {
                    return true; // already on the band the camera is watching
                }
                int dz = (viewBand - srcBand) * bands.Slot;
                IntVec3 moved = new IntVec3(cell.x, 0, cell.z + dz);
                if (!moved.InBounds(map) || bands.InGutter(moved))
                {
                    return false;
                }
                RoofDef roof = map.roofGrid.RoofAt(moved);
                if (roof != null && roof.isThickRoof)
                {
                    return false; // mirror their avoidThickRoof default
                }
                position = new Vector3(position.x, position.y, position.z + dz);
                return true;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " sunbeam remap threw: " + e, 0x2B10D4);
                return true;
            }
        }

        /// <summary>Clause (b), half one: their SetMap sizes the scatter window and the
        /// burst count off the whole stack. Re-size both to ONE BAND, which is the map as
        /// far as the camera is concerned.
        ///
        /// Only coverageHeight is wrong - coverageWidth comes from map.Size.x, which is
        /// already the band's width. dynamicChancePerTick is left alone deliberately: their
        /// own Clamp floors it at 0.02 and the computed value sits under that floor for
        /// every realistic map size, banded or flat, so it is ALREADY identical to what a
        /// flat map gets and "correcting" it would only introduce a difference.</summary>
        public static void RescaleToBand(object __instance, Map map)
        {
            try
            {
                if (!ABGuard.On(ABGuard.Weather) || __instance == null || map == null)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || bands.bandHeight <= 0)
                {
                    return;
                }
                if (!(fCoverageMode.GetValue(__instance) is int mode) || mode != 1)
                {
                    return; // they are not sizing to the map; nothing of ours to correct
                }
                float bandHeight = bands.bandHeight;
                fCoverageHeight.SetValue(__instance, bandHeight * 1.5f);

                float stackArea = (float)map.Size.x * map.Size.z;
                float bandArea = (float)map.Size.x * bandHeight;
                if (stackArea > 0f && bandArea > 0f
                    && fDynamicBurstCount.GetValue(__instance) is int burst)
                {
                    float scale = AreaFactor(bandArea) / AreaFactor(stackArea);
                    fDynamicBurstCount.SetValue(__instance,
                        Mathf.Max(1, Mathf.RoundToInt(burst * scale)));
                }
                ABLog.Dev("sunbeam coverage rescaled to band " + map.Size.x + "x"
                    + (int)bandHeight + " (was stack-tall).");
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " sunbeam band rescale threw; beams keep"
                    + " whole-stack density. " + e.Message, 0x2B10DA);
            }
        }

        /// <summary>The one area-dependent term of their AdjustDensityForMapSize burst
        /// curve, against their own 300x300 reference. Reproduced so we can take a RATIO
        /// of it (band vs stack) and leave the base numbers, the loop compensation and the
        /// clamps theirs. If they change the curve the ratio drifts; it cannot throw.</summary>
        private static float AreaFactor(float area)
        {
            float r = area / 90000f;
            return r > 1f ? Mathf.Sqrt(r) : r;
        }

        /// <summary>Clause (a): home the anchor on the surface band. Full reimplementation
        /// of a 20-line foreign private method, accepted because the alternative is the mod
        /// silently dying at its 10-retry limit; every failure path returns true so THEIR
        /// code (and their give-up counter) stays the authority when we cannot help.</summary>
        public static bool PlaceAnchorOnSurface(MapComponent __instance)
        {
            try
            {
                Map map = __instance?.map;
                ABBandMap bands = ABBands.CompOf(map);
                if (map == null || bands == null || !bands.Banded)
                {
                    return true;
                }
                ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail("SmallPitLight_Sun");
                if (def == null)
                {
                    return true; // their error message names the missing def
                }
                CellRect r = bands.RectOfBand(bands.surfaceBand);
                IntVec3 cell = r.CenterCell;
                Predicate<IntVec3> ok = c => c.InBounds(map) && c.Standable(map)
                    && !bands.InGutter(c) && bands.BandOf(c) == bands.surfaceBand;
                if (!ok(cell) && !CellFinder.TryFindRandomCellNear(cell, map, 40, ok, out cell))
                {
                    // Let their center-of-map attempt run (it will likely fail too, but
                    // its give-up counter is the designed off switch).
                    return true;
                }
                Thing old = fSunLightThing.GetValue(__instance) as Thing;
                if (old != null && !old.Destroyed)
                {
                    old.Destroy();
                }
                Thing t = ThingMaker.MakeThing(def);
                GenSpawn.Spawn(t, cell, map);
                fSunLightThing.SetValue(__instance, t);
                fInitialized.SetValue(__instance, true);
                fCreationAttempted.SetValue(__instance, true);
                fCreationAttemptCount.SetValue(__instance, 0);
                ABLog.Dev("sun anchor homed at " + cell + " (surface band).");
                return false;
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " sun anchor placement threw; vanilla placement"
                    + " runs instead. " + e.Message, 0x2B10D5);
                return true;
            }
        }

        // ------------------------------------------------------------------ [LBY]云

        private static void InstallLbyClouds()
        {
            Type rendererT = AccessTools.TypeByName("CloudSkyOverlay.CloudSkyRenderer");
            if (rendererT == null)
            {
                return;
            }
            try
            {
                MethodInfo draw = AccessTools.Method(rendererT, "DrawNow");
                if (draw == null)
                {
                    Log.WarningOnce(ABLog.Tag + " [LBY]云 is present but CloudSkyRenderer"
                        + ".DrawNow was not found; clouds will draw underground.", 0x2B10D6);
                    return;
                }
                HarmonyBoot.Harmony.Patch(draw, prefix: new HarmonyMethod(
                    typeof(SkyFXCompat), nameof(GateCloudDraw)));
                ABLog.Dev("[LBY]云 underground gate installed.");
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " [LBY]云 gate failed to install: " + e.Message,
                    0x2B10D7);
            }
        }

        /// <summary>Same verdict as the weather-overlay gate: underground = no sky.</summary>
        public static bool GateCloudDraw()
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
                    return true;
                }
                return ABBandView.CurrentLevel(map) >= 0;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " cloud gate threw: " + e, 0x2B10D8);
                return true;
            }
        }
    }
}
