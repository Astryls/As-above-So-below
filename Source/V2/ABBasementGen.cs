using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Makes a basement floor with the steps vanilla uses for its underground maps
    /// (see InsectLair), confined to that floor and using that floor's biome.</summary>
    internal static class ABBasementGen
    {
        /// <param name="caves">False for the solid rock choice: same steps without the cave worker.</param>
        internal static void Generate(Map map, ABBandMap bands, int band, bool caves)
        {
            CellRect floor = bands.RectOfBand(band);
            BiomeDef biome = ABBandEnv.BasementBiomeOf(map, bands);
            ABBasementBiomeDef profile = bands.basementBiome == null ? null : ABBasementBiomes.ProfileFor(biome);
            int seed = Gen.HashCombineInt(Gen.HashCombineInt(Find.World.info.Seed, map.Tile.GetHashCode()), band);

            foreach (IntVec3 c in floor)
            {
                ABBandedGeneration.ClearCellHard(map, c);
                // MapGenerator.GenerateMap roofs underground maps before the first step.
                map.roofGrid.SetRoof(c, RoofDefOf.RoofRockThick);
            }

            // The shape steps only write grids. They run at the map's origin because a mod may
            // scale the centre's coordinates (Biomes! Core does), then the grids move to the floor.
            var origin = new CellRect(0, 0, floor.Width, floor.Height);
            using (var scope = new ABFloorGenScope(map, origin))
            {
                scope.MakeUnderground(biome);
                Run(map, Step("ElevationFertility"), seed);

                TileMutatorWorker worker = null;
                if (caves && IsSolid(map, origin))
                {
                    worker = DefDatabase<TileMutatorDef>.GetNamed("UndergroundCave").Worker;
                    Seeded(seed, 1239847543, () =>
                    {
                        worker.Init(map);
                        worker.GeneratePostElevationFertility(map);
                    });
                }
                scope.MoveTo(floor);

                Run(map, Step("Underground_RocksFromGrid"), seed);
                Run(map, Step("Terrain"), seed);
                if (worker != null)
                {
                    Seeded(seed, 562343345, () => worker.GeneratePostTerrain(map));
                }
                foreach (GenStepWithParams step in ABBandDressing.CapturedSteps)
                {
                    if (IsFormation(profile, step.def))
                    {
                        Run(map, step.def, seed, step.parms);
                    }
                }
            }

            if (bands.basementBiome != null)
            {
                List<IntVec3> open = floor.Cells.Where(c => c.Standable(map) && c.GetEdifice(map) == null).ToList();
                SeedFlora(map, biome, open);
                SeedFauna(map, biome, open);
            }
        }

        internal static bool IsFormation(ABBasementBiomeDef profile, GenStepDef def) =>
            profile != null && def != null && (def == profile.formations || def == profile.additionalFormations);

        /// <summary>True when no mod shaped this floor's elevation: it is all still rock.</summary>
        private static bool IsSolid(Map map, CellRect rect)
        {
            MapGenFloatGrid elevation = MapGenerator.Elevation;
            foreach (IntVec3 c in rect)
            {
                if (!TileMutatorWorker_Caves.IsRock(c, elevation, map))
                {
                    return false;
                }
            }
            return true;
        }

        private static GenStepDef Step(string defName) => DefDatabase<GenStepDef>.GetNamed(defName);

        private static void Run(Map map, GenStepDef def, int seed, GenStepParams parms = default) =>
            Seeded(seed, def.genStep.SeedPart, () => def.genStep.Generate(map, parms));

        private static void Seeded(int seed, int part, System.Action action)
        {
            Rand.PushState(Gen.HashCombineInt(seed, part));
            try
            {
                action();
            }
            finally
            {
                Rand.PopState();
            }
        }

        // Starting plants from the biome's own list. The dressing pass then runs vanilla's plant step.
        private static void SeedFlora(Map map, BiomeDef biome, List<IntVec3> open)
        {
            ABFloraPicker picker = ABFloraPicker.For(map, biome);
            if (picker == null || picker.PoolCount == 0)
            {
                return;
            }
            float chanceBase = 0.08f * Mathf.Max(0.5f, biome.plantDensity);
            foreach (IntVec3 c in open)
            {
                TerrainDef terrain = c.GetTerrain(map);
                float weight = picker.FertilityWeightOn(terrain);
                if (weight <= 0f || c.GetPlant(map) != null || !Rand.Chance(chanceBase * weight))
                {
                    continue;
                }
                ThingDef def = picker.Pick(c, terrain, null);
                if (def != null && GenSpawn.Spawn(def, c, map, WipeMode.Vanish) is Plant plant)
                {
                    plant.Growth = Rand.Range(0.2f, 0.95f);
                }
            }
        }

        // Vanilla's animal spawner needs map-edge entry cells, which a sealed floor has none of.
        private static void SeedFauna(Map map, BiomeDef biome, List<IntVec3> open)
        {
            List<PawnKindDef> animals = biome.AllWildAnimals?.ToList();
            if (animals.NullOrEmpty() || open.Count == 0)
            {
                return;
            }
            int count = Mathf.Clamp(Mathf.RoundToInt(open.Count / 10000f
                * Mathf.Max(1f, biome.animalDensity) * 1.5f), 2, 10);
            for (int i = 0; i < count; i++)
            {
                IntVec3 c = open.RandomElement();
                PawnKindDef kind = animals.RandomElementByWeight(k => biome.CommonalityOfAnimal(k));
                if (kind != null && c.Standable(map))
                {
                    GenSpawn.Spawn(PawnGenerator.GeneratePawn(kind), c, map, WipeMode.Vanish);
                }
            }
        }
    }
}
