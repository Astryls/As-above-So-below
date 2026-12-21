using System;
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

// Rendered RWTF native-frames-v1.
public sealed class GravshipMembership : Rwtf.Scenario
{
    public override string Id => "floors.gravship.membership";
    public override string Intent => "Check native deck membership, field and cutoff across bands";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "ludeon.rimworld.odyssey", "astryl.AsAboveSoBelow2" };
    public override string ProgressionMode => "native-frames-v1";
    public override FixtureProvider Fixture => new HomeFixture();

    internal sealed class HomeFixture(int upper = 3) : FixtureProvider
    {
        public override FixtureContract Contract => new()
        {
            Id = "foundation-0", Intent = "generated desert functional fixture", HorizonTicks = 10000,
            Capabilities = new[] { "generated-map", "named-subjects", "environment", "save-reload" },
            Interventions = new[] { "storyteller-disabled", "random-diseases-disabled", "random-mental-states-disabled",
                "fixed-weather-temperature", "setup-pawn-world-retirement", "ambient-wildlife-disabled" },
            Invariants = new Dictionary<string, double> { { "population", 0 }, { "mapSize", 100 }, { "outdoorC", 21 } }
        };

        public override void Setup(Context c)
        {
            ABMod.Settings.upperLevels = upper;
            ABMod.Settings.lowerLevels = 1;
            PlanetTile tile = Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i))
                .First(t => t.Tile.PrimaryBiome == BiomeDefOf.Desert && t.Tile.hilliness == Hilliness.Flat
                    && !Find.WorldObjects.AnyMapParentAt(t));
            var parent = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
            Current.Game.CurrentMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), parent.def);
            c.Rebind(false);
            foreach (var placeholder in Find.Maps.Where(map => map != c.Map).ToList())
                Current.Game.DeinitAndRemoveMap(placeholder, false);
            c.ConfigureEnvironment(new EnvironmentPolicy
            {
                Weather = "Clear", OutdoorC = 21, Storyteller = false, RandomDiseases = false,
                RandomMentalStates = false, SuppressWildlife = true
            });
            var map = c.Map;
            foreach (var pawn in map.mapPawns.AllPawnsSpawned.ToList())
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
                pawn.ownership?.UnclaimAll();
                pawn.jobs?.StopAll();
                pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            }

            var center = ABBands.CompOf(map).RectOfBand(1).CenterCell;
            // Generated rock can reach above a flat desert tile. Clear all
            // tested bands before introducing one barrier at a time.
            for (int level = 0; level <= upper; level++)
            foreach (var cell in CellRect.CenteredOn(ABBands.CompOf(map).Translate(center, level + 1), 21).Cells)
            {
                foreach (var thing in cell.GetThingList(map).ToList())
                    if (thing.def.destroyable) thing.Destroy();
                map.roofGrid.SetRoof(cell, null);
                map.terrainGrid.SetTerrain(cell, level == 0 ? TerrainDefOf.Sand : ABDefOf.AB_OpenAir);
                map.fogGrid.Unfog(cell);
            }
        }

        public override void Validate(Context c, string stage)
        {
            var bands = ABBands.CompOf(c.Map);
            bool pass = c.Map.Size.x == 100 && c.Map.Biome.defName == "Desert" && bands.bandCount == upper + 2
                && bands.surfaceBand == 1 && bands.bandHeight == 100 && c.Map.mapPawns.AllPawnsSpawned.Count == 0
                && Math.Abs(c.Map.mapTemperature.OutdoorTemp - 21) < .01;
            c.Check("empty home " + stage, pass);
            c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
        }
    }

    private IEnumerator<bool> steps;
    private IntVec3[] expected, connected;
    private static TerrainDef Deck => TerrainDefOf.Substructure;

    public override void Setup(Context c)
    {
        var map = c.Map;
        var center = ABBands.CompOf(map).RectOfBand(1).CenterCell;
        foreach (var x in CellRect.CenteredOn(center, 2).Cells)
            map.terrainGrid.SetFoundation(x, Deck);
        var engine = GenSpawn.Spawn(ThingDefOf.GravEngine, center, map);
        engine.SetFaction(Faction.OfPlayer);
        c.Bind("engine", engine);
    }

    public override bool AdvanceNative(Context c)
    {
        steps ??= Exercise(c).GetEnumerator();
        return !steps.MoveNext();
    }

    private IEnumerable<bool> Exercise(Context c)
    {
        var map = c.Map;
        var bands = ABBands.CompOf(map);
        var engine = c.Subject<Building_GravEngine>("engine");
        var root = engine.Position;
        var grid = map.terrainGrid;
        IntVec3 At(int level, int x = 0) => bands.Translate(root, bands.BandForLevel(level)) + IntVec3.East * x;
        void Add(IntVec3 x) => grid.SetFoundation(x, Deck);
        void Remove(IntVec3 x) => grid.RemoveFoundation(x, false);
        void Check(string name, IntVec3 x, bool present) => c.Check(name,
            engine.ValidSubstructureAt(x) == present && engine.AllConnectedSubstructure.Contains(x) == present);
        int limit = (int)engine.GetStatValue(StatDefOf.SubstructureSupport);
        c.Check("engine on level zero", bands.LevelOf(root) == 0 && engine.ValidSubstructure.Count == 25);

        var flat = new List<IntVec3>();
        map.floodFiller.FloodFill(root, x => grid.FoundationAt(x) == Deck, x => flat.Add(x), limit);
        c.Check("one deck matches native order", engine.ValidSubstructure.SequenceEqual(flat));
        var surfaceCells = CellRect.CenteredOn(root, 15).Cells.Where(x => grid.FoundationAt(x) != Deck)
            .OrderBy(x => x.DistanceToSquared(root)).Take(limit + 1 - flat.Count).ToArray();
        foreach (var cell in surfaceCells) Add(cell);
        flat.Clear();
        map.floodFiller.FloodFill(root, x => grid.FoundationAt(x) == Deck, x => flat.Add(x), limit);
        c.Check("banded surface cutoff matches vanilla", flat.Count == limit
            && engine.AllConnectedSubstructure.Count == limit + 1 && engine.ValidSubstructure.SequenceEqual(flat));
        foreach (var cell in surfaceCells) Remove(cell);

        var high = At(2, 2);
        var mid = At(1, 2);
        var low = At(0, 2);
        Add(high);
        Add(At(-1));
        Check("no skipped level", high, false);
        Check("no basement", At(-1), false);
        Remove(At(-1));
        map.roofGrid.SetRoof(low, RoofDefOf.RoofConstructed);
        c.Check("derived roof", ABBands.IsRooftop(mid.GetTerrain(map)));
        Add(mid);
        Check("vertical stack", high, true);
        var air = grid.BaseTerrainAt(high);
        grid.SetTerrain(high, TerrainDefOf.MetalTile);
        c.Check("finish retains upper void", air == ABDefOf.AB_OpenAir && grid.BaseTerrainAt(high) == air
            && engine.ValidSubstructureAt(high), new { before = air.defName, after = grid.BaseTerrainAt(high).defName });
        grid.RemoveTopLayer(high, false);
        c.Check("finish removal retains deck", grid.BaseTerrainAt(high) == air
            && grid.TerrainAt(high) == Deck && engine.ValidSubstructureAt(high));
        Add(At(1, 3));
        Add(At(1, 4));
        Add(At(0, 4));
        Check("overhang and descent", At(0, 4), true);
        // The tip of the overhang is the only route to both aligned neighbours.
        Add(At(2, 4));
        var cutoff = new HashSet<IntVec3>();
        GravshipUtility.GetConnectedSubstructure(engine, cutoff, engine.AllConnectedSubstructure.Count - 1);
        c.Check("above wins final slot before below", cutoff.Contains(At(2, 4)) && !cutoff.Contains(At(0, 4)));
        Remove(At(2, 4));
        map.roofGrid.SetRoof(low, RoofDefOf.RoofRockThin);
        Check("thin natural barrier", high, false);
        map.roofGrid.SetRoof(low, RoofDefOf.RoofRockThick);
        Check("thick natural barrier", high, false);
        Add(At(1, 1));
        Check("alternative path around barrier", high, true);
        Remove(At(1, 1));
        Check("alternative removed", high, false);
        map.roofGrid.SetRoof(low, RoofDefOf.RoofConstructed);
        Check("roof restored", high, true);
        grid.SetTerrain(mid, TerrainDefOf.Soil);
        Check("soil", high, false);
        grid.SetTerrain(mid, c.Def<TerrainDef>("WaterShallow"));
        Check("water", high, false);
        grid.SetTerrain(mid, ABDefOf.AB_MountainTop);
        Check("rock", high, false);
        grid.SetTerrain(mid, ABDefOf.AB_RoofSurface);
        Check("derived surface", high, true);
        var stone = GenSpawn.Spawn(c.Def<ThingDef>("Granite"), mid, map);
        Check("natural rock edifice", high, false);
        stone.Destroy();
        Check("rock removed", high, true);
        Remove(mid);
        Check("connector removed", high, false);
        map.roofGrid.SetRoof(low, null);
        foreach (var x in new[] { high, At(1, 3), At(1, 4), At(0, 4) }) Remove(x);

        // Extend past the engine field, then remove that branch.
        for (int i = 3; i <= 20; i++) Add(At(0, i));
        Add(At(1, 20));
        c.Check("loose outside footprint", engine.AllConnectedSubstructure.Contains(At(1, 20))
            && !engine.ValidSubstructureAt(At(1, 20)));
        var extender = GenSpawn.Spawn(ThingDefOf.GravFieldExtender, At(0, 10), map);
        extender.SetFaction(Faction.OfPlayer);
        yield return false;
        c.Check("linked surface extender", extender.TryGetComp<CompSubstructureFootprint>().Valid
            && engine.ValidSubstructureAt(At(1, 20)) && engine.GetStatValue(StatDefOf.SubstructureSupport) > limit);
        ABBandView.SetBand(map, bands.BandForLevel(1), false);
        map.fogGrid.Unfog(At(1, 20));
        Find.DesignatorManager.Select(new Designator_Build(Deck));
        yield return false;
        yield return false;
        var extension = Traverse.Create(typeof(SubstructureGrid)).Field("tmpFootprintCells").GetValue<List<IntVec3>>();
        c.Check("viewed extender footprint", extension.Contains(At(1, 20)) && extension.All(x => bands.LevelOf(x) == 1));
        Find.DesignatorManager.Deselect();
        extender.Destroy();
        yield return false;
        c.Check("extender removed", !engine.ValidSubstructureAt(At(1, 20))
            && engine.GetStatValue(StatDefOf.SubstructureSupport) == limit);
        for (int i = 3; i <= 20; i++) Remove(At(0, i));
        Remove(At(1, 20));
        Add(At(1));
        Add(At(2));
        Add(At(3));
        c.Check("vertical column clear", Enumerable.Range(0, 3).All(i => !At(i).Roofed(map))
            && Enumerable.Range(1, 3).All(i => !grid.BaseTerrainAt(At(i)).natural),
            new { ground = string.Join(",", Enumerable.Range(1, 3).Select(i => grid.BaseTerrainAt(At(i)).defName)),
                roofs = string.Join(",", Enumerable.Range(0, 3).Select(i => map.roofGrid.RoofAt(At(i))?.defName)) });
        c.Check("field stops at two", engine.ValidSubstructureAt(At(2))
            && engine.AllConnectedSubstructure.Contains(At(3)) && !engine.ValidSubstructureAt(At(3)));
        Remove(At(3));
        c.Check("horizontal before up", engine.ValidSubstructure.Take(6).SequenceEqual(
            new[] { root }.Concat(GenAdj.CardinalDirectionsAround.Select(d => root + d)).Append(At(1))));

        var cells = Enumerable.Range(0, 3).SelectMany(level => CellRect.CenteredOn(At(level), 8).Cells)
            .OrderBy(x => x.DistanceToSquared(At(bands.LevelOf(x)))).ToArray();
        var deck = new HashSet<IntVec3>(engine.ValidSubstructure);
        foreach (int delta in new[] { -1, 0, 1, 90 })
        {
            foreach (var x in cells.Where(x => !deck.Contains(x)).Take(limit + delta - deck.Count))
            {
                map.fogGrid.Unfog(x);
                Add(x);
                deck.Add(x);
            }
            var loose = engine.AllConnectedSubstructure;
            var valid = engine.ValidSubstructure;
            GravshipUtility.PreLaunchConfirmation(engine, () => {});
            var box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Single();
            string warning = box.text.Resolve();
            box.Close();
            c.Check("stacked " + delta, loose.SetEquals(deck) && loose.Count == limit + delta
                && valid.SequenceEqual(loose.Take(limit))
                && !warning.Contains("SubstructureUnderRockRoof".Translate().Resolve().CapitalizeFirst())
                && warning.Contains("DisconnectedSubstructure".Translate().Resolve().CapitalizeFirst()) == (delta > 0),
                new { limit, delta, loose = loose.Count, valid = valid.Count, warning });
        }
        grid.SetTerrain(At(2), TerrainDefOf.MetalTile);
        expected = engine.ValidSubstructure.ToArray();
        connected = engine.AllConnectedSubstructure.ToArray();
        Find.DesignatorManager.Select(new Designator_Build(Deck));
        foreach (int level in new[] { 0, 1, 2, 3 })
        {
            ABBandView.SetBand(map, bands.BandForLevel(level), false);
            Find.CameraDriver.SetRootPosAndSize(At(level).ToVector3Shifted(), 22f);
            yield return false;
            yield return false;
            var field = Traverse.Create(typeof(SubstructureGrid)).Field("tmpGravEngineCells").GetValue<List<IntVec3>>();
            var radius = engine.TryGetComp<CompSubstructureFootprint>().Props.radius;
            c.Check("viewed field " + level, GravshipUtility.ShowConnectedSubstructure
                && (level == 3 ? field.Count == 0 : field.SequenceEqual(GenRadial.RadialCellsAround(At(level), radius, true))),
                new { level, count = field.Count, radius });
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, $"field-{level}.png"));
            yield return false;
        }
        Find.DesignatorManager.Deselect();
    }

    private void Verify(Context c, string stage)
    {
        var engine = c.Subject<Building_GravEngine>("engine");
        var color = AccessTools.Method(typeof(SubstructureGrid), "CellBoolDrawerGetExtraColorInt");
        Color At(IntVec3 x) => (Color)color.Invoke(c.Map.substructureGrid, new object[] { c.Map.cellIndices.CellToIndex(x) });
        var high = ABBands.CompOf(c.Map).Translate(engine.Position, 3);
        c.Check(stage + " finished deck", c.Map.terrainGrid.BaseTerrainAt(high) == ABDefOf.AB_OpenAir
            && high.GetTerrain(c.Map) == TerrainDefOf.MetalTile && engine.ValidSubstructureAt(high));
        c.Check(stage + " ordered sets", engine.ValidSubstructure.SequenceEqual(expected)
            && engine.AllConnectedSubstructure.SequenceEqual(connected));
        c.Check(stage + " overlay", expected.All(x => At(x) == GravshipUtility.ConnectedSubstructureColor)
            && connected.Except(expected).All(x => At(x) == GravshipUtility.DisconnectedSubstructureColor));
    }

    public override void Assert(Context c) => Verify(c, "end");
    public override void AfterReload(Context c)
    {
        Verify(c, "reload");
        var engine = c.Subject<Building_GravEngine>("engine");
        var high = ABBands.CompOf(c.Map).Translate(engine.Position, 3);
        c.Map.terrainGrid.RemoveTopLayer(high, false);
        c.Check("bare after reload", high.GetTerrain(c.Map) == Deck && engine.ValidSubstructureAt(high));
        c.Map.terrainGrid.RemoveFoundation(high, false);
        c.Check("exposed after reload", high.GetTerrain(c.Map) == ABDefOf.AB_OpenAir && !engine.ValidSubstructureAt(high));
    }
}

