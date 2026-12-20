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

// Rendered RWTF native-frames-v1.
public sealed class GravshipMembership : Rwtf.Scenario
{
    public override string Id => "floors.gravship.membership";
    public override string Intent => "Check native deck membership, field and cutoff across bands";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "ludeon.rimworld.odyssey", "astryl.AsAboveSoBelow2" };
    public override string ProgressionMode => "native-frames-v1";
    public override FixtureProvider Fixture => new HomeFixture();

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
            ABMod.Settings.upperLevels = 3;
            ABMod.Settings.lowerLevels = 1;
            PlanetTile tile = Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i))
                .First(t => t.Tile.PrimaryBiome == BiomeDefOf.Desert && t.Tile.hilliness == Hilliness.Flat
                    && !Find.WorldObjects.AnyMapParentAt(t));
            var parent = SettleUtility.AddNewHome(tile, Faction.OfPlayer);
            Current.Game.CurrentMap = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(100, 1, 100), parent.def);
            c.Rebind(false);
            foreach (var placeholder in Find.Maps.Where(map => map != c.Map).ToList())
                Current.Game.DeinitAndRemoveMap(placeholder, false);
            c.ConfigureEnvironment(new EnvironmentPolicy
            {
                Weather = "Clear", OutdoorC = 21, Storyteller = false, RandomDiseases = false,
                RandomMentalStates = false, SuppressWildlife = true
            });
            var map = c.Map;
            foreach (var pawn in map.mapPawns.AllPawnsSpawned.ToList())
            {
                pawn.GetLord()?.Notify_PawnLost(pawn, PawnLostCondition.ExitedMap);
                pawn.ownership?.UnclaimAll();
                pawn.jobs?.StopAll();
                pawn.DeSpawn();
                Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            }

            var center = ABBands.CompOf(map).RectOfBand(1).CenterCell;
            // Generated rock can reach above a flat desert tile. Clear all
            // tested bands before introducing one barrier at a time.
            for (int level = 0; level <= 3; level++)
            foreach (var cell in CellRect.CenteredOn(ABBands.CompOf(map).Translate(center, level + 1), 21).Cells)
            {
                foreach (var thing in cell.GetThingList(map).ToList())
                    if (thing.def.destroyable) thing.Destroy();
                map.roofGrid.SetRoof(cell, null);
                map.terrainGrid.SetTerrain(cell, level == 0 ? TerrainDefOf.Sand : ABDefOf.AB_OpenAir);
                map.fogGrid.Unfog(cell);
            }
        }

        public override void Validate(Context c, string stage)
        {
            var bands = ABBands.CompOf(c.Map);
            bool pass = c.Map.Size.x == 100 && c.Map.Biome.defName == "Desert" && bands.bandCount == 5
                && bands.surfaceBand == 1 && bands.bandHeight == 100 && c.Map.mapPawns.AllPawnsSpawned.Count == 0
                && Math.Abs(c.Map.mapTemperature.OutdoorTemp - 21) < .01;
            c.Check("empty home " + stage, pass);
            c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
        }
    }

    private IEnumerator<bool> steps;
    private IntVec3[] expected, connected;
    private static TerrainDef Deck => TerrainDefOf.Substructure;

    public override void Setup(Context c)
    {
        var map = c.Map;
        var center = ABBands.CompOf(map).RectOfBand(1).CenterCell;
        foreach (var x in CellRect.CenteredOn(center, 2).Cells)
            map.terrainGrid.SetFoundation(x, Deck);
        var engine = GenSpawn.Spawn(ThingDefOf.GravEngine, center, map);
        engine.SetFaction(Faction.OfPlayer);
        c.Bind("engine", engine);
    }

    public override bool AdvanceNative(Context c)
    {
        steps ??= Exercise(c).GetEnumerator();
        return !steps.MoveNext();
    }

    private IEnumerable<bool> Exercise(Context c)
    {
        var map = c.Map;
        var bands = ABBands.CompOf(map);
        var engine = c.Subject<Building_GravEngine>("engine");
        var root = engine.Position;
        var grid = map.terrainGrid;
        IntVec3 At(int level, int x = 0) => bands.Translate(root, bands.BandForLevel(level)) + IntVec3.East * x;
        void Add(IntVec3 x) => grid.SetFoundation(x, Deck);
        void Remove(IntVec3 x) => grid.RemoveFoundation(x, false);
        void Check(string name, IntVec3 x, bool present) => c.Check(name,
            engine.ValidSubstructureAt(x) == present && engine.AllConnectedSubstructure.Contains(x) == present);
        int limit = (int)engine.GetStatValue(StatDefOf.SubstructureSupport);
        c.Check("engine on level zero", bands.LevelOf(root) == 0 && engine.ValidSubstructure.Count == 25);

        var flat = new List<IntVec3>();
        map.floodFiller.FloodFill(root, x => grid.FoundationAt(x) == Deck, x => flat.Add(x), limit);
        c.Check("one deck matches native order", engine.ValidSubstructure.SequenceEqual(flat));
        var surfaceCells = CellRect.CenteredOn(root, 15).Cells.Where(x => grid.FoundationAt(x) != Deck)
            .OrderBy(x => x.DistanceToSquared(root)).Take(limit + 1 - flat.Count).ToArray();
        foreach (var cell in surfaceCells) Add(cell);
        flat.Clear();
        map.floodFiller.FloodFill(root, x => grid.FoundationAt(x) == Deck, x => flat.Add(x), limit);
        c.Check("banded surface cutoff matches vanilla", flat.Count == limit
            && engine.AllConnectedSubstructure.Count == limit + 1 && engine.ValidSubstructure.SequenceEqual(flat));
        foreach (var cell in surfaceCells) Remove(cell);

        var high = At(2, 2);
        var mid = At(1, 2);
        var low = At(0, 2);
        Add(high);
        Add(At(-1));
        Check("no skipped level", high, false);
        Check("no basement", At(-1), false);
        Remove(At(-1));
        map.roofGrid.SetRoof(low, RoofDefOf.RoofConstructed);
        c.Check("derived roof", ABBands.IsRooftop(mid.GetTerrain(map)));
        Add(mid);
        Check("vertical stack", high, true);
        var air = grid.BaseTerrainAt(high);
        grid.SetTerrain(high, TerrainDefOf.MetalTile);
        c.Check("finish retains upper void", air == ABDefOf.AB_OpenAir && grid.BaseTerrainAt(high) == air
            && engine.ValidSubstructureAt(high), new { before = air.defName, after = grid.BaseTerrainAt(high).defName });
        grid.RemoveTopLayer(high, false);
        c.Check("finish removal retains deck", grid.BaseTerrainAt(high) == air
            && grid.TerrainAt(high) == Deck && engine.ValidSubstructureAt(high));
        Add(At(1, 3));
        Add(At(1, 4));
        Add(At(0, 4));
        Check("overhang and descent", At(0, 4), true);
        // The tip of the overhang is the only route to both aligned neighbours.
        Add(At(2, 4));
        var cutoff = new HashSet<IntVec3>();
        GravshipUtility.GetConnectedSubstructure(engine, cutoff, engine.AllConnectedSubstructure.Count - 1);
        c.Check("above wins final slot before below", cutoff.Contains(At(2, 4)) && !cutoff.Contains(At(0, 4)));
        Remove(At(2, 4));
        map.roofGrid.SetRoof(low, RoofDefOf.RoofRockThin);
        Check("thin natural barrier", high, false);
        map.roofGrid.SetRoof(low, RoofDefOf.RoofRockThick);
        Check("thick natural barrier", high, false);
        Add(At(1, 1));
        Check("alternative path around barrier", high, true);
        Remove(At(1, 1));
        Check("alternative removed", high, false);
        map.roofGrid.SetRoof(low, RoofDefOf.RoofConstructed);
        Check("roof restored", high, true);
        grid.SetTerrain(mid, TerrainDefOf.Soil);
        Check("soil", high, false);
        grid.SetTerrain(mid, c.Def<TerrainDef>("WaterShallow"));
        Check("water", high, false);
        grid.SetTerrain(mid, ABDefOf.AB_MountainTop);
        Check("rock", high, false);
        grid.SetTerrain(mid, ABDefOf.AB_RoofSurface);
        Check("derived surface", high, true);
        var stone = GenSpawn.Spawn(c.Def<ThingDef>("Granite"), mid, map);
        Check("natural rock edifice", high, false);
        stone.Destroy();
        Check("rock removed", high, true);
        Remove(mid);
        Check("connector removed", high, false);
        map.roofGrid.SetRoof(low, null);
        foreach (var x in new[] { high, At(1, 3), At(1, 4), At(0, 4) }) Remove(x);

        // Extend past the engine field, then remove that branch.
        for (int i = 3; i <= 20; i++) Add(At(0, i));
        Add(At(1, 20));
        c.Check("loose outside footprint", engine.AllConnectedSubstructure.Contains(At(1, 20))
            && !engine.ValidSubstructureAt(At(1, 20)));
        var extender = GenSpawn.Spawn(ThingDefOf.GravFieldExtender, At(0, 10), map);
        extender.SetFaction(Faction.OfPlayer);
        yield return false;
        c.Check("linked surface extender", extender.TryGetComp<CompSubstructureFootprint>().Valid
            && engine.ValidSubstructureAt(At(1, 20)) && engine.GetStatValue(StatDefOf.SubstructureSupport) > limit);
        ABBandView.SetBand(map, bands.BandForLevel(1), false);
        map.fogGrid.Unfog(At(1, 20));
        Find.DesignatorManager.Select(new Designator_Build(Deck));
        yield return false;
        yield return false;
        var extension = Traverse.Create(typeof(SubstructureGrid)).Field("tmpFootprintCells").GetValue<List<IntVec3>>();
        c.Check("viewed extender footprint", extension.Contains(At(1, 20)) && extension.All(x => bands.LevelOf(x) == 1));
        Find.DesignatorManager.Deselect();
        extender.Destroy();
        yield return false;
        c.Check("extender removed", !engine.ValidSubstructureAt(At(1, 20))
            && engine.GetStatValue(StatDefOf.SubstructureSupport) == limit);
        for (int i = 3; i <= 20; i++) Remove(At(0, i));
        Remove(At(1, 20));
        Add(At(1));
        Add(At(2));
        Add(At(3));
        c.Check("vertical column clear", Enumerable.Range(0, 3).All(i => !At(i).Roofed(map))
            && Enumerable.Range(1, 3).All(i => !grid.BaseTerrainAt(At(i)).natural),
            new { ground = string.Join(",", Enumerable.Range(1, 3).Select(i => grid.BaseTerrainAt(At(i)).defName)),
                roofs = string.Join(",", Enumerable.Range(0, 3).Select(i => map.roofGrid.RoofAt(At(i))?.defName)) });
        c.Check("field stops at two", engine.ValidSubstructureAt(At(2))
            && engine.AllConnectedSubstructure.Contains(At(3)) && !engine.ValidSubstructureAt(At(3)));
        Remove(At(3));
        c.Check("horizontal before up", engine.ValidSubstructure.Take(6).SequenceEqual(
            new[] { root }.Concat(GenAdj.CardinalDirectionsAround.Select(d => root + d)).Append(At(1))));

        var cells = Enumerable.Range(0, 3).SelectMany(level => CellRect.CenteredOn(At(level), 8).Cells)
            .OrderBy(x => x.DistanceToSquared(At(bands.LevelOf(x)))).ToArray();
        var deck = new HashSet<IntVec3>(engine.ValidSubstructure);
        foreach (int delta in new[] { -1, 0, 1, 90 })
        {
            foreach (var x in cells.Where(x => !deck.Contains(x)).Take(limit + delta - deck.Count))
            {
                map.fogGrid.Unfog(x);
                Add(x);
                deck.Add(x);
            }
            var loose = engine.AllConnectedSubstructure;
            var valid = engine.ValidSubstructure;
            GravshipUtility.PreLaunchConfirmation(engine, () => {});
            var box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Single();
            string warning = box.text.Resolve();
            box.Close();
            c.Check("stacked " + delta, loose.SetEquals(deck) && loose.Count == limit + delta
                && valid.SequenceEqual(loose.Take(limit))
                && !warning.Contains("SubstructureUnderRockRoof".Translate().Resolve().CapitalizeFirst())
                && warning.Contains("DisconnectedSubstructure".Translate().Resolve().CapitalizeFirst()) == (delta > 0),
                new { limit, delta, loose = loose.Count, valid = valid.Count, warning });
        }
        grid.SetTerrain(At(2), TerrainDefOf.MetalTile);
        expected = engine.ValidSubstructure.ToArray();
        connected = engine.AllConnectedSubstructure.ToArray();
        Find.DesignatorManager.Select(new Designator_Build(Deck));
        foreach (int level in new[] { 0, 1, 2, 3 })
        {
            ABBandView.SetBand(map, bands.BandForLevel(level), false);
            Find.CameraDriver.SetRootPosAndSize(At(level).ToVector3Shifted(), 22f);
            yield return false;
            yield return false;
            var field = Traverse.Create(typeof(SubstructureGrid)).Field("tmpGravEngineCells").GetValue<List<IntVec3>>();
            var radius = engine.TryGetComp<CompSubstructureFootprint>().Props.radius;
            c.Check("viewed field " + level, GravshipUtility.ShowConnectedSubstructure
                && (level == 3 ? field.Count == 0 : field.SequenceEqual(GenRadial.RadialCellsAround(At(level), radius, true))),
                new { level, count = field.Count, radius });
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, $"field-{level}.png"));
            yield return false;
        }
        Find.DesignatorManager.Deselect();
    }

    private void Verify(Context c, string stage)
    {
        var engine = c.Subject<Building_GravEngine>("engine");
        var color = AccessTools.Method(typeof(SubstructureGrid), "CellBoolDrawerGetExtraColorInt");
        Color At(IntVec3 x) => (Color)color.Invoke(c.Map.substructureGrid, new object[] { c.Map.cellIndices.CellToIndex(x) });
        var high = ABBands.CompOf(c.Map).Translate(engine.Position, 3);
        c.Check(stage + " finished deck", c.Map.terrainGrid.BaseTerrainAt(high) == ABDefOf.AB_OpenAir
            && high.GetTerrain(c.Map) == TerrainDefOf.MetalTile && engine.ValidSubstructureAt(high));
        c.Check(stage + " ordered sets", engine.ValidSubstructure.SequenceEqual(expected)
            && engine.AllConnectedSubstructure.SequenceEqual(connected));
        c.Check(stage + " overlay", expected.All(x => At(x) == GravshipUtility.ConnectedSubstructureColor)
            && connected.Except(expected).All(x => At(x) == GravshipUtility.DisconnectedSubstructureColor));
    }

    public override void Assert(Context c) => Verify(c, "end");
    public override void AfterReload(Context c)
    {
        Verify(c, "reload");
        var engine = c.Subject<Building_GravEngine>("engine");
        var high = ABBands.CompOf(c.Map).Translate(engine.Position, 3);
        c.Map.terrainGrid.RemoveTopLayer(high, false);
        c.Check("bare after reload", high.GetTerrain(c.Map) == Deck && engine.ValidSubstructureAt(high));
        c.Map.terrainGrid.RemoveFoundation(high, false);
        c.Check("exposed after reload", high.GetTerrain(c.Map) == ABDefOf.AB_OpenAir && !engine.ValidSubstructureAt(high));
    }
}
