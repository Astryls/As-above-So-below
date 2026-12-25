using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Unity.Collections;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>Vanilla steps for the ground only: caves, roads, cave hives, large ruins and archean trees run
    /// with the ground floor as the whole map.</summary>
    [HarmonyPatch]
    internal static class ABGroundSteps
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GenStep_Roads), nameof(GenStep_Roads.Generate));
            yield return AccessTools.Method(typeof(GenStep_CaveHives), nameof(GenStep_CaveHives.Generate));
            yield return AccessTools.Method(typeof(GenStep_BaseRuins), nameof(GenStep_BaseRuins.Generate));
            yield return AccessTools.Method(typeof(TileMutatorWorker_ArcheanTrees),
                nameof(TileMutatorWorker_ArcheanTrees.GenerateCriticalStructures));
            yield return AccessTools.Method(typeof(TileMutatorWorker_AncientRuins),
                nameof(TileMutatorWorker_AncientRuins.GenerateNonCriticalStructures));
            yield return AccessTools.Method(typeof(TileMutatorWorker_AncientRuins_Frozen),
                nameof(TileMutatorWorker_AncientRuins_Frozen.GenerateNonCriticalStructures));
            yield return AccessTools.Method(typeof(TileMutatorWorker_Caves), "GenerateCaves");
            yield return AccessTools.Method(typeof(TileMutatorWorker_Cavern),
                nameof(TileMutatorWorker_Cavern.GeneratePostElevationFertility));
        }

        private static void Prefix(Map map, out bool __state)
        {
            __state = false;
            if (!ABBandScope.Active && ABRandomFloors.TryGenerationRect(map, out CellRect ground))
            {
                __state = true;
                // Terrain past the floor's edge is not guarded: vanilla repeats some writes until they hold.
                // Those rows are rebuilt later.
                ABBandScope.Push(map, ground, false);
                ABBandScope.FloorIsMap = true;
            }
        }

        private static void Finalizer(bool __state)
        {
            if (__state)
            {
                ABBandScope.Pop();
            }
        }

        internal static bool OnFloor(Map map) => ABBandScope.FloorIsMap && ABBandScope.AppliesTo(map);

        /// <summary>The size vanilla's map would have: one floor's.</summary>
        internal static IntVec3 FloorSize(Map map)
        {
            if (!ABRandomFloors.TryGenerationRect(map, out CellRect floor))
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return map.Size;
                }
                floor = bands.RectOfBand(bands.surfaceBand);
            }
            return new IntVec3(floor.Width, map.Size.y, floor.Height);
        }
    }

    // Vanilla smooths each body of rock before digging it, which can grow it a few cells past the floor's edge.
    [HarmonyPatch(typeof(MapGenCavesUtility), "Trim")]
    internal static class Patch_CaveRock_ABFloorEdge
    {
        private static void Postfix(List<IntVec3> group, Map map)
        {
            if (ABGroundSteps.OnFloor(map))
            {
                CellRect floor = ABBandScope.Rect;
                group.RemoveAll(c => !floor.Contains(c));
            }
        }
    }

    // Vanilla counts these by the map's size. The anima tree incident asks for the same count in play.
    [HarmonyPatch]
    internal static class Patch_MapSizeCounts_ABOneFloor
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GenStep_AnimaTrees), nameof(GenStep_AnimaTrees.DesiredTreeCountForMap));
            yield return AccessTools.Method(typeof(MapGenUtility), nameof(MapGenUtility.SpawnScatter));
            yield return AccessTools.Method(typeof(MapGenUtility), nameof(MapGenUtility.SpawnExteriorLumps));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => instructions
            .MethodReplacer(AccessTools.PropertyGetter(typeof(Map), nameof(Map.Size)),
                AccessTools.Method(typeof(ABGroundSteps), nameof(ABGroundSteps.FloorSize)))
            .MethodReplacer(AccessTools.PropertyGetter(typeof(Map), nameof(Map.Area)),
                AccessTools.Method(typeof(Patch_MapSizeCounts_ABOneFloor), nameof(FloorArea)));

        private static int FloorArea(Map map)
        {
            IntVec3 size = ABGroundSteps.FloorSize(map);
            return size.x * size.z;
        }
    }

    [HarmonyPatch(typeof(GenStep_BaseRuins), "GetBounds")]
    internal static class Patch_BaseRuins_ABFloorBounds
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            instructions.MethodReplacer(
                AccessTools.Method(typeof(GenGrid), nameof(GenGrid.BoundsRect), new[] { typeof(Map), typeof(int) }),
                AccessTools.Method(typeof(Patch_BaseRuins_ABFloorBounds), nameof(FloorBounds)));

        private static CellRect FloorBounds(Map map, int contractedBy) =>
            ABGroundSteps.OnFloor(map) ? ABBandScope.Rect.ContractedBy(contractedBy) : map.BoundsRect(contractedBy);
    }

    // Vanilla and mods look for open ground for a structure here, and vanilla compares the result with the map's bounds.
    [HarmonyPatch(typeof(MapGenUtility), nameof(MapGenUtility.GetClearRects))]
    internal static class Patch_ClearRects_ABGroundOnly
    {
        // Raises everything outside the ground, and the usual margin inside it, above any height a caller accepts.
        private static void Prefix(int mapBorderPadding, out float[] __state)
        {
            __state = null;
            Map map = MapGenerator.mapBeingGenerated;
            if (map == null || !ABRandomFloors.TryGenerationRect(map, out CellRect ground))
            {
                return;
            }
            MapGenFloatGrid elevation = MapGenerator.Elevation;
            CellIndices indices = map.cellIndices;
            // Vanilla's margin is one cell narrower at the far edges.
            CellRect open = CellRect.FromLimits(ground.minX, ground.minZ + mapBorderPadding, ground.maxX, ground.maxZ + 1 - mapBorderPadding)
                .ClipInsideRect(ground);
            __state = new float[indices.NumGridCells];
            for (int i = 0; i < __state.Length; i++)
            {
                IntVec3 c = indices.IndexToCell(i);
                __state[i] = elevation[c];
                if (!open.Contains(c))
                {
                    elevation[c] = float.PositiveInfinity;
                }
            }
        }

        private static void Finalizer(float[] __state)
        {
            for (int i = 0; i < __state?.Length; i++)
            {
                MapGenerator.Elevation[MapGenerator.mapBeingGenerated.cellIndices.IndexToCell(i)] = __state[i];
            }
        }
    }

    [HarmonyPatch]
    internal static class Patch_StructureRect_ABGroundBounds
    {
        private static MethodBase TargetMethod() => typeof(MapGenUtility).GetNestedTypes(AccessTools.all)
            .Append(typeof(MapGenUtility)).SelectMany(AccessTools.GetDeclaredMethods)
            .First(m => m.Name.Contains("<" + nameof(MapGenUtility.TryGetStructureRect) + ">") && m.Name.Contains("Validator"));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            instructions.MethodReplacer(
                AccessTools.Method(typeof(GenGrid), nameof(GenGrid.BoundsRect), new[] { typeof(Map), typeof(int) }),
                AccessTools.Method(typeof(Patch_StructureRect_ABGroundBounds), nameof(GroundBounds)));

        private static CellRect GroundBounds(Map map, int contractedBy) =>
            ABRandomFloors.TryGenerationRect(map, out CellRect ground) ? ground.ContractedBy(contractedBy) : map.BoundsRect(contractedBy);
    }

    // Roads look for their paths with this grid, where 10000 blocks a cell.
    [HarmonyPatch(typeof(UsedRectPathGridCustomizer), MethodType.Constructor, typeof(Map))]
    internal static class Patch_RoadGrid_ABFloorOnly
    {
        private static void Postfix(Map map, NativeArray<ushort> ___grid)
        {
            if (!ABGroundSteps.OnFloor(map))
            {
                return;
            }
            CellRect floor = ABBandScope.Rect;
            for (int i = 0; i < ___grid.Length; i++)
            {
                if (!floor.Contains(map.cellIndices.IndexToCell(i)))
                {
                    ___grid[i] = 10000;
                }
            }
        }
    }

    // Vanilla straightens a road's last stretch if it ends within 5 cells of the map's edge.
    [HarmonyPatch(typeof(GenStep_Roads), "RefineEndcap")]
    internal static class Patch_RoadEnd_ABFloorEdge
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo size = AccessTools.PropertyGetter(typeof(Map), nameof(Map.Size));
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(size))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Call,
                        AccessTools.Method(typeof(Patch_RoadEnd_ABFloorEdge), nameof(SizeForEnd)));
                }
                else
                {
                    yield return instruction;
                }
            }
        }

        // Vanilla compares the road's end with 0 and with the size. The floor does not start at 0, so an
        // end near its bottom edge is made to match the size instead.
        private static IntVec3 SizeForEnd(Map map, List<IntVec3> road)
        {
            IntVec3 size = map.Size;
            if (ABGroundSteps.OnFloor(map))
            {
                CellRect floor = ABBandScope.Rect;
                int end = road[road.Count - 1].z;
                size.z = end - floor.minZ <= 5 ? end : floor.maxZ + 1;
            }
            return size;
        }
    }

    // Vanilla draws a road a few cells past its path, up to the map's edge. Bridges past the floor's edge would
    // outlast the rebuilding of those rows, which replaces the terrain under them.
    [HarmonyPatch(typeof(GenStep_Roads), "ApplyDistanceField")]
    internal static class Patch_RoadDrawing_ABFloorOnly
    {
        private static void Prefix(GenStep_Roads.DistanceElement[,] distance, Map map)
        {
            if (!ABGroundSteps.OnFloor(map))
            {
                return;
            }
            CellRect floor = ABBandScope.Rect;
            for (int x = 0; x < distance.GetLength(0); x++)
            {
                for (int z = 0; z < distance.GetLength(1); z++)
                {
                    ref GenStep_Roads.DistanceElement cell = ref distance[x, z];
                    if (!cell.touched)
                    {
                        continue;
                    }
                    cell.origin = cell.origin.ClampInsideRect(floor);
                    if (!floor.Contains(new IntVec3(x, 0, z)))
                    {
                        cell.touched = false;
                        cell.fromRoad = float.MaxValue;
                    }
                }
            }
        }
    }

    // A step that treats a floor as its map finds the map's edge at the floor's edge.
    [HarmonyPatch(typeof(CellFinder), nameof(CellFinder.TryFindRandomEdgeCellWith),
        new[] { typeof(Predicate<IntVec3>), typeof(Map), typeof(float), typeof(IntVec3) },
        new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out })]
    [HarmonyPriority(Priority.High)]
    internal static class Patch_EdgeCell_ABFloorIsMap
    {
        private static bool Prefix(Predicate<IntVec3> validator, Map map, ref IntVec3 result, ref bool __result)
        {
            if (!ABGroundSteps.OnFloor(map))
            {
                return true;
            }
            // Vanilla's search: 100 random picks, then every edge cell. No roads have reached the edge yet.
            for (int i = 0; i < 100; i++)
            {
                result = ABFloorEdgeCells.RandomEdgeCellOf(ABBandScope.Rect);
                if (validator(result))
                {
                    __result = true;
                    return false;
                }
            }
            result = ABBandScope.Rect.EdgeCells.InRandomOrder().FirstOrFallback(c => validator(c), IntVec3.Invalid);
            __result = result.IsValid;
            return false;
        }
    }
}
