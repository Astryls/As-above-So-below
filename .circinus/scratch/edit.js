const fs=require("fs");
function edit(p, pairs){let s=fs.readFileSync(p,"utf8");for(const [a,b] of pairs){if(!s.includes(a)) throw new Error(p+": "+a.slice(0,60)); s=s.replace(a,b);} fs.writeFileSync(p,s);}
edit("ABPathGridAirSkip.cs",[
[`        public static long deadTicks;
`,`        public static long deadTicks;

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
`],
[`                            bool fast = ABPathGridFastEval.Usable;
                            if (fast)
                            {
                                jobsFast++;
                            }
                            return ScheduleWithPlan(job, plan, dependsOn, fast);`,
`                            int ordinal = ++realPlanJobs;
                            bool fast = ABPathGridFastEval.Usable;
                            if (fast && ordinal <= SampleJobs && (ordinal & 1) == 0 && ABMod.DevEnabled)
                            {
                                fast = false;
                            }
                            if (fast)
                            {
                                jobsFast++;
                            }
                            return ScheduleWithPlan(job, plan, dependsOn, fast, AgeBucketOf(ordinal));`],
[`        internal static JobHandle ScheduleWithPlan(PathGridJob job, WorkPlan plan, JobHandle dependsOn, bool fast)
        {
            AirSkipGridJob wrapper = new AirSkipGridJob { inner = job, plan = plan, fast = fast };`,
`        internal static JobHandle ScheduleWithPlan(PathGridJob job, WorkPlan plan, JobHandle dependsOn, bool fast,
            int ageBucket = -1)
        {
            AirSkipGridJob wrapper = new AirSkipGridJob { inner = job, plan = plan, fast = fast, ageBucket = ageBucket };`],
[`                + " ms, dead fill " + ABPerfStats.MsOf(deadTicks).ToString("0.00") + " ms"
`,`                + " ms, dead fill " + ABPerfStats.MsOf(deadTicks).ToString("0.00") + " ms"
                + AgeReport()
`],
[`        public static void ResetStats()
        {`,`        private static string AgeReport()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("\\n      live ns per cell (worker CPU) by real job age, fast | vanilla Execute")
                .Append(ABMod.DevEnabled ? " (first " + SampleJobs + " jobs alternate):" : " (vanilla column only fills with verbose logging on):");
            for (int b = 0; b < AgeBucketStarts.Length; b++)
            {
                string range = AgeBucketStarts[b] + (b + 1 < AgeBucketStarts.Length ? "-" + (AgeBucketStarts[b + 1] - 1) : "+");
                sb.Append("\\n        jobs ").Append(range.PadRight(9)).Append(NsPerCell(b * 2 + 1)).Append(" | ").Append(NsPerCell(b * 2));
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
            Array.Clear(ageCells, 0, ageCells.Length);`],
[`        public bool fast;

        public void Execute(int item)`,`        public bool fast;

        public int ageBucket;

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public void Execute(int item)`],
[`                ABPathGridFastEval.EvaluateLive(ref inner, plan.start[item], end);
                Interlocked.Add(ref ABPathGridAirSkip.liveTicks, Stopwatch.GetTimestamp() - t0);`,
`                ABPathGridFastEval.EvaluateLive(ref inner, plan.start[item], end);
                RecordLive(t0, end - plan.start[item], 1);`],
[`                    inner.Execute(i);
                }
                Interlocked.Add(ref ABPathGridAirSkip.liveTicks, Stopwatch.GetTimestamp() - t0);
            }
        }`,`                    inner.Execute(i);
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
        }`],
// bench: two passes
[`            int totalMismatches = 0;
            foreach (var (label, make) in variants)
            {`,`            int totalMismatches = 0;
            for (int pass = 1; pass <= 2; pass++)
            {
            sb.Append("\\n  pass ").Append(pass).Append(pass == 1 ? " (as found)" : " (after pass 1 warmed every path)");
            foreach (var (label, make) in variants)
            {`],
[`                    request.Dispose();
                }
            }
`,`                    request.Dispose();
                }
            }
            }
`],
]);
edit("ABPathGridFastEval.cs",[
[`using System.Reflection;`,`using System.Reflection;
using System.Runtime.CompilerServices;`],
[`        internal static void EvaluateLive(`,`        // Straight to optimised code: the tiered JIT's first tier is unoptimised, and a method
        // called a few hundred times per grid job can sit there a long while.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal static void EvaluateLive(`],
]);
