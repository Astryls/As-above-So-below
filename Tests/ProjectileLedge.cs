using System.Linq;
using HarmonyLib;
using RimWorld;
using Rwtf;
using Verse;

// Build with WorkshopParity and the cross-level fire helpers. Exercise both mod orders
// when testing a mod that adjusts projectile origins after launch.
public sealed class ProjectileLedgeScenario : Rwtf.Scenario
{
    public override string Id => "aasb.projectile-ledge";
    public override string Intent => "A leaning rifleman scatters from the muzzle and cannot shoot through the supporting roof";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };
    public override string[] RequiredDefs => new[] { "AB2_LadderUp", "Gun_AssaultRifle" };
    public override FixtureProvider Fixture => new WorkshopParityFixture();

    private static ShootLine? miss;
    private bool done;

    private static void ObserveMiss(ShootLine __instance) => miss = __instance;

    public override bool AdvanceNative(Context c)
    {
        var lip = new IntVec3(58, 0, 86);
        var below = new IntVec3(58, 0, 22);
        var target = below + IntVec3.South;
        foreach (var cell in new CellRect(55, 16, 7, 6))
        {
            var upper = cell + IntVec3.North * 64;
            foreach (var pos in new[] { cell, upper })
            {
                foreach (var thing in pos.GetThingList(c.Map).ToArray())
                    if (thing.def.destroyable && !(thing is Pawn)) thing.Destroy();
                c.Map.roofGrid.SetRoof(pos, null);
            }
            c.Map.terrainGrid.SetTerrain(upper, c.Def<TerrainDef>("AB_OpenAir"));
        }
        var walls = new CellRect(55, 22, 7, 2).Cells.Select(cell =>
            GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), cell, c.Map)).ToArray();
        var shooter = CrossLevelFireShow.SpawnClean(c, "ledge", lip);
        CrossLevelFireShow.MakeAbleToShoot(shooter);
        shooter.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(c.Def<ThingDef>("Gun_AssaultRifle")));
        var verb = shooter.equipment.PrimaryEq.PrimaryVerb;
        c.Check("shot needs a forward lean", verb.TryFindShootLineFromTo(lip, target, out ShootLine line)
            && line.Source == lip + IntVec3.South);

        var step = AccessTools.Method(typeof(Projectile), "TickInterval");
        var observer = new Harmony("aasb.test.ledge");
        observer.Patch(AccessTools.Method(typeof(ShootLine), "ChangeDestToMissWild"),
            postfix: new HarmonyMethod(typeof(ProjectileLedgeScenario), nameof(ObserveMiss)));
        int fired = 0, scattered = 0, invalid = 0, across = 0, stopped = 0;
        try
        {
            for (int i = 0; i < 200; i++)
            {
                miss = null;
                if (!CrossLevelFireShow.CastShot(verb, target)) break;
                fired++;
                if (miss is ShootLine wild)
                {
                    scattered++;
                    if (wild.Source != below || wild.Dest.z > below.z) invalid++;
                }
                var round = CrossLevelFireShow.Projectiles(c.Map).OfType<Projectile>().Single();
                for (int tick = 0; tick < 60 && round.Spawned; tick++)
                    step.Invoke(round, new object[] { 1 });
                if (round.Spawned) break;
                if (round.Position.z < 64) across++;
                else stopped++;
            }
        }
        finally
        {
            observer.UnpatchAll(observer.Id);
        }
        c.Check("wild misses respect the projected muzzle and vanilla direction test",
            scattered > 0 && invalid == 0, new { scattered, invalid });
        c.Check("shots cross or stop on the roof without damaging the supports",
            fired == 200 && across + stopped == fired && across > 0 && stopped > 0
            && walls.All(w => !w.Destroyed && w.HitPoints == w.MaxHitPoints), new { fired, across, stopped });
        done = true;
        return true;
    }

    public override void Assert(Context c) => c.Check("ledge volley finished", done);
}
