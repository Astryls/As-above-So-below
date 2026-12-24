using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

// Issue #369, part 1: Space above the ground floor is open, like AB_OpenAir. Standalone rwtf adapter, needs Odyssey.
// A generated asteroid with a basement and two upper floors. A plot in the middle is cleared to an orbital platform on
// the ground floor, with Space on every other floor.
//
//   aasb.orbital-falls          Traces, real pods and skyfallers, drop finders, random cells, spawned things, wall
//                               attachments, bridges and substructure.
//   aasb.orbital-falls.film     --rendered only: one pod aimed at the top floor, saved as frames.
public class OrbitalFalls : Rwtf.Scenario
{
    public override string Id => "aasb.orbital-falls";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "ludeon.rimworld.odyssey" };
    public override string ProgressionMode => "native-frames-v1";
    public override FixtureProvider Fixture => new OrbitFixture();

    protected Context c;
    protected Map map;
    protected ABBandMap bands;
    protected IntVec3 mid;
    private IEnumerator<bool> run;
    private bool finished;

    private static void Layout(MapParent parent, IntVec3 size, ref object __result)
    {
        if (parent is SpaceMapParent)
            __result = Activator.CreateInstance(AccessTools.TypeByName("AsAboveSoBelow.ABBandPlan"),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                null, new object[] { size.x, size.z, 4, 1 }, null);
    }

    private sealed class OrbitFixture : FixtureProvider
    {
        public override FixtureContract Contract => new()
        {
            Id = "orbital-falls", Version = "1", Intent = "generated asteroid with a basement and two floors above", HorizonTicks = 10000,
            Capabilities = new[] { "generated-map", "environment", "save-reload" },
            Interventions = new[] { "floor-count-forced", "storyteller-disabled", "random-diseases-disabled", "random-mental-states-disabled",
                "setup-pawn-world-retirement", "controlled-test-plots" },
            Invariants = new Dictionary<string, double> { { "bands", 4 } }
        };

        public override void Setup(Context c)
        {
            var h = new Harmony("aasb.tests.orbital-falls");
            h.Patch(AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABBandedGeneration"), "LayoutFor"),
                postfix: new HarmonyMethod(typeof(OrbitalFalls), nameof(Layout)));
            var orbit = Find.WorldGrid.Orbit;
            var tile = Enumerable.Range(0, orbit.TilesCount).Select(i => new PlanetTile(i, orbit)).First(t => !Find.WorldObjects.AnyWorldObjectAt(t));
            var parent = (SpaceMapParent)WorldObjectMaker.MakeWorldObject(c.Def<WorldObjectDef>("AsteroidBasic"));
            parent.Tile = tile;
            parent.Name = "Kestrel";
            parent.preciousResource = c.Def<ThingDef>("MineableGold");
            Find.WorldObjects.Add(parent);
            Current.Game.CurrentMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), parent.def);
            h.UnpatchAll(h.Id);
            c.Rebind(false);
            var mine = c.Map;
            foreach (var other in Find.Maps.Where(m => m != mine).ToList()) Current.Game.DeinitAndRemoveMap(other, false);
            Current.Game.CurrentMap = mine;
            c.Rebind(false);
            c.ConfigureEnvironment(new EnvironmentPolicy { Storyteller = false, RandomDiseases = false, RandomMentalStates = false, SuppressWildlife = true });
            foreach (var pawn in c.Map.mapPawns.AllPawnsSpawned.ToList())
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
                pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            }
            // Vanilla removes a space map with no colonists on it. The keeper is also the builder.
            var bands = ABBands.CompOf(c.Map);
            var pad = bands.RectOfBand(bands.surfaceBand).CenterCell + new IntVec3(21, 0, 17);
            foreach (var t in pad.GetThingList(c.Map).ToList()) if (t.def.destroyable) t.Destroy();
            c.Map.terrainGrid.SetTerrain(pad, TerrainDefOf.OrbitalPlatform);
            var keeper = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            keeper.Name = new NameSingle("Keeper");
            GenSpawn.Spawn(keeper, pad, c.Map);
            foreach (var d in new[] { "Apparel_Vacsuit", "Apparel_VacsuitHelmet" })
                keeper.apparel.Wear((Apparel)ThingMaker.MakeThing(c.Def<ThingDef>(d)), false);
            keeper.drafter.Drafted = true;
        }

        public override void Validate(Context c, string stage)
        {
            var b = ABBands.CompOf(c.Map);
            bool pass = b != null && b.bandCount == 4 && b.surfaceBand == 1 && c.Map.Biome.inVacuum;
            c.Check("orbit " + stage, pass);
            c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
        }
    }

    public override void Setup(Context ctx)
    {
        c = ctx;
        map = c.Map;
        bands = ABBands.CompOf(map);
        mid = bands.RectOfBand(bands.surfaceBand).CenterCell;
        foreach (int level in new[] { 2, 1, 0, -1 })
            foreach (var low in CellRect.CenteredOn(mid, 46, 40).Cells)
            {
                var x = Up(low, level);
                foreach (var t in x.GetThingList(map).ToList()) if (t.def.destroyable && t is not Pawn) t.Destroy();
                map.roofGrid.SetRoof(x, null);
                map.terrainGrid.SetTerrain(x, level == 0 ? TerrainDefOf.OrbitalPlatform : TerrainDefOf.Space);
            }
        foreach (var x in map.AllCells) map.fogGrid.Unfog(x);
        map.roofCollapseBuffer.Clear();
    }

    protected IntVec3 Up(IntVec3 ground, int level) => bands.Translate(ground, bands.surfaceBand + level);
    protected IntVec3 At(int x, int z, int level = 0) => Up(mid + new IntVec3(x, 0, z), level);
    private string T(IntVec3 x) => x.GetTerrain(map).defName;
    private int Level(IntVec3 x) => bands.BandOf(x) - bands.surfaceBand;

    protected void Room(CellRect r)
    {
        foreach (var x in r.EdgeCells) Build(ThingDefOf.Wall, x);
        foreach (var x in r.Cells) map.roofGrid.SetRoof(x, RoofDefOf.RoofConstructed);
    }

    private Thing Build(ThingDef def, IntVec3 x)
    {
        var t = ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Steel : null);
        t.SetFactionDirect(Faction.OfPlayer);
        return GenSpawn.Spawn(t, x, map);
    }

    protected IEnumerable<bool> Until(Func<bool> done, int frames = 2500)
    {
        for (int i = 0; i < frames && !done(); i++) yield return false;
    }

    private Pawn Keeper => map.mapPawns.FreeColonistsSpawned.First(p => p.Name.ToStringShort == "Keeper");

    private static ThingWithComps Steel(int n)
    {
        var t = ThingMaker.MakeThing(ThingDefOf.Steel);
        t.stackCount = n;
        return (ThingWithComps)t;
    }

    protected static ActiveTransporterInfo Cargo(int n)
    {
        var info = new ActiveTransporterInfo { openDelay = 30, leaveSlag = false };
        info.innerContainer.TryAdd(Steel(n));
        return info;
    }

    private static readonly System.Reflection.MethodInfo DropWithPermission =
        AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABPodDescent"), "MakeDropPodAt");

    private IEnumerable<bool> Pod(string name, IntVec3 aim, bool punch, int cargo, Func<IntVec3, bool> want)
    {
        DropWithPermission.Invoke(null, new object[] { aim, map, Cargo(cargo), null, punch });
        var at = map.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).Concat(map.listerThings.AllThings.OfType<DropPodIncoming>())
            .Select(t => t.Position).LastOrDefault();
        Thing Found() => map.listerThings.ThingsOfDef(ThingDefOf.Steel).FirstOrDefault(t => t.Spawned && t.stackCount == cargo);
        bool InFlight() => map.listerThings.AllThings.Any(t => t is DropPodIncoming or ActiveTransporter);
        foreach (var w in Until(() => Found() != null || !InFlight())) yield return w;
        var got = Found()?.Position ?? IntVec3.Invalid;
        c.Check(name, got.IsValid && want(got), new { aim = aim.ToString(), aimLevel = Level(aim), punch, pod = at.ToString(), cargo = got.ToString(),
            level = got.IsValid ? Level(got) : -99, terrain = got.IsValid ? T(got) : null });
        Found()?.Destroy();
    }

    private void Trace(string name, IntVec3 ground, bool punch, Func<ABSkyTraceResult, bool> want)
    {
        var r = ABSkyTrace.Column(map, bands, ground, punch);
        c.Check(name, want(r), new { punch, trace = r.ToString(), r.End, r.Band, above = T(Up(ground, 1)), top = T(Up(ground, 2)) });
    }

    protected virtual IEnumerable<bool> Script()
    {
        var room = CellRect.CenteredOn(At(-6, 8), 7, 7);
        var floored = CellRect.CenteredOn(At(4, 8), 7, 7);
        Room(room);
        Room(floored);
        foreach (var x in floored.ContractedBy(1).Cells) map.terrainGrid.SetTerrain(Up(x, 1), TerrainDefOf.MetalTile);
        var open = At(-17, 8);
        var wall = At(-17, 0);
        Build(ThingDefOf.Wall, wall);
        var thick = At(-17, -8);
        foreach (var x in CellRect.CenteredOn(thick, 1).Cells)
        {
            if (x != thick) GenSpawn.Spawn(ThingDefOf.Vacstone, x, map); // no rock in the cell the trace uses
            map.roofGrid.SetRoof(x, RoofDefOf.RoofRockThick);
        }
        for (int i = 0; i < 5; i++) yield return false;
        c.Check("the test plot is as intended", T(Up(open, 1)) == "Space" && T(Up(open, 2)) == "Space" && T(Up(wall, 1)) == "AB_WallTop"
            && ABBands.IsRooftop(Up(room.CenterCell, 1).GetTerrain(map)) && T(Up(floored.CenterCell, 1)) == "MetalTile"
            && T(open) == "OrbitalPlatform", new { roof = T(Up(room.CenterCell, 1)), wall = T(Up(wall, 1)), thick = T(Up(thick, 1)) });

        // Traces.
        foreach (bool punch in new[] { true, false })
        {
            Trace("trace: open column ends on the ground floor, punch " + punch, open, punch, r => r.End == ABSkyEnd.Ground);
            Trace("trace: an unroofed wall blocks, punch " + punch, wall, punch, r => r.End == ABSkyEnd.Blocked && r.Band == bands.surfaceBand + 1);
            Trace("trace: a thick roof is not crossed, punch " + punch, thick, punch, r => r.End != ABSkyEnd.Ground && r.Band == bands.surfaceBand + 1);
            Trace("trace: a floor on a rooftop is a surface, punch " + punch, floored.CenterCell, punch,
                r => r.End == ABSkyEnd.Surface && r.Band == bands.surfaceBand + 1);
        }
        Trace("trace: a bare rooftop stops a fall that can't punch", room.CenterCell, false, r => r.End == ABSkyEnd.Surface && r.Band == bands.surfaceBand + 1);
        Trace("trace: a fall that can punch goes through a bare rooftop", room.CenterCell, true, r => r.End == ABSkyEnd.Ground && r.Punches == 1);

        // Vanilla's drop checks over Space and platform.
        var voidCell = bands.RectOfBand(bands.surfaceBand).Cells.First(x => T(x) == "Space" && T(Up(x, 1)) == "Space" && T(Up(x, 2)) == "Space"
            && !x.Roofed(map));
        c.Check("ground-floor Space is still no drop spot", !DropCellFinder.CanPhysicallyDropInto(voidCell, map, true));
        c.Check("the platform under open Space is a drop spot", DropCellFinder.CanPhysicallyDropInto(open, map, true));
        c.Check("upper Space is no drop spot", !DropCellFinder.CanPhysicallyDropInto(Up(open, 2), map, true));

        // Real flights.
        foreach (var w in Pod("pod aimed at the top floor's Space lands on the ground floor", Up(open, 2), true, 41, x => Level(x) == 0 && x.InHorDistOf(open, 4))) yield return w;
        foreach (var w in Pod("pod aimed at the first floor's Space lands on the ground floor", Up(open, 1), true, 42, x => Level(x) == 0 && x.InHorDistOf(open, 4))) yield return w;
        foreach (var w in Pod("pod that can't punch lands on the rooftop", Up(room.CenterCell, 2), false, 43, x => Level(x) == 1 && x.InHorDistOf(Up(room.CenterCell, 1), 4))) yield return w;
        c.Check("the room keeps its roof", room.Cells.All(x => x.Roofed(map)));
        foreach (var w in Pod("pod lands on a finished upper floor", Up(floored.CenterCell, 2), true, 44, x => Level(x) == 1 && x.InHorDistOf(Up(floored.CenterCell, 1), 4))) yield return w;
        var chunk = ThingMaker.MakeThing(ThingDefOf.ShipChunk);
        var chunkFall = SkyfallerMaker.SpawnSkyfaller(ThingDefOf.ShipChunkIncoming, chunk, open, map).Position;
        foreach (var w in Until(() => chunk.Spawned)) yield return w;
        c.Check("a ship chunk aimed under open Space lands there", chunkFall == open && chunk.Spawned && Level(chunk.Position) == 0,
            new { aim = open.ToString(), flight = chunkFall.ToString(), chunk = chunk.Position.ToString(), chunk.Spawned });
        if (chunk.Spawned) chunk.Destroy();
        // The ground rule for a raw spawn on open air: kept where asked, except shuttles, which take the end of the fall.
        var raw = SkyfallerMaker.SpawnSkyfaller(ThingDefOf.ShipChunkIncoming, ThingMaker.MakeThing(ThingDefOf.ShipChunk), Up(open, 2), map);
        c.Check("a raw ship chunk spawn in upper Space is kept, as on AB_OpenAir", raw.Position == Up(open, 2), new { at = raw.Position.ToString() });
        raw.Destroy();
        c.Check("a clear fall through upper Space ends on the ground floor", ABSkyLanding.FallEnd(map, bands, Up(open, 2), true) == open);

        foreach (var name in new[] { "ShipChunkDrop", "MeteoriteImpact" })
        {
            var before = map.listerThings.AllThings.OfType<Skyfaller>().ToHashSet();
            bool ran = c.Def<IncidentDef>(name).Worker.TryExecute(new IncidentParms { target = map, forced = true });
            var falls = map.listerThings.AllThings.OfType<Skyfaller>().Where(t => !before.Contains(t)).ToList();
            c.Check(name + " lands on real ground", ran && falls.Count > 0 && falls.All(t => t.Position.Walkable(map) && T(t.Position) != "Space"),
                new { ran, falls = falls.Select(t => t.Position + " " + T(t.Position)).ToArray() });
            foreach (var t in falls) t.Destroy();
        }
        int found = 0, wrong = 0;
        for (int i = 0; i < 200; i++)
            if (CellFinderLoose.TryFindSkyfallerCell(ThingDefOf.ShipChunkIncoming, map, TerrainAffordanceDefOf.Walkable, out var x, 10, open, 12))
            {
                found++;
                if (Level(x) < 0 || T(x) == "Space") wrong++;
            }
        c.Check("the skyfaller search finds real ground near the open column", found == 200 && wrong == 0, new { found, wrong });

        int upperVoid = 0, below = 0, invalid = 0, spots = 400;
        for (int i = 0; i < spots; i++)
        {
            var x = DropCellFinder.RandomDropSpot(map);
            if (!x.IsValid) invalid++;
            else if (Level(x) < 0) below++;
            else if (T(x) == "Space") upperVoid++;
        }
        c.Check("random drop spots are real cells", upperVoid + below + invalid == 0, new { spots, upperVoid, below, invalid });

        // Random cells.
        foreach (bool edge in new[] { false, true })
        {
            var space = new int[4];
            var all = new int[4];
            for (int i = 0; i < 20000; i++)
            {
                var x = edge ? CellFinder.RandomNotEdgeCell(5, map) : CellFinder.RandomCell(map);
                int b = bands.BandOf(x);
                all[b]++;
                if (T(x) == "Space") space[b]++;
            }
            var area = bands.RectOfBand(1).ContractedBy(edge ? 5 : 0);
            float share = area.Cells.Count(x => T(x) == "Space") / (float)area.Area, picked = space[1] / (float)all[1];
            var row = new { all, space, share, picked };
            c.Check((edge ? "RandomNotEdgeCell" : "RandomCell") + " never gives Space on a floor above the ground", space[2] + space[3] == 0, row);
            c.Check((edge ? "RandomNotEdgeCell" : "RandomCell") + " keeps vanilla's ground-floor and basement Space", Mathf.Abs(share - picked) < .03f && space[0] > 0, row);
        }

        // Things spawned over Space.
        Thing Rest(string name, Thing t, IntVec3 at, Func<IntVec3, bool> want, string expect)
        {
            GenSpawn.Spawn(t, at, map);
            c.Check(name, t.Spawned && want(t.Position), new { asked = at.ToString(), got = t.Position.ToString(), level = Level(t.Position), expect });
            t.Destroy();
            return t;
        }
        Rest("an item spawned in upper Space falls to the ground floor", Steel(45), Up(open, 1), x => x == open, "ground cell");
        Rest("a table spawned in upper Space falls to the ground floor", ThingMaker.MakeThing(c.Def<ThingDef>("Table1x2c"), ThingDefOf.Steel), Up(open, 2), x => x == open, "ground cell");
        Rest("an item spawned in ground-floor Space stays, as in vanilla", Steel(46), voidCell, x => x == voidCell, "same cell");
        Rest("an item spawned in basement Space stays", Steel(47), Up(open, -1), x => x == Up(open, -1), "same cell");
        GravshipPlacementUtility.placingGravship = true;
        try { Rest("the same while a gravship is placed", Steel(48), Up(open, 1), x => x == open, "ground cell"); }
        finally { GravshipPlacementUtility.placingGravship = false; }

        // Wall attachments: the only buildings vanilla lets you place over Space.
        var worker = Keeper;
        var support = new IntVec3(room.minX, 0, room.CenterCell.z);
        var upperWall = Up(support, 1);
        Build(ThingDefOf.Wall, upperWall);
        var side = upperWall + IntVec3.West;
        foreach (var name in new[] { "WallLamp", "TorchWallLamp", "OxygenPump" })
        {
            var def = c.Def<ThingDef>(name);
            var allowed = GenConstruct.CanPlaceBlueprintAt(def, side, Rot4.East, map);
            var steps = new List<string>();
            Thing done = null;
            if (allowed.Accepted)
            {
                var plan = GenConstruct.PlaceBlueprintForBuild(def, side, map, Rot4.East, Faction.OfPlayer, null);
                steps.Add(plan.Position.ToString());
                plan.TryReplaceWithSolidThing(worker, out var solid, out _);
                steps.Add(solid.Position.ToString());
                ((Frame)solid).CompleteConstruction(worker);
                done = map.listerThings.ThingsOfDef(def).FirstOrDefault();
                steps.Add(done?.Position.ToString());
            }
            c.Check(name + " can be built on a wall beside upper Space", T(side) == "Space" && allowed.Accepted && steps.All(x => x == side.ToString()),
                new { side = side.ToString(), allowed.Accepted, allowed.Reason, steps });
            done?.Destroy();
        }

        // Not checked: what the unchanged ground rule does with the same lamp beside AB_OpenAir.
        map.terrainGrid.SetTerrain(side, ABDefOf.AB_OpenAir);
        var lampDef = c.Def<ThingDef>("WallLamp");
        bool airAllowed = GenConstruct.CanPlaceBlueprintAt(lampDef, side, Rot4.East, map).Accepted;
        var lamp = GenSpawn.Spawn(ThingMaker.MakeThing(lampDef), side, map, Rot4.East);
        c.Event("wall lamp beside AB_OpenAir", new { airAllowed, asked = side.ToString(), got = lamp.Position.ToString() });
        lamp.Destroy();
        map.terrainGrid.SetTerrain(side, TerrainDefOf.Space);

        // Bridges and substructure, through blueprint and frame.
        var engine = Build(ThingDefOf.GravEngine, At(8, -8));
        var bridge = c.Def<TerrainDef>("HeavyBridge");
        for (int i = 0; i < 5; i++) yield return false;
        var plots = new List<(string name, IntVec3 at)> { ("the ground floor", At(14, -8)), ("the first upper floor", At(14, -8, 1)), ("the second upper floor", At(14, -8, 2)) };
        map.terrainGrid.SetTerrain(plots[0].at, TerrainDefOf.Space);
        foreach (var (name, at) in plots)
        {
            foreach (var def in new[] { bridge, TerrainDefOf.Substructure })
            {
                string label = def.defName + " over Space on " + name;
                var allowed = GenConstruct.CanPlaceBlueprintAt(def, at, Rot4.North, map);
                c.Check(label + " can be ordered", T(at) == "Space" && allowed.Accepted, new { allowed.Accepted, allowed.Reason, terrain = T(at) });
                var plan = GenConstruct.PlaceBlueprintForBuild(def, at, map, Rot4.North, Faction.OfPlayer, null);
                bool planned = plan.Position == at;
                plan.TryReplaceWithSolidThing(worker, out var solid, out _);
                bool framed = solid.Position == at;
                ((Frame)solid).CompleteConstruction(worker);
                c.Check(label + " is finished in place", planned && framed && map.terrainGrid.FoundationAt(at) == def,
                    new { planned, framed, foundation = map.terrainGrid.FoundationAt(at)?.defName, terrain = T(at) });
                map.terrainGrid.RemoveFoundation(at, false);
                map.terrainGrid.SetTerrain(at, TerrainDefOf.Space);
            }
        }
        engine.Destroy();

        // A colonist finishes a bridge frame over upper Space.
        var stand = Up(room.CenterCell, 1);
        var target = Up(new IntVec3(room.maxX + 1, 0, room.CenterCell.z), 1);
        worker.skills.GetSkill(SkillDefOf.Construction).Level = 20;
        worker.Position = stand;
        worker.Notify_Teleported();
        var order = GenConstruct.PlaceBlueprintForBuild(bridge, target, map, Rot4.North, Faction.OfPlayer, null);
        order.TryReplaceWithSolidThing(worker, out var made, out _);
        var frame = (Frame)made;
        frame.resourceContainer.TryAdd(Steel(14));
        frame.workDone = 2300;
        worker.drafter.Drafted = false;
        bool taken = worker.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.FinishFrame, frame));
        foreach (var w in Until(() => map.terrainGrid.FoundationAt(target) == bridge, 4000)) yield return w;
        c.Check("a colonist finishes a heavy bridge over upper Space", taken && map.terrainGrid.FoundationAt(target) == bridge,
            new { taken, at = worker.Position.ToString(), foundation = map.terrainGrid.FoundationAt(target)?.defName });
        worker.drafter.Drafted = true;
    }

    public override bool AdvanceNative(Context ctx)
    {
        run ??= Script().GetEnumerator();
        if (run.MoveNext()) return false;
        finished = true;
        return true;
    }

    public override void Assert(Context ctx) => ctx.Check("script finished", finished);
}

