using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// COMMON SENSE, "HAULING OVER BILLS": stop a colonist finding something nearer to do
    /// every single time it is asked to walk up a flight of stairs to a workbench.
    ///
    /// Common Sense prefixes `Pawn_JobTracker.StartJob`, and when the job about to start is
    /// DoBill it offers the pawn a hauling job instead, on the theory that an ingredient you
    /// pass on the way is an ingredient you may as well carry. The whole offer turns on two
    /// straight lines:
    ///
    ///     num = pawn.Position.DistanceToSquared(billJob.targetA.Cell)      // to the bench
    ///     ...
    ///     if (haulJob != null &amp;&amp; pawn.Position.DistanceToSquared(haulJob.targetB.Cell) &lt; num)
    ///         return haulJob;
    ///
    /// That is the slicing rule again. Bands partition z, so a bench one level up is a whole
    /// Slot away by that line - `num` is at least 192 squared, 36864, before the bench's own
    /// offset is counted. Every haul destination on the pawn's own level is nearer than that,
    /// so the test passes for the first ingredient it looks at and the haul is returned.
    ///
    /// ⚠ AND IT DOES NOT SETTLE. The pawn finishes the haul, the think tree hands it the bill
    /// again, StartJob runs again, the same arithmetic gives the same answer and it is sent
    /// hauling again. A bill on another level is not delayed by this, it is DISPLACED, for as
    /// long as there is anything at all left to haul. That is the reported "pawns avoid tasks
    /// on other z-levels", and it is why the symptom reads as the pawn refusing the level
    /// rather than as one odd detour.
    ///
    /// The room gate above it does not save us either. It is
    ///
    ///     flag || RegionAndRoomQuery.GetRoom(item.Thing) != room
    ///
    /// where `room` is the bench's room, and rooms never merge across bands (portal districts
    /// are rejected by ShouldBeInTheSameRoom), so the right-hand side is true for every
    /// candidate on any other level and every ingredient is eligible.
    ///
    /// THE FIX IS TO CORRECT THE MEASUREMENT, NOT TO VETO THE DECISION - the Giddy-Up bridge
    /// is the template and this is the same shape. A prefix parks the map and the pawn, a
    /// transpiler swaps the two `IntVec3Utility.DistanceToSquared` calls for
    /// <see cref="WalkSquared"/>, and a finalizer clears the scope. Common Sense's comparison,
    /// its ordering and its "is it worth it" premise then all hold, measured against the trip
    /// the pawn will actually make. When both cells are on one level the answer is vanilla's
    /// own number, bit for bit, so a flat map never enters this code and a same-level bill
    /// behaves exactly as Common Sense intends.
    ///
    /// ⚠ NO COMMON SENSE TYPE APPEARS IN ANY SIGNATURE (project law, and what lets this
    /// compile and load without Common Sense installed). The target is resolved by reflection
    /// and shape-validated, and the transpiler counts its own substitutions, because a
    /// transpiler that matches nothing looks exactly like one that worked.
    ///
    /// ⚠ AUDIT THE SHIPPED ASSEMBLY, NOT THE REPOSITORY. avilmask/RimWorld_CommonSense's
    /// indexed ref is a 1.4-unstable branch whose newest source folder is CommonSense14; the
    /// mod ships a separate 1.6 assembly. The two disagree. This bridge was read from
    /// 1561769193/1.6/Assemblies/CommonSense.dll.
    ///
    /// NOT PATCHED, AND WHY:
    ///   * Cleaning_Opportunity's `calculate_full_path` branch calls `map.pathFinder.FindPathNow`
    ///     three times. Our own PathFinder guard answers a cross-band pair with the not-found
    ///     singleton, so the method returns null and simply declines to add an opportunistic
    ///     clean. Declining is the correct answer there and it costs no A*.
    ///   * Its straight-line branch can skip a clean it would have taken. Cosmetic: the real
    ///     job is enqueued either way, so this can never stall a pawn.
    ///   * JobDriver_Goto's "safe wander" replacement asks FindPathNow and falls back to a
    ///     plain StartPath when the path is not found, which the transit system then segments.
    ///     Correct on a planet map. On an ORBITAL banded map its `num4 == -1` branch rewrites
    ///     the destination to the pawn's own cell, which would read as a pawn standing still;
    ///     not reproduced, recorded here so the next person recognises it.
    ///   * Utility's nearest-neighbour queue sorts rank a job's own target queue by straight
    ///     line. Across bands that is a poor order, not a stall, and the queue is walked to
    ///     completion regardless.
    /// </summary>
    internal static class CommonSenseCompat
    {
        /// <summary>The call Common Sense compiles: `IntVec3Utility.DistanceToSquared`, the
        /// extension method behind `a.DistanceToSquared(b)`. Returns int, as does our
        /// replacement, so the swap is operand-only and the stack shape is unchanged.</summary>
        private static readonly MethodInfo StraightLineSquared =
            AccessTools.Method(typeof(IntVec3Utility), nameof(IntVec3Utility.DistanceToSquared),
                new[] { typeof(IntVec3), typeof(IntVec3) });

        private static readonly MethodInfo WalkLineSquared =
            AccessTools.Method(typeof(CommonSenseCompat), nameof(WalkSquared));

        private static bool resolved;

        private static MethodInfo haulingOpportunity;

        /// <summary>Set by any unexpected throw on the measurement path. The bridge stands
        /// down for the session rather than throwing once per job start for the rest of the
        /// game; Common Sense then behaves exactly as it does without us.</summary>
        private static bool broken;

        // --- scope ------------------------------------------------------------------------
        private static Map scopeMap;

        private static Pawn scopePawn;

        private static int depth;

        /// <summary>Per-scope memo. The bench distance is measured once but every candidate
        /// ingredient asks about a destination, and a run of them usually share an island, so
        /// this collapses a planner run per measurement into one per distinct pair. Cleared
        /// when the bracket closes: island membership changes with forbidden doors and must
        /// never be remembered across job starts.</summary>
        private static readonly Dictionary<long, int> trips = new Dictionary<long, int>(32);

        private static int scopeRetargets;

        internal static int totalRetargets;

        internal static bool Present
        {
            get
            {
                Resolve();
                return haulingOpportunity != null;
            }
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
                Type opportunistic = AccessTools.TypeByName("CommonSense.OpportunisticTasks");
                if (opportunistic == null)
                {
                    return; // Common Sense absent: stay inert, log nothing (ghost-warning rule)
                }
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(opportunistic))
                {
                    if (m.Name != "Hauling_Opportunity")
                    {
                        continue;
                    }
                    ParameterInfo[] p = m.GetParameters();
                    if (p.Length == 2 && p[0].ParameterType == typeof(Job)
                        && p[1].ParameterType == typeof(Pawn) && m.ReturnType == typeof(Job))
                    {
                        haulingOpportunity = m;
                        break;
                    }
                }
                if (haulingOpportunity == null)
                {
                    // Worth one line. The symptom - colonists that will haul all day rather
                    // than walk upstairs to a bench - is completely unattributable in the
                    // field, and a player who has it will never guess which of their mods
                    // is measuring the staircase wrong.
                    Log.WarningOnce(ABLog.Tag + " Common Sense is loaded but"
                        + " OpportunisticTasks.Hauling_Opportunity was not found; colonists may"
                        + " keep choosing hauling over a bill that is on another level.",
                        0x2B10D0);
                    return;
                }
                ABLog.Dev("Common Sense bridge resolved (hauling-over-bills distance).");
            }
            catch (Exception e)
            {
                haulingOpportunity = null;
                Log.WarningOnce(ABLog.Tag + " Common Sense bridge failed to resolve: " + e.Message,
                    0x2B10D1);
            }
        }

        internal static MethodBase HaulingOpportunityMethod()
        {
            Resolve();
            return haulingOpportunity;
        }

        internal static bool CanRewrite => StraightLineSquared != null && WalkLineSquared != null;

        // ---------------------------------------------------------------------------------
        // The bracket
        // ---------------------------------------------------------------------------------

        /// <summary>Open a measurement scope for one hauling-over-bills decision. Always
        /// paired with <see cref="Pop"/> from a finalizer: the body calls straight into
        /// vanilla's hauling WorkGiver, and a scope left open would make every later
        /// substituted call in this process measure against a stale map.</summary>
        internal static void Push(Pawn pawn)
        {
            if (depth++ > 0)
            {
                return; // never nested in practice; if it ever is, the outer scope owns it
            }
            trips.Clear();
            scopeRetargets = 0;
            scopeMap = null;
            scopePawn = null;
            if (broken || pawn == null)
            {
                return;
            }
            Map map = pawn.Map;
            if (map == null || !ABBands.Banded(map) || ABWormhole.PairCount(map) == 0)
            {
                return; // flat map, or a banded one with no stairs built yet
            }
            scopeMap = map;
            scopePawn = pawn;
        }

        internal static void Pop()
        {
            if (depth == 0)
            {
                return;
            }
            if (--depth > 0)
            {
                return;
            }
            if (scopeRetargets > 0)
            {
                ABLog.Dev("Common Sense: " + scopeRetargets + " cross-level measurement"
                    + (scopeRetargets == 1 ? "" : "s") + " corrected for "
                    + (scopePawn != null ? scopePawn.LabelShortCap : "?")
                    + " (hauling vs bill).");
            }
            scopeMap = null;
            scopePawn = null;
            trips.Clear();
        }

        // ---------------------------------------------------------------------------------
        // The substitution
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Drop-in for <c>IntVec3Utility.DistanceToSquared</c> inside a hauling-over-bills
        /// decision: the SQUARE of how far the pawn actually has to walk, counting the
        /// staircase. Vanilla's own number outside a scope, on a flat map, and for any pair on
        /// one level - the substitution is only ever a correction, never a different opinion
        /// about a number vanilla got right.
        ///
        /// Squared, because that is what the call it replaces returns and both sides of Common
        /// Sense's comparison go through it. Comparing squares is order-preserving for
        /// non-negative lengths, so the decision is unchanged in every case where the straight
        /// line was already right.
        ///
        /// Public because a transpiler's replacement target has to be callable from the
        /// rewritten method; nothing in this assembly should call it directly.
        /// </summary>
        public static int WalkSquared(IntVec3 a, IntVec3 b)
        {
            int raw = a.DistanceToSquared(b);
            Map map = scopeMap;
            if (map == null)
            {
                return raw;
            }
            long key = Key(a, b);
            if (trips.TryGetValue(key, out int cached))
            {
                return cached;
            }
            int answer = raw;
            try
            {
                // False means "same level" (raw is right) or "no route" (raw is Common Sense's
                // existing behaviour, which is what it had before this bridge existed).
                if (ABBandDistance.TryCrossLevel(map, scopePawn, a, b, out float walk))
                {
                    // Clamped rather than cast bare: a pathological estimate must not wrap the
                    // int and turn a far bench into the nearest thing on the map.
                    float sq = walk * walk;
                    answer = sq >= int.MaxValue ? int.MaxValue : Mathf.RoundToInt(sq);
                }
            }
            catch (Exception e)
            {
                broken = true;
                scopeMap = null;
                scopePawn = null;
                Log.WarningOnce(ABLog.Tag + " Common Sense distance bridge threw and has stood"
                    + " down for this session; hauling-over-bills will measure in straight lines"
                    + " again: " + e.Message, 0x2B10D2);
                return raw;
            }
            trips[key] = answer;
            if (answer != raw)
            {
                scopeRetargets++;
                totalRetargets++;
            }
            return answer;
        }

        /// <summary>Both cells packed into one long. Map coordinates are non-negative and far
        /// inside 16 bits even on the tallest legal stack, so this is exact, not a hash.</summary>
        private static long Key(IntVec3 a, IntVec3 b)
        {
            return ((long)(ushort)a.x << 48) | ((long)(ushort)a.z << 32)
                | ((long)(ushort)b.x << 16) | (ushort)b.z;
        }

        /// <summary>
        /// Swap every squared-distance call in one Common Sense method for the walk estimate.
        /// Only the call OPERAND changes, so labels, exception blocks and any other mod's
        /// transpiler output survive untouched.
        ///
        /// The count is checked because a transpiler that matches nothing is the one failure
        /// mode that looks exactly like success: the patch reports as applied, the mod loads
        /// clean, and the bug is still there.
        /// </summary>
        internal static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> input,
            string where, int expected)
        {
            List<CodeInstruction> code = new List<CodeInstruction>(input);
            int swapped = 0;
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction ci = code[i];
                if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt)
                    && (ci.operand as MethodInfo) == StraightLineSquared)
                {
                    ci.operand = WalkLineSquared;
                    swapped++;
                }
            }
            if (swapped == 0)
            {
                Log.WarningOnce(ABLog.Tag + " Common Sense bridge found no distance calls to"
                    + " correct in " + where + "; colonists may keep choosing hauling over a"
                    + " bill that is on another level.", 0x2B10D3);
            }
            else
            {
                ABLog.Dev("Common Sense bridge rewrote " + swapped + " of " + expected
                    + " expected distance calls in " + where + ".");
            }
            return code;
        }
    }

    /// <summary>
    /// The decision itself: opens the measurement scope and corrects the two distances
    /// Hauling_Opportunity compares - the pawn to the workbench, and the pawn to each
    /// candidate haul destination.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CommonSense_ABHaulOverBillDistance
    {
        private static MethodBase TargetMethod()
        {
            return CommonSenseCompat.HaulingOpportunityMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null && CommonSenseCompat.CanRewrite;
        }

        /// <summary>`__1` rather than a named parameter: the target is private, so its
        /// parameter names are not part of anything Common Sense promises to keep.</summary>
        private static void Prefix(Pawn __1)
        {
            CommonSenseCompat.Push(__1);
        }

        /// <summary>A finalizer rather than a postfix. The body calls the hauling WorkGiver's
        /// JobOnThing, which reaches reservation and storage code that can throw; a scope left
        /// parked there would mis-measure every later decision in the process.</summary>
        private static void Finalizer()
        {
            CommonSenseCompat.Pop();
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return CommonSenseCompat.Rewrite(instructions, "Hauling_Opportunity", 2);
        }
    }
}
