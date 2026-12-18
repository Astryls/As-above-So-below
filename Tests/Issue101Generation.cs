using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using UnityEngine;
using Verse;
using Verse.AI.Group;

// Issue #101: natural generation on the extra floors. Standalone rwtf adapter (Harmony + this mod).
// Host config: fixtureMode "scenario", initialWorldRecipe "finite-no-pawn-v2" (world seed rwtf-finite-no-pawn-v2, Core
// only), fixtureContract mirroring Issue101Fixture.Contract.
//
//   aasb.shared-geysers  Generates one real stacked colony on an unmodified world tile and checks that the colony rolls
//                        one steam geyser count: the ground keeps half (rounded up), the extra floors share the rest,
//                        nothing is placed past the count, spacing and floor footprints hold, basement roofs stay
//                        supported, and positions survive a save and reload. Also checks the count is unchanged on an
//                        ordinary map and the split arithmetic.
//
//   aasb.native-basements Stock carved basements use vanilla's closed underground tunnel digger: one connected,
//                        supported, thick-roofed network inside an eight-cell rock margin, with vanilla cave gravel
//                        and water, and the inherited underground plant density. "fallback" = "1" makes the native
//                        dig report failure so the worm carver runs instead; basement "None" keeps solid rock.
//
// Parameters: biome, hilliness, tile (world tile index in the pinned world), seed (map seed string), width (default 126),
// upper and lower (floor counts, default 1 each).
// Pinned cases used for #101: TemperateForest Mountainous tile 13 seed 71001 width 126; TemperateForest Flat tile 4
// seed 71004 width 200; BorealForest LargeHills tile 12 seed 71003 width 180; TemperateForest Flat tile 4 seed 71006
// width 250; TemperateForest Mountainous tile 13 seed 71001 width 126 lower 3 upper 2.
public class Issue101Fixture : FixtureProvider
{
    public override FixtureContract Contract => new FixtureContract
    {
        Id = "aasb-issue101-generation",
        Version = "1",
        Intent = "Generate a natural stacked colony on an unmodified world tile in the pinned world",
        HorizonTicks = 30000,
        Capabilities = new[] { "generated-map", "environment", "save-reload" },
        Interventions = new[]
        {
            "placeholder-map-removed", "real-banded-generation", "natural-world-tile-unmodified", "map-seed-string",
            "start-time-noon", "storyteller-disabled", "random-diseases-disabled", "random-mental-states-disabled",
            "clear-weather", "ambient-wildlife-disabled", "setup-pawn-world-retirement",
        },
        Invariants = new Dictionary<string, double> { { "minimumBands", 2 } },
    };

    // Test-only control: "extra" refuses geyser cells off the ground, "below" refuses them on basements. It forces
    // the carry to another floor and the retry on the ground, which natural seeds rarely reach.
    internal static string block = "";

    private static bool BlockGeyserCell(GenStep_ScatterThings __instance, IntVec3 loc, Map map, ref bool __result)
    {
        if (!(__instance is GenStep_ScatterGeysers))
            return true;
        var bands = ABBands.CompOf(map);
        if (bands == null || !bands.Banded)
            return true;
        int band = bands.BandOf(loc);
        if ((block == "extra" && band != bands.surfaceBand) || (block == "below" && band < bands.surfaceBand))
        {
            __result = false;
            return false;
        }
        return true;
    }

    internal static readonly List<int> nativeDigs = new List<int>();
    internal static bool forceFallback;

    private static bool BeforeDig(ref bool __result)
    {
        if (!forceFallback)
            return true;
        nativeDigs.Add(-1);
        __result = false;
        return false;
    }

    private static void AfterDig(bool __result, List<IntVec3> cells)
    {
        if (!forceFallback)
            nativeDigs.Add(__result ? cells.Count : 0);
    }

    internal static int Width(Context c) => int.Parse(c.Parameter("width", "126"));
    internal static int Upper(Context c) => int.Parse(c.Parameter("upper", "1"));
    internal static int Lower(Context c) => int.Parse(c.Parameter("lower", "1"));

