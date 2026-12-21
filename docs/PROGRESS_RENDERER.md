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
an unbanded map. It uses private draw bindings for coverage and computes
atlas rim shading from the current shadow options for each request. Live
gameplay installs its own coverage hooks when the player views a stacked scene.

The stacked extension is qualified on RimWorld 1.7.5028 rev893 on Mac with
Progress Renderer module `8e525d62-71cc-456f-a28f-e52892d86ba3`. The bridge
waits for startup constructors, then checks the exporter and engine binaries
before loading the optional worker. Both active mod orders are supported.
A version, type-load or prerequisite refusal leaves ordinary export available
and logs a warning. An incomplete installation removes its own export hooks.
When the exporter is absent, the bridge installs no export hooks.
If startup refuses the stacked extension, the exporter can still write a
file, but the inherited ordinary route can omit terrain in a background
capture. Mixed-level crops can lose even the upper floor under a different
foreground map. For unsupported builds, view the capture colony and use
single-level framing for ordinary exports.

A crop that spans levels, for example when **Frame home area** includes cells
on several floors, uses the ordinary export with the prepared bounds and each
floor's terrain at its physical map rows. The stacked worker composes floors
only for single-level requests. Rounding past a horizontal map edge during
smoothing preserves the exporter’s rectangle and single-level route when the
crop overlaps the map and its Z rows fit the level. The camera clip and curtain
overrides last only through collection on supported builds. Ordinary export
also handles streaming JPEG XL, unsupported draw storage, multiple scene
grab queues on one floor, inconsistent draw data that would put a reader in
its own snapshot, and requests that exceed the stacked bridge's budgets.
The fallback warning appears once per reason per session.
The exporter continues to choose its output location and encoding.

## Recording and limits

The exporter still owns the tile targets, command submission, readback and
encoding. The bridge prepares the whole request on the producer and leaves the
original draw lists intact through the first worker check and acquisition of
all private color images. It uses one worker job, a reusable floor image and
the exporter's tile depth. A reader on the selected floor samples a private
tile-sized image containing the background, the same tinted lower layers
as the output and earlier selected-floor queues. Lower-floor readers keep
their own floor-local prefix. When both kinds occur, their images are
separate. The budget includes each distinct extent, prefix replay and the
additional layer draws. These checks bound the draw and nominal attachment
payload. Screen-space sampling that reaches outside the captured tile may
clamp at its edge. Driver residency and the largest usable full-map
resolution depend on the graphics backend and available memory.

The bridge borrows the exporter's texture and mesh retirement windows. It
releases its task-owned data after the exporter completes the worker, including
when an export iterator is cancelled or no longer advances. If the worker
rejects its recording prerequisites before the first tile, the same request
can continue with the original draws. A later recording fault aborts the
request before readback, so no partial image is saved. Either fault disables
stacked export for the session and later scheduled requests use ordinary
export. A fault after every tile was recorded can leave GPU completion
uncertain. The bridge retains its private framebuffers and images in that
case and warns the player to restart the game. If framebuffer destruction
throws, the bridge attempts the remaining framebuffers, retains the uncertain
handles and their images, and issues the same restart guidance. Each slot is
attempted at most once per tile. The exporter and engine own their cleanup.
The fault checks simulate managed exceptions. Device loss and failed GPU
fences are outside their coverage.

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
| `foreground=owner`, `selectedReader=1` | Include the test-only StackedGrab1 definition and shader from `Tests/TestDefs`. Check the direct red, green and restored red signal against the half-bright reader and opaque blue control on the second tile of each scheduled PNG. |
| `foreground=owner` | Capture mixed-home crops while viewing the capture colony. |
| `foreground=unbanded` | Set `upperLevels` and `lowerLevels` to zero in the disposable profile so the framework's initial map is unbanded. The fixture generates the banded home, returns to an unbanded foreground before rendering it, and checks the first background edit without the gameplay renderer installed. |
| `mixedComparison=1` | Record two mixed crops and report native and upper pixels for an older build or startup refusal. |
| `foreground=unbanded`, `smoothedEdge=1` | Exercise both intermediate 4,032-wide frames when the 126-cell map crop grows by one row. Check bounds, dimensions, the lower edit and upper strip. |
| `foreground=unbanded`, `atlasRim=1` | Compare the first scheduled PNG with a repeat after actual gameplay installs coverage, then disable each shadow flag in turn. Check the rim pixels, an unaffected neighbor, live material alpha and coverage hook counts. |
| `workerFault=first`, `allocation`, or `second` | Inject a managed refusal before allocation, after the first private allocation, or on tile two before queue submission. The tile-two control deliberately emits the exporter's capture failure. Check the real task, private image detachment, absence of a partial file and the next ordinary scheduled file. |
| `workerFault=broken-second` | Deliberately break the tile-two injection precondition. Expect a failed framework assertion because the intended managed fault was never armed. This control checks that an incidental worker failure cannot satisfy the `second` test. |
| `foreground=owner` and `startup=missing` or `startup=rollback` | Remove and restore a real prerequisite or interrupt partial installation in a disposable session. Verify rollback, the legacy Harmony owner and an ordinary scheduled file. |

The scenario forces scheduler eligibility and then waits for the real map
component to queue and save each file. It checks the decoded background JPG
against concrete and restored PNGs, checks same-level smoothing and a scheduled
level change, and verifies that a manual request preserves scheduler history.
It then checks two ordinary mixed-home exports and the next stacked export.
At 32 pixels per cell the mixed pair must change all 9,216 native lower
pixels, preserve a solid upper strip and leave the upper opening unchanged.
All files go to the framework's disposable output directory.