public sealed class OrbitalFallsFilm : OrbitalFalls
{
    public override string Id => "aasb.orbital-falls.film";

    protected override IEnumerable<bool> Script()
    {
        Room(CellRect.CenteredOn(At(-6, 0), 7, 7));
        var ground = At(3, 0);
        var top = Up(ground, 2);
        Current.Game.CurrentMap = map;
        ABBandView.SetBand(map, bands.BandOf(top), false);
        for (int i = 0; i < 40; i++)
        {
            Find.CameraDriver.SetRootPosAndSize(top.ToVector3Shifted(), 13f);
            Find.UIRoot.screenshotMode.Active = true;
            yield return false;
        }
        var folder = Path.Combine(c.Output, "film");
        Directory.CreateDirectory(folder);
        DropPodUtility.MakeDropPodAt(top, map, Cargo(41));
        Skyfaller Pod() => map.listerThings.AllThings.OfType<DropPodIncoming>().FirstOrDefault();
        var log = new List<string>();
        int landed = -1;
        for (int i = 0; i < 900 && (landed < 0 || i < landed + 90); i++)
        {
            var pod = Pod();
            if (pod == null && landed < 0) landed = i;
            var name = $"f{i:D4}.png";
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, name));
            log.Add($"{name} {Time.realtimeSinceStartup:F4} {pod?.Position.ToString() ?? "landed"}");
            yield return false;
        }
        File.WriteAllLines(Path.Combine(c.Output, "film.txt"), log);
        var cargo = map.listerThings.ThingsOfDef(ThingDefOf.Steel).FirstOrDefault(t => t.stackCount == 41);
        var opened = map.listerThings.AllThings.OfType<ActiveTransporter>().FirstOrDefault();
        var end = cargo ?? (Thing)opened;
        c.Check("the pod is on the ground floor", end != null && bands.BandOf(end.Position) == bands.surfaceBand, new { at = end?.Position.ToString() });
        for (int i = 0; i < 20; i++) yield return false;
        Find.UIRoot.screenshotMode.Active = false;
    }
}
