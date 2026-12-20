using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

public sealed class GravshipDecksSameTick : GravshipDecks
{
    public override string Id => "gravship.decks.same-tick";
    protected override string StopAt => "direct";
}

public sealed class GravshipDecksFlight : GravshipDecks
{
    public override string Id => "gravship.decks.flight";
    protected override string StopAt => "flight";
}

public sealed class GravshipDecksPending : GravshipDecks
{
    public override string Id => "gravship.decks.pending";
    protected override string StopAt => "pending";
}

public sealed class GravshipDecksExisting : GravshipDecks
{
    public override string Id => "gravship.decks.existing";
    protected override bool Existing => true;
}

public sealed class GravshipDecksSingle : GravshipDecks
{
    public override string Id => "gravship.decks.single";
    protected override bool SingleDeck => true;
}

public sealed class GravshipDecksUnanchored : GravshipDecks
{
    public override string Id => "gravship.decks.unanchored";
    protected override bool Anchored => false;
}

public sealed class GravshipDecksRitual : GravshipDecks
{
    public override string Id => "gravship.decks.ritual";
    protected override bool Ritual => true;
    protected override bool Anchored => false;
}

public sealed class GravshipDecksReturn : GravshipDecks
{
    public override string Id => "gravship.decks.return";
    protected override bool Return => true;
    protected override bool CaptureMedia => false;
}

public class GravshipDecks : Rwtf.Scenario
{
    private sealed class DeckFixture(bool flight) : FixtureProvider
    {
        public override FixtureContract Contract => new()
        {
            Id = "foundation-0", Intent = "generated desert functional fixture", HorizonTicks = 10000,
            Capabilities = new[] { "generated-map", "named-subjects", "environment", "save-reload" },
            Interventions = new[] { "storyteller-disabled", "random-diseases-disabled", "random-mental-states-disabled",
                "fixed-weather-temperature", "setup-pawn-world-retirement", "ambient-wildlife-disabled" },
            Invariants = new Dictionary<string, double> { ["mapSize"] = 256, ["outdoorC"] = 21 }
        };

        public override void Setup(Context c)
        {
            WatchRoofs(c);
            roofStage = "fixture generation";
            ABMod.Settings.upperLevels = 0;
            ABMod.Settings.lowerLevels = 0;
            ABMod.Settings.experimentalGravshipDecks = true;
            new MapRecipe { Seed = 43210, Size = 256, Biome = "Desert", Weather = "Clear", Temperature = 21 }.Generate(c);
            Configure(c);
            foreach (Pawn pawn in c.Map.mapPawns.AllPawnsSpawned.ToList())
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
                pawn.ownership?.UnclaimAll();
                pawn.jobs?.StopAll();
                pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            }

            // MapRecipe checks its unstacked dimensions. Carve the supported fixture
            // layout before adding the ship. Destination maps use normal generation.
            roofStage = "fixture carve";
            var bands = c.Map.GetComponent<ABBandMap>();
            bands.Setup(2, 126, 0);
            AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABBandedGeneration"), "Carve")
                .Invoke(null, new object[] { c.Map, bands });
            bands.FinalizeInit();
        }

