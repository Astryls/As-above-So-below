using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.Noise;

namespace AsAboveSoBelow
{
    /// <summary>
    /// §99.A - EVERY BAND GETS ITS OWN BIOME'S STONE AND ITS OWN BIOME'S GROUND.
    ///
    /// THE BUG. The carve resolved rock ONCE, from the TILE:
    ///     <c>Find.World.NaturalRockTypesIn(map.Tile)</c>
    /// and handed that single list to every band - the basement carve,
    /// <c>ABSkyBandGen</c> and the mountain-cap renderer all shared it. So a basement band
    /// running its own biome was built out of the SURFACE tile's stone, and any
    /// biome-specific rock belonging to the band's own biome could never appear.
    ///
    /// ⚠ THE MACHINERY WAS ALREADY MOD-AWARE; ONLY ITS SCOPE WAS WRONG. Vanilla's
    /// <c>NaturalRockTypesIn</c> honours <c>biome.forceRockTypes</c> outright, and otherwise
    /// filters candidates through <c>RockAllowedInBiome</c>, which admits a rock declaring
    /// <c>building.biomeSpecific</c> only when the biome's <c>extraRockTypes</c> lists it.
    /// Mod rocks ride in for free on <c>IsNonResourceNaturalRock</c>. Alpha Biomes is the
    /// proof: six of its twelve biomes declare <c>forceRockTypes</c>, and none of it could
    /// reach a band while the tile was the only thing being asked.
    ///
    /// §99.A2 - <c>gravelTerrain</c>. Vanilla writes <c>biomeDef.gravelTerrain ??
    /// TerrainDefOf.Gravel</c> (MapGenUtility:651). We hardcoded <c>TerrainDefOf.Gravel</c>
    /// in four places, so Ocular Forest's <c>GU_AlienSand</c> and Pyroclastic
    /// Conflagration's <c>AB_VolcanicGravel</c> never appeared and a correct rock palette
    /// would still have been standing on wrong ground.
    /// </summary>
    internal static class ABBandRocks
    {
        /// <summary>Per-carve cache. The rock list AND its noise set must be built together -
        /// <c>ABRockGen.PickIndex</c> indexes the noise list by rock index, so a mismatched
        /// pair is an index-out-of-range waiting to happen (rule 16: count the write paths).
        /// </summary>
        private sealed class Palette
        {
            internal List<ThingDef> rocks;

            internal List<Perlin> noises;

            internal TerrainDef gravel;
        }

        private static readonly Dictionary<BiomeDef, Palette> cache
            = new Dictionary<BiomeDef, Palette>();

        /// <summary>Cleared at the start of every carve. The cache is keyed on BiomeDef,
        /// which is a global def - holding it across colonies would hand map B the noise
        /// fields generated for map A (rule 21: the parallel grids do not travel).</summary>
        internal static void Reset()
        {
            cache.Clear();
        }

        /// <summary>The band's rock palette and its matching noise set.</summary>
        internal static void ForBand(Map map, ABBandMap bands, int band,
            out List<ThingDef> rocks, out List<Perlin> noises, out TerrainDef gravel)
        {
            Palette p = PaletteFor(map, BiomeOfBand(map, bands, band));
            rocks = p.rocks;
            noises = p.noises;
            gravel = p.gravel;
        }

        /// <summary>Rock list RockNoises.Init takes instead of the tile's, set only during
        /// InitRockNoises.</summary>
        internal static List<RockNoises.RockNoise> InitPalette { get; private set; }

        /// <summary>Sets vanilla's rock noises to this biome's palette.</summary>
        internal static void InitRockNoises(Map map, BiomeDef biome)
        {
            Palette p = PaletteFor(map, biome);
            var list = new List<RockNoises.RockNoise>();
            for (int i = 0; i < p.rocks.Count; i++)
            {
                list.Add(new RockNoises.RockNoise { rockDef = p.rocks[i], noise = p.noises[i] });
            }
            InitPalette = list;
            try
            {
                RockNoises.Init(map);
            }
            finally
            {
                InitPalette = null;
            }
        }

