using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// COVER ACROSS LEVELS, answered where every consumer asks it.
    ///
    /// Reported as (card #849): "When pawns on the lower floor shoot pawns upstairs, cover is
    /// completely ignored." That was true, and it was deliberate: the old ShotReport patch
    /// emptied the cover list of every cross-band shot on the theory that the opening's
    /// drift cone WAS the cover model. Players read it as a bug, and they were right to - a
    /// pawn behind sandbags at the edge of a roof is behind sandbags.
    ///
    /// ⚠ THE FIX IS AT <c>CoverUtility</c>, NOT AT THE SHOT REPORT, BECAUSE COVER HAS FOUR
    /// CONSUMERS AND THEY ALL ASK THESE TWO METHODS:
    ///   * ShotReport.HitReportFor - the hit roll, the tooltip, and the "missed into the
    ///     sandbag" branch of TryCastShot,
    ///   * JobGiver_AIFightEnemy - "I have cover from my enemy, so hold here and shoot",
    ///   * CastPositionFinder.CastPositionPreference - where the AI chooses to stand,
    ///   * AttackTargetFinder.GetShootingTargetScore - prefer the target that is NOT in cover,
    /// plus every mod that copies one of those (Perspective Shift's SeekAtWill, VEF's drafted
    /// jobs, tactical-group finders). Each of them hands CoverUtility the shooter's REAL
    /// cell, which across bands is a whole Slot north or south of the target, so the angle
    /// test found cover due north or due south and the distance test always read "far".
    ///
    /// THE RULE: when shooter and target stand on different levels, cover is measured from
    /// the shooter's own column CARRIED ONTO THE TARGET'S LEVEL. That is the true horizontal
    /// bearing the round arrives from - the opening the solver picks always lies on the line
    /// between the two columns, so the bearing is the same whichever opening it uses - and
    /// it is exactly what vanilla would compute if both stood on one floor. Walls, sandbags
    /// and embrasures then protect against fire from above and below with vanilla's angles
    /// and vanilla's block chances.
    ///
    /// ⚠ ONE DELIBERATE DEPARTURE, BY THE OPERATOR'S CALL: FIRE FROM BELOW GETS NO
    /// POINT-BLANK DISCOUNT. Vanilla cuts cover to a third when the shooter is under 1.9 cells
    /// from it and to two thirds under 2.9, because a shooter standing at a sandbag can fire
    /// over it. Carried across levels that rule rewards exactly the wrong pawn: a raider at
    /// the FOOT of your wall, whose column lands beside the parapet, would shoot past it at
    /// your pawn on the roof as if standing on it. Shooting up past a parapet a storey above
    /// you is harder, not easier. So for a shooter on a lower level the discount is skipped
    /// (Patch_CoverUtility_ABNoPointBlankFromBelow); fire from ABOVE keeps it, which is the
    /// honest reading there - plunging fire from beside a wall's top does pass over cover
    /// hugging its foot.
    ///
    /// ⚠ THE REWRITE IS IN THE ARGUMENT, SO EVERY OTHER PATCH SEES IT. A ref-argument
    /// prefix at Priority.First changes <c>shooterLoc</c> before anyone else looks, and
    /// Harmony hands the modified value to later prefixes, the original and every postfix.
    /// VFE Security (trench cover, position-independent) composes with it untouched. Large
    /// Pawns does NOT: it re-runs cover per cell of a big pawn and first asks GenSight
    /// whether shooterLoc can see that cell, which from a carried column crosses walls the
    /// round flies over or under - a thrumbo beside your building would read as fully covered
    /// against your rooftop. LargePawnsCompat answers that one line-of-sight test across
    /// levels (<see cref="ABCombatCover.TryCrossShooter"/>).
    ///
    /// Residuals, recorded, both in the shooter's favour and both left as vanilla wrote them:
    ///   * vanilla's overall-chance loop skips an adjacent cell that EQUALS the shooter's
    ///     cell. Carried across levels that can match a cell the shooter is only under or
    ///     over - a rooftop shooter directly above the wall a target hugs does not count that
    ///     wall, which is right; a shooter directly beneath a parapet sandbag, firing up
    ///     through an opening elsewhere, does not count that sandbag, which is generous.
    ///   * when the carried column lands ON the target's cell (shooter directly beneath or
    ///     above it, firing through a lean-out cell's column), vanilla's `shooterLoc == cell`
    ///     guard gives the target no cover at all: there is no bearing to measure.
    /// Both need the shooter under or over the target with an opening within the drift cap.
    /// </summary>
    public static class ABCombatCover
    {
        /// <summary>Set for the duration of one CoverUtility call whose shooter stands on a
        /// LOWER level than its target (and inherited by cover calls nested inside it). Read
        /// by the transpiled point-blank test. ThreadStatic because CoverUtility is reached
        /// from threaded target finders in optimisation mods, and a torn flag would silently
        /// skew somebody else's cover.</summary>
        [ThreadStatic]
        private static bool fromBelow;

        /// <summary>The cross-level query in progress on this thread, if any: the shooter's
        /// REAL cell, the cell it was carried to, and the map. Read by the Large Pawns bridge,
        /// whose per-cell line-of-sight test runs inside this query's postfixes and has to be
        /// answered across levels rather than from the carried column. Inherited by nested
        /// cover calls exactly like <see cref="fromBelow"/>.</summary>
        [ThreadStatic]
        private static Map crossMap;

        [ThreadStatic]
        private static IntVec3 crossReal;

        [ThreadStatic]
        private static IntVec3 crossCarried;

        /// <summary>Everything Enter may change, saved whole so Exit puts back exactly what
        /// the enclosing call had - including when Enter itself throws.</summary>
        public struct Scope
        {
            public bool fromBelow;

            public Map crossMap;

            public IntVec3 crossReal;

            public IntVec3 crossCarried;
        }

        internal static Scope Snapshot()
        {
            return new Scope
            {
                fromBelow = fromBelow,
                crossMap = crossMap,
                crossReal = crossReal,
                crossCarried = crossCarried
            };
        }

        /// <summary>
        /// Inside a cross-level cover query whose shooter was carried to
        /// <paramref name="carried"/>: the shooter's real cell. False everywhere else,
        /// including every same-level query.
        /// </summary>
        internal static bool TryCrossShooter(IntVec3 carried, Map map, out IntVec3 real)
        {
            real = crossReal;
            return crossMap != null && crossMap == map && carried == crossCarried;
        }

        // Observe-only counters for `AB2: combat report`.
        public static int localized;

        public static int pointBlankSkipped;

        /// <summary>False when the point-blank transpiler found nothing to rewrite; the
        /// report says so, because then fire from below plays by vanilla's discount.</summary>
        internal static bool pointBlankRuleArmed;

        public static void ResetCounters()
        {
            localized = 0;
            pointBlankSkipped = 0;
        }

        public static string CounterReport()
        {
            return "cover: localized=" + localized + " pointBlankSkipped(from below)="
                + pointBlankSkipped + (pointBlankRuleArmed ? "" : " [from-below rule NOT ARMED]");
        }

        /// <summary>
        /// Carry <paramref name="shooterLoc"/> onto the target's level when the two stand on
        /// different ones. The caller takes a <see cref="Snapshot"/> first and hands it to
        /// <see cref="Exit"/> in its finalizer. Cheap on purpose: CastPositionFinder calls
        /// this once per evaluated cell.
        /// </summary>
        internal static void Enter(LocalTargetInfo target, ref IntVec3 shooterLoc, Map map)
        {
            // ⚠ THE INHERITED FLAG IS LEFT ALONE ON EVERY EARLY RETURN. A cover call nested
            // inside a cover call comes from a patch on that same query - Large Pawns' postfix
            // re-asks CoverUtility per cell of a big target, handing it the shooterLoc we
            // already carried onto the target's level - and it must inherit "from below", or
            // the discount comes back for every large pawn shot from a lower floor while the
            // counter says the rule fired. Exit restores the saved value, which is what keeps
            // the flag confined to the outer call.
            if (map == null || !target.IsValid || !ABCombatV2.Enabled)
            {
                return;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return;
            }
            IntVec3 cell = target.Cell;
            if (!cell.InBounds(map) || !shooterLoc.InBounds(map))
            {
                return;
            }
            int bandTarget = bands.BandOf(cell);
            int bandShooter = bands.BandOf(shooterLoc);
            if (bands.InGutter(cell) || bands.InGutter(shooterLoc))
            {
                return;
            }
            if (bandTarget == bandShooter)
            {
                // One level as asked - but the AI's firing-position search asks it that way
                // ON PURPOSE: it carries its enemy onto the caster's level before scoring
                // cover (ABCombatPosition), so an enemy on a lower floor arrives here looking
                // like a same-floor one. Without this the search would value a parapet cell
                // at a third of the cover the hit roll then gives it.
                if (ABCombatPosition.ScopeEnemyBelow(shooterLoc))
                {
                    fromBelow = true;
                }
                return;
            }
            IntVec3 real = shooterLoc;
            shooterLoc = bands.Translate(shooterLoc, bandTarget);
            fromBelow = bandShooter < bandTarget;
            crossMap = map;
            crossReal = real;
            crossCarried = shooterLoc;
            localized++;
        }

        internal static void Exit(Scope previous)
        {
            fromBelow = previous.fromBelow;
            crossMap = previous.crossMap;
            crossReal = previous.crossReal;
            crossCarried = previous.crossCarried;
        }

        /// <summary>
        /// Drop-in for <c>IntVec3.LengthHorizontal</c> at the one place
        /// <c>CoverUtility.TryFindAdjustedCoverInCell</c> reads it: the shooter-to-cover
        /// distance behind the point-blank discount. Vanilla's value everywhere except inside
        /// a from-below call, where it answers "far" so the discount never applies.
        ///
        /// Public because the rewritten vanilla method has to be able to call it; nothing in
        /// this assembly should.
        /// </summary>
        public static float PointBlankDistance(ref IntVec3 delta)
        {
            float d = delta.LengthHorizontal;
            // 2.9 is vanilla's outer threshold (under 1.9 a third, under 2.9 two thirds).
            // Past it the answer is the same either way, so only reads the rule actually
            // changed are counted and the combat report can tell "it bit" from "far anyway".
            if (fromBelow && d < 2.9f)
            {
                pointBlankSkipped++;
                return float.MaxValue;
            }
            return d;
        }
    }

    [HarmonyPatch(typeof(CoverUtility), nameof(CoverUtility.CalculateCoverGiverSet))]
    public static class Patch_CoverUtility_ABCrossBandCoverGivers
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(LocalTargetInfo target, ref IntVec3 shooterLoc, Map map,
            out ABCombatCover.Scope __state)
        {
            // Snapshot BEFORE the try: if Enter throws, the finalizer must put back what the
            // enclosing call had, not a default that clears an inherited from-below flag.
            __state = ABCombatCover.Snapshot();
            try
            {
                ABCombatCover.Enter(target, ref shooterLoc, map);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band cover givers");
            }
        }

        /// <summary>A finalizer, not a postfix: the scope is ambient state, and a throw
        /// inside the original (or inside another mod's postfix) must not leave it set for
        /// the next, unrelated cover query on this thread.</summary>
        private static void Finalizer(ABCombatCover.Scope __state)
        {
            ABCombatCover.Exit(__state);
        }
    }

    [HarmonyPatch(typeof(CoverUtility), nameof(CoverUtility.CalculateOverallBlockChance))]
    public static class Patch_CoverUtility_ABCrossBandBlockChance
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(LocalTargetInfo target, ref IntVec3 shooterLoc, Map map,
            out ABCombatCover.Scope __state)
        {
            __state = ABCombatCover.Snapshot();
            try
            {
                ABCombatCover.Enter(target, ref shooterLoc, map);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band block chance");
            }
        }

        private static void Finalizer(ABCombatCover.Scope __state)
        {
            ABCombatCover.Exit(__state);
        }
    }

    /// <summary>
    /// The from-below rule: rewrite the single <c>IntVec3.get_LengthHorizontal</c> call in
    /// <c>TryFindAdjustedCoverInCell</c> (the shooter-to-cover distance; the two angle reads
    /// are <c>AngleFlat</c>, a different getter) to <see cref="ABCombatCover.PointBlankDistance"/>.
    /// Only the call operand changes, so labels and anyone else's transpiler output survive.
    ///
    /// ⚠ COUNTED, because a transpiler that matches nothing looks exactly like one that
    /// worked. Zero matches leaves vanilla's discount in place for fire from below (plain
    /// parity, which is the safe direction) and says so once.
    /// </summary>
    [HarmonyPatch(typeof(CoverUtility), "TryFindAdjustedCoverInCell")]
    public static class Patch_CoverUtility_ABNoPointBlankFromBelow
    {
        private static bool Prepare()
        {
            return AccessTools.Method(typeof(CoverUtility), "TryFindAdjustedCoverInCell") != null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo length = AccessTools.PropertyGetter(typeof(IntVec3),
                nameof(IntVec3.LengthHorizontal));
            MethodInfo ours = AccessTools.Method(typeof(ABCombatCover),
                nameof(ABCombatCover.PointBlankDistance));
            List<CodeInstruction> code = new List<CodeInstruction>(instructions);
            int swapped = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if ((code[i].opcode == OpCodes.Call || code[i].opcode == OpCodes.Callvirt)
                    && (code[i].operand as MethodInfo) == length)
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = ours;
                    swapped++;
                }
            }
            ABCombatCover.pointBlankRuleArmed = swapped >= 1;
            if (swapped != 1)
            {
                Log.Warning(ABLog.Tag + " cover: expected exactly one shooter-to-cover distance"
                    + " read in CoverUtility.TryFindAdjustedCoverInCell, found " + swapped
                    + ". " + (swapped == 0
                        ? "Fire from a lower level keeps vanilla's point-blank cover discount."
                        : "All of them now skip the discount for fire from below; report this."));
            }
            return code;
        }
    }
}
