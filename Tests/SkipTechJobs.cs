using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Rwtf;
using Verse;
using Verse.AI;

public abstract class SkipTechJobScenario : Rwtf.Scenario
{
    protected static readonly IntVec3 Home = new(56, 0, 32);
    private const string DoorDef = "MigcorpSkipdoor";
    private const string DoorType = "MigCorp.Skiptech.SkipNet.Comps.CompSkipdoor";
    private const string ObserverId = "rwtf.aasb.skiptech-jobs";

    private static SkipTechJobScenario observing;
    private FieldInfo disableUnpowered;
    private FieldInfo disableShock;
    private object settings;
    private bool savedUnpowered, savedShock;
    private ThingWithComps entry, exit;
    private int jobs, nonAutonomousJobs, departureCount, landingNotifications;
    private bool stairsUsed;
    protected Pawn Worker;

    protected virtual bool UpperRoom => true;
    protected virtual bool MixedTravel => false;
    protected virtual int ExpectedJumps => 1;
    protected virtual PathEndMode TargetEndMode => PathEndMode.OnCell;
    private int RoomOffset => UpperRoom ? 64 : 0;
    protected IntVec3 Remote => new(70, 0, 34 + RoomOffset);
    private IntVec3 Entry => new(59, 0, MixedTravel ? 96 : 32);
    private IntVec3 Exit => new(71, 0, 32 + RoomOffset);
    protected abstract string WorkType { get; }
    protected abstract string WorkGiver { get; }
    protected abstract bool IsExpectedJob(Job job);
    protected abstract bool Completed { get; }

