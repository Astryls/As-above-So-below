using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using Verse;

// Issue #384, phase 2: how often the default basement choice gives a cavern biome. Standalone rwtf adapter (Harmony + this
// mod). Host config: fixtureMode "scenario", fixtureContract mirroring BasementOddsFixture.Contract.
//
//   aasb.basement-odds  Generates whole worlds and asks for the basement biome of many tiles; no colony map is made.
//                       The chance must match the world's own share of cavern tiles among impassable land, and each
//                       cavern the climate of its tile. Without the Biomes! mods every tile must give vanilla caves.
//
// Parameters: worlds (list of seed:cave slider percent, default "oddsA:100"), coverage (default 0.3), samples (tiles
// asked per world, default 10000).
public class BasementOddsFixture : FixtureProvider
{
    public override FixtureContract Contract => new FixtureContract
    {
        Id = "aasb-basement-odds", Version = "1", Intent = "Ask for the basement biome of many tiles of generated worlds",
        HorizonTicks = 30000, Capabilities = new[] { "generated-map" }, Interventions = new[] { "placeholder-map" },
        Invariants = new Dictionary<string, double> { { "maps", 1 } },
    };

    public override void Setup(Context c)
    {
        ABMod.Settings.upperLevels = ABMod.Settings.lowerLevels = 0;
        new MapRecipe { Size = 75, Seed = 65000, Biome = "Desert", Weather = "Clear", Temperature = 21 }.Generate(c);
    }

    public override void Validate(Context c, string stage) =>
        c.Event("fixture-validation", new { stage, supported = true, passed = true, invariants = Contract.Invariants });
}

// The framework's own start map must hold no pawns, and the cavern mods put animals on every map.
[StaticConstructorOnStartup]
public static class NoAnimalsOnOddsStartMap
{
    static NoAnimalsOnOddsStartMap() => new Harmony("aasb.test.odds-start-map").Patch(AccessTools.Method(typeof(GenSpawn), "Spawn",
        new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4), typeof(WipeMode), typeof(bool), typeof(bool) }),
        new HarmonyMethod(typeof(NoAnimalsOnOddsStartMap), nameof(Prefix)));

    private static bool Prefix(Thing newThing, Map map, ref Thing __result)
    {
        if (!(newThing is Pawn) || map?.generatorDef?.defName != "RwtfFiniteMapV2")
            return true;
        __result = newThing;
        return false;
    }
}

