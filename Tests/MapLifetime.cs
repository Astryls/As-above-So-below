// #153. Append to Tests/MountainRim.cs and run aasb.map-lifetime on its pinned tile 13
// (finite-no-pawn-v2, width 126, seed 71001). The runner's native checkpoint reload
// crosses MemoryUtility on the loader thread. Record only values there and assert on
// the main thread, before a subsequent game can mask a missed release.
public sealed class MapLifetimeFixture : MountainRimFixture
{
    internal static readonly Harmony Observer = new("aasb.tests.map-lifetime");
    internal static readonly Type Dressing = AccessTools.TypeByName("AsAboveSoBelow.ABBandDressing");
    internal static int Registrations;

    public override FixtureContract Contract
    {
        get
        {
            var contract = base.Contract;
            contract.Id = "aasb-map-lifetime";
            contract.Intent = "Check generation, draw and map cache lifetimes across native reload";
            contract.Interventions = contract.Interventions.Concat(new[] {
                "flora-parity", "nested-draw-fault", "pending-transit-record", "teardown-observer", "two-test-pawns"
            }).ToArray();
            return contract;
        }
    }

    protected override void ConfigureLevels(Context c)
    {
        base.ConfigureLevels(c);
        ABMod.Settings.bandVegetationParity = true;
    }

    public override void Setup(Context c)
    {
        Registrations = 0;
        Observer.Patch(AccessTools.Method(Dressing, "RegisterFloraFallback"),
            postfix: new HarmonyMethod(typeof(MapLifetimeFixture), nameof(Registered)));
        base.Setup(c);
    }

    static void Registered() => Registrations++;

    public override void Teardown(Context c) => Observer.UnpatchAll(Observer.Id);
}

public sealed class MapLifetime : Rwtf.Scenario
{
    public override string Id => "aasb.map-lifetime";
    public override string Intent => "Release outgoing references without disabling the incoming map";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "brrainz.harmony" };
    public override string[] RequiredCapabilities => new[] { "generated-map", "save-reload" };
    public override FixtureProvider Fixture => new MapLifetimeFixture();

    static string[] retained;
    static bool drawing, nested, localized;
    bool callbacksReleased, focusRestored;

    static object Field(Type owner, string name) => AccessTools.Field(owner, name).GetValue(null);
    static int Count(Type owner, string name) => ((System.Collections.ICollection)Field(owner, name)).Count;

    static void AfterClear()
    {
        var held = new List<string>();
        foreach (var (owner, field) in new[] {
            (typeof(ABAirSpawnGuard), "decorWindowMap"), (typeof(ABBands), "memo"),
            (typeof(Patch_MixedBiome_ABBandBiomeAt), "memo"), (typeof(ABRangeOverlay), "cachedMap")
        })
            if (Field(owner, field) != null) held.Add(owner.Name + "." + field);
        foreach (string queue in new[] { "reconcileQueue", "restoreQueue" })
            if (Count(typeof(ABWormholePather), queue) != 0) held.Add(queue);
        retained = held.ToArray();
    }

    sealed class DrawFault : Exception { }

    // Interrupt the outer draw after a recursive invocation. The inner finalizer
    // must leave the localized cell alone until the outer finalizer runs.
    static void DuringDraw(Pawn pawn)
    {
        if (!drawing || nested) return;
        nested = true;
        var stance = (Stance_Busy)pawn.stances.curStance;
        IntVec3 cell = stance.focusTarg.Cell;
        PawnRenderUtility.DrawEquipmentAndApparelExtras(pawn, pawn.DrawPos, Rot4.North, default);
        localized = !stance.focusTarg.HasThing && stance.focusTarg.Cell == cell
            && ABBands.CompOf(pawn.Map).BandOf(cell) == 1;
        throw new DrawFault();
    }

    public override void Assert(Context c)
    {
        retained = null;
        var observer = MapLifetimeFixture.Observer;
        observer.Patch(AccessTools.Method(typeof(Verse.Profile.MemoryUtility), "ClearAllMapsAndWorld"),
            postfix: new HarmonyMethod(typeof(MapLifetime), nameof(AfterClear)));
        observer.Patch(AccessTools.Method(typeof(PawnRenderUtility), "DrawEquipmentAndApparelExtras"),
            prefix: new HarmonyMethod(typeof(MapLifetime), nameof(DuringDraw)) { priority = Priority.Last });

        var map = c.Map;
        var bands = ABBands.CompOf(map);
        var ground = bands.RectOfBand(1).First(x => x.Standable(map) && !x.Fogged(map));
        var sky = bands.RectOfBand(2).First(x => x.Standable(map) && x.GetTerrain(map) != ABDefOf.AB_OpenAir);
        var pawn = c.SpawnPawn("observer", "Colonist", ground, Faction.OfPlayer);
        var target = c.SpawnPawn("focus", "Colonist", sky, Faction.OfPlayer);
        var prior = pawn.stances.curStance;
        var stance = new Stance_Cooldown(60, target, null);
        bool caught = false;
        nested = localized = false;
        try
        {
            pawn.stances.SetStance(stance);
            drawing = true;
            PawnRenderUtility.DrawEquipmentAndApparelExtras(pawn, pawn.DrawPos, Rot4.North, default);
        }
        catch (DrawFault) { caught = true; }
        finally
        {
            drawing = false;
            pawn.stances.SetStance(prior);
        }
        c.Check("cross-floor draw reached the injected fault", caught && nested);
        focusRestored = localized && stance.focusTarg.Thing == target
            && !((LocalTargetInfo)Field(typeof(Patch_PawnRenderUtility_ABAimAngle), "saved")).HasThing;

        c.Check("generation registered a real sky fallback", MapLifetimeFixture.Registrations > 0);
        callbacksReleased = Count(MapLifetimeFixture.Dressing, "floraFallbacks") == 0;
        var cells = ABRangeOverlay.ReachSet(map, bands, 1, null, pawn, ground, 4, 0, ABRangeOverlay.Kind.Verb);
        ABWormholePather.QueueRestore(map, new List<ABWormholePather.TransitRecord> { new() });
        c.Check("outgoing map owns the decoration, biome, range and transit state",
            Field(typeof(ABAirSpawnGuard), "decorWindowMap") == map && map.BiomeAt(ground) == map.Biome
            && Field(typeof(Patch_MixedBiome_ABBandBiomeAt), "memo") != null
            && cells.Count > 0 && Field(typeof(ABRangeOverlay), "cachedMap") == map
            && Count(typeof(ABWormholePather), "restoreQueue") > 0);
    }

    public override void AfterReload(Context c)
    {
        var bands = ABBands.CompOf(c.Map);
        c.Check("incoming component and surface biome resolve", bands == c.Map.GetComponent<ABBandMap>()
            && c.Map.BiomeAt(bands.RectOfBand(1).CenterCell) == c.Map.Biome);
        c.Check("draw, carve and outgoing game released their references",
            focusRestored && callbacksReleased && retained != null && retained.Length == 0,
            new { focusRestored, callbacksReleased, retained });
    }
}
