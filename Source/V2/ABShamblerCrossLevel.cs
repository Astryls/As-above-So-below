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
    /// ⚠ WHEN NO LINK CAN BE WALKED OR BASHED TO, THE SHAMBLER IS GIVEN NO JOB rather than
    /// a Wait. Vanilla's Wait exists because on a flat map a not-found path is a transient
    /// (doors closing, a wall mid-build) and the target is reachable by CanReach's own
    /// account; here it is permanent, and waiting on it is the reported freeze. A null job
    /// lets the ShamblerSwarm/assault tree fall through to its wander node.
    ///
    /// ⚠ THE TARGET ITSELF IS KEPT (review 82). Clearing `mindState.enemyTarget` re-arms
    /// `Hediff_Shambler`'s alert, whose next target check (NeedReachable, true across the
    /// links) finds the same colonist, groans, force-ends the job and pulls every shambler
    /// within 10 cells onto it, every 15-30 s. Kept, the alert stays gated, the tree just
    /// wanders, and vanilla's own ShouldLoseTarget/UpdateEnemyTarget still retarget as usual.
    /// The verdict is cached per pawn and target for `DropCacheTicks` so a wandering
    /// shambler does not re-run the planner on every think.
    ///
    /// Animal shamblers land here routinely: a hostile animal is refused by
    /// `Building_ABStairs2.PawnCanOpen` and by ABStairsPermission's stripped hostile clause.
    /// ⚠ The planner does NOT ask that (it uses the pawn only for forbidden doors), so
    /// `walkable` is additionally gated on `CanPhysicallyPass` at both link ends.
    ///
    /// Same level but another island (two plateaus on a sky level) is the same freeze and
    /// is answered the same way: the early-out tests islands, not bands.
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

        /// <summary>How long a "no crossing" verdict stands for one pawn and target.</summary>
        private const int DropCacheTicks = 600;

        private static readonly System.Collections.Generic.Dictionary<int, DropVerdict> dropCache =
            new System.Collections.Generic.Dictionary<int, DropVerdict>();

        private struct DropVerdict
        {
            public int targetId;
            public int untilTick;
        }

        /// <summary>Verdicts are keyed by pawn id with an absolute tick: an earlier save of
        /// the same colony brings back the same ids at an earlier TicksGame.</summary>
        [ABGameReset]
        public static void ResetForNewGame()
        {
            dropCache.Clear();
        }

        public static void ResetCounters()
        {
            sentAtTarget = 0;
            sentAtBlocker = 0;
            targetsDropped = 0;
            dropCacheHits = 0;
        }

        public static int dropCacheHits;

        public static string CounterReport()
        {
            return "shamblers across levels: sentAtTarget=" + sentAtTarget
                + " sentAtBlocker=" + sentAtBlocker
                + " noCrossing=" + targetsDropped + " (cached " + dropCacheHits + ")"
                + (broken ? " [BROKEN, standing down]" : string.Empty);
        }

        private static bool IsLinkEnd(Thing t)
        {
            return t is Building_ABStairs2 || t is Building_ABAnchor;
        }

        private static bool LetsThrough(Building_Door near, Building_Door far, Pawn pawn)
        {
            return near != null && near.CanPhysicallyPass(pawn)
                && (far == null || far.CanPhysicallyPass(pawn));
        }

        private static bool Drop(Pawn pawn, Thing target, int now, out bool drop)
        {
            drop = true;
            targetsDropped++;
            dropCache[pawn.thingIDNumber] = new DropVerdict
            {
                targetId = target.thingIDNumber,
                untilTick = now + DropCacheTicks
            };
            if (dropCache.Count > 256)
            {
                // Dead shamblers never come back to claim their entry. A clear is cheaper
                // than an expiry sweep and costs at most one re-plan per live shambler.
                dropCache.Clear();
            }
            if (ABLog.DevEnabled)
            {
                ABLog.Dev("shambler " + pawn.LabelShort + " at " + pawn.Position
                    + " has no crossing to " + target.LabelShort + " at " + target.Position
                    + "; wandering instead of waiting (target kept)");
            }
            return true;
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
            if (map == null || enemyTarget.Map != map || !ABBands.Banded(map))
            {
                return false;
            }
            if (ABBands.SameBand(map, pawn.Position, enemyTarget.Position)
                && !ABBandComponents.KnownDifferentComponents(map, pawn.Position,
                    enemyTarget.Position, pawn))
            {
                return false;
            }
            int now = Find.TickManager.TicksGame;
            if (dropCache.TryGetValue(pawn.thingIDNumber, out DropVerdict v)
                && v.targetId == enemyTarget.thingIDNumber && now < v.untilTick)
            {
                dropCacheHits++;
                drop = true;
                return true;
            }

            // Pawn-aware first: if the shambler can walk to a link, the pather will segment
            // the trip itself and the melee job is the whole answer.
            bool walkable = ABWormhole.TryGetTransit(map, pawn.Position, enemyTarget.Position,
                pawn, out Building_Door near, out Building_Door far, enemyTarget);
            // The planner uses the pawn only for forbidden doors; whether the link lets a
            // HOSTILE through is ABStairsPermission's answer (humanlike yes, animal no).
            if (walkable && !LetsThrough(near, far, pawn))
            {
                // The link itself refuses this pawn (a hostile animal shambler). No wall on
                // this level is worth bashing for a crossing it can never make.
                return Drop(pawn, enemyTarget, now, out drop);
            }
            if (!walkable)
            {
                // Otherwise ask which link a pawn that could open doors would use, and see
                // whether the shambler can bash its way to it, as it would on a flat map.
                ABWormhole.TryGetTransit(map, pawn.Position, enemyTarget.Position, null,
                    out near, out far, enemyTarget);
                if (near != null && !LetsThrough(near, far, pawn))
                {
                    // Same rule as the walkable branch: no wall is worth bashing toward a
                    // link that will refuse this pawn once it gets there.
                    return Drop(pawn, enemyTarget, now, out drop);
                }
            }
            if (near == null || !near.Spawned
                || !ABBands.SameBand(map, pawn.Position, near.Position))
            {
                return Drop(pawn, enemyTarget, now, out drop);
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
                    return Drop(pawn, enemyTarget, now, out drop);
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
                // Nothing to bash on the way to the link, yet the planner found no walk to
                // it: the islands disagree with the path grid. Not a trip to promise.
                return Drop(pawn, enemyTarget, now, out drop);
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
