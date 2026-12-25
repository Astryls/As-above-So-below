using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Unity.Collections;
using Verse;

namespace AsAboveSoBelow;

/// <summary>Vanilla's generation steps measure the whole map. On a stacked map that must mean the ground
/// floor, or they build on floors that are replaced afterwards.</summary>
internal static class ABGenerationBounds
{
    /// <summary>Runs every step of a gravship destination with the ground floor as the whole map.</summary>
    internal static void ConfineToGround(Map map)
    {
        // Steps read past the ground's edge, where nothing will write terrain any more.
        TerrainDef filler = ABOrbitRules.IsSpaceTile(map.Tile) ? TerrainDefOf.Space : TerrainDefOf.Soil;
        using (map.pathing.DisableIncrementalScope())
            foreach (IntVec3 cell in map.AllCells)
                map.terrainGrid.SetTerrain(cell, filler);
        if (ABRandomFloors.TryGenerationRect(map, out CellRect ground))
            ABBandScope.Push(map, ground, false);
    }

    [HarmonyPatch(typeof(GenGrid), nameof(GenGrid.BoundsRect), typeof(Map), typeof(int))]
    private static class Bounds
    {
        private static bool Prefix(Map map, int contractedBy, ref CellRect __result)
        {
            if (!ABRandomFloors.TryGenerationRect(map, out CellRect ground)) return true;
            __result = ground.ContractedBy(contractedBy);
            return false;
        }
    }

    // A flood stops at the edge of the map. Otherwise fog would lift around the outside, off to a pocket
    // that only opens onto the edge.
    [HarmonyPatch(typeof(FloodFiller), nameof(FloodFiller.FloodFill), typeof(IntVec3), typeof(Predicate<IntVec3>),
        typeof(Func<IntVec3, int, bool>), typeof(int), typeof(bool), typeof(IEnumerable<IntVec3>))]
    private static class Floods
    {
        private static void Prefix(Map ___map, ref Predicate<IntVec3> passCheck)
        {
            if (!ABBandScope.AppliesTo(___map) || !___map.wasSpawnedViaGravShipLanding) return;
            CellRect ground = ABBandScope.Rect;
            Predicate<IntVec3> inner = passCheck;
            passCheck = cell => ground.Contains(cell) && inner(cell);
        }
    }

    // Placement that builds its own rectangle from the map's size: vanilla's outposts, Vanilla
    // Expanded Framework's structure sets and Vanilla Gravship Expanded's wreck landing pads.
    [HarmonyPatch]
    private static class MapRects
    {
        private static IEnumerable<MethodBase> TargetMethods() => new[]
        {
            AccessTools.Method(typeof(GenStep_Outpost), "GetOutpostRect"),
            AccessTools.TypeByName("VEF.Storyteller.StructureSetGenerator")?.GetMethods()
                .FirstOrDefault(m => m.Name == "Generate" && m.GetParameters().Length == 7),
            AccessTools.TypeByName("VanillaGravshipExpanded2.GenStep_GravshipWreck") is { } wreck
                ? AccessTools.Method(wreck, "StampShuttleLandingPad") : null
        }.Where(m => m != null);

        private static CellRect Make(int x, int z, int width, int height, Map map)
        {
            var rect = new CellRect(x, z, width, height);
            return ABRandomFloors.TryGenerationRect(map, out CellRect ground) ? rect.ClipInsideRect(ground) : rect;
        }

