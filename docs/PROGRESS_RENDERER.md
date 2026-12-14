# Progress Renderer exports

The existing Progress Renderer level setting selects the floor for a capture.
The exporter uses that floor's corner markers, or its playable rectangle if
there are fewer than two markers. A supported capture includes visible lower
floors through openings in the selected floor, with the game's depth tint and
lighting. This applies to manual requests and to scheduled requests for loaded
colonies, including a colony in the background. A queued capture uses its own
prepared rectangle if the player changes levels. Scheduled crops still smooth
within a level. A change of levels starts at the new crop. An eligible
background colony can export from a fresh session while the player stays on
an unbanded map. It initializes the shared coverage hooks on demand without
installing the gameplay render features.

The stacked extension is qualified on RimWorld 1.7.5028 rev893 on Mac with
Progress Renderer module `8e525d62-71cc-456f-a28f-e52892d86ba3`. The bridge
waits for startup constructors, then checks the exporter and engine binaries
before loading the optional worker. Both active mod orders are supported.
A version, type-load or prerequisite refusal leaves ordinary export available
and logs a warning. An incomplete installation removes its own export hooks.
When the exporter is absent, the bridge installs no export hooks.

A crop that spans levels, for example when **Frame home area** includes cells
on several floors, uses the ordinary export with the prepared bounds and each
floor's terrain at its physical map rows. The stacked worker composes floors
only for single-level requests. The camera clip and curtain overrides last
only through collection. Ordinary export also handles streaming JPEG XL,
unsupported draw storage, multiple
scene reads per floor and requests that exceed the stacked bridge's budgets. The
warning describes the ordinary export and appears once per reason per session.
The exporter continues to choose its output location and encoding.

## Recording and limits

The exporter still owns the tile targets, command submission, readback and
encoding. The bridge prepares the whole request on the producer and leaves the
original draw lists intact until the first worker check accepts the job. It uses one worker
job, a reusable color attachment, the exporter's tile depth, and a separate
color attachment per tile extent when a scene reader needs one. The request is
charged for all tiles and layers, including scene-prefix replay. These checks
bound the draw and nominal attachment payload. They do not measure driver
residency or guarantee a safe full-map export at every resolution.

The bridge borrows the exporter's texture and mesh retirement windows. It
releases its task-owned data after the exporter completes the worker, including
when an export iterator is cancelled or no longer advances. If the worker
rejects its recording prerequisites before the first tile, the same request
can continue with the original draws. A later recording fault aborts the
request before readback, so no partial image is saved. Either fault disables
stacked export for the session and later scheduled requests use ordinary
export. A fault after every tile was recorded can leave GPU completion
uncertain. The bridge retains its private images in that case. The managed
fault checks exercise these recording boundaries only. Device-loss recovery
remains the responsibility of the engine and exporter.

## Regression

Run `aasb.progress-scheduled-export` through the RimWorld Test Framework on a
disposable rev893 standalone profile with Harmony and both supported active
orders of Progress Renderer and AASB after Core and the framework bridge. Combine the
test sources by appending `Tests/ProgressRendererExport.cs` to
`Tests/StackedRender.cs` in the disposable test directory. Include the exporter
and AASB DLLs as extension references. Use the `StackedFixture` configuration
from the header of `Tests/StackedRender.cs` with width 126, upper 1, lower 1, tile
13, seed 71001, and parameter `second=1` to generate a second banded foreground.
Run the adapter with `--rendered`. Use the following parameters in separate
fresh processes for the additional controls.

| Parameters | Check |
| --- | --- |
| `foreground=owner` | Capture mixed-home crops while viewing the capture colony. |
| `foreground=unbanded` | Start with `multiLevel=false` in the disposable profile so the framework's initial map is unbanded. The fixture generates the banded home, returns to an unbanded foreground before rendering it, and checks the first background edit without the gameplay renderer installed. |
| `mixedComparison=1` | Record the same two mixed crops and report the measured pixels for an older build. |
| `workerFault=first` or `workerFault=second` | Inject a managed refusal before allocation or interrupt tile two before the one-shot command buffer is submitted. The latter deliberately emits the exporter's capture failure. Check the real task, private image detachment, no partial file and the next ordinary scheduled file. |
| `foreground=owner` and `startup=missing` or `startup=rollback` | Remove and restore a real prerequisite or interrupt partial installation in a disposable session. Verify rollback, the legacy Harmony owner and an ordinary scheduled file. |

The scenario forces scheduler eligibility and then waits for the real map
component to queue and save each file. It checks the decoded background JPG
against concrete and restored PNGs, checks same-level smoothing and a scheduled
level change, and verifies that a manual request preserves scheduler history.
It then checks two ordinary mixed-home exports and the next stacked export.
At 32 pixels per cell the mixed pair must change all 9,216 native lower
pixels, preserve a solid upper strip and leave the upper opening unchanged.
All files go to the framework's disposable output directory.
