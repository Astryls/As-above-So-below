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
// Set TO to ground (default), basic, asteroid, station, or open. The station
// case uses the actual opportunity quest, which can prevent auto-settlement.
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

    private string target;
    private bool Layers => !SaveInFlight && !SurfaceOnly && target is ("asteroid" or "basic");
    private int InitialAbove => Layers ? 3 : 1;
    private int InitialBelow => Layers && target == "asteroid" ? 2 : 1;
    private readonly Dictionary<int, int> counts = new();
    private readonly HashSet<IntVec3> mined = new();
    private int questId;
    private int clearedThreats;
    private int siteId;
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
        target = c.Parameter("TO", "ground");
        ABMod.Settings.upperLevels = InitialAbove;
        ABMod.Settings.lowerLevels = InitialBelow;
        ABMod.Settings.allowMoreFloors = false;

        IntVec3 center = home.Center;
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

        Spawn("GravAnchor", 10, 0);
        engine = (Building_GravEngine)Spawn("GravEngine", 0, 0);
        engineId = engine.thingIDNumber;
        console = Spawn("PilotConsole", 0, 4).TryGetComp<CompPilotConsole>();
        foreach (int x in new[] { -4, 4 })
            Spawn("LargeChemfuelTank", x, 0).TryGetComp<CompRefuelable>().Refuel(750);
        for (int x = -6; x <= 4; x += 2)
            Spawn("LargeThruster", x, -6);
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
        var stash = (MapParent)WorldObjectMaker.MakeWorldObject(c.Def<WorldObjectDef>("OrbitalItemStash"));
        stash.Tile = EmptyOrbitTile();
        Find.WorldObjects.Add(stash);
        try
        {
            CheckExcluded(c, stash.Tile, "orbital item stash");
        }
        finally
        {
            Find.WorldObjects.Remove(stash);
        }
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

    private PlanetTile EmptyOrbitTile()
    {
        var orbit = Find.WorldGrid.Orbit;
        // The tile directly overhead arrives in one tick, during reload.
        var launchTile = orbit.GetClosestTile_NewTemp(home.Tile);
        return Enumerable.Range(0, orbit.TilesCount).Select(i => new PlanetTile(i, orbit))
            .Where(t => (!SaveInFlight || t != launchTile) && !Find.WorldObjects.AnyWorldObjectAt(t))
            .OrderBy(t => (Find.WorldGrid.GetTileCenter(t) - Find.WorldGrid.GetTileCenter(home.Tile)).sqrMagnitude)
            .First();
    }

    private void PrepareTarget(Context c)
    {
        if (target == "ground")
            return;
        if (target == "station")
        {
            var slate = new RimWorld.QuestGen.Slate();
            slate.Set("map", home);
            slate.Set("points", 150f);
            var quest = QuestUtility.GenerateQuestAndMakeAvailable(c.Def<QuestScriptDef>("OpportunitySite_AbandonedPlatform"), slate);
            var site = quest.PartsListForReading.OfType<QuestPart_SpawnWorldObject>().Select(p => p.worldObject).OfType<Site>().Single();
            c.Check("active platform quest", site.Spawned && quest.State == QuestState.Ongoing && !site.CanBeSettled);
            questId = quest.id;
            siteId = site.ID;
            destination = site.Tile;
            return;
        }
        destination = EmptyOrbitTile();
        if (target == "open")
            return;
        string def = target switch
        {
            "basic" => "AsteroidBasic",
            "asteroid" => "AsteroidMiningSite",
            _ => throw new ArgumentException(target)
        };
        var asteroid = (SpaceMapParent)WorldObjectMaker.MakeWorldObject(c.Def<WorldObjectDef>(def));
        asteroid.Tile = destination;
        asteroid.Name = "Kestrel";
        asteroid.preciousResource = c.Def<ThingDef>("MineableGold");
        Find.WorldObjects.Add(asteroid);
        siteId = asteroid.ID;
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
            var pilot = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                validatorPostGear: p => !Layers || !StatDefOf.MiningYield.Worker.IsDisabledFor(p)));
            if (target != "ground")
            {
                pilot.apparel.DestroyAll();
                foreach (string def in new[] { "Apparel_Vacsuit", "Apparel_VacsuitHelmet" })
                    pilot.apparel.Wear((Apparel)ThingMaker.MakeThing(c.Def<ThingDef>(def)));
            }
            GenSpawn.Spawn(pilot, home.Center + IntVec3.South * 3, home);
            pilot.drafter.Drafted = true;
            pilotId = pilot.thingIDNumber;
            engine.launchInfo = new LaunchInfo { pilot = pilot, quality = 1 };
            Exclusions(c);
            CheckFailure(c);
            PrepareTarget(c);
            fuel = engine.TotalFuel;
            if (!GravshipUtility.TryGetPathFuelCost(home.Tile, destination, out float cost, out int distance,
                    10f, engine.FuelUseageFactor) || cost > fuel || distance * destination.LayerDef.rangeDistanceFactor > engine.MaxLaunchDistance)
                throw new InvalidOperationException($"Unreachable fixture destination {destination}, distance {distance}, fuel {cost}/{fuel}");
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
            if (Find.TilePicker.Active || Find.WindowStack.Windows.Count(w => w.GetType().Name == "DestinationDialog") != 1)
                throw new InvalidOperationException("Expected a single floor prompt on frame " + frame);
            press = SurfaceOnly ? "AB_SurfaceOnly".Translate() : "−";
        }
        if (frame == 52 || frame == 80)
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, frame == 52 ? "prompt.png" : "back.png"));
        if (frame == 60)
            press = "GoBack".Translate();
        if (frame == 65)
        {
            c.Check("Back returns to picker without fuel or map", Find.TilePicker.Active && engine.TotalFuel == fuel
                && Current.Game.FindMap(destination) == null && (Find.WorldObjects.MapParentAt(destination)?.ID ?? 0) == siteId
                && engine.Spawned && Choice(engine.launchInfo) == null);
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
            var bands = map.GetComponent<ABBandMap>();
            c.Check("native marker", marker.gravship.Engine == engine && (!bands.Banded ||
                marker.GravshipCells.All(cell => bands.RectOfBand(bands.surfaceBand).Contains(marker.Position + cell))));
            if (Layers)
            {
                CheckInset(c, map, bands.RectOfBand(bands.surfaceBand));
                CheckLayers(c, map, bands, "generated");
            }
            press = "ConfirmLandGravship".Translate();
            landing = true;
            return false;
        }
        if (Current.Game.Gravship != null || !engine.Spawned)
            return false;
        if (target == "station")
        {
            // Remove the combat challenge in this fixture. Let Site.Tick send the
            // normal completion signal and the quest decide its own outcome.
            if (GenHostility.AnyHostileActiveThreatTo(map, Faction.OfPlayer, out var threat, true, true))
            {
                if (++clearedThreats > 100)
                    throw new InvalidOperationException("Could not clear platform threats");
                if (threat.Thing is Pawn pawn)
                    pawn.Kill(null);
                else
                    threat.Thing.Destroy();
                return false;
            }
            if (Find.QuestManager.QuestsListForReading.Single(q => q.id == questId).State == QuestState.Ongoing)
                return false;
            c.Event("platform-cleared", new { clearedThreats });
        }
        if (Layers)
            Mine(c, map, map.GetComponent<ABBandMap>());
        c.Check("confirmed launch spent fuel", engine.TotalFuel < fuel);
        Current.Game.CurrentMap = home;
        c.AcquireNativeMap();
        Configure(c);
        return true;
    }

    private static void CheckInset(Context c, Map map, CellRect surface)
    {
        var validate = AccessTools.Method(typeof(Designator_MoveGravship), "IsValidCell");
        AcceptanceReport At(int z) => (AcceptanceReport)validate.Invoke(null, new object[] { new IntVec3(25, 0, z), map });
        foreach (int edge in new[] { surface.minZ, surface.maxZ })
        {
            var report = At(edge);
            c.Check("manual landing inset " + edge, !report.Accepted && report.Reason == At(0).Reason
                && At(edge == surface.minZ ? edge + 1 : edge - 1).Accepted, new { edge, report.Reason });
        }
    }

    private void CheckLayers(Context c, Map map, ABBandMap bands, string stage)
    {
        TerrainDef rock = ThingDefOf.Vacstone.building.naturalTerrain;
        TerrainDef Expected(IntVec3 cell) => mined.Contains(cell) ? ThingDefOf.Vacstone.building.leaveTerrain : rock;
        var surface = bands.RectOfBand(bands.surfaceBand);
        foreach (int direction in new[] { -1, 1 })
        {
            int previous = surface.Cells.Count(x => map.terrainGrid.BaseTerrainAt(x) == rock);
            for (int band = bands.surfaceBand + direction; bands.BandExists(band); band += direction)
            {
                int count = 0;
                int invalid = 0;
                foreach (var cell in bands.RectOfBand(band))
                {
                    var things = cell.GetThingList(map);
                    if (cell.GetTerrain(map) == TerrainDefOf.Space)
                    {
                        if (things.Count != 0 || cell.Roofed(map))
                            invalid++;
                        continue;
                    }
                    count++;
                    var nearer = bands.Translate(cell, band - direction);
                    bool intact = things.Count == 1 && things[0] is Mineable && things[0].def == ThingDefOf.Vacstone;
                    if (cell.GetTerrain(map) != Expected(cell) || cell.Roofed(map)
                        || map.terrainGrid.BaseTerrainAt(nearer) != Expected(nearer)
                        || (mined.Contains(cell) ? cell.GetEdifice(map) != null : !intact))
                        invalid++;
                }
                int level = band - bands.surfaceBand;
                c.Check(stage + " asteroid level " + level, invalid == 0 && count < previous && count > 0
                    && (stage == "generated" || counts[level] == count), new { previous, level, count, invalid });
                counts[level] = count;
                previous = count;
            }
        }
    }

    // Exercise the vanilla mining hits and final yield without requiring
    // stairs, pathing or a mining schedule on an otherwise sealed floor.
    private void Mine(Context c, Map map, ABBandMap bands)
    {
        var pilot = map.mapPawns.AllPawnsSpawned.Single(p => p.thingIDNumber == pilotId);
        var driver = new JobDriver_Mine { pawn = pilot };
        var hit = AccessTools.Method(typeof(JobDriver_Mine), "DoDamage");
        var toil = new Verse.AI.Toil { actor = pilot };
        foreach (int level in new[] { -1, 1 })
        {
            var cell = bands.RectOfBand(bands.BandForLevel(level)).Cells.First(x => x.GetEdifice(map) is Mineable
                && GenAdj.CardinalDirections.All(d => (x + d).GetEdifice(map) is Mineable));
            var wall = cell.GetEdifice(map);
            for (int i = 0; i < 100 && wall.Spawned; i++)
                hit.Invoke(driver, new object[] { wall, toil, pilot, cell });
            c.Check("mined " + level, wall.Destroyed && cell.GetEdifice(map) == null, new { level, cell = cell.ToString() });
            mined.Add(cell);
        }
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
                && Traverse.Create(choice).Field("parentId").GetValue<int>() == (siteId == 0 ? -1 : siteId)
                && Traverse.Create(choice).Field("above").GetValue<int>() == 0
                && Traverse.Create(choice).Field("below").GetValue<int>() == 1);
            return;
        }
        var landed = map.listerThings.AllThings.OfType<Building_GravEngine>().Single();
        c.Check(stage + " choice consumed", Choice(landed.launchInfo) == null);
        var bands = map.GetComponent<ABBandMap>();
        c.Check(stage + " selected layout, original settings",
            (SurfaceOnly ? !bands.Banded : bands.bandCount == InitialAbove + InitialBelow && bands.surfaceBand == InitialBelow)
            && ABMod.Settings.upperLevels == InitialAbove && ABMod.Settings.lowerLevels == InitialBelow);
        if (target == "station")
        {
            var quest = Find.QuestManager.QuestsListForReading.Single(q => q.id == questId);
            c.Check(stage + " platform retained", map.Parent is Site site && site.ID == siteId
                && quest.State == QuestState.EndedSuccess && site.CanBeSettled && site.Faction != Faction.OfPlayer
                && map.IsPlayerHome && map.generatorDef == MapGeneratorDefOf.Space
                && map.Size.x >= 200 && map.AllCells.Any(x => x.GetTerrain(map) == TerrainDefOf.OrbitalPlatform),
                new { state = quest.State.ToString(), parent = map.Parent.def.defName, map.IsPlayerHome });
        }
        else
            c.Check(stage + " vanilla settlement", map.Parent is Settlement && map.IsPlayerHome);
        if (target is "asteroid" or "basic")
            c.Check(stage + " asteroid resources", map.Size.x == 250
                && map.generatorDef.defName == (target == "basic" ? "AsteroidBasic" : "Asteroid")
                && map.listerThings.ThingsOfDef(ThingDefOf.Vacstone).Any(t => !bands.Banded || bands.LevelOf(t.Position) == 0)
                && map.listerThings.AllThings.Any(t => t.def.defName == "MineableGold" && (!bands.Banded || bands.LevelOf(t.Position) == 0)));
        if (target == "open")
            c.Check(stage + " open space", map.Size.x == 100 && map.generatorDef == MapGeneratorDefOf.Space);
        if (target != "ground" && bands.Banded)
        {
            c.Check(stage + " revisit keeps map", GetOrGenerateMapUtility.GetOrGenerateMap(destination,
                Find.World.info.initialMapSize, map.Parent.def) == map);
            var extra = bands.RectOfBand(0);
            c.Check(stage + " orbital layout", bands.basementBiome == null && bands.bandHeight == map.Size.x);
            if (Layers)
                CheckLayers(c, map, bands, stage);
            else
                c.Check(stage + " empty vacuum", extra.Cells.All(x => x.GetTerrain(map) == TerrainDefOf.Space && !x.Roofed(map))
                    && !map.listerThings.AllThings.Any(t => extra.Contains(t.Position)));
            c.Check(stage + " landing bounds", map.landingBlockers.Any(r => r.Contains(extra.Min) && r.Contains(extra.Max))
                && !map.landingBlockers.Any(r => r.Overlaps(bands.RectOfBand(bands.surfaceBand))));
        }
        foreach (int id in new[] { pilotId, engineId })
        {
            var thing = map.listerThings.AllThings.Single(t => t.thingIDNumber == id);
            c.Check(stage + " on surface " + id, !bands.Banded || bands.BandOf(thing.Position) == bands.surfaceBand, new { position = thing.Position.ToString() });
        }
    }

    public override void Assert(Context c) => Verify(c, SaveInFlight ? "travel" : "landed");
    public override void AfterReload(Context c) => Verify(c, "reload");
}
