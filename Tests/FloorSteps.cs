using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using Rwtf;
using UnityEngine;
using Verse;

// Issue #384, phase 5: which vanilla steps each floor gets. Build with Issue101Generation.cs (same pinned world and host
// config, contract id aasb-issue101-generation), and with BasementGeneration.cs for the Biomes! case.
//
//   aasb.floor-steps  Generates one real stacked colony and checks that floors other than the ground get exactly the listed
//                     vanilla steps; that the tile's mutators run on upper floors only; that snow, thin ice and pollution
//                     cover each floor above the basements as they cover the ground, and no basement; that the ground's
//                     ruins may stand as near its edge as on a vanilla map; that anima trees, archean trees, large
//                     ruins, roads, caves and cave hives are counted and placed for the ground alone; that landmark structures
//                     are placed on the ground to begin with; and that it all survives a reload.
//
// Parameters: those of Issue101Generation.cs. pollution=0.3 sets the tile's pollution (needs Biotech). features=0 turns off
//   "Natural features on every level", which must not change the ground.
// Cases: tile 13 seed 71001; all expansions with tile=any biome=Tundra pollution=0.3, once with mutator=MineralRich and once with cold=1;
//   all expansions with tile=any biome=Scarlands hilliness=Flat mutator=ArcheanTrees road=NS (large ruins, trees, road);
//   tile=any Flat road=NS valley=1 (a valley open only at the ground's top and bottom), and with valley=marsh, also with roadDef=AncientAsphaltHighway; tile=any Flat mutator=AncientRuins,
//   and mutator=AncientRuins_Frozen (ruins of a landmark);
//   tile=any biome=GlacialPlain hilliness=SmallHills (frozen ruins; vanilla has no roads there); tile=any Mountainous
//   mutator=Caves hives=1; tile=any Flat upper=2 mutator=AncientGarrison, and Mountainous with seed=71003 (vanilla used to pick a place partly
//   off the ground for both); tile=any Flat width=200 for the anima tree count;
//   tile 13 seed 71001 lower=2 basement=BMT_CrystalCaverns with the Biomes! mods.
// Cases with expansions cannot use the pinned world, so they give the game's random world a fixed seed instead.
[StaticConstructorOnStartup]
public static class SameWorldEveryRun
{
    static SameWorldEveryRun() => new Harmony("aasb.test.world-seed").Patch(AccessTools.Method(typeof(GenText), "RandomSeedString"),
        new HarmonyMethod(typeof(SameWorldEveryRun), nameof(Prefix)));

    private static bool Prefix(ref string __result)
    {
        __result = "encampment";
        return false;
    }
}

public sealed class FloorStepsFixture : Issue101Fixture
{
    internal static readonly List<(IntVec3 floor, IntVec3 used)> pollutionCentres = new List<(IntVec3, IntVec3)>();
    internal static readonly List<int> mutatorFloors = new List<int>();
    internal static readonly Dictionary<string, List<double>> times = new Dictionary<string, List<double>>();
    internal static readonly List<IntVec3> ruinSpots = new List<IntVec3>();
    internal static readonly List<(int floor, IntVec3 cell)> formations = new List<(int, IntVec3)>();
    internal static CellRect ground;
    internal static readonly List<CellRect> openAreas = new List<CellRect>(), landmarks = new List<CellRect>();
    internal static int moved;
    internal static readonly List<IntVec3> archean = new List<IntVec3>(), hives = new List<IntVec3>();
    internal static readonly List<CellRect> largeRuins = new List<CellRect>();
    internal static List<List<IntVec3>> roads;
    internal static int groundCaves, otherCaves, startMapHives;
    internal static readonly List<IntVec3> roadCells = new List<IntVec3>();
    internal static Dictionary<int, Dictionary<string, object>> cover;
    private static int inFormation;

    private static readonly Type Scope = AccessTools.TypeByName("AsAboveSoBelow.ABBandScope");
    private static CellRect ScopeRect => (CellRect)AccessTools.Property(Scope, "Rect").GetValue(null);
    private static bool ScopeActive => (bool)AccessTools.Field(Scope, "Active").GetValue(null);

