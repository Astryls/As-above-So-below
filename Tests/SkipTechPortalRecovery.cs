using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Rwtf;
using Verse;
using Verse.AI;

public abstract class SkipTechPortalRecovery : Rwtf.Scenario
{
    private static readonly IntVec3 Entry = new IntVec3(55, 0, 24);
    private static readonly IntVec3 Home = Entry - IntVec3.North * 2;
    private static readonly IntVec3 AlternateExit = new IntVec3(71, 0, 104);
    protected enum Exercise { Detour, Wait, Alternate, OccupiedGoal, Seal, SealOnlyRoute, Opposed }
    protected abstract Exercise Case { get; }
    private IntVec3 Exit => new IntVec3(71, 0, Case is Exercise.Wait or Exercise.Alternate or Exercise.SealOnlyRoute or Exercise.Opposed ? 101 : 37);
    private IntVec3 Goal => Case == Exercise.OccupiedGoal ? Exit : Exit + IntVec3.East * 2;
    private static IntVec3 ReturnGoal => Entry + IntVec3.East;
    private bool SealsExit => Case is Exercise.Seal or Exercise.SealOnlyRoute;
    private bool WaitsForBlocker => Case is Exercise.Wait or Exercise.Alternate or Exercise.OccupiedGoal;
    private static readonly Type DoorComp = AccessTools.TypeByName("MigCorp.Skiptech.SkipNet.Comps.CompSkipdoor");
    private static readonly MethodInfo IsCrossing = AccessTools.Method(
        AccessTools.TypeByName("AsAboveSoBelow.ABWormholePather"), "IsCrossing");

    private static readonly MethodInfo AvoidedPortal = AccessTools.Method(
        AccessTools.TypeByName("AsAboveSoBelow.ABRegisteredPortals"), "AvoidedPortal");

    private static SkipTechPortalRecovery active;
    private readonly Harmony observer = new Harmony("rwtf.aasb.skiptech.recovery");
    private readonly Dictionary<FieldInfo, object> savedSettings = new();
    private Pawn traveler, other;
    private ThingWithComps entryDoor, exitDoor, alternateDoor;
    private object settings;
    private int requests, detours, landings, returnLandings, alternateLandings, arrivals, flashes, shocks;