public sealed class BasementOdds : Rwtf.Scenario
{
    public override string Id => "aasb.basement-odds";
    public override string Intent => "The default basement is a cavern biome as often as the world's impassable tiles are";
    public override string ProgressionMode => "native-frames-v1";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override FixtureProvider Fixture => new BasementOddsFixture();
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };

    private static readonly MethodInfo ResolveMethod =
        AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABBasementBiomes"), "Resolve");
    private IEnumerator<string> worlds;
    private int done, wanted;

    private static BiomeDef Resolve(PlanetTile tile, string choice) =>
        (BiomeDef)ResolveMethod.Invoke(null, new object[] { tile, choice });

    public override void Setup(Context c)
    {
        Find.TickManager.Pause();
        var list = c.Parameter("worlds", "oddsA:100").Split(',').ToList();
        wanted = list.Count;
        worlds = list.GetEnumerator();
    }

    public override bool AdvanceNative(Context c)
    {
        if (!worlds.MoveNext())
            return true;
        var parts = worlds.Current.Split(':');
        World old = Current.Game.World;
        GameInitData oldInit = Current.Game.InitData;
        // World generation writes to the running game's world if there is one, and hands the new-game data its faction.
        Current.Game.World = null;
        Current.Game.InitData = new GameInitData();
        try
        {
            var slider = AccessTools.TypeByName("GeologicalLandforms.Patches.Patch_RimWorld_WorldGenStep_Terrain");
            float caves = float.Parse(parts[1]) / 100f;
            // Geological Landforms' own formula for its world creation slider.
            if (slider != null)
                AccessTools.Field(slider, "CaveSystemNoiseThreshold").SetValue(null, caves <= 0f ? 1f : 0.4f - caves * 0.7f);
            Current.Game.World = WorldGenerator.GenerateWorld(float.Parse(c.Parameter("coverage", "0.3")), parts[0], OverallRainfall.Normal,
                OverallTemperature.Normal, OverallPopulation.Normal, LandmarkDensity.Normal, new List<FactionDef>());
            Check(c, parts[0] + " at " + parts[1] + "%", caves);
            done++;
        }
        finally
        {
            Current.Game.World = old;
            Current.Game.InitData = oldInit;
        }
        return false;
    }

    public override void Assert(Context c) => c.Check("every world was checked", done == wanted, new { done, wanted });

    // Biomes! Caverns' own temperature and rainfall limits, highest score first.
    private static string Climate(Tile t) =>
        t.temperature >= 0f && t.rainfall <= 750f ? "BMT_EarthenDepths"
        : t.temperature >= -15f && t.temperature <= 5f ? "BMT_CrystalCaverns"
        : t.temperature >= 5f ? "BMT_FungalForest" : "too cold";

    private static void Check(Context c, string world, float caves)
    {
        var caverns = DefDatabase<ABBasementBiomeDef>.AllDefs.Select(d => d.biome).Where(b => b != null).ToList();
        var surface = Find.WorldGrid.Surface;
        var land = surface.Tiles.Where(t => !t.WaterCovered).ToList();
        var rock = land.Where(t => t.hilliness == Hilliness.Impassable).ToList();
        var native = rock.Where(t => caverns.Contains(t.PrimaryBiome)).ToList();
        int samples = int.Parse(c.Parameter("samples", "10000"));
        var colony = land.Where(t => t.hilliness != Hilliness.Impassable).ToList();
        var asked = colony.Where((t, i) => i % Math.Max(1, colony.Count / samples) == 0).ToList();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var got = asked.Select(t => Resolve(t.tile, "Random")).ToList();
        double ms = watch.Elapsed.TotalMilliseconds / asked.Count;
        var byClimate = new SortedDictionary<string, object>();
        foreach (var g in asked.Select((t, i) => (climate: Climate(t), biome: got[i])).GroupBy(x => x.climate))
            byClimate[g.Key] = new { tiles = g.Count(), caverns = g.Count(x => x.biome != null),
                wrong = g.Count(x => x.biome != null && x.biome.defName != g.Key) };
        float real = (float)native.Count / rock.Count, chance = (float)got.Count(b => b != null) / asked.Count;
        c.Event("basement-odds", new
        {
            world, land = land.Count, impassable = rock.Count, native = native.Count, real, asked = asked.Count, chance, msPerTile = ms, byClimate,
            nativeByBiome = native.GroupBy(t => t.PrimaryBiome.defName).ToDictionary(g => g.Key, g => g.Count()),
        });

        c.Check(world + ": the same tile always gives the same basement", asked.Take(500).Select(t => Resolve(t.tile, "Random"))
            .SequenceEqual(got.Take(500)));
        c.Check(world + ": an unloaded saved choice acts as the default", asked.Take(500).Select(t => Resolve(t.tile, "NotLoaded"))
            .SequenceEqual(got.Take(500)));
        c.Check(world + ": forced choices are kept", asked.Take(500).All(t => Resolve(t.tile, "Vanilla") == null && Resolve(t.tile, "None") == null
            && caverns.All(b => Resolve(t.tile, b.defName) == b)));
        int state = Rand.Int;
        int next, after;
        using (Rand.Block(state))
            next = Rand.Int;
        using (Rand.Block(state))
        {
            Resolve(asked[0].tile, "Random");
            after = Rand.Int;
        }
        c.Check(world + ": the roll leaves the random stream alone", after == next);
        var orbit = Find.WorldGrid.PlanetLayers.Values.Where(l => !l.IsRootSurface).SelectMany(l => l.Tiles.Take(500)).ToList();
        c.Check(world + ": tiles off the surface give vanilla caves", orbit.All(t => Resolve(t.tile, "Random") == null), orbit.Count);

        if (caverns.Count == 0 || caves <= 0f)
        {
            c.Check(world + ": only vanilla caves", native.Count == 0 && got.All(b => b == null));
            return;
        }
        c.Check(world + ": the world has caverns to compare with", native.Count > 20, native.Count);
        c.Check(world + ": a map on a cavern tile has that cavern below", native.All(t => Resolve(t.tile, "Random") == t.PrimaryBiome));
        var warm = asked.Select((t, i) => (tile: t, biome: got[i])).Where(x => Climate(x.tile) != "too cold").ToList();
        c.Check(world + ": every cavern suits its tile's climate", asked.Select((t, i) => got[i] == null || got[i].defName == Climate(t)).All(x => x));
        // Cavern tiles' stored temperature is the cavern's, so a cold world's rock counts only what is still cold.
        float expected = (float)native.Count / rock.Count(t => caverns.Contains(t.PrimaryBiome) || Climate(t) != "too cold");
        float measured = (float)warm.Count(x => x.biome != null) / warm.Count;
        // Both counts are samples of the same chance.
        float slack = 4f * (float)Math.Sqrt(expected * (1f - expected) * (1f / warm.Count + 1f / rock.Count));
        c.Check(world + ": caverns are as common as in the world's own rock", Math.Abs(measured - expected) < slack,
            new { measured, expected, slack });
    }
}
