// #153. Append to Tests/MountainRim.cs and run aasb.map-lifetime on its pinned tile 13
// (finite-no-pawn-v2, width 126, seed 71001). The runner's native checkpoint reload
// crosses MemoryUtility on the loader thread. Record only values there and assert on
// the main thread, before a subsequent game can mask a missed release.
public sealed class MapLifetimeFixture : MountainRimFixture
{
    internal static readonly Harmony Observer = new("aasb.tests.map-lifetime");
    internal static readonly Type Dressing = AccessTools.TypeByName("AsAboveSoBelow.ABBandDressing");
    internal static int Registrations, DressingSteps;

    public override FixtureContract Contract
    {
        get
        {
            var contract = base.Contract;
            contract.Id = "aasb-map-lifetime";
            contract.Intent = "Check generation, draw and map cache lifetimes across native reload";
            contract.Interventions = contract.Interventions.Concat(new[] {
                "flora-parity", "nested-draw-fault", "pending-transit-record", "teardown-observer", "two-test-pawns",
                "interrupted-capture", "transit-buffers", "optional-uninstalled-shadow-memo"
            }).ToArray();
            return contract;
        }
    }

    protected override void ConfigureLevels(Context c)
    {
        if (c.Parameter("uninstalled") == "1") ABMod.Settings.multiLevel = true;
        base.ConfigureLevels(c);
        ABMod.Settings.bandVegetationParity = true;
    }

    public override void Setup(Context c)
    {
        if (c.Parameter("uninstalled") == "1")
        {
            c.Check("renderer starts uninstalled", !ABStackedWaylith.Installed);
            Observer.Patch(AccessTools.Method(typeof(ABStackedWaylith), nameof(ABStackedWaylith.Ensure)),
                prefix: new HarmonyMethod(typeof(MapLifetimeFixture), nameof(SkipInstallation)));
        }
        Registrations = DressingSteps = 0;
        Observer.Patch(AccessTools.Method(Dressing, "Dress"),
            prefix: new HarmonyMethod(typeof(MapLifetimeFixture), nameof(DressingStarted)));
        Observer.Patch(AccessTools.Method(Dressing, "RegisterFloraFallback"),
            postfix: new HarmonyMethod(typeof(MapLifetimeFixture), nameof(Registered)));
        base.Setup(c);
    }

    static bool SkipInstallation(ref bool __result)
    {
        __result = false;
        return false;
    }

    static void DressingStarted() =>
        DressingSteps = ((List<GenStepWithParams>)AccessTools.Field(Dressing, "ranSteps").GetValue(null)).Count;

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

    static string[] retained, atClear, afterMaintenance;
    static int outgoing, retired, beforeRetired;
    static void Retired() => System.Threading.Interlocked.Increment(ref retired);
    static bool primed;

    // A reloaded map can reuse uniqueID. Keep only process-local identity hashes.
    static int Identity(object value) => value == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
    static void BeforeClear()
    {
        beforeRetired = System.Threading.Volatile.Read(ref retired);
        primed = Identity(Field(typeof(Patch_SunShadows_ABStackedRect), "lastMap")) == outgoing;
    }

    static string[] OutgoingRoots()
    {
        var state = AccessTools.Inner(typeof(ABStackedWaylith), "State");
        var roots = new List<string>();
        foreach (var (owner, field) in new[] {
            (typeof(ABStacked), "lastMap"), (typeof(ABStackedReach), "map"),
            (typeof(ABStackedCull), "extentMap"), (state, "keepMap")
        })
            if (Identity(Field(owner, field)) == outgoing) roots.Add(owner.Name + "." + field);
        foreach (Section section in ((System.Collections.IDictionary)Field(state, "entries")).Keys)
            if (Identity(section.map) == outgoing) { roots.Add("entries"); break; }
        if (Count(typeof(ABStacked), "plan") != 0) roots.Add("plan");
        return roots.ToArray();
    }

    static void AfterMaintain()
    {
        if (atClear != null && afterMaintenance == null && Identity(Find.CurrentMap) != outgoing)
            afterMaintenance = OutgoingRoots();
    }
    static Pawn outer, inner;
    static bool nested, localized, bothLocalized, bothTargets, innerRestored;
    static readonly Func<Stance_Busy, LocalTargetInfo> GameplayFocus =
        AccessTools.MethodDelegate<Func<Stance_Busy, LocalTargetInfo>>(
            AccessTools.Method(typeof(Patch_PawnRenderUtility_ABAimAngle), "GameplayFocus"));
    bool callbacksReleased, focusRestored;

    static object Field(Type owner, string name) => AccessTools.Field(owner, name).GetValue(null);
    static int Count(Type owner, string name) => ((System.Collections.ICollection)Field(owner, name)).Count;

