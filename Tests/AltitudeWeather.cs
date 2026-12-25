using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using Verse;

public class AltitudeWeatherFixture : FixtureProvider
{
    internal const float SurfaceC = 12f;
    internal const float ColdC = -12f;
    internal const int MinLevel = -3;
    internal const int MaxLevel = 3;
    internal static readonly int[] Levels = Enumerable.Range(MinLevel, 7).ToArray();

    public override FixtureContract Contract => new FixtureContract
    {
        Id = "aasb-altitude-weather",
        Version = "3",
        Intent = "Exercise temperature and snow on a terrestrial seven-floor map",
        HorizonTicks = 9600,
        Capabilities = new[] { "generated-map", "environment", "save-reload" },
        Interventions = new[]
        {
            "controlled-generation-temperature", "prepared-floor-and-roof-probes", "isolated-weather-and-wildlife",
            "controlled-outdoor-temperature",
            "controlled-room-temperature", "controlled-hud-mouse-cell", "observed-overlay-dispatch",
            "prepared-melt-depth", "direct-weather-transitions",
        },
        Invariants = new Dictionary<string, double> { { "bandCount", 7 }, { "surfaceBand", 3 }, { "surfaceC", SurfaceC }, { "coldC", ColdC } },
    };

    internal static ABBandMap Bands(Map map) => map.GetComponent<ABBandMap>();
    internal static IntVec3 Cell(Map map, int level, int xOffset = 0)
    {
        var bands = Bands(map);
        return bands.RectOfBand(bands.surfaceBand + level).CenterCell + new IntVec3(xOffset, 0, 0);
    }

    internal static IntVec3 Interior(Map map) => Cell(map, MaxLevel, 15);
    internal static IntVec3 Roofed(Map map) => Cell(map, MaxLevel, 8);
    internal static IntVec3 UnderFloor(Map map) => Cell(map, 2, -5);
    internal static IntVec3 UnderDistantFloor(Map map) => Cell(map, 1, -4);
    internal static IntVec3 Exposed(Map map, int level) => Cell(map, level, level == MaxLevel ? 0 : level + 1);

