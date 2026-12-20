using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// GIDDY-UP 2, AUTO-MOUNT: stop a colonist walking the length of the colony to fetch a
    /// horse for a job that is up one flight of stairs.
    ///
    /// Giddy-Up's "ride and roll" module decides, at every job assignment, whether the trip
    /// the pawn is about to make is long enough to be worth mounting for. The whole decision
    /// rests on ONE straight line:
    ///
    ///     pawnTargetDistance = pawn.Position.DistanceTo(firstTarget)
    ///     ...
    ///     if (pawnTargetDistance + firstToSecondTargetDistance > Settings.minAutoMountDistance)
    ///
    /// That is §1's slicing rule again, in a mod nobody had checked. Bands PARTITION z, so a
    /// workbench one level up at the same (x,z) is a whole Slot away by that line - 80 to 130
    /// cells depending on the layout, against a default threshold of 120. A stockpile twenty
    /// cells from the stairs therefore reads as a cross-colony expedition, the auto-mount
    /// fires, and the pawn walks off to find an animal. It is worse than a wasted trip: the
    /// same inflated number goes on into GetBestAnimal, where
    ///
    ///     timeNormalWalking = (pawnTargetDistance + firstToSecondTargetDistance) / walkSpeed
    ///
    /// is the bar every candidate mount has to beat, so a bar set a Slot too high is cleared
    /// by almost any animal, however far away - and the animals are themselves ranked by
    /// `pawn.Position.DistanceTo(animal.Position)`, which adds another Slot to every animal
    /// that happens to be on a different level. The reported symptom, a pawn crossing the map
    /// to collect a mount and ride it to a staircase, is all three of those at once.
    ///
    /// THE FIX IS TO CORRECT THE MEASUREMENT, NOT TO VETO THE DECISION. Every number
    /// Giddy-Up derives is downstream of `IntVec3Utility.DistanceTo`, so the two methods that
    /// matter get a transpiler that swaps that one call for <see cref="Walk"/> - vanilla's
    /// straight line when both cells are on the same level (Giddy-Up's own arithmetic is
    /// right there and is left bit-for-bit alone), and the planner's walk estimate to the
    /// stairs, across, and on when they are not. Giddy-Up's threshold, its worth-it
    /// comparison, its animal ranking and its "mount is too close to the target to bother"
    /// guard then all come out right without any of them knowing that levels exist, and a
    /// flat map never enters this code at all.
    ///
    /// ⚠ THE SCOPE IS WHAT MAKES A 2-ARGUMENT SUBSTITUTION POSSIBLE. `DistanceTo` takes two
    /// cells and no map, and the walk estimate needs both a map and the pawn (forbidden doors
    /// are per-pawn). A prefix on TryAutoMount parks them, a finalizer clears them, and
    /// <see cref="Walk"/> outside that bracket is vanilla's line verbatim - so the swapped
    /// call is inert if it is ever reached from anywhere else. GetBestAnimal is private and
    /// called from exactly one place, TryAutoMount, so the bracket covers it too.
    ///
    /// ⚠ NO GIDDY-UP TYPE APPEARS IN ANY SIGNATURE (project law, and what lets this compile
    /// and load without Giddy-Up installed). Both members are resolved by reflection and
    /// shape-validated - name, parameter count, and the parameter types we actually depend
    /// on - and the transpiler counts its own substitutions. If a future Giddy-Up renames or
    /// restructures either method the bridge goes inert with one warning naming the symptom,
    /// instead of silently doing nothing or throwing on a per-job path.
    ///
    /// Verified against Giddy-Up 2 "Continued" (MemeGoddess.GiddyUp) and Giddy-Up 2 "Forked"
    /// (Owlchemist.GiddyUp), both modVersion 2.2.5: identical shape, same assembly name
    /// (GiddyUpCore), same `GiddyUp.MountUtility` type, same call sites. Whichever is loaded
    /// is the one found.
    ///
    /// NOT PATCHED, AND WHY:
    ///   * The mount itself never has to cross anything. JobDriver_Mounted's movement toil is
    ///     `pawn.Position = Rider.Position` every tick, so when the transit system carries the
    ///     rider through a staircase the animal is on the far side on the next tick for free.
    ///   * FindPlaceToDismount's `parkLoc.DistanceTo(riderDestination) > autoHitchDistance`
    ///     reads long across levels, which pushes it into its own "auto" hitch search around
    ///     the destination - the same answer it would reach anyway, and its search radius tops
    ///     out at 35 cells, which is inside a band.
    ///   * The dismount-spot and pen pickers rank by raw line, which across levels means they
    ///     prefer a spot on the pawn's own level. That is the right preference for the wrong
    ///     reason and costs nothing.
    /// </summary>
    internal static class GiddyUpCompat
    {
        /// <summary>The call Giddy-Up compiles: `IntVec3Utility.DistanceTo(IntVec3, IntVec3)`,
        /// the extension method behind `a.DistanceTo(b)`.</summary>
        private static readonly MethodInfo StraightLine =
            AccessTools.Method(typeof(IntVec3Utility), nameof(IntVec3Utility.DistanceTo),
                new[] { typeof(IntVec3), typeof(IntVec3) });

        private static readonly MethodInfo WalkLine =
            AccessTools.Method(typeof(GiddyUpCompat), nameof(Walk));

        private static bool resolved;

        private static Type mountUtility;

        private static MethodInfo tryAutoMount;

        private static MethodInfo getBestAnimal;

        /// <summary>Set by any unexpected throw on the measurement path. The bridge stands
        /// down for the session rather than throwing once per job assignment for the rest of
        /// the game; Giddy-Up then behaves exactly as it does without us.</summary>
        private static bool broken;

        // --- scope ------------------------------------------------------------------------
        private static Map scopeMap;

        private static Pawn scopePawn;

        private static int depth;

        /// <summary>Per-scope memo. GetBestAnimal measures the same pair more than once (the
        /// ranking loop and then the logging block), and several candidate animals usually
        /// share a destination island, so this collapses a planner run per measurement into
        /// one per distinct pair. Cleared when the bracket closes - island membership changes
        /// with forbidden doors and must never be remembered across job assignments.</summary>
        private static readonly Dictionary<long, float> trips = new Dictionary<long, float>(64);

        private static int scopeRetargets;

        internal static int totalRetargets;

        internal static bool Present
        {
            get
            {
                Resolve();
                return mountUtility != null;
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
                mountUtility = AccessTools.TypeByName("GiddyUp.MountUtility");
                if (mountUtility == null)
                {
                    return; // Giddy-Up absent: stay inert, log nothing (ghost-warning rule)
                }
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(mountUtility))
                {
                    ParameterInfo[] p = m.GetParameters();
                    if (m.Name == "TryAutoMount" && p.Length == 3
                        && p[0].ParameterType == typeof(Pawn))
                    {
                        tryAutoMount = m;
                    }
                    else if (m.Name == "GetBestAnimal" && p.Length == 7
                        && p[0].ParameterType == typeof(Pawn)
                        && p[2].ParameterType == typeof(IntVec3)
                        && p[3].ParameterType == typeof(IntVec3)
                        && p[4].ParameterType == typeof(float)
                        && p[5].ParameterType == typeof(float))
                    {
                        getBestAnimal = m;
                    }
                }
                if (tryAutoMount == null)
                {
                    // The load-bearing one. Without it there is no scope, so the GetBestAnimal
                    // rewrite would be inert anyway - say so once, because the symptom
                    // (colonists fetching mounts to climb one flight of stairs) is completely
                    // unattributable in the field.
                    Log.WarningOnce(ABLog.Tag + " Giddy-Up is loaded but MountUtility.TryAutoMount"
                        + " was not found; colonists may walk across the map to fetch a mount for"
                        + " a job that is only one level away.", 0x2B10C0);
                    mountUtility = null;
                    return;
                }
                ABLog.Dev("Giddy-Up bridge resolved (auto-mount distance"
                    + (getBestAnimal != null ? " + animal ranking" : ", ranking seam MISSING")
                    + ").");
            }
            catch (Exception e)
            {
                mountUtility = null;
                Log.WarningOnce(ABLog.Tag + " Giddy-Up bridge failed to resolve: " + e.Message,
                    0x2B10C1);
            }
        }

        internal static MethodBase TryAutoMountMethod()
        {
            Resolve();
            return tryAutoMount;
        }

        internal static MethodBase GetBestAnimalMethod()
        {
            Resolve();
            return getBestAnimal;
        }

        internal static bool CanRewrite => StraightLine != null && WalkLine != null;

        // ---------------------------------------------------------------------------------
        // The bracket
        // ---------------------------------------------------------------------------------

        /// <summary>Open a measurement scope for one auto-mount decision. Always paired with
        /// <see cref="Pop"/> from a finalizer, so an escaped exception anywhere inside
        /// Giddy-Up cannot leave a dead map parked here.</summary>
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
                ABLog.Dev("Giddy-Up: " + scopeRetargets + " cross-level measurement"
                    + (scopeRetargets == 1 ? "" : "s") + " corrected for "
                    + (scopePawn != null ? scopePawn.LabelShortCap : "?") + ".");
            }
            scopeMap = null;
            scopePawn = null;
            trips.Clear();
        }

        // ---------------------------------------------------------------------------------
        // The substitution
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Drop-in for <c>IntVec3Utility.DistanceTo</c> inside an auto-mount decision: how far
        /// the pawn actually has to WALK, counting the staircase. Vanilla's straight line
        /// outside a scope, on a flat map, and for any pair on one level - the substitution is
        /// only ever a correction, never a different opinion about a number vanilla got right.
        ///
        /// Public because a transpiler's replacement target has to be callable from the
        /// rewritten method; nothing in this assembly should call it directly.
        /// </summary>
        public static float Walk(IntVec3 a, IntVec3 b)
        {
            float raw = a.DistanceTo(b);
            Map map = scopeMap;
            if (map == null)
            {
                return raw;
            }
            long key = Key(a, b);
            if (trips.TryGetValue(key, out float cached))
            {
                return cached;
            }
            float answer = raw;
            try
            {
                // False means "same level" (raw is right) or "no route" (raw is Giddy-Up's
                // existing behaviour, which is what it had before this bridge existed).
                if (ABBandDistance.TryCrossLevel(map, scopePawn, a, b, out float walk))
                {
                    answer = walk;
                }
            }
            catch (Exception e)
            {
                broken = true;
                scopeMap = null;
                scopePawn = null;
                Log.WarningOnce(ABLog.Tag + " Giddy-Up distance bridge threw and has stood down"
                    + " for this session; auto-mount will measure in straight lines again: "
                    + e.Message, 0x2B10C2);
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
        /// Swap every `DistanceTo` in one Giddy-Up method for the walk estimate. Only the call
        /// OPERAND changes, so labels, exception blocks and any other mod's transpiler output
        /// survive untouched.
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
                    && (ci.operand as MethodInfo) == StraightLine)
                {
                    ci.operand = WalkLine;
                    swapped++;
                }
            }
            if (swapped == 0)
            {
                Log.WarningOnce(ABLog.Tag + " Giddy-Up bridge found no distance calls to correct"
                    + " in " + where + "; colonists may fetch a mount for a job one level away.",
                    0x2B10C3);
            }
            else
            {
                ABLog.Dev("Giddy-Up bridge rewrote " + swapped + " of " + expected
                    + " expected distance calls in " + where + ".");
            }
            return code;
        }
    }

    /// <summary>
    /// The decision itself: opens the measurement scope and corrects the three distances
    /// TryAutoMount derives (pawn to target, target to second target for hauls, and the
    /// chosen mount to the target).
    /// </summary>
    [HarmonyPatch]
    public static class Patch_GiddyUp_ABAutoMountDistance
    {
        private static MethodBase TargetMethod()
        {
            return GiddyUpCompat.TryAutoMountMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null && GiddyUpCompat.CanRewrite;
        }

        private static void Prefix(Pawn __0)
        {
            GiddyUpCompat.Push(__0);
        }

        /// <summary>A finalizer rather than a postfix: Giddy-Up's body calls into job and
        /// reservation code, and a scope left open would make every later `DistanceTo` in
        /// this process measure against a stale map.</summary>
        private static void Finalizer()
        {
            GiddyUpCompat.Pop();
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            return GiddyUpCompat.Rewrite(instructions, "TryAutoMount", 3);
        }
    }

    /// <summary>
    /// The animal ranking, inside the scope the patch above opens: the walk to each candidate
    /// and the ride from it to the target. Without this, an animal standing at the foot of the
    /// stairs on another level is scored a whole Slot away and always loses to one on the
    /// pawn's own level, however far across the colony that one is.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_GiddyUp_ABBestAnimalDistance
    {
        private static MethodBase TargetMethod()
        {
            return GiddyUpCompat.GetBestAnimalMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null && GiddyUpCompat.CanRewrite;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            // Two in the ranking loop, three more in the block behind Giddy-Up's own logging
            // setting. All five are the same question and all five are corrected.
            return GiddyUpCompat.Rewrite(instructions, "GetBestAnimal", 5);
        }
    }
}
