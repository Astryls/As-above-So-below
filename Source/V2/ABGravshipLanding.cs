using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AsAboveSoBelow;

internal static class ABGravshipLanding
{
    private static IntVec3 Project(IntVec3 cell) => new(cell.x, 0, cell.z);

    private static void ProjectList(List<IntVec3> cells)
    {
        if (cells == null || !cells.Any(c => c.y != 0)) return;
        var projected = cells.Select(Project).Distinct().ToList();
        cells.Clear();
        cells.AddRange(projected);
    }

    [HarmonyPatch(typeof(GravshipLandingMarker), nameof(GravshipLandingMarker.CacheCells))]
    private static class Marker
    {
        private static void Postfix(List<IntVec3> ___gravshipCells, List<IntVec3> ___thrusterCells)
        {
            ProjectList(___gravshipCells);
            ProjectList(___thrusterCells);
        }
    }

    private static readonly Func<IntVec3, Map, AcceptanceReport> NativeCell =
        AccessTools.Method(typeof(Designator_MoveGravship), "IsValidCell")
            .CreateDelegate<Func<IntVec3, Map, AcceptanceReport>>();

    [ThreadStatic] private static bool upper;
    internal static bool CheckingUpper => upper;

    // The designator adds the local offset to a surface root. Keep that
    // coordinate for drawing and translate only at the map queries.
    private static IntVec3 Physical(IntVec3 cell, Map map) =>
        ABGravshipTransport.Unpack(Project(cell), new IntVec3(0, cell.y, 0), map);

    private static TerrainDef Contact(IntVec3 cell, Map map)
    {
        if (cell.y == 0) return cell.GetTerrain(map);
        var bands = ABBands.CompOf(map);
        if (bands?.BandExists(bands.BandForLevel(cell.y)) != true
            || !bands.RectOfBand(bands.surfaceBand).Contains(Project(cell))) return TerrainDefOf.Space;
        var physical = Physical(cell, map);
        if (!physical.InBounds(map)) return TerrainDefOf.Space;
        var terrain = physical.GetTerrain(map);
        return terrain == ABDefOf.AB_OpenAir ? TerrainDefOf.Space : terrain;
    }

    private static AcceptanceReport Validate(IntVec3 cell, Map map)
    {
        var bands = ABBands.CompOf(map);
        if (cell.y != 0 && bands?.BandExists(bands.BandForLevel(cell.y)) != true)
            return "AB_GravshipMissingLevel".Translate(cell.y);
        if (bands?.Banded == true && !bands.RectOfBand(bands.surfaceBand).Contains(Project(cell)))
            return "GravshipOutOfBounds".Translate();
        var physical = Physical(cell, map);
        bool old = upper;
        upper = cell.y != 0;
        var blockers = map.landingBlockers;
        if (upper && blockers != null && ABOrbitRules.IsSpaceTile(map.Tile))
            map.landingBlockers = UpperBlockers(map);
        try
        {
            var result = NativeCell(physical, map);
            if (!result.Accepted && upper)
                return "AB_GravshipObstruction".Translate(cell.y, physical.ToString(), result.Reason);
            return result;
        }
        finally
        {
            upper = old;
            map.landingBlockers = blockers;
        }
    }