    public override void Setup(Context c)
    {
        var settings = ABMod.Settings;
        var biome = c.Def<BiomeDef>("Desert");
        var floors = (settings.upperLevels, settings.lowerLevels, settings.allowMoreFloors);
        float? oldTemperature = biome.constantOutdoorTemperature;
        var tile = Enumerable.Range(0, Find.WorldGrid.TilesCount).First(i =>
            Find.WorldGrid[i].PrimaryBiome == biome && Find.WorldGrid[i].hilliness == Hilliness.Mountainous
            && !Find.WorldObjects.AnyWorldObjectAt(i) && GenTemperature.MinTemperatureAtTile(i) > 0f);
        var parent = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
        parent.Tile = tile;
        parent.SetFaction(Faction.OfPlayer);
        Find.WorldObjects.Add(parent);
        c.ReleaseEnvironment();

        Map map;
        float actualGenerationC;
        try
        {
            settings.upperLevels = settings.lowerLevels = MaxLevel;
            settings.allowMoreFloors = false;
            biome.constantOutdoorTemperature = ColdC;
            map = MapGenerator.GenerateMap(new IntVec3(84, 1, 84), parent, parent.MapGeneratorDef);
            actualGenerationC = map.mapTemperature.OutdoorTemp;
        }
        finally
        {
            (settings.upperLevels, settings.lowerLevels, settings.allowMoreFloors) = floors;
            biome.constantOutdoorTemperature = oldTemperature;
        }
        Current.Game.CurrentMap = map;
        c.Rebind(false);
        if (Bands(map)?.bandCount != 7 || Bands(map).surfaceBand != 3)
            throw new Unsupported("Expected three generated floors each side of the surface");

        c.ConfigureEnvironment(new EnvironmentPolicy
        {
            OutdoorC = SurfaceC, Storyteller = false, RandomDiseases = false,
            RandomMentalStates = false, SuppressWildlife = true,
        });
        AltitudeWeather.SetWeather(map, c.Def<WeatherDef>("Clear"));
        var bands = Bands(map);
        var seeded = Levels.Select(level =>
        {
            var cells = bands.RectOfBand(bands.surfaceBand + level).Cells.Where(x => map.snowGrid.GetDepth(x) > 0f).ToArray();
            return new { level, count = cells.Length, roofed = cells.Count(x => x.Roofed(map)),
                unsuitable = cells.Count(x => !x.GetTerrain(map).holdSnowOrSand),
                maxDepth = cells.Select(x => map.snowGrid.GetDepth(x)).DefaultIfEmpty().Max() };
        }).ToArray();
        foreach (var result in seeded)
            c.Check($"generation snow at {result.level}",
                result.count == 0,
                result);
        c.Check("generated at the requested outdoor temperature", actualGenerationC == ColdC,
            new { actualGenerationC, expected = ColdC });
        c.Event("weather-generation", new { tile, bands.bandCount, bands.surfaceBand, actualGenerationC, seeded,
            packages = LoadedModManager.RunningModsListForReading.Select(m => m.PackageId).ToArray() });

        var gravel = c.Def<TerrainDef>("Gravel");
        foreach (int level in Levels)
        {
            var centre = Cell(map, level);
            var pad = level < 0
                ? new CellRect(0, centre.z - 6, map.Size.x, 13)
                : CellRect.CenteredOn(centre, 6);
            PreparePad(map, pad, gravel);
        }
        PreparePad(map, CellRect.CenteredOn(Interior(map), 5), gravel);
        var roomRect = CellRect.CenteredOn(Interior(map), 2);
        foreach (var cell in roomRect.EdgeCells)
        {
            var wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel);
            wall.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(wall, cell, map);
        }
        foreach (var cell in roomRect)
            map.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
        var pillar = Roofed(map) + IntVec3.North;
        PreparePad(map, CellRect.CenteredOn(pillar, 1), gravel);
        GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), pillar, map);
        map.roofGrid.SetRoof(Roofed(map), RoofDefOf.RoofConstructed);
        for (int level = 0; level < MaxLevel; level++)
        {
            var exposed = Exposed(map, level);
            for (int above = level + 1; above <= MaxLevel; above++)
                map.terrainGrid.SetTerrain(bands.Translate(exposed, bands.surfaceBand + above), ABDefOf.AB_OpenAir);
        }
        map.terrainGrid.SetTerrain(bands.Translate(UnderDistantFloor(map), bands.surfaceBand + 2), ABDefOf.AB_OpenAir);
        map.roofCollapseBuffer.Clear();
        map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
        c.Event("weather-rooms-setup", new { room = RoomState(map, Interior(map)),
            roofed = RoomState(map, Roofed(map)), perimeter = roomRect.EdgeCells.Count(x => x.GetEdifice(map) != null) });
        var colonist = c.SpawnPawn("colonist", "Colonist", Cell(map, 0), Faction.OfPlayer);
        c.Check("disposable settlement has a spawned colonist", colonist.Spawned && colonist.Map == map);
    }

    internal static object RoomState(Map map, IntVec3 cell)
    {
        var room = cell.GetRoom(map);
        return new { cell = cell.ToString(), roofed = cell.Roofed(map), fogged = cell.Fogged(map),
            count = room?.CellCount, open = room?.OpenRoofCount, outdoor = room?.UsesOutdoorTemperature,
            edge = room?.TouchesMapEdge, labelOutdoor = room?.PsychologicallyOutdoors };
    }

    private static void PreparePad(Map map, CellRect area, TerrainDef terrain)
    {
        foreach (var cell in area)
        {
            foreach (var thing in cell.GetThingList(map).ToArray())
            {
                if (thing is Pawn)
                    throw new Unsupported($"Pawn on weather probe at {cell}");
                if (thing.def.destroyable)
                    thing.Destroy();
                else
                    thing.DeSpawn();
            }
            map.roofGrid.SetRoof(cell, null);
            map.terrainGrid.SetTerrain(cell, terrain);
            map.fogGrid.Unfog(cell);
        }
    }

    public override void Validate(Context c, string stage)
    {
        var bands = Bands(c.Map);
        bool passed = bands?.bandCount == 7 && bands.surfaceBand == 3
            && Math.Abs(c.Map.mapTemperature.OutdoorTemp - SurfaceC) < 0.01f;
        c.Check($"weather fixture at {stage}", passed);
        c.Event("fixture-validation", new { stage, supported = true, passed, invariants = Contract.Invariants });
    }
}

