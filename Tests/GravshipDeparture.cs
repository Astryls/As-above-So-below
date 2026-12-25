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
using Verse.AI;

// RWTF 1.7 rendered. Enter after the ritual and checkpoint the departing ship.
public sealed class GravshipDeparture : Rwtf.Scenario
{
    public override string Id => "floors.gravship.departure";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string ProgressionMode => "native-frames-v1";
    public override FixtureProvider Fixture => new HomeFixture();
    // Always anchored. Same rules as Issue273 in GravshipFloors.cs; each adapter file builds alone.
    public override KnownGameError[] KnownGameErrors => Issue273.Rules;
    private CompPilotConsole console;
    private Building_GravEngine engine;
    private PlanetTile destination;
    private Map home;
    private int frame;
    private IntVec3 root, bridge, spur, blocked;
    private int kept, left, barrier, count, column, riser;
    private IntVec3 post, mount;

    private static void Configure(Context c) => c.ConfigureEnvironment(new EnvironmentPolicy
    {
        Weather = "Clear", OutdoorC = 21, Storyteller = false, RandomDiseases = false,
        RandomMentalStates = false, SuppressWildlife = true
    });

    private sealed class HomeFixture : FixtureProvider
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
            ABMod.Settings.upperLevels = 2;
            ABMod.Settings.askFloors = true;
            ABMod.Settings.lowerLevels = 0;
            PlanetTile tile = Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i))
                    .First(t => t.Tile.PrimaryBiome == BiomeDefOf.Desert && t.Tile.hilliness == Hilliness.Flat
                        && !Find.WorldObjects.AnyMapParentAt(t));
            var parent = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
            Current.Game.CurrentMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), parent.def);
            c.Rebind(false);
            foreach (var placeholder in Find.Maps.Where(map => map != c.Map).ToList())
                Current.Game.DeinitAndRemoveMap(placeholder, false);
            Configure(c);
            if (c.Parameter("bare", "false") == "true")
            {
                var doors = c.Map.listerThings.AllThings.OfType<Building_Door>().ToList();
                foreach (var door in doors) door.Destroy();
                c.Event("bare-desert", new { removedDoors = doors.Count });
            }
            foreach (var pawn in c.Map.mapPawns.AllPawnsSpawned.ToList())
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
                pawn.ownership?.UnclaimAll();
                pawn.jobs?.StopAll();
                pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            }
            // World and map generation can leave relations to pawns vanilla rejected and never saves.
            c.RemoveRejectedPawnRelations();
        }

        public override void Validate(Context c, string stage)
        {
            var bands = c.Map.GetComponent<ABBandMap>();
            bool pass = c.Map.Size.x == 100 && c.Map.Biome.defName == "Desert"
                && bands.bandCount == 3 && bands.surfaceBand == 0 && bands.bandHeight == 100
                && c.Map.mapPawns.AllPawnsSpawned.Count == 0
                && Math.Abs(c.Map.mapTemperature.OutdoorTemp - 21) < .01;
            c.Check("colony " + stage, pass);
            c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
        }
    }

    public override void Setup(Context c)
    {
        home = c.Map;
        Prefs.MaxNumberOfPlayerSettlements = 5;
        Prefs.GravshipCutscenes = false;
        ABMod.Settings.allowMoreFloors = false;
        var center = root = ABBands.CompOf(home).RectOfBand(0).CenterCell;
        foreach (var cell in CellRect.CenteredOn(center, 15).Cells)
        {
            foreach (var thing in cell.GetThingList(home).ToList())
                if (thing.def.destroyable)
                    thing.Destroy();
            home.roofGrid.SetRoof(cell, null);
            home.terrainGrid.SetTerrain(cell, TerrainDefOf.Sand);
            home.fogGrid.Unfog(cell);
        }
        foreach (var cell in CellRect.CenteredOn(center, 6).Cells)
        {
            home.terrainGrid.SetFoundation(cell, TerrainDefOf.Substructure);
            home.terrainGrid.SetTerrain(cell, TerrainDefOf.MetalTile);
        }

        Thing Spawn(string def, int x, int z)
        {
            var thing = GenSpawn.Spawn(c.Def<ThingDef>(def), center + new IntVec3(x, 0, z), home);
            thing.SetFaction(Faction.OfPlayer);
            return thing;
        }

        Spawn("GravAnchor", 14, 0);
        engine = (Building_GravEngine)Spawn("GravEngine", 0, 0);
        console = Spawn("PilotConsole", 0, 4).TryGetComp<CompPilotConsole>();
        foreach (int x in new[] { -4, 4 })
            Spawn("LargeChemfuelTank", x, 0).TryGetComp<CompRefuelable>().Refuel(750);
        for (int x = -6; x <= 4; x += 2)
            Spawn("LargeThruster", x, -6);
        engine.ForceSubstructureDirty();
        destination = Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i))
            .OrderBy(t => (Find.WorldGrid.GetTileCenter(t) - Find.WorldGrid.GetTileCenter(home.Tile)).sqrMagnitude)
            .Where(t => t != home.Tile && !Find.WorldObjects.AnyWorldObjectAt(t)
                && t.Tile.hilliness == Hilliness.Flat && TileFinder.IsValidTileForNewSettlement(t, forGravship: true))
            .First();
    }

    private static Dialog_MessageBox Dialog() => Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Last();

    private static void Accept()
    {
        var dialog = Dialog();
        dialog.Close();
        dialog.buttonAAction();
    }

    private void Probe(Context c)
    {
        var bands = ABBands.CompOf(home);
        if (c.Parameter("bare", "false") == "true")
            c.Check("bare desert without doors", !home.listerThings.AllThings.OfType<Building_Door>().Any());
        IntVec3 Up(IntVec3 cell, int level = 1) => bands.Translate(cell, level);
        var pilot = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            forceGenerateNewPawn: true, canGeneratePawnRelations: false));
        GenSpawn.Spawn(pilot, root + IntVec3.South * 3, home);
        pilot.drafter.Drafted = true;
        engine.launchInfo = new LaunchInfo { pilot = pilot, quality = 1 };
        float fuel = engine.TotalFuel;
        c.Check("ready", console.CanUseNow().Accepted && fuel > 0 && engine.MaxLaunchDistance > 0);
        c.Check("reachable destination", GravshipUtility.TryGetPathFuelCost(home.Tile, destination,
            out var cost, out var distance, 10f, engine.FuelUseageFactor)
            && cost <= fuel && distance * destination.LayerDef.rangeDistanceFactor <= engine.MaxLaunchDistance);
        var tree = GenSpawn.Spawn(c.Def<ThingDef>("Plant_TreeOak"), root + IntVec3.North * 7, home);

        void Snapshot(string label, Func<bool> check)
        {
            GravshipUtility.PreLaunchConfirmation(engine, () => c.Check(label, check()));
            Accept();
        }

        console.StartChoosingDestination_NewTemp();
        c.Check("clear anchor skips warning", Find.TilePicker.Active);
        Find.TilePicker.StopTargeting();

        var mountain = root + new IntVec3(-4, 0, 5);
        home.roofGrid.SetRoof(mountain, RoofDefOf.RoofRockThick);
        Snapshot("deck thick roof travels", () => engine.ValidSubstructureAt(mountain));
        home.terrainGrid.SetTerrain(Up(mountain, 2), ABDefOf.AB_MountainTop);
        Snapshot("separate mountain blocks", () => !engine.ValidSubstructureAt(mountain));
        home.terrainGrid.SetTerrain(Up(mountain, 2), ABDefOf.AB_OpenAir);
        home.roofGrid.SetRoof(mountain, null);
        home.terrainGrid.SetTerrain(Up(mountain), ABDefOf.AB_OpenAir);

        // A column's connector on the rooftop leaves with the column. A real building there stays.
        post = root + new IntVec3(5, 0, 5);
        mount = root + new IntVec3(5, 0, 3);
        var rooftop = Up(post);
        var electricity = c.Def<ResearchProjectDef>("Electricity");
        if (!electricity.IsFinished) Find.ResearchManager.FinishProject(electricity, false, null, false);
        Thing Build(string def, IntVec3 cell, Rot4 rot = default)
        {
            var thing = GenSpawn.Spawn(ThingMaker.MakeThing(c.Def<ThingDef>(def), c.Def<ThingDef>(def).MadeFromStuff ? ThingDefOf.Steel : null), cell, home, rot);
            thing.SetFaction(Faction.OfPlayer);
            return thing;
        }
        bool RiserConnector(IntVec3 cell) => Up(cell).GetThingList(home).Any(t => ABColumnNetworks.IsCarrier(t.def));
        bool Connector() => rooftop.GetThingList(home).Any(t => ABColumnNetworks.IsCarrier(t.def));
        var support = Build("Column", post + IntVec3.West * 2);
        home.roofGrid.SetRoof(post, RoofDefOf.RoofConstructed);
        c.Check("roofed deck raises a rooftop", ABBands.IsRooftop(rooftop.GetTerrain(home)));

        // A riser goes where its wall goes.
        var hull = mount + IntVec3.East;
        foreach (var cell in new[] { mount, hull }) home.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
        Build("Wall", hull);
        riser = Build("AB_WallRiserPower", mount, Rot4.East).thingIDNumber;
        c.Check("riser connector on rooftop", RiserConnector(mount));
        Snapshot("riser travels with its hull wall", () => engine.ValidSubstructureAt(mount) && engine.ValidSubstructureAt(hull));
        var topping = Build("PowerConduit", Up(hull));
        Snapshot("riser stays with its blocked wall", () => !engine.ValidSubstructureAt(hull) && !engine.ValidSubstructureAt(mount));
        topping.Destroy();
        var edge = root + new IntVec3(6, 0, 1);
        home.roofGrid.SetRoof(edge, RoofDefOf.RoofConstructed);
        var ashore = Build("Wall", edge + IntVec3.East);
        var stranded = Build("AB_WallRiserPower", edge, Rot4.East);
        c.Check("stranded riser connector on rooftop", RiserConnector(edge));
        Snapshot("riser stays with a wall off the ship", () => !engine.ValidSubstructureAt(edge) && engine.ValidSubstructureAt(mount));
        stranded.Destroy();
        ashore.Destroy();
        home.roofGrid.SetRoof(edge, null);

        var conduit = Build("PowerConduit", rooftop);
        c.Check("conduit without connector", !Connector());
        Snapshot("rooftop conduit blocks", () => !engine.ValidSubstructureAt(post));
        conduit.Destroy();
        var utility = Build("AB_ColumnPower", post);
        column = utility.thingIDNumber;
        c.Check("column connector on rooftop", Connector());
        Snapshot("power column travels", () => engine.ValidSubstructureAt(post));
        // Build the conduit second: a new connector replaces a conduit already in its cell.
        conduit = Build("PowerConduit", rooftop);
        c.Check("conduit beside connector", Connector() && conduit.Spawned);
        Snapshot("conduit beside connector blocks", () => !engine.ValidSubstructureAt(post));
        conduit.Destroy();
        c.Check("connector outlives conduit", Connector());
        // The power column stays aboard for the flight and holds its own roof.
        support.Destroy();
        c.Check("column holds its rooftop", ABBands.IsRooftop(rooftop.GetTerrain(home)));

        void Invalid(string label, params IntVec3[] positions)
        {
            foreach (var pos in positions) home.terrainGrid.SetTerrain(Up(pos), TerrainDefOf.MetalTile);
            console.StartChoosingDestination_NewTemp();
            Accept();
            c.Check("reject " + label, !Find.TilePicker.Active && tree.Spawned && engine.TotalFuel == fuel);
            foreach (var pos in positions) home.terrainGrid.SetTerrain(Up(pos), ABDefOf.AB_OpenAir);
        }
        home.terrainGrid.SetTerrain(Up(root + IntVec3.West * 4), TerrainDefOf.MetalTile);
        Snapshot("only connected fuel", () => engine.TotalFuel == fuel / 2 && console.CanUseNow().Accepted);
        home.terrainGrid.SetTerrain(Up(root + IntVec3.West * 4), ABDefOf.AB_OpenAir);
        Invalid("engine", root);
        Invalid("selected console", console.parent.Position);
        Invalid("fuel", root + IntVec3.West * 4, root + IntVec3.East * 4);
        Invalid("thrust", engine.GravshipComponents.OfType<CompGravshipThruster>().Select(t => t.parent.Position).ToArray());

        blocked = root + new IntVec3(-6, 0, 4);
        spur = blocked + IntVec3.West;
        bridge = Up(blocked);
        var above = Up(blocked, 2);
        var side = bridge + IntVec3.East;
        foreach (var pos in new[] { spur, above, side, above + IntVec3.East })
            home.terrainGrid.SetFoundation(pos, TerrainDefOf.Substructure);
        count = engine.ValidSubstructure.Count;
        c.Check("clear alternate path", count == 173 && engine.ValidSubstructureAt(above));
        var pad = home.terrainGrid;
        pad.SetTerrain(bridge, TerrainDefOf.MetalTile);
        var wall = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), bridge, home);
        barrier = wall.thingIDNumber;
        left = GenSpawn.Spawn(ThingDefOf.Silver, spur, home).thingIDNumber;
        kept = GenSpawn.Spawn(ThingDefOf.Gold, above, home).thingIDNumber;

        var extra = CellRect.CenteredOn(root, 13).Cells.Where(t => pad.FoundationAt(t) == null
            && t != tree.Position && t.GetEdifice(home) == null).ToArray();
        foreach (var pos in extra) pad.SetFoundation(pos, TerrainDefOf.Substructure);
        var cap = engine.ValidSubstructure.ToHashSet();
        Snapshot("no refill", () => engine.AllConnectedSubstructure.Count > cap.Count
            && engine.ValidSubstructure.Count < cap.Count && engine.ValidSubstructure.IsSubsetOf(cap));
        foreach (var pos in extra) pad.RemoveFoundation(pos, false);

        var heater = GenSpawn.Spawn(c.Def<ThingDef>("Heater"), blocked, home);
        bool NoHeat() => engine.GetOrbitalWarnings().Any(w => w.Resolve().Contains("OrbitalWarning_NoHeatSources".Translate().Resolve()));
        c.Check("connected heater", !NoHeat());
        Snapshot("stranded heater does not serve departing decks", NoHeat);
        heater.Destroy();

        var anchor = home.listerThings.ThingsOfDef(ThingDefOf.GravAnchor).Single();
        var berth = anchor.Position;
        anchor.DeSpawn();
        var before = pilot.Position;
        pilot.Position = spur;
        GravshipUtility.PreLaunchConfirmation(engine, () => console.StartChoosingDestination_NewTemp());
        var warning = Dialog().text.Resolve();
        c.Check("native stranded passenger", warning.Contains(pilot.NameFullColored.Resolve())
            && warning.Contains("PeopleWillBeLeftBehind".Translate().Resolve())
            && warning.Contains("ConfirmGravEngineLaunch".Translate().Resolve()), new { warning });
        Accept();
        c.Check("unanchored single warning", Find.TilePicker.Active
            && !Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Any());
        Find.TilePicker.StopTargeting();
        GenSpawn.Spawn(anchor, berth, home);
        pilot.Position = before;
        Snapshot("split", () => engine.ValidSubstructure.Count == count - 2 && !engine.ValidSubstructureAt(blocked)
            && !engine.ValidSubstructureNoRegen.Contains(spur) && engine.ValidSubstructureAt(above));

        var expected = new Exception("callback");
        GravshipUtility.PreLaunchConfirmation(engine, () => throw expected);
        try { Accept(); }
        catch (Exception ex) when (ex == expected)
        {
            c.Check("exception restores native membership", engine.ValidSubstructure.Count == count);
        }

        console.StartChoosingDestination_NewTemp();
        var anchored = Dialog().text.Resolve();
        c.Check("anchor warning", !Find.TilePicker.Active && anchored.Contains(
            "AB_GravshipObstacleLocation".Translate(1, blocked.x, blocked.z).Resolve())
            && !anchored.Contains("ConfirmGravEngineLaunch".Translate().Resolve()), new { anchored });
        Dialog().buttonBAction();
        Dialog().Close();
        c.Check("cancel", !Find.TilePicker.Active && tree.Spawned && engine.TotalFuel == fuel
            && engine.ValidSubstructure.Count == count, new { tree.Spawned, engine.TotalFuel, fuel,
                engine.ValidSubstructure.Count, count, Find.TilePicker.Active, anchored = anchor.Spawned });

        void Choose(PlanetTile tile, Action beforeChosen = null)
        {
            console.StartChoosingDestination_NewTemp();
            Accept();
            if (!Find.TilePicker.Active) throw new Exception("Picker did not start");
            var picker = Traverse.Create(Find.TilePicker);
            var valid = picker.Field("validator").GetValue<Func<PlanetTile, bool>>()(tile);
            c.Check("tile validation " + tile, valid, new { origin = home.Tile.ToString(),
                messages = Traverse.Create(typeof(Messages)).Field("liveMessages").GetValue<List<Message>>().Select(m => m.text).ToArray() });
            if (!valid) throw new Exception("Flight destination refused");
            picker.Method("StopTargetingInt").GetValue();
            beforeChosen?.Invoke();
            picker.Field("tileChosen").GetValue<Action<PlanetTile>>()(tile);
        }
        Choose(home.Tile, () => pad.SetTerrain(Up(mountain, 2), ABDefOf.AB_MountainTop));
        if (Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Any()) Accept();
        c.Check("existing map guard", tree.Spawned && engine.TotalFuel == fuel
            && !WorldComponent_GravshipController.CutsceneInProgress);
        pad.SetTerrain(Up(mountain, 2), ABDefOf.AB_OpenAir);
        Choose(destination);
        var back = Dialog();
        back.Close();
        back.buttonBAction();
        c.Check("Back returns to picker", Find.TilePicker.Active && tree.Spawned && engine.TotalFuel == fuel);
        Find.TilePicker.StopTargeting();
        c.Check("picker cancelled", !Find.TilePicker.Active && engine.ValidSubstructure.Count == count);
        Choose(destination);
        pad.SetTerrain(Up(mountain, 2), ABDefOf.AB_MountainTop);
        Accept();
        var choices = AccessTools.Field(AccessTools.TypeByName("AsAboveSoBelow.ABGravshipFloors"), "Choices").GetValue(null);
        object[] args = { engine, null };
        c.Check("new obstacle before confirmation", tree.Spawned && engine.TotalFuel == fuel
            && !WorldComponent_GravshipController.CutsceneInProgress && engine.ValidSubstructure.Count == count
            && !(bool)AccessTools.Method(choices.GetType(), "TryGetValue").Invoke(choices, args));
        pad.SetTerrain(Up(mountain, 2), ABDefOf.AB_OpenAir);
        Choose(destination);
        var tank = engine.GravshipComponents.First(t => t.Props.providesFuel).parent.TryGetComp<CompRefuelable>();
        tank.ConsumeFuel(10);
        Accept();
        c.Check("fuel change before confirmation", tree.Spawned && engine.TotalFuel == fuel - 10
            && !WorldComponent_GravshipController.CutsceneInProgress);
        tank.Refuel(10);
        Choose(destination);
        c.Check("minimum includes bypass", Traverse.Create(Dialog()).Field("minimum").GetValue<int>() == 2);
        c.ReleaseForNativeTransition();
        Accept();
        c.Check("accepted callback spends fuel and clears tree", !tree.Spawned && engine.TotalFuel < fuel);
    }

    public override bool AdvanceNative(Context c)
    {
        if (++frame == 1) Probe(c);
        if (frame > 1200) throw new Exception("Flight did not start");
        if (Find.CurrentGravship?.Spawned != true) return false;
        Current.Game.CurrentMap = home;
        c.AcquireNativeMap();
        Configure(c);
        return true;
    }

    private void Verify(Context c, string stage)
    {
        var ship = Find.CurrentGravship;
        var local = blocked - root;
        var top = local;
        top.y = 2;
        c.Check(stage + " retained", c.Map.terrainGrid.FoundationAt(spur) == TerrainDefOf.Substructure
            && c.Map.terrainGrid.FoundationAt(blocked) == TerrainDefOf.Substructure
            && bridge.GetEdifice(c.Map)?.thingIDNumber == barrier && spur.GetThingList(c.Map).Any(t => t.thingIDNumber == left));
        foreach (var cell in new[] { post, mount })
        {
            var rooftop = ABBands.CompOf(c.Map).Translate(cell, 1);
            c.Check(stage + (cell == post ? " column" : " riser") + " leaves nothing behind", c.Map.terrainGrid.FoundationAt(cell) == null
                && !cell.GetThingList(c.Map).Any(t => t.def.category == ThingCategory.Building)
                && !rooftop.GetThingList(c.Map).Any(t => t.def.category == ThingCategory.Building)
                && rooftop.GetTerrain(c.Map) == ABDefOf.AB_OpenAir);
        }
        c.Check(stage + " in flight", ship.Spawned && ship.destinationTile == destination
            && ship.Foundations.Count == count - 2 && !ship.Foundations.ContainsKey(local)
            && !ship.Foundations.ContainsKey(spur - root) && ship.Foundations.ContainsKey(top)
            && ship.Things.Any(t => t.thingIDNumber == kept) && ship.Things.Any(t => t.thingIDNumber == column)
            && ship.Things.Any(t => t.thingIDNumber == riser) && !ship.Things.Any(t => t.thingIDNumber == left));
    }

    public override void Assert(Context c) => Verify(c, "travel");
    public override void AfterReload(Context c) => Verify(c, "reload");
}

// Known vanilla Odyssey bug, not patched here (#273). #377 tracks why AASB triggers it much more often than vanilla.
internal static class Issue273
{
    private const string Reason = "https://github.com/ZadesSC/As-above-So-below/issues/273";

    public static KnownGameError[] Rules => new[]
    {
        new KnownGameError("odyssey-vacuum-collection-modified", Reason, "Error",
            "Verse.VacuumComponent.MergeRoomsIntoGroups", "Verse.VacuumComponent.RebuildData",
            "Verse.WorldComponent_GravshipController.OnGravshipCaptureComplete")
        {
            ExceptionType = "System.InvalidOperationException",
            MessagePrefix = "Exception from long event: System.InvalidOperationException: Collection was modified"
        },
        new KnownGameError("odyssey-vacuum-border-null", Reason, "Error",
            "Verse.Room.get_BorderCellsCardinal", "Verse.VacuumComponent.MergeRoomsIntoGroups",
            "Verse.VacuumComponent.RebuildData", "Verse.WorldComponent_GravshipController.OnGravshipCaptureComplete")
        {
            ExceptionType = "System.NullReferenceException"
        }
    };
}
