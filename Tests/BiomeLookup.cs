// #102. Append to MountainRim.cs and run aasb.biome-lookup with its pinned Core
// world (tile 13, seed 71001, width 126). With Odyssey, omit tile and also
// exercise a temporary native mixed grid. Timings are diagnostic, never assertions.
public sealed class BiomeLookupFixture : MountainRimFixture
{
    public override FixtureContract Contract
    {
        get
        {
            var contract = base.Contract;
            contract.Id = "aasb-biome-lookup";
            contract.Intent = "Check five floors with six colonists and benchmark biome queries";
            contract.Interventions = contract.Interventions.Concat(new[] {
                "six-colonists", "temporary-sky-setting", "optional-native-mixed-grid"
            }).ToArray();
            return contract;
        }
    }

    public override void Validate(Context c, string stage)
    {
        var bands = ABBands.CompOf(c.Map);
        bool pass = bands.Banded && bands.bandCount == 5 && bands.surfaceBand == 2;
        c.Check("two levels above and below ground " + stage, pass);
        c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
    }

    protected override void ConfigureLevels(Context c)
    {
        c.Check("ordinary map", !ABBands.CompOf(c.Map).Banded);
        var cell = c.Map.Center;
        c.Check("ordinary ground uses native biome", c.Map.BiomeAt(cell) == c.Map.Biome
            && c.Map.MixedBiomeComp.GetBiomeAt(cell) == c.Map.Biome);
        BiomeLookupScenario.Measure(c, c.Map, "ordinary");
        ABMod.Settings.lowerLevels = 2;
        ABMod.Settings.upperLevels = 2;
    }
}

public sealed class BiomeLookupScenario : Rwtf.Scenario
{
    public override string Id => "aasb.biome-lookup";
    public override string Intent => "Compare public and component biome answers across floors and reload";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override FixtureProvider Fixture => new BiomeLookupFixture();
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };

    static int Sweep(Map map, IntVec3[] cells, int repeats)
    {
        int sum = 0;
        for (int i = 0; i < repeats; i++)
            foreach (var cell in cells)
                sum = unchecked(sum + map.BiomeAt(cell).shortHash);
        return sum;
    }

    internal static void Measure(Context c, Map map, string label)
    {
        var cells = Enumerable.Range(0, 4096)
            .Select(i => map.cellIndices.IndexToCell(i * 2459 % map.Area)).ToArray();
        // Give tiered compilation time to settle before timing each route.
        int warm = 0;
        for (int i = 0; i < 64; i++)
            warm = Sweep(map, cells, 128);
        for (int i = 0; i < 11; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            int sum = Sweep(map, cells, 128);
            double ns = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalNanoseconds / (128 * cells.Length);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            c.Event("biome-sweep", new { label, i, ns, bytes, sum });
            c.Check("stable sweep", sum == warm);
        }
    }

    static void CheckRows(Context c, bool inherit)
    {
        Map map = c.Map;
        var bands = ABBands.CompOf(map);
        var sky = c.Def<BiomeDef>("AB_OpenSky");
        var deep = bands.basementBiome ?? c.Def<BiomeDef>("AB_Underground");
        int errors = 0;
        for (int z = 0; z < map.Size.z; z++)
        for (int x = 30; x <= 31; x++)
        {
            var cell = new IntVec3(x, 0, z);
            int level = bands.LevelOf(cell);
            var ground = bands.Translate(cell, bands.surfaceBand);
            if (level > 0 && bands.InGutter(ground))
                ground.z = bands.RectOfBand(bands.surfaceBand).maxZ;
            var grid = map.MixedBiomeComp;
            var surface = ModsConfig.OdysseyActive && grid.biomeGrid?[map.cellIndices.CellToIndex(ground)] == true
                ? grid.secondaryBiome : map.Biome;
            var expected = level < 0 ? deep : level > 0 && !inherit ? sky : surface;
            var bandBiome = level == 0 ? map.Biome : expected;
            if (map.BiomeAt(cell) != expected || grid.GetBiomeAt(cell) != expected
                || ABBandEnv.BiomeOf(map, bands, cell) != bandBiome)
                errors++;
        }
        c.Check("all rows including seams agree on both routes", errors == 0, new { errors, inherit });
        foreach (int z in new[] { -1, map.Size.z })
        {
            var cell = new IntVec3(30, 0, z);
            var expected = ModsConfig.OdysseyActive && map.MixedBiomeComp.biomeGrid != null ? null : map.Biome;
            c.Check("off-map lookup keeps native result", map.BiomeAt(cell) == expected
                && map.MixedBiomeComp.GetBiomeAt(cell) == expected);
        }
    }

    public override void Setup(Context c)
    {
        var map = c.Map;
        var bands = ABBands.CompOf(map);
        var ground = bands.RectOfBand(bands.surfaceBand);
        var cells = ground.ContractedBy(10).Cells
            .Where(cell => cell.Standable(map) && !cell.Roofed(map) && !cell.Fogged(map))
            .OrderBy(cell => cell.DistanceToSquared(ground.CenterCell)).Take(6).ToArray();
        c.Check("six starting cells", cells.Length == 6);
        for (int i = 0; i < cells.Length; i++)
            c.SpawnPawn("colonist" + i, "Colonist", cells[i], Faction.OfPlayer);
    }

    string saved;

    public override void Assert(Context c)
    {
        Map map = c.Map;
        var bands = ABBands.CompOf(map);
        c.Check("two floors each way", bands.surfaceBand == 2 && bands.bandCount == 5);
        c.Check("six surviving colonists", map.mapPawns.FreeColonistsSpawnedCount == 6);
        saved = bands.basementBiome?.defName;
        var grid = map.MixedBiomeComp;
        var old = (ABMod.Settings.skyBiomeInherit, grid.biomeGrid, grid.secondaryBiome);
        try
        {
            ABMod.Settings.skyBiomeInherit = true;
            CheckRows(c, true);
            Measure(c, map, "stacked");
            if (ModsConfig.OdysseyActive)
            {
                grid.secondaryBiome = BiomeDefOf.BorealForest;
                grid.biomeGrid = new bool[map.Area];
                foreach (var cell in bands.RectOfBand(bands.surfaceBand).Cells)
                    grid.biomeGrid[map.cellIndices.CellToIndex(cell)] = (cell.x & 1) == 0;
                CheckRows(c, true);
                Measure(c, map, "mixed");
            }
            ABMod.Settings.skyBiomeInherit = false;
            CheckRows(c, false);
            Measure(c, map, "fixed-sky");
        }
        finally
        {
            (ABMod.Settings.skyBiomeInherit, grid.biomeGrid, grid.secondaryBiome) = old;
        }
    }

    public override void AfterReload(Context c)
    {
        c.Check("six colonists after reload", c.Map.mapPawns.FreeColonistsSpawnedCount == 6);
        c.Check("basement selection persisted", ABBands.CompOf(c.Map).basementBiome?.defName == saved);
        CheckRows(c, ABMod.Settings.skyBiomeInherit);
    }
}
