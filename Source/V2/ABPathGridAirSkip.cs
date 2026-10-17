using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Unity.Jobs;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// The path cost grid without the dead air (card #1146).
    ///
    /// 1.6/1.7's pathfinder rebuilds a per-cell cost grid (`PathGridJob`, an
    /// IJobParallelFor over every one of `NumGridCells`) once per distinct
    /// `MapGridRequest` after any `GatherData` that applied a delta, which on a working
    /// colony is most ticks with path work. On a banded map a large share of those cells
    /// are open air and gutter rows nothing can enter, and on 1.7 `[BurstCompile]` is an
    /// empty attribute, so the whole pass is plain JIT code on Waylith's workers.
    ///
    /// The rule vanilla's own job applies: `CellIsPassable` returns false, and the cell
    /// is written 10000, whenever `pathGridDirect >= 10000 && !DestroyableBuilding`, and
    /// `DestroyableBuilding` can only be true with the building or the fence bit set. So
    /// a cell whose normal AND fence-blocked costs are both >= 10000 and which has neither
    /// bit is 10000 in every grid job, for every request, whatever its traverse mode,
    /// area, avoid grid or customizer (the two cost sources are the only ones
    /// `ParameterizeGridJob` ever hands the job). Those cells are "dead". The job is
    /// rescheduled over a work plan of contiguous runs: live runs call vanilla's own
    /// `PathGridJob.Execute` per cell, dead runs are filled with 10000. The output is
    /// bit-for-bit vanilla's, which `AB2: bench path grid air skip` checks on demand.
    ///
    /// ⚠ DEAD CELLS STILL HAVE TO READ 10000. They are never entered (ConnectivitySource
    /// sets no neighbour bit into an unwalkable cell), but `PathFinderJob`'s diagonal
    /// corner test reads `IndexCost` of the two orthogonal neighbours, so a dead cell left
    /// at a pooled output's old value or at zero would let pawns cut corners past the
    /// open air. That is why dead runs are filled rather than skipped.
    ///
    /// ⚠ THE DEAD MASK IS BUILT FROM THE SNAPSHOT THE JOB READS, NEVER FROM THE LIVE MAP.
    /// It is recomputed in a GatherData postfix, for the rows the deltas GatherData is
    /// about to apply touch (or all rows when GatherData recomputes everything), straight
    /// from `normalCost`, `fenceBlockedCost`, `buildings` and `fences`. Both run on the
    /// main thread and every grid job is scheduled after a GatherData, so the mask and the
    /// sources can never disagree. Banded maps only: an unbanded map keeps vanilla's call.
    /// </summary>
    public static class ABPathGridAirSkip
    {
        public static bool Enabled = true;

        // A plan below this share of dead cells is not worth the extra items; vanilla runs.
        private const float MinDeadShare = 0.10f;

        private const int MaxLiveRun = 1024;

        private const int MaxDeadRun = 16384;

        internal static bool broken;

        internal static bool scheduleArmed;

        public static long jobsSkipped;

        public static long jobsVanilla;

        public static long jobsFast;

        public static long deadCellsFilled;

        public static long liveTicks;

        public static long deadTicks;

        // Live-cell CPU by the real job's age (its ordinal since load), split by evaluator, so
        // the report shows whether the fast evaluator's lead survives vanilla's JIT warming up.
        // Under verbose logging the first SampleJobs real jobs alternate between the two
        // evaluators (their outputs are identical) to give both columns a timeline.
        internal static readonly int[] AgeBucketStarts = { 1, 11, 51, 201, 1001 };

        private const int SampleJobs = 1000;

        internal static readonly long[] ageTicks = new long[AgeBucketStarts.Length * 2];

        internal static readonly long[] ageCells = new long[AgeBucketStarts.Length * 2];

        private static int realPlanJobs;

        internal static int AgeBucketOf(int ordinal)
        {
            int b = 0;
            while (b + 1 < AgeBucketStarts.Length && ordinal >= AgeBucketStarts[b + 1])
            {
                b++;
            }
            return b;
        }

        public static int planBuilds;

        public static int fullMaskBuilds;

        public static int rowRebuilds;

        public static int deadFlips;

        internal sealed class WorkPlan
        {
            public int cells;
            public int deadCells;
            public int[] start;
            public int[] end;
            public bool[] dead;
            public int Count => start.Length;
        }

        internal sealed class State
        {
            public bool[] dead;
            public bool[] dirtyRows;
            public bool anyDirtyRow;
            public bool full = true;
            public bool built;
            public WorkPlan plan;
        }

        private static ConditionalWeakTable<PathFinderMapData, State> states =
            new ConditionalWeakTable<PathFinderMapData, State>();

        private static readonly AccessTools.FieldRef<PathFinderMapData, Map> fMap =
            AccessTools.FieldRefAccess<PathFinderMapData, Map>("map");

        private static readonly AccessTools.FieldRef<PathFinderMapData, CostSource> fNormal =
            AccessTools.FieldRefAccess<PathFinderMapData, CostSource>("normalCost");

        private static readonly AccessTools.FieldRef<PathFinderMapData, CostSource> fFenced =
            AccessTools.FieldRefAccess<PathFinderMapData, CostSource>("fenceBlockedCost");

        private static readonly AccessTools.FieldRef<PathFinderMapData, BuildingSource> fBuildings =
            AccessTools.FieldRefAccess<PathFinderMapData, BuildingSource>("buildings");

        private static readonly AccessTools.FieldRef<PathFinderMapData, FenceSource> fFences =
            AccessTools.FieldRefAccess<PathFinderMapData, FenceSource>("fences");

        internal static readonly AccessTools.FieldRef<PathFinderMapData, int> fLastGather =
            AccessTools.FieldRefAccess<PathFinderMapData, int>("lastGatherTick");

        internal static readonly AccessTools.FieldRef<PathFinderMapData, List<IntVec3>> fCellDeltas =
            AccessTools.FieldRefAccess<PathFinderMapData, List<IntVec3>>("cellDeltas");

        internal static readonly AccessTools.FieldRef<PathFinderMapData, List<CellRect>> fRectDeltas =
            AccessTools.FieldRefAccess<PathFinderMapData, List<CellRect>>("cellRectDeltas");

        private static readonly AccessTools.FieldRef<PathFinder, Map> fFinderMap =
            AccessTools.FieldRefAccess<PathFinder, Map>("map");

        internal static Map MapOf(PathFinderMapData data) => fMap(data);

        public static void SetEnabled(bool on)
        {
            Enabled = on;
            // Deltas applied while off were never seen; start every map from a full build.
            states = new ConditionalWeakTable<PathFinderMapData, State>();
        }

        internal static State StateFor(PathFinderMapData data, bool create)
        {
            if (states.TryGetValue(data, out State s))
            {
                return s;
            }
            if (!create)
            {
                return null;
            }
            s = new State();
            states.Add(data, s);
            return s;
        }

        internal static void Fail(Exception e, string where)
        {
            broken = true;
            Log.Warning(ABLog.Tag + " path grid air skip: " + where + " failed (" + e.GetType().Name
                + ": " + e.Message + "); the path cost grid goes back to vanilla's full pass"
                + " for this session.");
        }

        internal static void MarkRows(State s, int minZ, int maxZ, int height)
        {
            if (minZ < 0)
            {
                minZ = 0;
            }
            if (maxZ >= height)
            {
                maxZ = height - 1;
            }
            for (int z = minZ; z <= maxZ; z++)
            {
                s.dirtyRows[z] = true;
            }
            if (minZ <= maxZ)
            {
                s.anyDirtyRow = true;
            }
        }

        /// <summary>Runs in the GatherData postfix, after the sources took their deltas.</summary>
        internal static void Refresh(PathFinderMapData data, State s)
        {
            Map map = fMap(data);
            int width = map.Size.x;
            int height = map.Size.z;
            int cells = map.cellIndices.NumGridCells;
            if (s.dead == null || s.dead.Length != cells)
            {
                s.dead = new bool[cells];
                s.dirtyRows = new bool[height];
                s.full = true;
            }
            var normal = fNormal(data).Data;
            var fenced = fFenced(data).Data;
            var building = fBuildings(data).Buildings;
            var fence = fFences(data).Data;
            int flips = 0;
            bool full = s.full;
            for (int z = 0; z < height; z++)
            {
                if (!full && !s.dirtyRows[z])
                {
                    continue;
                }
                s.dirtyRows[z] = false;
                rowRebuilds++;
                int row = z * width;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x;
                    bool d = normal[i] >= 10000 && fenced[i] >= 10000
                        && !building.IsSet(i) && !fence.IsSet(i);
                    if (d != s.dead[i])
                    {
                        s.dead[i] = d;
                        flips++;
                    }
                }
            }
            if (full)
            {
                fullMaskBuilds++;
            }
            s.full = false;
            s.anyDirtyRow = false;
            s.built = true;
            if (flips > 0 || s.plan == null)
            {
                deadFlips += flips;
                s.plan = null;
            }
        }

        internal static WorkPlan BuildPlan(bool[] dead)
        {
            List<int> starts = new List<int>();
            List<int> ends = new List<int>();
            List<bool> kinds = new List<bool>();
            int deadCells = 0;
            int n = dead.Length;
            int i = 0;
            while (i < n)
            {
                bool d = dead[i];
                int run = i;
                while (run < n && dead[run] == d)
                {
                    run++;
                }
                if (d)
                {
                    deadCells += run - i;
                }
                int cap = d ? MaxDeadRun : MaxLiveRun;
                for (int s = i; s < run; s += cap)
                {
                    starts.Add(s);
                    ends.Add(Math.Min(run, s + cap));
                    kinds.Add(d);
                }
                i = run;
            }
            planBuilds++;
            return new WorkPlan
            {
                cells = n,
                deadCells = deadCells,
                start = starts.ToArray(),
                end = ends.ToArray(),
                dead = kinds.ToArray(),
            };
        }

        /// <summary>The plan this map's next grid job may use, or null for vanilla's pass.</summary>
        internal static WorkPlan PlanFor(PathFinderMapData data, int cells)
        {
            State s = StateFor(data, create: false);
            // A mod patching PathGridJob gets its patched Execute on every cell, dead runs too.
            if (s == null || !s.built || s.full || s.anyDirtyRow || ABPathGridFastEval.ForeignPatched)
            {
                return null;
            }
            if (s.plan == null)
            {
                s.plan = BuildPlan(s.dead);
            }
            WorkPlan p = s.plan;
            // The fast evaluator is worth the plan on its own; the air fill alone is not.
            if (p.cells != cells || (p.deadCells < cells * MinDeadShare && !ABPathGridFastEval.Usable))
            {
                return null;
            }
            return p;
        }

        /// <summary>Stands in for `IJobParallelForExtensions.Schedule&lt;PathGridJob&gt;` inside
        /// `PathFinder.ScheduleGridJob`, with the PathFinder appended by the transpiler.</summary>
        public static JobHandle Schedule(PathGridJob job, int arrayLength, int innerloopBatchCount,
            JobHandle dependsOn, PathFinder finder)
        {
            if (Enabled && !broken && finder != null)
            {
                try
                {
                    Map map = fFinderMap(finder);
                    if (map != null && ABBands.Banded(map))
                    {
                        WorkPlan plan = PlanFor(finder.MapData, arrayLength);
                        if (plan != null && ReadsTheMaskedSources(job, finder.MapData))
                        {
                            jobsSkipped++;
                            deadCellsFilled += plan.deadCells;
                            int ordinal = ++realPlanJobs;
                            bool fast = ABPathGridFastEval.Usable;
                            if (fast && ordinal <= SampleJobs && (ordinal & 1) == 0 && ABMod.DevEnabled)
                            {
                                fast = false;
                            }
                            if (fast)
                            {
                                jobsFast++;
                            }
                            return ScheduleWithPlan(job, plan, dependsOn, fast, AgeBucketOf(ordinal));
                        }
                    }
                }
                catch (Exception e)
                {
                    Fail(e, "scheduling");
                }
            }
            jobsVanilla++;
            return job.Schedule(arrayLength, innerloopBatchCount, dependsOn);
        }

        /// <summary>
        /// The mask describes the four arrays vanilla hands the job. A mod that swaps one in
        /// a ParameterizeGridJob postfix (Turbojet Backpack gives flying pawns its own
        /// walkable grid as pathGridDirect) is asking a different question, and filling its
        /// dead runs with 10000 would overrule it. Compared by buffer address: both
        /// read-only views are blittable structs whose first field is the native buffer
        /// (NativeArray._buffer, NativeBitArray._header), checked by size once.
        /// </summary>
        internal static bool ReadsTheMaskedSources(PathGridJob job, PathFinderMapData data)
        {
            if (!layoutChecked)
            {
                layoutChecked = true;
                layoutOk = Unsafe.SizeOf<Unity.Collections.NativeBitArray.ReadOnly>() == IntPtr.Size
                    && Unsafe.SizeOf<Unity.Collections.NativeArray<int>.ReadOnly>() >= IntPtr.Size;
                if (!layoutOk)
                {
                    Log.Warning(ABLog.Tag + " path grid air skip: the NativeArray layout is not the"
                        + " one this build checks against; the cost grid keeps vanilla's full pass.");
                }
            }
            if (!layoutOk)
            {
                return false;
            }
            var direct = job.pathGridDirect;
            var normal = fNormal(data).Data;
            var fenced = fFenced(data).Data;
            IntPtr d = Unsafe.As<Unity.Collections.NativeArray<int>.ReadOnly, IntPtr>(ref direct);
            if (d != Unsafe.As<Unity.Collections.NativeArray<int>.ReadOnly, IntPtr>(ref normal)
                && d != Unsafe.As<Unity.Collections.NativeArray<int>.ReadOnly, IntPtr>(ref fenced))
            {
                foreignGridJobs++;
                return false;
            }
            var building = job.building;
            var ourBuilding = fBuildings(data).Buildings;
            var fence = job.fence;
            var ourFence = fFences(data).Data;
            if (Unsafe.As<Unity.Collections.NativeBitArray.ReadOnly, IntPtr>(ref building)
                    != Unsafe.As<Unity.Collections.NativeBitArray.ReadOnly, IntPtr>(ref ourBuilding)
                || Unsafe.As<Unity.Collections.NativeBitArray.ReadOnly, IntPtr>(ref fence)
                    != Unsafe.As<Unity.Collections.NativeBitArray.ReadOnly, IntPtr>(ref ourFence))
            {
                foreignGridJobs++;
                return false;
            }
            return true;
        }

        private static bool layoutChecked;

        private static bool layoutOk;

        public static long foreignGridJobs;

        internal static JobHandle ScheduleWithPlan(PathGridJob job, WorkPlan plan, JobHandle dependsOn, bool fast,
            int ageBucket = -1)
        {
            AirSkipGridJob wrapper = new AirSkipGridJob { inner = job, plan = plan, fast = fast, ageBucket = ageBucket };
            int batch = Math.Max(1, plan.Count / (Math.Max(1, UnityData.MaxJobWorkerCount) * 4));
            return wrapper.Schedule(plan.Count, batch, dependsOn);
        }

        public static string Report()
        {
            long jobs = jobsSkipped + jobsVanilla;
            string state = !Enabled ? "OFF (dev toggle)"
                : broken ? "BROKEN (stood down this session)"
                : !scheduleArmed ? "NOT ARMED (ScheduleGridJob transpiler found no Schedule call)"
                : "on";
            return "path grid air skip: " + state
                + "\n      grid jobs: " + jobsSkipped + " on the air-skip plan, " + jobsVanilla
                + " vanilla (unbanded map, another mod's cost arrays [" + foreignGridJobs + "], under " + (MinDeadShare * 100f).ToString("0")
                + "% dead, or mask not built)"
                + "\n      live cells by the fast evaluator: " + jobsFast + " job(s)"
                + (ABPathGridFastEval.Usable ? "" : ABPathGridFastEval.Enabled
                    ? " (STOOD DOWN: PathGridJob patched by" + ABPathGridFastEval.foreignOwners + ")"
                    : " (OFF, dev toggle)")
                + "\n      dead cells filled instead of evaluated: " + deadCellsFilled
                + (jobsSkipped > 0 ? " (" + (deadCellsFilled / jobsSkipped) + " per job)" : "")
                + "\n      worker CPU on plan jobs: live " + ABPerfStats.MsOf(liveTicks).ToString("0.00")
                + " ms, dead fill " + ABPerfStats.MsOf(deadTicks).ToString("0.00") + " ms"
                + AgeReport()
                + "\n      mask: " + fullMaskBuilds + " full build(s), " + rowRebuilds
                + " row rebuild(s), " + deadFlips + " cell flip(s), " + planBuilds + " plan build(s)"
                + (jobs == 0 ? "\n      (no grid job scheduled yet: nothing has pathed since load)" : "");
        }

        private static string AgeReport()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("\n      live ns per cell (worker CPU) by real job age, fast | vanilla Execute")
                .Append(ABMod.DevEnabled ? " (first " + SampleJobs + " jobs alternate):" : " (vanilla column only fills with verbose logging on):");
            for (int b = 0; b < AgeBucketStarts.Length; b++)
            {
                string range = AgeBucketStarts[b] + (b + 1 < AgeBucketStarts.Length ? "-" + (AgeBucketStarts[b + 1] - 1) : "+");
                sb.Append("\n        jobs ").Append(range.PadRight(9)).Append(NsPerCell(b * 2 + 1)).Append(" | ").Append(NsPerCell(b * 2));
            }
            return sb.ToString();
        }

        private static string NsPerCell(int slot)
        {
            long cells = Interlocked.Read(ref ageCells[slot]);
            if (cells == 0)
            {
                return "-";
            }
            double ns = ABPerfStats.MsOf(Interlocked.Read(ref ageTicks[slot])) * 1e6 / cells;
            return ns.ToString("0.0") + " (" + cells + " cells)";
        }

        public static void ResetStats()
        {
            Array.Clear(ageTicks, 0, ageTicks.Length);
            Array.Clear(ageCells, 0, ageCells.Length);
            jobsSkipped = 0;
            jobsVanilla = 0;
            jobsFast = 0;
            deadCellsFilled = 0;
            liveTicks = 0;
            deadTicks = 0;
            planBuilds = 0;
            fullMaskBuilds = 0;
            rowRebuilds = 0;
            deadFlips = 0;
            foreignGridJobs = 0;
        }
    }

    /// <summary>
    /// PathGridJob over a work plan. Waylith copies the job struct once per chunk, so the
    /// inner job's per-call writes (passAllDestroyableThings, passWater) stay on the copy,
    /// exactly as in vanilla's own chunk loop.
    /// </summary>
    public struct AirSkipGridJob : IJobParallelFor
    {
        public PathGridJob inner;

        internal ABPathGridAirSkip.WorkPlan plan;

        public bool fast;

        public int ageBucket;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Execute(int item)
        {
            long t0 = Stopwatch.GetTimestamp();
            int end = plan.end[item];
            if (plan.dead[item])
            {
                var grid = inner.grid;
                for (int i = plan.start[item]; i < end; i++)
                {
                    grid[i] = 10000;
                }
                Interlocked.Add(ref ABPathGridAirSkip.deadTicks, Stopwatch.GetTimestamp() - t0);
            }
            else if (fast)
            {
                ABPathGridFastEval.EvaluateLive(ref inner, plan.start[item], end);
                RecordLive(t0, end - plan.start[item], 1);
            }
            else
            {
                for (int i = plan.start[item]; i < end; i++)
                {
                    inner.Execute(i);
                }
                RecordLive(t0, end - plan.start[item], 0);
            }
        }

        private void RecordLive(long t0, int cells, int fastSlot)
        {
            long dt = Stopwatch.GetTimestamp() - t0;
            Interlocked.Add(ref ABPathGridAirSkip.liveTicks, dt);
            if (ageBucket >= 0)
            {
                int slot = ageBucket * 2 + fastSlot;
                Interlocked.Add(ref ABPathGridAirSkip.ageTicks[slot], dt);
                Interlocked.Add(ref ABPathGridAirSkip.ageCells[slot], cells);
            }
        }
    }

    [HarmonyPatch(typeof(PathFinderMapData), nameof(PathFinderMapData.GatherData))]
    public static class Patch_PathFinderMapData_ABAirSkipMask
    {
        private static void Prefix(PathFinderMapData __instance, out bool __state)
        {
            __state = false;
            if (!ABPathGridAirSkip.Enabled || ABPathGridAirSkip.broken)
            {
                return;
            }
            try
            {
                int last = ABPathGridAirSkip.fLastGather(__instance);
                if (last == GenTicks.TicksGame)
                {
                    return; // vanilla returns before touching anything
                }
                Map map = ABPathGridAirSkip.MapOf(__instance);
                if (map == null || !ABBands.Banded(map))
                {
                    // This tick's deltas go unseen; should the map read banded again later,
                    // its mask must start over rather than trust rows nobody refreshed.
                    ABPathGridAirSkip.State stale = ABPathGridAirSkip.StateFor(__instance, create: false);
                    if (stale != null)
                    {
                        stale.full = true;
                    }
                    return;
                }
                ABPathGridAirSkip.State s = ABPathGridAirSkip.StateFor(__instance, create: true);
                __state = true;
                if (last < 0 || s.full || s.dirtyRows == null)
                {
                    s.full = true;
                    return;
                }
                int height = map.Size.z;
                // Read before vanilla folds the rects into cellDeltas and clears both.
                List<IntVec3> cells = ABPathGridAirSkip.fCellDeltas(__instance);
                for (int i = 0; i < cells.Count; i++)
                {
                    int z = cells[i].z;
                    if (!s.dirtyRows[z])
                    {
                        s.dirtyRows[z] = true;
                        s.anyDirtyRow = true;
                    }
                }
                List<CellRect> rects = ABPathGridAirSkip.fRectDeltas(__instance);
                for (int i = 0; i < rects.Count; i++)
                {
                    ABPathGridAirSkip.MarkRows(s, rects[i].minZ, rects[i].maxZ, height);
                }
            }
            catch (Exception e)
            {
                ABPathGridAirSkip.Fail(e, "delta capture");
                __state = false;
            }
        }

        private static void Postfix(PathFinderMapData __instance, bool __state)
        {
            if (!__state || ABPathGridAirSkip.broken)
            {
                return;
            }
            try
            {
                ABPathGridAirSkip.State s = ABPathGridAirSkip.StateFor(__instance, create: false);
                if (s != null && (s.full || s.anyDirtyRow || !s.built))
                {
                    ABPathGridAirSkip.Refresh(__instance, s);
                }
            }
            catch (Exception e)
            {
                ABPathGridAirSkip.Fail(e, "mask refresh");
            }
        }
    }

    [HarmonyPatch(typeof(PathFinder), "ScheduleGridJob")]
    public static class Patch_PathFinder_ABAirSkipSchedule
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo ours = AccessTools.Method(typeof(ABPathGridAirSkip), nameof(ABPathGridAirSkip.Schedule));
            List<CodeInstruction> code = new List<CodeInstruction>(instructions);
            // Reset per pass: Harmony re-runs every transpiler on this method each time any
            // mod adds a patch to it, and the flag has to describe the CURRENT body.
            ABPathGridAirSkip.scheduleArmed = false;
            for (int i = 0; i < code.Count; i++)
            {
                if ((code[i].opcode == OpCodes.Call || code[i].opcode == OpCodes.Callvirt)
                    && code[i].operand is MethodInfo m && m.Name == "Schedule" && m.IsGenericMethod
                    && m.GetGenericArguments()[0] == typeof(PathGridJob)
                    && m.GetParameters().Length == 4)
                {
                    code.Insert(i, new CodeInstruction(OpCodes.Ldarg_0));
                    i++;
                    code[i] = new CodeInstruction(OpCodes.Call, ours).WithLabels(code[i].labels)
                        .WithBlocks(code[i].blocks);
                    ABPathGridAirSkip.scheduleArmed = true;
                }
            }
            if (!ABPathGridAirSkip.scheduleArmed)
            {
                Log.WarningOnce(ABLog.Tag + " path grid air skip: PathFinder.ScheduleGridJob has no"
                    + " Schedule<PathGridJob> call; the cost grid keeps vanilla's full pass.", 0x2B1146);
            }
            return code;
        }
    }

    public static partial class ABDevTools
    {
        [DebugAction("As above", "AB2: toggle path grid air skip",
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2TogglePathGridAirSkip()
        {
            ABPathGridAirSkip.SetEnabled(!ABPathGridAirSkip.Enabled);
            Messages.Message("AB2: path grid air skip " + (ABPathGridAirSkip.Enabled ? "ON" : "OFF")
                + " (mask rebuilds on the next gather).", MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("As above", "AB2: toggle path grid fast evaluator",
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2TogglePathGridFastEval()
        {
            ABPathGridFastEval.Enabled = !ABPathGridFastEval.Enabled;
            Messages.Message("AB2: path grid fast evaluator " + (ABPathGridFastEval.Enabled ? "ON" : "OFF") + ".",
                MessageTypeDefOf.TaskCompletion, false);
        }

        /// <summary>
        /// Runs real grid jobs three ways on this map (vanilla's job, the air-skip plan with
        /// vanilla's Execute, the plan with the fast evaluator) for several traverse modes,
        /// and compares both plan outputs with vanilla's on every cell. Wall time includes
        /// Waylith's scheduling, which is what the tick pays. Also times the per-path clears
        /// and the pollutable-cell count, so the next perf decisions have numbers.
        /// </summary>
        [DebugAction("As above", "AB2: bench path grid air skip",
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2BenchPathGridAirSkip()
        {
            Map map = Find.CurrentMap;
            if (!ABBands.Banded(map))
            {
                Messages.Message("AB2: not a banded map.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            PathFinderMapData data = map.pathFinder.MapData;
            int cells = map.cellIndices.NumGridCells;
            ABPathGridAirSkip.State s = ABPathGridAirSkip.StateFor(data, create: false);
            if (s == null || !s.built)
            {
                Messages.Message("AB2: no air mask yet (nothing has pathed since load, or the skip is off).",
                    MessageTypeDefOf.RejectInput, false);
                return;
            }
            ABPathGridAirSkip.WorkPlan plan = s.plan ?? (s.plan = ABPathGridAirSkip.BuildPlan(s.dead));
            Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrFallback();
            Pawn animal = map.mapPawns.AllPawnsSpawned.FirstOrFallback(p => p.RaceProps.Animal);
            IntVec3 start = colonist != null ? colonist.Position : map.Center;
            var variants = new List<(string label, Func<PathRequest> make)>();
            if (colonist != null)
            {
                variants.Add(("colonist " + colonist.LabelShort, () => map.pathFinder.CreateRequest(start, start, null, colonist, null)));
            }
            if (animal != null)
            {
                variants.Add(("animal " + animal.LabelShort, () => map.pathFinder.CreateRequest(animal.Position, animal.Position, null, animal, null)));
            }
            foreach (TraverseMode mode in new[] { TraverseMode.PassDoors, TraverseMode.PassAllDestroyableThings,
                TraverseMode.PassAllDestroyablePlayerOwnedThings, TraverseMode.NoPassClosedDoorsOrWater,
                TraverseMode.PassAllDestroyableThingsNotWater })
            {
                TraverseMode m = mode;
                variants.Add((m.ToString(), () => map.pathFinder.CreateRequest(start, start, null,
                    TraverseParms.For(m, Danger.Deadly), null)));
            }
            const int Rounds = 10;
            int batch = UnityData.GetIdealBatchCount(cells);
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(ABLog.Tag).Append(" path grid air skip bench on ").Append(map.Size).Append(" (").Append(cells)
                .Append(" cells, ").Append(plan.deadCells).Append(" dead = ")
                .Append((100f * plan.deadCells / cells).ToString("0.0")).Append("%, ").Append(plan.Count)
                .Append(" work items, ").Append(UnityData.MaxJobWorkerCount).Append(" job workers)")
                .Append("\n  ms per grid job, wall: vanilla | air skip | air skip + fast evaluator   (outputs vs vanilla)");
            int totalMismatches = 0;
            for (int pass = 1; pass <= 2; pass++)
            {
            sb.Append("\n  pass ").Append(pass).Append(pass == 1 ? " (as found)" : " (after pass 1 warmed every path)");
            foreach (var (label, make) in variants)
            {
                PathRequest request = make();
                PathFinder.GridJobOutput vanillaOut = default;
                PathFinder.GridJobOutput skipOut = default;
                PathFinder.GridJobOutput fastOut = default;
                vanillaOut.Initalize(cells);
                skipOut.Initalize(cells);
                fastOut.Initalize(cells);
                try
                {
                    PathFinder.MapGridRequest query = PathFinder.MapGridRequest.For(request);
                    PathGridJob job = default;
                    data.ParameterizeGridJob(request, ref query, ref job, ref vanillaOut);
                    PathGridJob skipJob = job;
                    skipJob.grid = skipOut.grid;
                    PathGridJob fastJob = job;
                    fastJob.grid = fastOut.grid;
                    // Pre-filled with junk so a cell the plan never wrote cannot match by luck.
                    for (int i = 0; i < cells; i++)
                    {
                        skipOut.grid[i] = 12345;
                        fastOut.grid[i] = 12345;
                    }
                    job.Schedule(cells, batch).Complete();
                    ABPathGridAirSkip.ScheduleWithPlan(skipJob, plan, default, fast: false).Complete();
                    ABPathGridAirSkip.ScheduleWithPlan(fastJob, plan, default, fast: true).Complete();
                    long t0 = ABPerfStats.Now();
                    for (int r = 0; r < Rounds; r++)
                    {
                        job.Schedule(cells, batch).Complete();
                    }
                    long tVanilla = ABPerfStats.Now() - t0;
                    t0 = ABPerfStats.Now();
                    for (int r = 0; r < Rounds; r++)
                    {
                        ABPathGridAirSkip.ScheduleWithPlan(skipJob, plan, default, fast: false).Complete();
                    }
                    long tSkip = ABPerfStats.Now() - t0;
                    t0 = ABPerfStats.Now();
                    for (int r = 0; r < Rounds; r++)
                    {
                        ABPathGridAirSkip.ScheduleWithPlan(fastJob, plan, default, fast: true).Complete();
                    }
                    long tFast = ABPerfStats.Now() - t0;
                    int skipBad = 0;
                    int fastBad = 0;
                    string first = "";
                    for (int i = 0; i < cells; i++)
                    {
                        int v = vanillaOut.grid[i];
                        if (skipOut.grid[i] != v)
                        {
                            skipBad++;
                        }
                        if (fastOut.grid[i] != v)
                        {
                            if (fastBad < 3)
                            {
                                first += " " + map.cellIndices.IndexToCell(i) + " vanilla=" + v + " fast=" + fastOut.grid[i] + ";";
                            }
                            fastBad++;
                        }
                    }
                    totalMismatches += skipBad + fastBad;
                    sb.Append("\n  ").Append(label.PadRight(36))
                        .Append((ABPerfStats.MsOf(tVanilla) / Rounds).ToString("0.000")).Append(" | ")
                        .Append((ABPerfStats.MsOf(tSkip) / Rounds).ToString("0.000")).Append(" | ")
                        .Append((ABPerfStats.MsOf(tFast) / Rounds).ToString("0.000")).Append("   ")
                        .Append(skipBad == 0 && fastBad == 0 ? "IDENTICAL"
                            : "MISMATCH skip=" + skipBad + " fast=" + fastBad + first);
                }
                finally
                {
                    vanillaOut.Dispose();
                    skipOut.Dispose();
                    fastOut.Dispose();
                    request.Dispose();
                }
            }
            }

            // Per-path clears: PathFinderJob zeroes calcGrid (one CalcNode per cell) and
            // PathGridDoorsBlockedJob a ushort and a bool grid, on every request.
            try
            {
                Type calcNode = typeof(PathFinderJob).GetField("calcGrid").FieldType.GetGenericArguments()[0];
                int nodeBytes = (int)typeof(System.Runtime.CompilerServices.Unsafe).GetMethod("SizeOf")
                    .MakeGenericMethod(calcNode).Invoke(null, null);
                int bytes = cells * (nodeBytes + 3);
                var scratch = new Unity.Collections.NativeArray<byte>(bytes, Unity.Collections.Allocator.Persistent);
                try
                {
                    scratch.Clear();
                    long t0 = ABPerfStats.Now();
                    for (int r = 0; r < 50; r++)
                    {
                        scratch.Clear();
                    }
                    long t = ABPerfStats.Now() - t0;
                    sb.Append("\n  per-path clears: ").Append((bytes / 1048576f).ToString("0.00")).Append(" MB (")
                        .Append(nodeBytes).Append(" B CalcNode + 3 B door grids per cell), ")
                        .Append((ABPerfStats.MsOf(t) / 50).ToString("0.000")).Append(" ms per request on one thread");
                }
                finally
                {
                    scratch.Dispose();
                }
            }
            catch (Exception e)
            {
                sb.Append("\n  per-path clears: not measured (").Append(e.Message).Append(")");
            }

            {
                long t0 = ABPerfStats.Now();
                int vanillaCount = map.pollutionGrid.AllPollutableCells.Count;
                long tScan = ABPerfStats.Now() - t0;
                ABPollutionCount.CountFor(map);
                t0 = ABPerfStats.Now();
                int cached = ABPollutionCount.CountFor(map);
                long tCached = ABPerfStats.Now() - t0;
                sb.Append("\n  pollutable cells: vanilla scan ").Append(vanillaCount).Append(" in ")
                    .Append(ABPerfStats.MsOf(tScan).ToString("0.000")).Append(" ms, cached ").Append(cached)
                    .Append(" in ").Append(ABPerfStats.MsOf(tCached).ToString("0.000")).Append(" ms")
                    .Append(vanillaCount == cached ? " (MATCH)" : " (MISMATCH)");
                if (vanillaCount != cached)
                {
                    totalMismatches++;
                }
            }

            sb.Append("\n  ").Append(ABPathGridAirSkip.Report());
            Log.Warning(sb.ToString());
            Messages.Message("AB2: path grid bench written to log"
                + (totalMismatches == 0 ? "." : " (MISMATCHES, see log)."),
                totalMismatches == 0 ? MessageTypeDefOf.TaskCompletion : MessageTypeDefOf.RejectInput, false);
        }
    }
}