    static void AfterClear()
    {
        var held = new List<string>();
        foreach (var (owner, field) in new[] {
            (typeof(Patch_SunShadows_ABStackedRect), "lastMap"),
            (typeof(ABAirSpawnGuard), "decorWindowMap"), (typeof(ABBands), "memo"),
            (typeof(Patch_MixedBiome_ABBandBiomeAt), "memo"), (typeof(ABRangeOverlay), "cachedMap"),
            (typeof(ABDesignatorClamp), "cachedMap"), (typeof(ABDesignatorClamp), "cachedBands"),
            (typeof(ProgressRendererCompat), "pinnedMap"), (typeof(ProgressRendererCompat), "pinnedMarkers")
        })
            if (Field(owner, field) != null) held.Add(owner.Name + "." + field);
        foreach (string queue in new[] { "reconcileQueue", "restoreQueue", "holding", "crossingsToTick" })
            if (Count(typeof(ABWormholePather), queue) != 0) held.Add(queue);
        foreach (string buffer in new[] { "clips", "pendingWrites" })
            if (Count(typeof(ABStairAnim), buffer) != 0) held.Add(buffer);
        retained = held.ToArray();
        atClear = ABStackedWaylith.Installed ? OutgoingRoots() : Array.Empty<string>();
    }

    sealed class DrawFault : Exception { }

    // Interrupt the outer draw after a recursive invocation. The inner finalizer
    // must leave the localized cell alone until the outer finalizer runs.
    static void DuringDraw(Pawn pawn)
    {
        if (outer == null) return;
        var stance = (Stance_Busy)outer.stances.curStance;
        var other = (Stance_Busy)inner.stances.curStance;
        if (pawn == inner)
        {
            bothLocalized = !stance.focusTarg.HasThing && !other.focusTarg.HasThing;
            bothTargets = GameplayFocus(stance).Thing == inner && GameplayFocus(other).Thing == outer;
            return;
        }
        if (pawn != outer || nested) return;
        nested = true;
        IntVec3 cell = stance.focusTarg.Cell;
        PawnRenderUtility.DrawEquipmentAndApparelExtras(inner, inner.DrawPos, Rot4.North, default);
        innerRestored = other.focusTarg.Thing == outer && !stance.focusTarg.HasThing
            && stance.focusTarg.Cell == cell && GameplayFocus(stance).Thing == inner;
        PawnRenderUtility.DrawEquipmentAndApparelExtras(pawn, pawn.DrawPos, Rot4.North, default);
        localized = !stance.focusTarg.HasThing && stance.focusTarg.Cell == cell
            && ABBands.CompOf(pawn.Map).BandOf(cell) == 1;
        throw new DrawFault();
    }

    // Model a tick interrupted after its scratch buffers were filled. No valid
    // job id is assigned, so this sentinel cannot become a saved order.
    static void StageTransit(Pawn pawn)
    {
        void Stage(Type type, string live, string buffer)
        {
            var records = (System.Collections.IDictionary)Field(type, live);
            var pending = (System.Collections.IList)Field(type, buffer);
            var record = Activator.CreateInstance(records.GetType().GetGenericArguments()[1], true);
            AccessTools.Field(record.GetType(), "pawn").SetValue(record, pawn);
            records.Add(pawn.thingIDNumber, record);
            pending.Add(live == "holding" ? record : Activator.CreateInstance(
                pending.GetType().GetGenericArguments()[0], pawn.thingIDNumber, record));
        }
        Stage(typeof(ABWormholePather), "holding", "crossingsToTick");
        Stage(typeof(ABStairAnim), "clips", "pendingWrites");
    }