    public override void Setup(Context c)
    {
        var settings = ABMod.Settings;
        var old = (settings.upperLevels, settings.lowerLevels);
        settings.upperLevels = settings.lowerLevels = 0;
        try
        {
            new MapRecipe { Size = 75, Seed = 65000, Biome = "Desert", Weather = "Clear", Temperature = 21 }.Generate(c);
        }
        finally
        {
            (settings.upperLevels, settings.lowerLevels) = old;
        }
        Map placeholder = c.Map;
        settings.upperLevels = Upper(c);
        settings.lowerLevels = Lower(c);
        settings.basementBiomeChoice = c.Parameter("basement", "Random");

        var biome = c.Def<BiomeDef>(c.Parameter("biome", "TemperateForest"));
        var wanted = (Hilliness)Enum.Parse(typeof(Hilliness), c.Parameter("hilliness", "Mountainous"));
        int tile = int.Parse(c.Parameter("tile", "13"));
        string pinned = c.Parameter("worldSeed", "rwtf-finite-no-pawn-v2");
        if (Find.World.info.seedString != pinned)
            throw new Unsupported("World seed " + Find.World.info.seedString + " is not the pinned " + pinned);
        var st = Find.WorldGrid[tile];
        if (st.PrimaryBiome != biome || st.hilliness != wanted || Find.WorldObjects.AnyWorldObjectAt(tile))
            throw new Unsupported("Tile " + tile + " is " + st.hilliness + " " + st.PrimaryBiome?.defName + ", not "
                + wanted + " " + biome.defName);
        c.Event("world-tile", new
        {
            worldSeed = Find.World.info.seedString, tile, biome = st.PrimaryBiome.defName,
            hilliness = st.hilliness.ToString(),
            mutators = st.Mutators?.Select(m => m.defName).ToArray() ?? new string[0],
            activeMods = LoadedModManager.RunningModsListForReading.Select(m => m.PackageId).ToArray(),
            settings = new
            {
                settings.upperLevels, settings.lowerLevels, settings.bandFeatures, settings.basementBiomeChoice,
                settings.cavernOpenness, settings.cavernChamberFreq,
            },
        });
        c.ReleaseEnvironment();
        var parent = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
        parent.Tile = tile;
        parent.SetFaction(Faction.OfPlayer);
        Find.WorldObjects.Add(parent);
        Find.TickManager.gameStartAbsTick = 10 * GenDate.TicksPerDay + 12 * GenDate.TicksPerHour - Find.TickManager.TicksGame;
        string prior = Find.World.info.seedString;
        string seed = c.Parameter("seed", "71001");
        Find.World.info.seedString = seed;
        c.Event("basement-setting", new { settings.basementBiomeChoice });
        Map map;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        block = c.Parameter("block", "");
        var probe = new Harmony("aasb.test.issue101");
        try
        {
            nativeDigs.Clear();
            forceFallback = c.Parameter("fallback", "0") == "1";
            var dig = AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABCavernGen"), "TryNativeTunnels");
            if (dig != null)
                probe.Patch(dig, prefix: new HarmonyMethod(typeof(Issue101Fixture), nameof(BeforeDig)),
                    postfix: new HarmonyMethod(typeof(Issue101Fixture), nameof(AfterDig)));
            if (block != "")
                probe.Patch(AccessTools.Method(typeof(GenStep_ScatterThings), "CanScatterAt"),
                    prefix: new HarmonyMethod(typeof(Issue101Fixture), nameof(BlockGeyserCell)));
            map = MapGenerator.GenerateMap(new IntVec3(Width(c), 1, Width(c)), parent, parent.MapGeneratorDef);
        }
        finally
        {
            probe.UnpatchAll(probe.Id);
            Find.World.info.seedString = prior;
        }
        c.Event("map-generated", new
        {
            worldSeed = prior, tile, seed, size = new[] { map.Size.x, map.Size.z },
            generationMs = watch.Elapsed.TotalMilliseconds,
        });
        Current.Game.CurrentMap = map;
        c.Event("native-digs", nativeDigs.ToArray());
        Issue101.RecordGeneration(c, map);
        c.Rebind(false);
        foreach (var pawn in placeholder.mapPawns.AllPawnsSpawned.ToList())
        {
            pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
            pawn.ownership?.UnclaimAll();
            pawn.jobs?.StopAll();
            pawn.DeSpawn();
            Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
        }
        Current.Game.DeinitAndRemoveMap(placeholder, false);
        c.ConfigureEnvironment(new EnvironmentPolicy
        {
            Weather = "Clear", Storyteller = false, RandomDiseases = false, RandomMentalStates = false,
            SuppressWildlife = true,
        });
    }

