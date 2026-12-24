using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Opts a biome into new basement generation. Settings store the BiomeDef name.</summary>
    public sealed class ABBasementBiomeDef : Def
    {
        public BiomeDef biome;
        // The biome's own decoration steps. Each runs once per basement floor.
        public GenStepDef formations;
        public GenStepDef additionalFormations;
    }

    internal static class ABBasementBiomes
    {
        internal const string RandomChoice = "Random";
        internal const string NoneChoice = "None";
        internal const string VanillaChoice = "Vanilla";

        private static IEnumerable<ABBasementBiomeDef> Loaded =>
            DefDatabase<ABBasementBiomeDef>.AllDefsListForReading.Where(def => def.biome != null);

        internal static List<ABBasementBiomeDef> Options() => Loaded
            .OrderBy(def => def.defName, StringComparer.Ordinal).ToList();

        internal static ABBasementBiomeDef ProfileFor(BiomeDef biome) =>
            Loaded.FirstOrDefault(def => def.biome == biome);

        internal static bool AnyLoaded => Loaded.Any();

        internal static BiomeDef Resolve(PlanetTile tile, string choice)
        {
            if (choice == NoneChoice || choice == VanillaChoice)
            {
                return null;
            }

            ABBasementBiomeDef forced = choice == RandomChoice
                ? null
                : Loaded.FirstOrDefault(def => def.biome.defName == choice);
            // An unloaded saved choice uses the same fallback as Random.
            return forced != null ? forced.biome : NaturalBiome(tile);
        }

        private static readonly Func<WorldGenStep_Terrain, Tile, PlanetTile, PlanetLayer, BiomeDef> BiomeFrom =
            AccessTools.MethodDelegate<Func<WorldGenStep_Terrain, Tile, PlanetTile, PlanetLayer, BiomeDef>>(
                AccessTools.Method(typeof(WorldGenStep_Terrain), "BiomeFrom"));

        /// <summary>
        /// The cavern biome under this tile, or null for vanilla caves. Asks world generation
        /// which biome a random impassable tile would get in this tile's climate, so a cavern
        /// is as common here as cavern tiles are among the world's impassable tiles.
        /// </summary>
        private static BiomeDef NaturalBiome(PlanetTile tile)
        {
            if (!AnyLoaded || !tile.Valid || !tile.Layer.IsRootSurface)
            {
                return null;
            }
            Tile here = Find.WorldGrid[tile];
            if (ProfileFor(here.PrimaryBiome) != null)
            {
                return here.PrimaryBiome;
            }

            // Isolate the roll from the generator's other streams and the number of floors.
            int seed = Gen.HashCombineInt(Find.World.info.Seed, tile.GetHashCode());
            using (Rand.Block(Gen.HashCombineInt(seed, 1926073189)))
            {
                if (!tile.Layer.Tiles.Where(t => t.hilliness == Hilliness.Impassable && !t.WaterCovered)
                    .TryRandomElement(out Tile rock))
                {
                    return null;
                }
                var sample = new SurfaceTile(rock.tile)
                {
                    elevation = rock.elevation,
                    hilliness = rock.hilliness,
                    swampiness = rock.swampiness,
                    temperature = here.temperature,
                    rainfall = here.rainfall,
                };
                // The workers read cave depth by tile, so they get the impassable tile's own.
                BiomeDef biome = BiomeFrom(new WorldGenStep_Terrain(), sample, rock.tile, tile.Layer);
                return ProfileFor(biome)?.biome;
            }
        }
    }
}
