using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Rwtf;
using UnityEngine;
using Verse;

public sealed class ShotDistanceScenario : Rwtf.Scenario
{
    private static readonly IntVec3 ShooterCell = new IntVec3(71, 0, 95);
    private static readonly IntVec3 LowerCell = new IntVec3(66, 0, 31);
    private static readonly IntVec3 UpperCell = new IntVec3(66, 0, 95);
    private static readonly FieldInfo ForcedMiss = AccessTools.Field(typeof(VerbProperties), "forcedMissRadius");
    private static bool replaceVector;
    private static bool replaceDistance;
    private static int samples;
    private static float adjustedRadius;
    private Harmony observer;

    public override string Id => "aasb.shot-distance";
    public override string Intent => "Check vanilla hit factors and forced-miss scaling against physical distance across two floors";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };
    public override string[] RequiredDefs => new[] { "AB2_LadderUp", "Gun_BoltActionRifle" };
    public override FixtureProvider Fixture => new WorkshopParityFixture();

    public override void Setup(Context c)
    {
        Pawn shooter = CrossLevelFireShow.SpawnClean(c, "shooter", ShooterCell);
        CrossLevelFireShow.MakeAbleToShoot(shooter);
        shooter.drafter.Drafted = true;
        shooter.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(c.Def<ThingDef>("Gun_BoltActionRifle")));
        Pawn target = CrossLevelFireShow.SpawnClean(c, "target", LowerCell);
        target.drafter.Drafted = true;
    }

    public override void Assert(Context c)
    {
        Pawn shooter = c.Subject<Pawn>("shooter");
        Pawn target = c.Subject<Pawn>("target");
        Verb verb = shooter.equipment.PrimaryEq.PrimaryVerb;
        c.Check("shooter and target are on the intended floors", shooter.Position == ShooterCell && target.Position == LowerCell);

        bool needsSight = verb.verbProps.requireLineOfSight;
        bool canGoWild = verb.verbProps.canGoWild;
        object originalRadius = ForcedMiss.GetValue(verb.verbProps);
        PawnPosture originalPosture = target.jobs.posture;
        observer = new Harmony("aasb.test.shot-distance");
        observer.Patch(AccessTools.Method(typeof(VerbUtility), nameof(VerbUtility.CalculateAdjustedForcedMiss)),
            prefix: new HarmonyMethod(typeof(ShotDistanceScenario), nameof(ReplaceVector)) { priority = Priority.First },
            postfix: new HarmonyMethod(typeof(ShotDistanceScenario), nameof(ObserveRadius)) { priority = Priority.Last });
        try
        {
            // Use a vanilla projectile verb with LOS disabled to isolate accuracy from the opening geometry.
            verb.verbProps.requireLineOfSight = false;
            target.jobs.posture = PawnPosture.LayingOnGroundFaceUp;
            c.Check("target is prone for posture and execution checks", target.GetPosture() != PawnPosture.Standing);
            CheckReport(c, shooter, verb, target, Mathf.Sqrt(29f), 0.5f, 1f, "cross-floor");
            CheckReport(c, shooter, verb, UpperCell, 5f, 1f, 1f, "same-floor");
            verb.verbProps.canGoWild = false;
            CheckReport(c, shooter, verb, target, Mathf.Sqrt(29f), 0.5f, 1f, "cross-floor without wild shots");
            verb.verbProps.canGoWild = canGoWild;

            target.Position = LowerCell + IntVec3.East * 2 + IntVec3.North;
            CheckReport(c, shooter, verb, target, Mathf.Sqrt(14f), 1f, 7.5f, "cross-floor execution");
            target.Position = LowerCell + IntVec3.East + IntVec3.North * 2;
            CheckReport(c, shooter, verb, target, Mathf.Sqrt(24f), 0.5f, 1f, "cross-floor posture boundary");
            target.Position = LowerCell + IntVec3.East + IntVec3.North;
            CheckReport(c, shooter, verb, target, Mathf.Sqrt(21f), 0.5f, 1f, "cross-floor posture");
            target.Position = LowerCell + IntVec3.East * 2 + IntVec3.North * 2;
            CheckReport(c, shooter, verb, target, Mathf.Sqrt(17f), 1f, 1f, "cross-floor execution boundary");

            ForcedMiss.SetValue(verb.verbProps, 4f);
            CheckRadius(c, verb, LowerCell + IntVec3.East * 4, 0f, "cross-floor under minimum");
            CheckRadius(c, verb, LowerCell + IntVec3.East * 3 + IntVec3.North, 2f, "cross-floor at three cells");
            CheckRadius(c, verb, LowerCell, 3.2f, "cross-floor medium");
            CheckRadius(c, verb, LowerCell + IntVec3.West * 2, 4f, "cross-floor full radius");
            CheckRadius(c, verb, UpperCell, 3.2f, "same-floor");
            replaceVector = true;
            CheckRadius(c, verb, LowerCell, 0f, "changed input vector");
            c.Check("unscoped helper retains vanilla vector semantics",
                VerbUtility.CalculateAdjustedForcedMiss(4f, LowerCell - ShooterCell) == 4f);

            observer.Patch(AccessTools.Method(typeof(ShotReport), nameof(ShotReport.HitReportFor)),
                postfix: new HarmonyMethod(typeof(ShotDistanceScenario), nameof(CorrectReport)) { priority = Priority.First });
            replaceDistance = false;
            ShotReport factors = ShotReport.HitReportFor(shooter, verb, target);
            c.Check("factor-only edits survive at the physical distance",
                Near(Read(factors, "distance"), Mathf.Sqrt(17f)) && Read(factors, "factorFromShooterAndDist") == 0.25f
                && Read(factors, "factorFromEquipment") == 0.75f);
            replaceDistance = true;
            ShotReport corrected = ShotReport.HitReportFor(shooter, verb, target);
            c.Check("another patch's distance and accuracy factors survive",
                Read(corrected, "distance") == 11f && Read(corrected, "factorFromShooterAndDist") == 0.25f
                && Read(corrected, "factorFromEquipment") == 0.75f);
        }
        finally
        {
            replaceVector = false;
            target.Position = LowerCell;
            target.jobs.posture = originalPosture;
            verb.verbProps.requireLineOfSight = needsSight;
            verb.verbProps.canGoWild = canGoWild;
            ForcedMiss.SetValue(verb.verbProps, originalRadius);
            observer.UnpatchAll(observer.Id);
        }
    }

    private static void CheckReport(Context c, Pawn caster, Verb verb, LocalTargetInfo target,
        float distance, float posture, float execution, string label)
    {
        ShotReport report = ShotReport.HitReportFor(caster, verb, target);
        float actualDistance = Read(report, "distance");
        float shooter = Read(report, "factorFromShooterAndDist");
        float weapon = Read(report, "factorFromEquipment");
        float expectedShooter = verb.verbProps.canGoWild ? ShotReport.HitFactorFromShooter(caster, distance) : 1f;
        float expectedWeapon = verb.verbProps.GetHitChanceFactor(verb.EquipmentSource, distance);
        float expectedAim = Mathf.Max(0.0201f, expectedShooter * expectedWeapon
            * Read(report, "factorFromWeather") * Read(report, "factorFromCoveringGas") * execution
            + Read(report, "offsetFromDarkness"));
        c.Check(label + " report distance and accuracy factors",
            Near(actualDistance, distance) && Near(shooter, expectedShooter) && Near(weapon, expectedWeapon),
            new { actualDistance, distance, shooter, expectedShooter, weapon, expectedWeapon });
        c.Check(label + " downstream aim chances",
            Near(report.AimOnTargetChance_StandardTarget, expectedAim)
            && Near(report.AimOnTargetChance, expectedAim * Read(report, "factorFromTargetSize") * posture),
            new { actual = report.AimOnTargetChance_StandardTarget, expectedAim, posture, execution });
    }

    private static float Read(ShotReport report, string field) =>
        (float)AccessTools.Field(typeof(ShotReport), field).GetValue(report);

    private static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.00001f;

    private static void CheckRadius(Context c, Verb verb, IntVec3 target, float expected, string label)
    {
        samples = 0;
        var projectiles = verb.caster.Map.listerThings.ThingsInGroup(ThingRequestGroup.Projectile);
        var existing = projectiles.ToArray();
        bool fired = CrossLevelFireShow.CastShot(verb, target);
        foreach (Thing projectile in projectiles.Except(existing).ToArray())
            projectile.Destroy();
        c.Check(label + " cast uses adjusted forced-miss radius", fired && samples == 1 && Near(adjustedRadius, expected),
            new { fired, samples, adjustedRadius, expected });
    }

    private static void CorrectReport(ref ShotReport __result)
    {
        if (replaceDistance)
            AccessTools.StructFieldRefAccess<ShotReport, float>("distance")(ref __result) = 11f;
        AccessTools.StructFieldRefAccess<ShotReport, float>("factorFromShooterAndDist")(ref __result) = 0.25f;
        AccessTools.StructFieldRefAccess<ShotReport, float>("factorFromEquipment")(ref __result) = 0.75f;
    }

    private static void ReplaceVector(ref IntVec3 vector)
    {
        if (replaceVector)
        {
            vector = IntVec3.Zero;
            replaceVector = false;
        }
    }

    private static void ObserveRadius(float __result)
    {
        samples++;
        adjustedRadius = __result;
    }

    public override void AfterReload(Context c) =>
        c.Check("subjects retain their floors after reload",
            c.Subject<Pawn>("shooter").Position == ShooterCell && c.Subject<Pawn>("target").Position == LowerCell);
}