    public override string EvidenceLevel => "natural-gameplay";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "migcorp.skiptech" };
    public override string[] RequiredDefs => new[] { DoorDef, "Wall" };
    public override string[] RequiredTypes => new[] { DoorType };
    public override FixtureProvider Fixture => new WorkshopParityFixture(MixedTravel ? "AB2_StairsUp" : null);

    public override void Setup(Context c)
    {
        var room = new CellRect(67, 30 + RoomOffset, 8, 8);
        foreach (IntVec3 cell in room.EdgeCells)
            GenSpawn.Spawn(ThingMaker.MakeThing(c.Def<ThingDef>("Wall"), ThingDefOf.Steel), cell, c.Map)
                .SetFaction(Faction.OfPlayer);

        entry = SpawnDoor(c, Entry);
        exit = SpawnDoor(c, Exit);
        var workType = c.Def<WorkTypeDef>(WorkType);
        var request = new PawnGenerationRequest(c.Def<PawnKindDef>("Colonist"), Faction.OfPlayer,
            forceGenerateNewPawn: true, canGeneratePawnRelations: false,
            validatorPreGear: pawn => !pawn.WorkTypeIsDisabled(workType));
        Worker = PawnGenerator.GeneratePawn(request);
        GenSpawn.Spawn(Worker, Home, c.Map);
        c.Bind("skiptech-worker", Worker);
        c.Check("eligible worker spawned at home", Worker.Spawned && Worker.Position == Home
            && Worker.Faction == Faction.OfPlayer && !Worker.WorkTypeIsDisabled(workType));
        Worker.drafter.Drafted = true;
        Worker.workSettings.EnableAndInitialize();
        foreach (var work in DefDatabase<WorkTypeDef>.AllDefs.Where(w => !Worker.WorkTypeIsDisabled(w)))
            Worker.workSettings.SetPriority(work, work.defName == WorkType ? 1 : 0);
        c.Check("worker has the required work type enabled", Worker.workSettings.WorkIsActive(workType));

        c.Map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
        c.Check("walking graph cannot reach the target room", !c.Map.reachability.CanReach(Home, Remote,
            PathEndMode.OnCell, TraverseParms.For(TraverseMode.PassDoors)));

        settings = AccessTools.Field(c.OptionalType("MigCorp.Skiptech.MigcorpSkiptechMod"), "Settings").GetValue(null);
        disableUnpowered = AccessTools.Field(settings.GetType(), "disableUnpoweredSkipdoors");
        disableShock = AccessTools.Field(settings.GetType(), "disableSkipShock");
        savedUnpowered = (bool)disableUnpowered.GetValue(settings);
        savedShock = (bool)disableShock.GetValue(settings);
        disableUnpowered.SetValue(settings, true);
        disableShock.SetValue(settings, true);

        var harmony = new Harmony(ObserverId);
        var type = typeof(SkipTechJobScenario);
        harmony.Patch(AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob)),
            postfix: new HarmonyMethod(type, nameof(JobStarted)));
        harmony.Patch(AccessTools.Method(c.OptionalType(DoorType), "Notify_PawnArrived"),
            postfix: new HarmonyMethod(type, nameof(Departing)));
        harmony.Patch(AccessTools.Method(c.OptionalType(DoorType), "Notify_PawnTeleported"),
            postfix: new HarmonyMethod(type, nameof(Landed)));
        observing = this;
    }

    protected abstract void CreateWork(Context c);

    public override void Assert(Context c)
    {
        CreateWork(c);
        c.Check("target is ready and unfinished", !Completed);
        PowerDoors(false);
        c.Check("unpowered doors deny the route", !CanReach(Worker));
        PowerDoors(true);
        c.Check("power restores the route with the same reachability inputs", CanReach(Worker));

        if (!c.Map.areaManager.TryMakeNewAllowed(out var area))
            throw new InvalidOperationException("Could not create the test area.");
        var room = new CellRect(68, 31 + RoomOffset, 6, 6);
        foreach (IntVec3 cell in new CellRect(53, 29, 11, 8).Concat(room))
            area[cell] = cell != Entry && cell != Exit;
        Worker.playerSettings.AreaRestrictionInPawnCurrentMap = area;
        Worker.drafter.Drafted = false;
        c.Check("allowed area admits the target and excludes both skipdoors",
            area[Remote] && !area[Entry] && !area[Exit] && !CanReach(Worker));
        Advance(c, () => false, 400);
        c.Check("denied pawn does not take the remote job or skip",
            jobs == 0 && landingNotifications == 0 && !Completed);

        Worker.playerSettings.AreaRestrictionInPawnCurrentMap = null;
        c.Check("removing the allowed-area restriction restores access", CanReach(Worker));
        Exercise(c);
        c.Event("skiptech-job-outcome", new { jobs, nonAutonomousJobs, departureCount, landingNotifications, stairsUsed,
            completed = Completed, position = Worker.Position.ToString(), currentJob = Worker.CurJobDef?.defName });
        c.Check("ordinary AI started the vanilla job and completed the work", jobs > 0 && nonAutonomousJobs == 0 && Completed);
        c.Check("the worker used the expected skipdoor crossings", landingNotifications == 2 * ExpectedJumps);
        c.Check("mixed route used stairs before the skip", stairsUsed == MixedTravel);
    }

    protected virtual void Exercise(Context c) => Advance(c, () => Completed, 1900);

    protected void DestroyExitDuringCharge(Context c)
    {
        disableUnpowered.SetValue(settings, false);
        PowerDoors(false);
        Advance(c, () => departureCount == 2, 800);
        c.Check("natural job reached the cold skipdoor and is charging",
            jobs > 0 && departureCount == 2 && landingNotifications == 0 && Worker.Position == Entry);
        exit.Destroy();
        c.Check("destroyed endpoint immediately denies reachability", !CanReach(Worker));
        int started = jobs;
        Advance(c, () => false, 200);
        c.Check("stale crossing produces no landing or replacement work while disconnected",
            jobs == started && landingNotifications == 0 && !Completed);
        exit = SpawnDoor(c, Exit);
        disableUnpowered.SetValue(settings, true);
        PowerDoors(true);
        c.Check("replacement endpoint restores reachability", CanReach(Worker));
    }

    private void Advance(Context c, Func<bool> done, int ticks)
    {
        int until = c.Tick + ticks;
        IntVec3 previous = Worker.Position;
        c.Wait(() =>
        {
            var current = Worker.Position;
            if (current.z / 64 != previous.z / 64 && landingNotifications == 0 && ObservesWork(Worker))
                stairsUsed = true;
            previous = current;
            return done() || c.Tick >= until;
        }, ticks + 1, 55, Id);
    }

    private bool CanReach(Pawn pawn) => pawn.CanReach(Remote, TargetEndMode, Danger.Deadly);

    private static ThingWithComps SpawnDoor(Context c, IntVec3 cell)
    {
        var door = (ThingWithComps)GenSpawn.Spawn(ThingMaker.MakeThing(c.Def<ThingDef>(DoorDef)), cell, c.Map);
        door.SetFaction(Faction.OfPlayer);
        return door;
    }

    // Control the two vanilla power inputs without simulating an electrical network.
    private void PowerDoors(bool on)
    {
        entry.GetComp<CompPowerTrader>().PowerOn = on;
        exit.GetComp<CompPowerTrader>().PowerOn = on;
    }

    private static void JobStarted(Pawn ___pawn, Job newJob)
    {
        if (observing != null && ___pawn == observing.Worker && ___pawn.CurJob == newJob && observing.IsExpectedJob(newJob))
        {
            observing.jobs++;
            if (newJob.playerForced || newJob.workGiverDef?.defName != observing.WorkGiver)
                observing.nonAutonomousJobs++;
        }
    }

    private static bool ObservesWork(Pawn pawn) =>
        observing != null && pawn == observing.Worker && pawn.CurJob is { } job && observing.IsExpectedJob(job);

    private static void Departing(Pawn pawn)
    {
        if (ObservesWork(pawn))
            observing.departureCount++;
    }

    private static void Landed(Pawn pawn)
    {
        if (ObservesWork(pawn))
            observing.landingNotifications++;
    }

    public override void AfterReload(Context c) =>
        c.Check("named worker persists", c.Subject<Pawn>("skiptech-worker").Spawned);

    public override void Teardown(Context c)
    {
        observing = null;
        new Harmony(ObserverId).UnpatchAll(ObserverId);
        disableUnpowered?.SetValue(settings, savedUnpowered);
        disableShock?.SetValue(settings, savedShock);
    }
}

