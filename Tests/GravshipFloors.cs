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

// RWTF 1.7, rendered native frames, foundation-0. Start at the pilot console
// after the ritual. Exercise the picker callbacks and let Odyssey fly and land.
public sealed class GravshipTravelSave : GravshipFloors
{
    public override string Id => "floors.gravship.travel";
    protected override bool SaveInFlight => true;
}

public sealed class GravshipSurface : GravshipFloors
{
    public override string Id => "floors.gravship.surface";
    protected override bool SurfaceOnly => true;
}

public class GravshipFloors : Rwtf.Scenario
{
    public override string Id => "floors.gravship";
    protected virtual bool SaveInFlight => false;
    protected virtual bool SurfaceOnly => false;
    private CompPilotConsole console;
    private Building_GravEngine engine;
    private float fuel;
    private int pilotId;
    private int engineId;
    private bool landing;
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string ProgressionMode => "native-frames-v1";
    public override FixtureProvider Fixture => new HomeFixture();

    private PlanetTile destination;
    private Map home;
    private int frame;
    private static string press;
    private readonly Harmony buttons = new("aasb.tests.gravship");

    // Simulate a single enabled button press. All handlers, including validation,
    // marker cleanup and the two long events, run on the normal GUI path.
    private static void Press(string label, bool active, ref bool __result)
    {
        if (press != null && active && label == press && Event.current.type == EventType.Repaint)
        {
            press = null;
            __result = true;
        }
    }