    public override string Intent => "Complete or safely replan native orders around blocked or disconnected SkipTech exits.";
    public override string EvidenceLevel => "assigned-job";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "migcorp.skiptech" };
    public override string[] RequiredDefs => new[] { "MigcorpSkipdoor", "Wall" };
    public override FixtureProvider Fixture => new WorkshopParityFixture(null);

    public override void Setup(Context c)
    {
        entryDoor = SpawnDoor(c, Entry);
        exitDoor = SpawnDoor(c, Exit);
        if (Case == Exercise.Alternate)
        {
            alternateDoor = SpawnDoor(c, AlternateExit);
            alternateDoor.SetForbidden(true, false);
        }
        traveler = c.SpawnPawn("skip-traveler", "Colonist", Case == Exercise.Opposed ? Entry : Home, Faction.OfPlayer);
        traveler.drafter.Drafted = true;
        if (!SealsExit)
        {
            other = c.SpawnPawn("skip-other", "Colonist", Case == Exercise.Opposed ? Exit : Exit - IntVec3.North * 2, Faction.OfPlayer);
            other.drafter.Drafted = true;
        }

        settings = AccessTools.Field(AccessTools.TypeByName("MigCorp.Skiptech.MigcorpSkiptechMod"), "Settings").GetValue(null);
        Set("disableUnpoweredSkipdoors", false);
        // Keep random skip shock from interrupting the alternate-route order after landing.
        Set("disableSkipShock", Case == Exercise.Alternate);
        Set("worthItFactor", 1f);
        Set("skipCost", 1f);
        active = this;
        Observe(typeof(PathFinder), "PushRequest", nameof(RecordRequest));
        Observe(typeof(Pawn_MindState), "MindStateTickInterval", nameof(KeepCollision));
        Observe(DoorComp, "Notify_PawnArrived", nameof(RecordArrival));
        Observe(DoorComp, "Notify_PawnTeleported", nameof(RecordLanding));
        Observe(AccessTools.TypeByName("MigCorp.Skiptech.Utils.FxUtil"), "PlaySkip", nameof(RecordFlash));
        Observe(AccessTools.TypeByName("MigCorp.Skiptech.SkipNet.Comps.CompSkipdoor_Powered"), "ApplySkipShock", nameof(RecordShock));
    }

    private static ThingWithComps SpawnDoor(Context c, IntVec3 cell)
    {
        var door = (ThingWithComps)GenSpawn.Spawn(ThingMaker.MakeThing(c.Def<ThingDef>("MigcorpSkipdoor")), cell, c.Map);
        door.SetFaction(Faction.OfPlayer);
        return door;
    }

    private void Set(string name, object value)
    {
        var field = AccessTools.Field(settings.GetType(), name);
        savedSettings.Add(field, field.GetValue(settings));
        field.SetValue(settings, value);
    }

    private void Observe(Type type, string method, string callback) =>
        observer.Patch(AccessTools.Method(type, method),
            postfix: new HarmonyMethod(typeof(SkipTechPortalRecovery), callback));

    private static void RecordRequest(PathRequest request)
    {
        if (request.pawn != active?.traveler)
            return;

        active.requests++;
        if (AvoidedPortal.Invoke(null, new object[] { request }) != null)
            active.detours++;
    }

    // Keep the vanilla collision predicates active for these drafted test pawns.
    private static void KeepCollision(Pawn_MindState __instance)
    {
        if (__instance == active?.traveler.mindState || __instance == active?.other?.mindState)
            __instance.anyCloseHostilesRecently = true;
    }

    private static void RecordArrival(Pawn pawn)
    {
        if (pawn == active?.traveler)
            active.arrivals++;
    }

    private static void RecordLanding(ThingComp __instance, Pawn pawn)
    {
        if (pawn == active?.traveler)
        {
            active.landings++;
            if (__instance.parent == active.alternateDoor && pawn.Position == AlternateExit)
                active.alternateLandings++;
        }
        if (pawn == active?.other)
            active.returnLandings++;
    }

    private static void RecordFlash() => active.flashes++;

    private static void RecordShock(Pawn pawn)
    {
        if (pawn == active?.traveler)
            active.shocks++;
    }

    private static bool Holding(Pawn pawn) => (bool)IsCrossing.Invoke(null, new object[] { pawn });

    private static void Go(Pawn pawn, IntVec3 goal)
    {
        pawn.mindState.anyCloseHostilesRecently = true;
        var job = JobMaker.MakeJob(JobDefOf.Goto, goal);
        job.playerForced = true;
        job.collideWithPawns = true;
        pawn.jobs.StartJob(job, JobCondition.InterruptForced);
    }

    private bool SelectedSkip()
    {
        var path = traveler.pather.curPath;
        return path != null && Enumerable.Range(0, path.NodesLeftCount - 1)
            .Any(i => path.Peek(i) == Entry && path.Peek(i + 1) == Exit);
    }

    private bool CanUseAlternateExit()
    {
        var accessType = AccessTools.TypeByName("MigCorp.Skiptech.SkipNet.SkipNetAccessContext");
        var access = Activator.CreateInstance(accessType, traveler, false);
        return (bool)AccessTools.Method(DoorComp, "IsExitableBy")
            .Invoke(alternateDoor.AllComps.Single(DoorComp.IsInstanceOfType), new[] { access });
    }

    public override void Assert(Context c)
    {
        c.Check("real unpowered SkipTech doors at both mouths",
            new[] { entryDoor, exitDoor }.All(door => door.Spawned && door.GetComp<CompPowerTrader>().Off));
        if (Case == Exercise.Alternate)
            c.Check("the third door is inaccessible and the goal has no walking route",
                alternateDoor.Spawned && !CanUseAlternateExit()
                && !c.Map.reachability.CanReach(Home, Goal, PathEndMode.OnCell, TraverseMode.PassDoors));
        Go(traveler, Goal);
        using var job = new JobObservation(traveler, c);
        if (Case == Exercise.Opposed)
        {
            Go(other, ReturnGoal);
            bool opposed = false;
            c.Wait(() =>
            {
                opposed |= Holding(traveler) && Holding(other) && traveler.Position == Entry && other.Position == Exit
                    && PawnUtility.PawnBlockingPathAt(Exit, traveler) == other
                    && PawnUtility.PawnBlockingPathAt(Entry, other) == traveler;
                return traveler.Position == Goal && other.Position == ReturnGoal;
            }, 600, 25, "finish both reciprocal orders");
            c.Check("reciprocal occupied mouths yield and each pawn lands once", opposed && landings == 2
                && returnLandings == 2 && !Holding(traveler) && !Holding(other));
            return;
        }

        c.Wait(SelectedSkip, 100, 20, "select the SkipTech route");
        c.Check("the native path selects the skip before entering", traveler.Position != Entry && !Holding(traveler));
        int requestsAtHold;
        if (SealsExit)
        {
            c.Wait(() => Holding(traveler) && traveler.stances.FullBodyBusy && arrivals == 2,
                160, 20, "start unpowered charging");
            requestsAtHold = requests;
            foreach (var cell in CellRect.CenteredOn(Exit, 1).EdgeCells)
                GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), cell, c.Map).SetFaction(Faction.OfPlayer);
            c.Map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
            c.Map.reachability.ClearCache();
            c.Check("exit has no walking route to goal while charging",
                !c.Map.reachability.CanReach(Exit, Goal, PathEndMode.OnCell, TraverseMode.PassDoors)
                && Holding(traveler) && exitDoor.Spawned);
            c.Check("registered reachability can route back through entry only when there is a walking detour",
                c.Map.reachability.CanReach(Exit, Goal, PathEndMode.OnCell, TraverseParms.For(traveler, Danger.Deadly))
                == (Case == Exercise.Seal));
        }
        else
        {
            other.Position = Exit;
            other.pather.StopDead();
            other.mindState.anyCloseHostilesRecently = true;
            var wait = JobMaker.MakeJob(JobDefOf.Wait);
            wait.expiryInterval = 1800;
            wait.playerForced = true;
            wait.collideWithPawns = true;
            other.jobs.StartJob(wait, JobCondition.InterruptForced);
            c.Check("stationary pawn blocks the selected landing cell", !other.pather.Moving
                && PawnUtility.PawnBlockingPathAt(Exit, traveler) == other);
            c.Wait(() => Holding(traveler), 180, 20, "reach the occupied entry hold");
            requestsAtHold = requests;
            if (WaitsForBlocker)
            {
                int releaseAt = c.Tick + 180;
                c.Wait(() => c.Tick >= releaseAt || !Holding(traveler), 181, 20, "hold while the only route is occupied");
                c.Check("order waits at entry when every route needs the occupied cell",
                    c.Tick >= releaseAt && traveler.Position == Entry && Holding(traveler)
                    && requests - requestsAtHold <= (Case == Exercise.OccupiedGoal ? 1 : 0) && landings == 0
                    && (Case != Exercise.Alternate || detours == 0),
                    new { requests, requestsAtHold, detours, landings });
                if (Case == Exercise.Alternate)
                {
                    alternateDoor.SetForbidden(false, false);
                    c.Check("the new exit is eligible while the original blocker stays in place",
                        CanUseAlternateExit() && other.Position == Exit
                        && PawnUtility.PawnBlockingPathAt(Exit, traveler) == other
                        && c.Map.reachability.CanReach(AlternateExit, Goal, PathEndMode.OnCell, TraverseMode.PassDoors));
                }
                else
                    other.Position = Exit - IntVec3.North * 2;
            }
        }

        int finishBy = c.Tick + 1100;
        c.Wait(() => job.Outcome != JobOutcome.Started || c.Tick >= finishBy, 1101, 30, "complete the original Goto");
        var outcome = Case == Exercise.SealOnlyRoute ? JobOutcome.Failed : JobOutcome.Succeeded;
        var finalCell = Case == Exercise.SealOnlyRoute ? Entry : Goal;
        c.Check("original order resolves with the expected route and no request loop",
            job.Outcome == outcome && traveler.Position == finalCell && !Holding(traveler)
            && requests - requestsAtHold <= (Case == Exercise.Wait ? 0 : 1)
            && detours == (Case is Exercise.Detour or Exercise.Alternate or Exercise.OccupiedGoal ? 1 : 0)
            && landings == (WaitsForBlocker ? 2 : 0),
            new { requests, requestsAtHold, detours, landings, arrivals, flashes, shocks, holding = Holding(traveler), outcome = job.Outcome.ToString() });
        if (SealsExit)
            c.Check("sealed exit applies no landing effects or shock", arrivals == 2 && flashes == 0 && shocks == 0);
        if (Case is Exercise.Detour or Exercise.Alternate)
            c.Check("the blocker stays on the skip exit", other.Position == Exit && !other.pather.Moving);
        if (Case == Exercise.Alternate)
            c.Check("the traveler lands at the newly eligible exit exactly once", alternateLandings == 1,
                new { alternateLandings });
    }

    public override void AfterReload(Context c)
    {
        c.Check("traveler's final position persists",
            c.Subject<Pawn>("skip-traveler").Position == (Case == Exercise.SealOnlyRoute ? Entry : Goal));
        if (Case == Exercise.Opposed)
            c.Check("reciprocal goal persists", c.Subject<Pawn>("skip-other").Position == ReturnGoal);
    }

    public override void Teardown(Context c)
    {
        observer.UnpatchAll(observer.Id);
        foreach (var pair in savedSettings)
            pair.Key.SetValue(settings, pair.Value);
        active = null;
    }
}