    public override void Validate(Context c, string stage)
    {
        var bands = ABBands.CompOf(c.Map);
        bool pass = c.Map.Size.x == Width(c) && bands != null && bands.Banded
            && bands.bandCount == 1 + Upper(c) + Lower(c) && bands.surfaceBand == Lower(c);
        c.Check("stacked colony fixture " + stage, pass);
        c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
    }
}

public static class Issue101
{
    internal static readonly Dictionary<string, object> generation = new Dictionary<string, object>();

    internal static List<Dictionary<string, object>> GeyserReports()
    {
        var type = AccessTools.TypeByName("AsAboveSoBelow.ABSharedGeysers");
        var list = (IList)AccessTools.Field(type, "lastReports").GetValue(null);
        var result = new List<Dictionary<string, object>>();
        foreach (object r in list)
        {
            var d = new Dictionary<string, object>();
            foreach (var f in r.GetType().GetFields(AccessTools.all))
                d[f.Name] = f.GetValue(r);
            result.Add(d);
        }
        return result;
    }

    internal static void RecordGeneration(Context c, Map map)
    {
        generation.Clear();
        generation["geysers"] = GeyserReports();
        c.Event("geyser-budget", generation["geysers"]);
        Survey(c, map, "fresh");
    }

    internal static Dictionary<int, List<IntVec3>> GeyserPositions(Map map)
    {
        var bands = ABBands.CompOf(map);
        var result = new Dictionary<int, List<IntVec3>>();
        for (int i = 0; i < bands.bandCount; i++)
            result[i - bands.surfaceBand] = new List<IntVec3>();
        foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.SteamGeyser))
            result[bands.BandOf(t.Position) - bands.surfaceBand].Add(t.Position);
        foreach (var l in result.Values)
            l.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.z.CompareTo(b.z));
        return result;
    }

    /// <summary>Per-floor census plus the floor invariants every #101 case shares.</summary>
    internal static void Survey(Context c, Map m, string stage)
    {
        var b = ABBands.CompOf(m);
        float spacing = ((GenStep_Scatterer)DefDatabase<GenStepDef>.GetNamed("SteamGeysers").genStep).minSpacing;
        for (int i = 0; i < b.bandCount; i++)
        {
            int floor = i - b.surfaceBand;
            var r = b.RectOfBand(i);
            var ts = m.listerThings.AllThings.Where(t => t.Spawned && r.Contains(t.Position)).ToList();
            var open = new HashSet<IntVec3>(r.Cells.Where(x => x.Walkable(m) && x.GetTerrain(m).defName != "AB_OpenAir"));
            int walk = open.Count, big = 0, parts = 0;
            int unsupported = floor < 0 ? open.Count(x => !RoofCollapseUtility.WithinRangeOfRoofHolder(x, m)) : 0;
            int lost = floor < 0 ? open.Count(x => x.GetRoof(m) != RoofDefOf.RoofRockThick) : 0;
            var vents = ts.Where(t => t.def == ThingDefOf.SteamGeyser).ToList();
            bool spaced = true;
            for (int a = 0; a < vents.Count; a++)
                for (int d = a + 1; d < vents.Count; d++)
                    spaced &= (vents[a].Position - vents[d].Position).LengthHorizontalSquared > spacing * spacing;
            bool ventGround = vents.All(v => v.OccupiedRect().Cells.All(x => r.Contains(x)
                && x.GetTerrain(m).defName != "AB_OpenAir"));
            while (open.Count > 0)
            {
                var q = new Queue<IntVec3>();
                q.Enqueue(open.First());
                open.Remove(q.Peek());
                int n = 0;
                parts++;
                while (q.Count > 0)
                {
                    var x = q.Dequeue();
                    n++;
                    foreach (var dir in GenAdj.CardinalDirections)
                        if (open.Remove(x + dir))
                            q.Enqueue(x + dir);
                }
                big = Math.Max(big, n);
            }
            var straddle = ts.Where(t => !t.OccupiedRect().Cells.All(r.Contains)).Select(t => t.def.defName).ToList();
            c.Check("no thing straddles floor " + floor + " (" + stage + ")", straddle.Count == 0, straddle.Take(5));
            c.Check("geysers on floor " + floor + " keep native spacing (" + stage + ")", spaced);
            c.Check("geysers on floor " + floor + " stand on that floor's ground (" + stage + ")", ventGround);
            if (floor < 0)
            {
                c.Check("basement " + floor + " walkable cells are supported and thick-roofed (" + stage + ")",
                    unsupported == 0 && lost == 0, new { unsupported, lost });
            }
            c.Event("survey", new
            {
                stage, floor, vents = vents.Count, walk, connected = big, parts, unsupported, lost,
                gravel = r.Cells.Count(x => x.GetTerrain(m) == TerrainDefOf.Gravel),
                water = r.Cells.Count(x => x.GetTerrain(m).IsWater),
                plants = ts.OfType<Plant>().Count(),
                plantDefs = string.Join(",", ts.OfType<Plant>().GroupBy(p => p.def.defName).Select(g => g.Key + "=" + g.Count())),
                biome = m.BiomeAt(r.CenterCell).defName, plantDensity = m.BiomeAt(r.CenterCell).plantDensity,
            });
        }
    }

    internal static object Call(string type, string method, params object[] args) =>
        AccessTools.Method(AccessTools.TypeByName(type), method).Invoke(null, args);
}