    private static void Archean(Map map) =>
        archean.AddRange(map.listerThings.ThingsOfDef(ThingDefOf.Plant_TreeArchean).Select(t => t.Position));

    private static void OpenAreas(List<CellRect> __result)
    {
        if (Stacked)
            openAreas.AddRange(__result);
    }

    private static void Landmark(CellRect rect)
    {
        if (Stacked)
            landmarks.Add(rect);
    }

    private static bool Stacked => MapGenerator.mapBeingGenerated.Size.z > MapGenerator.mapBeingGenerated.Size.x;

    private static void Moved() => moved++;

    private static void LargeRuin(CellRect rect) => largeRuins.Add(rect);
    private static void Roads() => roads = GenStep_Roads.paths.Select(p => p.ToList()).ToList();

    private static TerrainDef pastEdge;

    /// <summary>valley=1: rock along the ground's left and right edges, and water on the rows just past its top and
    /// bottom edges. On a map of its own, the ground would not have those rows. With valley=marsh they are marshy soil,
    /// as are the ground's own 3 rows beside them, so that vanilla bridges the road's ends.</summary>
    private static void Valley(Map map)
    {
        if (map.Size.z == map.Size.x)
            return;
        int slot = map.Size.z / (1 + ABMod.Settings.upperLevels + ABMod.Settings.lowerLevels);
        var floor = new CellRect(0, ABMod.Settings.lowerLevels * slot, map.Size.x, map.Size.x);
        foreach (IntVec3 x in floor.Where(x => x.x < 3 || x.x > floor.maxX - 3).ToList())
            GenSpawn.Spawn(ThingDefOf.Granite, x, map);
        foreach (IntVec3 x in new CellRect(0, floor.minZ - 8, map.Size.x, floor.Height + 16).Where(x => x.InBounds(map) && !floor.Contains(x)).ToList())
            map.terrainGrid.SetTerrain(x, pastEdge);
        if (pastEdge != TerrainDefOf.WaterShallow)
            foreach (IntVec3 x in floor.Where(x => x.z < floor.minZ + 3 || x.z > floor.maxZ - 3).ToList())
                map.terrainGrid.SetTerrain(x, pastEdge);
    }

    private static void RoadCell(Map map, IntVec3 position)
    {
        if (map.Size.z > map.Size.x)
            roadCells.Add(position);
    }

    /// <summary>One turn of vanilla's loop that dries a road's cell. If it changes nothing, vanilla would never stop.</summary>
    private static void Dry(Map map, IntVec3 position)
    {
        TerrainDef wet = map.terrainGrid.TerrainAt(position);
        if (wet.driesTo == null)
            return;
        map.terrainGrid.SetTerrain(position, wet.driesTo);
        if (map.terrainGrid.TerrainAt(position) == wet)
            throw new InvalidOperationException("Vanilla would dry " + wet.defName + " at " + position + " for ever");
    }

    // The fixture's small start map has caves of its own.
    private static void Hive(IntVec3 spawnCell, Map map)
    {
        if (map.Size.z > map.Size.x)
            hives.Add(spawnCell);
        else
            startMapHives++;
    }

    private static void HiveStep(Map map)
    {
        int slot = map.Size.z / (1 + ABMod.Settings.upperLevels + ABMod.Settings.lowerLevels);
        groundCaves = new CellRect(0, ABMod.Settings.lowerLevels * slot, map.Size.x, map.Size.x).Cells.Count(x => MapGenerator.Caves[x] > 0f);
        otherCaves = CellRect.WholeMap(map).Cells.Count(x => MapGenerator.Caves[x] > 0f) - groundCaves;
    }

    private static void Mutators(int band) => mutatorFloors.Add(band);

    private static void StepStart(out long __state) => __state = Stopwatch.GetTimestamp();

