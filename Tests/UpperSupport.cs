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

// Issues #360 and #363: what holds up an upper floor cell when the roof below it changes. Standalone rwtf adapter,
// needs Odyssey. Terrain, roofs and buildings are placed directly; pawns walk.
//
//   aasb.upper-support.orbit    A generated asteroid with a basement and two upper floors.
//   aasb.upper-support.ground   The same checks on a flat desert map.
//   aasb.upper-support.film     --rendered only, in orbit: screenshots before and after the roofs go.
public abstract class UpperSupport : Rwtf.Scenario
{
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "ludeon.rimworld.odyssey" };
    public override string ProgressionMode => "native-frames-v1";
    protected abstract bool Orbit { get; }
    public override FixtureProvider Fixture => new SupportFixture(Orbit);

    protected Context c;
    protected Map map;
    protected ABBandMap bands;
    protected IntVec3 mid;
    private IEnumerator<bool> run;
    private bool finished;
    private static IntVec3 reloadCell;

    private static void Layout(IntVec3 size, ref object __result)
    {
        __result = Activator.CreateInstance(AccessTools.TypeByName("AsAboveSoBelow.ABBandPlan"),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            null, new object[] { size.x, size.z, 4, 1 }, null);
    }

    private sealed class SupportFixture : FixtureProvider
    {
        private readonly bool orbit;
        public SupportFixture(bool orbit) => this.orbit = orbit;

        public override FixtureContract Contract => new()
        {
            Id = "upper-support", Version = "1", Intent = "generated map with a basement and two floors above", HorizonTicks = 10000,
            Capabilities = new[] { "generated-map", "environment", "save-reload" },
            Interventions = new[] { "floor-count-forced", "storyteller-disabled", "random-diseases-disabled", "random-mental-states-disabled",
                "setup-pawn-world-retirement", "controlled-test-plots" },
            Invariants = new Dictionary<string, double> { { "bands", 4 } }
        };

        public override void Setup(Context c)
        {
            var h = new Harmony("aasb.tests.upper-support");
            h.Patch(AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABBandedGeneration"), "LayoutFor"),
                postfix: new HarmonyMethod(typeof(UpperSupport), nameof(Layout)));
            PlanetTile tile;
            MapParent parent;
            if (orbit)
            {
                var layer = Find.WorldGrid.Orbit;
                tile = Enumerable.Range(0, layer.TilesCount).Select(i => new PlanetTile(i, layer)).First(t => !Find.WorldObjects.AnyWorldObjectAt(t));
                var asteroid = (SpaceMapParent)WorldObjectMaker.MakeWorldObject(c.Def<WorldObjectDef>("AsteroidBasic"));
                asteroid.Tile = tile;
                asteroid.Name = "Kestrel";
                asteroid.preciousResource = c.Def<ThingDef>("MineableGold");
                Find.WorldObjects.Add(parent = asteroid);
            }
            else
            {
                tile = Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i)).First(t =>
                    t.Tile.PrimaryBiome == BiomeDefOf.Desert && t.Tile.hilliness == Hilliness.Flat && !Find.WorldObjects.AnyMapParentAt(t));
                parent = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
            }
            Current.Game.CurrentMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), parent.def);
            h.UnpatchAll(h.Id);
            c.Rebind(false);
            var mine = c.Map;
            foreach (var other in Find.Maps.Where(m => m != mine).ToList()) Current.Game.DeinitAndRemoveMap(other, false);
            Current.Game.CurrentMap = mine;
            c.Rebind(false);
            c.ConfigureEnvironment(new EnvironmentPolicy { Storyteller = false, RandomDiseases = false, RandomMentalStates = false, SuppressWildlife = true });
            foreach (var pawn in mine.mapPawns.AllPawnsSpawned.ToList())
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
                pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            }
            // Vanilla removes a space map with no colonists on it.
            var bands = ABBands.CompOf(mine);
            var pad = bands.RectOfBand(bands.surfaceBand).CenterCell + new IntVec3(21, 0, 17);
            foreach (var t in pad.GetThingList(mine).ToList()) if (t.def.destroyable) t.Destroy();
            mine.terrainGrid.SetTerrain(pad, orbit ? TerrainDefOf.OrbitalPlatform : TerrainDefOf.Sand);
            var keeper = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            keeper.Name = new NameSingle("Keeper");
            GenSpawn.Spawn(keeper, pad, mine);
            foreach (var d in new[] { "Apparel_Vacsuit", "Apparel_VacsuitHelmet" })
                keeper.apparel.Wear((Apparel)ThingMaker.MakeThing(c.Def<ThingDef>(d)), false);
            keeper.drafter.Drafted = true;
        }

        public override void Validate(Context c, string stage)
        {
            var b = ABBands.CompOf(c.Map);
            bool pass = b != null && b.bandCount == 4 && b.surfaceBand == 1 && c.Map.Biome.inVacuum == orbit;
            c.Check("map " + stage, pass);
            c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
        }
    }

    private void Bind(Context ctx)
    {
        c = ctx;
        map = c.Map;
        bands = ABBands.CompOf(map);
        mid = bands.RectOfBand(bands.surfaceBand).CenterCell;
    }

    public override void Setup(Context ctx)
    {
        Bind(ctx);
        foreach (int level in new[] { 2, 1, 0, -1 })
            foreach (var low in CellRect.CenteredOn(mid, 46, 40).Cells)
            {
                var x = bands.Translate(low, bands.surfaceBand + level);
                // Roofs first: rock mined under a thick roof leaves a mountain top that stays.
                map.roofGrid.SetRoof(x, null);
                foreach (var t in x.GetThingList(map).ToList()) if (t.def.destroyable && t is not Pawn) t.Destroy();
                if (level > 0) map.terrainGrid.SetTerrain(x, Open);
                else if (level == 0) map.terrainGrid.SetTerrain(x, Orbit ? TerrainDefOf.OrbitalPlatform : TerrainDefOf.Sand);
            }
        foreach (var x in map.AllCells) map.fogGrid.Unfog(x);
        map.roofCollapseBuffer.Clear();
    }

    protected TerrainDef Open => Orbit ? TerrainDefOf.Space : ABDefOf.AB_OpenAir;
    protected TerrainGrid Grid => map.terrainGrid;
    protected IntVec3 At(int x, int z, int level = 0) => bands.Translate(mid + new IntVec3(x, 0, z), bands.surfaceBand + level);
    protected IntVec3 Below(IntVec3 x) => bands.Translate(x, bands.BandOf(x) - 1);
    protected void Roof(IntVec3 upper, bool on) => map.roofGrid.SetRoof(Below(upper), on ? RoofDefOf.RoofConstructed : null);
    protected Pawn Keeper => map.mapPawns.FreeColonistsSpawned.First(p => p.Name.ToStringShort == "Keeper");
    protected bool IsOpen(IntVec3 x) => Grid.TerrainAt(x) == Open && Grid.UnderTerrainAt(x) == null && Grid.FoundationAt(x) == null;
    private object Layers(IntVec3 x) => new { cell = x.ToString(), top = Grid.TerrainAt(x).defName, under = Grid.UnderTerrainAt(x)?.defName,
        foundation = Grid.FoundationAt(x)?.defName, stored = Grid.BaseTerrainAt(x).defName, roofBelow = Below(x).GetRoof(map)?.defName };

    protected Thing Build(ThingDef def, IntVec3 x, Rot4 rot = default)
    {
        var t = ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Steel : null);
        t.SetFactionDirect(Faction.OfPlayer);
        return GenSpawn.Spawn(t, x, map, rot);
    }

    protected IEnumerable<bool> Until(Func<bool> done, int frames = 2500)
    {
        for (int i = 0; i < frames && !done(); i++) yield return false;
    }

    protected static IEnumerable<bool> Ticks(int n)
    {
        int end = Find.TickManager.TicksGame + n;
        while (Find.TickManager.TicksGame < end) yield return false;
    }

    protected void Place(Pawn p, IntVec3 x)
    {
        p.Position = x;
        p.Notify_Teleported();
    }

    protected static void Walk(Pawn p, IntVec3 to) => p.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Goto, to), JobCondition.InterruptForced);

    private int Refunds() => map.listerThings.ThingsOfDef(ThingDefOf.Cloth).Sum(t => t.stackCount);

    // Carpet on, or nothing on, one kind of foundation.
    private void Foundation(TerrainDef foundation, bool finish, int x, int z)
    {
        string label = foundation.defName + (finish ? " with carpet" : " bare");
        var carpet = c.Def<TerrainDef>("CarpetRed");
        TerrainDef top = finish ? carpet : foundation;
        int refunds = Refunds();
        bool Holds(IntVec3 a, bool roofed) => Grid.TerrainAt(a) == top && Grid.FoundationAt(a) == foundation
            && (roofed ? ABBands.IsRooftop(Grid.BaseTerrainAt(a)) : Grid.BaseTerrainAt(a) == Open);

        var first = At(x, z, 1);
        Grid.SetFoundation(first, foundation);
        if (finish) Grid.SetTerrain(first, carpet);
        c.Check(label + ": built over the opening", Holds(first, false), Layers(first));
        FilthMaker.TryMakeFilth(first, map, ThingDefOf.Filth_Dirt);
        int filth = first.GetThingList(map).Count(t => t is Filth);
        Roof(first, true);
        c.Check(label + ": a roof built below changes only the layer beneath", Holds(first, true), Layers(first));
        Roof(first, false);
        c.Check(label + ": stays when that roof goes", Holds(first, false), Layers(first));
        c.Check(label + ": dirt on it stays", filth > 0 && first.GetThingList(map).Count(t => t is Filth) == filth, new { filth });

        var second = At(x, z - 2, 1);
        Roof(second, true);
        Grid.SetFoundation(second, foundation);
        if (finish) Grid.SetTerrain(second, carpet);
        Roof(second, false);
        c.Check(label + ": built over a rooftop, stays when the roof goes", Holds(second, false), Layers(second));
        c.Check(label + ": nothing refunded", Refunds() == refunds, new { refunds, now = Refunds() });

        // Vanilla's own order: the finish goes first, then the foundation.
        Grid.Notify_FoundationDestroyed(first);
        c.Check(label + ": removed over nothing, leaves the opening", IsOpen(first), Layers(first));
        Grid.Notify_FoundationDestroyed(second);
        c.Check(label + ": removed over a roof that has gone, leaves the opening", IsOpen(second), Layers(second));

        var third = At(x, z - 4, 1);
        Grid.SetFoundation(third, foundation);
        if (finish) Grid.SetTerrain(third, carpet);
        Roof(third, true);
        Grid.Notify_FoundationDestroyed(third);
        c.Check(label + ": removed over a roof, shows the rooftop", Grid.TerrainAt(third) == ABDefOf.AB_RoofSurface && Grid.FoundationAt(third) == null, Layers(third));
        Roof(third, false);
        c.Check(label + ": and that rooftop goes with its roof", IsOpen(third), Layers(third));
    }

    protected virtual IEnumerable<bool> Script()
    {
        var kinds = new[] { c.Def<TerrainDef>("Bridge"), c.Def<TerrainDef>("HeavyBridge"), TerrainDefOf.Substructure };
        for (int i = 0; i < kinds.Length; i++)
        {
            Foundation(kinds[i], true, -20 + 4 * i, 16);
            Foundation(kinds[i], false, -18 + 4 * i, 16);
        }

        // Vanilla asks the hidden layer whether a foundation still holds up a building.
        var stool = At(-6, 16, 1);
        Grid.SetFoundation(stool, kinds[1]);
        Build(c.Def<ThingDef>("Stool"), stool);
        c.Check("a bridge under a stool over nothing can't be removed", WorkGiver_ConstructRemoveFoundation.AnyBuildingBlockingFoundationRemoval(stool, map), Layers(stool));
        Roof(stool, true);
        c.Check("over a roof it can", !WorkGiver_ConstructRemoveFoundation.AnyBuildingBlockingFoundationRemoval(stool, map), Layers(stool));
        var blocker = AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABRoofRemoval"), "Blocker");
        c.Check("a roof under a bridge can be removed", blocker.Invoke(null, new object[] { map, Below(stool) }) == null);
        Roof(stool, false);
        c.Check("and the building doesn't hold the layer back", WorkGiver_ConstructRemoveFoundation.AnyBuildingBlockingFoundationRemoval(stool, map), Layers(stool));

        // A pawn, a conduit and a wall on plain rooftops.
        var strip = Enumerable.Range(0, 7).Select(i => At(-20 + i, 6, 1)).ToList();
        foreach (var x in strip) Roof(x, true);
        var keeper = Keeper;
        // Vanilla moves a pawn off an unwalkable cell when it next walks.
        var deck1 = strip[0] + IntVec3.West;
        Roof(deck1, true);
        Grid.SetFoundation(deck1, kinds[2]);
        Place(keeper, deck1);
        Roof(deck1, false);
        Grid.RemoveFoundation(deck1, false);
        c.Check("a foundation removed under a pawn leaves the opening", IsOpen(deck1), Layers(deck1));
        Walk(keeper, strip[3]); // ends with the move to the next walkable cell
        foreach (var w in Ticks(5)) yield return w;
        c.Check("the pawn is moved to the rooftop beside it", keeper.Position == strip[0], new { at = keeper.Position.ToString() });
        Walk(keeper, strip[3]);
        foreach (var w in Until(() => keeper.Position == strip[3])) yield return w;
        c.Check("and the pawn can walk off", keeper.Spawned && keeper.Position == strip[3], new { at = keeper.Position.ToString() });
        Place(keeper, strip[0]);
        c.Check("a player's roof removal is still refused under a pawn", blocker.Invoke(null, new object[] { map, Below(strip[0]) }) != null);
        Roof(strip[0], false);
        foreach (var w in Ticks(90)) yield return w;
        c.Check("the rooftop stays under a pawn", keeper.Position == strip[0] && ABBands.IsRooftop(Grid.TerrainAt(strip[0])), Layers(strip[0]));
        Walk(keeper, strip[6]);
        foreach (var w in Until(() => keeper.Position == strip[6])) yield return w;
        foreach (var w in Ticks(60)) yield return w;
        c.Check("the cell opens after the pawn walks off", keeper.Position == strip[6] && IsOpen(strip[0]), Layers(strip[0]));
        c.Check("its neighbours stay", strip.Skip(1).All(x => ABBands.IsRooftop(Grid.TerrainAt(x))));

        foreach (var (def, x) in new[] { (ThingDefOf.PowerConduit, At(-10, 6, 1)), (ThingDefOf.Wall, At(-7, 6, 1)) })
        {
            Roof(x, true);
            var thing = Build(def, x);
            Roof(x, false);
            foreach (var w in Ticks(60)) yield return w;
            c.Check("the rooftop stays under a " + def.defName, ABBands.IsRooftop(Grid.TerrainAt(x)), Layers(x));
            thing.Destroy(DestroyMode.Deconstruct);
            foreach (var w in Ticks(60)) yield return w;
            c.Check("the cell opens once the " + def.defName + " is gone", IsOpen(x), Layers(x));
        }
        var rebuilt = At(-4, 6, 1);
        Roof(rebuilt, true);
        var kept = Build(ThingDefOf.PowerConduit, rebuilt);
        Roof(rebuilt, false);
        Roof(rebuilt, true);
        kept.Destroy();
        foreach (var w in Ticks(60)) yield return w;
        c.Check("a rooftop whose roof was built again stays", ABBands.IsRooftop(Grid.TerrainAt(rebuilt)), Layers(rebuilt));

        // Stairs: the roof goes first, then either end.
        foreach (bool lower in new[] { true, false })
        {
            var corner = At(lower ? -20 : -12, -3);
            var area = CellRect.CenteredOn(corner, 2);
            foreach (var x in area.Cells) map.roofGrid.SetRoof(x, RoofDefOf.RoofConstructed);
            var stairs = (Building_ABStairs2)Build(c.Def<ThingDef>("AB2_StairsUp"), corner, Rot4.North);
            var far = stairs.Counterparts.FirstOrDefault();
            c.Check("stairs connect", far != null && far.Spawned);
            if (far == null) continue;
            var foot = far.OccupiedRect().Cells.ToList();
            foreach (var x in area.Cells) map.roofGrid.SetRoof(x, null);
            foreach (var w in Ticks(60)) yield return w;
            c.Check("the landing stays while the stairs stand", far.Spawned && foot.All(x => ABBands.IsRooftop(Grid.TerrainAt(x))), Layers(foot[0]));
            (lower ? stairs : far).Destroy(DestroyMode.Deconstruct);
            foreach (var w in Ticks(60)) yield return w;
            var left = area.Cells.Select(x => bands.Translate(x, bands.surfaceBand + 1)).Where(x => !IsOpen(x)).ToList();
            c.Check("no floating cells after removing the " + (lower ? "lower" : "upper") + " end", !stairs.Spawned && !far.Spawned && left.Count == 0,
                new { left = left.Select(x => x + " " + Grid.TerrainAt(x).defName).ToArray() });
        }

        // An upper room with its own ceiling keeps its floor (#371).
        var room = CellRect.CenteredOn(At(8, 8, 1), 3);
        foreach (var x in room.Cells) Roof(x, true);
        foreach (var x in room.EdgeCells) Build(ThingDefOf.Wall, x);
        foreach (var x in room.Cells) map.roofGrid.SetRoof(x, RoofDefOf.RoofConstructed);
        var inside = Build(ThingDefOf.PowerConduit, room.CenterCell);
        var deck = room.CenterCell + IntVec3.East;
        Grid.SetFoundation(deck, kinds[1]);
        foreach (var x in room.Cells) Roof(x, false);
        inside.Destroy();
        Grid.RemoveFoundation(deck, false);
        foreach (var w in Ticks(90)) yield return w;
        c.Check("a room with its own ceiling keeps its floor", room.Cells.All(x => ABBands.IsRooftop(Grid.TerrainAt(x))),
            new { terrain = room.Cells.GroupBy(x => Grid.TerrainAt(x).defName).Select(g => g.Key + " " + g.Count()).ToArray() });

        // Left standing for the save.
        reloadCell = strip[6];
        Roof(reloadCell, false);
        foreach (var w in Ticks(60)) yield return w;
        c.Check("the last cell stays under the pawn before the save", keeper.Position == reloadCell && ABBands.IsRooftop(Grid.TerrainAt(reloadCell)), Layers(reloadCell));
    }

    public override bool AdvanceNative(Context ctx)
    {
        run ??= Script().GetEnumerator();
        if (run.MoveNext()) return false;
        finished = true;
        return true;
    }

    public override void Assert(Context ctx) => ctx.Check("script finished", finished);

    public override void AfterReload(Context ctx)
    {
        Bind(ctx);
        var keeper = Keeper;
        c.Check("after loading, the cell is still under the pawn", keeper.Position == reloadCell && ABBands.IsRooftop(Grid.TerrainAt(reloadCell)), Layers(reloadCell));
        var to = reloadCell + IntVec3.West * 3;
        Walk(keeper, to);
        for (int i = 0; i < 900 && keeper.Position != to; i++) Find.TickManager.DoSingleTick();
        for (int i = 0; i < 60; i++) Find.TickManager.DoSingleTick();
        c.Check("after loading, the cell opens once the pawn walks off", keeper.Position == to && IsOpen(reloadCell),
            new { at = keeper.Position.ToString(), layers = Layers(reloadCell) });
    }
}

