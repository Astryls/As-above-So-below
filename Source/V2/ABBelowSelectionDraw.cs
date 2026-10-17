using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// V2 world-space UI for the band below: selection brackets, path lines and forbidden
    /// markers.
    ///
    /// Same root cause as every other geometry item - these draw at the thing's REAL world
    /// position, which for a thing one band down is a Slot away, so they render far off
    /// screen and simply appear "missing" while the thing itself is plainly visible through
    /// the floor.
    ///
    /// NOT solved by patching Thing.DrawPos globally, which would be the obvious universal
    /// lever: the see-below renderer prints below things at their real positions and then
    /// translates the emitted vertices, so a pre-localized DrawPos would double-shift
    /// everything it draws. Each UI surface is therefore corrected at its own draw site.
    /// </summary>
    public static class ABBelowSelectionDraw
    {
        /// <summary>Shift a world position up into the current view band, when the thing is
        /// below and genuinely visible through open air.</summary>
        public static bool TryLocalize(Map map, Vector3 world, out Vector3 localized)
        {
            return ABBelowOverlays.TryLocalizeToView(map, world, out localized);
        }
    }

    /// <summary>
    /// Selection brackets for things seen through the floor.
    ///
    /// ⚠ 1.7 (run #5): this used to be a prefix on the generic
    /// `SelectionDrawerUtility.CalculateSelectionBracketPositionsWorld<object>`. On 1.7's
    /// CoreCLR runtime Harmony attached it (GetPatchInfo listed it) and it was never called,
    /// not even by a direct call: an instantiation over a reference type runs the shared
    /// canonical code, which the patch did not reach. Every bracket for a below thing was
    /// drawn at its real position a whole Slot away, outside the view. So the caller is
    /// transpiled instead: each call to the generic method in
    /// `SelectionDrawer.DrawSelectionBracketFor` goes through `Calc`, a plain static, which
    /// lifts the position and calls the original. The four bracket corners are computed
    /// from that position; the draw loop scales them about `carryDrawPos`, which is
    /// lifted by the same delta (see the transpiler), so the whole bracket moves.
    /// </summary>
    [HarmonyPatch(typeof(SelectionDrawer), nameof(SelectionDrawer.DrawSelectionBracketFor))]
    public static class Patch_SelectionBrackets_ABBelow
    {
        internal static int rewritten;

        internal static int calls;

        internal static int localized;

        internal static Vector3 lastIn;

        internal static Vector3 lastOut;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo calc = AccessTools.Method(typeof(Patch_SelectionBrackets_ABBelow), nameof(Calc));
            MethodInfo liftPivot = AccessTools.Method(typeof(Patch_SelectionBrackets_ABBelow), nameof(LiftPivot));
            MethodInfo sub = AccessTools.Method(typeof(Vector3), "op_Subtraction", new[] { typeof(Vector3), typeof(Vector3) });
            List<CodeInstruction> code = new List<CodeInstruction>(instructions);
            rewritten = 0;
            pivotsLifted = 0;
            int lastCall = -1;
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction ins = code[i];
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt)
                    && ins.operand is MethodInfo m
                    && m.Name == "CalculateSelectionBracketPositionsWorld"
                    && m.DeclaringType == typeof(SelectionDrawerUtility)
                    && m.IsGenericMethod
                    && m.GetGenericArguments()[0] == typeof(object))
                {
                    ins.opcode = OpCodes.Call;
                    ins.operand = calc;
                    rewritten++;
                    lastCall = i;
                }
            }
            if (rewritten == 0)
            {
                Log.Warning(ABLog.Tag + " selection brackets: no CalculateSelectionBracketPositionsWorld<object>"
                    + " call found in SelectionDrawer.DrawSelectionBracketFor; things seen through the floor"
                    + " will show no brackets.");
                return code;
            }
            // The draw loop scales each corner about the pivot: (bracketLocs[i] - carryDrawPos)
            // * num + carryDrawPos. With only the corners lifted, the lift came out multiplied
            // by num (0.8 on a shared cell, up to 2 for a pawn at far zoom), so the pivot is
            // lifted by the same delta. The pivot is the local loaded just before the first
            // Vector3 subtraction after the last bracket call.
            int pivot = -1;
            for (int i = lastCall + 1; i < code.Count && pivot < 0; i++)
            {
                if (code[i].Calls(sub) && code[i - 1].IsLdloc())
                {
                    pivot = LocalIndex(code[i - 1]);
                }
            }
            // Both reads or neither: lifting one of the two puts the corners back where they
            // started, or lifts them twice.
            List<int> sites = new List<int>();
            for (int i = lastCall + 1; pivot >= 0 && i < code.Count; i++)
            {
                if (code[i].IsLdloc() && code[i].opcode != OpCodes.Ldloca && code[i].opcode != OpCodes.Ldloca_S
                    && LocalIndex(code[i]) == pivot)
                {
                    sites.Add(i);
                }
            }
            if (sites.Count == 2)
            {
                code.Insert(sites[1] + 1, new CodeInstruction(OpCodes.Call, liftPivot));
                code.Insert(sites[0] + 1, new CodeInstruction(OpCodes.Call, liftPivot));
                pivotsLifted = 2;
            }
            else
            {
                Log.Warning(ABLog.Tag + " selection brackets: found " + sites.Count + " read(s) of the draw pivot,"
                    + " expected 2; left it alone, so brackets of stacked items or zoomed-out pawns seen"
                    + " through the floor may sit off their thing.");
            }
            return code;
        }

        private static int LocalIndex(CodeInstruction ins)
        {
            if (ins.opcode == OpCodes.Ldloc_0) return 0;
            if (ins.opcode == OpCodes.Ldloc_1) return 1;
            if (ins.opcode == OpCodes.Ldloc_2) return 2;
            if (ins.opcode == OpCodes.Ldloc_3) return 3;
            if (ins.operand is LocalVariableInfo lv) return lv.LocalIndex;
            if (ins.operand is byte or ushort or int) return System.Convert.ToInt32(ins.operand);
            return -1;
        }

        internal static int pivotsLifted;

        private static Vector3 liftDelta;

        public static Vector3 LiftPivot(Vector3 pivot)
        {
            return pivot + liftDelta;
        }

        public static void Calc(Vector3[] bracketLocs, object obj, Vector3 worldPos, Vector2 worldSize,
            Dictionary<object, float> selectTimes, Vector2 textureSize, float jumpDistanceFactor,
            float deselectedJumpFactor)
        {
            calls++;
            lastIn = worldPos;
            liftDelta = Vector3.zero;
            try
            {
                if (ABBelowSelectionDraw.TryLocalize(Find.CurrentMap, worldPos, out Vector3 local))
                {
                    liftDelta = local - worldPos;
                    worldPos = local;
                    localized++;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "V2 below selection brackets");
            }
            lastOut = worldPos;
            SelectionDrawerUtility.CalculateSelectionBracketPositionsWorld(bracketLocs, obj, worldPos, worldSize,
                selectTimes, textureSize, jumpDistanceFactor, deselectedJumpFactor);
        }
    }

    // ⚠⚠ THE PATH LINE PATCH THAT LIVED HERE HAS BEEN DELETED. ONE OWNER ONLY.
    //
    // `Patch_PawnPath_ABLiftPathLine` in ABTransitVisuals.cs now owns `PawnPath.DrawPath`.
    // For a while BOTH existed as prefixes on the same method - this one, and the newer one
    // added without checking whether the job was already done - which is the "two resolvers
    // for one quantity" trap recorded in §14, walked into by the agent that wrote the note.
    //
    // The old implementation is also the one that produced the "line goes half way then
    // straight down" report, and the reason is worth keeping: it localized each node through
    // `ABBelowSelectionDraw.TryLocalize`, which is VISIBILITY GATED (it lifts a position only
    // when the thing is genuinely visible through open air). That gate is exactly right for
    // selection brackets and forbidden markers - do not draw a bracket for something you
    // cannot see - and exactly wrong for a POLYLINE, because a chain needs every node in the
    // same frame of reference. One node under an opaque floor failed to localize, got drawn
    // at its true coordinates a whole Slot away, and the segment reaching it ran vertically
    // off the screen. Trapped at `GenDraw.DrawLineBetween` with a=band 2, b=band 1, dz=127
    // against slot=128.
    //
    // ⚠ SO THE RULE IS PER-SURFACE, NOT GLOBAL: VISIBILITY-GATE A MARKER, GEOMETRICALLY LIFT
    // A CHAIN. The replacement uses `ABUIGeometry.LiftToView`, which always lifts by the band
    // delta and never asks whether the cell can be seen.

    /// <summary>
    /// Forbidden markers for the band below.
    ///
    /// OverlayDrawer builds these straight into a draw batch from the thing's own position,
    /// with no seam to redirect, so rather than fight it the marker is simply drawn again at
    /// the localized position. Vanilla's copy still renders off screen where nobody sees it,
    /// which costs nothing and keeps this purely additive.
    /// </summary>
    [StaticConstructorOnStartup]
    [HarmonyPatch(typeof(OverlayDrawer), nameof(OverlayDrawer.DrawAllOverlays))]
    public static class Patch_OverlayDrawer_ABBelowForbidden
    {
        private static readonly Material ForbiddenMat =
            MaterialPool.MatFrom("Things/Special/ForbiddenOverlay", ShaderDatabase.MetaOverlay);

        /// <summary>Vanilla's OWN registry of things carrying a persistent overlay.
        ///
        /// CompForbiddable.UpdateOverlayHandle registers through overlayDrawer.Enable, which
        /// lands in this dictionary, and DrawAllOverlays does NOT clear it (only the transient
        /// overlaysToDraw is cleared) - so a postfix reads it safely.
        ///
        /// This replaced a full per-cell sweep of the translated view rect, which measured at
        /// 1.41 ms EVERY FRAME - 74% of the entire mod's profiled cost. The old loop paid a
        /// ThingsListAtFast fetch for every open-air cell on screen, which is the worst case
        /// precisely when the feature matters (standing in the sky band looking down at open
        /// surface, where almost no cell rejects early). Iterating the handful of things that
        /// actually HAVE an overlay is the same work vanilla itself does one line earlier.</summary>
        private static readonly AccessTools.FieldRef<OverlayDrawer, Dictionary<Thing, ThingOverlaysHandle>>
            HandlesRef = AccessTools.FieldRefAccess<OverlayDrawer, Dictionary<Thing, ThingOverlaysHandle>>(
                "overlayHandles");

        /// <summary>Cheap pre-filter. The authoritative predicate stays IsForbidden below, so
        /// the drawn result is bit-identical to the old sweep.</summary>
        private const OverlayTypes ForbiddenAny =
            OverlayTypes.Forbidden | OverlayTypes.ForbiddenBig;

        private static void Postfix(OverlayDrawer __instance)
        {
            try
            {
                Map map = Find.CurrentMap;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !ABGuard.On(ABGuard.Rendering))
                {
                    return;
                }
                int viewBand = ABBandView.CurrentBand(map);
                if (viewBand <= 0)
                {
                    return;
                }
                // Fog gate: the handle walk below fog-rejects per thing; skip it whole
                // when every band under the view is fully fogged.
                if (!bands.AnyUnfoggedBelow(viewBand))
                {
                    return;
                }
                // The view rect in the VIEWING band; visibility of anything under it is
                // resolved per column. Shifting the rect down one Slot only ever found the
                // level directly below, so interaction icons vanished from level 2 upward.
                CellRect view = Find.CameraDriver.CurrentViewRect;
                Dictionary<Thing, ThingOverlaysHandle> handles = HandlesRef(__instance);
                if (handles == null || handles.Count == 0)
                {
                    return;
                }
                FogGrid fog = map.fogGrid;
                TerrainGrid terrain = map.terrainGrid;
                // This redraw never enters OverlayDrawer.RenderForbiddenOverlay, which is
                // where Toggleable Overlays' transpiler lives - so with "hide forbidden" on,
                // the current level's X's vanished and the level below's stayed lit. The
                // bridge re-applies their rule; the push is what makes their mouse test mean
                // "the cell this column shows".
                ToggleableOverlaysCompat.PushBelowMouse(map, bands, viewBand);
                try
                {
                    // Dictionary foreach uses a struct enumerator: no allocation on this per-frame path.
                    foreach (KeyValuePair<Thing, ThingOverlaysHandle> entry in handles)
                    {
                        Thing t = entry.Key;
                        if (t == null || !t.Spawned || t.Map != map)
                        {
                            continue;
                        }
                        if (entry.Value == null
                            || (entry.Value.OverlayTypes & ForbiddenAny) == OverlayTypes.None)
                        {
                            continue;
                        }
                        IntVec3 c = t.Position;
                        int band = bands.BandOf(c);
                        if (band < 0 || band >= viewBand || fog.IsFogged(c))
                        {
                            continue;
                        }
                        IntVec3 above = bands.Translate(c, viewBand);
                        if (!above.InBounds(map) || !view.Contains(above))
                        {
                            continue; // off screen
                        }
                        if (!ABBands.TryResolveVisibleBelow(map, bands, above,
                                out IntVec3 seen, out int drop)
                            || seen.x != c.x || seen.z != c.z)
                        {
                            continue; // not what this column shows
                        }
                        if (!t.IsForbidden(Faction.OfPlayer))
                        {
                            continue;
                        }
                        if (!ToggleableOverlaysCompat.AllowForbiddenBelow(t))
                        {
                            continue; // hidden by the player's Toggleable Overlays settings
                        }
                        Vector3 pos = t.DrawPos;
                        pos.z += drop;
                        if (t.RotatedSize.z == 1)
                        {
                            pos.z -= 0.3f;
                        }
                        else
                        {
                            pos.z -= t.RotatedSize.z * 0.3f;
                        }
                        pos.y = AltitudeLayer.MetaOverlays.AltitudeFor();
                        Graphics.DrawMesh(MeshPool.plane05,
                            Matrix4x4.TRS(pos, Quaternion.identity, Vector3.one), ForbiddenMat, 0);
                    }
                }
                finally
                {
                    ToggleableOverlaysCompat.PopMouse();
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "V2 below forbidden overlay");
            }
        }
    }
}