public sealed class AltitudeWeather : Rwtf.Scenario
{
    public override string Id => "aasb.altitude-weather";
    public override string Intent => "Read floor weather through native temperature, HUD, overlay and steady effects entry points";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "brrainz.harmony" };
    public override string[] RequiredCapabilities => new[] { "generated-map", "environment", "save-reload" };
    public override FixtureProvider Fixture => new AltitudeWeatherFixture();

    private const string ProbeOwner = "rwtf.aasb.altitude-weather";
    private static IntVec3 mouseCell;
    private static readonly List<(WeatherOverlayDualPanner Overlay, float Alpha)> OverlayCalls = new();
    private float finalSnow;
    private int mapId;

    private static void SupplyMouseCell(ref IntVec3 __result) => __result = mouseCell;

    private static void ObserveOverlay(WeatherOverlayDualPanner __instance)
    {
        if ((__instance is WeatherOverlay_Rain or WeatherOverlay_SnowGentle) && __instance.worldOverlayMat != null)
            OverlayCalls.Add((__instance, __instance.worldOverlayMat.color.a));
    }

    private static bool IsOutdoor(Map map, IntVec3 cell) => cell.GetRoom(map)?.UsesOutdoorTemperature != false;
    private static bool Near(float a, float b) => Math.Abs(a - b) < 0.002f;

    private static void ExpectDisplay(Context c, System.Reflection.MethodInfo getter, IntVec3 cell,
        string label, float celsius)
    {
        mouseCell = cell;
        string actual = (string)getter.Invoke(null, null);
        string expected = label + " " + celsius.ToStringTemperature("F0");
        c.Check("temperature display at " + cell, actual == expected, new { actual, expected });
    }

    private static void CheckTemperatureView(Context c)
    {
        var map = c.Map;
        var bands = AltitudeWeatherFixture.Bands(map);
        var getter = AccessTools.Method(typeof(GlobalControls), "TemperatureString");
        var harmony = new Harmony(ProbeOwner);
        int oldBand = ABBandView.CurrentBand(map);
        string outside = "Outdoors".Translate().CapitalizeFirst();
        float expected = map.mapTemperature.OutdoorTemp;
        try
        {
            harmony.Patch(AccessTools.Method(typeof(UI), nameof(UI.MouseCell), Type.EmptyTypes),
                postfix: new HarmonyMethod(typeof(AltitudeWeather), nameof(SupplyMouseCell)) { priority = Priority.Last });
            foreach (int level in AltitudeWeatherFixture.Levels)
            {
                var cell = AltitudeWeatherFixture.Cell(map, level);
                bool found = GenTemperature.TryGetTemperatureForCell(cell, map, out float actual);
                c.Check($"outdoor temperature at {level}", IsOutdoor(map, cell) && found && Near(expected, actual),
                    new { cell = cell.ToString(), found, expected, actual, roofed = cell.Roofed(map) });
                bands.Open(bands.surfaceBand + level);
                c.Check($"view selected at {level}",
                    ABBandView.SetBand(map, bands.surfaceBand + level, preserveXZ: false) && ABBandView.CurrentLevel(map) == level);
                ExpectDisplay(c, getter, cell, outside, expected);
                ExpectDisplay(c, getter, new IntVec3(-8, 0, cell.z), outside, expected);
            }

            var interior = AltitudeWeatherFixture.Interior(map);
            var room = interior.GetRoom(map);
            c.Event("weather-room-assert", AltitudeWeatherFixture.RoomState(map, interior));
            if (room == null || room.UsesOutdoorTemperature || room.PsychologicallyOutdoors || !interior.Roofed(map))
                throw new Unsupported("The upper room probe must be a fully enclosed indoor room");
            foreach (float roomTemperature in new[] { 4f, 21f })
            {
                room.Temperature = roomTemperature;
                bool indoorFound = GenTemperature.TryGetTemperatureForCell(interior, map, out float indoor);
                c.Check($"upper interior reports {roomTemperature} C", indoorFound && Near(roomTemperature, indoor),
                    new { indoor, room = room.Temperature });
                ExpectDisplay(c, getter, interior, "Indoors".Translate(), roomTemperature);
            }
        }
        finally
        {
            harmony.UnpatchAll(ProbeOwner);
            ABBandView.SetBand(map, oldBand, preserveXZ: false);
        }
    }

    internal static void SetWeather(Map map, WeatherDef weather)
    {
        map.weatherManager.TransitionTo(weather);
        // With both weather slots equal, rates do not depend on the fade progress.
        map.weatherManager.TransitionTo(weather);
    }

    private static void CheckOverlays(Context c, WeatherDef weather, string stage)
    {
        var map = c.Map;
        var bands = AltitudeWeatherFixture.Bands(map);
        int oldBand = ABBandView.CurrentBand(map);
        var harmony = new Harmony(ProbeOwner);
        try
        {
            harmony.Patch(AccessTools.Method(typeof(WeatherOverlayDualPanner), nameof(WeatherOverlayDualPanner.DrawOverlay)),
                prefix: new HarmonyMethod(typeof(AltitudeWeather), nameof(ObserveOverlay)));
            map.skyManager.SkyManagerUpdate();
            foreach (int level in AltitudeWeatherFixture.Levels)
            {
                int band = bands.surfaceBand + level;
                bands.Open(band);
                ABBandView.SetBand(map, band, preserveXZ: false);
                OverlayCalls.Clear();
                map.weatherManager.DrawAllWeather();
                bool expected = level < 0 ? OverlayCalls.Count == 0
                    : OverlayCalls.Count > 0 && OverlayCalls.All(call =>
                        call.Alpha > 0f && weather.Worker.overlays.Contains(call.Overlay));
                c.Check($"{stage} native precipitation overlay at {level}",
                    ABBandView.CurrentLevel(map) == level && expected,
                    new { overlays = OverlayCalls.Select(call => new { kind = call.Overlay.GetType().Name, call.Alpha }).ToArray() });
            }
        }
        finally
        {
            harmony.UnpatchAll(ProbeOwner);
            OverlayCalls.Clear();
            ABBandView.SetBand(map, oldBand, preserveXZ: false);
        }
    }

    private static void WaitForCellSweeps(Context c, int sweeps, string stage)
    {
        // Vanilla visits consecutive shuffled cells, ceil(map.Area * 0.0006) per tick.
        int cellsPerTick = (int)Math.Ceiling(c.Map.Area * 0.0006f);
        int ticks = sweeps * (int)Math.Ceiling((double)c.Map.Area / cellsPerTick);
        int end = c.Tick + ticks;
        c.Wait(() => c.Tick >= end, ticks + 1, 120, stage);
    }

    private static void CheckCoverage(Context c, IntVec3 cell, bool localRoof, params int[] solidLevels)
    {
        var map = c.Map;
        var bands = AltitudeWeatherFixture.Bands(map);
        int level = bands.LevelOf(cell);
        var actualSolidLevels = AltitudeWeatherFixture.Levels.Where(above => above > level &&
            ABBands.IsSolid(bands, map.terrainGrid, bands.Translate(cell, bands.surfaceBand + above))).ToArray();
        c.Check("precipitation probe coverage at " + cell,
            cell.Roofed(map) == localRoof && actualSolidLevels.SequenceEqual(solidLevels)
                && IsOutdoor(map, cell) && cell.GetTerrain(map).holdSnowOrSand,
            new { localRoof = cell.Roofed(map), actualSolidLevels, solidLevels, outdoor = IsOutdoor(map, cell) });
    }

    private static void CheckRain(Context c, WeatherDef rain, string stage, float outdoorC, int sweeps)
    {
        var map = c.Map;
        c.ConfigureEnvironment(null, outdoorC);
        SetWeather(map, rain);
        c.Check(stage + " has rain and zero native snowfall", Near(map.mapTemperature.OutdoorTemp, outdoorC)
            && map.weatherManager.RainRate > 0.001f && Near(map.weatherManager.SnowRate, 0f));
        CheckOverlays(c, rain, stage);
        WaitForCellSweeps(c, sweeps, stage);
        float totalDepth = map.snowGrid.TotalDepth;
        c.Check(stage + " leaves the entire map without snow", Near(totalDepth, 0f), new { totalDepth });
    }

    public override void Assert(Context c)
    {
        var map = c.Map;
        mapId = map.uniqueID;
        var exposed = AltitudeWeatherFixture.Levels.Where(level => level >= 0).Select(level => AltitudeWeatherFixture.Exposed(map, level)).ToArray();
        var roofed = AltitudeWeatherFixture.Roofed(map);
        var underFloor = AltitudeWeatherFixture.UnderFloor(map);
        var underDistantFloor = AltitudeWeatherFixture.UnderDistantFloor(map);
        var interior = AltitudeWeatherFixture.Interior(map);
        var basement = AltitudeWeatherFixture.Cell(map, -1);
        var rain = c.Def<WeatherDef>("Rain");
        var snow = c.Def<WeatherDef>("SnowGentle");

        foreach (var cell in exposed)
            CheckCoverage(c, cell, false);
        CheckCoverage(c, roofed, true);
        CheckCoverage(c, underFloor, false, 3);
        CheckCoverage(c, underDistantFloor, false, 3);
        c.Check("basement snow probe is unroofed and thermally open",
            !basement.Roofed(map) && IsOutdoor(map, basement) && basement.GetTerrain(map).holdSnowOrSand);

        CheckTemperatureView(c);
        CheckRain(c, rain, "warm rain", AltitudeWeatherFixture.SurfaceC, 1);
        // Two sweeps also catch the old conversion hook, which took time to arm.
        CheckRain(c, rain, "subzero rain", AltitudeWeatherFixture.ColdC, 2);

        SetWeather(map, snow);
        c.Check("native snowfall rate is active", map.weatherManager.SnowRate > 0.001f);
        CheckOverlays(c, snow, "native snow");
        WaitForCellSweeps(c, 1, "native snowfall");
        foreach (var cell in exposed)
        {
            float depth = map.snowGrid.GetDepth(cell);
            c.Check("native snow accumulates on exposed floor at " + cell, depth > 0f, new { depth });
        }
        foreach (var cell in new[] { roofed, underFloor, underDistantFloor, interior, basement })
        {
            float depth = map.snowGrid.GetDepth(cell);
            c.Check("native snow leaves protected probe clear at " + cell, Near(depth, 0f), new { depth });
        }

        c.ConfigureEnvironment(null, AltitudeWeatherFixture.SurfaceC);
        SetWeather(map, c.Def<WeatherDef>("Clear"));
        // Restore the heated room after the cold weather stages so its snow can melt.
        interior.GetRoom(map).Temperature = 21f;
        var outdoorMeltCells = AltitudeWeatherFixture.Levels.Select(level => AltitudeWeatherFixture.Cell(map, level))
            .Concat(exposed).Distinct().ToArray();
        foreach (var cell in outdoorMeltCells.Append(interior))
            map.snowGrid.SetDepth(cell, 0.8f);
        WaitForCellSweeps(c, 1, "clear weather melt");
        // The sweep visits each cell once or twice. Vanilla melts 0.0058 × 12 °C per visit.
        float melt = 0.0058f * AltitudeWeatherFixture.SurfaceC;
        foreach (var cell in outdoorMeltCells)
        {
            float depth = map.snowGrid.GetDepth(cell);
            c.Check("clear weather melt at " + cell, IsOutdoor(map, cell)
                && (Near(depth, 0.8f - melt) || Near(depth, 0.8f - 2f * melt)),
                new { depth, initialDepth = 0.8f, melt });
        }
        float insideDepth = map.snowGrid.GetDepth(interior);
        c.Check("upper interior melts snow at room temperature", !IsOutdoor(map, interior)
            && insideDepth < 0.799f, new { insideDepth, roomC = interior.GetRoom(map).Temperature });
        finalSnow = map.snowGrid.GetDepth(AltitudeWeatherFixture.Cell(map, 3));
    }

    public override void AfterReload(Context c)
    {
        var map = c.Map;
        var bands = AltitudeWeatherFixture.Bands(map);
        var peak = AltitudeWeatherFixture.Cell(map, 3);
        var colonist = c.Subject<Pawn>("colonist");
        c.Check("weather map and colonist reloaded", map.uniqueID == mapId && colonist.Map == map && colonist.Spawned);
        c.Check("peak snow depth survives reload", Near(map.snowGrid.GetDepth(peak), finalSnow),
            new { before = finalSnow, after = map.snowGrid.GetDepth(peak) });
        bool found = GenTemperature.TryGetTemperatureForCell(peak, map, out float actual);
        float expected = map.mapTemperature.OutdoorTemp;
        c.Check("peak outdoor temperature survives reload", found && Near(actual, expected), new { actual, expected });
    }
}

