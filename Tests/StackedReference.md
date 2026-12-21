# Stacked rendering reference

This developer experiment measures two main-thread regions in RimWorld 1.7.5028 rev893.
It uses the external StackedRender.cs adapter and the unchanged packaged mod. Use only
with an isolated standalone RWTF game and disposable profiles. These are correlated,
descriptive measurements. They cannot establish GPU work, render-thread time, FPS,
whole-game cost, native allocations or a performance score.

## Run

Use Python 3.10+, a configured RWTF CLI and SDK with rendered native progression,
and the isolated standalone Mac build above. Keep the default cache enabled.
Use absolute scratch paths for the staged mod, a new workspace and outputs.
Copy `1.7`, `About`, `Defs`, `Languages`, `Textures`, `LoadFolders.xml` and `LICENSE`
from this checkout into the stage. Add `Tests/TestDefs/StackedTest.xml` to
`Defs/Misc` and the test GLSL files to `1.7/Shaders` only in that copy.
Use an isolated launcher with zero Steam app IDs, no Control or DLC, the shared
host game lease and one disposable profile per run.

Replace the absolute paths in this example. The fixture contract matches
`StackedFixture.Contract`. The bridge and Core are supplied by RWTF.

```json
{
  "schemaVersion": 1,
  "launcher": "/standalone/launch.py",
  "workspace": "/scratch/work",
  "sdkSource": "/sdk/RimWorldTestFramework",
  "games": {"1.7": {
    "root": "/standalone/Game",
    "managed": "/standalone/Game/RimWorld.app/Contents/MacOS",
    "extensionReferenceMode": "runtime"
  }},
  "mods": [
    {"packageId": "brrainz.harmony", "path": "/mods/Harmony"},
    {"packageId": "astryl.AsAboveSoBelow2", "path": "/scratch/mod"}
  ],
  "extensionReferences": [
    "/mods/Harmony/1.7/Assemblies/0Harmony.dll",
    "/scratch/mod/1.7/Assemblies/AsAboveSoBelow.dll"
  ],
  "fixtureMode": "scenario",
  "fixtureContract": {
    "id": "aasb-stacked-render", "version": "1",
    "intent": "Generate a natural banded colony on a pinned world tile for stacked rendering checks",
    "horizonTicks": 100000,
    "capabilities": ["generated-map", "environment", "save-reload"],
    "interventions": [
      "placeholder-map-kept", "real-banded-generation", "natural-world-tile-unmodified",
      "map-seed-string", "start-time-noon", "storyteller-disabled", "random-diseases-disabled",
      "random-mental-states-disabled", "clear-weather", "ambient-wildlife-disabled",
      "setup-pawn-world-retirement"
    ],
    "invariants": {"minimumBands": 2}
  },
  "initialWorldRecipe": "finite-no-pawn-v2",
  "progression": {"mode": "native-frames-v1", "frameLimit": 10000, "wallSeconds": 205},
  "parameters": {
    "set": "reference", "scene": "busy", "seed": "71001", "tile": "13",
    "biome": "TemperateForest", "hilliness": "Mountainous", "width": "126",
    "lower": "1", "upper": "3", "screenW": "1920", "screenH": "1200",
    "proof": "0", "cycles": "6", "perfFrames": "60", "rotation": "0"
  }
}
```

Use a fresh tag per process. Set `runs` to the workspace's `runs` directory.
Preflight **each** config before RWTF flattens parameters, which loses duplicate
JSON keys. Build once per source and input set. Run serially and validate each tag.

```sh
python3 Tests/test_stacked_reference.py
python3 Tests/stacked_reference.py --check-config "$config"
rwtf --config "$config" build --version 1.7 --adapter "$PWD/Tests/StackedRender.cs"
rwtf --config "$config" run --version 1.7 --case aasb.stacked-render --rendered --ticks 20000 --timeout 290 --tag "$tag"
rwtf --config "$config" validate "$runs/$tag"
python3 Tests/stacked_reference.py --out "$scratch/busy" "$runs/busy0" "$runs/busy1" "$runs/busy2"
python3 Tests/stacked_reference.py --proof --out "$scratch/packets" "$runs/proof"
```

