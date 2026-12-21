using System.Linq;
using HarmonyLib;
using RimWorld;
using Rwtf;
using UnityEngine;
using Verse;

// Build with WorkshopParity.cs. Run with and without Gunplay (Forked) before the floor mod.
public sealed class ProjectileClockScenario : Rwtf.Scenario
{
    public override string Id => "aasb.projectile-clock";
    public override string Intent => "Cross-floor bullets move on the first tick and cross on the engine's clock";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };
    public override string[] RequiredDefs => new[] { "AB2_LadderUp", "Bullet_AssaultRifle", "Gun_AssaultRifle" };
    public override FixtureProvider Fixture => new WorkshopParityFixture();

    private bool done;

    public override bool AdvanceNative(Context c)
    {
        var source = new IntVec3(58, 0, 86);
        var target = new IntVec3(58, 0, 4);
        foreach (var cell in new CellRect(58, 4, 1, 18))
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

        var shooter = c.SpawnPawn("shooter", "Colonist", source, Faction.OfPlayer);
        var gun = (ThingWithComps)ThingMaker.MakeThing(c.Def<ThingDef>("Gun_AssaultRifle"));
        shooter.equipment.AddEquipment(gun);
        var p = (Projectile)GenSpawn.Spawn(c.Def<ThingDef>("Bullet_AssaultRifle"), source, c.Map);
        p.Launch(shooter, shooter.DrawPos, target, target, ProjectileHitFlags.None, false, gun);
        float duration = (float)AccessTools.Property(typeof(Projectile), "StartingTicksToImpact").GetValue(p);
        int ticks = (int)AccessTools.Field(typeof(Projectile), "ticksToImpact").GetValue(p);
        c.Check("launch countdown matches the engine", ticks == Mathf.CeilToInt(duration), new { ticks, duration });

        var step = AccessTools.Method(typeof(Projectile), "TickInterval");
        Vector3 start = p.ExactPosition;
        int crossing = 0;
        int elapsed = 0;
        while (p.Spawned && elapsed < 60)
        {
            step.Invoke(p, new object[] { 1 });
            elapsed++;
            if (elapsed == 1)
                c.Check("bullet leaves the muzzle immediately", p.ExactPosition.z < start.z);
            if (crossing == 0 && p.Position.z < 64)
                crossing = elapsed;
        }
        c.Check("the floor transition uses the same clock", crossing == ticks - Mathf.FloorToInt(duration / 2f),
            new { duration, ticks, crossing });
        c.Check("bullet reaches the target on time", !p.Spawned && elapsed == ticks && p.Position == target,
            new { elapsed, ticks, cell = p.Position.ToString() });
        done = true;
        return true;
    }

    public override void Assert(Context c) => c.Check("projectile clock exercised", done);
}
