using System;
using System.Collections.Generic;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using RimWorld.Utility;
using Rwtf;
using UnityEngine;
using Verse;

// Jump packs, Skip and AI jumps between floors (issue #263): the line has to pass through an
// opening, as it does for shots. Build with Tests/CrossLevelFireShow.cs, Tests/CrossLevelFire.cs
// and Tests/CrossLevelFire3.cs (the three-level fixture). Needs Royalty; the Devourer check needs Anomaly. Run with --rendered to
// photograph the targeting rings.
//
// Layout (Slot 64, x 40..90, z is floor-local): on both upper floors, roof at z 30..44 and open
// air at z 2..29. Open ground below. "Edge" is the roof's last row, z 30.
public sealed class CrossLevelJumpScenario : Rwtf.Scenario
{
    private const int Edge = 30, X = 60;
    private Pawn pawn;
    private Verb_Jump jump;
    private CompAbilityEffect_WithDest skip;
    private IEnumerator<bool> steps;
    private bool done;

    public override string Id => "aasb.cross-level-jump";
    public override string Intent => "Jumps and Skip between floors need a straight line through an opening";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "ludeon.rimworld.royalty" };
    public override string[] RequiredDefs => new[] { "Apparel_PackJump" };
    public override FixtureProvider Fixture => new ThreeLevelFixture();

    private static IntVec3 At(int x, int z, int floor) => new IntVec3(x, 0, z + ThreeLevel.Slot * floor);

    public override void Setup(Context c)
    {
        var map = c.Map;
        var air = c.Def<TerrainDef>("AB_OpenAir");
        var roof = c.Def<TerrainDef>("AB_RoofSurface");
        var sync = AccessTools.Field(typeof(ABSkySync), "Suspended");
        var suspended = sync.GetValue(null);
        sync.SetValue(null, true);
        try
        {
            for (int floor = 0; floor < 3; floor++)
                foreach (var flat in new CellRect(40, 2, 51, 43))
                {
                    var cell = At(flat.x, flat.z, floor);
                    foreach (var t in cell.GetThingList(map).ToArray())
                        if (t.def.destroyable) t.Destroy(); else t.DeSpawn();
                    map.roofGrid.SetRoof(cell, null);
                    map.terrainGrid.SetTerrain(cell, floor == 0 ? c.Def<TerrainDef>("Concrete") : flat.z >= Edge ? roof : air);
                    map.fogGrid.Unfog(cell);
                }
        }
        finally
        {
            sync.SetValue(null, suspended);
        }
        map.roofCollapseBuffer.Clear();
        map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();

        pawn = CrossLevelFireShow.SpawnClean(c, "jumper", At(X, Edge, 1));
        pawn.drafter.Drafted = true;
        var pack = (Apparel)ThingMaker.MakeThing(c.Def<ThingDef>("Apparel_PackJump"));
        pawn.apparel.Wear(pack);
        jump = pack.GetComp<CompApparelVerbOwner>().AllVerbs.OfType<Verb_Jump>().First();
        skip = AbilityUtility.MakeAbility(c.Def<AbilityDef>("Skip"), pawn).comps.OfType<CompAbilityEffect_WithDest>().First();
        c.RemoveRejectedPawnRelations();
        steps = Run(c).GetEnumerator();
    }

    private void Place(IntVec3 cell)
    {
        pawn.Position = cell;
        pawn.Notify_Teleported();
        skip.SetTarget(pawn);
    }

    /// <summary>Both abilities answer <paramref name="expected"/> from one cell to another.</summary>
    private void Both(Context c, string what, IntVec3 from, IntVec3 to, bool expected)
    {
        Place(from);
        bool j = jump.ValidateTarget(to, false), s = skip.CanHitTarget(to);
        c.Check(what + (expected ? " is allowed" : " is refused"), j == expected && s == expected, new { jump = j, skip = s });
    }

    public override bool AdvanceNative(Context c)
    {
        if (!done) done = !steps.MoveNext();
        return done;
    }

    private IEnumerable<bool> Run(Context c)
    {
        var map = c.Map;
        CrossLevelFireShow.CloseDialogs(always: true);
        CrossLevelFireShow.Daylight(true);

        // The issue: 6 cells behind the edge, the old rule reached the foot of the wall.
        Both(c, "6 behind the edge to 2 past it", At(X, Edge + 6, 1), At(X, Edge - 2, 0), false);
        Both(c, "6 behind the edge to 8 past it", At(X, Edge + 6, 1), At(X, Edge - 8, 0), true);
        Both(c, "up, 2 out from the wall to 6 behind the edge", At(X, Edge - 2, 0), At(X, Edge + 6, 1), false);
        Both(c, "up, 8 out from the wall to 6 behind the edge", At(X, Edge - 8, 0), At(X, Edge + 6, 1), true);

        // Range is the length of that line: 23 cells out and one floor down is 23.1.
        Place(At(X, Edge, 1));
        c.Check("jump range is the 3D distance", jump.CanHitTarget(At(X, Edge - 23, 0)) && !jump.CanHitTarget(At(X, Edge - 24, 0)), new { jump.EffectiveRange });
        c.Check("Skip range is the 3D distance", skip.CanHitTarget(At(X, Edge - 27, 0)) && !skip.CanHitTarget(At(X, Edge - 28, 0)), new { skip.Props.range });

        // Stepping off a lone tile, and back up onto it, works the same in every direction.
        var tile = At(50, 15, 1);
        map.terrainGrid.SetTerrain(tile, c.Def<TerrainDef>("AB_RoofSurface"));
        foreach (var d in GenAdj.AdjacentCells)
        {
            var below = At(50 + d.x, 15 + d.z, 0);
            Both(c, "off a lone tile toward " + d, tile, below, true);
            Both(c, "up onto the tile from " + d, below, tile, true);
            // The same step from the middle of the roof has floor on both sides of the border.
            Both(c, "through solid roof toward " + d, At(X, Edge + 6, 1), At(X + d.x, Edge + 6 + d.z, 0), false);
        }

        // A wall on the lower floor blocks the second half of the line.
        var wall = GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), At(X, Edge - 8, 0), map);
        Both(c, "past a wall on the lower floor", At(X, Edge, 1), At(X, Edge - 10, 0), false);
        wall.Destroy();
        Both(c, "the same line without the wall", At(X, Edge, 1), At(X, Edge - 10, 0), true);

        // Two floors: the line crosses the top floor at 4 out and the middle one at 12 out.
        Both(c, "two floors down", At(X, Edge, 2), At(X, Edge - 16, 0), true);
        Both(c, "two floors up", At(X, Edge - 16, 0), At(X, Edge, 2), true);
        map.terrainGrid.SetTerrain(At(X, Edge - 12, 1), c.Def<TerrainDef>("AB_RoofSurface"));
        Both(c, "two floors down through a solid middle floor", At(X, Edge, 2), At(X, Edge - 16, 0), false);
        map.terrainGrid.SetTerrain(At(X, Edge - 12, 1), c.Def<TerrainDef>("AB_OpenAir"));

        // A one-cell shaft through both floors: the line meets one edge of it on each floor.
        var shaft = At(X, Edge + 6, 0);
        for (int floor = 1; floor < 3; floor++)
            map.terrainGrid.SetTerrain(At(X, Edge + 6, floor), c.Def<TerrainDef>("AB_OpenAir"));
        foreach (var d in GenAdj.CardinalDirections)
        {
            Both(c, "down a one-cell shaft from " + d, shaft + d + At(0, 0, 2), shaft - d, true);
            Both(c, "past a one-cell shaft from " + d, shaft + d * 2 + At(0, 0, 2), shaft - d * 2, false);
        }
        for (int floor = 1; floor < 3; floor++)
            map.terrainGrid.SetTerrain(At(X, Edge + 6, floor), c.Def<TerrainDef>("AB_RoofSurface"));

        // The AI wants the foot of the wall. The roof hides every cell near it. The nearest one it
        // can jump to is 7 past the edge, where the line crosses the roof's border exactly.
        Place(At(X, Edge + 6, 1));
        var goal = At(X, Edge - 1, 0);
        map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
        var bands = ABBands.CompOf(map);
        bool found = ABBandLeapAI.TryFindLanding(pawn, bands, jump, goal, 0, out var landing);
        c.Check("the AI lands on the nearest cell it can really reach", found && landing == At(X, Edge - 7, 0),
            new { found, landing = landing.ToString() });

        foreach (var wait in Photograph(c, "jump", jump)) yield return wait;
        foreach (var wait in Photograph(c, "skip", skip)) yield return wait;

        // A real ordered jump still lands where it was aimed.
        var aim = At(X, Edge - 8, 0);
        Place(At(X, Edge + 6, 1));
        jump.OrderForceTarget(aim);
        for (int i = 0; i < 1500 && !(pawn.Spawned && pawn.Position == aim); i++) yield return false;
        c.Check("an ordered jump lands on its target", pawn.Spawned && pawn.Position == aim, new { pawn.Spawned, at = pawn.PositionHeld.ToString() });

        // The pawn stays on its floor until its line crosses the opening.
        Fly(c, "down one floor", At(X, Edge, 1), At(X, Edge - 10, 0), 1, 0);
        Fly(c, "up one floor", At(X, Edge - 10, 0), At(X, Edge, 1), 0, 1);
        Fly(c, "down two floors", At(X, Edge, 2), At(X, Edge - 16, 0), 2, 1, 0);
        Fly(c, "up two floors", At(X, Edge - 16, 0), At(X, Edge, 2), 0, 1, 2);
        Fly(c, "along one floor", At(X, Edge, 1), At(X, Edge + 10, 1), 1);

        // A Devourer faces the way it leapt. Its landing callback gets the takeoff cell.
        if (ModsConfig.AnomalyActive)
        {
            var devourer = GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDef.Named("Devourer"), Faction.OfEntities), At(X, Edge, 1), map) as Pawn;
            var prey = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            prey.relations.ClearAllRelations();
            GenSpawn.Spawn(prey, At(X + 8, Edge - 1, 0), map);
            var leap = devourer.abilities.GetAbility(AbilityDefOf.ConsumeLeap_Devourer);
            JumpUtility.DoJump(devourer, prey, null, leap.verb.verbProps, leap, prey, ThingDefOf.PawnFlyer_ConsumeLeap);
            var air = (PawnFlyer)devourer.ParentHolder;
            Flown(air) = FlightTime(air);
            AccessTools.Method(typeof(PawnFlyer), "TickInterval").Invoke(air, new object[] { 1 });
            c.Check("a Devourer that leapt east and down has swallowed its prey and faces east", devourer.Spawned && !prey.Spawned && devourer.Rotation == Rot4.East,
                new { devourer.Spawned, prey = prey.Spawned, facing = devourer.Rotation.ToString() });
            devourer.GetComp<CompDevourer>().GetDirectlyHeldThings().ClearAndDestroyContents();
            devourer.Destroy();
        }

        // Left in the air for the framework's save and reload. The flight is slowed so that it
        // has not crossed yet when the save happens.
        var saved = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
        saved.relations.ClearAllRelations();
        GenSpawn.Spawn(saved, At(X + 5, Edge, 2), map);
        var flyer = Jump(saved, At(X + 5, Edge - 16, 0));
        FlightTime(flyer) = 60000;
        c.Check("the saved jump starts on its own floor", flyer.DrawPos.z > 0f && Floor(flyer) == 2);
        CrossLevelFireShow.Daylight(false);
    }

    private static readonly AccessTools.FieldRef<PawnFlyer, int> FlightTime = AccessTools.FieldRefAccess<PawnFlyer, int>("ticksFlightTime");
    private static readonly AccessTools.FieldRef<PawnFlyer, int> Flown = AccessTools.FieldRefAccess<PawnFlyer, int>("ticksFlying");
    private static readonly AccessTools.FieldRef<PawnFlyer, Vector3> Start = AccessTools.FieldRefAccess<PawnFlyer, Vector3>("startVec");

    private static int Floor(Thing t) => t.Position.z / ThreeLevel.Slot;

    private PawnFlyer Jump(Pawn who, IntVec3 to)
    {
        JumpUtility.DoJump(who, to, null, jump.verbProps);
        return (PawnFlyer)who.ParentHolder;
    }

    /// <summary>One whole jump, a tick at a time: the floors it visits in order, where it changes
    /// floor, that it never skips sideways, how long it takes and where it lands.</summary>
    private void Fly(Context c, string what, IntVec3 from, IntVec3 to, params int[] floors)
    {
        Place(from);
        pawn.Drawer.tweener.ResetTweenedPosToRoot();
        var flyer = Jump(pawn, to);
        var visited = new List<int>();
        var changes = new List<float>();
        float step = 0f, lastX = 0f, lastZ = 0f;
        int total = FlightTime(flyer);
        IntVec3 start = Start(flyer).ToIntVec3();
        for (int i = 0; flyer.Spawned && i < 1000; i++)
        {
            _ = flyer.DrawPos;
            float x = flyer.Position.x, z = flyer.Position.z % ThreeLevel.Slot;
            if (i > 0) step = Mathf.Max(step, Mathf.Abs(x - lastX), Mathf.Abs(z - lastZ));
            lastX = x; lastZ = z;
            if (visited.Count == 0 || visited[visited.Count - 1] != Floor(flyer))
            {
                if (visited.Count > 0) changes.Add(flyer.def.pawnFlyer.Worker.AdjustedProgress((float)Flown(flyer) / total));
                visited.Add(Floor(flyer));
            }
            AccessTools.Method(typeof(PawnFlyer), "TickInterval").Invoke(flyer, new object[] { 1 });
        }
        int levels = floors.Length - 1;
        float across = new Vector2(to.x - from.x, to.z % ThreeLevel.Slot - from.z % ThreeLevel.Slot).magnitude;
        int expected = Mathf.Max(Mathf.Sqrt(across * across + 4f * levels * levels) / flyer.def.pawnFlyer.flightSpeed, flyer.def.pawnFlyer.flightDurationMin).SecondsToTicks();
        var detail = new { visited = string.Join(",", visited), changes = string.Join(",", changes), step, total, expected, start = start.ToString(), at = pawn.PositionHeld.ToString() };
        c.Check(what + ": visits each floor in order", visited.SequenceEqual(floors), detail);
        c.Check(what + ": changes floor where the line crosses", changes.Count == levels
            && changes.Select((at, k) => at - (2 * k + 1) / (2f * levels)).All(late => late >= 0f && late < 0.05f), detail);
        c.Check(what + ": moves smoothly across the map", step <= 1f, detail);
        c.Check(what + ": takes the time its real distance needs", total == expected, detail);
        c.Check(what + ": remembers where it took off and lands on its target", start == from && pawn.Spawned && pawn.Position == to, detail);
    }

    public override void AfterReload(Context c)
    {
        var flyer = c.Map.listerThings.AllThings.OfType<PawnFlyer>().SingleOrDefault();
        c.Check("the jump is still in the air after a reload", flyer != null);
        if (flyer == null) return;
        var who = flyer.FlyingPawn;
        var visited = new List<int>();
        foreach (float t in new[] { 0.05f, 0.5f, 0.95f })
        {
            Flown(flyer) = (int)(FlightTime(flyer) * t);
            _ = flyer.DrawPos;
            visited.Add(Floor(flyer));
        }
        Flown(flyer) = FlightTime(flyer);
        AccessTools.Method(typeof(PawnFlyer), "TickInterval").Invoke(flyer, new object[] { 1 });
        c.Check("after a reload it still visits each floor and lands", visited.SequenceEqual(new[] { 2, 1, 0 })
            && who.Spawned && who.Position == At(X + 5, Edge - 16, 0), new { visited = string.Join(",", visited), at = who.PositionHeld.ToString() });
    }

    private IEnumerable<bool> Photograph(Context c, string name, ITargetingSource source)
    {
        if (!CrossLevelFireShow.Enabled) yield break;
        CrossLevelFireShow.ViewLevel(c.Map, 1);
        Find.Selector.ClearSelection();
        Find.Selector.Select(pawn, playSound: false, forceDesignatorDeselect: false);
        Find.Targeter.BeginTargeting(source);
        var hideUi = ((UIRoot_Play)Find.UIRoot).screenshotMode;
        hideUi.Active = true;
        for (int i = 0; i < 90; i++)
        {
            Find.CameraDriver.SetRootPosAndSize(At(X, Edge - 6, 1).ToVector3Shifted(), 24f);
            yield return false;
        }
        c.Check(name + " targeting is open", Find.Targeter.IsTargeting);
        CrossLevelFireShow.Capture(c, name, "pawn", pawn.DrawPos, "2 past the edge", At(X, Edge - 2, 1).ToVector3Shifted(),
            "8 past the edge", At(X, Edge - 8, 1).ToVector3Shifted(), "edge", At(X, Edge, 1).ToVector3Shifted() - new Vector3(0f, 0f, 0.5f));
        for (int i = 0; i < 10; i++) yield return false;
        hideUi.Active = false;
        Find.Targeter.StopTargeting();
    }

    public override void Assert(Context c) => c.Check("every step ran", done);
}