public sealed class SharedGeysersScenario : Rwtf.Scenario
{
    public override string Id => "aasb.shared-geysers";
    public override string Intent => "A stacked colony rolls one steam geyser count and shares it across floors";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override FixtureProvider Fixture => new Issue101Fixture();
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };

    private static Dictionary<int, List<IntVec3>> freshPositions;

    public override void Assert(Context c)
    {
        Map map = c.Map;
        var bands = ABBands.CompOf(map);
        var reports = (List<Dictionary<string, object>>)Issue101.generation["geysers"];
        var r = reports.FirstOrDefault(x => (string)x["def"] == "SteamGeysers");
        c.Check("the colony recorded one SteamGeysers budget", r != null && reports.Count(x => (string)x["def"] == "SteamGeysers") == 1);
        if (r == null)
            return;
        int total = (int)r["total"], share = (int)r["groundShare"], ground = (int)r["groundPlaced"];
        int floors = (int)r["floorsPlaced"], retry = (int)r["groundRetryPlaced"], unplaced = (int)r["unplaced"];
        freshPositions = Issue101.GeyserPositions(map);
        int onGround = freshPositions[0].Count;
        int offGround = freshPositions.Where(p => p.Key != 0).Sum(p => p.Value.Count);
        c.Check("the ground share is half the colony count, rounded up", share == (total + 1) / 2, r);
        c.Check("the original pass placed no more than the ground share", ground <= share, r);
        c.Check("geysers on the map never exceed the colony count", onGround + offGround <= total,
            new { total, onGround, offGround });
        c.Check("the report accounts for every geyser and every unplaced share",
            onGround == ground + retry && offGround == floors && ground + retry + floors + unplaced == total,
            new { r, onGround, offGround });

        // The split arithmetic: even parts, remainder to the first floors in the seeded order.
        var split = (Dictionary<int, int>)Issue101.Call("AsAboveSoBelow.ABSharedGeysers", "Split", 5, new List<int> { 3, 1, 0 });
        c.Check("split 5 over three floors", split[3] == 2 && split[1] == 2 && split[0] == 1, split);
        var none = (Dictionary<int, int>)Issue101.Call("AsAboveSoBelow.ABSharedGeysers", "Split", 0, new List<int> { 2, 0 });
        c.Check("split nothing", none.Values.All(v => v == 0));
        c.Check("ground share of 0, 1, 2, 3",
            (int)Issue101.Call("AsAboveSoBelow.ABSharedGeysers", "GroundShare", 0) == 0
            && (int)Issue101.Call("AsAboveSoBelow.ABSharedGeysers", "GroundShare", 1) == 1
            && (int)Issue101.Call("AsAboveSoBelow.ABSharedGeysers", "GroundShare", 2) == 1
            && (int)Issue101.Call("AsAboveSoBelow.ABSharedGeysers", "GroundShare", 3) == 2);

        // The step keeps no per-run state after generation.
        var step = (GenStep_ScatterGeysers)DefDatabase<GenStepDef>.GetNamed("SteamGeysers").genStep;
        var used = (List<IntVec3>)AccessTools.Field(typeof(GenStep_Scatterer), "usedSpots").GetValue(step);
        c.Check("the geyser step's used spots are empty after generation", used.Count == 0, used.Count);

        // Ordinary maps: outside generation the count is vanilla's, same seed same answer.
        var method = AccessTools.Method(typeof(GenStep_ScatterGeysers), "CalculateFinalCount");
        int patched;
        Rand.PushState(424242);
        try { patched = (int)method.Invoke(step, new object[] { map }); }
        finally { Rand.PopState(); }
        int expected;
        Rand.PushState(424242);
        try
        {
            float factor = map.Biome.geyserCountFactor;
            foreach (TileMutatorDef mutator in map.TileInfo.Mutators)
                factor *= mutator.geyserCountFactor;
            expected = Mathf.RoundToInt(GenStep_Scatterer.CountFromPer10kCells(step.countPer10kCellsRange.RandomInRange, map) * factor);
        }
        finally { Rand.PopState(); }
        c.Check("outside stacked generation the geyser count is vanilla's", patched == expected, new { patched, expected });
        string block = Issue101Fixture.block;
        int remaining = total - ground;
        if (block == "extra")
            c.Check("blocked extra floors: the remainder retries on the ground", floors == 0 && retry > 0 == remaining > 0
                && retry + unplaced == remaining, r);
        if (block == "below")
            c.Check("blocked basements: their shares carry to the floors above", freshPositions.Where(p => p.Key < 0).Sum(p => p.Value.Count) == 0
                && floors + retry + unplaced == remaining && floors > 0 == remaining > 0, r);
        c.Event("geyser-positions", freshPositions.ToDictionary(p => p.Key.ToString(), p => p.Value.Select(v => v.ToString()).ToArray()));
    }

    public override void AfterReload(Context c)
    {
        Issue101.Survey(c, c.Map, "reload");
        var now = Issue101.GeyserPositions(c.Map);
        c.Check("geyser positions per floor survive reload",
            freshPositions != null && now.Count == freshPositions.Count
            && now.All(p => freshPositions.TryGetValue(p.Key, out var f) && f.SequenceEqual(p.Value)));
    }
}

