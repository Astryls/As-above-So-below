using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// WHERE AN AI PAWN STANDS TO SHOOT ACROSS A LEVEL.
    ///
    /// Reported as: "neutrals / allies aren't attacking hostile factions when they aren't
    /// colonists. They will walk up the stairs and then begin to engage, but not across
    /// levels." Two distinct defects behind one symptom, and BOTH had to be fixed for any of
    /// it to work - see ABCombatAcquisition for the first (which target gets chosen).
    ///
    /// THIS FILE IS THE SECOND: having chosen a cross-band target, the pawn could not find
    /// anywhere to shoot it from.
    ///
    /// <c>JobGiver_AIFightEnemy.TryGiveJob</c> stands and fires only when it already has a
    /// firing solution AND either cover or a target within five cells; otherwise it asks
    /// <c>TryFindShootingPosition</c> -> <c>CastPositionFinder.TryFindCastPosition</c> for
    /// somewhere better. That search is anchored on the TARGET:
    ///
    ///     int num2 = Mathf.CeilToInt(req.maxRangeFromTarget);
    ///     CellRect otherRect2 = new CellRect(targetLoc.x - num2, targetLoc.z - num2, ...);
    ///     cellRect.ClipInsideRect(otherRect2);
    ///
    /// so the candidate rect is a square around the target's REAL cell, one Slot away in the
    /// target's own band. Every cell the caster could actually stand on is outside it, and the
    /// per-cell filter repeats the same mistake
    /// (<c>(c - req.target.Position).LengthHorizontalSquared > maxRangeFromTargetSquared</c>).
    /// The search therefore returns false ALWAYS for a cross-band pair - not sometimes, not
    /// for awkward geometry, but by construction.
    ///
    /// ⚠⚠ AND THAT IS WHY THEY WALKED UP THE STAIRS. A failed TryFindShootingPosition makes
    /// TryGiveJob return null, the fight think-node declines, and a later node sends the pawn
    /// toward the enemy instead. The pawn was not "choosing" to close the distance; it was
    /// falling through to the only behaviour left. **The symptom named movement and the defect
    /// was in a range check** - the same shape as §41e, for the fifth time.
    ///
    /// ⚠ ONE PATCH, SIX CONSUMERS. Every TryFindShootingPosition override in the game
    /// (AIFightEnemies, AIDefendPawn, AIDefendPoint, AIAbilityFight, MetalhorrorFight,
    /// ShamblerFight) bottoms out here, so this is the choke point - the same reasoning that
    /// made GenUI.ThingsUnderMouse the single interception for player targeting.
    ///
    /// ⚠⚠ AND IT NOW RUNS VANILLA'S OWN SEARCH, BAND-LOCAL, INSTEAD OF A SUBSTITUTE (card
    /// #849, "pawns use cover across levels"). The first fix replaced the finder outright
    /// with "nearest cell that can hit", which meant a raider fighting a pawn on the roof
    /// never once considered cover, optimal range, the avoid grid or known danger - it
    /// stepped to the closest firing cell and stood in the open. Every defect of vanilla's
    /// search across bands is ONE read: <c>req.target.Position</c>, the target's real cell a
    /// Slot away. So the search is left intact and that read is answered differently:
    /// <see cref="PositionOf"/> hands back the target carried onto the caster's level for the
    /// duration of one cross-band search, and the request's validator is narrowed to the
    /// caster's own level so the search square (which is centred on that carried position and
    /// can overhang a seam) never offers a cell on another floor. What falls out is vanilla
    /// exactly: CastPositionPreference's cover-from-target term asks CoverUtility about two
    /// cells on one level, the optimal-range term measures the true horizontal, and
    /// CanHitTargetFrom - which still sees the REAL target - asks ABShaft.
    ///
    /// The substitute search below survives as the fallback for a vanilla build whose
    /// methods the transpiler can no longer read.
    /// </summary>
    public static class ABCombatPosition
    {
        // ------------------------------------------------------------------------------
        // BAND-LOCAL SCOPE FOR VANILLA'S SEARCH
        // ------------------------------------------------------------------------------

        /// <summary>The target of the cross-band search in progress, and where it stands once
        /// carried onto the caster's level. Null outside a search.
        ///
        /// ⚠ PLAIN STATICS, NOT [ThreadStatic], ON PURPOSE. After the transpilers every
        /// Thing.Position read in the finder calls PositionOf - every AI search in the game,
        /// flat maps included - and a thread-local lookup there is paid several times per
        /// evaluated cell. CastPositionFinder keeps its own search state (req, bestSpot) in
        /// plain statics, so it is main-thread-only by construction and so is this.</summary>
        private static Thing scopeTarget;

        private static IntVec3 scopeLocal;

        /// <summary>True when the target of the search in progress stands on a LOWER level
        /// than the caster: its fire comes from below.</summary>
        private static bool scopeEnemyBelow;

        /// <summary>Set at patch time, one slot per vanilla method (TryFindCastPosition,
        /// EvaluateCell, CastPositionPreference). The search is band-local only when all three
        /// had their target-position reads rewritten; anything less would be half band-local,
        /// so the prefix uses the substitute instead.
        ///
        /// ⚠ SLOTS, NOT A COUNT. Harmony re-runs every transpiler on a method each time any
        /// mod adds a patch to it (Large Pawns postfixes CastPositionPreference), so counting
        /// transpiler invocations would read 4 or 5 and never equal 3.</summary>
        private static readonly bool[] armedMethods = new bool[3];

        internal static bool vanillaSearchArmed =>
            armedMethods[0] && armedMethods[1] && armedMethods[2];

        private static int ArmedCount =>
            (armedMethods[0] ? 1 : 0) + (armedMethods[1] ? 1 : 0) + (armedMethods[2] ? 1 : 0);

        public static int vanillaSearches;

        /// <summary>
        /// Drop-in for <c>Thing.get_Position</c> inside CastPositionFinder. The caster's reads
        /// and every read outside a cross-band search pass straight through.
        ///
        /// Public because the rewritten vanilla methods have to call it.
        /// </summary>
        public static IntVec3 PositionOf(Thing t)
        {
            if (t != null && t == scopeTarget)
            {
                return scopeLocal;
            }
            return t.Position;
        }

        public struct ScopeState
        {
            public Thing target;

            public IntVec3 local;

            public bool enemyBelow;

            public bool entered;

            /// <summary>Set instead of <see cref="entered"/> when the transpilers did not arm:
            /// vanilla ran unrewritten (band-narrowed validator only) and the postfix owes the
            /// substitute search if it came back empty.</summary>
            public bool fallback;
        }

        internal static ScopeState Enter(Thing target, IntVec3 local, bool enemyBelow)
        {
            ScopeState previous = new ScopeState
            {
                target = scopeTarget,
                local = scopeLocal,
                enemyBelow = scopeEnemyBelow,
                entered = true
            };
            scopeTarget = target;
            scopeLocal = local;
            scopeEnemyBelow = enemyBelow;
            vanillaSearches++;
            return previous;
        }

        internal static void Exit(ScopeState previous)
        {
            if (!previous.entered)
            {
                return;
            }
            scopeTarget = previous.target;
            scopeLocal = previous.local;
            scopeEnemyBelow = previous.enemyBelow;
        }

        /// <summary>
        /// Asked by ABCombatCover for a same-level cover query: is this the search's carried
        /// enemy, and does its real fire come from below? CastPositionPreference scores cover
        /// against the CARRIED position, so without this the from-below rule would apply to
        /// the hit roll and not to the choice of where to stand.
        ///
        /// Main thread only, because the scope is (see above): a worker thread's cover query
        /// can never be part of a search.
        /// </summary>
        internal static bool ScopeEnemyBelow(IntVec3 shooterLoc)
        {
            return scopeTarget != null && scopeEnemyBelow && shooterLoc == scopeLocal
                && UnityData.IsInMainThread;
        }

        /// <summary>Rewrite every <c>Thing.get_Position</c> call in one vanilla method to
        /// <see cref="PositionOf"/>. Only the call operand changes (and callvirt becomes call,
        /// since the replacement is static with the same stack shape), so labels, exception
        /// blocks and other mods' transpiler output survive.</summary>
        internal static IEnumerable<CodeInstruction> RewritePositionReads(
            IEnumerable<CodeInstruction> instructions, int slot, string where)
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Position));
            MethodInfo ours = AccessTools.Method(typeof(ABCombatPosition), nameof(PositionOf));
            FieldInfo targetField = AccessTools.Field(typeof(CastPositionRequest),
                nameof(CastPositionRequest.target));
            List<CodeInstruction> code = new List<CodeInstruction>(instructions);
            int swapped = 0;
            int targetReads = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if ((code[i].opcode == OpCodes.Callvirt || code[i].opcode == OpCodes.Call)
                    && (code[i].operand as MethodInfo) == getter)
                {
                    // Every Position read goes through PositionOf (the caster's pass straight
                    // through), but the method only counts as ARMED on the reads that are
                    // req.target.Position: those are the ones this exists for, and a build
                    // or another mod's transpiler that moved them into a local would leave a
                    // method full of caster reads and not one band-local target read.
                    if (i > 0 && code[i - 1].opcode == OpCodes.Ldfld
                        && (code[i - 1].operand as FieldInfo) == targetField)
                    {
                        targetReads++;
                    }
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = ours;
                    swapped++;
                }
            }
            armedMethods[slot] = targetReads > 0;
            if (targetReads == 0)
            {
                // Once per method: Harmony re-runs this every time any mod patches it.
                Log.WarningOnce(ABLog.Tag + " cast position: no req.target.Position read found"
                    + " in CastPositionFinder." + where + " (" + swapped + " other Position"
                    + " reads); cross-level firing positions fall back to the nearest-cell"
                    + " search, which ignores cover.", 0x2B1100 + slot);
            }
            return code;
        }

        // ------------------------------------------------------------------------------
        // THE SUBSTITUTE (fallback only)
        // ------------------------------------------------------------------------------

        /// <summary>How far from its current cell a pawn will look for a firing position on a
        /// cross-band target. Deliberately small: standing still and firing is the correct
        /// answer almost always, because the balcony rule already lets it shoot from anywhere
        /// with sight of an opening. This is for the case where it is standing just off the
        /// sight line and a step or two fixes it.</summary>
        private const float SearchRadius = 12f;

        public static int solvedInPlace;

        public static int solvedByStep;

        public static int noPosition;

        // ------------------------------------------------------------------------------
        // THE STAND-STILL LOOP GUARD
        // ------------------------------------------------------------------------------

        /// <summary>How many "stand where you are" answers one pawn may get for one target in
        /// one frame of one tick before the next one is refused. A real loop runs hundreds of
        /// times; a legitimate caller asks once or twice.</summary>
        private const int StandStillLoopLimit = 4;

        private static Pawn loopPawn;

        private static Thing loopTarget;

        private static int loopFrame = -1;

        private static int loopTick = -1;

        private static int loopCount;

        public static int standStillLoopsBroken;

        /// <summary>
        /// A cross-level search answered with the caster's own cell. Is this the same pawn,
        /// the same target, the same frame and the same tick as the last several? Then a job
        /// driver is looping on the answer and the next one is refused.
        ///
        /// ⚠ WHY A DRIVER CAN LOOP ON ONE STACK. A goto-cast-position toil passes the answer
        /// to StartPath; vanilla StartPath on the pawn's own cell calls PatherArrived
        /// synchronously, which starts the next toil, and a driver whose next toil tests the
        /// position with its OWN rule (CE's hunt driver tests raw map distance against its
        /// hunting range) and jumps back to the goto toil re-enters this finder without the
        /// tick ever advancing. That recursion overflowed the main thread's stack and killed
        /// the game inside ntdll with nothing in Player.log (card #1045). CE's rule is
        /// corrected in ABCEHuntCompat; this is the net under every other driver with the
        /// same shape. Refusing makes the finder return false, and every caller treats that as
        /// "no firing position" (CE ends the hunt as Incompletable, vanilla's AI declines).
        ///
        /// ⚠ THE NET IS NOT CLEAN, ONLY SAFE. EndCurrentJob(Incompletable, startNewJob: true)
        /// looks for a new job in the same tick, and a work giver may hand back the same job;
        /// the guard's count is still past the limit, so it is refused at once, and after ten
        /// of those Pawn_JobTracker logs "started 10 jobs in one tick" and gives the pawn an
        /// error-recovery job. That is a logged error and a pawn that idles a moment, against
        /// a stack overflow that closes the game. The real fix for any driver seen here is a
        /// bridge like ABCEHuntCompat, which is why the warning names the driver.
        ///
        /// Frame AND tick, because the tick alone stands still while the game is paused and a
        /// player can issue the same order several times over while paused, on separate
        /// frames. One slot, because the loop is on one stack: nothing else searches in
        /// between. Main thread only, like the finder itself.
        /// </summary>
        internal static bool StandStillLoopTrips(Pawn caster, Thing target, IntVec3 dest)
        {
            if (caster == null || dest != caster.Position)
            {
                loopPawn = null;
                loopTarget = null;
                return false;
            }
            int frame = Time.frameCount;
            int tick = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (caster == loopPawn && target == loopTarget && frame == loopFrame
                && tick == loopTick)
            {
                loopCount++;
            }
            else
            {
                loopPawn = caster;
                loopTarget = target;
                loopFrame = frame;
                loopTick = tick;
                loopCount = 1;
            }
            if (loopCount <= StandStillLoopLimit)
            {
                return false;
            }
            standStillLoopsBroken++;
            Log.WarningOnce(ABLog.Tag + " " + caster.LabelShortCap + " was told to stand still"
                + " and shoot " + (target != null ? target.LabelShortCap : "its target")
                + " on another level " + loopCount + " times in one tick by "
                + (caster.jobs?.curDriver != null ? caster.jobs.curDriver.GetType().FullName
                    : "an unknown job driver")
                + ", which re-checks the position with its own rule and asks again. The search"
                + " now answers no position so the job ends instead of overflowing the stack;"
                + " a '10 jobs in one tick' error for this pawn may follow and is harmless."
                + " Please report the driver named here.", 0x2B10F5);
            return true;
        }

        public static void ResetCounters()
        {
            standStillLoopsBroken = 0;
            vanillaSearches = 0;
            solvedInPlace = 0;
            solvedByStep = 0;
            noPosition = 0;
        }

        public static string CounterReport()
        {
            return "castPos: vanillaSearches=" + vanillaSearches
                + (vanillaSearchArmed ? "" : " [vanilla search NOT ARMED, " + ArmedCount
                    + "/3 methods]")
                + " | fallback inPlace=" + solvedInPlace + " stepped=" + solvedByStep
                + " none=" + noPosition
                + " | standStillLoopsBroken=" + standStillLoopsBroken;
        }

        /// <summary>
        /// FALLBACK band-local cast position search: used only when the transpilers above could
        /// not arm vanilla's own search. Runs ONLY for a cross-band pair.
        ///
        /// ⚠ NO COVER SCORING. The original reasoning, kept for the record (it was overruled
        /// by the operator in the cover pass, and the vanilla search above is the answer):
        /// Vanilla's evaluator weighs cover from the target, distance preference, avoid grids
        /// and reservations, all computed against the target's real cell. Reproducing that in
        /// band-local terms would be a second copy of a long private method - and §14 is
        /// explicit that reproducing a subsystem means ALL of it. What this needs is far
        /// smaller: the nearest cell this pawn can legally stand in that HAS a firing
        /// solution. Cover across a hole in the floor is close to meaningless anyway; the
        /// opening is the cover.
        /// </summary>
        public static bool TryFindBandLocalCastPosition(CastPositionRequest req, out IntVec3 dest)
        {
            dest = IntVec3.Invalid;
            Pawn caster = req.caster;
            Thing target = req.target;
            Verb verb = req.verb;
            if (caster == null || target == null || verb == null || !caster.Spawned
                || !target.Spawned)
            {
                return false;
            }
            Map map = caster.Map;
            LocalTargetInfo targ = target;
            int band = ABBands.BandOf(map, caster.Position);
            ABBandMap bands = ABBands.CompOf(map);

            // ⚠ THE REQUEST'S RANGE FROM THE TARGET IS HONOURED, MEASURED BAND-LOCAL, the
            // way vanilla's EvaluateCell honours it on one level (same two bounds). This
            // search used to ignore it and answer "stand here" whenever the verb could hit,
            // and Combat Extended's hunt driver asks with maxRangeFromTarget = its optimal
            // hunting range, then re-checks that range itself and jumps straight back here if
            // it fails. A cell outside the range the caller asked for is an answer the caller
            // will refuse, and with StartPath arriving synchronously on the pawn's own cell
            // that refusal recursed on one stack until it overflowed (the CE hunt crash,
            // card #1045).
            float maxSq = req.maxRangeFromTarget * req.maxRangeFromTarget;
            bool rangeLimited = maxSq > 0.01f && maxSq < 250000f && bands != null;
            IntVec3 carried = bands != null ? bands.Translate(target.Position, band)
                : target.Position;

            // Standing still is the preferred answer: it costs no movement, keeps whatever
            // cover the pawn already has, and TryGiveJob turns `dest == pawn.Position` into
            // Wait_Combat, which is exactly "hold here and shoot".
            if ((!rangeLimited
                    || (caster.Position - carried).LengthHorizontalSquared <= maxSq)
                && verb.CanHitTargetFrom(caster.Position, targ))
            {
                dest = caster.Position;
                solvedInPlace++;
                return true;
            }

            int count = Mathf.Min(GenRadial.NumCellsInRadius(SearchRadius),
                GenRadial.RadialPattern.Length);
            for (int i = 0; i < count; i++)
            {
                IntVec3 c = caster.Position + GenRadial.RadialPattern[i];
                // ⚠ THE BAND TEST IS NOT REDUNDANT WITH InBounds. GenRadial walks a square
                // neighbourhood in raw cell space, and on a banded map a radius of 12 from a
                // pawn near a band edge reaches straight over the gutter into the next level
                // (§1's "radius search wider than the gutter"). Without this the pawn could be
                // sent to stand on another floor entirely.
                if (!c.InBounds(map) || bands == null || bands.BandOf(c) != band
                    || bands.InGutter(c))
                {
                    continue;
                }
                if (rangeLimited && (c - carried).LengthHorizontalSquared > maxSq)
                {
                    continue;
                }
                if (!c.Standable(map) || !c.WalkableBy(map, caster))
                {
                    continue;
                }
                if (req.validator != null && !req.validator(c))
                {
                    continue;
                }
                if (!map.pawnDestinationReservationManager.CanReserve(c, caster))
                {
                    continue;
                }
                if (!verb.CanHitTargetFrom(c, targ))
                {
                    continue;
                }
                // GenRadial is ordered by increasing distance, so the first hit is nearest.
                dest = c;
                solvedByStep++;
                return true;
            }
            noPosition++;
            return false;
        }
    }

    /// <summary>
    /// The single interception. For a cross-band pair it narrows the request to the caster's
    /// own level and opens the band-local scope, then lets VANILLA'S search run; the finalizer
    /// closes the scope whatever happens inside. If the transpilers could not arm, vanilla
    /// still runs (band-narrowed validator, no scope) and the POSTFIX runs the substitute
    /// search when it comes back empty, which for a cross-band pair it nearly always does: the
    /// unrewritten body clips its candidate square around the target's real cell, a Slot away.
    ///
    /// ⚠ NEVER SKIP THE ORIGINAL HERE. The fallback used to return false from the prefix,
    /// and the only way to reach it is an arm check that failed, which is exactly when another
    /// mod has rewritten these methods (CAI 5000 and VFE Security both transpile
    /// TryFindCastPosition). Skipping would have switched their code off for every cross-level
    /// fight on precisely the installs that run them. Review 66.
    ///
    /// Same-band pairs never enter this code and pay one band compare.
    ///
    /// ⚠ <c>ref CastPositionRequest</c> ON A BY-VALUE PARAMETER IS DELIBERATE: Harmony passes
    /// the argument slot, so the narrowed validator is what vanilla's body receives. The
    /// caller's own copy of the struct is untouched.
    /// </summary>
    [HarmonyPatch(typeof(CastPositionFinder), nameof(CastPositionFinder.TryFindCastPosition))]
    public static class Patch_CastPositionFinder_ABCrossBand
    {
        // VOID on purpose (review 68): nothing here may skip the original, and a void
        // signature says so to every compat tool that lists "can skip" patches.
        private static void Prefix(ref CastPositionRequest newReq,
            out ABCombatPosition.ScopeState __state)
        {
            __state = default(ABCombatPosition.ScopeState);
            try
            {
                Pawn caster = newReq.caster;
                Thing target = newReq.target;
                if (caster == null || target == null || !caster.Spawned || !target.Spawned
                    || !ABCombatV2.Enabled)
                {
                    return;
                }
                Map map = caster.Map;
                if (target.Map != map)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                int band = bands.BandOf(caster.Position);
                if (band == bands.BandOf(target.Position))
                {
                    return; // one level: vanilla's search, untouched
                }
                if (ABCombatPosition.vanillaSearchArmed)
                {
                    // The caster's own level, playable rows only. Checked FIRST, ahead of the
                    // caller's validator, so a cell over the seam costs one compare and never
                    // reaches a reachability query.
                    Func<IntVec3, bool> inner = newReq.validator;
                    newReq.validator = c => bands.BandOf(c) == band && !bands.InGutter(c)
                        && (inner == null || inner(c));
                    __state = ABCombatPosition.Enter(target,
                        bands.Translate(target.Position, band),
                        bands.BandOf(target.Position) < band);
                    if (ABV2Debug.LogCombat)
                    {
                        ABV2Debug.Combat("cast position for " + caster.LabelShortCap + " vs "
                            + target.LabelShortCap + " across bands: vanilla search, target"
                            + " carried to " + bands.Translate(target.Position, band));
                    }
                    return;
                }
                // Not armed: vanilla runs unrewritten, still confined to this level, and the
                // postfix substitutes if it finds nothing.
                Func<IntVec3, bool> innerFallback = newReq.validator;
                newReq.validator = c => bands.BandOf(c) == band && !bands.InGutter(c)
                    && (innerFallback == null || innerFallback(c));
                __state = new ABCombatPosition.ScopeState { fallback = true };
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band cast position");
            }
        }

        private static void Postfix(CastPositionRequest newReq, ref IntVec3 dest,
            ref bool __result, ABCombatPosition.ScopeState __state)
        {
            if (__state.fallback && !__result)
            {
                try
                {
                    __result = ABCombatPosition.TryFindBandLocalCastPosition(newReq, out dest);
                    if (ABV2Debug.LogCombat)
                    {
                        ABV2Debug.Combat("cast position for " + newReq.caster?.LabelShortCap
                            + " vs " + newReq.target?.LabelShortCap
                            + " across bands (fallback search): "
                            + (__result ? dest.ToString() : "NONE"));
                    }
                }
                catch (Exception e)
                {
                    ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band cast position fallback");
                }
            }
            else if (__state.entered && ABV2Debug.LogCombat)
            {
                ABV2Debug.Combat("cast position for " + newReq.caster?.LabelShortCap
                    + " across bands: " + (__result ? dest.ToString() : "NONE"));
            }
            if (__result && (__state.entered || __state.fallback)
                && ABCombatPosition.StandStillLoopTrips(newReq.caster, newReq.target, dest))
            {
                __result = false;
            }
        }

        /// <summary>The scope is ambient state read by every Thing.Position in the finder; a
        /// throw anywhere inside must not leave it pointing at this target.</summary>
        private static void Finalizer(ABCombatPosition.ScopeState __state)
        {
            ABCombatPosition.Exit(__state);
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return ABCombatPosition.RewritePositionReads(instructions, 0, "TryFindCastPosition");
        }
    }

    /// <summary>The per-cell half of vanilla's search: range-from-target, reservation,
    /// danger, and the CanHitTargetFrom call (which keeps the REAL target, because the verb
    /// is not a Thing.Position read).</summary>
    [HarmonyPatch(typeof(CastPositionFinder), "EvaluateCell")]
    public static class Patch_CastPositionFinder_ABEvaluateCellBandLocal
    {
        private static bool Prepare()
        {
            return AccessTools.Method(typeof(CastPositionFinder), "EvaluateCell") != null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return ABCombatPosition.RewritePositionReads(instructions, 1, "EvaluateCell");
        }
    }

    /// <summary>The scoring half: cover from the target (CoverUtility, now asked about two
    /// cells on one level), distance from the caster, and the optimal-range preference.</summary>
    [HarmonyPatch(typeof(CastPositionFinder), "CastPositionPreference")]
    public static class Patch_CastPositionFinder_ABPreferenceBandLocal
    {
        private static bool Prepare()
        {
            return AccessTools.Method(typeof(CastPositionFinder), "CastPositionPreference") != null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return ABCombatPosition.RewritePositionReads(instructions, 2,
                "CastPositionPreference");
        }
    }
}