    private static void StepEnd(GenStep __instance, long __state)
    {
        string key = (__instance.def?.defName ?? __instance.GetType().Name) + (ScopeActive ? " z" + ScopeRect.minZ : "");
        if (!times.TryGetValue(key, out var list))
            times[key] = list = new List<double>();
        list.Add((Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency);
    }

    /// <summary>Asks the ground's own ruin step for 3000 spots, in place of the dozen it uses.</summary>
    private static void SampleRuinSpots(GenStep_Scatterer __instance, Map map)
    {
        if (Dressing() || !ScopeActive || __instance.def?.defName != "ScatterRuinsSimple" || ruinSpots.Count > 0)
            return;
        ground = ScopeRect;
        var find = AccessTools.Method(typeof(GenStep_ScatterRuinsSimple), "TryFindScatterCell");
        Rand.PushState(384);
        try
        {
            for (int i = 0; i < 3000; i++)
            {
                var args = new object[] { map, null };
                if (!(bool)find.Invoke(__instance, args))
                    break;
                ruinSpots.Add((IntVec3)args[1]);
            }
        }
        finally
        {
            Rand.PopState();
        }
    }

    private static void Pollute(Map map)
    {
        if (ScopeActive)
            pollutionCentres.Add((ScopeRect.CenterCell, map.Center));
    }

    private static void FormationStart() => inFormation++;
    private static void FormationEnd() => inFormation--;

    private static void Spawned(Thing newThing, IntVec3 loc)
    {
        if (inFormation > 0 && ScopeActive)
            formations.Add((ScopeRect.minZ, loc));
    }

    private static void Laid(IntVec3 c)
    {
        if (inFormation > 0 && ScopeActive)
            formations.Add((ScopeRect.minZ, c));
    }

    public override void Setup(Context c)
    {
        mutatorFloors.Clear(); pollutionCentres.Clear(); times.Clear(); ruinSpots.Clear(); formations.Clear();
        archean.Clear(); hives.Clear(); largeRuins.Clear(); roads = null; groundCaves = otherCaves = startMapHives = 0; roadCells.Clear();
        openAreas.Clear(); landmarks.Clear(); inFormation = moved = 0;
        ABMod.Settings.bandFeatures = c.Parameter("features", "1") != "0";
        var probe = new Harmony("aasb.test.floor-steps");
        HarmonyMethod Mine(string name, int priority = Priority.Normal) =>
            new HarmonyMethod(typeof(FloorStepsFixture), name) { priority = priority };
        try
        {
            probe.Patch(AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABBandMutators"), "DressBand"), Mine(nameof(Mutators)));
            foreach (MethodBase step in DefDatabase<GenStepDef>.AllDefs.Where(d => d.genStep != null)
                .Select(d => AccessTools.DeclaredMethod(d.genStep.GetType(), "Generate")
                    ?? AccessTools.Method(d.genStep.GetType(), "Generate").GetBaseDefinitionIn(d.genStep.GetType())).Distinct())
                probe.Patch(step, Mine(nameof(StepStart), Priority.Last), null, null, Mine(nameof(StepEnd), Priority.First));
            probe.Patch(AccessTools.Method(typeof(TileMutatorWorker_ArcheanTrees), "GenerateCriticalStructures"), postfix: Mine(nameof(Archean)));
            probe.Patch(AccessTools.Method(typeof(GenStep_BaseRuins), "GenerateAndSpawn"), Mine(nameof(LargeRuin)));
            probe.Patch(AccessTools.Method(typeof(GenStep_Roads), "Generate"), postfix: Mine(nameof(Roads)));
            probe.Patch(AccessTools.Method(typeof(MapGenUtility), "GetClearRects"), postfix: Mine(nameof(OpenAreas)));
            probe.Patch(AccessTools.Method(typeof(MapGenUtility), "TryGetStructureRect"), postfix: Mine(nameof(Landmark)));
            probe.Patch(AccessTools.Method(typeof(ABStructureFit), "Slide"), Mine(nameof(Moved)));
            probe.Patch(AccessTools.Method(typeof(RoadDefGenStep_DryWithFallback), "PlaceWorker"), Mine(nameof(Dry)));
            probe.Patch(AccessTools.Method(typeof(RoadDefGenStep_Place), "Place"), Mine(nameof(RoadCell)));
            string valley = c.Parameter("valley", "0");
            pastEdge = valley == "marsh" ? c.Def<TerrainDef>("MarshyTerrain") : TerrainDefOf.WaterShallow;
            if (valley != "0")
                probe.Patch(AccessTools.Method(typeof(GenStep_Roads), "Generate"), Mine(nameof(Valley), Priority.First + 1));
            probe.Patch(AccessTools.Method(typeof(GenStep_CaveHives), "Generate"), Mine(nameof(HiveStep)));
            probe.Patch(AccessTools.Method(typeof(HiveUtility), "SpawnHive"), Mine(nameof(Hive)));
            probe.Patch(AccessTools.Method(typeof(PollutionUtility), "PolluteMapToPercent"), Mine(nameof(Pollute)));
            probe.Patch(AccessTools.Method(typeof(GenStep_Scatterer), "Generate"), Mine(nameof(SampleRuinSpots), Priority.Last - 1));
            var profile = DefDatabase<ABBasementBiomeDef>.AllDefs.FirstOrDefault(d => d.biome?.defName == c.Parameter("basement", "Random"));
            if (profile != null)
            {
                foreach (var def in new[] { profile.formations, profile.additionalFormations }.Where(d => d != null).Distinct())
                    probe.Patch(AccessTools.Method(def.genStep.GetType(), "Generate"), Mine(nameof(FormationStart)), null, null, Mine(nameof(FormationEnd)));
                probe.Patch(AccessTools.Method(typeof(GenSpawn), "Spawn", new[] { typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4),
                    typeof(WipeMode), typeof(bool), typeof(bool) }), postfix: Mine(nameof(Spawned)));
                probe.Patch(AccessTools.Method(typeof(TerrainGrid), "SetTerrain"), postfix: Mine(nameof(Laid)));
            }
            base.Setup(c);
            cover = FloorStepsScenario.Cover(c.Map);
        }
        finally
        {
            probe.UnpatchAll(probe.Id);
            // Here, so that a map too big for the framework still reports them.
            c.Event("step-times", times.OrderByDescending(t => t.Value.Sum()).Take(40)
                .ToDictionary(t => t.Key, t => t.Value.Select(x => Math.Round(x)).ToArray()));
        }
    }
}

internal static class FloorStepsMethods
{
    /// <summary>The method body that runs for this class: Harmony patches the declaring type's method.</summary>
    internal static MethodBase GetBaseDefinitionIn(this MethodInfo method, Type type)
    {
        for (Type t = type; t != null; t = t.BaseType)
            if (AccessTools.DeclaredMethod(t, method.Name) is MethodInfo found && !found.IsAbstract)
                return found;
        return method;
    }
}

public sealed class FloorStepsScenario : Rwtf.Scenario
{
    public override string Id => "aasb.floor-steps";
    public override string Intent => "Every floor gets the vanilla steps it should, on that floor only";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override FixtureProvider Fixture => new FloorStepsFixture();
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };

    // Every official step that floors other than the ground may repeat. The asteroid ones run only on space maps, which have
    // no floors made this way.
    private static readonly string[] Repeated =
    {
        "AsteroidBasicTransportPods", "DistressCall_Fleshbulbs", "Fleshbulbs", "InsectLair_GlowPods", "SteamGeysers", "CratersLarge",
        "GeothermalVents", "CratersMedium", "CratersSmall", "ScatterRoadDebris", "ScatterCaveDebris", "MechanoidRemains", "RockChunks",
        "AncientMiningCharge_Asteroid", "AncientExplosivesCrate_Asteroid", "AncientDrillPlatform_Asteroid", "MechShipChunk_Asteroid",
    };

    private static Dictionary<int, Dictionary<string, object>> saved;

    internal static Dictionary<int, Dictionary<string, object>> Cover(Map m)
    {
        var b = ABBands.CompOf(m);
        var result = new Dictionary<int, Dictionary<string, object>>();
        for (int i = 0; i < b.bandCount; i++)
        {
            int open = 0, snowy = 0, roofedSnow = 0, ice = 0, dryIce = 0, dirty = 0, pollutable = 0, canFreeze = 0;
            float depth = 0f;
            foreach (IntVec3 x in b.RectOfBand(i))
            {
                TerrainDef under = m.terrainGrid.BaseTerrainAt(x);
                float snow = m.snowGrid.GetDepth(x);
                if (x.Roofed(m))
                    roofedSnow += snow > 0f ? 1 : 0;
                else if (x.GetTerrain(m).holdSnowOrSand && x.GetTerrain(m) != ABDefOf.AB_OpenAir && x.GetEdifice(m) == null)
                {
                    open++;
                    depth += snow;
                    snowy += snow > 0f ? 1 : 0;
                }
                ice += m.terrainGrid.TempTerrainAt(x) != null ? 1 : 0;
                dryIce += m.terrainGrid.TempTerrainAt(x) != null && under?.canFreeze != true ? 1 : 0;
                canFreeze += under?.canFreeze == true ? 1 : 0;
                dirty += m.pollutionGrid.IsPolluted(x) ? 1 : 0;
                pollutable += m.pollutionGrid.EverPollutable(x) ? 1 : 0;
            }
            result[i - b.surfaceBand] = new Dictionary<string, object>
            {
                { "open", open }, { "snowy", snowy }, { "meanSnow", open == 0 ? 0f : depth / open }, { "roofedSnow", roofedSnow }, { "tempTerrain", ice },
                { "canFreeze", canFreeze }, { "dryIce", dryIce }, { "polluted", dirty }, { "pollutable", pollutable },
                { "filledLand", FilledLand(m, b.RectOfBand(i)) },
            };
        }
        return result;
    }