public sealed class SkipTechBlockedDetour : SkipTechPortalRecovery
{
    public override string Id => "aasb.skiptech-blocked-detour";
    protected override Exercise Case => Exercise.Detour;
}

public sealed class SkipTechBlockedWait : SkipTechPortalRecovery
{
    public override string Id => "aasb.skiptech-blocked-wait";
    protected override Exercise Case => Exercise.Wait;
}

public sealed class SkipTechBlockedWaitAlternate : SkipTechPortalRecovery
{
    public override string Id => "aasb.skiptech-blocked-wait-alternate";
    protected override Exercise Case => Exercise.Alternate;
}

public sealed class SkipTechOccupiedGoal : SkipTechPortalRecovery
{
    public override string Id => "aasb.skiptech-occupied-goal";
    protected override Exercise Case => Exercise.OccupiedGoal;
}

public sealed class SkipTechSealedExit : SkipTechPortalRecovery
{
    public override string Id => "aasb.skiptech-sealed-exit";
    protected override Exercise Case => Exercise.Seal;
}

public sealed class SkipTechSealedOnlyRoute : SkipTechPortalRecovery
{
    public override string Id => "aasb.skiptech-sealed-only-route";
    protected override Exercise Case => Exercise.SealOnlyRoute;
}

public sealed class SkipTechOpposedTravel : SkipTechPortalRecovery
{
    public override string Id => "aasb.skiptech-opposed-travel";
    protected override Exercise Case => Exercise.Opposed;
}