public sealed class SimpleFXWeatherFixture : AltitudeWeatherFixture
{
    public override FixtureContract Contract
    {
        get
        {
            var contract = base.Contract;
            contract.Id = "aasb-simplefx-weather";
            contract.Intent = "Exercise the registered SimpleFX hooks on a generated settlement";
            contract.Interventions = contract.Interventions.Concat(new[]
            {
                "controlled-camera-rectangle", "controlled-world-tile-temperature",
                "temporary-nonbanded-map", "scoped-simplefx-settings-and-observers",
            }).ToArray();
            return contract;
        }
    }
}

public sealed class SimpleFXWeather : Rwtf.Scenario
{
    private const string ProbeOwner = "rwtf.aasb.simplefx-weather";
    private const string ModOwner = "astryl.asabovesobelow";
    private const string VaporType = "SimpleFxVapor.Patch_DoCellSteadyEffects";
    private const string SplashesType = "SimpleFxSplashes.SplashesUtility";

    private static CellRect cameraRect;
    private static bool ranOriginal;
    private static readonly List<string> glow = new();

    public override string Id => "aasb.simplefx-weather";
    public override string Intent => "Check floor filtering and Vapor cold-glow dispatch through installed patches";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "brrainz.harmony" };
    public override string[] RequiredCapabilities => new[] { "generated-map", "environment", "save-reload" };
    public override FixtureProvider Fixture => new SimpleFXWeatherFixture();

    private static void SupplyView(ref CellRect __result) => __result = cameraRect;
    private static void ObserveOriginal(bool __runOriginal) => ranOriginal = __runOriginal;

    private static void ObserveFleck(FleckCreationData fleckData)
    {
        string def = fleckData.def.defName;
        if (def == "Owl_ColdGlow" || def == "Owl_VeryColdGlow")
            glow.Add(def);
    }

    private static MethodInfo FindHook(Context c, string typeName, string methodName, params Type[] args)
    {
        var type = c.OptionalType(typeName);
        if (type == null)
            throw new Unsupported("Missing optional package type " + typeName);
        var method = AccessTools.Method(type, methodName, args);
        if (method == null)
            throw new Unsupported("Missing optional package method " + methodName);
        var prefixes = Harmony.GetPatchInfo(method)?.Prefixes
            .Where(p => p.owner == ModOwner)
            .Select(p => p.PatchMethod).ToArray() ?? Array.Empty<MethodInfo>();
        c.Check("normal startup prefix for " + methodName,
            prefixes.Length == 1 && prefixes[0].DeclaringType == typeof(SimpleFXCompat),
            new { assembly = type.Assembly.GetName().Name, target = method.ToString(),
                prefixes = prefixes.Select(p => p.ToString()).ToArray() });
        return method;
    }

    private static void ProbeVapor(Context c, string label, Action trigger, bool original, string expected = null)
    {
        glow.Clear();
        ranOriginal = false;
        trigger();
        c.Check(label, ranOriginal == original && (expected == null ? glow.Count == 0 :
            glow.Count == 1 && glow[0] == expected),
            new { ranOriginal, expectedOriginal = original, flecks = glow.ToArray(), expected });
    }

    private static void ProbeSplashes(Context c, MethodInfo splashes, Map map, string label, bool original)
    {
        ranOriginal = false;
        splashes.Invoke(null, new object[] { map });
        c.Check(label, ranOriginal == original, new { ranOriginal, expectedOriginal = original });
    }

    private static Map GenerateNonbandedMap(BiomeDef biome)
    {
        var tile = Enumerable.Range(0, Find.WorldGrid.TilesCount).First(i =>
            Find.WorldGrid[i].PrimaryBiome == biome && !Find.WorldObjects.AnyWorldObjectAt(i));
        var parent = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
        parent.Tile = tile;
        parent.SetFaction(Faction.OfPlayer);
        Find.WorldObjects.Add(parent);
        var settings = ABMod.Settings;
        var floors = (settings.upperLevels, settings.lowerLevels);
        try
        {
            settings.upperLevels = settings.lowerLevels = 0;
            return MapGenerator.GenerateMap(new IntVec3(84, 1, 84), parent, parent.MapGeneratorDef);
        }
        finally
        {
            (settings.upperLevels, settings.lowerLevels) = floors;
        }
    }

    public override void Assert(Context c)
    {
        if (c.Parameter("simplefx") == "absent")
        {
            c.Check("both SimpleFX packages absent", c.OptionalType(VaporType) == null && c.OptionalType(SplashesType) == null);
            c.Check("weather remains enabled with SimpleFX absent", ABGuard.On(ABGuard.Weather));
            return;
        }

        var vapor = FindHook(c, VaporType, "ColdGlow", typeof(IntVec3), typeof(float), typeof(Map));
        var splashes = FindHook(c, SplashesType, "ProcessSplashes", typeof(Map));
        var considerOutdoors = AccessTools.Field(c.OptionalType("SimpleFxVapor.ModSettings_SimpleFxVapor"), "considerOutdoors");
        var steady = AccessTools.Method(typeof(SteadyEnvironmentEffects), "DoCellSteadyEffects", new[] { typeof(IntVec3) });
        c.Check("real Vapor steady-effects transpiler registered",
            Harmony.GetPatchInfo(steady)?.Transpilers.Any(p => p.PatchMethod.DeclaringType == vapor.DeclaringType) == true);
        c.Def<FleckDef>("Owl_ColdGlow");
        c.Def<FleckDef>("Owl_VeryColdGlow");

        var map = c.Map;
        var bands = AltitudeWeatherFixture.Bands(map);
        var flat = GenerateNonbandedMap(c.Def<BiomeDef>("Desert"));
        c.Check("generated nonbanded map", flat != map && !AltitudeWeatherFixture.Bands(flat).Banded);
        Current.Game.CurrentMap = map;
        int priorBand = ABBandView.CurrentBand(map);
        bool savedSetting = (bool)considerOutdoors.GetValue(null);
        var tile = Find.WorldGrid[map.Tile];
        float savedTileC = tile.temperature;
        var tileTemps = Find.World.GetComponent<TileTemperaturesComp>();
        var roomCell = AltitudeWeatherFixture.Interior(map);
        var room = roomCell.GetRoom(map);
        if (room == null || room.UsesOutdoorTemperature || !roomCell.Roofed(map))
            throw new Unsupported("Expected a fully enclosed room for the steady-effects probe");
        float savedRoomC = room.Temperature;

        var harmony = new Harmony(ProbeOwner);
        HarmonyMethod Observer(string method) => new HarmonyMethod(typeof(SimpleFXWeather), method) { priority = Priority.Last };
        Action ColdGlow(Map target, IntVec3 cell, float temperature) =>
            () => vapor.Invoke(null, new object[] { cell, temperature, target });
        try
        {
            harmony.Patch(AccessTools.PropertyGetter(typeof(CameraDriver), nameof(CameraDriver.CurrentViewRect)),
                postfix: Observer(nameof(SupplyView)));
            harmony.Patch(AccessTools.Method(typeof(FleckManager), nameof(FleckManager.CreateFleck)),
                postfix: Observer(nameof(ObserveFleck)));
            harmony.Patch(vapor, postfix: Observer(nameof(ObserveOriginal)));
            harmony.Patch(splashes, postfix: Observer(nameof(ObserveOriginal)));

            int upper = bands.surfaceBand + AltitudeWeatherFixture.MaxLevel;
            ABBandView.SetBand(map, upper, preserveXZ: false);
            var floor = bands.RectOfBand(upper);
            var visible = AltitudeWeatherFixture.Exposed(map, AltitudeWeatherFixture.MaxLevel);
            var hidden = new IntVec3(visible.x, 0, bands.RectOfBand(upper - 1).maxZ);
            var gutter = new IntVec3(visible.x, 0, floor.maxZ + 1);
            var outOfBounds = new IntVec3(-1, 0, floor.minZ);
            var offCamera = new IntVec3(floor.maxX, 0, floor.minZ);
            cameraRect = CellRect.FromLimits(1, floor.minZ, roomCell.x, roomCell.z);
            c.Check("visible and adjacent floor probes inside expanded camera",
                ABBandView.CurrentBand(map) == upper && !visible.Roofed(map) && hidden.InBounds(map) && !bands.InGutter(hidden) &&
                bands.BandOf(hidden) != upper && gutter.InBounds(map) && bands.BandOf(gutter) == upper &&
                bands.InGutter(gutter) && !outOfBounds.InBounds(map) &&
                new[] { visible, hidden, gutter, outOfBounds }.All(cell =>
                    Find.CameraDriver.CurrentViewRect.ExpandedBy(64).Contains(cell)));
            considerOutdoors.SetValue(null, false);
            ProbeVapor(c, "cold visible outdoors", ColdGlow(map, visible, -4f), true, "Owl_ColdGlow");
            ProbeVapor(c, "very cold visible outdoors", ColdGlow(map, visible, -12f), true, "Owl_VeryColdGlow");
            ProbeVapor(c, "warm visible outdoors", ColdGlow(map, visible, 12f), true);
            ProbeVapor(c, "cold hidden floor", ColdGlow(map, hidden, -12f), false);
            ProbeVapor(c, "warm hidden floor", ColdGlow(map, hidden, 12f), false);
            ProbeVapor(c, "gutter", ColdGlow(map, gutter, -12f), false);
            ProbeVapor(c, "out of bounds", ColdGlow(map, outOfBounds, -12f), false);

            cameraRect = new CellRect(1, floor.minZ, 1, 1);
            c.Check("off-camera probe is on the visible floor outside Vapor's expanded camera",
                offCamera.InBounds(map) && bands.BandOf(offCamera) == upper &&
                !Find.CameraDriver.CurrentViewRect.ExpandedBy(64).Contains(offCamera));
            ProbeVapor(c, "off camera on visible floor", ColdGlow(map, offCamera, -12f), true);

            cameraRect = CellRect.CenteredOn(roomCell, 1);
            var steadyEffects = new SteadyEnvironmentEffects(map);
            Action sampleRoom = () => steady.Invoke(steadyEffects, new object[] { roomCell });
            room.Temperature = 4f;
            ProbeVapor(c, "warm room through steady effects", sampleRoom, true);
            room.Temperature = -12f;
            ProbeVapor(c, "cold room through steady effects", sampleRoom, true, "Owl_VeryColdGlow");

            considerOutdoors.SetValue(null, true);
            foreach (float worldC in new[] { 50f, -50f })
            {
                tile.temperature = worldC;
                tileTemps.ClearCaches();
                float actual = tileTemps.GetOutdoorTemp(new PlanetTile(map.Tile.tileId));
                c.Check("world tile matches requested sign " + worldC, (actual > 0f) == (worldC > 0f),
                    new { actual, worldC, mapOutdoor = map.mapTemperature.OutdoorTemp });
                ProbeVapor(c, "considerOutdoors with tile temperature " + worldC, sampleRoom, true,
                    worldC > 0f ? "Owl_VeryColdGlow" : null);
            }

            considerOutdoors.SetValue(null, false);
            Current.Game.CurrentMap = flat;
            cameraRect = CellRect.CenteredOn(flat.Center, 1);
            ProbeVapor(c, "noncurrent banded map", ColdGlow(map, roomCell, -12f), false);
            ProbeVapor(c, "nonbanded current map", ColdGlow(flat, flat.Center, -4f), true, "Owl_ColdGlow");
            ProbeSplashes(c, splashes, flat, "splashes pass on a nonbanded map", true);
            Current.Game.CurrentMap = map;
            ProbeSplashes(c, splashes, map, "splashes pass on the upper floor", true);
            ABBandView.SetBand(map, bands.surfaceBand, preserveXZ: false);
            ProbeSplashes(c, splashes, map, "splashes pass on the surface", true);
            bands.Open(bands.surfaceBand - 1);
            c.Check("viewing underground", ABBandView.SetBand(map, bands.surfaceBand - 1, preserveXZ: false));
            ProbeSplashes(c, splashes, map, "splashes are suppressed underground", false);
        }
        finally
        {
            harmony.UnpatchAll(ProbeOwner);
            glow.Clear();
            considerOutdoors.SetValue(null, savedSetting);
            tile.temperature = savedTileC;
            tileTemps.ClearCaches();
            room.Temperature = savedRoomC;
            Current.Game.CurrentMap = map;
            ABBandView.SetBand(map, priorBand, preserveXZ: false);
        }
    }
}

