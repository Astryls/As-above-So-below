using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using AsAboveSoBelow;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using Verse;

// Build with RandomFloors.cs and FloorEdges.cs.
public sealed class UpperMountainFogFixture : RandomFloorsGenFixture
{
    protected override string ContractId => "aasb-upper-mountain-fog";
    protected override string Biome => "TemperateForest";
    protected override string Mutator => null;
    protected override int Seed => 65002;

    protected override Map GenerateColony(MapParent parent, Map placeholder, Context c)
    {
        Find.WorldGrid[parent.Tile].hilliness = Hilliness.Mountainous;
        var probe = new Harmony("aasb.test.upper-mountain-fog");
        var scatter = AccessTools.Method(AccessTools.TypeByName("AsAboveSoBelow.ABUpperOre"), "Scatter");
        foggedBeforeScatter = null;
        try
        {
            probe.Patch(scatter, prefix: new HarmonyMethod(typeof(UpperMountainFogFixture), nameof(BeforeScatter)));
            Map map = base.GenerateColony(parent, placeholder, c);
            c.Check("upper rock is clear until ore placement", foggedBeforeScatter == 0);
            return map;
        }
        finally
        {
            probe.UnpatchAll(probe.Id);
        }
    }

    private static int? foggedBeforeScatter;
    internal static HashSet<IntVec3> wallCells;

    private static void BeforeScatter(Map map, List<IntVec3> walls)
    {
        wallCells = new HashSet<IntVec3>(walls);
        foggedBeforeScatter = walls.Count(map.fogGrid.IsFogged);
        Log.Message($"Upper mountain ore pass in {Current.ProgramState}, {foggedBeforeScatter} fogged walls");
    }
}

public sealed class UpperMountainFog : Rwtf.Scenario
{
    public override string Id => "aasb.upper-mountain-fog";
    public override string Intent => "Only enclosed upper mountain rock starts fogged";
    public override string ProgressionMode => "native-frames-v1";
    public override bool AdvanceNative(Context c) => true;
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "ludeon.rimworld.odyssey", "astryl.AsAboveSoBelow2" };
    public override FixtureProvider Fixture => new UpperMountainFogFixture();

    public override void Assert(Context c)
    {
        Map map = c.Map;
        var bands = ABBands.CompOf(map);
        var sky = bands.RectOfBand(bands.surfaceBand + 1);
        bool Rock(IntVec3 p) => p.GetEdifice(map)?.def.mineable == true;
        var walls = sky.Cells.Where(Rock).ToList();
        var inside = walls.Where(p => GenAdj.AdjacentCells.All(d => !sky.Contains(p + d) || Rock(p + d))).ToHashSet();
        var rim = walls.Where(p => !inside.Contains(p)).ToList();
        int fogged = inside.Count(map.fogGrid.IsFogged);
        int ore = walls.Count(p => p.GetEdifice(map).def.building.isResourceRock);
        c.Event("upper-rock", new { interior = inside.Count, fogged, edge = rim.Count, ore });
        c.Check("the generated mountain includes ore", ore > 0);
        c.Check("ore replaced rock only", walls.Where(p => p.GetEdifice(map).def.building.isResourceRock)
            .All(UpperMountainFogFixture.wallCells.Contains));
        c.Check("enclosed rock is hidden", inside.Count > 0 && fogged == inside.Count);
        c.Check("exposed faces stay visible", rim.Count > 0 && !rim.Any(map.fogGrid.IsFogged));
        c.Check("open upper floor stays visible", !sky.Cells.Any(p => !Rock(p) && p.Fogged(map)));
        var face = rim.First(p => GenAdj.AdjacentCells.Any(d => inside.Contains(p + d)));
        var behind = face + GenAdj.AdjacentCells.First(d => inside.Contains(face + d));
        c.Check("the next rock is hidden before removal", behind.Fogged(map));
        face.GetEdifice(map).Destroy();
        c.Check("removing a face reveals the next rock", !behind.Fogged(map));
    }
}