public sealed class UpperSupportOrbit : UpperSupport
{
    public override string Id => "aasb.upper-support.orbit";
    protected override bool Orbit => true;
}

public sealed class UpperSupportGround : UpperSupport
{
    public override string Id => "aasb.upper-support.ground";
    protected override bool Orbit => false;
}

public sealed class UpperSupportFilm : UpperSupport
{
    public override string Id => "aasb.upper-support.film";
    protected override bool Orbit => true;

    private IEnumerable<bool> Shot(string name, IntVec3 centre)
    {
        ABBandView.SetBand(map, bands.BandOf(centre), false);
        for (int i = 0; i < 60; i++)
        {
            Find.CameraDriver.SetRootPosAndSize(centre.ToVector3Shifted(), 11f);
            Find.UIRoot.screenshotMode.Active = true;
            yield return false;
        }
        ScreenCapture.CaptureScreenshot(Path.Combine(c.Output, name + ".png"));
        for (int i = 0; i < 10; i++) yield return false;
        Find.UIRoot.screenshotMode.Active = false;
    }

    protected override IEnumerable<bool> Script()
    {
        Current.Game.CurrentMap = map;
        var centre = At(0, 0, 1);
        var bridge = CellRect.CenteredOn(At(-7, 0, 1), 3);
        foreach (var x in bridge.Cells)
        {
            Grid.SetFoundation(x, c.Def<TerrainDef>("HeavyBridge"));
            Grid.SetTerrain(x, c.Def<TerrainDef>("CarpetRed"));
            Roof(x, true);
        }
        var shelf = new CellRect(At(1, 0, 1).x, At(1, 0, 1).z - 2, 9, 5);
        foreach (var x in shelf.Cells) Roof(x, true);
        var keeper = Keeper;
        var stand = new IntVec3(shelf.minX, 0, shelf.CenterCell.z);
        Place(keeper, stand);
        foreach (var w in Shot("1-roofs", centre)) yield return w;
        foreach (var x in bridge.Cells) Roof(x, false);
        // The pawn's own cell goes first, and its way out once it has walked it.
        var end = new IntVec3(shelf.maxX, 0, stand.z);
        var gone = shelf.Cells.Where(x => x.x < shelf.minX + 3).ToList();
        foreach (var x in gone.Where(x => x == stand || x.z != stand.z)) Roof(x, false);
        Walk(keeper, end);
        foreach (var w in Until(() => keeper.Position == end, 4000)) yield return w;
        foreach (var x in gone.Where(x => x != stand && x.z == stand.z)) Roof(x, false);
        foreach (var w in Ticks(60)) yield return w;
        foreach (var w in Shot("2-roofs-gone", centre)) yield return w;
        c.Check("the carpet stays", bridge.Cells.All(x => Grid.TerrainAt(x).defName == "CarpetRed"));
        c.Check("the cell the pawn left is open", keeper.Position == end && IsOpen(stand));
    }

    public override void AfterReload(Context ctx) { }
}