    /// <summary>Pieces of land that are polluted all over, so that pollution cannot spread any further from them.</summary>
    private static int FilledLand(Map m, CellRect floor)
    {
        var left = new HashSet<IntVec3>(floor.Cells.Where(m.pollutionGrid.IsPolluted));
        int filled = 0;
        while (left.Count > 0)
        {
            var queue = new Queue<IntVec3>(new[] { left.First() });
            left.Remove(queue.Peek());
            bool open = false;
            while (queue.Count > 0)
            {
                IntVec3 x = queue.Dequeue();
                foreach (IntVec3 d in GenAdj.CardinalDirections)
                {
                    if (left.Remove(x + d))
                        queue.Enqueue(x + d);
                    open |= floor.Contains(x + d) && m.pollutionGrid.CanPollute(x + d);
                }
            }
            filled += open ? 0 : 1;
        }
        return filled;
    }

    private static void Census(Context c)
    {
        Map m = c.Map;
        var b = ABBands.CompOf(m);
        for (int i = 0; i < b.bandCount; i++)
        {
            CellRect r = b.RectOfBand(i);
            c.Event("floor-things", new
            {
                floor = i - b.surfaceBand,
                things = m.listerThings.AllThings.Where(t => r.Contains(t.Position) && t.def.category != ThingCategory.Plant
                        && !(t.def.building?.isNaturalRock == true && !t.def.building.isResourceRock))
                    .GroupBy(t => t.def.defName).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count()),
                trees = m.listerThings.ThingsInGroup(ThingRequestGroup.Plant).Where(t => r.Contains(t.Position)).GroupBy(t => t.def.defName)
                    .ToDictionary(g => g.Key, g => g.Count()),
                roofed = r.Cells.Count(x => x.Roofed(m)), fogged = r.Cells.Count(x => x.Fogged(m)), area = r.Area,
            });
        }
        c.Event("gutter-things", m.listerThings.AllThings.Where(t => b.InGutter(t.Position)).GroupBy(t => t.def.defName)
            .ToDictionary(g => g.Key, g => g.Count()));
    }

    public override void Assert(Context c)
    {
        Map m = c.Map;
        var b = ABBands.CompOf(m);
        var eligible = AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABBandDressing"), "Eligible");
        var official = DefDatabase<GenStepDef>.AllDefs.Where(d => d.modContentPack?.IsOfficialMod == true).ToList();
        var got = official.Where(d => (bool)eligible.Invoke(null, new object[] { d, d.genStep })).Select(d => d.defName).ToList();
        var want = official.Select(d => d.defName).Intersect(Repeated).ToList();
        c.Event("official-steps", new { all = official.Count, got });
        c.Check("floors repeat exactly the listed official steps", got.Count > 0 && !got.Except(want).Any() && !want.Except(got).Any(),
            new { extra = got.Except(want), missing = want.Except(got) });
        Census(c);

        c.Check("the tile's mutators run on every upper floor and on no basement", FloorStepsFixture.mutatorFloors.OrderBy(x => x)
            .SequenceEqual(Enumerable.Range(b.surfaceBand + 1, ABMod.Settings.bandFeatures ? b.bandCount - b.surfaceBand - 1 : 0)), FloorStepsFixture.mutatorFloors);
        var mutators = AccessTools.TypeByName("AsAboveSoBelow.ABBandMutators");
        var upstairs = DefDatabase<TileMutatorDef>.AllDefs.Where(d => d.modContentPack?.IsOfficialMod == true && d.Worker != null
            && new[] { "Cleared", "ImplementsPostTerrain" }.All(x => (bool)AccessTools.Method(mutators, x).Invoke(null, new object[] { d.Worker })))
            .Select(d => d.Worker.GetType().Name.Replace("TileMutatorWorker_", "")).Distinct().OrderBy(x => x).ToList();
        if (ModsConfig.OdysseyActive)
            c.Check("of the official mutators, only those that do not shape the ground run upstairs", upstairs
                .SequenceEqual(new[] { "HotSprings", "LavaFlow", "MineralRich", "ObsidianDeposits", "Patches", "Wetland" }), upstairs);

        var cover = FloorStepsFixture.cover;
        c.Event("cover", cover);
        float wanted = Issue101Fixture.tilePollution;
        c.Event("tile-pollution", new { wanted, now = Find.WorldGrid[m.Tile].pollution, m.pollutionGrid.TotalPollutionPercent });
        float groundSnow = (float)cover[0]["meanSnow"];
        // GenStep_Snow lays full snow when this twelfth and the two before it freeze.
        int now = (int)GenLocalDate.Twelfth(m);
        if (Enumerable.Range(now + 10, 3).All(t => GenTemperature.AverageTemperatureAtTileForTwelfth(m.Tile, (Twelfth)(t % 12)) < 0f)
            && m.mapTemperature.SeasonalTemp <= 0f)
            c.Check("a freezing map starts with snow", groundSnow > 0.3f, groundSnow);
        if (wanted > 0f)
            c.Check("pollution is placed around each floor's own centre", FloorStepsFixture.pollutionCentres.Count == b.bandCount - b.surfaceBand
                && FloorStepsFixture.pollutionCentres.All(p => (p.floor - p.used).LengthManhattan <= 1),
                FloorStepsFixture.pollutionCentres.Select(p => p.floor + " " + p.used));
        foreach (var f in cover)
        {
            float snow = (float)f.Value["meanSnow"];
            int dirty = (int)f.Value["polluted"], pollutable = (int)f.Value["pollutable"], ice = (int)f.Value["tempTerrain"];
            if (f.Key < 0)
            {
                c.Check("basement " + f.Key + " has no snow, thin ice or pollution", snow == 0f && (int)f.Value["roofedSnow"] == 0
                    && ice == 0 && dirty == 0, f.Value);
                continue;
            }
            c.Check("no snow lies under a roof on floor " + f.Key, (int)f.Value["roofedSnow"] == 0, f.Value);
            c.Check("floor " + f.Key + " has the ground's snow", (int)f.Value["open"] < 50 || Mathf.Abs(snow - groundSnow) < 0.1f,
                new { snow, groundSnow });
            c.Check("thin ice on floor " + f.Key + " lies on water only", (int)f.Value["dryIce"] == 0, f.Value);
            float share = pollutable == 0 ? 0f : (float)dirty / pollutable;
            // PollutionUtility.GrowPollutionAt stops early when a patch has filled the piece of land it started on.
            c.Check("floor " + f.Key + " has the tile's pollution", share < wanted + 0.03f
                && (share > wanted - 0.03f || (int)f.Value["filledLand"] > 0), new { share, wanted, filledLand = f.Value["filledLand"] });
        }

        CellRect r = FloorStepsFixture.ground;
        var spots = FloorStepsFixture.ruinSpots;
        int Near(Func<IntVec3, int> d) => spots.Count == 0 ? -1 : spots.Min(d);
        var nearest = new { spots.Count, left = Near(x => x.x - r.minX), right = Near(x => r.maxX - x.x), bottom = Near(x => x.z - r.minZ), top = Near(x => r.maxZ - x.z) };
        c.Event("ruin-spots", nearest);
        // GenStep_Scatterer.TryFindScatterCell: five cells from any edge.
        if (!m.Biome.preventGenSteps.Any(d => d.defName == "ScatterRuinsSimple"))
            c.Check("the ground's ruins may stand as near every edge as on a vanilla map", spots.Count == 3000
                && new[] { nearest.left, nearest.right, nearest.bottom, nearest.top }.All(d => d >= 5 && d < 10), nearest);

        GroundOnly(c, m, b.RectOfBand(b.surfaceBand));

        // Formations may stand as near a basement's top and bottom, where the next floor begins, as its sides.
        if (FloorStepsFixture.formations.Count > 0)
        {
            var at = FloorStepsFixture.formations.Select(f => (f.cell, floor: b.RectOfBand(Enumerable.Range(0, b.bandCount)
                .First(i => b.RectOfBand(i).minZ == f.floor)))).ToList();
            var strips = new
            {
                all = at.Count, outside = at.Count(f => !f.floor.Contains(f.cell)), left = at.Count(f => f.cell.x - f.floor.minX < 15),
                right = at.Count(f => f.floor.maxX - f.cell.x < 15), bottom = at.Count(f => f.cell.z - f.floor.minZ < 15),
                top = at.Count(f => f.floor.maxZ - f.cell.z < 15),
            };
            c.Event("formations", strips);
            c.Check("the biome's formations stay on their basement", strips.outside == 0, strips);
            if (at.Count >= 200)
                c.Check("the biome's formations reach every edge of a basement", strips.left > 0 && strips.right > 0
                    && strips.bottom > 0 && strips.top > 0, strips);
        }
        saved = Cover(m);
    }

    private static string Cells(IEnumerable<IntVec3> cells) => string.Join(" ", cells);

    /// <summary>Steps that vanilla sizes by the whole map: here they must see the ground alone.</summary>
    private static void GroundOnly(Context c, Map m, CellRect ground)
    {
        if (DefDatabase<GenStepDef>.GetNamedSilentFail("AnimaTrees")?.genStep is GenStep_AnimaTrees anima)
        {
            int wanted = anima.DesiredTreeCountForMap(m), vanilla = Mathf.Max(Mathf.RoundToInt(GenStep_AnimaTrees.Density * ground.Area), 1);
            c.Check("anima trees are counted for one floor", wanted == vanilla, new { wanted, vanilla, stackArea = m.Area });
        }

        if (c.Parameter("mutator", "") == "ArcheanTrees")
        {
            var trees = FloorStepsFixture.archean;
            c.Check("10 to 15 archean trees are placed, all on the ground", trees.Count >= 10 && trees.Count <= 15
                && trees.All(ground.Contains), new { trees.Count, off = trees.Count(x => !ground.Contains(x)) });
            var kept = m.listerThings.ThingsOfDef(ThingDefOf.Plant_TreeArchean);
            c.Check("no archean tree stands on another floor", kept.All(t => ground.Contains(t.Position)), kept.Count);
        }

        bool landmark = c.Parameter("mutator", "").StartsWith("AncientRuins");
        if (landmark || m.Biome.defName == "Scarlands" || m.Biome.defName == "GlacialPlain")
        {
            // GenStep_BaseRuins: 16 cells from every edge, until the share of that area is used up.
            CellRect inner = ground.ContractedBy(16);
            var ruins = FloorStepsFixture.largeRuins;
            float most = landmark ? 0.5f : m.Biome.defName == "Scarlands" ? 0.3f : 0.05f, share = (float)ruins.Sum(r => r.Area) / inner.Area;
            c.Check("large ruins stand on the ground, 16 cells from its edges", ruins.Count > 0 && ruins.All(r => r.FullyContainedWithin(inner)),
                new { inner = inner.ToString(), ruins = ruins.Select(r => r.ToString()) });
            c.Check("large ruins cover vanilla's share of the ground", ruins.Count > 0
                && share - (float)ruins[ruins.Count - 1].Area / inner.Area < most, new { share, most });
        }

        var open = FloorStepsFixture.openAreas;
        c.Check("open ground for structures is looked for on the ground alone", open.All(x => x.FullyContainedWithin(ground)),
            open.Where(x => !x.FullyContainedWithin(ground)).Select(x => x.ToString()));
        c.Check("no official structure had to be moved onto the ground", FloorStepsFixture.moved == 0, FloorStepsFixture.moved);
        if (new[] { "AncientGarrison", "AncientWarehouse", "AncientChemfuelRefinery", "AncientLaunchSite" }.Contains(c.Parameter("mutator", "")))
            c.Check("the landmark stands on the ground, 10 cells from its edges as in vanilla", FloorStepsFixture.landmarks.Count == 1
                && FloorStepsFixture.landmarks[0].FullyContainedWithin(ground.ContractedBy(10)),
                new { ground = ground.ToString(), landmarks = FloorStepsFixture.landmarks.Select(x => x.ToString()), open.Count });

        string road = c.Parameter("road", "");
        if (road != "")
        {
            var paths = FloorStepsFixture.roads;
            var edge = m.roadInfo.roadEdgeTiles;
            c.Event("roads", new { ground = ground.ToString(), paths = paths?.Select(p => p.Count + " cells " + p[0] + " to " + p[p.Count - 1]), edge.Count });
            var drawn = FloorStepsFixture.roadCells;
            c.Check("the road is drawn on the ground alone", drawn.Count > 0 && drawn.All(ground.Contains),
                new { drawn.Count, off = drawn.Count(x => !ground.Contains(x)) });
            var bridges = m.AllCells.Where(x => m.terrainGrid.FoundationAt(x) != null).ToList();
            if (c.Parameter("valley", "0") == "marsh")
                c.Check("the road has bridges over the marsh", bridges.Any(ground.Contains), bridges.Count);
            c.Check("no bridge is left past the ground's edge", bridges.All(ground.Contains), Cells(bridges.Where(x => !ground.Contains(x))));
            c.Check("the road's path stays on the ground", paths?.Count > 0 && paths.All(p => p.All(ground.Contains)));
            c.Check("the road leaves over the ground's edge at both ends", paths?.Count > 0
                && paths.All(p => ground.IsOnEdge(p[0]) && ground.IsOnEdge(p[p.Count - 1])));
            c.Check("the road's edge cells are on the ground's edge", edge.Count > 0 && edge.All(ground.IsOnEdge), Cells(edge));
            if (road == "NS" && Find.WorldGrid[m.Tile].hilliness == Hilliness.Flat)
                c.Check("a road between north and south uses the top and bottom edges", edge.Any(x => x.z == ground.minZ)
                    && edge.Any(x => x.z == ground.maxZ), Cells(edge));
        }

        if (c.Parameter("hives", "0") == "1")
        {
            var hives = FloorStepsFixture.hives;
            int most = Mathf.CeilToInt(FloorStepsFixture.groundCaves / 1000f);
            c.Event("hives", new { hives.Count, FloorStepsFixture.groundCaves, FloorStepsFixture.otherCaves, FloorStepsFixture.startMapHives });
            c.Check("vanilla's caves are dug on the ground alone", FloorStepsFixture.groundCaves > 0 && FloorStepsFixture.otherCaves == 0,
                new { FloorStepsFixture.groundCaves, FloorStepsFixture.otherCaves });
            c.Check("cave hives are counted and placed for the ground alone", hives.Count <= most && hives.All(ground.Contains),
                new { hives = Cells(hives), most });
        }
    }

    public override void AfterReload(Context c)
    {
        var now = Cover(c.Map);
        c.Check("pollution and thin ice survive a reload", saved != null && now.All(f => new[] { "polluted", "tempTerrain" }
            .All(k => Math.Abs((int)f.Value[k] - (int)saved[f.Key][k]) <= 5)), new { now, saved });
        c.Check("no basement has snow after a reload", now.Where(f => f.Key < 0).All(f => (float)f.Value["meanSnow"] == 0f
            && (int)f.Value["roofedSnow"] == 0));
    }
}