    [HarmonyPatch(typeof(Designator_MoveGravship), "ValidGravshipLocation")]
    private static class Manual
    {
        private static IEnumerable<IntVec3> Decks(GravshipLandingMarker marker) => marker.gravship.Foundations.Keys;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var cells = AccessTools.PropertyGetter(typeof(GravshipLandingMarker), "GravshipCells");
            var terrain = AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetTerrain));
            int sites = 0;
            foreach (var i in instructions)
            {
                if (i.Calls(cells) || i.Calls(terrain) || i.Calls(NativeCell.Method))
                {
                    sites++;
                    i.operand = i.Calls(cells) ? AccessTools.Method(typeof(Manual), nameof(Decks))
                        : AccessTools.Method(typeof(ABGravshipLanding), i.Calls(terrain) ? nameof(Contact) : nameof(Validate));
                    i.opcode = OpCodes.Call;
                }
                yield return i;
            }
            if (sites != 3) throw new InvalidOperationException("Missing gravship designation queries");
        }

        private static void Postfix(List<IntVec3> validCells, List<IntVec3> invalidCells)
        {
            if (validCells == null || invalidCells == null) return;
            ProjectList(validCells);
            ProjectList(invalidCells);
            if (invalidCells.Count == 0) return;
            var invalid = invalidCells.ToHashSet();
            validCells.RemoveAll(invalid.Contains);
        }
    }

    // Orbit has two full-width blockers to constrain the marker to the
    // surface. A carried upper deck still checks every other blocker.
    private static List<CellRect> UpperBlockers(Map map)
    {
        var bands = ABBands.CompOf(map);
        var surface = bands.RectOfBand(bands.surfaceBand);
        var south = new CellRect(0, 0, map.Size.x, surface.minZ);
        int z = surface.maxZ + 1;
        var north = new CellRect(0, z, map.Size.x, map.Size.z - z);
        var actual = new List<CellRect>(map.landingBlockers);
        actual.Remove(south);
        actual.Remove(north);
        return actual;
    }

    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentOnGUI))]
    private static class Confirm
    {
        // Vanilla Gravship Expanded replaces vanilla's confirmation with this method.
        internal static readonly System.Reflection.MethodInfo Expanded = AccessTools.Method(
            "VanillaGravshipExpanded.WorldComponent_GravshipController_WorldComponentOnGUI_Patch:TryBeginLanding");

        private static bool Prepare() => Expanded == null;

        internal static bool Fits(GravshipLandingMarker marker)
        {
            var cells = marker.gravship.Foundations.Keys;
            if (cells.Any(c => c.y != 0))
                foreach (var local in cells)
                {
                    var report = Validate(marker.Position + local, marker.Map);
                    if (report.Accepted) continue;
                    Messages.Message(report.Reason, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
            return true;
        }

        private static bool TryBegin(GravshipLandingMarker marker, WorldComponent_GravshipController controller)
        {
            if (!Fits(marker)) return false;
            marker.BeginLanding(controller);
            return true;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var next = generator.DefineLabel();
            return new CodeMatcher(instructions)
                .MatchStartForward(new CodeMatch(i => i.Calls(AccessTools.Method(typeof(GravshipLandingMarker), "BeginLanding"))))
                .ThrowIfInvalid("Missing gravship confirmation")
                .SetInstructionAndAdvance(CodeInstruction.Call(typeof(Confirm), nameof(TryBegin)))
                .Insert(new CodeInstruction(OpCodes.Brtrue, next), new CodeInstruction(OpCodes.Ret))
                .Advance(2).AddLabels(new[] { next }).InstructionEnumeration();
        }
    }

    [HarmonyPatch]
    private static class ConfirmExpanded
    {
        private static bool Prepare() => Confirm.Expanded != null;
        private static System.Reflection.MethodBase TargetMethod() => Confirm.Expanded;
        private static bool Prefix(GravshipLandingMarker marker) => Confirm.Fits(marker);
    }

    // Vanilla Gravship Expanded lets a ship crash into what stands in its way, but looks for it only under the
    // marker. Give it the cells each deck really lands on.
    [HarmonyPatch]
    private static class CrashExpanded
    {
        private static bool Prepare() => Confirm.Expanded != null;

        private static IEnumerable<System.Reflection.MethodBase> TargetMethods() => new[]
        {
            Confirm.Expanded,
            AccessTools.Method("VanillaGravshipExpanded.Designator_MoveGravship_DesignateSingleCell_Patch:Prefix")
        };

        private static IEnumerable<IntVec3> Footprint(GravshipLandingMarker marker)
        {
            var map = marker.Map ?? Find.CurrentMap;
            return marker.gravship.Foundations.Keys.Select(c => ABGravshipTransport.Unpack(IntVec3.Zero, c, map));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            new CodeMatcher(instructions)
                .MatchStartForward(new CodeMatch(i => i.Calls(AccessTools.PropertyGetter(typeof(GravshipLandingMarker), "GravshipCells"))))
                .ThrowIfInvalid("Missing Vanilla Gravship Expanded landing cells")
                .SetInstruction(CodeInstruction.Call(typeof(CrashExpanded), nameof(Footprint)))
                .InstructionEnumeration();
    }

    // Its marker highlights what the ship would crash into.
    [HarmonyPatch]
    private static class HighlightExpanded
    {
        private static readonly System.Reflection.MethodInfo InCell =
            AccessTools.Method("VanillaGravshipExpanded.GravshipMapGenUtility:GetBlockingThingsInCell");

        private static readonly Func<IntVec3, Map, IEnumerable<Thing>> BlockingInCell =
            InCell == null ? null : AccessTools.MethodDelegate<Func<IntVec3, Map, IEnumerable<Thing>>>(InCell);

        private static bool Prepare() => Confirm.Expanded != null;

        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method("VanillaGravshipExpanded.GravshipLandingMarker_DrawAt_Patch:DrawCustomDiagonalStripes");

        private static IEnumerable<Thing> Blocking(IntVec3 cell, Map map, GravshipLandingMarker marker)
        {
            int level = 0;
            do
            {
                var deck = cell + new IntVec3(0, level, 0);
                if (marker.gravship.Foundations.ContainsKey(deck - marker.Position))
                    foreach (var thing in BlockingInCell(Physical(deck, map), map)) yield return thing;
            }
            while (++level < (ABBands.CompOf(map)?.bandCount ?? 1));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            new CodeMatcher(instructions)
                .MatchStartForward(new CodeMatch(i => i.Calls(InCell)))
                .ThrowIfInvalid("Missing Vanilla Gravship Expanded crash highlight")
                .InsertAndAdvance(new CodeInstruction(OpCodes.Ldarg_S, 4))
                .SetInstruction(CodeInstruction.Call(typeof(HighlightExpanded), nameof(Blocking)))
                .InstructionEnumeration();
    }

    // It also moves people out from under the ship.
    [HarmonyPatch]
    private static class EvacuateExpanded
    {
        private static bool Prepare() => Confirm.Expanded != null;

        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method("VanillaGravshipExpanded.GravshipPlacementUtility_PlaceGravshipInMap_Patch:Prefix");

        private static HashSet<IntVec3> Decks(IEnumerable<IntVec3> cells, Map map) => cells.Select(c => Physical(c, map)).ToHashSet();

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            new CodeMatcher(instructions)
                .MatchStartForward(new CodeMatch(i => i.operand is System.Reflection.MethodInfo { Name: "ToHashSet" }))
                .ThrowIfInvalid("Missing Vanilla Gravship Expanded landing cells")
                .InsertAndAdvance(new CodeInstruction(OpCodes.Ldarg_1))
                .SetInstruction(CodeInstruction.Call(typeof(EvacuateExpanded), nameof(Decks)))
                .InstructionEnumeration();
    }

    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateLanding))]
    private static class Effects
    {
        private static IEnumerable<IntVec3> Offsets(GravshipLandingMarker marker, Map map) =>
            marker.gravship.Foundations.Keys.Select(c => ABGravshipTransport.Unpack(IntVec3.Zero, c, map));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var cells = AccessTools.PropertyGetter(typeof(GravshipLandingMarker), "GravshipCells");
            int sites = 0;
            foreach (var i in instructions)
            {
                // The first use frames the curtain. The second drives trees and pollution.
                if (i.Calls(cells) && ++sites == 2)
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(i);
                    yield return CodeInstruction.Call(typeof(Effects), nameof(Offsets));
                }
                else yield return i;
            }
            if (sites != 2) throw new InvalidOperationException("Missing gravship landing effects");
        }
    }
}
