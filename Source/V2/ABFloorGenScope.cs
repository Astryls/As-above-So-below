using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Lets map generation steps run on one floor as if it were the whole map: placement
    /// is confined to the floor and MapGenerator's grids and used rectangles are blank ones.
    /// Dispose puts the map's own state back.</summary>
    internal sealed class ABFloorGenScope : IDisposable
    {
        private static readonly string[] GridNames =
        {
            MapGenerator.ElevationName, MapGenerator.FertilityName, MapGenerator.CavesName
        };

        private static readonly AccessTools.FieldRef<Dictionary<string, object>> GeneratorData =
            AccessTools.StaticFieldRefAccess<Dictionary<string, object>>(AccessTools.Field(typeof(MapGenerator), "data"));

        // Only what the steps read from a generator def. Never registered as a def.
        private static readonly MapGeneratorDef UndergroundGenerator = new MapGeneratorDef
        {
            defName = "AB_BasementFloor", isUnderground = true
        };

        private readonly Map map;
        private readonly Dictionary<string, object> savedVars = new Dictionary<string, object>();
        private readonly List<MapGenFloatGrid> grids = new List<MapGenFloatGrid>();
        private readonly bool regionsEnabled;
        private readonly MapGeneratorDef generatorDef;
        private readonly bool isPocketMap;
        private readonly Tile pocketTileInfo;
        private readonly List<RockNoises.RockNoise> rockNoises;
        private readonly WildPlantSpawner wildPlantSpawner;

        internal ABFloorGenScope(Map map, CellRect rect)
        {
            this.map = map;
            regionsEnabled = map.regionAndRoomUpdater.Enabled;
            generatorDef = map.generatorDef;
            isPocketMap = map.info.isPocketMap;
            pocketTileInfo = map.pocketTileInfo;
            rockNoises = RockNoises.rockNoises;
            wildPlantSpawner = map.wildPlantSpawner;

            Dictionary<string, object> data = GeneratorData();
            foreach (string name in GridNames)
            {
                data.TryGetValue(name, out object old);
                savedVars[name] = old;
                var grid = new MapGenFloatGrid(map);
                grids.Add(grid);
                data[name] = grid;
            }
            data.TryGetValue(MapGenerator.UsedRectsName, out object rects);
            savedVars[MapGenerator.UsedRectsName] = rects;
            data[MapGenerator.UsedRectsName] = new List<CellRect>();
            Arm(rect);
        }

        /// <summary>Gives the floor the tile, generator and wild plants of a vanilla underground map
        /// of its own biome: no surface mutators and not covered by water.</summary>
        internal void MakeUnderground(BiomeDef biome)
        {
            map.pocketTileInfo = new Tile
            {
                PrimaryBiome = biome,
                hilliness = map.TileInfo.hilliness,
                tile = map.Tile
            };
            map.info.isPocketMap = true;
            map.generatorDef = UndergroundGenerator;
            // It caches how common each plant is from the map's biome, so this floor needs its own.
            map.wildPlantSpawner = new WildPlantSpawner(map);
            ABBandRocks.InitRockNoises(map, biome);
        }

        /// <summary>Moves the grids and the scope from one rectangle to another of the same size.</summary>
        internal void MoveTo(CellRect rect)
        {
            CellRect from = ABBandScope.Rect;
            if (rect == from)
            {
                return;
            }
            IntVec3 offset = rect.Min - from.Min;
            Dictionary<string, object> data = GeneratorData();
            for (int i = 0; i < GridNames.Length; i++)
            {
                var moved = new MapGenFloatGrid(map);
                MapGenFloatGrid old = grids[i];
                foreach (IntVec3 c in from)
                {
                    moved[c + offset] = old[c];
                }
                grids[i] = moved;
                data[GridNames[i]] = moved;
                old.Dispose();
            }
            ABBandScope.Pop();
            Arm(rect);
        }

        private void Arm(CellRect rect)
        {
            ABBandScope.Push(map, rect, rejectAir: false, guardTerrain: true);
            ABBandScope.FloorIsMap = true;
        }

        public void Dispose()
        {
            ABBandScope.Pop();
            Dictionary<string, object> data = GeneratorData();
            foreach (KeyValuePair<string, object> saved in savedVars)
            {
                if (saved.Value == null)
                {
                    data.Remove(saved.Key);
                }
                else
                {
                    data[saved.Key] = saved.Value;
                }
            }
            foreach (MapGenFloatGrid grid in grids)
            {
                grid.Dispose();
            }
            map.regionAndRoomUpdater.Enabled = regionsEnabled;
            map.generatorDef = generatorDef;
            map.info.isPocketMap = isPocketMap;
            map.pocketTileInfo = pocketTileInfo;
            RockNoises.rockNoises = rockNoises;
            map.wildPlantSpawner = wildPlantSpawner;
        }
    }

    // Steps measure from the centre of the map, which for them is the floor.
    [HarmonyPatch(typeof(Map), nameof(Map.Center), MethodType.Getter)]
    internal static class Patch_Map_ABFloorCenter
    {
        private static bool Prefix(Map __instance, ref IntVec3 __result)
        {
            if (!ABBandScope.FloorIsMap || !ABBandScope.AppliesTo(__instance))
            {
                return true;
            }
            CellRect rect = ABBandScope.Rect;
            __result = new IntVec3(rect.minX + rect.Width / 2, 0, rect.minZ + rect.Height / 2);
            return false;
        }
    }

    // Geological Landforms (priority 400) answers with the ground's biomes on mixed-biome maps. An underground floor has
    // only its own tile's biome, and plants of any other biome count as having no commonality.
    [HarmonyPatch(typeof(Map), nameof(Map.Biomes), MethodType.Getter)]
    [HarmonyPriority(Priority.High)]
    internal static class Patch_Map_ABFloorBiomes
    {
        private static bool Prefix(Map __instance, ref IEnumerable<BiomeDef> __result)
        {
            if (!ABBandScope.FloorIsMap || !ABBandScope.AppliesTo(__instance) || __instance.pocketTileInfo == null)
            {
                return true;
            }
            __result = __instance.pocketTileInfo.Biomes;
            return false;
        }
    }

    // Replaces only the rock list, so patches that adjust the noises afterwards still run.
    [HarmonyPatch(typeof(RockNoises), nameof(RockNoises.Init))]
    internal static class Patch_RockNoises_ABFloorPalette
    {
        private static bool Prefix()
        {
            if (ABBandRocks.InitPalette == null)
            {
                return true;
            }
            RockNoises.rockNoises = ABBandRocks.InitPalette;
            return false;
        }
    }
}
