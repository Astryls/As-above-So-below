# Stacked rendering reference

This developer experiment measures two main-thread regions in RimWorld 1.7.5028 rev893.
It uses the external StackedRender.cs adapter and the unchanged packaged mod. Use only
with an isolated standalone RWTF game and disposable profiles. These are correlated,
descriptive measurements. They cannot establish GPU work, render-thread time, FPS,
whole-game cost, native allocations or a performance score.

## Run

Use the rendered `aasb.stacked-render` scenario described at the top of StackedRender.cs.
Configure the RWTF SDK, standalone launcher, isolated workspace and 1.7 game. Select Core,
the RWTF bridge, Harmony and As Above, So Below in that order, with runtime references
to 0Harmony.dll and AsAboveSoBelow.dll. Omit DLC and Control. Stage the mod on scratch,
adding Tests/TestDefs/StackedTest.xml to Defs/Misc and the test GLSL files to 1.7/Shaders
in that copy only. Keep the default cache enabled. Mirror StackedFixture.Contract,
`fixtureMode=scenario`, `initialWorldRecipe=finite-no-pawn-v2` and native-frames-v1
progression. For the default lengths allow 10000 frames and 155 seconds of exercise.
Increase both limits and the external timeout together for longer runs.

Use this parameters object for the enclosed colony. Keep values as strings.

```json
{
  "set": "reference", "scene": "busy", "seed": "71001", "tile": "13",
  "biome": "TemperateForest", "hilliness": "Mountainous", "width": "126",
  "lower": "1", "upper": "3", "screenW": "1920", "screenH": "1200",
  "proof": "0", "cycles": "3", "perfFrames": "60"
}
```

Run the config preflight **before RWTF reads JSON**. Duplicate keys are lost when the
host converts parameters to environment variables. The adapter also checks the
parameters it receives, including duplicate labels, unavailable floors and unused options.
Use absolute paths, a fresh tag for each launch and the host-wide game lease. Build once
per source and input set. Run serially and validate each directory.

```sh
python3 Tests/test_stacked_reference.py
python3 Tests/stacked_reference.py --check-config "$config"
rwtf --config "$config" build --version 1.7 --adapter "$PWD/Tests/StackedRender.cs"
rwtf --config "$config" run --version 1.7 --case aasb.stacked-render --rendered --ticks 20000 --timeout 230 --tag "$tag"
rwtf --config "$config" validate "$runs/$tag"
python3 Tests/stacked_reference.py --out "$scratch/busy" "$runs/busy1" "$runs/busy2" "$runs/busy3"
python3 Tests/stacked_reference.py --proof --out "$scratch/packets" "$runs/proof"
```

Use Python 3.10+ and a new output directory. Run at least **three fresh processes per
scene** with the same build, host, parameters and presentation. Analyze one scene and
one proof setting at a time. The analyzer checks RWTF results, evidence hashes, loaded
assemblies and roots, source and mod identities against this checkout, power at both
ends, Steam failure, cleanup, fixture lifecycle, row joins and workload. Keep the
original run directories, commands and failed attempts. Inspect logs through shutdown.
Do not substitute a rerun for an unexplained failure.

## Workloads

* `busy` builds the enclosed colony and `court` the open courtyard. Each timing launch
  locks +1, +2 and +3 in sequence on one map at noon and camera size 24. The band,
  camera, tick, pawn fingerprint, guard and idle state are checked across transitions.
  Generation may vary between processes. Floor content differs, so floor comparisons
  also reflect visibility and geometry.
* `sealed` fills the four openings over the colony and times +3. Expect zero passes
  even with the issue gate enabled. Reach checks still cost time.
* `proof=0` uses 45 excluded warmup frames per block followed by `perfFrames` (30–240).
  Set `cycles` to 3, 6, 9 or 12. Each group of three rotates kept/view/live through
  every position. The next group reverses direction. Each transition drops the cache
  through its deferred API. No per-packet hooks, screenshots, guard changes, presentation
  overrides or GPU waits run in these windows. RWTF's required capture is outside them.