        private static void Set(ref CellRect rect, int x, int z, int width, int height, Map map) =>
            rect = Make(x, z, width, height, map);

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var size = AccessTools.PropertyGetter(typeof(Map), nameof(Map.Size));
            var rect = AccessTools.Constructor(typeof(CellRect), new[] { typeof(int), typeof(int), typeof(int), typeof(int) });
            int map = original.GetParameters().FirstIndexOf(p => p.ParameterType == typeof(Map)) + (original.IsStatic ? 0 : 1);
            bool sized = false, found = false;
            foreach (CodeInstruction i in instructions)
            {
                if (i.Calls(size)) sized = true;
                bool built = Equals(i.operand, rect);
                if (sized && built)
                {
                    found = true;
                    yield return CodeInstruction.LoadArgument(map);
                    yield return CodeInstruction.Call(typeof(MapRects), i.opcode == OpCodes.Newobj ? nameof(Make) : nameof(Set));
                }
                else
                {
                    yield return i;
                }
                if (built || i.opcode == OpCodes.Newobj) sized = false;
            }
            if (!found) Log.Error(ABLog.Tag + " V2: no map rectangle in " + original.FullDescription());
        }
    }

    // These counts are per 10,000 cells of map, and everything they place goes on the ground.
    [HarmonyPatch]
    private static class Density
    {
        private static IEnumerable<MethodBase> TargetMethods() => new[]
        {
            AccessTools.Method(typeof(MapGenUtility), nameof(MapGenUtility.SpawnScatter)),
            AccessTools.Method(typeof(MapGenUtility), nameof(MapGenUtility.SpawnExteriorLumps))
        };

        private static int Height(int height, Map map) =>
            ABRandomFloors.TryGenerationRect(map, out CellRect ground) ? ground.Height : height;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            new CodeMatcher(instructions)
                .MatchStartForward(new CodeMatch(i => i.LoadsField(AccessTools.Field(typeof(IntVec3), nameof(IntVec3.z)))))
                .ThrowIfInvalid("Missing map height")
                .Advance(1)
                .Insert(new CodeInstruction(OpCodes.Ldarg_0), CodeInstruction.Call(typeof(Density), nameof(Height)))
                .InstructionEnumeration();
    }

    // Vanilla's search for open rectangles, given only the ground's slice of the elevation grid.
    [HarmonyPatch(typeof(MapGenUtility), nameof(MapGenUtility.GetClearRects))]
    private static class ClearRects
    {
        private static readonly AccessTools.FieldRef<MapGenFloatGrid, NativeArray<float>> Cells =
            AccessTools.FieldRefAccess<MapGenFloatGrid, NativeArray<float>>("grid");

        private static NativeArray<float> slice;

        private static CellIndices Indices(Map map) =>
            ABRandomFloors.TryGenerationRect(map, out CellRect ground) ? new CellIndices(ground.Width, ground.Height) : map.cellIndices;

        private static ref NativeArray<float> Elevation(MapGenFloatGrid grid)
        {
            if (!ABRandomFloors.TryGenerationRect(MapGenerator.mapBeingGenerated, out CellRect ground)) return ref Cells(grid);
            slice = Cells(grid).GetSubArray(ground.minZ * ground.Width, ground.Area);
            return ref slice;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var indices = AccessTools.Field(typeof(Map), nameof(Map.cellIndices));
            var elevation = AccessTools.PropertyGetter(typeof(MapGenFloatGrid), "Grid_Unsafe");
            return new CodeMatcher(instructions)
                .MatchStartForward(new CodeMatch(i => i.LoadsField(indices)))
                .ThrowIfInvalid("Missing clear rectangle size")
                .SetInstruction(CodeInstruction.Call(typeof(ClearRects), nameof(Indices)))
                .MatchStartForward(new CodeMatch(i => i.Calls(elevation)))
                .ThrowIfInvalid("Missing clear rectangle elevation")
                .SetInstruction(CodeInstruction.Call(typeof(ClearRects), nameof(Elevation)))
                .InstructionEnumeration();
        }

        private static void Postfix(ref List<CellRect> __result)
        {
            if (ABRandomFloors.TryGenerationRect(MapGenerator.mapBeingGenerated, out CellRect ground))
                __result = __result.Select(rect => rect.MovedBy(new IntVec2(0, ground.minZ))).ToList();
        }
    }
}
