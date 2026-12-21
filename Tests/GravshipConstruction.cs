using System;
using System.Collections.Generic;
using System.Linq;
using AsAboveSoBelow;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using UnityEngine;
using Verse;
using Verse.AI.Group;

// Rendered RWTF native-frames-v1. Use baseline=true to observe the unmodified map.
public sealed class GravshipConstruction : Rwtf.Scenario
{
    public override string Id => "floors.gravship.build";
    public override string Intent => "Designate substructure, supply the frame and complete it through pawn jobs";
    public override string EvidenceLevel => "assigned-job";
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
            Invariants = new Dictionary<string, double> { { "population", 1 }, { "mapSize", 100 }, { "outdoorC", 21 } }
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
            foreach (var cell in CellRect.CenteredOn(center, 15).Cells)
            {
                foreach (var thing in cell.GetThingList(map).ToList())
                    if (thing.def.destroyable) thing.Destroy();
                map.roofGrid.SetRoof(cell, null);
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Sand);
                map.fogGrid.Unfog(cell);
            }
            var builder = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                validatorPostGear: p => !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction)
                    && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling) && p.DevelopmentalStage == DevelopmentalStage.Adult));
            GenSpawn.Spawn(builder, center + IntVec3.North * 4, map);
            builder.skills.GetSkill(SkillDefOf.Construction).Level = 20;
            builder.drafter.Drafted = true;
            c.Bind("builder", builder);
        }

        public override void Validate(Context c, string stage)
        {
            var bands = ABBands.CompOf(c.Map);
            bool pass = c.Map.Size.x == 100 && c.Map.Biome.defName == "Desert" && bands.bandCount == 5
                && bands.surfaceBand == 1 && bands.bandHeight == 100 && c.Map.mapPawns.FreeColonistsSpawnedCount == 1
                && c.Subject<Pawn>("builder").Spawned && Math.Abs(c.Map.mapTemperature.OutdoorTemp - 21) < .01;
            c.Check("home and builder " + stage, pass);
            c.Event("fixture-validation", new { stage, supported = true, passed = pass, invariants = Contract.Invariants });
        }
    }

    private IEnumerator<bool> steps;
    private readonly List<IntVec3> built = new();
    private IntVec3 origin;
    private bool baseline;
    private static TerrainDef Deck => TerrainDefOf.Substructure;

    public override void Setup(Context c)
    {
        baseline = c.Parameter("baseline", "false") == "true";
        var map = c.Map;
        var bands = ABBands.CompOf(map);
        origin = bands.RectOfBand(1).CenterCell;
        Thing Spawn(ThingDef def, IntVec3 pos, ThingDef stuff = null)
        {
            var t = ThingMaker.MakeThing(def, stuff);
            t.SetFaction(Faction.OfPlayer);
            return GenSpawn.Spawn(t, pos, map, Rot4.North);
        }
        foreach (var cell in CellRect.CenteredOn(origin, 2).Cells)
            map.terrainGrid.SetFoundation(cell, Deck);
        for (int i = 3; i <= 10; i++)
            map.terrainGrid.SetFoundation(origin + IntVec3.East * i, Deck);
        c.Bind("engine", Spawn(ThingDefOf.GravEngine, origin));
        c.Bind("extender", Spawn(c.Def<ThingDef>("GravFieldExtender"), origin + IntVec3.East * 10));
        Spawn(ThingDefOf.Wall, origin + new IntVec3(7, 0, 6), ThingDefOf.Steel);
        for (int level = 0; level < 2; level++)
        {
            var anchor = bands.Translate(origin, level + 1) + new IntVec3(4, 0, 4);
            Spawn(ThingDefOf.Wall, anchor, ThingDefOf.Steel);
            foreach (var cell in CellRect.CenteredOn(anchor, 2).Cells)
                map.roofGrid.SetRoof(cell, RoofDefOf.RoofConstructed);
            Spawn(c.Def<ThingDef>("AB2_StairsUp"), anchor + new IntVec3(-2, 0, level == 0 ? -2 : 1), ThingDefOf.Steel);
        }
        foreach (var item in new[] { ThingDefOf.Steel, c.Def<ThingDef>("GravlitePanel") })
        {
            var stack = ThingMaker.MakeThing(item);
            stack.stackCount = 30;
            GenSpawn.Spawn(stack, origin + new IntVec3(item == ThingDefOf.Steel ? 0 : 1, 0, 5), map);
            stack.SetForbidden(false);
        }
        Find.ResearchManager.gravEngineInspected = true;
        steps = Exercise(c).GetEnumerator();
    }

    public override bool AdvanceNative(Context c) => !steps.MoveNext();

    private IEnumerable<bool> Exercise(Context c)
    {
        var map = c.Map;
        var bands = ABBands.CompOf(map);
        var pawn = c.Subject<Pawn>("builder");
        var designator = new Designator_Build(Deck);
        IntVec3 At(int x, int z, int level) => bands.Translate(origin, level + 1) + new IntVec3(x, 0, z);
        bool Probe(string label, IntVec3 cell)
        {
            map.fogGrid.Unfog(cell);
            var report = designator.CanDesignateCell(cell);
            c.Event("placement", new { label, cell = cell.ToString(), terrain = cell.GetTerrain(map).defName,
                affordances = string.Join(",", cell.GetAffordances(map).Select(a => a.defName)),
                inside = GravshipUtility.InsideFootprint(cell, map), build = GenConstruct.CanBuildOnTerrain(Deck, cell, map, Rot4.North),
                walkable = cell.Walkable(map), report.Accepted, report.Reason, edifice = cell.GetEdifice(map)?.def.defName });
            return report.Accepted;
        }
        c.Check("normal designation", !DebugSettings.godMode && designator.Visible);
        c.Check("active surface extender", c.Subject<Thing>("extender").TryGetComp<CompSubstructureFootprint>().Valid);
        var surface = At(4, 5, 0);
        var roof = At(5, 5, 1);
        var upper = At(5, 5, 2);
        c.Check("surface allowed", Probe("surface", surface));
        // The UI caches its selected level for the current rendered frame.
        ABBandView.SetBand(map, bands.BandOf(roof), false);
        yield return false;
        c.Check("rooftop", Probe("roof", roof) == !baseline);
        c.Check("wall refused", !Probe("wall", At(7, 6, 1)));
        var stairs = At(2, 2, 1);
        c.Check("stair opening", Probe("stairs", stairs) == !baseline && stairs.GetEdifice(map) is Building_ABStairs2);
        c.Check("open air refused", !Probe("air", At(7, 5, 1)));
        var edge = At(6, 5, 1);
        c.Check("supported edge above bare sand", Probe("supported edge", edge) == !baseline && map.terrainGrid.FoundationAt(At(6, 5, 0)) == null);

        var extender = c.Subject<Thing>("extender");
        var engine = c.Subject<Building_GravEngine>("engine");
        for (int level = -1; level <= 3; level++)
        {
            bool covered = level == 0 || (!baseline && level is 1 or 2);
            c.Check("engine native radius " + level, GravshipUtility.InsideFootprint(At(-18, 0, level), map) == covered
                && !GravshipUtility.InsideFootprint(At(-19, 0, level), map));
            c.Check("extender native radius " + level, GravshipUtility.InsideFootprint(At(26, 0, level), map) == covered
                && !GravshipUtility.InsideFootprint(At(27, 0, level), map));
            c.Check("extender exclusion " + level, !GravshipUtility.InsideFootprint(At(25, 0, level), map, null, extender)
                && !GravshipUtility.InsideFootprint(At(25, 0, level), map, new List<Thing> { engine }));
        }
        c.Check("ordinary floor remains available only on supported tiles",
            new Designator_Build(TerrainDefOf.MetalTile).CanDesignateCell(roof).Accepted
            && !new Designator_Build(TerrainDefOf.MetalTile).CanDesignateCell(At(7, 5, 1)).Accepted
            && !roof.GetAffordances(map).Contains(TerrainAffordanceDefOf.Walkable));
        var thin = At(5, 6, 1);
        map.roofGrid.SetRoof(At(5, 6, 0), RoofDefOf.RoofRockThin);
        c.Check("thin rock rooftop placement", Probe("thin", thin) == !baseline
            && ABBands.IsRooftop(thin.GetTerrain(map)) && thin.GetTerrain(map) != ABDefOf.AB_RoofSurface);
        map.roofGrid.SetRoof(At(5, 6, 0), RoofDefOf.RoofConstructed);
        ABBandView.SetBand(map, bands.BandOf(upper), false);
        yield return false;
        c.Check("vertical", Probe("vertical", upper) == !baseline);
        var natural = At(6, 4, 2);
        map.roofGrid.SetRoof(natural, RoofDefOf.RoofRockThin);
        c.Check("natural roof refused", !Probe("natural", natural));
        map.roofGrid.SetRoof(natural, null);
        pawn.drafter.Drafted = false;
        foreach (var cell in baseline ? new[] { surface } : new[] { surface, roof, upper, edge, stairs })
        {
            ABBandView.SetBand(map, bands.BandOf(cell), false);
            Find.CameraDriver.SetRootPosAndSize(cell.ToVector3Shifted(), 11f);
            yield return false;
            var report = designator.CanDesignateCell(cell);
            if (!report.Accepted) throw new InvalidOperationException($"Disallowed order at {cell} {report.Reason}");
            designator.DesignateSingleCell(cell);
            c.Check("blueprint " + cell, cell.GetThingList(map).Any(t => t is Blueprint && t.def.entityDefToBuild == Deck));
            bool paid = false;
            for (int i = 0; i < 2500 && map.terrainGrid.FoundationAt(cell) != Deck; i++)
            {
                var plan = cell.GetThingList(map).FirstOrDefault(t => t.def.entityDefToBuild == Deck);
                if (plan is Frame frame && frame.IsCompleted() && frame.resourceContainer.TotalStackCountOfDef(ThingDefOf.Steel) == 4
                    && frame.resourceContainer.TotalStackCountOfDef(c.Def<ThingDef>("GravlitePanel")) == 1)
                    paid = true;
                if (i % 100 == 0) c.Event("work", new { i, c.Tick, pos = pawn.Position.ToString(), job = pawn.CurJob?.def.defName, plan = plan?.def.defName, paid });
                if (i % 5 == 0 && plan != null && pawn.CurJob?.playerForced != true
                    && pawn.CurJob?.targetA.Thing != plan && pawn.CurJob?.targetB.Thing != plan)
                {
                    string name = plan is Blueprint ? "ConstructDeliverResourcesToBlueprints"
                        : ((Frame)plan).IsCompleted() ? "ConstructFinishFrames" : "ConstructDeliverResourcesToFrames";
                    var giver = (WorkGiver_Scanner)c.Def<WorkGiverDef>(name).Worker;
                    var job = giver.JobOnThing(pawn, plan, true);
                    if (job != null)
                    {
                        job.workGiverDef = giver.def;
                        c.Check("ordered " + name, pawn.jobs.TryTakeOrderedJob(job));
                    }
                }
                yield return false;
            }
            c.Check("stocked and completed " + cell, paid && map.terrainGrid.FoundationAt(cell) == Deck);
            built.Add(cell);
            for (int i = 0; i < 6; i++) yield return false;
            ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(c.Output, $"deck-{built.Count}.png"));
            yield return false;
        }
    }

    public override void Assert(Context c) => Verify(c, "finished");
    public override void AfterReload(Context c)
    {
        Verify(c, "reload");
        var map = c.Map;
        var bands = ABBands.CompOf(map);
        var near = bands.RectOfBand(1).CenterCell;
        near.z = bands.RectOfBand(1).maxZ - 4;
        var seam = GenSpawn.Spawn(ThingDefOf.GravEngine, near, map);
        var makers = new List<Thing> { seam };
        var far = near;
        far.z = bands.RectOfBand(2).minZ + 4;
        c.Check("opposite edge across gutter", GravshipUtility.InsideFootprint(far, map, makers) == baseline
            && GravshipUtility.InsideFootprint(bands.Translate(near, 2), map, makers) == !baseline);
        seam.Destroy();
        // Direct controls after the save boundary. A finish over bare roof is
        // removed with that roof. A deck has a separate foundation layer.
        var upper = bands.Translate(origin + new IntVec3(5, 0, 5), 3);
        var grid = map.terrainGrid;
        void RemoveRoof(IntVec3 cell)
        {
            c.Check("empty roof-backed control " + cell, cell.GetEdifice(map) == null && cell.GetFirstPawn(map) == null
                && grid.BaseTerrainAt(cell) == ABDefOf.AB_RoofSurface && !cell.Roofed(map));
            map.roofGrid.SetRoof(bands.Translate(cell, 2), null);
            c.Event("lost-roof", new { cell = cell.ToString(), top = grid.TerrainAt(cell).defName,
                under = grid.UnderTerrainAt(cell)?.defName, foundation = grid.FoundationAt(cell)?.defName });
        }
        var control = upper + IntVec3.North;
        grid.SetTerrain(control, TerrainDefOf.MetalTile);
        RemoveRoof(control);
        c.Check("unsupported finish removed", grid.TerrainAt(control) == ABDefOf.AB_OpenAir);
        var bare = upper + IntVec3.East;
        grid.SetFoundation(bare, Deck);
        RemoveRoof(bare);
        c.Check("bare deck survives roof removal", grid.TerrainAt(bare) == Deck);
        grid.SetTerrain(bare, TerrainDefOf.MetalTile);
        c.Check("new finish after roof loss", grid.TerrainAt(bare) == TerrainDefOf.MetalTile && grid.FoundationAt(bare) == Deck);
        grid.RemoveTopLayer(bare, false);
        grid.RemoveFoundation(bare, false);
        c.Check("bare deck removal reveals current support", grid.TerrainAt(bare) ==
            (baseline ? ABDefOf.AB_RoofSurface : ABDefOf.AB_OpenAir));
        if (baseline) grid.SetFoundation(upper, Deck);
        grid.SetTerrain(upper, TerrainDefOf.MetalTile);
        c.Check("ordinary finish over foundation", grid.TerrainAt(upper) == TerrainDefOf.MetalTile && grid.FoundationAt(upper) == Deck);
        RemoveRoof(upper);
        c.Check("finish on deck after roof removal", grid.TerrainAt(upper) ==
            (baseline ? Deck : TerrainDefOf.MetalTile) && grid.FoundationAt(upper) == Deck);
        if (grid.UnderTerrainAt(upper) != null) grid.RemoveTopLayer(upper, false);
        c.Check("bare deck after removing finish", grid.TerrainAt(upper) == Deck);
        grid.RemoveFoundation(upper, false);
        c.Check("removed deck reveals current air", grid.TerrainAt(upper) == ABDefOf.AB_OpenAir);
    }

    private void Verify(Context c, string stage)
    {
        c.Check(stage + " deck count", built.Count == (baseline ? 1 : 5));
        foreach (var cell in built)
            c.Check(stage + " walkable foundation " + cell, c.Map.terrainGrid.FoundationAt(cell) == Deck
                && cell.Walkable(c.Map) && c.Map.terrainGrid.BaseTerrainAt(cell) ==
                    (ABBands.CompOf(c.Map).BandOf(cell) == 1 ? TerrainDefOf.Sand : ABDefOf.AB_RoofSurface));
    }
}
