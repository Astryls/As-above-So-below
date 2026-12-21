using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Rwtf;
using UnityEngine;
using Verse;

// Build with Tests/WorkshopParity.cs. The fixture has playable rows 0–61 and 64–125.
public sealed class ProjectileBoundariesScenario : Rwtf.Scenario
{
    public override string Id => "aasb.projectile-boundaries";
    public override string Intent => "Vanilla wild and forced misses near a floor seam land at the adjacent edge of the aimed floor.";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };
    public override string[] RequiredDefs => new[] { "AB2_LadderUp" };
    public override FixtureProvider Fixture => new WorkshopParityFixture();

    private bool done;

    public override bool AdvanceNative(Context c)
    {
        if (done)
            return true;

        var getForcedMiss = AccessTools.Method(typeof(Verb_LaunchProjectile), "GetForcedMissTarget", new[] { typeof(float) });
        var targetField = AccessTools.Field(typeof(Verb), "currentTarget");
        Thing caster = c.Map.listerThings.ThingsOfDef(c.Def<ThingDef>("AB2_LadderUp")).Single();
        var verb = new Verb_Shoot { caster = caster, verbProps = new VerbProperties() };

        foreach (int edge in new[] { 61, 64 })
        {
            var target = new IntVec3(68, 0, edge);
            var source = new IntVec3(18, 0, edge);
            targetField.SetValue(verb, new LocalTargetInfo(target));

            CheckSamples(c, "wild", edge, map =>
            {
                var line = new ShootLine(source, target);
                line.ChangeDestToMissWild(0f, true, map);
                return line.Dest;
            });
            CheckSamples(c, "forced", edge, map =>
            {
                // With no caster, the forced-miss postfix leaves the native random offset alone.
                verb.caster = map == null ? null : caster;
                return (IntVec3)getForcedMiss.Invoke(verb, new object[] { 10f });
            });
        }
        done = true;
        return true;
    }

    private static void CheckSamples(Context c, string path, int edge, Func<Map, IntVec3> scatter)
    {
        int outside = 0;
        int acrossGutter = 0;
        int mismatches = 0;
        for (int seed = 0; seed < 256; seed++)
        {
            IntVec3 raw = Seeded(seed, () => scatter(null));
            IntVec3 actual = Seeded(seed, () => scatter(c.Map));
            bool escaped = edge == 61 ? raw.z > edge : raw.z < edge;
            if (escaped)
                outside++;
            if (edge == 61 ? raw.z >= 64 : raw.z <= 61)
                acrossGutter++;
            var expected = new IntVec3(raw.x, 0, escaped ? edge : raw.z);
            if (actual != expected)
                mismatches++;
        }
        c.Check($"{path} at row {edge}: seeded samples include gutter skips and clamp directly to the aimed edge",
            acrossGutter > 0 && mismatches == 0, new { outside, acrossGutter, mismatches });
    }

    private static IntVec3 Seeded(int seed, Func<IntVec3> scatter)
    {
        Rand.PushState(seed);
        try
        {
            return scatter();
        }
        finally
        {
            Rand.PopState();
        }
    }

    public override void Assert(Context c) => c.Check("the vanilla scatter checks ran", done);
}

