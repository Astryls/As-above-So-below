using System;
using System.Collections.Generic;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using Verse;
using Verse.AI.Group;

// RWTF 1.7, native-frames-v1, foundation-0, --rendered --ticks 2000.
// Drive the real caravan command. Use reflection for warning discovery and
// dialog interaction. No test patch replaces settlement or generation.
public sealed class CaravanFloors : CaravanFloorCase
{
    public override string Id => "floors.caravan";
    protected override int Basements => 2;
}

public sealed class CaravanSurface : CaravanFloorCase
{
    public override string Id => "floors.caravan.surface";
    protected override int Basements => 0;
}

public abstract class CaravanFloorCase : Rwtf.Scenario
{
    protected abstract int Basements { get; }
    private bool ExpectWarning => Basements == 0;
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string ProgressionMode => "native-frames-v1";
    public override FixtureProvider Fixture => new HomeFixture();

    private Caravan party;
    private PlanetTile destination;
    private Map home;
    private int travelerId;
    private int frame;
    private Window dialog;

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
        home = c.Map;
        Find.World.info.initialMapSize = new IntVec3(150, 1, 150);
        Prefs.MaxNumberOfPlayerSettlements = 5;
        ABMod.Settings.upperLevels = ABMod.Settings.lowerLevels = 1;
        ABMod.Settings.allowMoreFloors = false;
        var warnings = AccessTools.Method(typeof(SettlementProximityGoodwillUtility), "GetConfirmationDescriptions");
        destination = Enumerable.Range(100, Find.WorldGrid.TilesCount - 100).Select(i => (PlanetTile)i)
            .First(t => t.Tile.PrimaryBiome.defName == "TemperateForest" && TileFinder.IsValidTileForNewSettlement(t)
                && !Find.WorldObjects.AnyWorldObjectAt(t)
                && ((IEnumerable<TaggedString>)warnings.Invoke(null, new object[] { t, null })).Any() == ExpectWarning);
        var pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
        travelerId = pawn.thingIDNumber;
        party = CaravanMaker.MakeCaravan(new[] { pawn }, Faction.OfPlayer, destination, true);
        c.Check("caravan ready", party.Spawned && party.IsPlayerControlled);
    }

    private void Open(Context c, int below)
    {
        var command = party.GetGizmos().OfType<Command_Settle>().Single();
        c.Check("vanilla Settle enabled", !command.Disabled);
        command.ProcessInput(null);
        if (ExpectWarning)
        {
            var warning = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Single();
            c.Check("vanilla warning precedes selector", !Find.WindowStack.Windows.Any(IsSelector));
            warning.buttonAAction();
            warning.Close();
        }
        dialog = Find.WindowStack.Windows.Single(IsSelector);
        var state = Traverse.Create(dialog);
        c.Check("fresh default counts", state.Field<int>("above").Value == 1 && state.Field<int>("below").Value == 1);
        state.Field<int>("above").Value = 0;
        state.Field<int>("below").Value = below;
    }

    private static bool IsSelector(Window w) => w.GetType().Name == "Dialog_ABSettlementFloors";

    public override bool AdvanceNative(Context c)
    {
        switch (frame++)
        {
            case 0:
                CameraJumper.TryJumpAndSelect(party);
                break;
            case 40:
                Find.WorldSelector.ClearSelection();
                Find.WorldSelector.Select(party, false);
                break;
            case 75:
                Open(c, below: 1);
                break;
            case 110:
                dialog.Close();
                c.Check("cancel leaves caravan and empty tile", party.Spawned && !Find.WorldObjects.AnyMapParentAt(destination));
                break;
            case 145:
                Open(c, Basements);
                break;
            case 175:
                UnityEngine.ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, "selector.png"));
                break;
            case 195:
                c.ReleaseForNativeTransition();
                Traverse.Create(dialog).Method("Confirm").GetValue();
                break;
            case 240:
                CheckColony(c, "generated");
                break;
            case 272:
                Current.Game.CurrentMap = home;
                c.AcquireNativeMap();
                Configure(c);
                break;
        }
        return frame > 292;
    }

    private void CheckColony(Context c, string stage)
    {
        var map = Find.Maps.Single(m => m.Tile == destination);
        var bands = map.GetComponent<ABBandMap>();
        c.Check("second colony and traveler on surface " + stage, map.IsPlayerHome
            && bands.bandCount == 1 + Basements && bands.surfaceBand == Basements
            && map.mapPawns.FreeColonists.Any(p => p.thingIDNumber == travelerId && bands.BandOf(p.Position) == Basements),
            new { bands.bandCount, bands.surfaceBand, travelerId });
    }

    public override void Assert(Context c) => c.Check("global defaults unchanged",
        ABMod.Settings.upperLevels == 1 && ABMod.Settings.lowerLevels == 1 && !ABMod.Settings.allowMoreFloors);

    public override void AfterReload(Context c) => CheckColony(c, "reloaded");
}