For the fixed series, use rotations 0, 1 and 2 in that order. At each rotation run
busy with `calibrate=1`, then busy, court and sealed without calibration. Use the
example lengths. Analyze each family separately into a new directory. Run the
proof cases separately. Preserve all launches, failures, commands and logs through
shutdown. Do not replace slow or inconclusive launches. The analyzer checks
hashes, loaded assemblies, roots, adapter source, mod DLL, CPU model, AC power,
Steam failure, cleanup, fixture lifecycle, camera, world and workload. Map and
pawn IDs only identify objects inside one process. Generated pawn positions can
differ between processes. Within each launch the full pawn fingerprint must hold.
Try `cycles=3`, `rotation=3`, `proof=1` with timing options or legacy `cfgs=kept,copies`
as negative preflights. Each should fail before launch.

## Workloads

* `busy` builds the enclosed colony and `court` the open courtyard. Each timing launch
  locks +1, +2 and +3 in sequence on one map at noon and camera size 24. The band,
  camera, tick, pawn fingerprint, guard and idle state are checked across transitions.
  Generation may vary between processes. Floor content differs, so floor comparisons
  also reflect visibility and geometry.
* `sealed` fills the four openings over the colony and times +3. Expect zero passes
  even with the issue gate enabled. Reach checks still cost time.
* `proof=0` uses 45 excluded warmup frames per block followed by `perfFrames` (30–240).
  Use six cycles. Each group of three rotates kept/view/live through every
  position. The second group reverses direction. Rotation shifts the starting
  labels across launches. Each transition drops the cache
  through its deferred API. No per-packet hooks, screenshots, guard changes, presentation
  overrides or GPU waits run in these windows. RWTF's required capture is outside them.
* `proof=1` runs separately at +3. **Omit all timing options**. Compare kept,
  viewed-only, live, kept again and post-fault PNGs. Check all four openings and a
  solid region in busy. Sealed images should agree. The restored PNG follows unpatching
  and the resumed clock. The positive fixture holds an old packet during the transition
  to view. It tests an ID shift, silent issue suppression, missing camera snapshot,
  loss of reuse and stale work in a control. The sealed fixture rejects a positive
  workload requirement. Both exercise teardown on a deliberate exception midway
  through a live block. Repeat busy with `proof=kept` to interrupt an actively
  reused cache. Check the live set counts at abort, deferred drop, old set
  references reaching zero and unpatched default rendering. Inspect proof.csv
  and the checks for the expected rejections.
* `proof=dynamic` is a separate untimed busy-only diagnostic. It bypasses only
  ReachesOpening and requires more admissions, equal drawn-plus-culled totals and
  recovery. Compare the three frozen PNGs. Camera checks, partitioning, reach, sections,
  crop and caching still apply. There is no full uncull mode.

The **view** control skips IssueFloors after the normal checks and request reset. It
still pays for mod patches, clipping, map work, reset and cleanup, inactive features,
host capture and observers. Holes can be dark. **Kept** requires actual reuse on every
measured positive frame. **Live** disables Keep and requires the same floor count with
no reuse. Switching is queued for the next target MapUpdate. Its row closes at the outer
CaptureFrame postfix. Map entry reads Waylith.Time.FrameCount
independently of capture. Require that ID on every feature and packet, including
the first frame on each floor. Unity callbacks have their own consecutive IDs. Every invalid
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
* cycles.csv pairs block medians within a cycle and preserves order, individual
  differences and flags. launches.csv gives each launch's median and range, same-mode
  spreads, and counts and medians for affected and unflagged pairs. summary.csv gives
  the median and range of launch medians and full cycle range. The observed sign
  describes that range. Positive live minus kept means live took longer in the
  measured region. No frame pooling, automatic performance verdict or confidence
  interval. Three launches cannot establish savings or a budget. Even when all
  busy +3 cycle differences fall below 0.500 ms, the target remains unresolved.

### Fixed diagnostics and controls

Map entry records monotonic Stopwatch ticks and generation 0–2 collection counters.
Each row closes at the next map entry, including the final transition to idle.
Count stalls of at least 50 ms and any GC increases from the last warmup entry
through the interval following the last measured frame. Collection counts do
not locate a pause. For each arm compare measured record and refresh totals
against the nominal count, rounded to nearest from median entries × measured
frames × the launch's median measured frame interval for that floor divided by
the refresh period, or zero when disabled. This approximates a steady presentation
rate. Phases and stalls can change work. Flag any mismatch, including unequal
record totals between equal-work arms.

