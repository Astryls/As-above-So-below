using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// COMBAT EXTENDED'S HUNT DRIVER MEASURES ITS HUNTING RANGE AS A STRAIGHT LINE (card #1045).
    ///
    /// Reported as a hard crash: the game froze and closed a few seconds later with nothing in
    /// Player.log, Windows Event 1000 in ntdll (0xc0000005). A minidump from the player's
    /// machine put it on the main thread at 3,717 frames deep: a hunter with a ranged weapon
    /// had just taken a Hunt job on an animal on another level.
    ///
    /// CE replaces the Hunt driver with its own (<c>CombatExtended.JobDriver_Hunt</c>, via its
    /// JobDef patch). After the goto-cast-position toil it runs
    ///
    ///     moveIfCannotHit = Toils_Jump.JumpIf(gotoCastPos, () =>
    ///         pawn.Position.DistanceTo(Victim.Position) > GetOptimalHuntRange(pawn, Victim)
    ///         || !verb.CanHitTarget(Victim));
    ///
    /// and the first clause is the raw map distance, at least one Slot across bands, so it is
    /// ALWAYS true for a victim on another level. Our cast position search, asked with
    /// maxRangeFromTarget = that same hunting range, measures it band-local (the target
    /// carried onto the hunter's level) and correctly answers "stand here" when the hunter is
    /// in range and has a shot. CE then calls StartPath on the hunter's own cell, vanilla
    /// arrives synchronously, the next toil is moveIfCannotHit, the raw test fails, and it
    /// jumps back to the search, all on one stack without the tick advancing. About 370 loops
    /// later the stack overflows and Mono's recovery faults inside ntdll before the exception
    /// can be logged.
    ///
    /// The fix corrects CE's MEASUREMENT rather than vetoing its decision (the Giddy-Up
    /// template): the single <c>IntVec3Utility.DistanceTo</c> in that lambda becomes
    /// <see cref="HuntDistance"/>, which answers vanilla's straight line for a same-level pair
    /// and, across levels, the horizontal distance to the victim carried onto the hunter's
    /// level: exactly what our cast position search measured, so the two can no longer
    /// disagree. CE's range, its optimal-range curve and its CanHitTarget test all stay CE's.
    /// ABCombatPosition.StandStillLoopTrips is the net under any other driver of this shape.
    ///
    /// Only this driver: a search of the installed CE assembly (16.7.3) for
    /// TryFindCastPosition finds JobDriver_Hunt alone.
    ///
    /// The lambda is located by SHAPE, like Smarter Construction's: an instance method on the
    /// driver or one of its nested closure types, no parameters, returning bool, whose body
    /// calls both <c>GetOptimalHuntRange</c> and <c>IntVec3Utility.DistanceTo</c>. The
    /// transpiler loads the closure instance (<c>ldarg.0</c>) as a third argument so the helper
    /// can reach the hunter and its map; a two-cell DistanceTo has neither.
    ///
    /// No CE type appears in any signature here; every member is resolved by reflection.
    /// </summary>
    public static class ABCEHuntCompat
    {
        private static bool resolved;

        private static MethodInfo rangeLambda;

        private static bool broken;

        /// <summary>Set when the transpiler found the call it replaces.</summary>
        internal static bool armed;

        /// <summary>Cross-level hunt range checks answered band-local.</summary>
        public static int huntDistancesLocalized;

        private static readonly MethodInfo StraightLine = AccessTools.Method(
            typeof(IntVec3Utility), nameof(IntVec3Utility.DistanceTo),
            new[] { typeof(IntVec3), typeof(IntVec3) });

        private static readonly MethodInfo BandLocalLine = AccessTools.Method(
            typeof(ABCEHuntCompat), nameof(HuntDistance));

        /// <summary>Closure type -> its field holding the driver, for a lambda the compiler put
        /// on a display class instead of on the driver itself. Null value = none found.</summary>
        private static readonly Dictionary<Type, FieldInfo> driverFields =
            new Dictionary<Type, FieldInfo>();

        internal static MethodInfo RangeLambda()
        {
            Resolve();
            return rangeLambda;
        }

        public static string CounterReport()
        {
            Resolve();
            if (rangeLambda == null)
            {
                return ABCECompat.Active
                    ? "CE hunt: ⚠ range check NOT FOUND (cross-level hunts rely on the loop guard)"
                    : "CE hunt: not loaded";
            }
            return "CE hunt: rangeChecksLocalized=" + huntDistancesLocalized
                + (armed ? "" : " | ⚠ range check NOT ARMED")
                + (broken ? " | ⚠ stood down after a throw" : "");
        }

        private static void Resolve()
        {
            if (resolved)
            {
                return;
            }
            resolved = true;
            try
            {
                Type driver = AccessTools.TypeByName("CombatExtended.JobDriver_Hunt");
                if (driver == null)
                {
                    return;
                }
                MethodInfo optimal = AccessTools.Method(driver, "GetOptimalHuntRange",
                    new[] { typeof(Pawn), typeof(Pawn) });
                if (optimal == null || StraightLine == null)
                {
                    Log.WarningOnce(ABLog.Tag + " Combat Extended is loaded but its hunt"
                        + " driver has no GetOptimalHuntRange(Pawn, Pawn); cross-level hunts"
                        + " are left to CE's own range check.", 0x2B10F6);
                    return;
                }
                rangeLambda = FindRangeLambda(driver, optimal, 0);
                if (rangeLambda == null)
                {
                    Log.WarningOnce(ABLog.Tag + " Combat Extended's hunt driver has no range"
                        + " check of the expected shape; cross-level hunts are left to CE's own"
                        + " range check and the cast position loop guard.", 0x2B10F6);
                }
            }
            catch (Exception e)
            {
                rangeLambda = null;
                Log.WarningOnce(ABLog.Tag + " Combat Extended hunt bridge failed to resolve: "
                    + e.Message, 0x2B10F7);
            }
        }

        private static MethodInfo FindRangeLambda(Type type, MethodInfo optimal, int recursion)
        {
            if (type == null || recursion > 3)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(type))
            {
                if (m.IsStatic || m.IsAbstract || m.ReturnType != typeof(bool)
                    || m.GetParameters().Length != 0 || m.GetMethodBody() == null)
                {
                    continue;
                }
                bool callsOptimal = false;
                bool callsDistance = false;
                foreach (KeyValuePair<OpCode, object> ins in PatchProcessor.ReadMethodBody(m))
                {
                    if (ins.Key != OpCodes.Call && ins.Key != OpCodes.Callvirt)
                    {
                        continue;
                    }
                    MethodInfo called = ins.Value as MethodInfo;
                    if (called == optimal)
                    {
                        callsOptimal = true;
                    }
                    else if (called == StraightLine)
                    {
                        callsDistance = true;
                    }
                }
                if (callsOptimal && callsDistance)
                {
                    return m;
                }
            }
            foreach (Type nested in type.GetNestedTypes(AccessTools.all))
            {
                MethodInfo found = FindRangeLambda(nested, optimal, recursion + 1);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        /// <summary>
        /// Drop-in for <c>IntVec3Utility.DistanceTo(a, b)</c> inside CE's hunt range check,
        /// with the closure instance appended. Vanilla's straight line for a same-level pair,
        /// an unbanded map, or anything unexpected; across levels, the horizontal distance
        /// from <paramref name="a"/> to <paramref name="b"/> carried onto a's level.
        ///
        /// Public because the rewritten CE method has to call it.
        /// </summary>
        public static float HuntDistance(IntVec3 a, IntVec3 b, object closure)
        {
            float straight = (a - b).LengthHorizontal;
            if (broken || !ABCombatV2.Enabled)
            {
                return straight;
            }
            try
            {
                JobDriver driver = DriverOf(closure);
                Pawn hunter = driver != null ? driver.pawn : null;
                if (hunter == null || !hunter.Spawned)
                {
                    return straight;
                }
                ABBandMap bands = ABBands.CompOf(hunter.Map);
                if (bands == null || !bands.Banded)
                {
                    return straight;
                }
                int band = bands.BandOf(a);
                if (bands.BandOf(b) == band)
                {
                    return straight;
                }
                huntDistancesLocalized++;
                return (bands.Translate(b, band) - a).LengthHorizontal;
            }
            catch (Exception e)
            {
                broken = true;
                Log.WarningOnce(ABLog.Tag + " Combat Extended hunt bridge threw and has stood"
                    + " down for this session; cross-level hunts fall back to the cast position"
                    + " loop guard: " + e.GetType().Name + ": " + e.Message, 0x2B10F9);
                return straight;
            }
        }

        private static JobDriver DriverOf(object closure)
        {
            if (closure == null)
            {
                return null;
            }
            if (closure is JobDriver direct)
            {
                return direct;
            }
            Type t = closure.GetType();
            if (!driverFields.TryGetValue(t, out FieldInfo field))
            {
                field = null;
                foreach (FieldInfo f in t.GetFields(AccessTools.all))
                {
                    if (typeof(JobDriver).IsAssignableFrom(f.FieldType))
                    {
                        field = f;
                        break;
                    }
                }
                driverFields[t] = field;
            }
            return field != null ? field.GetValue(closure) as JobDriver : null;
        }

        /// <summary>Swap the DistanceTo call(s) for <see cref="HuntDistance"/>, loading the
        /// closure instance ahead of each. Labels on the call move to the inserted load so a
        /// branch to the call still sees the full argument list.</summary>
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> input)
        {
            List<CodeInstruction> code = new List<CodeInstruction>(input);
            int swapped = 0;
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction ci = code[i];
                if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt)
                    && (ci.operand as MethodInfo) == StraightLine)
                {
                    CodeInstruction self = new CodeInstruction(OpCodes.Ldarg_0);
                    self.MoveLabelsFrom(ci);
                    code.Insert(i, self);
                    i++;
                    ci.opcode = OpCodes.Call;
                    ci.operand = BandLocalLine;
                    swapped++;
                }
            }
            armed = swapped > 0;
            if (swapped == 0)
            {
                Log.WarningOnce(ABLog.Tag + " Combat Extended hunt bridge found no distance call"
                    + " to correct; cross-level hunts rely on the cast position loop guard.",
                    0x2B10FA);
            }
            else
            {
                ABLog.Dev("Combat Extended hunt bridge rewrote " + swapped
                    + " distance call(s) in the hunt range check.");
            }
            return code;
        }
    }

    /// <summary>The patch itself: see <see cref="ABCEHuntCompat"/>.</summary>
    [HarmonyPatch]
    public static class Patch_CE_HuntRange_ABBandLocal
    {
        private static MethodBase TargetMethod()
        {
            return ABCEHuntCompat.RangeLambda();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return ABCEHuntCompat.Rewrite(instructions);
        }
    }
}