* `proof=1` runs separately at +3. **Omit cycles and perfFrames**. Compare kept,
  viewed-only, live, kept again and post-fault PNGs. Check all four openings and a
  solid region in busy. Sealed images should agree. The restored PNG follows unpatching
  and the resumed clock. The positive fixture holds an old packet during the transition
  to view. It tests an ID shift, silent issue suppression, missing camera snapshot,
  loss of reuse and stale work in a control. The sealed fixture rejects a positive
  workload requirement. Both exercise teardown on a deliberate exception midway
  through a live block. Inspect the checks and proof.csv for these expected rejections.
* `proof=dynamic` is a separate untimed busy-only diagnostic. It bypasses only
  ReachesOpening and requires more admissions, equal drawn-plus-culled totals and
  recovery. Compare the three frozen PNGs. Camera checks, partitioning, reach, sections,
  crop and caching still apply. There is no full uncull mode.

The **view** control skips IssueFloors after the normal checks and request reset. It
still pays for mod patches, clipping, map work, reset and cleanup, inactive features,
host capture and observers. Holes can be dark. **Kept** requires actual reuse on every
measured positive frame. **Live** disables Keep and requires the same floor count with
no reuse. Switching is queued for the next target MapUpdate. Its row closes at the outer
CaptureFrame postfix. Unity and Waylith have independent consecutive IDs. Every invalid
timing row, including warmup, invalidates the run. Idle intervals reconcile asynchronous
redirect and composite totals. Proof observes ownership, reuse and retirement by packet.

## Read the results

* audit.json records locks, checks and event hashes. raw.csv includes warmup, original
  Stopwatch ticks, derived milliseconds, counts and managed bytes allocated on the
  main thread within the named spans. Unobserved packet fields are omitted. proof.csv
  is diagnostic only. Proof screenshots are hashed for review.
* blocks.csv gives exclusions, accepted counts, medians (ordinary midpoint for even
  counts) and descriptive nearest-rank p95 and p99, rank ceil(p × n). Do not compare
  tails from these short, correlated samples.
* **main** is viewed-map MapUpdate plus outer frame capture. **captureSide** is issue
  plus lower, host (mapList) and viewed capture. Use kept minus view on captureSide
  for the busy +3 0.5 ms question. Compare main separately. The first CaptureSnapshot
  sorts and copies shared submissions in lower or, for view, host. Its timer excludes
  the preceding texture and upload flush. Both parents remain inclusive. Snapshot,
  lowerExSnapshot, sections, dynamic, issue and pass spans overlap other measurements.
  Never sum them into either region. featurePlusIssue omits host and overstates the
  increment. Its largest view block median per launch is a conservative proxy for
  residual empty-path instrumentation, including inactive mod work. It does not
  isolate every observer, allocation or GC effect.
* cycles.csv pairs block medians within a cycle and preserves order. launches.csv gives
  the median and range of these differences and within-launch same-mode spreads.
  summary.csv takes the median and range of launch medians. No frames are pooled
  across launches. Positive live minus kept means live took longer in that region.
* A block is flagged if non-issue map time or other capture time departs from its
  launch or all-launch floor median by more than the larger of 20% and 0.010 ms.
  These are diagnostic noise guards. No flagged blocks are silently dropped. Require
  three launches, no flags, the same sign in every cycle, and every absolute delta
  larger than both the maximum same-mode block spread across launches and the
  empty-path proxy. Otherwise report **inconclusive**. Even a consistent direction
  alone cannot establish a threshold or savings. Retain the range and uncertainty.

## Historical moving diagnostic

Run `set=perf` alone. Keep the common fixture parameters above, remove `proof`,
and use `scene=busy` or `court`. Options include `busy=0` for no extra walkers,
`speed=normal` or `ultrafast`, `perfGrabs=0` through 9, `uncap=1` (legacy request,
platform presentation can still limit frames) or 0, positive cycles and perfFrames,
and comma-separated views such as `s24-up3,s60-up1` with optional `-seam`.
Each cfgs entry is one of `off,kept,live,norefresh,refresh,fast`. Off disables the
cache setting but draws lower floors. Kept enables the cache with the original
refresh interval. Live disables reuse through Keep. The last three enable caching
with 0, 1 or 0.25 second refresh respectively. State is restored in memory.
Obsolete copies/stacked labels are rejected. Historical callback windows mix maps
and adjacent frames while pawns move. Never use these aggregates as frozen deltas.