    public override void Teardown(Context c)
    {
        press = null;
        buttons.UnpatchAll(buttons.Id);
    }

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
            ABMod.Settings.upperLevels = ABMod.Settings.lowerLevels = 0;
            new MapRecipe { Seed = 43210, Size = 100, Biome = "Desert", Weather = "Clear", Temperature = 21 }.Generate(c);
            Configure(c);
            foreach (var pawn in c.Map.mapPawns.AllPawnsSpawned.ToList())
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
                pawn.ownership?.UnclaimAll();
                pawn.jobs?.StopAll();
                pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            }
        }

        public override void Validate(Context c, string stage)
        {
            bool pass = c.Map.Size.x == 100 && c.Map.Size.z == 100 && c.Map.Biome.defName == "Desert"
                && !c.Map.GetComponent<ABBandMap>().Banded && c.Map.mapPawns.AllPawnsSpawned.Count == 0
                && Math.Abs(c.Map.mapTemperature.OutdoorTemp - 21) < .01;
            c.Check("original surface colony unchanged " + stage, pass);
            c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
        }
    }

    public override void Setup(Context c)
    {
        buttons.Patch(AccessTools.Method(typeof(Widgets), "ButtonText", new[] { typeof(Rect), typeof(string),
            typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) }),
            postfix: new HarmonyMethod(typeof(GravshipFloors), nameof(Press)));
        home = c.Map;
        Prefs.MaxNumberOfPlayerSettlements = 5;
        Prefs.GravshipCutscenes = false;
        Find.World.info.initialMapSize = new IntVec3(150, 1, 150);
        ABMod.Settings.upperLevels = ABMod.Settings.lowerLevels = 1;
        ABMod.Settings.allowMoreFloors = false;

        IntVec3 center = home.Center;
        foreach (var cell in CellRect.CenteredOn(center, 11).Cells)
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

        Spawn("GravAnchor", 10, 0);
        engine = (Building_GravEngine)Spawn("GravEngine", 0, 0);
        engineId = engine.thingIDNumber;
        console = Spawn("PilotConsole", 0, 4).TryGetComp<CompPilotConsole>();
        Spawn("ChemfuelTank", 4, 0).TryGetComp<CompRefuelable>().Refuel(250);
        Spawn("SmallThruster", 0, -6);
        engine.ForceSubstructureDirty();
        destination = Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i))
            .OrderBy(t => (Find.WorldGrid.GetTileCenter(t) - Find.WorldGrid.GetTileCenter(home.Tile)).sqrMagnitude)
            .First(t => t != home.Tile && !Find.WorldObjects.AnyWorldObjectAt(t)
                && t.Tile.hilliness == Hilliness.Flat && TileFinder.IsValidTileForNewSettlement(t, forGravship: true));
    }

    // Probe the confirmation boundary without committing any of these trips.
    private void CheckExcluded(Context c, PlanetTile tile, string name)
    {
        bool called = false;
        SettlementProximityGoodwillUtility.CheckConfirmSettle(tile, () => called = true, () => { }, engine);
        if (!called)
        {
            var warning = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Last();
            c.Check(name + " vanilla warning", warning.GetType() == typeof(Dialog_MessageBox));
            warning.buttonBAction();
            warning.Close();
        }
        c.Check(name + " no selector", !Find.WindowStack.Windows.Any(w => w.GetType().Name == "DestinationDialog")
            && Choice(engine.launchInfo) == null);
    }

    private void Exclusions(Context c)
    {
        CheckExcluded(c, home.Tile, "existing map");
        CheckExcluded(c, Find.WorldGrid.Orbit.GetClosestTile_NewTemp(home.Tile), "orbital production gate");
        foreach (var parent in new MapParent[]
        {
            (Camp)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Camp),
            SiteMaker.MakeSite(c.Def<SitePartDef>("ItemStash"), destination, Faction.OfAncients, threatPoints: 150)
        })
        {
            parent.Tile = destination;
            Find.WorldObjects.Add(parent);
            try
            {
                CheckExcluded(c, destination, parent.def.defName);
            }
            finally
            {
                Find.WorldObjects.Remove(parent);
            }
        }
    }

    private void CheckFailure(Context c)
    {
        var expected = new InvalidOperationException();
        SettlementProximityGoodwillUtility.CheckConfirmSettle(destination, () => throw expected, () => { }, engine);
        var dialog = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Single(w => w.GetType().Name == "DestinationDialog");
        try
        {
            dialog.buttonAAction();
            throw new Exception("Launch failure was swallowed");
        }
        catch (InvalidOperationException e) when (e == expected)
        {
            c.Check("failed launch cleared", Choice(engine.launchInfo) == null);
        }
        finally
        {
            dialog.Close();
        }
    }

    public override bool AdvanceNative(Context c)
    {
        frame++;
        if (frame == 1)
        {
            var pilot = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(pilot, home.Center + IntVec3.South * 3, home);
            pilot.drafter.Drafted = true;
            pilotId = pilot.thingIDNumber;
            engine.launchInfo = new LaunchInfo { pilot = pilot, quality = 1 };
            Exclusions(c);
            CheckFailure(c);
            fuel = engine.TotalFuel;
            c.Check("single deck ready", console.engine == engine && engine.CanLaunch(console).Accepted
                && engine.ValidSubstructure.Contains(pilot.Position), new { fuel, engine.MaxLaunchDistance, reason = engine.CanLaunch(console).Reason });
            console.StartChoosingDestination_NewTemp();
        }
        if (frame == 10 || frame == 70)
        {
            Find.WorldInterface.SelectedTile = destination;
            Find.WorldCameraDriver.JumpTo(Find.WorldGrid.GetTileCenter(destination));
        }
        if (frame == 35 || frame == 90)
        {
            press = "Next".Translate();
        }
        if (frame == 43 || frame == 97)
        {
            c.Check("one floor prompt " + frame, !Find.TilePicker.Active &&
                Find.WindowStack.Windows.Count(w => w.GetType().Name == "DestinationDialog") == 1);
            press = SurfaceOnly ? "AB_SurfaceOnly".Translate() : "−";
        }
        if (frame == 52 || frame == 80)
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, frame == 52 ? "prompt.png" : "back.png"));
        if (frame == 60)
            press = "GoBack".Translate();
        if (frame == 65)
        {
            c.Check("Back returns to picker without fuel or map", Find.TilePicker.Active && engine.TotalFuel == fuel
                && !Find.WorldObjects.AnyMapParentAt(destination) && engine.Spawned && Choice(engine.launchInfo) == null);
        }
        if (frame == 105)
        {
            c.ReleaseForNativeTransition();
            press = "Confirm".Translate();
        }
        if (frame <= 105)
            return false;

        if (SaveInFlight)
        {
            if (Find.CurrentGravship?.Spawned != true)
                return false;
            Current.Game.CurrentMap = home;
            c.AcquireNativeMap();
            Configure(c);
            return true;
        }

        var map = Current.Game.FindMap(destination);
        if (map == null)
            return false;
        if (!landing)
        {
            var marker = map.listerThings.AllThings.OfType<GravshipLandingMarker>().Single();
            c.Check("native marker", marker.gravship.Engine == engine);
            press = "ConfirmLandGravship".Translate();
            landing = true;
            return false;
        }
        if (Current.Game.Gravship != null || !engine.Spawned)
            return false;
        c.Check("confirmed launch spent fuel", engine.TotalFuel < fuel);
        Current.Game.CurrentMap = home;
        c.AcquireNativeMap();
        Configure(c);
        return true;
    }

    private static object Choice(LaunchInfo launch)
    {
        var type = AccessTools.TypeByName("AsAboveSoBelow.ABGravshipFloors");
        var choices = AccessTools.Field(type, "Choices").GetValue(null);
        object[] args = { launch, null };
        AccessTools.Method(choices.GetType(), "TryGetValue").Invoke(choices, args);
        return args[1];
    }

    private void Verify(Context c, string stage)
    {
        var map = Current.Game.FindMap(destination);
        if (SaveInFlight)
        {
            var ship = Find.CurrentGravship;
            c.Check(stage + " in transit", ship.Spawned && ship.destinationTile == destination && map == null
                && ship.Engine.thingIDNumber == engineId && ship.Pawns.Any(p => p.thingIDNumber == pilotId));
            var choice = Choice(ship.Engine.launchInfo);
            c.Check(stage + " trip selection", choice != null
                && Traverse.Create(choice).Field("tile").GetValue<PlanetTile>() == destination
                && Traverse.Create(choice).Field("above").GetValue<int>() == 0
                && Traverse.Create(choice).Field("below").GetValue<int>() == 1);
            return;
        }
        var landed = map.listerThings.AllThings.OfType<Building_GravEngine>().Single();
        c.Check(stage + " choice consumed", Choice(landed.launchInfo) == null);
        var bands = map.GetComponent<ABBandMap>();
        c.Check(stage + " selected layout, original settings",
            (SurfaceOnly ? !bands.Banded : bands.bandCount == 2 && bands.surfaceBand == 1)
            && ABMod.Settings.upperLevels == 1 && ABMod.Settings.lowerLevels == 1 && map.IsPlayerHome);
        foreach (int id in new[] { pilotId, engineId })
        {
            var thing = map.listerThings.AllThings.Single(t => t.thingIDNumber == id);
            c.Check(stage + " on surface " + id, !bands.Banded || bands.BandOf(thing.Position) == bands.surfaceBand, new { position = thing.Position.ToString() });
        }
    }

    public override void Assert(Context c) => Verify(c, SaveInFlight ? "travel" : "landed");
    public override void AfterReload(Context c) => Verify(c, "reload");
}