public sealed class SkipTechHaulScenario : SkipTechJobScenario
{
    private static readonly IntVec3 Store = new(55, 0, 34);
    private const int StackCount = 17;
    private Map map;
    private Thing steel;
    public override string Id => "aasb.skiptech-haul";
    public override string Intent => "Discover remote steel and haul it to a stockpile after live power, permission and endpoint changes.";
    protected override string WorkType => "Hauling";
    protected override string WorkGiver => "HaulGeneral";
    protected override int ExpectedJumps => 2;
    protected override bool IsExpectedJob(Job job) => job.def == JobDefOf.HaulToCell && job.targetA.Thing == steel;
    protected override bool Completed => Store.GetThingList(map).Any(t => t.def == ThingDefOf.Steel && t.stackCount == StackCount);

    protected override void CreateWork(Context c)
    {
        map = c.Map;
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        zone.AddCell(Store);
        zone.settings.filter.SetDisallowAll();
        zone.settings.filter.SetAllow(ThingDefOf.Steel, true);
        steel = ThingMaker.MakeThing(ThingDefOf.Steel);
        steel.stackCount = StackCount;
        GenSpawn.Spawn(steel, Remote, map);
        steel.SetForbidden(false, false);
    }

    protected override void Exercise(Context c)
    {
        DestroyExitDuringCharge(c);
        base.Exercise(c);
    }
}

public sealed class SkipTechRescueScenario : SkipTechJobScenario
{
    private Pawn patient;
    private Building_Bed bed;
    public override string Id => "aasb.skiptech-rescue";
    public override string Intent => "Discover a downed colonist and find and deliver them to an unassigned bed across a same-floor skip.";
    protected override bool UpperRoom => false;
    protected override string WorkType => "Doctor";
    protected override string WorkGiver => "DoctorRescue";
    protected override int ExpectedJumps => 2;
    protected override bool IsExpectedJob(Job job) => job.def == JobDefOf.Rescue && job.targetA.Thing == patient
        && job.targetB.Thing == bed;
    protected override bool Completed => patient.CurrentBed() == bed;

    protected override void Exercise(Context c)
    {
        c.Check("vanilla rescue eligibility admits the reachable patient", HealthAIUtility.CanRescueNow(Worker, patient));
        c.Check("vanilla bed search finds the only bed from the patient room",
            RestUtility.FindBedFor(patient, Worker, checkSocialProperness: false, guestStatus: patient.GuestStatus) == bed);
        base.Exercise(c);
    }

    protected override void CreateWork(Context c)
    {
        bed = (Building_Bed)GenSpawn.Spawn(ThingMaker.MakeThing(c.Def<ThingDef>("Bed"), ThingDefOf.WoodLog),
            new IntVec3(55, 0, 34), c.Map);
        bed.SetFaction(Faction.OfPlayer);
        patient = c.SpawnPawn("skiptech-patient", "Colonist", Remote, Faction.OfPlayer);
        patient.health.AddHediff(HediffDefOf.Anesthetic);
        c.Check("patient is downed and the rescue bed is unassigned", patient.Downed && !patient.InBed()
            && !bed.OwnersForReading.Any() && RestUtility.CanUseBedEver(patient, bed.def));
    }
}

public sealed class SkipTechMixedMiningScenario : SkipTechJobScenario
{
    private Mineable ore;
    public override string Id => "aasb.skiptech-mixed-mining";
    public override string Intent => "Discover and mine designated steel by taking stairs and then a same-floor skip into a sealed room.";
    protected override bool MixedTravel => true;
    protected override PathEndMode TargetEndMode => PathEndMode.Touch;
    protected override string WorkType => "Mining";
    protected override string WorkGiver => "Mine";
    protected override bool IsExpectedJob(Job job) => job.def == JobDefOf.Mine && job.targetA.Cell == Remote;
    protected override bool Completed => ore.Destroyed;

    protected override void CreateWork(Context c)
    {
        ore = (Mineable)GenSpawn.Spawn(ThingMaker.MakeThing(c.Def<ThingDef>("MineableSteel")), Remote, c.Map);
        ore.HitPoints = 20;
        c.Map.designationManager.AddDesignation(new Designation(Remote, DesignationDefOf.Mine));
    }
}