public sealed class GravshipFacilities : Rwtf.Scenario
{
    private static readonly List<(Vector3 from, Vector3 to)> drawn = new();
    private static void RecordLine(Vector3 __0, Vector3 __1) => drawn.Add((__0, __1));

    public override string Id => "floors.gravship.facilities";
    public override string Intent => "Native gravship equipment, links and active fields through deck four";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "ludeon.rimworld.odyssey", "astryl.AsAboveSoBelow2" };
    public override string ProgressionMode => "native-frames-v1";
    public override FixtureProvider Fixture => new GravshipMembership.HomeFixture(5);

    private IEnumerator<bool> steps;
    private float remainingFuel;

    public override bool AdvanceNative(Context c)
    {
        steps ??= Exercise(c).GetEnumerator();
        return !steps.MoveNext();
    }

    private IEnumerable<bool> Exercise(Context c)
    {
        var map = c.Map;
        var grid = map.terrainGrid;
        var bands = ABBands.CompOf(map);
        IntVec3 At(int level, int x = 0, int z = 0) =>
            bands.RectOfBand(bands.BandForLevel(level)).CenterCell + new IntVec3(x, 0, z);
        void Add(IntVec3 cell) => grid.SetFoundation(cell, TerrainDefOf.Substructure);
        Thing Spawn(string def, IntVec3 cell)
        {
            var t = ThingMaker.MakeThing(c.Def<ThingDef>(def));
            t.SetFaction(Faction.OfPlayer);
            return GenSpawn.Spawn(t, cell, map, Rot4.North);
        }
        CompGravshipFacility Facility(string def, IntVec3 cell) => Spawn(def, cell).TryGetComp<CompGravshipFacility>();

        foreach (var cell in CellRect.CenteredOn(At(0), 6).Cells) Add(cell);
        Add(At(1));
        foreach (var cell in CellRect.CenteredOn(At(2), 4).Cells) Add(cell);
        Add(At(3));
        foreach (var cell in CellRect.CenteredOn(At(4), 5).Cells) Add(cell);
        var engine = (Building_GravEngine)Spawn("GravEngine", At(0));
        c.Bind("engine", engine);
        var links = engine.AffectedByFacilities;
        bool Covers(int level, int x = 0) => GravshipUtility.InsideFootprint(At(level, x), map);
        var worker = new PlaceWorker_InRangeOfGravEngine();
        bool CanPlace(int x) => worker.AllowsPlacing(ThingDefOf.GravFieldExtender, At(2, x), Rot4.North, map);
        c.Check("engine field", !Covers(-1) && Covers(0) && Covers(1) && Covers(2) && !Covers(3)
            && !Covers(4) && engine.AllConnectedSubstructure.Contains(At(4)) && !engine.ValidSubstructureAt(At(4)));
        c.Check("placement boundary", CanPlace(18) && !CanPlace(19)
            && links.CanPotentiallyLinkTo(ThingDefOf.GravFieldExtender, At(2, 18), Rot4.North)
            && !links.CanPotentiallyLinkTo(ThingDefOf.GravFieldExtender, At(2, 19), Rot4.North));
        var support = engine.GetStatValue(StatDefOf.SubstructureSupport);
        ABBandView.SetBand(map, bands.BandForLevel(2), false);
        yield return false;
        Find.ResearchManager.FinishProject(c.Def<ResearchProjectDef>("BasicGravtech"), false);
        var build = new Designator_Build(ThingDefOf.GravFieldExtender);
        Add(At(2, 19));
        var permitted = build.CanDesignateCell(At(2, 3));
        var refused = build.CanDesignateCell(At(2, 19));
        c.Check("upper extender designator", !DebugSettings.godMode && build.Visible && permitted.Accepted
            && !refused.Accepted && refused.Reason == "MessageMustBePlacedInRangeOfGravEngine".Translate().Resolve(),
            new { build.Visible, allowed = permitted.Reason, denied = refused.Reason });
        grid.RemoveFoundation(At(2, 19), false);
        var ext = Facility("GravFieldExtender", At(2, 3));
        c.Bind("extender", ext.parent);
        c.Check("overlapping fields and provider boundary", ext.engine == engine && ext.CanBeActive && Covers(2)
            && Covers(3) && Covers(4, 19) && !Covers(4, 20) && !Covers(5) && engine.ValidSubstructureAt(At(4))
            && !GravshipUtility.InsideFootprint(At(4), map, thingToExclude: ext.parent)
            && engine.GetStatValue(StatDefOf.SubstructureSupport) > support
            && !ext.CompInspectStringExtra().Contains("MessageMustBePlacedInRangeOfGravEngine".Translate().Resolve()));

        var far = Facility("PilotConsole", At(0, 4));
        var console = Facility("PilotConsole", At(2, 0, 1));
        c.Bind("console", console.parent);
        c.Check("near console supplants far", console.engine == engine && far.engine == null);
        links.Notify_ThingChanged();
        c.Check("ordered relink and simultaneous limit", console.engine == engine && far.engine == null
            && engine.GravshipComponents.OfType<CompPilotConsole>().Single() == console);
        far.parent.Destroy();
        var tie = Facility("PilotConsole", At(4, 0, -2));
        c.Check("equal distances use projected z", tie.engine == engine && console.engine == null);
        links.Notify_ThingChanged();
        c.Check("same tie after ordered relink", tie.engine == engine && console.engine == null);
        tie.parent.Destroy();
        c.Check("console linked again", console.engine == engine && console.CanBeActive);
        console.parent.DeSpawn();
        GenSpawn.Spawn(console.parent, At(4, 0, 1), map, Rot4.North);
        c.Check("console on extended deck", console.engine == engine && console.CanBeActive);
        var tank = Facility("ChemfuelTank", At(4, -4, 2));
        var fuel = tank.parent.TryGetComp<CompRefuelable>();
        fuel.Refuel(200);
        var optimizer = Facility("FuelOptimizer", At(4, 3, 2));
        var thruster = (CompGravshipThruster)Facility("SmallThruster", At(4, 0, -5));
        var shield = Facility("GravshipShieldGenerator", At(4, -3, -2));
        foreach (var comp in new[] { tank, optimizer, thruster, shield }) c.Bind(comp.parent.def.defName, comp.parent);
        c.Check("shield unpowered", shield.engine == engine && !shield.CanBeActive);
        Spawn("GravcorePowerCell", At(4, -1, -2));
        var power = shield.parent.TryGetComp<CompPowerTrader>();
        var interceptor = shield.parent.TryGetComp<CompGravshipShieldGenerator>();
        int start = Find.TickManager.TicksGame;
        while ((!power.PowerOn || interceptor.currentHitPoints <= 0) && Find.TickManager.TicksGame - start < 360)
            yield return false;
        c.Check("shield charges", power.PowerOn && shield.CanBeActive && interceptor.currentHitPoints > 0,
            new { power.PowerOn, interceptor.currentHitPoints });
        var flick = shield.parent.TryGetComp<CompFlickable>();
        flick.DoFlick();
        c.Check("shield switched off", !power.PowerOn && !shield.CanBeActive);
        flick.DoFlick();
        start = Find.TickManager.TicksGame;
        while (!power.PowerOn && Find.TickManager.TicksGame - start < 360) yield return false;
        c.Check("shield powered again", power.PowerOn && shield.CanBeActive);
        c.Check("native fuel and savings", engine.TotalFuel == fuel.Fuel && engine.TotalFuel >= 200
            && engine.MaxFuel == fuel.Props.fuelCapacity && engine.FuelSavingsPercent == optimizer.Props.fuelSavingsPercent);
        var neighbors = new List<PlanetTile>();
        Find.WorldGrid.GetTileNeighbors(map.Tile, neighbors);
        float before = fuel.Fuel;
        GravshipUtility.TryGetPathFuelCost(map.Tile, neighbors[0], out float cost, out _);
        engine.ConsumeFuel(neighbors[0]);
        remainingFuel = fuel.Fuel;
        c.Check("engine consumes tank fuel", cost > 0 && remainingFuel == before - cost && remainingFuel > 0);
        var exhaust = new List<IntVec3>();
        thruster.Props.GetExclusionZone(thruster.parent.Position, thruster.parent.Rotation, ref exhaust);
        var blocker = exhaust.Last();
        var below = bands.Translate(blocker, bands.surfaceBand);
        c.Check("north thruster and lower deck clear", thruster.parent.Rotation == Rot4.North
            && blocker == At(4, 0, -6) && engine.ValidSubstructureAt(below) && thruster.CanBeActive
            && engine.MaxLaunchDistance > 0);
        Add(blocker);
        thruster.CompTickRare();
        c.Check("installed deck blocks thrust", thruster.Blocked && !thruster.CanBeActive && engine.MaxLaunchDistance == 0);
        grid.RemoveFoundation(blocker, false);
        thruster.CompTickRare();
        c.Check("thrust returns", !thruster.Blocked && thruster.CanBeActive && engine.MaxLaunchDistance > 0);

        var bench = Spawn("TableMachining", At(0, -4, -2));
        var cabinet = Spawn("ToolCabinet", At(2, -3, -2));
        var control = bench.TryGetComp<CompAffectedByFacilities>();
        c.Check("tool cabinet stays local", !control.LinkedFacilitiesListForReading.Contains(cabinet));
        var local = Spawn("ToolCabinet", At(0, -3, 2));
        c.Check("same deck tool cabinet", control.LinkedFacilitiesListForReading.Contains(local));

        ABBandView.SetBand(map, bands.BandForLevel(4), false);
        Find.CameraDriver.SetRootPosAndSize(At(4).ToVector3Shifted(), 12f);
        yield return false;
        Find.Selector.Select(console.parent, false);
        yield return false;
        yield return false;
        ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, "equipment-console.png"));
        yield return false;
        var observer = new Harmony("aasb.tests.selected-links");
        var draw = AccessTools.Method(typeof(GenDraw), nameof(GenDraw.DrawLineBetween),
            new[] { typeof(Vector3), typeof(Vector3), typeof(Material), typeof(float) });
        observer.Patch(draw, prefix: new HarmonyMethod(typeof(GravshipFacilities), nameof(RecordLine)));
        try
        {
            foreach (int level in new[] { 0, 2 })
            {
                Thing selected = level == 0 ? console.parent : engine;
                Thing linked = level == 0 ? engine : console.parent;
                if (level == 2)
                {
                    Find.Selector.ClearSelection();
                    Find.Selector.Select(engine, false);
                }
                ABBandView.SetBand(map, bands.BandForLevel(level), false);
                Find.CameraDriver.SetRootPosAndSize(At(level).ToVector3Shifted(), 12f);
                drawn.Clear();
                yield return false;
                yield return false;
                Vector3 Viewed(Thing t) => t.TrueCenter() +
                    (bands.Translate(t.Position, bands.BandForLevel(level)) - t.Position).ToVector3();
                c.Check("retained selection link on " + level, Find.Selector.IsSelected(selected)
                    && drawn.Any(line => line.from == Viewed(selected) && line.to == Viewed(linked)),
                    new { lines = drawn.Count });
                ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, $"equipment-link-{level}.png"));
                yield return false;
            }
        }
        finally
        {
            observer.Unpatch(draw, HarmonyPatchType.Prefix, observer.Id);
        }
        Find.Selector.ClearSelection();
        Find.DesignatorManager.Select(new Designator_Build(TerrainDefOf.Substructure));
        foreach (var stage in new[] { "engine", "extended", "blocked", "restored" })
        {
            int level = stage == "engine" ? 2 : 4;
            if (stage == "blocked") map.roofGrid.SetRoof(At(1), RoofDefOf.RoofRockThick);
            if (stage == "restored") map.roofGrid.SetRoof(At(1), null);
            ABBandView.SetBand(map, bands.BandForLevel(level), false);
            Find.CameraDriver.SetRootPosAndSize(At(level).ToVector3Shifted(), 20f);
            yield return false;
            yield return false;
            bool active = stage != "blocked";
            var field = Traverse.Create(typeof(SubstructureGrid)).Field("tmpFootprintCells").GetValue<List<IntVec3>>();
            c.Check(stage + " native provider field", ext.CanBeActive == active && Covers(4) == active
                && engine.ValidSubstructureAt(At(4)) == active && tank.CanBeActive == active
                && engine.TotalFuel == (active ? remainingFuel : 0) && engine.FuelSavingsPercent > 0 == active
                && engine.GetStatValue(StatDefOf.SubstructureSupport) > support == active
                && field.Contains(At(level, 19)) == active && field.All(x => bands.LevelOf(x) == level),
                new { ext.CanBeActive, engine.TotalFuel, engine.FuelSavingsPercent, cells = field.Count });
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, $"equipment-{stage}.png"));
            yield return false;
        }
        Find.DesignatorManager.Deselect();
        var loose = Facility("GravFieldExtender", At(4, 4, -2));
        ext.parent.DeSpawn();
        c.Check("loose extender supports itself", loose.CanBeActive && engine.ValidSubstructureAt(At(4)));
        loose.parent.Destroy();
        c.Check("provider loss", !Covers(4) && !engine.ValidSubstructureAt(At(4)) && engine.AllConnectedSubstructure.Contains(At(4))
            && !tank.CanBeActive && engine.TotalFuel == 0 && engine.GetStatValue(StatDefOf.SubstructureSupport) == support);
        GenSpawn.Spawn(ext.parent, At(2, 3), map);
        yield return false;
    }

    private void Verify(Context c, string stage)
    {
        var engine = c.Subject<Building_GravEngine>("engine");
        foreach (var key in new[] { "extender", "console", "ChemfuelTank", "SmallThruster", "FuelOptimizer", "GravshipShieldGenerator" })
        {
            var comp = c.Subject<Thing>(key).TryGetComp<CompGravshipFacility>();
            c.Check(stage + " " + key, comp.engine == engine && engine.GravshipComponents.Contains(comp)
                && comp.CanBeActive && engine.OnValidSubstructure(comp.parent),
                new { linked = comp.engine == engine, comp.CanBeActive, valid = engine.OnValidSubstructure(comp.parent),
                    power = comp.parent.TryGetComp<CompPowerTrader>()?.PowerOn });
        }
        c.Check(stage + " fuel and thrust", engine.TotalFuel == remainingFuel && engine.MaxLaunchDistance > 0);
    }

    public override void Assert(Context c) => Verify(c, "end");
    public override void AfterReload(Context c)
    {
        Verify(c, "reload");
        var engine = c.Subject<Building_GravEngine>("engine");
        var console = c.Subject<Thing>("console").TryGetComp<CompPilotConsole>();
        var bands = ABBands.CompOf(c.Map);
        var surface = engine.Position;
        engine.cooldownCompleteTick = GenTicks.TicksGame; // Expire the earlier fuel test's cooldown.
        c.Check("surface engine with upper controls ready", console.CanUseNow().Accepted);
        var packed = engine.MakeMinified();
        packed.InnerThing = null;
        packed.Destroy();
        GenSpawn.Spawn(engine, bands.Translate(surface, bands.BandForLevel(2)), c.Map);
        var result = engine.CanLaunch(console);
        c.Check("reinstalled upper engine still linked", console.engine == engine && console.CanBeActive
            && engine.TotalFuel == remainingFuel && engine.MaxLaunchDistance > 0
            && engine.GravshipComponents.Any(x => x.parent.def == ThingDefOf.GravFieldExtender && x.CanBeActive));
        c.Check("upper engine cannot launch", !result.Accepted && !console.CanUseNow().Accepted
            && result.Reason == "AB_GravshipEngineLevel".Translate().Resolve(),
            new { result.Accepted, result.Reason, engine.TotalFuel, engine.MaxLaunchDistance });
        var anchor = GenSpawn.Spawn(ThingDefOf.GravAnchor, surface + IntVec3.East * 14, c.Map);
        c.Check("anchor does not enable an upper engine", !console.CanUseNow().Accepted);
        anchor.Destroy();
    }
}