public sealed class NativeBasementsScenario : Rwtf.Scenario
{
    public override string Id => "aasb.native-basements";
    public override string Intent => "Stock basements are dug by vanilla's closed underground tunnel digger";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override FixtureProvider Fixture => new Issue101Fixture();
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };

    private const string Gen = "AsAboveSoBelow.ABCavernGen";

    public override void Assert(Context c)
    {
        // Pure helpers.
        c.Check("native target: default openness asks for vanilla's 2,000 cells",
            (int)Issue101.Call(Gen, "NativeTarget", 110 * 110, 0.3f) == 2000);
        c.Check("native target: deeper or more open floors ask for more",
            (int)Issue101.Call(Gen, "NativeTarget", 110 * 110, 0.405f) == 2700);
        c.Check("native target: a small floor is capped at 35% of its interior",
            (int)Issue101.Call(Gen, "NativeTarget", 59 * 59, 0.3f) == 1218);
        var two = new HashSet<IntVec3> { new IntVec3(0, 0, 0), new IntVec3(1, 0, 0), new IntVec3(5, 0, 5) };
        c.Check("largest connected part", ((List<IntVec3>)Issue101.Call(Gen, "LargestConnected", two)).Count == 2);

        Check(c, "fresh");
    }

    public override void AfterReload(Context c)
    {
        Issue101.Survey(c, c.Map, "reload");
        Check(c, "reload");
    }

    private static void Check(Context c, string stage)
    {
        Map m = c.Map;
        var b = ABBands.CompOf(m);
        string basement = c.Parameter("basement", "Random");
        bool fallback = c.Parameter("fallback", "0") == "1";
        int lower = Issue101Fixture.Lower(c);
        var digs = Issue101Fixture.nativeDigs;
        if (stage == "fresh")
        {
            if (basement == "None")
                c.Check("solid rock mode never digs", digs.Count == 0, digs);
            else if (fallback)
                c.Check("every basement asked for the native dig and fell back", digs.Count == lower && digs.All(d => d == -1), digs);
            else
                c.Check("every basement was dug natively", digs.Count == lower && digs.All(d => d > 0), digs);
        }
        for (int i = 0; i < b.surfaceBand; i++)
        {
            int floor = i - b.surfaceBand;
            CellRect r = b.RectOfBand(i);
            CellRect inner = r.ContractedBy(8);
            var open = r.Cells.Where(x => x.Walkable(m)).ToList();
            var set = new HashSet<IntVec3>(open);
            var connected = (List<IntVec3>)Issue101.Call(Gen, "LargestConnected", set);
            int gravel = open.Count(x => x.GetTerrain(m) == TerrainDefOf.Gravel);
            int water = r.Cells.Count(x => x.GetTerrain(m).IsWater);
            var biome = m.BiomeAt(r.CenterCell);
            c.Check("basement " + floor + " uses the inherited underground plant density (" + stage + ")",
                biome.defName == "AB_Underground" && Mathf.Approximately(biome.plantDensity, 0.2f), biome.plantDensity);
            if (basement == "None")
            {
                c.Check("basement " + floor + " is solid rock (" + stage + ")", open.Count == 0, open.Count);
                continue;
            }
            c.Check("basement " + floor + " is one connected network (" + stage + ")",
                open.Count > 0 && connected.Count == open.Count, new { open = open.Count, connected = connected.Count });
            // A geyser's clear-space lump (radius under five) may open rock next to it, so cells near one are exempt.
            var vents = m.listerThings.ThingsOfDef(ThingDefOf.SteamGeyser).Where(v => r.Contains(v.Position)).ToList();
            var outside = open.Where(x => !inner.Contains(x) && !vents.Any(v => v.Position.InHorDistOf(x, 5f))).ToList();
            c.Check("basement " + floor + " keeps an eight-cell rock margin (" + stage + ")", outside.Count == 0,
                outside.Take(5).Select(x => x.ToString()));
            if (fallback)
                c.Check("basement " + floor + " fallback keeps rock floors (" + stage + ")", gravel == 0 && water == 0,
                    new { gravel, water });
            else
            {
                int target = (int)Issue101.Call(Gen, "NativeTarget", inner.Area,
                    Mathf.Min(0.3f * (1f + 0.35f * (-floor - 1)), 0.8f));
                c.Check("basement " + floor + " natively reaches its target (" + stage + ")", open.Count >= target,
                    new { open = open.Count, target });
                c.Check("basement " + floor + " has vanilla cave gravel (" + stage + ")", gravel > 0, new { gravel, water });
            }
        }
    }
}
