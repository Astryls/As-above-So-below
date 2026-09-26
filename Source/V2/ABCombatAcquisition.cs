using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace AsAboveSoBelow
{
    /// <summary>
    /// V2 cross-band target ACQUISITION - what pawns and turrets decide to shoot at.
    ///
    /// ABShaft makes a cross-band shot legal, and ABCombatV2 makes the verb agree. But
    /// nothing ever DECIDED to fire: vanilla's target search pre-filters candidates by cell
    /// distance, and a pawn one band up is a whole Slot away, so every cross-band hostile was
    /// discarded long before a verb was consulted.
    ///
    /// ⚠⚠ IT HOOKS <c>BestAttackTarget</c>, NOT <c>BestShootTargetFromCurrentPosition</c>,
    /// AND THAT ONE-WORD DIFFERENCE WAS AN ENTIRE CLASS OF BUG.
    ///
    /// Reported as: "neutrals / allies aren't attacking hostile factions when they aren't
    /// colonists; they walk up the stairs and then engage, but not across levels." The cause
    /// is that the two methods serve DISJOINT populations, and the first version of this file
    /// patched the smaller one:
    ///
    ///   BestShootTargetFromCurrentPosition - turrets (Building_TurretGun, CompTurretGun),
    ///     CompFleshmassSpitter, and JobDriver_Wait. That last one is why it LOOKED like it
    ///     worked: a drafted colonist standing still auto-attacks through JobDriver_Wait.
    ///   BestAttackTarget - JobGiver_AIFightEnemy (every raider, ally and hostile visitor),
    ///     JobGiver_ConfigurableHostilityResponse (UNDRAFTED colonists reacting to a threat),
    ///     Berserk, Manhunter, mutants, metalhorrors, sightstealers, holding-platform escapes.
    ///
    /// So cross-level combat worked for exactly two cases - a turret, and a drafted colonist
    /// told to hold position - and silently did nothing for every AI-driven combatant in the
    /// game. The user's report names allies and neutrals because those are always AI-driven;
    /// it was never faction-specific. **A BUG REPORT THAT NAMES ONE PAWN TYPE IS NOT
    /// NECESSARILY TYPE-SPECIFIC** (§14), for the second time in this project.
    ///
    /// ⚠ AND ONE PATCH HERE COVERS BOTH, because BestShootTargetFromCurrentPosition is a
    /// four-line wrapper that clamps min/max range and calls BestAttackTarget. Hooking the
    /// inner method means we see the ALREADY-CLAMPED limits plus locus, travel radius and
    /// canTakeTargetsCloserThanEffectiveMinRange, all of which the outer signature hides.
    /// Patching both would double every scan.
    ///
    /// It is also the real answer to the shipped note that "turrets do not target across
    /// levels": they always went through this path; what they lacked was the validation below,
    /// because a turret passes scan FLAGS and a range pair that the first version ignored.
    ///
    /// ⚠ IT RUNS ONLY WHEN VANILLA FOUND NOTHING, and that is a balance decision, not an
    /// optimisation. A cross-band target must never outrank something the shooter can already
    /// engage on its own level, or colonists start ignoring the raider next to them to snipe
    /// through a hole in the floor.
    ///
    /// ⚠⚠ AND THE VALIDATION HERE MUST MIRROR VANILLA'S innerValidator, NOT APPROXIMATE IT.
    /// BestAttackTarget builds a closure with ten checks in it; skipping them does not make
    /// the mod permissive, it makes it WRONG in specific, hard-to-attribute ways - a mortar
    /// that lobs shells at a target under thick roof, a turret that wakes on a dormant
    /// mechanoid cluster, a pawn under a Lord that attacks something its lord forbade. Each
    /// check below names the vanilla one it stands in for. The line-of-sight flags are the
    /// only ones deliberately dropped: our shaft solve IS the line-of-sight test, and a
    /// vanilla CanSee across a Slot of gutter can only ever answer false.
    ///
    /// ⚠ CARD #334 FOUND THAT IT DID NOT MIRROR IT: fog, active threat, EMP-versus-flesh,
    /// lit explosive wicks, non-combatants, smoke and NeedReachable were all missing, and
    /// ThreatDisabled was applied unconditionally where vanilla applies it only under the
    /// threat/auto-target flags. The cover pass (card #849) added all of them, in vanilla's
    /// order, and replaced "nearest solved target" with vanilla's own weighted-random choice
    /// over GetShootingTargetScore - distance, who is aiming at me, my last target, COVER,
    /// non-combatants and downed pawns - so a raider below picks the colonist on the roof who
    /// is standing in the open over the one behind the parapet, exactly as it would on one
    /// floor.
    /// </summary>
    public static class ABCombatAcquisition
    {
        // Observe-only counters for `AB2: combat report`.
        public static int scans;

        public static int found;

        public static int rejectedByFlags;

        public static int blindedBySmoke;

        public static int outOfReach;

        public static int smokeOnLine;

        public static void ResetCounters()
        {
            scans = 0;
            found = 0;
            rejectedByFlags = 0;
            blindedBySmoke = 0;
            outOfReach = 0;
            smokeOnLine = 0;
        }

        public static string CounterReport()
        {
            return "acquisition: scans=" + scans + " found=" + found
                + " outOfReach=" + outOfReach + " rejectedByFlags=" + rejectedByFlags
                + " blindedBySmoke=" + blindedBySmoke + " smokeOnLine=" + smokeOnLine;
        }

        /// <summary>Vanilla's friendly-fire blast-radius term. It looks only at the target's
        /// surroundings on the target's own level, so it is band-correct as written and is
        /// called rather than copied. Null if a future build renames it; the term is then 0.</summary>
        private static readonly Func<IAttackTarget, IAttackTargetSearcher, Verb, float>
            BlastRadiusOffset = MakeBlastRadiusOffset();

        private static Func<IAttackTarget, IAttackTargetSearcher, Verb, float>
            MakeBlastRadiusOffset()
        {
            try
            {
                MethodInfo m = AccessTools.Method(typeof(AttackTargetFinder),
                    "FriendlyFireBlastRadiusTargetScoreOffset",
                    new[] { typeof(IAttackTarget), typeof(IAttackTargetSearcher), typeof(Verb) });
                return m == null ? null
                    : AccessTools.MethodDelegate<Func<IAttackTarget, IAttackTargetSearcher,
                        Verb, float>>(m);
            }
            catch
            {
                return null;
            }
        }

        private struct Candidate
        {
            public IAttackTarget target;

            public float score;
        }

        [ThreadStatic]
        private static List<Candidate> tmpCandidates;

        [ThreadStatic]
        private static List<IAttackTarget> tmpPotential;

        public static IAttackTarget FindCrossBandTarget(IAttackTargetSearcher searcher,
            TargetScanFlags flags, Predicate<Thing> validator, float minDistance,
            float maxDistance, IntVec3 locus, float maxTravelRadiusFromLocus,
            bool canTakeTargetsCloserThanEffectiveMinRange, bool onlyRanged, bool canBashDoors,
            bool canBashFences)
        {
            Thing searcherThing = searcher?.Thing;
            if (searcherThing == null || !searcherThing.Spawned || !ABCombatV2.Enabled)
            {
                return null;
            }
            Map map = searcherThing.Map;
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return null;
            }
            // Vanilla's onlyRanged forces its ranged branch for a searcher whose verb would
            // otherwise send it to the melee search. Across levels there is no melee branch
            // at all (OwnsPair refuses melee verbs), so the verb test below is the whole of
            // that decision and onlyRanged has nothing left to change.
            Verb verb = searcher.CurrentEffectiveVerb;
            if (verb == null || verb.verbProps == null || verb.verbProps.IsMeleeAttack)
            {
                return null;
            }
            // Vanilla takes the ranged branch only for a ranged searcher not in an aggro
            // mental state; a berserker goes to the melee search, which never shoots.
            Pawn searcherPawn = searcher as Pawn;
            if (searcherPawn != null && searcherPawn.InAggroMentalState)
            {
                return null;
            }
            IntVec3 root = searcherThing.Position;
            int rootBand = bands.BandOf(root);
            // Vanilla's LOSBlockableByGas, searcher half: standing in blind smoke with a scan
            // that needs line of sight sees nothing on any level. Decided before the loop so
            // it neither walks the candidates nor reads as N flag rejections.
            if ((flags & TargetScanFlags.LOSBlockableByGas) != TargetScanFlags.None
                && (flags & TargetScanFlags.NeedLOSToAll) != TargetScanFlags.None
                && !IgnoresAccuracyMaluses(verb)
                && root.AnyGas(map, GasType.BlindSmoke))
            {
                blindedBySmoke++;
                return null;
            }
            // ⚠ COPIED, AS VANILLA COPIES IT. GetPotentialTargetsFor clears and refills ONE
            // shared list per call; the loop below calls out to validators, reachability, the
            // solver and CoverUtility, and any of those that queried the cache again would
            // rewrite the list under the loop - skipped or doubled candidates, no exception.
            // This guards the CACHE refill only. Re-entry into this method from inside the
            // loop (a validator that itself calls BestAttackTarget) would still clear the
            // two thread-static lists under it - vanilla's static tmpTargets has the same
            // exposure, so that is parity rather than a regression.
            List<IAttackTarget> shared = map.attackTargetsCache.GetPotentialTargetsFor(searcher);
            if (shared == null || shared.Count == 0)
            {
                return null;
            }
            if (tmpPotential == null)
            {
                tmpPotential = new List<IAttackTarget>();
            }
            List<IAttackTarget> candidates = tmpPotential;
            candidates.Clear();
            candidates.AddRange(shared);

            scans++;
            // ⚠ THESE ARRIVE ALREADY CLAMPED now that the hook is on BestAttackTarget: its
            // caller folded verbProps.minRange and EffectiveRange in. Re-applying the clamp
            // is harmless (max/min are idempotent) and keeps the method honest for the direct
            // callers - JobGiver_AIFightEnemy passes 0f and a raw acquire radius.
            float minRange = Mathf.Max(minDistance, verb.verbProps.minRange);
            float maxRange = Mathf.Min(maxDistance, verb.EffectiveRange);
            Lord lord = searcherPawn?.GetLord();
            bool onlyTargetMachines = verb.IsEMP();

            if (tmpCandidates == null)
            {
                tmpCandidates = new List<Candidate>();
            }
            List<Candidate> shootable = tmpCandidates;
            shootable.Clear();
            float bestScore = float.MinValue;
            for (int i = 0; i < candidates.Count; i++)
            {
                IAttackTarget target = candidates[i];
                Thing t = target?.Thing;
                if (t == null || !t.Spawned || t.Map != map || t == searcherThing
                    || target == searcher)
                {
                    continue;
                }
                // Same band is vanilla's business; it already had its chance and lost.
                if (bands.BandOf(t.Position) == rootBand)
                {
                    continue;
                }
                if (!searcherThing.HostileTo(t))
                {
                    continue;
                }
                // Every cheap geometric rejection comes BEFORE PassesFlags, whose last step is
                // NeedReachable's CanReach (a region flood when it fails), as in vanilla: it
                // tests InHorDistOf(maxDist) outside innerValidator and the locus radius at
                // its top. Hostility first only so the counter below measures enemies.
                //
                // Range: the band-local horizontal distance is a lower bound on the solved one
                // (the solver adds the level charge), padded by the footprint because the
                // solver measures to the NEAREST cell of the target's rect. Review 66.
                float reach = maxRange + Mathf.Max(t.def.size.x, t.def.size.z);
                if ((bands.Translate(t.Position, rootBand) - root).LengthHorizontalSquared
                    > reach * reach)
                {
                    outOfReach++;
                    continue;
                }
                // Siege and defend-point lords cap how far a member may stray from its flag.
                // Measured band-locally, like every other distance here: the raw version would
                // put every cross-band target a Slot outside the radius and quietly restore
                // the bug this file exists to fix.
                if (maxTravelRadiusFromLocus < 9999f)
                {
                    float allowed = maxTravelRadiusFromLocus + verb.EffectiveRange;
                    IntVec3 targetHere = bands.Translate(t.Position, bands.BandOf(locus));
                    if ((targetHere - locus).LengthHorizontalSquared > allowed * allowed)
                    {
                        rejectedByFlags++;
                        continue;
                    }
                }
                if (validator != null && !validator(t))
                {
                    continue;
                }
                if (!PassesFlags(searcher, searcherThing, lord, searcherPawn, t,
                        target, flags, onlyTargetMachines, verb, canBashDoors, canBashFences))
                {
                    rejectedByFlags++;
                    continue;
                }
                // The verb's own minimum range, per target, exactly as vanilla's
                // canTakeTargetsCloserThanEffectiveMinRange:false branch does it - except
                // measured on the SOLVED distance rather than the raw one, which is the whole
                // point. BestShootTargetFromCurrentPosition always passes false.
                float perTargetMin = canTakeTargetsCloserThanEffectiveMinRange
                    ? minRange
                    : Mathf.Max(minRange, verb.verbProps.EffectiveMinRange(t, searcherThing));
                // The same enumeration the shot itself will use - lean-out cells included -
                // so "I can shoot that" here and "the shot happens" at cast time agree.
                if (!ABCombatV2.TrySolveWithin(verb, root, t, maxRange, perTargetMin,
                        out ABShotSolution sol, out IntVec3 lineSource, out IntVec3 lineDest))
                {
                    continue;
                }
                // Vanilla's CanSee(thing, losValidator): under LOSBlockableByGas, blind smoke
                // on ANY cell of the line hides a pawn target (NeedLOSToPawns) or a non-pawn
                // (NeedLOSToNonPawns). PassesFlags only tests the two end cells; this walks
                // the line the shot would actually take, through its opening, with the same
                // walk the hit roll uses. Review 66.
                if ((flags & TargetScanFlags.LOSBlockableByGas) != TargetScanFlags.None
                    && ((t is Pawn && (flags & TargetScanFlags.NeedLOSToPawns)
                            != TargetScanFlags.None)
                        || (!(t is Pawn) && (flags & TargetScanFlags.NeedLOSToNonPawns)
                            != TargetScanFlags.None))
                    && !IgnoresAccuracyMaluses(verb)
                    && Patch_ShotReport_ABBandLocalDistance.SolvedLineHasSmoke(map, bands, sol, lineSource,
                        lineDest))
                {
                    smokeOnLine++;
                    continue;
                }
                float score = ShootingScore(target, t, searcher, searcherThing, verb, bands,
                    root);
                shootable.Add(new Candidate { target = target, score = score });
                if (score > bestScore)
                {
                    bestScore = score;
                }
            }
            IAttackTarget best = PickByScore(shootable, bestScore);
            shootable.Clear();
            candidates.Clear();
            if (best != null)
            {
                found++;
                ABV2Debug.Combat("acquired cross-band " + best.Thing.LabelShortCap + " at "
                    + best.Thing.Position + " for " + searcherThing.LabelShortCap
                    + " (best score " + bestScore.ToString("0.0") + ")");
            }
            return best;
        }

        /// <summary>
        /// Vanilla's GetAvailableShootingTargetsByScore + GetRandomShootingTargetByScore:
        /// below a best score of 1 take the best outright; otherwise every target within 30
        /// of the best, weighted by where it sits in that window.
        /// </summary>
        private static IAttackTarget PickByScore(List<Candidate> shootable, float bestScore)
        {
            if (shootable.Count == 0)
            {
                return null;
            }
            if (bestScore < 1f)
            {
                for (int i = 0; i < shootable.Count; i++)
                {
                    if (shootable[i].score == bestScore)
                    {
                        return shootable[i].target;
                    }
                }
                return shootable[0].target;
            }
            float floor = bestScore - 30f;
            float total = 0f;
            for (int i = 0; i < shootable.Count; i++)
            {
                if (shootable[i].score >= floor)
                {
                    total += Mathf.InverseLerp(floor, bestScore, shootable[i].score);
                }
            }
            if (total <= 0f)
            {
                return shootable[0].target;
            }
            float roll = Rand.Value * total;
            IAttackTarget last = null;
            for (int i = 0; i < shootable.Count; i++)
            {
                if (shootable[i].score < floor)
                {
                    continue;
                }
                float w = Mathf.InverseLerp(floor, bestScore, shootable[i].score);
                last = shootable[i].target;
                if (w > 0f && roll < w)
                {
                    return last;
                }
                roll -= w;
            }
            return last;
        }

        /// <summary>
        /// Vanilla's GetShootingTargetScore, band-local. Every term is vanilla's; two inputs
        /// change. The distance is the band-local horizontal (the raw one is a Slot and would
        /// clamp every cross-band target to the same 40). The cover term calls CoverUtility
        /// with the real positions, which ABCombatCover carries onto the target's level.
        ///
        /// ⚠ THE FRIENDLY-FIRE CONE TERM IS LEFT OUT, KNOWINGLY. Vanilla builds it from the
        /// ShotReport's shoot line, which across bands runs through the gutter and every level
        /// between, so it would count pawns on floors the round never crosses. Omitting it
        /// means a cross-level shooter does not avoid targets standing behind its own allies.
        /// The blast-radius term is kept: it looks only around the target, on its own level.
        /// </summary>
        private static float ShootingScore(IAttackTarget target, Thing t,
            IAttackTargetSearcher searcher, Thing searcherThing, Verb verb, ABBandMap bands,
            IntVec3 root)
        {
            float horizontal = (bands.Translate(t.Position, bands.BandOf(root)) - root)
                .LengthHorizontal;
            float num = 60f - Mathf.Min(horizontal, 40f);
            if (target.TargetCurrentlyAimingAt == searcherThing)
            {
                num += 10f;
            }
            if (searcher.LastAttackedTarget == t
                && Find.TickManager.TicksGame - searcher.LastAttackTargetTick <= 300)
            {
                num += 40f;
            }
            num -= CoverUtility.CalculateOverallBlockChance(t.Position, root, t.Map) * 10f;
            if (target is Pawn pawn)
            {
                if (!pawn.IsCombatant())
                {
                    num -= 50f;
                }
                else if (pawn.DevelopmentalStage.Juvenile())
                {
                    num -= 25f;
                }
                if (verb.verbProps.ai_TargetHasRangedAttackScoreOffset != 0f
                    && pawn.CurrentEffectiveVerb != null
                    && pawn.CurrentEffectiveVerb.verbProps.Ranged)
                {
                    num += verb.verbProps.ai_TargetHasRangedAttackScoreOffset;
                }
                if (pawn.Downed)
                {
                    num -= 50f;
                }
            }
            if (BlastRadiusOffset != null)
            {
                num += BlastRadiusOffset(target, searcher, verb);
            }
            return num * target.TargetPriorityFactor;
        }

        private static bool IgnoresAccuracyMaluses(Verb verb)
        {
            return verb.EquipmentSource != null
                && verb.EquipmentSource.TryGetComp(out CompUniqueWeapon unique)
                && unique.IgnoreAccuracyMaluses;
        }

        /// <summary>
        /// Vanilla's innerValidator, minus the parts that are about raw distance (the solver
        /// owns range) and line of sight (the solver IS the line-of-sight test). Named against
        /// the original, in its order, so the two can be diffed when Ludeon changes it.
        /// </summary>
        private static bool PassesFlags(IAttackTargetSearcher searcher, Thing searcherThing,
            Lord lord, Pawn searcherPawn, Thing t, IAttackTarget target, TargetScanFlags flags,
            bool onlyTargetMachines, Verb verb, bool canBashDoors, bool canBashFences)
        {
            // ShouldIgnoreNoncombatant: vanilla keeps a non-combatant only when the scan does
            // not ignore them AND it has line of sight. Any target that reaches the solver
            // below and passes has sight by definition, so only the flag remains to test.
            if ((flags & TargetScanFlags.IgnoreNonCombatants) != TargetScanFlags.None
                && t is Pawn nonCombatant && !nonCombatant.IsCombatant())
            {
                return false;
            }
            // Lord veto. A raid's lord decides what its members may engage, and ignoring it
            // is how a besieger abandons the siege to shoot through a floor.
            if (searcherPawn != null && lord != null
                && !lord.LordJob.ValidateAttackTarget(searcherPawn, t))
            {
                return false;
            }
            if ((flags & TargetScanFlags.NeedNotUnderThickRoof) != TargetScanFlags.None)
            {
                // ⚠ THIS IS THE ONE THAT MATTERS FOR MORTARS, and on a banded map it is not
                // decoration: every level below the surface is under thick rock roof by
                // construction, so this single check is what stops an AI mortar crew trying
                // to shell your basement. Player-forced mortar targets bypass acquisition
                // entirely, which is the intended asymmetry - vanilla behaves the same way.
                RoofDef roof = t.Position.GetRoof(t.Map);
                if (roof != null && roof.isThickRoof)
                {
                    return false;
                }
            }
            // LOSBlockableByGas, target half (the searcher half is tested once per scan).
            if ((flags & TargetScanFlags.LOSBlockableByGas) != TargetScanFlags.None
                && (flags & TargetScanFlags.NeedLOSToAll) != TargetScanFlags.None
                && !IgnoresAccuracyMaluses(verb)
                && t.Position.AnyGas(t.Map, GasType.BlindSmoke))
            {
                return false;
            }
            if (((flags & TargetScanFlags.NeedThreat) != TargetScanFlags.None
                    || (flags & TargetScanFlags.NeedAutoTargetable) != TargetScanFlags.None)
                && target.ThreatDisabled(searcher))
            {
                return false;
            }
            if ((flags & TargetScanFlags.NeedAutoTargetable) != TargetScanFlags.None
                && !AttackTargetFinder.IsAutoTargetable(target))
            {
                return false;
            }
            if ((flags & TargetScanFlags.NeedActiveThreat) != TargetScanFlags.None
                && !GenHostility.IsActiveThreatTo(target, searcherThing.Faction))
            {
                return false;
            }
            if (onlyTargetMachines && t is Pawn flesh && flesh.RaceProps.IsFlesh)
            {
                return false;
            }
            if ((flags & TargetScanFlags.NeedNonBurning) != TargetScanFlags.None && t.IsBurning())
            {
                return false;
            }
            // A thinking searcher does not shoot a lit charge.
            if (searcherThing.def.race != null
                && (int)searcherThing.def.race.intelligence >= 2)
            {
                CompExplosive explosive = t.TryGetComp<CompExplosive>();
                if (explosive != null && explosive.wickStarted)
                {
                    return false;
                }
            }
            // FOG. A player shooter never acquires something it has not discovered - the
            // most visible of #334's gaps: a turret waking on a raider on an unexplored level.
            if ((searcherPawn != null && searcherPawn.IsColonist)
                || searcherThing.Faction == Faction.OfPlayer)
            {
                if (t.def.size.x == 1 && t.def.size.z == 1)
                {
                    if (t.Position.Fogged(t.Map))
                    {
                        return false;
                    }
                }
                else
                {
                    bool anyClear = false;
                    foreach (IntVec3 c in t.OccupiedRect())
                    {
                        if (!c.Fogged(t.Map))
                        {
                            anyClear = true;
                            break;
                        }
                    }
                    if (!anyClear)
                    {
                        return false;
                    }
                }
            }
            // NeedReachable, as vanilla wraps it around innerValidator. Across levels this is
            // a real question with a real answer: the stairs make CanReach true or false.
            if ((flags & TargetScanFlags.NeedReachable) != TargetScanFlags.None)
            {
                if (searcherPawn != null)
                {
                    if (!searcherPawn.CanReach(t, PathEndMode.Touch, Danger.Some, canBashDoors,
                            canBashFences))
                    {
                        return false;
                    }
                }
                else
                {
                    TraverseMode mode = canBashDoors ? TraverseMode.PassDoors
                        : TraverseMode.NoPassClosedDoors;
                    if (!searcherThing.Map.reachability.CanReach(searcherThing.Position, t,
                            PathEndMode.Touch, TraverseParms.For(mode)))
                    {
                        return false;
                    }
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Fallback acquisition, at the method EVERY combat think-node reaches. Deliberately a
    /// POSTFIX gated on a null result - see the banner for why cross-band must never outrank
    /// a same-band target, and why this is the inner method rather than the wrapper.
    /// </summary>
    [HarmonyPatch(typeof(AttackTargetFinder), nameof(AttackTargetFinder.BestAttackTarget))]
    public static class Patch_AttackTargetFinder_ABCrossBand
    {
        private static void Postfix(IAttackTargetSearcher searcher, TargetScanFlags flags,
            Predicate<Thing> validator, float minDist, float maxDist, IntVec3 locus,
            float maxTravelRadiusFromLocus, bool canBashDoors,
            bool canTakeTargetsCloserThanEffectiveMinRange, bool canBashFences,
            bool onlyRanged, ref IAttackTarget __result)
        {
            if (__result != null)
            {
                return;
            }
            try
            {
                __result = ABCombatAcquisition.FindCrossBandTarget(searcher, flags, validator,
                    minDist, maxDist, locus, maxTravelRadiusFromLocus,
                    canTakeTargetsCloserThanEffectiveMinRange, onlyRanged, canBashDoors,
                    canBashFences);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band acquisition");
            }
        }
    }
}