Flag non-issue map and other capture medians deviating from their launch or
all-launch floor medians by more than the larger of 20% and 0.010 ms for main.
For both metrics flag the same departure in first snapshot time relative to its
own mode on the same floor and launch. Flags apply only to pairs using those blocks.
A slowdown may cause the flag. **Every measured pair stays in the primary result.**
Inspect affected and unflagged medians alongside the full ranges.

In separate busy +3 calibration launches the three labels all exercise real kept
work. A and AA are identical. Dose adds a measured 0.500 ms Stopwatch spin inside
the issue timer. Require each dose block median to be 0.500–0.505 ms. For each
metric require **both** AA minus A and dose minus A to be within 0.050 ms of
zero and +0.500 ms respectively in every launch median and within 0.150 ms on
every cycle. Require at least four unflagged cycles per contrast in each of the
three rotations. Otherwise that metric's calibration remains unresolved. These
are preselected response checks for a half-millisecond intervention. They cannot
establish a zero effect, validate smaller cache deltas or certify a real budget.

### Comparing builds

Freeze the same adapter and fixture on both builds. Stage and validate each
package separately, recording commit, compiler inputs, loaded hashes and launch
order. Alternate builds at each rotation on the same host. Analyze each build
with its own matching checkout and separate output directory. Verify matching
CPU, engine, presentation, settings, camera, fixture and work counts. Compare
the two sets of within-build contrasts, their ranges, controls and flags side
by side. The analyzer refuses mixed inputs. Changed work or failed controls
limit interpretation.

## Historical moving diagnostic

Run `set=perf` alone. Remove `proof`, `rotation` and `calibrate` from the example.
Use `scene=busy` or `court`. Options include `busy=0` for no extra walkers,
`speed=normal` or `ultrafast`, `perfGrabs=0` through 9, `uncap=1` (legacy request,
platform presentation can still limit frames) or 0 (default, leave caps alone),
positive cycles and perfFrames, and comma-separated views such as
`s24-up3,s60-up1` with optional `-seam`.
Each cfgs entry is one of `off,kept,live,norefresh,refresh,fast`. Off disables the
cache setting but draws lower floors. Kept enables the cache with the original
refresh interval. Live disables reuse through Keep. The last three enable caching
with 0, 1 or 0.25 second refresh respectively. State is restored in memory.
Earlier timing setup changed presentation even without an uncap request. Now
only explicit `uncap=1` requests that change for perf. Each configuration also
sets its own cache state, so off no longer leaks into kept. Obsolete copies/stacked
labels are rejected, as are unknown options, duplicates and unavailable views.
Historical callback windows mix maps and adjacent frames while pawns move.
Never use these aggregates as frozen deltas.

## Lower scene-copy storage

`scenestorage` in `StackedRender.cs` uses the test shaders in `Tests/TestDefs`.
Run it alone with the native rendered fixture, `width=126`, `upper=3`, `tile=13`,
and a resizable window. On the reference Mac use `screenW=3840`, `screenH=1944`
to exercise the size transition. Set `sceneTied=1` for the same-queue and instanced readers.
The default case requires two temporary scene colors across three floors and
two submission slots. It checks the source image, full area, copies and native
descriptor bindings, plus rendered colors across both queue boundaries. The
default case also checks release and recovery after visiting world view and
a second map.

Each graphics feature owns its device's groups by color format and extent.
A group owns one private destination per encountered scene point. The single
graphics queue and the grab's fragment-read/transfer barriers order each
overwrite. Every reader floor in a captured packet keeps the group alive until
that floor's frame is released. Submission-slot descriptor pools still protect
pending descriptors. A resize takes a different group with its own extent.

Retirement runs before admission. A group can retire on the fifth capture
since its last reader, including when readers return after four missed
captures. Pending packets can delay retirement. A busy group keeps all its
encountered points until the whole group retires, so one continuing reader can
retain colors from previously active points and floors. Short bursts separated
by four or more missed captures can reallocate those colors, and deferred
backing allocations can briefly coexist with their replacements. With no
groups, capture skips retirement work.
