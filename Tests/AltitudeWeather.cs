using System;
using System.Collections.Generic;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using Verse;

public sealed class AltitudeWeatherFixture : FixtureProvider
{
    internal const float SurfaceC = 12f;
    internal const int MinLevel = -3;
    internal const int MaxLevel = 3;
    internal static readonly int[] Levels = Enumerable.Range(MinLevel, 7).ToArray();

    public override FixtureContract Contract => new FixtureContract
    {
        Id = "aasb-altitude-weather",
        Version = "1",
        Intent = "Exercise temperature and snow on a terrestrial seven-floor map",
        HorizonTicks = 7000,
        Capabilities = new[] { "generated-map", "environment", "save-reload" },
        Interventions = new[]
        {
            "controlled-generation-temperature", "prepared-floor-and-roof-probes", "isolated-weather-and-wildlife",
            "controlled-room-temperature", "controlled-hud-mouse-cell", "observed-overlay-dispatch",
            "prepared-melt-depth", "direct-weather-transitions",
        },
        Invariants = new Dictionary<string, double> { { "bandCount", 7 }, { "surfaceBand", 3 }, { "surfaceC", SurfaceC } },
    };

    internal static ABBandMap Bands(Map map) => map.GetComponent<ABBandMap>();
    internal static bool Standard(Context c)
    {
        string climate = c.Parameter("climate", "default");
        if (climate != "standard" && climate != "default")
            throw new Unsupported("climate must be default or standard");
        return climate == "standard";
    }

    internal static IntVec3 Cell(Map map, int level, int xOffset = 0)
    {
        var bands = Bands(map);
        return bands.RectOfBand(bands.surfaceBand + level).CenterCell + new IntVec3(xOffset, 0, 0);
    }

    internal static IntVec3 Interior(Map map) => Cell(map, MaxLevel, 15);
    internal static IntVec3 Roofed(Map map) => Cell(map, MaxLevel, 8);
    internal static IntVec3 UnderFloor(Map map) => Cell(map, 2, -5);