        public override void Validate(Context c, string stage)
        {
            var bands = c.Map.GetComponent<ABBandMap>();
            bool shipMap = (c.Map.Size.x == 256 || c.Map.Size.x == 150) && bands.Banded
                && bands.BandExists(bands.surfaceBand + 1);
            bool flightCheckpoint = flight && c.Map.Size.x == 150 && !bands.Banded;
            bool passed = (shipMap || flightCheckpoint) && Math.Abs(c.Map.mapTemperature.OutdoorTemp - 21) < .01;
            c.Check("fixture invariants " + stage, passed, new { size = c.Map.Size.ToString(), bands.bandCount });
            c.Event("fixture-validation", new { stage, supported = true, passed, invariants = Contract.Invariants });
        }
    }

    public override string Id => "gravship.decks.ground";
    protected virtual string StopAt => "landed";
    protected virtual bool Existing => false;
    protected virtual bool SingleDeck => false;
    protected virtual bool Anchored => true;
    protected virtual bool Ritual => false;
    protected virtual bool Return => false;
    protected virtual bool CaptureMedia => true;
    private bool CheckAssignments => StopAt is "flight" or "pending" || Existing;
    public override FixtureProvider Fixture => new DeckFixture(StopAt == "flight");
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string ProgressionMode => "native-frames-v1";
    private readonly Harmony hooks = new("aasb.tests.gravship.decks");
    private static string press;
    private static string roofStage;
    private static Context roofContext;
    private static readonly Harmony roofHooks = new("aasb.tests.gravship.roofs");
    private int frame, phase, reached;
    private int landedTick;
    private Map source, flightCheckpointMap;
    private PlanetTile sourceTile, destination;
    private Building_GravEngine engine;
    private CompPilotConsole console;
    private Pawn pilot, passenger;
    private Building_ABStairs2 ladder, upperLadder;
    private IntVec3 origin, landedRoot;
    private readonly Dictionary<int, (int level, IntVec3 local)> identities = new();
    private readonly List<(int level, IntVec3 local)> roofCells = new();
    private readonly IntVec3 testRoof = new(0, 0, 1);
    private readonly IntVec3 zoneCell = new(3, 0, -3);
    private readonly IntVec3 decoyCell = new(4, 0, -3);
    private readonly IntVec3 areaCell = new(3, 0, 2);
    private readonly Dictionary<int, string> areaAssignments = new();
    private readonly List<(int bench, string destinationBill, string controlBill)> billAssignments = new();
    private Rot4 landedRotation;
    private float beforeFuel, expectedFuel;
    private int engineId, passengerId, ladderId, upperId, unrelatedId;
    private int clipFrame, promptFrames;
    private bool returning, revalidated;

    private static void Configure(Context c) => c.ConfigureEnvironment(new EnvironmentPolicy
    {
        Weather = "Clear", OutdoorC = 21, Storyteller = false, RandomDiseases = false,
        RandomMentalStates = false, SuppressWildlife = true
    });

    public override void Setup(Context c)
    {
        roofStage = "fixture ship setup";
        source = c.Map;
        sourceTile = source.Tile;
        Find.World.info.initialMapSize = new IntVec3(150, 1, 150);
        Prefs.MaxNumberOfPlayerSettlements = 5;
        if (Return)
            Prefs.GravshipCutscenes = false;
        var bands = source.GetComponent<ABBandMap>();
        origin = bands.RectOfBand(bands.surfaceBand).CenterCell;
        var upper = bands.Translate(origin, bands.surfaceBand + 1);
        TerrainDef air = TerrainDef.Named("AB_OpenAir");
        var clearing = CellRect.CenteredOn(origin, 16);
        foreach (var cell in clearing)
        {
            source.roofGrid.SetRoof(cell, null);
            source.roofGrid.SetRoof(bands.Translate(cell, bands.surfaceBand + 1), null);
        }
        foreach (var cell in clearing)
        {
            foreach (var thing in cell.GetThingList(source).ToList())
                if (thing.def.destroyable)
                    thing.Destroy();
            source.terrainGrid.SetTerrain(cell, TerrainDefOf.Sand);
            source.fogGrid.Unfog(cell);
            var sky = bands.Translate(cell, bands.surfaceBand + 1);
            foreach (var thing in sky.GetThingList(source).ToList())
                if (thing.def.destroyable)
                    thing.Destroy();
            source.terrainGrid.SetTerrain(sky, air);
            source.fogGrid.Unfog(sky);
        }

        var floor = new CellRect(origin.x - 7, origin.z - 6, 15, 13);
        foreach (var cell in floor)
        {
            source.terrainGrid.SetFoundation(cell, TerrainDefOf.Substructure);
            source.terrainGrid.SetTerrain(cell, TerrainDefOf.MetalTile);
        }

        Thing At(ThingDef def, IntVec3 cell, bool owned = true)
        {
            var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Steel : null);
            if (owned)
                thing.SetFaction(Faction.OfPlayer);
            return GenSpawn.Spawn(thing, cell, source, Rot4.North);
        }
        Thing Lower(string def, int x, int z) => At(ThingDef.Named(def), origin + new IntVec3(x, 0, z));
        engine = (Building_GravEngine)Lower("GravEngine", 0, 0);
        console = Lower("PilotConsole", 0, 4).TryGetComp<CompPilotConsole>();
        if (Anchored)
            Lower("GravAnchor", 12, -10);
        foreach (int x in new[] { -5, 5 })
            Lower("LargeChemfuelTank", x, 1).TryGetComp<CompRefuelable>().Refuel(750);
        for (int x = -6; x <= 4; x += 2)
            Lower("LargeThruster", x, -6);

        pilot = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false));
        GenSpawn.Spawn(pilot, origin + new IntVec3(-1, 0, 3), source);
        pilot.drafter.Drafted = true;

        var separateRoof = origin + new IntVec3(13, 0, 0);
        At(ThingDef.Named("Column"), separateRoof + IntVec3.North * 2);
        foreach (var cell in GenAdj.OccupiedRect(separateRoof, Rot4.North, ThingDefOf.Bed.Size))
            source.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
        unrelatedId = At(ThingDefOf.Bed, bands.Translate(separateRoof, bands.surfaceBand + 1)).thingIDNumber;
        if (!SingleDeck)
        {
            foreach (var cell in floor)
                if (cell.x == floor.minX || cell.x == floor.maxX || cell.z == floor.maxZ)
                    At(ThingDefOf.Wall, cell);
            foreach (var offset in new[] { new IntVec3(-3, 0, -1), new IntVec3(3, 0, -1) })
                At(ThingDef.Named("Column"), origin + offset);
            foreach (var cell in floor)
                source.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
            ladder = (Building_ABStairs2)Lower("AB2_LadderUp", 5, 4);
            upperLadder = ladder.Counterparts.Single();
            ladderId = ladder.thingIDNumber;
            upperId = upperLadder.thingIDNumber;

            var cabin = new CellRect(upper.x, upper.z + 2, 4, 4);
            foreach (var cell in cabin.EdgeCells)
                At(cell == upper + new IntVec3(3, 0, 4) ? ThingDefOf.Door : ThingDefOf.Wall, cell);
            foreach (var cell in cabin)
                source.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
            source.roofGrid.SetRoof(upper + testRoof, RoofDefOf.RoofConstructed);
            source.terrainGrid.SetFoundation(upper + testRoof, TerrainDefOf.Substructure);
            var ownedBed = At(ThingDefOf.Bed, upper + new IntVec3(-3, 0, 2));
            var unownedBed = At(ThingDefOf.Bed, upper + new IntVec3(-4, 0, -2), owned: false);
            var weapon = At(ThingDef.Named("Gun_Autopistol"), upper + zoneCell, owned: false);
            passenger = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false));
            GenSpawn.Spawn(passenger, upper + new IntVec3(1, 0, 3), source);
            passenger.drafter.Drafted = true;
            passengerId = passenger.thingIDNumber;
            foreach (Thing thing in new[] { ownedBed, unownedBed, weapon, passenger, upperLadder })
                identities.Add(thing.thingIDNumber, (1, thing.Position - upper));
            identities.Add(ladderId, (0, ladder.Position - origin));

            var stock = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, source.zoneManager) { label = "Deck Stores" };
            source.zoneManager.RegisterZone(stock);
            stock.AddCell(upper + zoneCell);
            source.areaManager.TryMakeNewAllowed(out var area);
            area.SetLabel("Deck Watch");
            area[upper + areaCell] = true;

            if (CheckAssignments)
            {
                source.areaManager.TryMakeNewAllowed(out var surfaceArea);
                surfaceArea.SetLabel("Surface Watch");
                surfaceArea[origin + areaCell] = true;
                Assign(pilot, area);
                Assign(passenger, surfaceArea);
                AddUpperPassenger(upper + new IntVec3(2, 0, 3), source.areaManager.Home);
                AddUpperPassenger(upper + new IntVec3(1, 0, 4), area);

                var decoy = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, source.zoneManager) { label = stock.label };
                source.zoneManager.RegisterZone(decoy);
                decoy.AddCell(origin + decoyCell);
                AddBills(Lower("CraftingSpot", 1, -3), stock, 0, origin);
                AddBills(At(ThingDef.Named("CraftingSpot"), upper + new IntVec3(1, 0, -3)), stock, 1, upper);
            }

            roofCells.AddRange(floor.Cells.Select(cell => (0, cell - origin)));
            roofCells.Add((1, testRoof));
            roofCells.AddRange(cabin.Cells.Select(cell => (1, cell - upper)));
        }
        engine.ForceSubstructureDirty();
        engineId = engine.thingIDNumber;
        identities.Add(engineId, (0, IntVec3.Zero));
        identities.Add(pilot.thingIDNumber, (0, pilot.Position - origin));

        hooks.Patch(AccessTools.Method(typeof(Widgets), "ButtonText", new[] { typeof(Rect), typeof(string),
            typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) }),
            postfix: new HarmonyMethod(typeof(GravshipDecks), nameof(Press)));
        roofStage = "warmup";
    }

    private void Assign(Pawn pawn, Area area)
    {
        pawn.playerSettings.AreaRestrictionInPawnCurrentMap = area;
        areaAssignments.Add(pawn.thingIDNumber, area is Area_Home ? null : area.Label);
    }

    private void AddUpperPassenger(IntVec3 cell, Area area)
    {
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false));
        GenSpawn.Spawn(pawn, cell, source);
        pawn.drafter.Drafted = true;
        var bands = source.GetComponent<ABBandMap>();
        identities.Add(pawn.thingIDNumber, (1, cell - bands.Translate(origin, bands.surfaceBand + 1)));
        Assign(pawn, area);
    }

    private void AddBills(Thing bench, Zone_Stockpile stockpile, int level, IntVec3 deckOrigin)
    {
        var stack = ((IBillGiver)bench).BillStack;
        var recipe = bench.def.AllRecipes.First();
        var destinationBill = new Bill_Production(recipe);
        var controlBill = new Bill_Production(recipe);
        stack.AddBill(destinationBill);
        stack.AddBill(controlBill);
        destinationBill.SetStoreMode(BillStoreModeDefOf.SpecificStockpile, stockpile.GetSlotGroup());
        billAssignments.Add((bench.thingIDNumber, destinationBill.GetUniqueLoadID(), controlBill.GetUniqueLoadID()));
        identities.Add(bench.thingIDNumber, (level, bench.Position - deckOrigin));
    }

    private static void WatchRoofs(Context c)
    {
        roofContext = c;
        roofHooks.Patch(AccessTools.Method(typeof(RoofCollapseBufferResolver),
            nameof(RoofCollapseBufferResolver.CollapseRoofsMarkedToCollapse)),
            prefix: new HarmonyMethod(typeof(GravshipDecks), nameof(RecordRoofCollapse)));
    }

    private static void RecordRoofCollapse(Map ___map)
    {
        var cells = ___map.roofCollapseBuffer.CellsMarkedToCollapse;
        if (cells.Count == 0)
            return;
        roofContext.Event("roof-collapse", new
        {
            stage = roofStage,
            tile = ___map.Tile.ToString(),
            count = cells.Count,
            roofs = cells.GroupBy(cell => ___map.roofGrid.RoofAt(cell)?.defName ?? "removed")
                .ToDictionary(group => group.Key, group => group.Count()),
            sample = cells.Take(8).Select(cell => cell.ToString()).ToArray()
        });
    }

    private static void Press(string label, bool active, ref bool __result)
    {
        if (press != null && active && label == press && Event.current.type == EventType.Repaint)
        {
            press = null;
            __result = true;
        }
    }

    private IEnumerable<PlanetTile> Targets() =>
        Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i))
            .Where(t => t != source.Tile && !Find.WorldObjects.AnyWorldObjectAt(t) && t.Tile.hilliness == Hilliness.Flat)
            .OrderBy(t => (Find.WorldGrid.GetTileCenter(t) - Find.WorldGrid.GetTileCenter(source.Tile)).sqrMagnitude)
            .Where(t => TileFinder.IsValidTileForNewSettlement(t, forGravship: true)
                && GravshipUtility.TryGetPathFuelCost(source.Tile, t, out float cost, out int distance, fuelFactor: engine.FuelUseageFactor)
                && cost <= engine.TotalFuel && distance <= engine.MaxLaunchDistance);

    private Map Generate(PlanetTile tile, int above)
    {
        ABMod.Settings.upperLevels = above;
        var parent = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
        Map map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, Find.World.info.initialMapSize, parent.def);
        ABMod.Settings.upperLevels = 0;
        return map;
    }

    private static object Payload(Gravship ship)
    {
        var transfer = AccessTools.TypeByName("AsAboveSoBelow.ABGravshipDeckTransfer");
        return AccessTools.Method(transfer, "Payload").Invoke(null, new object[] { ship });
    }

    private void InTransit(Context c, Gravship ship, string stage)
    {
        var payload = Payload(ship);
        c.Check(stage + " deck payload present", payload != null && ship.Engine.thingIDNumber == engineId);
        var held = ship.Pawns.Cast<Thing>().Concat(ship.Things).ToList();
        foreach (var (id, expected) in identities)
        {
            var found = held.Where(thing => thing.thingIDNumber == id).ToList();
            c.Check(stage + " unspawned identity " + id, found.Count == 1 && !found[0].Spawned);
            if (expected.level == 1)
                c.Check(stage + " upper object absent from vanilla placements " + id,
                    !ship.PawnPlacements.Keys.Any(thing => thing.thingIDNumber == id)
                    && !ship.ThingPlacements.Keys.Any(thing => thing.thingIDNumber == id));
        }

        foreach (var deck in (System.Collections.IEnumerable)Traverse.Create(payload).Field("Decks").GetValue())
        {
            var data = Traverse.Create(deck);
            foreach (var saved in (System.Collections.IEnumerable)data.Field("Objects").GetValue())
            {
                var item = Traverse.Create(saved);
                var thing = item.Field("Thing").GetValue<Thing>();
                var pos = item.Field("Position").GetValue<PositionData>();
                c.Event("payload", new { stage, id = thing.thingIDNumber, faction = thing.Faction?.Name,
                    offset = pos.position.ToString(), deck = data.Field("Offset").GetValue<int>() });
                if (identities.TryGetValue(thing.thingIDNumber, out var expected))
                    c.Check(stage + " payload offset " + thing.thingIDNumber,
                        (returning ? PrefabUtility.GetAdjustedLocalPosition(expected.local, Rot4.East) : expected.local) == pos.position);
            }
        }
    }

    private void VerifyLanded(Context c, string stage, bool moved = false)
    {
        var map = Current.Game.FindMap(destination);
        var bands = map.GetComponent<ABBandMap>();
        var shipEngine = map.listerThings.AllThings.OfType<Building_GravEngine>().Single();
        c.Check(stage + " engine root", shipEngine.Position == landedRoot && shipEngine.thingIDNumber == engineId);
        var surviving = Find.Maps.SelectMany(m => m.listerThings.AllThings).ToList();
        foreach (var (id, expected) in identities)
        {
            var matches = surviving.Where(t => t.thingIDNumber == id).ToList();
            var at = At(map, expected.level, expected.local);
            c.Event("landed-identity", new { stage, id, level = expected.level, requested = at.ToString(),
                positions = matches.Select(t => t.Position.ToString()).ToArray() });
            c.Check(stage + " identity " + id, matches.Count == 1 && matches[0].Map == map
                && (moved && id == passengerId ? bands.LevelOf(matches[0].Position) == 0 : matches[0].Position == at));
        }
        foreach (var group in roofCells.GroupBy(cell => cell.level))
            c.Check(stage + " exact roofs " + group.Key, group.All(cell => map.roofGrid.RoofAt(At(map, cell.level, cell.local)) == RoofDefOf.RoofConstructed));
        if (SingleDeck)
            return;
        c.Check(stage + " upper foundation", map.terrainGrid.FoundationAt(At(map, 1, testRoof)) == TerrainDefOf.Substructure);
        var near = surviving.OfType<Building_ABStairs2>().Single(thing => thing.thingIDNumber == ladderId);
        var far = surviving.OfType<Building_ABStairs2>().Single(thing => thing.thingIDNumber == upperId);
        c.Check(stage + " original reciprocal stairs", near.Counterparts.SequenceEqual(new[] { far }) && far.Counterparts.SequenceEqual(new[] { near }));
        c.Check(stage + " upper stockpile", map.zoneManager.ZoneAt(At(map, 1, zoneCell)) is Zone_Stockpile { label: "Deck Stores" });
        c.Check(stage + " upper allowed area", map.areaManager.GetLabeled("Deck Watch") is Area_Allowed area && area[At(map, 1, areaCell)]);
        if (CheckAssignments)
            VerifyAssignments(c, stage, map, landed: true);
        if (Anchored)
            c.Check(stage + " unrelated bed stays at source",
                surviving.Any(thing => thing.thingIDNumber == unrelatedId && thing.Map.Tile == sourceTile));
        else
            c.Check(stage + " unanchored source abandoned", Current.Game.FindMap(sourceTile) == null);
    }

    private void VerifyAssignments(Context c, string stage, Map map, bool landed)
    {
        IntVec3 Cell(int level, IntVec3 local) => landed ? At(map, level, local)
            : map.GetComponent<ABBandMap>().Translate(origin, map.GetComponent<ABBandMap>().BandForLevel(level)) + local;
        var stock = map.zoneManager.ZoneAt(Cell(1, zoneCell)) as Zone_Stockpile;
        var decoy = map.zoneManager.ZoneAt(Cell(0, decoyCell)) as Zone_Stockpile;
        c.Check(stage + " distinct same-name stockpiles on both decks", stock != null && decoy != null
            && stock != decoy && stock.label == decoy.label);
        foreach (var (bench, destinationBill, controlBill) in billAssignments)
        {
            var stack = ((IBillGiver)map.listerThings.AllThings.Single(thing => thing.thingIDNumber == bench)).BillStack;
            var bill = stack.Bills.Single(item => item.GetUniqueLoadID() == destinationBill);
            c.Check(stage + " original bill references its upper stockpile " + bench,
                stock != null && bill.GetStoreMode() == BillStoreModeDefOf.SpecificStockpile
                    && ReferenceEquals(bill.GetSlotGroup(), stock.GetSlotGroup()));
            var control = stack.Bills.Single(item => item.GetUniqueLoadID() == controlBill);
            c.Check(stage + " best stockpile bill remains unchanged " + bench,
                control.GetStoreMode() == BillStoreModeDefOf.BestStockpile && control.GetSlotGroup() == null);
        }
        foreach (var (id, label) in areaAssignments)
        {
            var pawn = map.mapPawns.AllPawnsSpawned.Single(item => item.thingIDNumber == id);
            var area = label == null ? map.areaManager.Home : map.areaManager.GetLabeled(label);
            c.Check(stage + " original pawn restriction " + id, area != null && pawn.playerSettings.AreaRestrictionInPawnCurrentMap == area);
        }
        c.Check(stage + " surface allowed area stays on the surface",
            map.areaManager.GetLabeled("Surface Watch") is Area_Allowed surfaceArea
                && surfaceArea[Cell(0, areaCell)] && !surfaceArea[Cell(1, areaCell)]);
    }

    private IntVec3 At(Map map, int level, IntVec3 local)
    {
        var bands = map.GetComponent<ABBandMap>();
        return bands.Translate(landedRoot, bands.BandForLevel(level)) + PrefabUtility.GetAdjustedLocalPosition(local, landedRotation);
    }

    private void Finish(Context c)
    {
        Current.Game.CurrentMap = StopAt == "flight" ? flightCheckpointMap
            : Anchored ? source : Current.Game.FindMap(destination);
        c.AcquireNativeMap();
        Configure(c);
    }

    private void Choose(Context c, PlanetTile tile)
    {
        c.Check("flight has a vanilla fuel quote", GravshipUtility.TryGetPathFuelCost(engine.Map.Tile, tile, out var quote, out _));
        expectedFuel = beforeFuel - quote;
        var picker = Find.TilePicker;
        var validator = Traverse.Create(picker).Field("validator").GetValue<Func<PlanetTile, bool>>();
        c.Check("vanilla tile range and fuel validator", validator(tile));
        var choose = Traverse.Create(picker).Field("tileChosen").GetValue<Action<PlanetTile>>();
        Traverse.Create(picker).Method("StopTargetingInt").GetValue();
        choose(tile);
    }

    private static bool CanDepartAgain(Designator_MoveGravship designator, GravshipLandingMarker marker,
        Map target, ABBandMap bands, IntVec3 cursor)
    {
        var adjusted = Traverse.Create(designator).Method("GetSizeRotAdjustedCell", cursor).GetValue<IntVec3>();
        var root = PrefabUtility.GetRoot(adjusted, marker.gravship.Bounds.Size, marker.GravshipRotation);
        if (!marker.ThrusterCells.Select(local => root + local).All(cell =>
            cell.InBounds(target) && cell.GetEdifice(target) == null && !cell.Roofed(target)))
            return false;
        var air = TerrainDef.Named("AB_OpenAir");
        var upper = marker.GravshipCells.Select(local => bands.Translate(root + local, bands.surfaceBand + 1)).ToHashSet();
        return upper.All(cell => GenAdj.CardinalDirections.All(delta => upper.Contains(cell + delta)
            || (cell + delta).InBounds(target) && (cell + delta).GetTerrain(target) == air));
    }

    public override bool AdvanceNative(Context c)
    {
        ++frame;
        roofStage = phase switch
        {
            0 => "launch validation",
            5 => "flight or destination generation",
            6 or 7 => "landing or retry",
            >= 8 and <= 11 => "after landing",
            _ => "destination chooser"
        };
        if (phase == 0)
        {
            AccessTools.Field(typeof(CompPilotConsole), "engine").SetValue(console, engine);
            engine.launchInfo = new LaunchInfo { pilot = pilot, quality = 1 };
            var ready = engine.CanLaunch(console);
            c.Check("ready to launch", ready.Accepted, new { ready.Reason, fuel = engine.TotalFuel, engine.MaxLaunchDistance });
            c.Check("fixture anchor policy", source.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor) == Anchored);
            var sourceBands = source.GetComponent<ABBandMap>();
            c.Check("fixture unrelated rooftop bed has its own support",
                source.listerThings.AllThings.Any(thing => thing.thingIDNumber == unrelatedId
                    && sourceBands.LevelOf(thing.Position) == 1
                    && sourceBands.Translate(thing.Position, sourceBands.surfaceBand).Roofed(source)));
            foreach (var (id, expected) in identities)
            {
                var thing = source.listerThings.AllThings.Single(t => t.thingIDNumber == id);
                c.Event("source-identity", new { id, faction = thing.Faction?.Name, cell = thing.Position.ToString(),
                    level = sourceBands.LevelOf(thing.Position), offset = expected.local.ToString(),
                    roof = source.roofGrid.RoofAt(thing.Position)?.defName,
                    foundation = source.terrainGrid.FoundationAt(thing.Position)?.defName });
            }
            if (!ready.Accepted)
            {
                var surface = engine.ValidSubstructure;
                var upper = sourceBands.Translate(origin, sourceBands.surfaceBand + 1);
                var mismatch = CellRect.CenteredOn(upper, 9).Cells.Where(cell =>
                {
                    var below = sourceBands.Translate(cell, sourceBands.surfaceBand);
                    return cell.GetTerrain(source) != TerrainDef.Named("AB_OpenAir")
                        && (!surface.Contains(below) || source.terrainGrid.BaseTerrainAt(cell).defName != "AB_RoofSurface"
                            || source.roofGrid.RoofAt(below) != RoofDefOf.RoofConstructed);
                }).Take(20).Select(cell => new
                {
                    sky = cell.ToString(), terrain = cell.GetTerrain(source).defName,
                    baseTerrain = source.terrainGrid.BaseTerrainAt(cell).defName,
                    ship = surface.Contains(sourceBands.Translate(cell, sourceBands.surfaceBand)),
                    roofBelow = source.roofGrid.RoofAt(sourceBands.Translate(cell, sourceBands.surfaceBand))?.defName
                }).ToArray();
                c.Event("fixture-layout", new { size = surface.Count, mismatch });
                throw new InvalidOperationException(ready.Reason);
            }
            beforeFuel = engine.TotalFuel;
            destination = Targets().ElementAt(StopAt == "flight" ? 18 : 0);
            if (!SingleDeck)
            {
                if (CheckAssignments)
                    VerifyAssignments(c, "source", source, landed: false);
                c.Check("vanilla footprint stays planar", !engine.ValidSubstructure.Contains(passenger.Position));
                c.Check("upstairs passenger counted", GravshipUtility.IsOnboardGravship_NewTemp(passenger.Position,
                    engine, passenger, desperate: false, respectAllowedAreas: false));
                ABMod.Settings.experimentalGravshipDecks = false;
                c.Check("switch off refuses linked launch", !engine.CanLaunch(console).Accepted);
                ABMod.Settings.experimentalGravshipDecks = true;
                PlanetTile failed = Targets().First(t => t != destination);
                flightCheckpointMap = Generate(failed, 0);
                bool departed = false;
                bool backed = false;
                SettlementProximityGoodwillUtility.CheckConfirmSettle(failed, () => departed = true, () => backed = true, engine);
                c.Check("short existing destination refused before launch", backed && !departed && engine.TotalFuel == beforeFuel
                    && passenger.Spawned && ladder.Spawned && Current.Game.FindMap(failed).GetComponent<ABBandMap>().bandCount == 1);
            }
            if (StopAt == "direct")
            {
                c.ReleaseForNativeTransition();
                roofStage = "direct source capture";
                var ship = GravshipUtility.GenerateGravship(engine);
                InTransit(c, ship, "capture");
                var target = Generate(destination, 1);
                var bands = target.GetComponent<ABBandMap>();
                var landing = AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABGravshipDeckTransfer"), "LandingProblem");
                c.Check("destination generation and placement share the tick", (bool)AccessTools.Method(typeof(ABAirSpawnGuard),
                    "DecorationWindowOpenFor").Invoke(null, new object[] { target }));
                landedRotation = ship.Rotation = Rot4.East;
                landedRoot = bands.RectOfBand(bands.surfaceBand).ContractedBy(12).Cells.First(cell =>
                    landing.Invoke(null, new object[] { ship, target, cell, landedRotation }) == null
                    && ship.Foundations.Keys.All(local => (cell + local).GetThingList(target).Count == 0 && !(cell + local).Roofed(target)));
                int before = ABAirSpawnGuard.decorMoved;
                roofStage = "direct placement";
                GravshipPlacementUtility.PlaceGravshipInMap(ship, landedRoot, target, out var spawned);
                AccessTools.Method(typeof(GravshipPlacementUtility), "PostSwapMap").Invoke(null, new object[] { ship, spawned });
                Current.Game.Gravship = null;
                c.Check("same-tick ship restoration bypasses decoration redirect", ABAirSpawnGuard.decorMoved == before);
                VerifyLanded(c, "direct");

                var upperOrigin = bands.Translate(landedRoot, bands.surfaceBand + 1);
                var weapon = ThingMaker.MakeThing(ThingDef.Named("Gun_Autopistol"));
                GenSpawn.Spawn(weapon, upperOrigin + IntVec3.East, target);
                c.Check("unrelated decoration still redirects in the same tick",
                    ABAirSpawnGuard.decorMoved == before + 1 && bands.LevelOf(weapon.Position) == 0);
                weapon.Destroy();

                var floating = ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.Steel);
                floating.SetFaction(Faction.OfPlayer);
                var emptyUpper = bands.RectOfBand(bands.surfaceBand + 1).ContractedBy(3).Cells
                    .First(cell => GenAdj.OccupiedRect(cell, Rot4.North, floating.def.Size).Cells.All(pos =>
                        pos.GetTerrain(target) == TerrainDef.Named("AB_OpenAir")));
                int intercepted = ABAirSpawnGuard.intercepted;
                GenSpawn.Spawn(floating, emptyUpper, target, Rot4.North);
                c.Check("ordinary unsupported spawn still checks footing",
                    floating.Position != emptyUpper && ABAirSpawnGuard.intercepted == intercepted + 1);
                floating.Destroy();
                Finish(c);
                return true;
            }

            if (Existing)
                Generate(destination, 1);
            ABMod.Settings.upperLevels = ABMod.Settings.lowerLevels = 0;
            if (Ritual)
            {
                engine.launchInfo = null;
                pilot.skills.GetSkill(SkillDefOf.Intellectual).Level = 20;
                pilot.drafter.Drafted = false;
                passenger.drafter.Drafted = false;
                var ritual = (Precept_GravshipLaunch)pilot.Ideo.GetPrecept(DefDatabase<PreceptDef>.GetNamed("GravshipLaunch"));
                var ritualDialog = ritual.GetRitualBeginWindow(console.parent,
                    forcedForRole: new Dictionary<string, Pawn> { ["pilot"] = pilot }, selectedPawn: pilot);
                Find.WindowStack.Add(ritualDialog);
                var assignments = Traverse.Create(ritualDialog).Field("assignments").GetValue<RitualRoleAssignments>();
                if (!assignments.SpectatorsForReading.Contains(passenger))
                    assignments.TryAssignSpectate(passenger);
                c.Check("player assigns the upstairs pawn to crew", assignments.RoleForPawn(passenger) == null
                    && assignments.SpectatorsForReading.Contains(passenger));
                press = "Begin".Translate();
                phase = 20;
            }
            else
            {
                console.StartChoosingDestination_NewTemp();
                phase = 1;
            }
            return false;
        }
        if (phase == 20)
        {
            if (engine.launchInfo?.pilot != pilot)
                return false;
            if (!Find.TilePicker.Active)
            {
                var confirm = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().FirstOrDefault();
                if (confirm != null)
                {
                    c.Check("departure confirmation includes the upstairs crew",
                        !confirm.text.ToString().Contains(passenger.Name.ToStringShort));
                    confirm.buttonAAction();
                    confirm.Close();
                }
                return false;
            }
            var bands = source.GetComponent<ABBandMap>();
            c.Check("ritual finished with the upstairs spectator", bands.LevelOf(passenger.Position) == 1
                && engine.launchInfo.pilot == pilot, new { engine.launchInfo.quality, engine.launchInfo.doNegativeOutcome });
            identities[pilot.thingIDNumber] = (0, pilot.Position - origin);
            identities[passengerId] = (1, passenger.Position - bands.Translate(origin, bands.surfaceBand + 1));
            pilot.drafter.Drafted = true;
            passenger.drafter.Drafted = true;
            phase = 1;
            return false;
        }
        if (phase == 1 && frame >= 20)
        {
            if (Existing)
            {
                c.ReleaseForNativeTransition();
            }
            Choose(c, destination);
            if (Existing || returning)
            {
                var warning = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().FirstOrDefault(dialog =>
                    dialog.GetType() == typeof(Dialog_MessageBox) && dialog.text.ToString().Contains("ConfirmLand".Translate()));
                if (warning != null)
                {
                    c.Event("settlement-warning", new { destination = destination.ToString(), text = warning.text.ToString() });
                    warning.buttonAAction();
                    warning.Close();
                }
                var rejections = Traverse.Create(typeof(Messages)).Field("liveMessages")
                    .GetValue<List<Message>>().Select(message => message.text).ToList();
                c.Check("existing destination leaves the tile picker", !Find.TilePicker.Active, rejections);
                if (Find.TilePicker.Active)
                    throw new InvalidOperationException("The destination was rejected: " + string.Join(" | ", rejections));
                phase = 5;
            }
            else
                phase = 2;
            return false;
        }
        if (phase is 2 or 4)
        {
            var dialog = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Single(w => w.GetType().Name == "DestinationDialog");
            c.Check("destination chooser minimum", Traverse.Create(dialog).Field("above").GetValue<int>() == (SingleDeck ? 0 : 1));
            if (phase == 2)
            {
                ++promptFrames;
                if (promptFrames == 1)
                    Messages.Clear();
                if (promptFrames == 5)
                    ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, "floor-chooser.png"));
                if (promptFrames <= 5)
                    return false;
                dialog.buttonBAction();
                dialog.Close();
                c.Check("back from chooser preserves source and fuel", Find.TilePicker.Active && engine.Spawned
                    && beforeFuel == engine.TotalFuel && Current.Game.FindMap(destination) == null);
                phase = 3;
            }
            else if (!SingleDeck && !revalidated)
            {
                ABMod.Settings.experimentalGravshipDecks = false;
                dialog.buttonAAction();
                dialog.Close();
                ABMod.Settings.experimentalGravshipDecks = true;
                c.Check("final confirmation revalidates source before departure", Find.TilePicker.Active
                    && engine.Spawned && passenger.Spawned && engine.TotalFuel == beforeFuel
                    && Current.Game.FindMap(destination) == null);
                revalidated = true;
                phase = 3;
            }
            else
            {
                c.ReleaseForNativeTransition();
                dialog.buttonAAction();
                dialog.Close();
                phase = 5;
            }
            return false;
        }
        if (phase == 3)
        {
            Choose(c, destination);
            phase = 4;
            return false;
        }
        if (phase == 5)
        {
            if (StopAt == "flight")
            {
                var flight = Find.CurrentGravship;
                if (flight?.Spawned != true)
                    return false;
                InTransit(c, flight, "flight");
                Finish(c);
                return true;
            }
            var target = Current.Game.FindMap(destination);
            var marker = Find.GravshipController.LandingAreaConfirmationInProgress
                ? Traverse.Create(Find.GravshipController).Field("landingMarker").GetValue<GravshipLandingMarker>() : null;
            if (target == null || marker == null || Find.CurrentMap != target)
                return false;

            if (!SingleDeck)
                InTransit(c, marker.gravship, "pending");
            var bands = target.GetComponent<ABBandMap>();
            c.Check("selected destination floors", SingleDeck ? !bands.Banded : bands.Banded && bands.bandCount == 2);
            float actualFuel = marker.gravship.Things
                .Where(thing => thing.TryGetComp<CompGravshipFacility>()?.Props.providesFuel == true)
                .Sum(thing => thing.TryGetComp<CompRefuelable>()?.Fuel ?? 0f);
            c.Check("fuel spent once at launch", Math.Abs(actualFuel - expectedFuel) < 0.1f,
                new { beforeFuel, expectedFuel, actualFuel });
            if (StopAt == "pending")
            {
                Finish(c);
                return true;
            }

            var designator = Find.GravshipController.MoveDesignator();
            Find.DesignatorManager.Select(designator);
            marker.GravshipRotation = returning ? Rot4.North : Rot4.East;
            landedRotation = Rot4.East;
            var rect = bands.RectOfBand(bands.surfaceBand).ContractedBy(10);
            var center = rect.CenterCell;
            var selected = rect.Cells.OrderBy(cell => cell.DistanceToSquared(center))
                .First(cell => designator.CanDesignateCell(cell).Accepted
                    && (!Return || CanDepartAgain(designator, marker, target, bands, cell)));
            designator.DesignateSingleCell(selected);
            landedRoot = marker.Position;

            if (!SingleDeck)
            {
                var upperCell = At(target, 1, testRoof);
                target.roofGrid.SetRoof(upperCell, RoofDefOf.RoofConstructed);
                c.Check("rotated preview rejects upper obstruction", !designator.CanDesignateCell(selected).Accepted);
                press = "ConfirmLandGravship".Translate();
                phase = 6;
            }
            else
            {
                press = "ConfirmLandGravship".Translate();
                phase = 7;
            }
            return false;
        }
        if (phase == 6 && press == null)
        {
            c.Check("invalid confirm preserves marker and ship", Find.GravshipController.LandingAreaConfirmationInProgress
                && !engine.Spawned && Find.CurrentGravship != null);
            Current.Game.FindMap(destination).roofGrid.SetRoof(At(Current.Game.FindMap(destination), 1, testRoof), null);
            press = "ConfirmLandGravship".Translate();
            phase = 7;
            return false;
        }
        if (phase == 7 && Current.Game.Gravship == null && engine.Spawned && engine.Map.Tile == destination)
        {
            VerifyLanded(c, "placement");
            Messages.Clear();
            landedTick = Find.TickManager.TicksGame;
            reached = 0;
            ABBandView.SetBand(engine.Map, engine.Map.GetComponent<ABBandMap>().surfaceBand, false);
            Find.CameraDriver.SetRootPosAndSize(landedRoot.ToVector3Shifted(), 18f);
            phase = 8;
        }
        if (phase is 8 or 9 && CaptureMedia && ++clipFrame <= 90 && clipFrame % 3 == 0)
        {
            string name = "clip-" + (clipFrame / 3).ToString("D3") + ".png";
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, name));
        }
        if (phase == 8)
        {
            reached++;
            if (reached == 8)
                ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, "landed-surface.png"));
            if (!SingleDeck && reached == 16)
            {
                var bands = engine.Map.GetComponent<ABBandMap>();
                ABBandView.SetBand(engine.Map, bands.surfaceBand + 1, false);
                Find.CameraDriver.SetRootPosAndSize(bands.Translate(landedRoot, bands.surfaceBand + 1).ToVector3Shifted(), 18f);
            }
            if (!SingleDeck && reached == 24)
                ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, "landed-upper.png"));
            if (reached < 30 || Find.TickManager.TicksGame < landedTick + 20)
                return false;
            if (SingleDeck)
            {
                Finish(c);
                return true;
            }
            if (returning)
            {
                var map = engine.Map;
                bool reachable = map.reachability.CanReach(upperLadder.Position, ladder.Position,
                    PathEndMode.OnCell, TraverseParms.For(TraverseMode.PassDoors, Danger.Deadly));
                c.Check("original ladder remains reachable across floors after the return", reachable,
                    reachable ? null : ABWormhole.DebugDump(map));
                if (!reachable)
                    throw new InvalidOperationException("Return ladder did not enter the reachability graph");
            }
            var target = At(engine.Map, 0, new IntVec3(4, 0, 4));
            passenger.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, target), JobTag.Misc);
            phase = 9;
        }
        if (phase == 9 && engine.Map.GetComponent<ABBandMap>().LevelOf(passenger.Position) == 0)
        {
            c.Check("same passenger traversed restored ladder", passenger.Map == engine.Map && passenger.thingIDNumber == passengerId);
            if (Return && !returning)
            {
                var upperSeat = At(engine.Map, 1, identities[passengerId].local);
                passenger.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, upperSeat), JobTag.Misc);
                phase = 11;
                return false;
            }
            ABBandView.SetBand(engine.Map, engine.Map.GetComponent<ABBandMap>().surfaceBand, false);
            Find.CameraDriver.SetRootPosAndSize(landedRoot.ToVector3Shifted(), 18f);
            phase = 10;
        }
        if (phase == 11)
        {
            if (passenger.Position != At(engine.Map, 1, identities[passengerId].local))
                return false;
            returning = true;
            destination = sourceTile;
            engine.cooldownCompleteTick = -1;
            engine.launchInfo = new LaunchInfo { pilot = pilot, quality = 1 };
            beforeFuel = engine.TotalFuel;
            var ready = engine.CanLaunch(console);
            c.Check("returned passenger upstairs and ship ready again", ready.Accepted,
                new { ready.Reason, fuel = engine.TotalFuel, engine.MaxLaunchDistance });
            if (!ready.Accepted)
                throw new InvalidOperationException(ready.Reason);
            console.StartChoosingDestination_NewTemp();
            phase = 1;
            return false;
        }
        if (phase == 10)
        {
            if (CaptureMedia && ++clipFrame <= 90)
            {
                if (clipFrame % 3 == 0)
                    ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, "clip-" + (clipFrame / 3).ToString("D3") + ".png"));
                return false;
            }
            Finish(c);
            return true;
        }
        return false;
    }

    public override void Assert(Context c)
    {
        if (StopAt is "flight" or "pending")
            InTransit(c, Find.CurrentGravship, StopAt);
        else
            VerifyLanded(c, "simulation", moved: StopAt != "direct");
    }

    public override void AfterReload(Context c)
    {
        if (StopAt is "flight" or "pending")
        {
            var ship = Find.CurrentGravship;
            InTransit(c, ship, "reload " + StopAt);
            c.Check("reload keeps destination", ship.destinationTile == destination);
            if (StopAt == "flight")
                GravshipUtility.ArriveNewMap(ship);
            PlaceReloadedShip(c, ship);
        }
        else
            VerifyLanded(c, "reload", moved: StopAt != "direct");
    }

    private void PlaceReloadedShip(Context c, Gravship ship)
    {
        var target = Current.Game.FindMap(destination);
        var bands = target.GetComponent<ABBandMap>();
        var marker = Traverse.Create(Find.GravshipController).Field("landingMarker").GetValue<GravshipLandingMarker>();
        c.Check("reload reaches the intended pending landing", marker?.gravship == ship && bands.bandCount == 2);
        // Exercise native placement synchronously after the framework's final reload.
        var landing = AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABGravshipDeckTransfer"), "LandingProblem");
        landedRotation = ship.Rotation = Rot4.East;
        landedRoot = bands.RectOfBand(bands.surfaceBand).ContractedBy(12).Cells.First(cell =>
            landing.Invoke(null, new object[] { ship, target, cell, landedRotation }) == null
            && ship.Foundations.Keys.All(local => (cell + local).GetThingList(target).Count == 0 && !(cell + local).Roofed(target)));
        if (marker?.Spawned == true)
            marker.Destroy();
        Traverse.Create(Find.GravshipController).Field("landingMarker").SetValue(null);
        GravshipPlacementUtility.PlaceGravshipInMap(ship, landedRoot, target, out var spawned);
        AccessTools.Method(typeof(GravshipPlacementUtility), "PostSwapMap").Invoke(null, new object[] { ship, spawned });
        Current.Game.Gravship = null;
        VerifyLanded(c, "landing after " + StopAt + " reload");
    }

    public override void Teardown(Context c)
    {
        press = null;
        hooks.UnpatchAll(hooks.Id);
        roofHooks.UnpatchAll(roofHooks.Id);
        roofContext = null;
    }
}
