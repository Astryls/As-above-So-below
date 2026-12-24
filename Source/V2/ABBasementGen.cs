using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Unity.Collections;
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

                // Vanilla fogs a map in its last step. This one is already fogged, and ruins cannot be built in fog.
                // FogGrid.Unfog would mark every rock as seen by the player, so only the fog itself is lifted.
                SetFog(map, floor, false);
                try
                {
                    Run(map, Step("Underground_ScatterRuinsSimple"), seed);
                }
                finally
                {
                    SetFog(map, floor, true);
                }
            }

            if (bands.basementBiome != null)
            {
                Guarded(() => SeedFauna(map, biome,
                    floor.Cells.Where(c => c.Standable(map) && c.GetEdifice(map) == null).ToList()));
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

        private static readonly AccessTools.FieldRef<FogGrid, NativeBitArray> FogBits =
            AccessTools.FieldRefAccess<FogGrid, NativeBitArray>("fogGrid");

        private static void SetFog(Map map, CellRect floor, bool fogged)
        {
            NativeBitArray fog = FogBits(map.fogGrid);
            foreach (IntVec3 c in floor)
            {
                fog.Set(map.cellIndices.CellToIndex(c), fogged);
            }
        }

        private static GenStepDef Step(string defName) => DefDatabase<GenStepDef>.GetNamed(defName);

        private static void Run(Map map, GenStepDef def, int seed, GenStepParams parms = default) =>
            Seeded(seed, def.genStep.SeedPart, () => def.genStep.Generate(map, parms));

        private static void Seeded(int seed, int part, Action action)
        {
            Rand.PushState(Gen.HashCombineInt(seed, part));
            try
            {
                Guarded(action);
            }
            finally
            {
                Rand.PopState();
            }
        }

        // As in MapGenerator.GenerateContentsIntoMap: a failed step is logged and the next one runs.
        private static void Guarded(Action step)
        {
            try
            {
                step();
            }
            catch (Exception e)
            {
                Log.Error(ABLog.Tag + " Error in basement GenStep: " + e);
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