    public override void Setup(Context c)
    {
        var settings = ABMod.Settings;
        var biome = c.Def<BiomeDef>("Desert");
        var floors = (settings.upperLevels, settings.lowerLevels, settings.allowMoreFloors);
        var offsets = (settings.skyTempOffsets, settings.deepTempOffsets);
        float? oldTemperature = biome.constantOutdoorTemperature;
        var tile = Enumerable.Range(0, Find.WorldGrid.TilesCount).First(i =>
            Find.WorldGrid[i].PrimaryBiome == biome && Find.WorldGrid[i].hilliness == Hilliness.Mountainous
            && !Find.WorldObjects.AnyWorldObjectAt(i));
        var parent = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
        parent.Tile = tile;
        parent.SetFaction(Faction.OfPlayer);
        Find.WorldObjects.Add(parent);
        c.ReleaseEnvironment();

        Map map;
        try
        {
            settings.upperLevels = settings.lowerLevels = MaxLevel;
            settings.allowMoreFloors = false;
            bool standard = Standard(c);
            settings.skyTempOffsets = standard ? new List<float>(ABSettings.SkyPresets[1]) : new List<float> { 0f, 0f, 0f };
            settings.deepTempOffsets = standard ? new List<float>(ABSettings.DeepPresets[1]) : new List<float> { 0f, 0f, 0f };
            biome.constantOutdoorTemperature = SurfaceC;
            map = MapGenerator.GenerateMap(new IntVec3(84, 1, 84), parent, parent.MapGeneratorDef);
        }
        finally
        {
            (settings.upperLevels, settings.lowerLevels, settings.allowMoreFloors) = floors;
            (settings.skyTempOffsets, settings.deepTempOffsets) = offsets;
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
        c.Event("weather-generation", new { tile, bands.bandCount, bands.surfaceBand, seeded,
            sky = bands.climateSky, deep = bands.climateDeep,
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
        // The matched cell on +3 is solid floor, while the +2 precipitation probe has no roof.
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

    private static readonly float[] StandardOffsets = { -6f, -6f, -6f, 0f, -7f, -16f, -35f };
    private const string ProbeOwner = "rwtf.aasb.altitude-weather";
    private static IntVec3 mouseCell;
    private static readonly List<(string Kind, float Alpha)> OverlayCalls = new List<(string, float)>();
    private float finalSnow;
    private int mapId;

    private static void SupplyMouseCell(ref IntVec3 __result) => __result = mouseCell;

    private static void ObserveOverlay(WeatherOverlayDualPanner __instance)
    {
        if (__instance.worldOverlayMat != null)
            OverlayCalls.Add((__instance.GetType().Name, __instance.worldOverlayMat.color.a));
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

    private static void CheckTemperatureAndWeatherView(Context c)
    {
        var map = c.Map;
        var bands = AltitudeWeatherFixture.Bands(map);
        var getter = AccessTools.Method(typeof(GlobalControls), "TemperatureString");
        var harmony = new Harmony(ProbeOwner);
        int oldBand = ABBandView.CurrentBand(map);
        string outside = "Outdoors".Translate().CapitalizeFirst();
        float expected = map.mapTemperature.OutdoorTemp;
        var settings = ABMod.Settings;
        var offsets = (settings.skyTempOffsets, settings.deepTempOffsets, settings.bandTemperatureOffsets);
        bool standard = AltitudeWeatherFixture.Standard(c);
        try
        {
            settings.skyTempOffsets = standard ? new List<float>(ABSettings.SkyPresets[1]) : new List<float> { 0f, 0f, 0f };
            settings.deepTempOffsets = standard ? new List<float>(ABSettings.DeepPresets[1]) : new List<float> { 0f, 0f, 0f };
            settings.bandTemperatureOffsets = true;

            harmony.Patch(AccessTools.Method(typeof(UI), nameof(UI.MouseCell), Type.EmptyTypes),
                postfix: new HarmonyMethod(typeof(AltitudeWeather), nameof(SupplyMouseCell)) { priority = Priority.Last });
            harmony.Patch(AccessTools.Method(typeof(WeatherOverlayDualPanner), nameof(WeatherOverlayDualPanner.DrawOverlay)),
                prefix: new HarmonyMethod(typeof(AltitudeWeather), nameof(ObserveOverlay)));

            map.skyManager.SkyManagerUpdate();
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
                OverlayCalls.Clear();
                map.weatherManager.DrawAllWeather();
                bool rain = OverlayCalls.Any(call => call.Kind == nameof(WeatherOverlay_Rain));
                bool snow = OverlayCalls.Any(call => call.Kind == nameof(WeatherOverlay_SnowGentle));
                c.Check($"precipitation overlay dispatch at {level}",
                    rain == (level >= 0 && expected >= 0f) && snow == (level > 0 && expected < 0f)
                        && OverlayCalls.All(call => call.Alpha > 0f),
                    new { overlays = OverlayCalls.Select(call => new { call.Kind, call.Alpha }).ToArray(),
                        rainRate = map.weatherManager.RainRate });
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
            (settings.skyTempOffsets, settings.deepTempOffsets, settings.bandTemperatureOffsets) = offsets;
            harmony.UnpatchAll(ProbeOwner);
            OverlayCalls.Clear();
            ABBandView.SetBand(map, oldBand, preserveXZ: false);
        }
    }

    internal static void SetWeather(Map map, WeatherDef weather)
    {
        map.weatherManager.TransitionTo(weather);
        // With both weather slots equal, rates do not depend on the fade progress.
        map.weatherManager.TransitionTo(weather);
    }

    private static void WaitForCellSweep(Context c)
    {
        // Vanilla processes ceil(map.Area * 0.0006) consecutive shuffled cells per tick.
        // Allow two full sweeps so each cell gets visited after cold rain can arm the mod.
        int end = c.Tick + 3400;
        c.Wait(() => c.Tick >= end, 3401, 150, "weather cell sweeps");
    }

    public override void Assert(Context c)
    {
        var map = c.Map;
        mapId = map.uniqueID;
        var roofed = AltitudeWeatherFixture.Roofed(map);
        var underFloor = AltitudeWeatherFixture.UnderFloor(map);
        var upper = AltitudeWeatherFixture.Cell(map, 3, -5);
        var interior = AltitudeWeatherFixture.Interior(map);
        var levels = AltitudeWeatherFixture.Levels.Select(level => AltitudeWeatherFixture.Cell(map, level)).ToArray();
        var probes = levels.Concat(new[] { roofed, underFloor, interior }).ToArray();
        foreach (var cell in probes)
            map.snowGrid.SetDepth(cell, 0f);
        c.Check("roofed rain control uses outdoor temperature", roofed.Roofed(map) && IsOutdoor(map, roofed));
        c.Check("upper-floor-only rain control has solid terrain above and no roof",
            !underFloor.Roofed(map) && IsOutdoor(map, underFloor) && upper.GetTerrain(map).holdSnowOrSand);
        SetWeather(map, c.Def<WeatherDef>("Rain"));
        c.Check("rain with zero native snowfall", map.weatherManager.RainRate > 0.001f && Near(map.weatherManager.SnowRate, 0f));
        CheckTemperatureAndWeatherView(c);
        WaitForCellSweep(c);
        foreach (var cell in probes)
        {
            float depth = map.snowGrid.GetDepth(cell);
            c.Check("warm rain leaves snow depth at zero at " + cell, Near(depth, 0f), new { depth });
        }

        SetWeather(map, c.Def<WeatherDef>("Clear"));
        foreach (var cell in probes)
            map.snowGrid.SetDepth(cell, 0.8f);
        int end = c.Tick + 1710;
        c.Wait(() => c.Tick >= end, 1711, 100, "clear weather melt sweep");
        foreach (int level in AltitudeWeatherFixture.Levels)
        {
            float depth = map.snowGrid.GetDepth(AltitudeWeatherFixture.Cell(map, level));
            // The sweep visits each cell once or twice. Vanilla melts 0.0058 × 12 °C per visit.
            float melt = 0.0058f * AltitudeWeatherFixture.SurfaceC;
            c.Check($"clear weather melt at {level}", Near(depth, 0.8f - melt) || Near(depth, 0.8f - 2f * melt),
                new { depth, initialDepth = 0.8f, melt });
        }
        float insideDepth = map.snowGrid.GetDepth(interior);
        c.Check("upper interior melts snow at room temperature", insideDepth < 0.799f, new { insideDepth });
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
        bool standard = AltitudeWeatherFixture.Standard(c);
        c.Check("legacy climate snapshots survive reload",
            standard ? bands.climateSky?.SequenceEqual(StandardOffsets.Skip(4)) == true
                    && bands.climateDeep?.SequenceEqual(StandardOffsets.Take(3).Reverse()) == true
                : bands.climateSky == null && bands.climateDeep == null);
        bool found = GenTemperature.TryGetTemperatureForCell(peak, map, out float actual);
        float expected = map.mapTemperature.OutdoorTemp;
        c.Check("peak outdoor temperature survives reload", found && Near(actual, expected), new { actual, expected });
    }
}
