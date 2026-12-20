using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Soft compat with Progress Renderer (neptimus7.progressrenderer): make its timelapse
    /// capture ONE LEVEL instead of the whole tower.
    ///
    /// WHAT BREAKS WITHOUT THIS, AND WHY IT IS TWO SEPARATE FAULTS.
    ///
    /// Their <c>MapComponent_RenderManager.DoRendering</c> takes its render rect from
    /// <c>(0,0)</c> to <c>map.Size</c> unless the player has placed corner markers. On a
    /// banded map <c>map.Size</c> is the WHOLE STACK, and both halves of that go wrong:
    ///
    ///   1. THE IMAGE CANNOT EXIST. A seven-level 126-wide colony is 126x896 cells; at
    ///      their default 32 px/cell that asks Unity for a 4032x28672 render texture, well
    ///      past the 16384-per-side limit, so <c>RenderTexture.GetTemporary</c> fails and
    ///      the render dies. A three-level map squeaks under the limit and instead allocates
    ///      a ~150 MB RGB24 buffer every hour of game time.
    ///   2. WHAT DID FIT WOULD BE MOSTLY BLANK. They force <c>CameraDriver.lastViewRect</c>
    ///      to the union of the render rect and the live view, so that the frame's
    ///      <c>MapDrawer.DrawMapMesh</c> submits every section they want captured. But
    ///      <see cref="Patch_CameraDriver_ABClipViewToBand"/> clips EVERY read of
    ///      <c>CurrentViewRect</c> back to the viewed band, theirs included - so only one
    ///      level's sections are ever drawn and the rest of the image is band curtain.
    ///
    /// THE SEAM: THEIR OWN CORNER-MARKER FEATURE, WITHOUT TOUCHING THE MAP.
    ///
    /// Progress Renderer already knows how to render a sub-rect - two <c>CornerMarker</c>
    /// designations bound the area. The rect is computed inside an iterator method, so
    /// there is no clean method boundary to patch, but the INPUT to it is
    /// <c>DesignationManager.AllDesignations</c>, which is an ordinary property getter.
    ///
    /// So for the handful of frames one capture spans, and for that map only, the getter
    /// hands back the real list with any out-of-band corner markers swapped for two
    /// synthetic ones at the target band's corners. Nothing is added to the designation
    /// manager: nothing is drawn, nothing is scribed, nothing survives the render, and a
    /// player who never installs Progress Renderer never even has the patch applied
    /// (<c>Prepare</c> returns false and Harmony skips it).
    ///
    /// ⚠ <c>AllDesignations</c> returns a SHARED static list that it clears and refills on
    /// every access. The substitution therefore builds a NEW list and replaces
    /// <c>__result</c>; writing into the one they handed us would corrupt the next caller's
    /// read.
    ///
    /// THE SECOND HALF: PIN THE VIEWED BAND FOR THE DURATION.
    ///
    /// Narrowing the rect is not enough on its own, because fault 2 above is about what the
    /// frame DRAWS, not what the camera frames. The capture is pinned to the target band by
    /// overriding <see cref="ABBandView.CurrentBand"/> for its duration - one static
    /// reference compare on that path when nothing is rendering. Everything that decides
    /// what a frame contains already funnels through it (the view clip, the band curtain),
    /// so one override covers the lot and the camera itself never moves.
    ///
    /// The player pays one visible frame for that: the main camera draws the same
    /// submissions the capture reads, so while a render is in flight the screen briefly
    /// shows the target level. Their default interval is one in-game hour, so it is a blink
    /// you have to be looking for, and it is strictly better than the alternative - moving
    /// the camera would fight every camera mod in the list and lose (see
    /// <see cref="Patch_CameraDriver_ABClampToBand"/> on who wins an Update postfix).
    ///
    /// WHY A FIXED BAND AND NOT THE VIEWED ONE, BY DEFAULT. A timelapse wants the same
    /// framing every hour. Following the player's view would repoint it at whatever level
    /// they happened to be looking at, and would also wake up their
    /// <c>smoothRenderAreaSteps</c> lerp, which exists to ease between two DIFFERENT rects
    /// and would spend several captures sliding through the gutter between levels. A fixed
    /// band means the rect never changes, so that lerp is never armed at all.
    ///
    /// No foreign type appears in any signature here, for the reason HarmonyBoot's banner
    /// gives: the class processor resolves parameter types as it walks a patch class, so a
    /// ProgressRenderer type in a signature would be reported as a broken patch class on
    /// every load where the mod is absent.
    /// </summary>
    public static class ProgressRendererCompat
    {
        /// <summary>Render the highest level in the stack. The default: on a colony with
        /// sky levels this is an aerial shot of the surface seen through the see-below
        /// system, with any rooftops sitting on top of it, and it is the one framing that
        /// shows the whole colony's progress in a single square image.</summary>
        public const int LevelTopmost = 0;

        /// <summary>Render the surface level, whatever is built above it.</summary>
        public const int LevelSurface = 1;

        /// <summary>Render whichever level the player is looking at when the capture
        /// fires. Honest, and useless for a timelapse; offered because a player who only
        /// ever uses the manual render keybinding wants exactly this.</summary>
        public const int LevelViewed = 2;

        private const string RenderManagerTypeName = "ProgressRenderer.MapComponent_RenderManager";

        /// <summary>Their designation's defName, unprefixed - it really is just
        /// "CornerMarker" in their Defs.</summary>
        private const string CornerMarkerDefName = "CornerMarker";

        /// <summary>
        /// How long a pin may survive without anybody clearing it.
        ///
        /// The pin is released by the <c>Rendering</c> setter going false, which is the last
        /// statement of their coroutine and runs on every ordinary path including the one
        /// where their own try/catch swallows a render exception. A pin that outlives that
        /// means their coroutine died outright - and the failure mode of a stuck pin is the
        /// player's view welded to one level with no way back, which is far worse than a
        /// single mis-framed capture. So it expires on its own.
        ///
        /// <c>Environment.TickCount</c> rather than <c>Time.frameCount</c> deliberately:
        /// <c>ABBandView.CurrentBand</c> is reachable from worker threads through the island
        /// scopes, and reading a Unity API off the main thread throws.
        /// </summary>
        private const int PinWatchdogMs = 10000;

        private static bool resolved;

        private static Type renderManagerType;

        private static MethodInfo renderingSetter;

        private static MethodInfo manualRenderMethod;

        /// <summary>Set once if anything in the bridge throws. Everything here is a
        /// convenience over somebody else's mod; the correct response to a surprise is to
        /// stop touching it for the session, not to keep throwing on a per-frame path.</summary>
        private static bool broken;

        private static DesignationDef cornerMarker;

        private static bool cornerMarkerResolved;

        // ---- the pin --------------------------------------------------------
        //
        // One map at a time. Two banded maps capturing in the same window would have the
        // second overwrite the first, which is correct enough: the clip and the curtain
        // both key off Find.CurrentMap, Progress Renderer sets that to the map it is
        // capturing, and only one map can be current.

        private static Map pinnedMap;

        private static int pinnedBand;

        private static int pinnedAtMs;

        private static List<Designation> pinnedMarkers;

        public static bool Present
        {
            get
            {
                Resolve();
                return renderManagerType != null && !broken;
            }
        }

        internal static MethodBase RenderingSetterTarget
        {
            get { Resolve(); return renderingSetter; }
        }

        internal static MethodBase ManualRenderTarget
        {
            get { Resolve(); return manualRenderMethod; }
        }

        /// <summary>
        /// Each lookup stands alone, for the reason MapPreviewCompat's Resolve carries in
        /// full: one try/catch around the lot means the first failing lookup silently
        /// cancels every step after it, and the bridge then does nothing while reporting
        /// itself active.
        /// </summary>
        private static void Resolve()
        {
            if (resolved)
            {
                return;
            }
            resolved = true;
            renderManagerType = AccessTools.TypeByName(RenderManagerTypeName);
            if (renderManagerType == null)
            {
                ABLog.Dev("Progress Renderer compat: not present.");
                return;
            }

            try
            {
                // `public bool Rendering { get; private set; }` - an auto-property, so the
                // private setter is a real method and brackets the whole capture: it goes
                // true as the first statement of DoRendering, before the designation read,
                // and false as the last.
                renderingSetter = AccessTools.PropertySetter(renderManagerType, "Rendering");
            }
            catch (Exception e)
            {
                ABLog.Dev("Progress Renderer compat: Rendering setter not found (" + e.Message
                    + ") - captures will not be pinned to a level.");
            }

            try
            {
                manualRenderMethod = AccessTools.Method(renderManagerType, "DoManualRendering");
            }
            catch (Exception e)
            {
                ABLog.Dev("Progress Renderer compat: DoManualRendering not found ("
                    + e.Message + ") - the force-full-map keybinding stays unguarded.");
            }

            ABLog.Dev("Progress Renderer compat: ACTIVE (renderingSetter="
                + (renderingSetter != null ? "FOUND" : "absent")
                + " manualRender=" + (manualRenderMethod != null ? "FOUND" : "absent") + ").");
        }

        // ---- pin lifecycle ---------------------------------------------------

        /// <summary>Called from the <c>Rendering</c> setter postfix. <paramref name="map"/>
        /// is the render manager's OWN map, not <c>Find.CurrentMap</c> - Progress Renderer
        /// has not switched the current map yet when the flag goes up.</summary>
        internal static void NotifyRenderingChanged(Map map, bool rendering)
        {
            if (broken)
            {
                return;
            }
            try
            {
                if (!rendering)
                {
                    if (pinnedMap == map)
                    {
                        Release();
                    }
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return; // an ordinary map: their own code was already right for it
                }

                // ⚠ ORDER MATTERS. TargetBand may ask ABBandView.CurrentBand what the player
                // is looking at, and CurrentBand consults the pin. Resolving the band BEFORE
                // arming keeps that from reading its own answer back.
                int band = TargetBand(map, bands);
                if (!bands.BandExists(band))
                {
                    return;
                }
                pinnedBand = band;
                pinnedMarkers = null;
                pinnedAtMs = Environment.TickCount;
                pinnedMap = map;
                Patch_CameraDriver_ABClipViewToBand.Invalidate();
                ABLog.Dev("Progress Renderer: capture pinned to band " + band + " of "
                    + bands.bandCount + " on " + map + ".");
            }
            catch (Exception e)
            {
                Fail("arming a capture pin", e);
            }
        }

        private static void Release()
        {
            pinnedMap = null;
            pinnedMarkers = null;
            Patch_CameraDriver_ABClipViewToBand.Invalidate();
        }

        /// <summary>Stop bridging for the session and make sure the view is not left
        /// welded to a level on the way out.</summary>
        private static void Fail(string context, Exception e)
        {
            broken = true;
            Release();
            Log.ErrorOnce(ABLog.Tag + " Progress Renderer compat failed while " + context
                + "; the bridge is off for this session and captures will show the whole"
                + " stack: " + e, 762195951);
        }

        private static int TargetBand(Map map, ABBandMap bands)
        {
            int choice = ABMod.Settings != null
                ? ABMod.Settings.progressRendererLevel
                : LevelTopmost;
            switch (choice)
            {
                case LevelSurface:
                    return bands.surfaceBand;
                case LevelViewed:
                    return ABBandView.CurrentBand(map);
                default:
                    // Topmost is always viewable: the dug-gate in ABBandView.SetBand only
                    // applies BELOW the surface, and looking up has never needed stairs.
                    return bands.bandCount - 1;
            }
        }

        /// <summary>
        /// Is a capture pinning this map to a band right now? The hot half of the bridge -
        /// <see cref="ABBandView.CurrentBand"/> calls it several times a frame - so the
        /// no-capture case is one static reference compare and nothing else.
        /// </summary>
        internal static bool TryPinnedBand(Map map, out int band)
        {
            band = 0;
            if (pinnedMap == null || pinnedMap != map)
            {
                return false;
            }
            if (unchecked(Environment.TickCount - pinnedAtMs) > PinWatchdogMs)
            {
                // ⚠ The log is gated on the thread, not the setting. Log.Message is not
                // thread-safe and CurrentBand is reachable from a worker through the island
                // scopes; a self-heal that only ever fires when something has already gone
                // wrong must not be the thing that corrupts the log buffer.
                if (UnityData.IsInMainThread)
                {
                    ABLog.Dev("Progress Renderer: capture pin expired without a release;"
                        + " the view is going back to the player's own level.");
                }
                Release();
                return false;
            }
            band = pinnedBand;
            return true;
        }

        // ---- the render rect -------------------------------------------------

        /// <summary>
        /// Swap the corner markers Progress Renderer is about to read for ones that bound
        /// the pinned band.
        ///
        /// Their rule is "two or more markers means render their bounding box", so any
        /// marker the player left on ANOTHER level would stretch that box back across the
        /// stack. Out-of-band markers are therefore dropped, and if fewer than two survive
        /// the band's own corners are supplied. A player who has framed a region on the
        /// captured level keeps their framing exactly.
        ///
        /// Every non-corner designation is passed through untouched. Nothing else should be
        /// reading this list during the two or three frames a capture spans, but a work
        /// giver that does deserves to see the map it is actually standing on.
        /// </summary>
        internal static void SubstituteCornerMarkers(DesignationManager manager,
            ref List<Designation> result)
        {
            if (broken || pinnedMap == null || manager == null || result == null)
            {
                return;
            }
            try
            {
                if (manager.map != pinnedMap || !TryPinnedBand(manager.map, out int band))
                {
                    return;
                }
                DesignationDef marker = CornerMarkerDef();
                if (marker == null)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(manager.map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                CellRect rect = bands.RectOfBand(band);

                List<Designation> kept = new List<Designation>(result.Count + 2);
                int inBand = 0;
                for (int i = 0; i < result.Count; i++)
                {
                    Designation d = result[i];
                    if (d == null)
                    {
                        continue;
                    }
                    if (d.def != marker)
                    {
                        kept.Add(d);
                        continue;
                    }
                    if (rect.Contains(d.target.Cell))
                    {
                        kept.Add(d);
                        inBand++;
                    }
                }
                if (inBand < 2)
                {
                    foreach (Designation d in BandCorners(manager, rect, marker))
                    {
                        kept.Add(d);
                    }
                }
                result = kept;
            }
            catch (Exception e)
            {
                Fail("choosing the captured area", e);
            }
        }

        /// <summary>
        /// Two markers at opposite corners of the band, built once per capture.
        ///
        /// <c>designationManager</c> is filled in even though Progress Renderer only reads
        /// <c>target.Cell</c>: a Designation with a null manager NREs the moment anything
        /// asks it for its Map, and this list is visible to whoever else reads the property
        /// during the capture.
        /// </summary>
        private static List<Designation> BandCorners(DesignationManager manager, CellRect rect,
            DesignationDef marker)
        {
            if (pinnedMarkers != null)
            {
                return pinnedMarkers;
            }
            pinnedMarkers = new List<Designation>(2)
            {
                Corner(manager, marker, new IntVec3(rect.minX, 0, rect.minZ)),
                Corner(manager, marker, new IntVec3(rect.maxX, 0, rect.maxZ))
            };
            return pinnedMarkers;
        }

        private static Designation Corner(DesignationManager manager, DesignationDef marker,
            IntVec3 cell)
        {
            return new Designation(cell, marker) { designationManager = manager };
        }

        /// <summary>Resolved lazily rather than through a DefOf: a DefOf field is bound
        /// during startup and this bridge has no reason to exist before a map does.</summary>
        private static DesignationDef CornerMarkerDef()
        {
            if (!cornerMarkerResolved)
            {
                cornerMarkerResolved = true;
                cornerMarker = DefDatabase<DesignationDef>.GetNamedSilentFail(CornerMarkerDefName);
                if (cornerMarker == null)
                {
                    ABLog.Dev("Progress Renderer compat: the CornerMarker designation is"
                        + " missing, so the captured area cannot be narrowed.");
                }
            }
            return cornerMarker;
        }

        /// <summary>
        /// Their second keybinding asks for the full map explicitly, and on a banded map
        /// that is the request that cannot be served - it skips the designation read
        /// entirely, so the rect is the whole stack and the render texture is the one Unity
        /// refuses to allocate. Downgrading it to an ordinary capture gives the player a
        /// picture instead of a failure; the setting already says which level they get.
        /// </summary>
        internal static void ClearFullMapRequest(Map map, ref bool forceRenderFullMap)
        {
            if (broken || !forceRenderFullMap || map == null)
            {
                return;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                forceRenderFullMap = false;
                ABLog.Dev("Progress Renderer: full-map capture downgraded to a single level"
                    + " (the whole stack is past Unity's texture limit).");
            }
            catch (Exception e)
            {
                Fail("guarding a full-map capture", e);
            }
        }

        /// <summary>One line for the settings page, so a player can tell the bridge is
        /// live without turning on verbose logging.</summary>
        internal static string DescribeTarget()
        {
            Map map = Current.ProgramState == ProgramState.Playing ? Find.CurrentMap : null;
            ABBandMap bands = map != null ? ABBands.CompOf(map) : null;
            if (bands == null || !bands.Banded)
            {
                return null;
            }
            int level = TargetBand(map, bands) - bands.surfaceBand;
            return level == 0
                ? "AB_PRLevelNowSurface".Translate().ToString()
                : "AB_PRLevelNow".Translate(level > 0 ? "+" + level : level.ToString())
                    .ToString();
        }
    }

    /// <summary>
    /// Bracket a capture: pin the viewed band while Progress Renderer is rendering, release
    /// it afterwards. See <see cref="ProgressRendererCompat"/> for why the setter is the
    /// bracket and what the pin buys.
    ///
    /// <c>__instance</c> is declared as the vanilla base <c>MapComponent</c> so this file
    /// names no foreign type; the field we want, <c>map</c>, is declared there anyway.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_ProgressRenderer_ABPinCaptureBand
    {
        private static bool Prepare()
        {
            return ProgressRendererCompat.Present
                && ProgressRendererCompat.RenderingSetterTarget != null;
        }

        private static MethodBase TargetMethod()
        {
            return ProgressRendererCompat.RenderingSetterTarget;
        }

        private static void Postfix(MapComponent __instance, bool value)
        {
            try
            {
                ProgressRendererCompat.NotifyRenderingChanged(__instance?.map, value);
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " Progress Renderer pin patch threw: " + e, 762195952);
            }
        }
    }

    /// <summary>Hand Progress Renderer a render rect that is one level rather than the
    /// whole stack - see <see cref="ProgressRendererCompat.SubstituteCornerMarkers"/>.
    ///
    /// Not installed at all unless Progress Renderer is loaded: <c>Prepare</c> is what keeps
    /// this off an otherwise untouched property getter.</summary>
    [HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.AllDesignations),
        MethodType.Getter)]
    public static class Patch_DesignationManager_ABCaptureArea
    {
        private static bool Prepare()
        {
            return ProgressRendererCompat.Present;
        }

        private static void Postfix(DesignationManager __instance, ref List<Designation> __result)
        {
            try
            {
                ProgressRendererCompat.SubstituteCornerMarkers(__instance, ref __result);
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " Progress Renderer capture-area patch threw: " + e,
                    762195953);
            }
        }
    }

    /// <summary>Their force-full-map keybinding asks for an image Unity cannot allocate on
    /// a banded map - see <see cref="ProgressRendererCompat.ClearFullMapRequest"/>.</summary>
    [HarmonyPatch]
    public static class Patch_ProgressRenderer_ABNoFullStackCapture
    {
        private static bool Prepare()
        {
            return ProgressRendererCompat.Present
                && ProgressRendererCompat.ManualRenderTarget != null;
        }

        private static MethodBase TargetMethod()
        {
            return ProgressRendererCompat.ManualRenderTarget;
        }

        private static void Prefix(MapComponent __instance, ref bool forceRenderFullMap)
        {
            try
            {
                ProgressRendererCompat.ClearFullMapRequest(__instance?.map,
                    ref forceRenderFullMap);
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " Progress Renderer full-map guard threw: " + e,
                    762195954);
            }
        }
    }
}
