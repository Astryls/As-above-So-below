using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// SHAMBLERS WITH A TARGET ON ANOTHER LEVEL STOOD STILL FOREVER (card #1047, stuck probe
    /// "Shambler Stavros": job=Wait, moving=False, a clean path on its own level).
    ///
    /// The chain, all vanilla, every link of it reasonable on a flat map:
    ///   1. `MutantUtility.FindShamblerTarget` (radius 20, NeedLOSToPawns | NeedReachable)
    ///      runs through our acquisition, which measures band-local and sees through a real
    ///      opening, so a shambler under a stairwell or beside a roof edge picks a colonist
    ///      on the next level. That part is correct: it can see them and it can reach them.
    ///   2. `JobGiver_ShamblerFight.MeleeAttackJob` (hostile shamblers only) asks
    ///      `FindPathNow(pawn.Position, enemyTarget.Position, PassAllDestroyablePlayerOwnedThings)`
    ///      to find the first wall or door to bash on the way. Across bands that is
    ///      `Patch_PathFinder_ABRejectCrossBandSync`'s not-found singleton, by design (the
    ///      pathfinder cannot cross a band; the transit system does), and vanilla answers a
    ///      not-found path with `JobDefOf.Wait` for 240-540 ticks.
    ///   3. `ShouldLoseTarget` drops the target only when `CanReach` fails, and CanReach
    ///      is TRUE across our synthetic region links; `UpdateEnemyTarget` switches only to
    ///      a target at under half the distance. So the Wait is re-issued every few hundred
    ///      ticks for as long as the colonist lives.
    ///
    /// ⚠ THE FIX ASKS VANILLA'S QUESTION ABOUT THE PART OF THE TRIP THAT IS ON THIS LEVEL.
    /// The trip to a target on another level is: walk to the link the planner picks, cross,
    /// walk on. Only the first leg is ours to bash through; the far side is asked again
    /// after the crossing, by the same giver, when the target IS on the shambler's level.
    /// So: plan the link (pawn-aware first, so a shambler that can already walk to the
    /// stairs is sent at its target and the pather segments the trip exactly as it does
    /// for everyone else), path to the link with the shambler's own traverse mode and cost
    /// tuning, and melee the first blocking building on that leg if there is one. A link
    /// end is never a blocker: a hostile shambler cannot "open" a player stairwell but
    /// passes it through vanilla's open-door-hostile clause (the links are pinned open),
    /// and without this exclusion the horde would attack the stairs it is about to use.
    ///
    /// ⚠ WHEN NO LINK CAN BE WALKED OR BASHED TO, THE TARGET IS DROPPED rather than waited
    /// on. Vanilla's Wait exists because on a flat map a not-found path is a transient
    /// (doors closing, a wall mid-build) and the target is reachable by CanReach's own
    /// account; here it is permanent, and waiting on it is the reported freeze. Dropping it
    /// lets the ShamblerSwarm/assault tree fall through to its wander node, and the next
    /// target check (Hediff_Shambler, every few seconds) picks again. Animal shamblers land
    /// here routinely: a hostile animal is refused by `Building_ABStairs2.PawnCanOpen` and
    /// by ABStairsPermission's stripped hostile clause, so it has no crossing at all.
    ///
    /// Player-faction shamblers are untouched (vanilla skips the path test for them too).
    /// Any throw sets `broken` and the patch stands down for the session.
    /// </summary>
    public static class ABShamblerCrossLevel
    {
        public static bool broken;

        // Observe-only counters for `AB2: combat report` and the stuck probe.
        public static int sentAtTarget;
        public static int sentAtBlocker;
        public static int targetsDropped;

        /// <summary>`JobGiver_ShamblerFight.tuning`, private static. Null means we path with
        /// default costs, which only changes which wall a shambler prefers to bash.</summary>
        private static readonly FieldInfo TuningField =
            AccessTools.Field(typeof(JobGiver_ShamblerFight), "tuning");

        /// <summary>The expiry vanilla gives a shambler's melee job
        /// (`CheckForBetterTargetInterval`, 240-540), so it re-thinks at the same cadence.</summary>
        private static readonly IntRange MeleeExpiry = new IntRange(240, 540);

        public static string CounterReport()
        {
            return "shamblers across levels: sentAtTarget=" + sentAtTarget
                + " sentAtBlocker=" + sentAtBlocker
                + " targetsDropped=" + targetsDropped
                + (broken ? " [BROKEN, standing down]" : string.Empty);
        }

        private static bool IsLinkEnd(Thing t)
        {
            return t is Building_ABStairs2 || t is Building_ABAnchor;
        }

        private static Job MeleeJob(Thing target)
        {
            // JobGiver_AIFightEnemy.MeleeAttackJob, verbatim, with the shambler's expiry.
            Job job = JobMaker.MakeJob(JobDefOf.AttackMelee, target);
            job.expiryInterval = MeleeExpiry.RandomInRange;
            job.checkOverrideOnExpire = true;
            job.expireRequiresEnemiesNearby = true;
            return job;
        }

        /// <summary>
        /// False when vanilla should run (not ours). True with the answer: a job, or
        /// <paramref name="drop"/> set and no job.
        /// </summary>
        public static bool TryAnswer(Pawn pawn, Thing enemyTarget, out Job job, out bool drop)
        {
            job = null;
            drop = false;
            if (broken || pawn == null || enemyTarget == null || !pawn.Spawned
                || !enemyTarget.Spawned || pawn.Faction == Faction.OfPlayer)
            {
                return false;
            }
            Map map = pawn.Map;
            if (map == null || enemyTarget.Map != map || !ABBands.Banded(map)
                || ABBands.SameBand(map, pawn.Position, enemyTarget.Position))
            {
                return false;
            }

            // Pawn-aware first: if the shambler can walk to a link, the pather will segment
            // the trip itself and the melee job is the whole answer.
            bool walkable = ABWormhole.TryGetTransit(map, pawn.Position, enemyTarget.Position,
                pawn, out Building_Door near, out Building_Door _, enemyTarget);
            if (!walkable)
            {
                // Otherwise ask which link a pawn that could open doors would use, and see
                // whether the shambler can bash its way to it, as it would on a flat map.
                ABWormhole.TryGetTransit(map, pawn.Position, enemyTarget.Position, null,
                    out near, out Building_Door _, enemyTarget);
            }
            if (near == null || !near.Spawned
                || !ABBands.SameBand(map, pawn.Position, near.Position))
            {
                drop = true;
                return true;
            }

            PathFinderCostTuning? tuning = null;
            if (TuningField != null)
            {
                if (TuningField.GetValue(null) is PathFinderCostTuning t)
                {
                    tuning = t;
                }
            }
            using (PawnPath path = map.pathFinder.FindPathNow(pawn.Position, near,
                       TraverseParms.For(TraverseMode.PassAllDestroyablePlayerOwnedThings),
                       tuning, PathEndMode.Touch))
            {
                if (!path.Found)
                {
                    drop = true;
                    return true;
                }
                Thing blocker = path.FirstBlockingBuilding(out IntVec3 _, pawn);
                if (blocker != null && !IsLinkEnd(blocker))
                {
                    job = MeleeJob(blocker);
                    sentAtBlocker++;
                    return true;
                }
            }
            if (!walkable)
            {
                // Nothing to bash on this level, and still no crossing this pawn may use:
                // the link itself refuses it (a hostile animal shambler).
                drop = true;
                return true;
            }
            job = MeleeJob(enemyTarget);
            sentAtTarget++;
            return true;
        }
    }

    [HarmonyPatch(typeof(JobGiver_ShamblerFight), "MeleeAttackJob")]
    public static class Patch_ShamblerFight_ABCrossLevelMelee
    {
        private static bool Prefix(Pawn pawn, Thing enemyTarget, ref Job __result)
        {
            try
            {
                if (!ABShamblerCrossLevel.TryAnswer(pawn, enemyTarget, out Job job,
                        out bool drop))
                {
                    return true;
                }
                if (drop)
                {
                    ABShamblerCrossLevel.targetsDropped++;
                    if (pawn.mindState.enemyTarget == enemyTarget)
                    {
                        pawn.mindState.enemyTarget = null;
                    }
                    if (ABLog.DevEnabled)
                    {
                        ABLog.Dev("shambler " + pawn.LabelShort + " at " + pawn.Position
                            + " dropped cross-level target " + enemyTarget.LabelShort + " at "
                            + enemyTarget.Position + ": no link it can walk or bash to");
                    }
                }
                __result = job;
                return false;
            }
            catch (Exception e)
            {
                ABShamblerCrossLevel.broken = true;
                Log.Warning(ABLog.Tag + " shambler cross-level melee disabled for this session: "
                    + e);
                return true;
            }
        }
    }
}
