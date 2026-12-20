using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AsAboveSoBelow;

internal static class ABGravshipTransport
{
    // Only ship-local coordinates carry a level. Odyssey rotates x/z and
    // scribes all three components, including dictionary keys.
    internal static IntVec3 Pack(IntVec3 cell, IntVec3 origin, Map map)
    {
        var bands = ABBands.CompOf(map);
        if (bands?.Banded != true) return cell - origin;
        var local = bands.Translate(cell, bands.BandOf(origin)) - origin;
        local.y = bands.LevelOf(cell);
        return local;
    }

    // Keep the rotated caches independent of the destination's slot height.
    internal static IntVec3 Unpack(IntVec3 root, IntVec3 local, Map map)
    {
        if (local.y == 0) return root + local;
        var bands = ABBands.CompOf(map);
        return new IntVec3(root.x + local.x, 0, root.z + local.z + local.y * bands.Slot);
    }

    [HarmonyPatch]
    private static class Coordinates
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Gravship), "CopyCellContents");
            yield return AccessTools.Method(typeof(Gravship), "TransferZones");
            yield return AccessTools.Method(typeof(Gravship), "CopyAreas");

            var placement = typeof(GravshipPlacementUtility);
            yield return AccessTools.Method(placement, "SpawnTerrain", new[] { typeof(Map), typeof(IntVec3),
                typeof(Dictionary<IntVec3, TerrainDef>), typeof(bool) });
            yield return AccessTools.Method(placement, "SpawnTerrain", new[] { typeof(Gravship), typeof(Map), typeof(IntVec3) });
            foreach (string name in new[] { "SpawnGas", "SpawnNonPawnThings", "SpawnPawns", "SpawnRoofs",
                "CopyDesignations", "CopyAreasIntoMap", nameof(GravshipPlacementUtility.ApplyTemperatureVacuumFromBase) })
                yield return AccessTools.Method(placement, name);
            yield return AccessTools.Method(typeof(MoveableArea_Allowed), nameof(MoveableArea_Allowed.TryCreateArea));
            yield return AccessTools.Method(typeof(MoveableStockpile), nameof(MoveableStockpile.TryCreateStockpile));
            yield return AccessTools.Method(typeof(MoveableGrowZone), nameof(MoveableGrowZone.TryCreateGrowZone));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            bool packing = original.DeclaringType == typeof(Gravship);
            var op = AccessTools.Method(typeof(IntVec3), packing ? "op_Subtraction" : "op_Addition",
                new[] { typeof(IntVec3), typeof(IntVec3) });
            var map = original.GetParameters().Single(p => p.ParameterType == typeof(Map)
                || p.ParameterType == typeof(AreaManager) || p.ParameterType == typeof(ZoneManager));
            int count = 0;
            foreach (var code in instructions)
            {
                if (!code.Calls(op))
                {
                    yield return code;
                    continue;
                }

                count++;
                yield return CodeInstruction.LoadArgument(map.Position + (original.IsStatic ? 0 : 1)).MoveLabelsFrom(code);
                if (map.ParameterType != typeof(Map))
                    yield return CodeInstruction.LoadField(map.ParameterType, "map");
                yield return CodeInstruction.Call(typeof(ABGravshipTransport), packing ? nameof(Pack) : nameof(Unpack));
            }
            int expected = original.Name switch
            {
                "CopyCellContents" or "CopyAreas" => 3,
                "TransferZones" => 2,
                "CopyAreasIntoMap" => 5,
                _ => 1
            };
            if (count != expected) throw new InvalidOperationException($"Unexpected gravship offsets in {original}: {count}");
        }
    }

    // Departure bypasses both RemoveFoundation and SetRoof. Re-derive
    // exposed backing and the cells above removed roofs after all removals.
    [HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.GenerateGravship))]
    private static class Departure
    {
        private static void Prefix(Building_GravEngine engine, out Map __state) => __state = engine.Map;

        private static void Postfix(Map __state, Gravship __result)
        {
            var bands = ABBands.CompOf(__state);
            if (__result == null || bands?.Banded != true) return;
            var root = bands.Translate(__result.originalPosition, bands.surfaceBand);
            // CopyCellContents records a roof entry (even null) for every
            // occupied cell until ExposeData removes nulls on save.
            foreach (var (local, roof) in __result.Roofs)
            {
                var cell = Unpack(root, local, __state);
                if (local.y > 0)
                    ABSkySync.SyncAbove(__state, bands.Translate(cell, bands.BandForLevel(local.y - 1)));
                if (roof != null) ABSkySync.SyncAbove(__state, cell);
            }
        }
    }

    // Only the native rectangle builder needs a distinct planar footprint.
    [HarmonyPatch(typeof(Gravship), "UpdateBoundingBoxes")]
    private static class Outline
    {
        private static void Prefix(ref HashSet<IntVec3> occupiedCells)
        {
            if (occupiedCells.Any(c => c.y != 0))
                occupiedCells = occupiedCells.Select(c => new IntVec3(c.x, 0, c.z)).ToHashSet();
        }
    }

    // Landing jumps to its marker. Takeoff pans directly to the capture center,
    // so the camera clamp must already be on the engine's floor.
    [HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateTakeoff))]
    private static class TakeoffView
    {
        private static void Prefix(Building_GravEngine engine)
        {
            var map = engine.Map;
            var bands = ABBands.CompOf(map);
            if (bands?.Banded != true) return;
            int band = bands.BandOf(engine.Position);
            if (band != ABBandView.CurrentBand(map))
                ABBandView.SetBand(map, band);
        }
    }

    [HarmonyPatch]
    private static class Capture
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Constructor(typeof(Gravship), new[] { typeof(Building_GravEngine) });
            yield return AccessTools.Method(typeof(GravshipCapturer), nameof(GravshipCapturer.BeginGravshipRender));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var bounds = AccessTools.Method(typeof(CellRect), nameof(CellRect.FromCellList));
            var code = instructions.ToList();
            int i = code.FindIndex(c => c.Calls(bounds));
            if (i < 0) throw new InvalidOperationException("Missing gravship capture bounds");
            code.Insert(i, new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(code[i]));
            code[i + 1] = CodeInstruction.Call(typeof(Capture), nameof(ProjectedBounds));
            return code;
        }

        private static CellRect ProjectedBounds(IEnumerable<IntVec3> cells, Building_GravEngine engine)
        {
            var bands = ABBands.CompOf(engine.Map);
            if (bands?.Banded != true) return CellRect.FromCellList(cells);
            int band = bands.BandOf(engine.Position);
            return CellRect.FromCellList(cells.Select(c => bands.Translate(c, band)));
        }
    }
}