public sealed class ProjectileBoundariesCEScenario : Rwtf.Scenario
{
    public override string Id => "aasb.projectile-boundaries-ce";
    public override string Intent => "CE limits horizontal steps to the current floor and still permits vertical crossings and world travel.";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "CETeam.CombatExtended" };
    public override string[] RequiredDefs => new[] { "AB2_LadderUp", "Fragment_Small" };
    public override FixtureProvider Fixture => new WorkshopParityFixture();

    private static Type Projectile => AccessTools.TypeByName("CombatExtended.ProjectileCE");
    private bool done;

    public override bool AdvanceNative(Context c)
    {
        if (done)
            return true;

        foreach (int x in new[] { 39, 43, 47, 79, 83 })
            ClearColumn(c.Map, x);
        c.Map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();

        var gutter = Step(c, new Vector3(39.5f, 0.8f, 61.5f), new Vector3(0f, 0f, 1f));
        var skipUp = Step(c, new Vector3(39.5f, 0.8f, 61.5f), new Vector3(0f, 0f, 4f));
        var skipDown = Step(c, new Vector3(43.5f, 0.8f, 64.5f), new Vector3(0f, 0f, -4f));
        var lastPlayable = Step(c, new Vector3(39.5f, 0.8f, 60.5f), new Vector3(0f, 0f, 1.25f));
        c.Check("CE rejects gutter entry and one-step gutter skips in both directions before moving",
            gutter == (true, 61.5f) && skipUp == (true, 61.5f) && skipDown == (true, 64.5f),
            new { gutter = gutter.ToString(), skipUp = skipUp.ToString(), skipDown = skipDown.ToString() });
        c.Check("CE can still reach the last playable row",
            lastPlayable == (false, 61.75f), new { lastPlayable.z, lastPlayable.destroyed });

        var world = Step(c, new Vector3(43.5f, 0.8f, 61.5f), new Vector3(0f, 0f, 4f), world: true);
        c.Check("a valid global target can fly through logical edges toward the physical map edge",
            world == (false, 65.5f), new { world.z, world.destroyed });

        c.Map.terrainGrid.SetTerrain(new IntVec3(47, 0, 84), c.Def<TerrainDef>("AB_OpenAir"));
        var up = Step(c, new Vector3(47.5f, 1.5f, 20.5f), new Vector3(0f, 1f, 0.25f), ticks: 2);
        var down = Step(c, new Vector3(47.5f, 0.3f, 84.5f), new Vector3(0f, -0.6f, 0.25f), ticks: 2);
        c.Check("flight can cross an opening up or down and continue in the receiving floor",
            up == (false, 85f) && down == (false, 21f), new { up = up.ToString(), down = down.ToString() });

        Thing floorWall = SpawnWall(c.Map, 79, 61);
        Thing physicalWall = SpawnWall(c.Map, 83, 0);
        int floorHP = floorWall.HitPoints;
        int physicalHP = physicalWall.HitPoints;
        var floorExit = Step(c, new Vector3(79.5f, 0.65f, 58.5f), new Vector3(0f, 0f, 4f));
        var physicalExit = Step(c, new Vector3(83.5f, 0.65f, 3.5f), new Vector3(0f, 0f, -4f));
        c.Check("CE skips inside-edge blockers on an exiting step at both kinds of edge",
            floorExit == (true, 58.5f) && physicalExit == (true, 3.5f)
                && floorWall.HitPoints == floorHP && physicalWall.HitPoints == physicalHP,
            new { floorExit = floorExit.ToString(), physicalExit = physicalExit.ToString(), floorWall.HitPoints, physicalHP, floorHP });

        var hit = Step(c, new Vector3(79.5f, 0.65f, 58.5f), new Vector3(0f, 0f, 3.25f));
        c.Check("a non-exiting step still collides with the wall on the last playable row",
            hit.destroyed && hit.z >= 60.9f && floorWall.HitPoints < floorHP, new { hit.z, hit.destroyed, floorWall.HitPoints, floorHP });

        done = true;
        return true;
    }

    private static Thing SpawnWall(Map map, int x, int z) =>
        GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), new IntVec3(x, 0, z), map);

    private static void ClearColumn(Map map, int x)
    {
        for (int z = 0; z < map.Size.z; z++)
        {
            var cell = new IntVec3(x, 0, z);
            foreach (Thing thing in cell.GetThingList(map).ToArray())
            {
                if (thing is Pawn)
                    continue;
                if (thing.def.destroyable)
                    thing.Destroy();
                else
                    thing.DeSpawn();
            }
            map.roofGrid.SetRoof(cell, null);
        }
    }

    private static (bool destroyed, float z) Step(Context c, Vector3 origin, Vector3 velocity,
        bool world = false, int ticks = 1)
    {
        Thing caster = c.Map.listerThings.ThingsOfDef(c.Def<ThingDef>("AB2_LadderUp")).Single();
        Thing round = GenSpawn.Spawn(c.Def<ThingDef>("Fragment_Small"), origin.ToIntVec3(), c.Map);
        try
        {
            var projectile = Projectile;
            AccessTools.Field(projectile, "forcedTrajectoryWorker").SetValue(round,
                Activator.CreateInstance(AccessTools.TypeByName("CombatExtended.BallisticsTrajectoryWorker")));
            AccessTools.Field(projectile, "lerpPosition").SetValue(round, false);
            AccessTools.Method(projectile, "Launch",
                new[] { typeof(Thing), typeof(Vector2), typeof(float), typeof(float), typeof(float), typeof(float), typeof(Thing), typeof(float) })
                .Invoke(round, new object[] { caster, new Vector2(origin.x, origin.z), 0f, velocity.z < 0f ? 180f : 0f,
                    origin.y, 100f, round, -1f });
            AccessTools.Field(projectile, "velocity").SetValue(round, velocity);
            AccessTools.Field(projectile, "radius").SetValue(round, 0f);
            if (world)
                AccessTools.Field(projectile, "globalTargetInfo").SetValue(round, new GlobalTargetInfo(c.Map.Tile));

            var tick = AccessTools.DeclaredMethod(projectile, "Tick");
            for (int i = 0; i < ticks && !round.Destroyed; i++)
                tick.Invoke(round, null);
            var exact = (Vector3)AccessTools.Property(projectile, "ExactPosition").GetValue(round);
            return (round.Destroyed, exact.z);
        }
        finally
        {
            if (!round.Destroyed)
                round.Destroy();
        }
    }

    public override void Assert(Context c) => c.Check("the CE movement checks ran", done);
}