/// <summary>Wind turbines follow vanilla on every floor, and only their own floor blocks them.</summary>
public sealed class WindTurbines : Rwtf.Scenario
{
    public override string Id => "aasb.wind-turbines";
    public override string Intent => "Turbine output matches vanilla on every floor and ignores obstacles on other floors";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "brrainz.harmony" };
    public override string[] RequiredCapabilities => new[] { "generated-map", "environment", "save-reload" };
    public override FixtureProvider Fixture => new AltitudeWeatherFixture();

    private const float RatedWatts = 2300f;
    private static readonly FieldInfo WindSpeed = AccessTools.Field(typeof(WindManager), "cachedWindSpeed");
    private static readonly FieldInfo SinceUpdate = AccessTools.Field(typeof(CompPowerPlantWind), "ticksSinceWeatherUpdate");

    /// <summary>Clears the wind path on the turbine's own floor and spawns a north-facing turbine.</summary>
    private static CompPowerPlantWind Spawn(Map map, IntVec3 at)
    {
        var bands = AltitudeWeatherFixture.Bands(map);
        var path = new CellRect(at.x - 4, at.z - 8, 9, 21).ClipInsideRect(bands.RectOfBand(bands.BandOf(at)));
        foreach (var cell in path)
        {
            foreach (var thing in cell.GetThingList(map).ToArray())
                if (!thing.Destroyed && thing.def.destroyable)
                    thing.Destroy();
            map.terrainGrid.SetTerrain(cell, TerrainDefOf.Concrete);
        }
        SetRoof(map, path, null);
        var turbine = ThingMaker.MakeThing(ThingDef.Named("WindTurbine"));
        turbine.SetFaction(Faction.OfPlayer);
        GenSpawn.Spawn(turbine, at, map, Rot4.North);
        return turbine.TryGetComp<CompPowerPlantWind>();
    }

    private static void SetRoof(Map map, CellRect cells, RoofDef roof)
    {
        foreach (var cell in cells)
            map.roofGrid.SetRoof(cell, roof);
        map.roofCollapseBuffer.Clear();
    }

    /// <summary>One vanilla output update at the given wind speed, then one tick to apply it.</summary>
    private static void Expect(Context c, string name, CompPowerPlantWind comp, float wind, float expected)
    {
        WindSpeed.SetValue(comp.parent.Map.windManager, wind);
        comp.PowerOn = true;
        SinceUpdate.SetValue(comp, comp.updateWeatherEveryXTicks);
        comp.CompTick();
        comp.CompTick();
        c.Check(name, Math.Abs(comp.PowerOutput - expected) < 0.5f,
            new { wind, expected, actual = comp.PowerOutput, inspect = comp.CompInspectStringExtra() });
    }

    public override void Assert(Context c)
    {
        var map = c.Map;
        var bands = AltitudeWeatherFixture.Bands(map);
        foreach (int level in AltitudeWeatherFixture.Levels)
        {
            var at = AltitudeWeatherFixture.Cell(map, level, -25);
            var comp = Spawn(map, at);
            Expect(c, $"normal wind at {level}", comp, 1f, RatedWatts);
            Expect(c, $"wind above vanilla's cap at {level}", comp, 2f, RatedWatts * 1.5f);
            SetRoof(map, CellRect.SingleCell(at + new IntVec3(0, 0, 5)), RoofDefOf.RoofConstructed);
            Expect(c, $"one roofed cell at {level}", comp, 1f, RatedWatts * 0.8f);
            SetRoof(map, new CellRect(at.x - 3, at.z - 6, 7, 18), RoofDefOf.RoofRockThick);
            Expect(c, $"rock roof at {level}", comp, 1f, 0f);
            comp.parent.Destroy();
        }

        // The turbine sits 5 rows below the top of its floor, so its path crosses the seam.
        var own = bands.RectOfBand(bands.surfaceBand + 1);
        var next = bands.RectOfBand(bands.surfaceBand + 2);
        var edge = Spawn(map, new IntVec3(own.CenterCell.x - 25, 0, own.maxZ - 5));
        SetRoof(map, new CellRect(edge.parent.Position.x - 3, next.minZ, 7, 8), RoofDefOf.RoofConstructed);
        Expect(c, "roof on the next floor", edge, 1f, RatedWatts);
        SetRoof(map, CellRect.SingleCell(edge.parent.Position + new IntVec3(0, 0, 4)), RoofDefOf.RoofConstructed);
        Expect(c, "roof on its own floor", edge, 1f, RatedWatts * 0.8f);
    }
}
