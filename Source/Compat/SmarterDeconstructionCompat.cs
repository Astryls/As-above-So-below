using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// SMARTER DECONSTRUCTION AND MINING: keep its roof scan on the level it is mining.
    ///
    /// The mod is a roof-collapse guard, not the target re-orderer its name suggests. It
    /// postfixes `JobDriver_Mine.MakeNewToils` and `JobDriver_RemoveBuilding.MakeNewToils` and
    /// prepends one Instant toil ahead of the vanilla walk. That toil works out which roof
    /// cells lose their support when the target goes, ends the current job, queues a RemoveRoof
    /// job per cell, and re-queues a fresh copy of the original job behind them.
    ///
    /// ⚠ BOTH SUPPORT SCANS ARE `FloodFiller.FloodFill`, AND FLOODFILL HAS NO PASSABILITY OF
    /// ITS OWN. The only gate is the caller's predicate, and theirs are pure straight-line
    /// radius plus roofedness:
    ///
    ///     !x.InHorDistOf(target.Position, 13.8f) || !x.Roofed(map)      // the roof sweep
    ///     x.InHorDistOf(building.Position, 6.9f) &amp;&amp; ... &amp;&amp; x.Roofed(map) // the support sweep
    ///
    /// The gutter between two bands is two rows plus slot rounding. Both radii step straight
    /// over it. So any mine or deconstruct order within about fourteen rows of a seam has its
    /// roof scan read the LEVEL ABOVE OR BELOW, and there are two consequences.
    ///
    /// The quiet one: an edifice on the neighbouring level is collected as a `supporter`, the
    /// roof over the real target is therefore declared supported, no pre-removal happens, and
    /// the ceiling comes down on the miner.
    ///
    /// The loud one: roof cells on the neighbouring level end up in the removal list, and the
    /// list is sorted FARTHEST FIRST -
    ///
    ///     SortByDescending(roofs, c =&gt; c.DistanceTo(target.Position))
    ///
    /// - which on this map is a ranking by "how many levels away is it". A cell a whole Slot
    /// away is the farthest thing in the list, so the bogus cross-level cell is scheduled
    /// FIRST. The pawn abandons the mining job it was given and walks off to strip an
    /// unrelated roof somewhere else in the tower. From the player's seat that is "pawns stop
    /// mining", and it is indistinguishable from a pathing bug.
    ///
    /// THE FIX IS TO STOP THE SCAN LEAVING THE LEVEL, which is all that was ever wrong: every
    /// number the mod derives is correct once the cells it derives them from are real. A
    /// postfix wraps the mod's own toil in a scope, and while that scope is open a prefix on
    /// `FloodFiller.FloodFill` composes the caller's predicate with a same-band test. Their
    /// radii, their roofedness rule, their supporter logic, their sort and their job queue are
    /// all left exactly as written.
    ///
    /// ⚠ THE SCOPE IS WHAT KEEPS THIS OFF EVERY OTHER FLOOD FILL ON THE MAP. Vanilla fills for
    /// roof collapse, room detection and terrain, and most of those would arguably also be
    /// better band-scoped - but "arguably better" is not a reason to change behaviour under
    /// every other mod in the list, and a global clamp here would be exactly that. Outside the
    /// scope the prefix is a single static field read and returns.
    ///
    /// Identifying the toil needs no guesswork about lambda names: the mod's prepended toil is
    /// the only one in the returned list whose `initAction` was compiled into ITS assembly, so
    /// that is the test. Re-enumerating the input `toils` to diff against it would be worse
    /// than guesswork - it is a spent iterator by then, and walking it again would re-run the
    /// driver's generator.
    ///
    /// ⚠ NO SMARTER DECONSTRUCTION TYPE APPEARS IN ANY SIGNATURE (project law, and what lets
    /// this compile and load without the mod installed). The target is resolved by reflection
    /// and shape-validated.
    ///
    /// Read from the shipped 1.6 assembly (Workshop 3261302741, SmartDeconstruct.dll).
    ///
    /// NOT PATCHED, AND WHY: the mod's thick-roof branch deletes the player's designation
    /// outright and says so with `SmartDeconstruct.StoppedByThickRoof`. That contains no band
    /// arithmetic and is the mod working as designed; on a tower whose lower levels sit under
    /// thick rock it will fire often, but that is a settings conversation (CancelThick, Thick,
    /// ThickResearch), not a compatibility bug. If a report quotes that message it is this
    /// path and not the seam above.
    /// </summary>
    internal static class SmarterDeconstructionCompat
    {
        private static bool resolved;

        private static MethodInfo checkForRoofs;

        private static Assembly theirs;

        /// <summary>Set by any unexpected throw on the scoped path. The bridge stands down for
        /// the session rather than throwing once per mining job for the rest of the game.</summary>
        private static bool broken;

        // --- scope ------------------------------------------------------------------------
        private static Map scopeMap;

        private static int depth;

        // Per-scope tally, so one mining job produces ONE line saying what the clamp did.
        //
        // ⚠ THE ABSENCE OF A LINE USED TO BE THE ONLY EVIDENCE THIS SEAM EXISTED. The clamp
        // bumped a counter nobody printed, so a test run could only ever show that the
        // symptom had not appeared - which is indistinguishable from a run that never went
        // near a band seam, and that is exactly how run #5 ended: bound, silent, unproven.
        // The fill count is reported even when it is zero, because "their toil ran and did no
        // flood fill at all" is the answer to "why did nothing happen" (the target does not
        // hold roof) and is otherwise invisible.
        private static int scopeFills;

        private static int scopeRejected;

        private static int scopeBand;

        private static readonly FieldInfo FillerMap = AccessTools.Field(typeof(FloodFiller), "map");

        internal static int totalFillsClamped;

        internal static int totalToilsWrapped;

        internal static bool Present
        {
            get
            {
                Resolve();
                return checkForRoofs != null;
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
                Type mod = AccessTools.TypeByName("SmartDeconstruct.SmartDeconstructMod");
                if (mod == null)
                {
                    return; // absent: stay inert, log nothing (ghost-warning rule)
                }
                foreach (MethodInfo m in AccessTools.GetDeclaredMethods(mod))
                {
                    if (m.Name != "CheckForRoofsBeforeJob")
                    {
                        continue;
                    }
                    ParameterInfo[] p = m.GetParameters();
                    if (p.Length == 2
                        && typeof(IEnumerable<Toil>).IsAssignableFrom(p[0].ParameterType)
                        && p[1].ParameterType == typeof(JobDriver)
                        && typeof(IEnumerable<Toil>).IsAssignableFrom(m.ReturnType))
                    {
                        checkForRoofs = m;
                        theirs = mod.Assembly;
                        break;
                    }
                }
                if (checkForRoofs == null)
                {
                    // Worth one line: the symptom is a pawn that drops a mining order and
                    // wanders to another level, which nobody will attribute to a roof-safety
                    // mod without being told.
                    Log.WarningOnce(ABLog.Tag + " Smarter Deconstruction and Mining is loaded"
                        + " but its roof check was not found; mining near a level seam may"
                        + " queue roof removal on the wrong level.", 0x2B10F0);
                    return;
                }
                ABLog.Dev("Smarter Deconstruction bridge resolved (roof scan band clamp).");
            }
            catch (Exception e)
            {
                checkForRoofs = null;
                theirs = null;
                Log.WarningOnce(ABLog.Tag + " Smarter Deconstruction bridge failed to resolve: "
                    + e.Message, 0x2B10F1);
            }
        }

        internal static MethodBase CheckForRoofsMethod()
        {
            Resolve();
            return checkForRoofs;
        }

        /// <summary>Was this delegate compiled into Smarter Deconstruction's assembly? That is
        /// the whole test for "this toil is theirs", and it is exact: our postfix runs on their
        /// method, so the only foreign initActions in the list are the ones they added.</summary>
        internal static bool IsTheirs(Delegate d)
        {
            Type owner = d?.Method?.DeclaringType;
            return owner != null && theirs != null && owner.Assembly == theirs;
        }

        // ---------------------------------------------------------------------------------
        // The bracket
        // ---------------------------------------------------------------------------------

        /// <summary>Run the mod's own toil body with the flood-fill clamp armed. Always
        /// finally-paired: the body ends and re-queues jobs, and a scope left parked would
        /// clamp every later flood fill in the game to a band chosen by a job that is over.</summary>
        internal static void RunScoped(Map map, Action body)
        {
            if (body == null)
            {
                return;
            }
            bool armed = false;
            bool outermost = false;
            try
            {
                if (!broken && map != null && ABBands.Banded(map))
                {
                    if (depth++ == 0)
                    {
                        scopeMap = map;
                        outermost = true;
                        scopeFills = 0;
                        scopeRejected = 0;
                        scopeBand = -1;
                    }
                    armed = true;
                }
            }
            catch
            {
                armed = false;
            }
            try
            {
                body();
            }
            finally
            {
                if (armed && --depth <= 0)
                {
                    depth = 0;
                    scopeMap = null;
                    if (outermost)
                    {
                        Report();
                    }
                }
            }
        }

        /// <summary>One line per roof scan, saying what the clamp actually did. Reported from
        /// the outermost scope only, after it closes, so a scan that ran several fills is one
        /// line rather than one per fill.</summary>
        private static void Report()
        {
            if (scopeFills == 0)
            {
                ABLog.Dev("Smarter Deconstruction: roof scan ran but did no flood fill"
                    + " (the target does not hold roof); nothing to clamp.");
                return;
            }
            ABLog.Dev("Smarter Deconstruction: roof scan clamped to band " + scopeBand + " over "
                + scopeFills + " fill(s); " + scopeRejected + " cell(s) outside that band"
                + " refused" + (scopeRejected == 0
                    ? " (the scan never reached a seam, so the clamp changed nothing)."
                    : " - without this they would have been read as this level's roof."));
        }

        // ---------------------------------------------------------------------------------
        // The clamp
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Compose the caller's pass predicate with "and on the same band as the root".
        ///
        /// Gutter rows belong to the band below them by ABBandMap's arithmetic
        /// (`BandOf` is `z / Slot`, `InGutter` is `z % Slot >= bandHeight`), so a band test on
        /// its own would still let the sweep walk into its own seam and collect a gutter
        /// edifice as a roof supporter. Both are therefore excluded: a fill may see its own
        /// level and nothing else. A fill rooted IN the gutter then passes nothing at all,
        /// which is the right answer - vanilla returns immediately when the root fails the
        /// predicate, and the mod simply finds no roof work to do.
        /// </summary>
        internal static void ClampToBand(FloodFiller filler, IntVec3 root,
            ref Predicate<IntVec3> passCheck)
        {
            Map map = scopeMap;
            if (map == null || passCheck == null)
            {
                return;
            }
            try
            {
                // The scope is opened for one pawn on one map, but confirm it anyway rather
                // than clamping a fill that belongs to some other map's filler.
                if (FillerMap != null && !ReferenceEquals(FillerMap.GetValue(filler), map))
                {
                    return;
                }
                int band = ABBands.BandOf(map, root);
                Predicate<IntVec3> inner = passCheck;
                passCheck = delegate(IntVec3 c)
                {
                    // Band test FIRST, and it short-circuits: an out-of-band cell never
                    // reaches their predicate, so the count below is free rather than costing
                    // a second evaluation to discover what would have happened.
                    if (ABBands.BandOf(map, c) != band || ABBands.InGutter(map, c))
                    {
                        scopeRejected++;
                        return false;
                    }
                    return inner(c);
                };
                scopeBand = band;
                scopeFills++;
                totalFillsClamped++;
            }
            catch (Exception e)
            {
                broken = true;
                scopeMap = null;
                depth = 0;
                Log.WarningOnce(ABLog.Tag + " Smarter Deconstruction roof-scan bridge threw and"
                    + " has stood down for this session; mining near a level seam may queue roof"
                    + " removal on the wrong level again: " + e.Message, 0x2B10F2);
            }
        }
    }

    /// <summary>
    /// Wraps the mod's prepended toil so its roof scan runs inside a band scope. The wrap is
    /// applied at MakeNewToils time and costs nothing on a flat map, where it is skipped
    /// outright.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_SmartDecon_ABScopeRoofScan
    {
        private static MethodBase TargetMethod()
        {
            return SmarterDeconstructionCompat.CheckForRoofsMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        /// <summary>`__1` is the JobDriver. Materialising the result is safe and is what the
        /// driver does with it anyway; the lazy sequence is consumed exactly once either way.</summary>
        private static void Postfix(ref IEnumerable<Toil> __result, JobDriver __1)
        {
            if (__result == null)
            {
                return;
            }
            Pawn pawn = __1 != null ? __1.pawn : null;
            Map map = pawn != null ? pawn.Map : null;
            if (map == null || !ABBands.Banded(map))
            {
                return; // flat map: leave the sequence untouched, lazy and unallocated
            }
            List<Toil> list = new List<Toil>(__result);
            int wrapped = 0;
            for (int i = 0; i < list.Count; i++)
            {
                Toil t = list[i];
                Action init = t != null ? t.initAction : null;
                if (init == null || !SmarterDeconstructionCompat.IsTheirs(init))
                {
                    continue;
                }
                Action body = init;
                Map scoped = map;
                t.initAction = delegate
                {
                    SmarterDeconstructionCompat.RunScoped(scoped, body);
                };
                wrapped++;
            }
            if (wrapped > 0)
            {
                SmarterDeconstructionCompat.totalToilsWrapped += wrapped;
            }
            __result = list;
        }
    }

    /// <summary>
    /// The clamp itself. All four `FloodFill` overloads forward to this one and pass
    /// `passCheck` straight through, so rewriting the argument here covers every caller.
    ///
    /// `Prepare` keeps the patch off the method entirely when Smarter Deconstruction is not
    /// installed, so a player without it never pays for this at all; with it installed and no
    /// scope open the prefix is one static field read.
    /// </summary>
    [HarmonyPatch(typeof(FloodFiller), nameof(FloodFiller.FloodFill), new[]
    {
        typeof(IntVec3), typeof(Predicate<IntVec3>), typeof(Func<IntVec3, int, bool>),
        typeof(int), typeof(bool), typeof(IEnumerable<IntVec3>)
    })]
    public static class Patch_FloodFiller_ABSmartDeconBand
    {
        private static bool Prepare()
        {
            return SmarterDeconstructionCompat.Present;
        }

        private static void Prefix(FloodFiller __instance, IntVec3 root,
            ref Predicate<IntVec3> passCheck)
        {
            SmarterDeconstructionCompat.ClampToBand(__instance, root, ref passCheck);
        }
    }
}
