using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// LARGE PAWNS (neku.largepawns): cover for a big pawn shot from another level.
    ///
    /// Large Pawns postfixes both CoverUtility entry points. For a pawn bigger than one cell
    /// it re-asks cover once per cell of the pawn's square and averages, and before each
    /// per-cell ask it tests <c>GenSight.LineOfSight(shooterLoc, cell)</c>: a cell the shooter
    /// cannot see counts as fully covered (overall chance), and its first blocker becomes a
    /// cover thing (the cover list).
    ///
    /// ⚠ ACROSS LEVELS THAT TEST IS TAKEN FROM THE WRONG PLACE. ABCombatCover carries the
    /// shooter's column onto the target's level so cover is measured from the true bearing,
    /// and Large Pawns receives that carried cell as shooterLoc. For a colonist on a roof,
    /// the carried column is INSIDE the building below, so every line from it to a thrumbo
    /// outside crosses the building's own wall: every cell reads blocked, the overall chance
    /// reads 1.0, and the thrumbo is immune to rooftop fire. The round never crosses that
    /// wall; it comes down through the open air above the thrumbo.
    ///
    /// The fix answers Large Pawns' own question honestly rather than second-guessing its
    /// result: its LineOfSight call is rewritten to <see cref="LineOfSight"/>, which, inside a
    /// cross-level cover query and only for that query's carried cell, asks the shot solver
    /// whether the shooter's REAL cell can put a round on that cell of the pawn. Everything
    /// else Large Pawns does - the per-cell averaging, the cover list, its blocker search -
    /// stays theirs, verbatim. Outside a cross-level query the replacement is vanilla
    /// LineOfSight, argument for argument.
    ///
    /// No foreign type in any signature; both postfixes are found by name and the rewrite is
    /// counted, because a transpiler that matches nothing looks exactly like one that worked.
    ///
    /// Residual, recorded: when the answer is "cannot see that cell", Large Pawns' cover-list
    /// postfix goes on to name the first blocker on the line from the CARRIED column, which
    /// across levels can be the building under the shooter's roof or nothing at all. That
    /// only chooses which thing a cover-blocked round flies into, and only for cells no
    /// opening reaches.
    /// </summary>
    public static class LargePawnsCompat
    {
        internal const string OverallType =
            "LargePawns.Patches.CoverUtility_CalculateOverallBlockChance_LargePatch";

        internal const string GiversType =
            "LargePawns.Patches.CoverUtility_CalculateCoverGiverSet_LargePatch";

        internal static readonly MethodInfo VanillaLos = AccessTools.Method(typeof(GenSight),
            nameof(GenSight.LineOfSight), new[]
            {
                typeof(IntVec3), typeof(IntVec3), typeof(Map), typeof(bool),
                typeof(Func<IntVec3, bool>), typeof(int), typeof(int)
            });

        internal const string PackageId = "neku.largepawns";

        /// <summary>Asked first by both Prepare()s: on an install without Large Pawns this
        /// spares AccessTools.TypeByName its fallback scan of every loaded type, four times
        /// per launch. The "_steam" suffix is how a local copy beside a subscription shows.
        /// </summary>
        internal static bool Active => ModsConfig.IsActive(PackageId)
            || ModsConfig.IsActive(PackageId + "_steam");

        // Observe-only, for `AB2: combat report`.
        public static int crossAnswered;

        [ThreadStatic]
        private static List<IntVec3> tmpLean;

        internal static MethodBase PostfixOf(string typeName)
        {
            Type t = AccessTools.TypeByName(typeName);
            return t == null ? null : AccessTools.Method(t, "Postfix");
        }

        /// <summary>
        /// Drop-in for <c>GenSight.LineOfSight</c> inside Large Pawns' two cover postfixes.
        /// Public because the rewritten foreign method has to call it.
        /// </summary>
        public static bool LineOfSight(IntVec3 start, IntVec3 end, Map map, bool skipFirstCell,
            Func<IntVec3, bool> validator, int halfXOffset, int halfZOffset)
        {
            try
            {
                if (ABCombatCover.TryCrossShooter(start, map, out IntVec3 real))
                {
                    crossAnswered++;
                    return CrossLevelSight(map, real, end);
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "Large Pawns cross-level cover sight");
            }
            return GenSight.LineOfSight(start, end, map, skipFirstCell, validator, halfXOffset,
                halfZOffset);
        }

        /// <summary>
        /// Can the shooter at <paramref name="real"/> put a round on <paramref name="cell"/>
        /// on another level? Its own cell first, then its lean-out cells, exactly the order
        /// the verb's own shot uses (ABCombatV2.SolveWithLeaning) - a pawn at a battlement
        /// gap that can only shoot by leaning would otherwise read every cell of a big target
        /// as covered. Range is not Large Pawns' question and not ours here: the verb has
        /// already decided the shot is in range. Sight only.
        ///
        /// CoverUtility carries no verb, so a turret here is offered a pawn's lean cells too.
        /// Turrets rarely stand against a wall end, and the only effect is a slightly lower
        /// cover reading for a big pawn from such a turret.
        ///
        /// Known residual (review 66): a MULTI-CELL caster is asked from its Position only,
        /// while the verb's shot tries every occupied cell. A 2x2 turret whose only line to
        /// the other level runs from a non-Position cell still reads a big pawn as fully
        /// covered. Fix if it is ever reported: look up the building at <c>real</c> and try
        /// its OccupiedRect the way SolveWithLeaning does.
        /// </summary>
        private static bool CrossLevelSight(Map map, IntVec3 real, IntVec3 cell)
        {
            if (ABShaft.TrySolve(map, real, cell, float.MaxValue, 0f, false,
                    out ABShotSolution _))
            {
                return true;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return false;
            }
            int band = bands.BandOf(real);
            if (tmpLean == null)
            {
                tmpLean = new List<IntVec3>();
            }
            ABCombatV2.LeanCells(real, bands.Translate(cell, band), map, tmpLean);
            for (int i = 0; i < tmpLean.Count; i++)
            {
                IntVec3 src = tmpLean[i];
                if (src == real || !src.InBounds(map) || bands.BandOf(src) != band
                    || bands.InGutter(src))
                {
                    continue;
                }
                if (ABShaft.TrySolve(map, src, cell, float.MaxValue, 0f, false,
                        out ABShotSolution _))
                {
                    return true;
                }
            }
            return false;
        }

        internal static IEnumerable<CodeInstruction> Rewrite(
            IEnumerable<CodeInstruction> instructions, string where)
        {
            MethodInfo ours = AccessTools.Method(typeof(LargePawnsCompat), nameof(LineOfSight));
            List<CodeInstruction> code = new List<CodeInstruction>(instructions);
            int swapped = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if ((code[i].opcode == OpCodes.Call || code[i].opcode == OpCodes.Callvirt)
                    && (code[i].operand as MethodInfo) == VanillaLos)
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = ours;
                    swapped++;
                }
            }
            if (swapped == 0)
            {
                Log.WarningOnce(ABLog.Tag + " Large Pawns bridge found no line-of-sight test to"
                    + " correct in " + where + "; large pawns shot from another level may read as"
                    + " fully covered.", 0x2B10E1 ^ where.GetHashCode());
            }
            else
            {
                ABLog.Dev("Large Pawns bridge rewrote " + swapped + " line-of-sight test(s) in "
                    + where + ".");
            }
            return code;
        }
    }

    [HarmonyPatch]
    public static class Patch_LargePawns_ABCrossLevelBlockChance
    {
        private static MethodBase TargetMethod()
        {
            return LargePawnsCompat.PostfixOf(LargePawnsCompat.OverallType);
        }

        private static bool Prepare()
        {
            return LargePawnsCompat.Active && LargePawnsCompat.VanillaLos != null
                && TargetMethod() != null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return LargePawnsCompat.Rewrite(instructions, "the overall block chance postfix");
        }
    }

    [HarmonyPatch]
    public static class Patch_LargePawns_ABCrossLevelCoverGivers
    {
        private static MethodBase TargetMethod()
        {
            return LargePawnsCompat.PostfixOf(LargePawnsCompat.GiversType);
        }

        private static bool Prepare()
        {
            return LargePawnsCompat.Active && LargePawnsCompat.VanillaLos != null
                && TargetMethod() != null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return LargePawnsCompat.Rewrite(instructions, "the cover list postfix");
        }
    }
}