        /// <summary>The gravel this band's biome wants under its rock (§99.A2).</summary>
        internal static TerrainDef GravelFor(Map map, BiomeDef biome)
        {
            return PaletteFor(map, biome).gravel;
        }

        /// <summary>Gravel for whatever biome owns this cell - the convenience overload for
        /// runtime callers (stair carving) that have a cell but no band in hand.</summary>
        internal static TerrainDef GravelAt(Map map, IntVec3 c)
        {
            BiomeDef biome = null;
            try
            {
                biome = ABBandEnv.BiomeOf(map, c);
            }
            catch
            {
            }
            return biome?.gravelTerrain ?? TerrainDefOf.Gravel;
        }

        internal static BiomeDef BiomeOfBand(Map map, ABBandMap bands, int band)
        {
            try
            {
                if (band < bands.surfaceBand && !ABOrbitRules.InVacuum(map))
                {
                    return ABBandEnv.BasementBiomeOf(map, bands);
                }
                CellRect rect = bands.RectOfBand(band);
                return ABBandEnv.BiomeOf(map, bands, rect.CenterCell) ?? map.Biome;
            }
            catch
            {
                return map.Biome;
            }
        }

        private static Palette PaletteFor(Map map, BiomeDef biome)
        {
            if (biome == null)
            {
                biome = map.Biome;
            }
            if (cache.TryGetValue(biome, out Palette existing))
            {
                return existing;
            }
            List<ThingDef> rocks = ResolveRocks(map, biome);
            if (rocks.Count == 0)
            {
                rocks.Add(ThingDefOf.Sandstone);
            }
            Palette p = new Palette
            {
                rocks = rocks,
                noises = ABRockGen.MakeNoises(rocks.Count),
                gravel = biome.gravelTerrain ?? TerrainDefOf.Gravel
            };
            cache[biome] = p;
            ABLog.Dev("Band rock palette for biome " + (biome.defName ?? "?") + ": "
                + rocks.Count + " rock type(s) [" + RockNames(rocks) + "], gravel "
                + (p.gravel?.defName ?? "none") + ".");
            return p;
        }

        private static string RockNames(List<ThingDef> rocks)
        {
            string s = string.Empty;
            for (int i = 0; i < rocks.Count; i++)
            {
                s += (i > 0 ? ", " : "") + rocks[i].defName;
            }
            return s;
        }

        /// <summary>The floor's rock types: the tile's own, unless the floor's biome forces its own rocks or adds
        /// some.</summary>
        private static List<ThingDef> ResolveRocks(Map map, BiomeDef biome)
        {
            PlanetTile tile = map.Tile;
            BiomeDef tileBiome = null;
            try
            {
                tileBiome = tile.Valid ? tile.Tile.PrimaryBiome : null;
            }
            catch
            {
            }

            // An explicit demand from the band's own biome outranks everything.
            if (biome != null && biome.forceRockTypes != null && biome.forceRockTypes.Count > 0)
            {
                return new List<ThingDef>(biome.forceRockTypes);
            }

            List<ThingDef> tilePalette = new List<ThingDef>(Find.World.NaturalRockTypesIn(tile));
            if (biome == null || biome == tileBiome)
            {
                return tilePalette;
            }

            // An addition, not a replacement. Only rocks that are actually natural rock are
            // admitted - extraRockTypes is authored by hand and a typo should not put a
            // non-mineable def into the carve.
            if (biome.extraRockTypes != null && biome.extraRockTypes.Count > 0)
            {
                for (int i = 0; i < biome.extraRockTypes.Count; i++)
                {
                    ThingDef d = biome.extraRockTypes[i];
                    if (d != null && d.IsNonResourceNaturalRock && !tilePalette.Contains(d))
                    {
                        tilePalette.Add(d);
                    }
                }
            }
            return tilePalette;
        }
    }
}