    public override void Assert(Context c)
    {
        retained = atClear = afterMaintenance = null;
        primed = false;
        outgoing = Identity(c.Map);
        var observer = MapLifetimeFixture.Observer;
        observer.Patch(AccessTools.Method(typeof(Verse.Profile.MemoryUtility), "ClearAllMapsAndWorld"),
            prefix: new HarmonyMethod(typeof(MapLifetime), nameof(BeforeClear)) { priority = Priority.First, before = new[] { "astryl.asabovesobelow" } },
            postfix: new HarmonyMethod(typeof(MapLifetime), nameof(AfterClear)));
        if (c.Parameter("uninstalled") != "1")
            observer.Patch(AccessTools.Method(AccessTools.Inner(typeof(ABStackedWaylith), "Payload"), "Dispose"),
                postfix: new HarmonyMethod(typeof(MapLifetime), nameof(Retired)));
        observer.Patch(AccessTools.Method(typeof(ABStacked), "Maintain"),
            postfix: new HarmonyMethod(typeof(MapLifetime), nameof(AfterMaintain)));
        observer.Patch(AccessTools.Method(typeof(PawnRenderUtility), "DrawEquipmentAndApparelExtras"),
            prefix: new HarmonyMethod(typeof(MapLifetime), nameof(DuringDraw)) { priority = Priority.Last });

        var map = c.Map;
        var bands = ABBands.CompOf(map);
        if (c.Parameter("uninstalled") == "1")
        {
            var patch = typeof(Patch_SunShadows_ABStackedRect);
            var rect = AccessTools.Method(AccessTools.TypeByName("Verse.SectionLayer_SunShadows"), "GetSunShadowsViewRect");
            rect.Invoke(null, new object[] { map, bands.RectOfBand(1) });
            c.Check("shadow memo populated without installing the renderer",
                !ABStackedWaylith.Installed && ReferenceEquals(Field(patch, "lastMap"), map));
        }
        var ground = bands.RectOfBand(1).First(x => x.Standable(map) && !x.Fogged(map) && !map.areaManager.BuildRoof[x]);
        var sky = bands.RectOfBand(2).First(x => x.Standable(map) && x.GetTerrain(map) != ABDefOf.AB_OpenAir);
        var pawn = c.SpawnPawn("observer", "Colonist", ground, Faction.OfPlayer);
        var target = c.SpawnPawn("focus", "Colonist", sky, Faction.OfPlayer);
        var prior = pawn.stances.curStance;
        var priorTarget = target.stances.curStance;
        var other = new Stance_Cooldown(60, pawn, null);
        var stance = new Stance_Cooldown(60, target, null);
        bool caught = false;
        nested = localized = bothLocalized = bothTargets = innerRestored = false;
        try
        {
            pawn.stances.SetStance(stance);
            target.stances.SetStance(other);
            outer = pawn;
            inner = target;
            PawnRenderUtility.DrawEquipmentAndApparelExtras(pawn, pawn.DrawPos, Rot4.North, default);
        }
        catch (DrawFault) { caught = true; }
        finally
        {
            outer = inner = null;
            target.stances.SetStance(priorTarget);
            pawn.stances.SetStance(prior);
        }
        c.Check("cross-floor draw reached the injected fault", caught && nested);
        focusRestored = localized && bothLocalized && bothTargets && innerRestored
            && stance.focusTarg.Thing == target && other.focusTarg.Thing == pawn;
        c.Event("nested-focus", new { localized, bothLocalized, bothTargets, innerRestored,
            unwound = stance.focusTarg.Thing == target && other.focusTarg.Thing == pawn });

        c.Check("generation registered a real sky fallback", MapLifetimeFixture.Registrations > 0);
        c.Check("dressing saw generation parameters", MapLifetimeFixture.DressingSteps > 0);
        callbacksReleased = Count(MapLifetimeFixture.Dressing, "floraFallbacks") == 0
            && Count(MapLifetimeFixture.Dressing, "ranSteps") == 0;

        new Designator_AreaBuildRoof().CanDesignateCell(ground);
        c.Check("clamp holds the outgoing map and bands", Field(typeof(ABDesignatorClamp), "cachedMap") == map
            && Field(typeof(ABDesignatorClamp), "cachedBands") == bands);
        // No optional mod required. Use a vanilla designation for the two cached corners.
        var renderer = typeof(ProgressRendererCompat);
        AccessTools.Method(renderer, "NotifyRenderingChanged").Invoke(null, new object[] { bands, true });
        AccessTools.Method(renderer, "BandCorners").Invoke(null, new object[] {
            map.designationManager, bands.RectOfBand(1), DesignationDefOf.Mine });
        c.Check("interrupted capture holds both corners", Field(renderer, "pinnedMap") == map
            && Count(renderer, "pinnedMarkers") == 2);
        StageTransit(pawn);
        c.Check("hold, clip and interrupted tick buffers populated", ABWormholePather.IsCrossing(pawn)
            && Count(typeof(ABWormholePather), "crossingsToTick") == 1
            && Count(typeof(ABStairAnim), "clips") == 1 && Count(typeof(ABStairAnim), "pendingWrites") == 1);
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
        if (c.Parameter("uninstalled") == "1")
            c.Check("shadow memo held until clear without installation", primed && !ABStackedWaylith.Installed);
        else
        {
            int retireCalls = System.Threading.Volatile.Read(ref retired) - beforeRetired;
            string[] later = OutgoingRoots();
            c.Check("capture and payload disposal observed after clear", retireCalls > 0 &&
                afterMaintenance != null && afterMaintenance.Length == 0 && later.Length == 0,
                new { atClear, afterMaintenance, later, retireCalls });
        }
        c.Check("incoming component and surface biome resolve", bands == c.Map.GetComponent<ABBandMap>()
            && c.Map.BiomeAt(bands.RectOfBand(1).CenterCell) == c.Map.Biome);
        c.Check("draw, carve and outgoing game released their references",
            focusRestored && callbacksReleased && retained != null && retained.Length == 0,
            new { focusRestored, callbacksReleased, retained });
    }
}
