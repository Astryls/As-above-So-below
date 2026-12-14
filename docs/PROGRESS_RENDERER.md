# Progress Renderer exports

The existing Progress Renderer level setting selects the floor for a capture.
The exporter uses that floor's corner markers, or its playable rectangle if
there are fewer than two markers. A supported capture includes visible lower
floors through openings in the selected floor, with the game's depth tint and
lighting. This applies to manual requests and to scheduled requests for loaded
colonies, including a colony in the background. A queued capture uses its own
prepared rectangle if the player changes levels. Scheduled crops still smooth
within a level. A change of levels starts at the new crop.

The stacked extension is qualified on RimWorld 1.7.5028 rev893 on Mac with
Progress Renderer module `8e525d62-71cc-456f-a28f-e52892d86ba3`. The bridge checks
the exporter and engine binaries before binding private members. A build
mismatch or missing dependency leaves the ordinary exporter available and
logs a warning once. When the exporter is absent, the bridge installs no
export hooks.

A crop that spans levels, for example when **Frame home area** includes cells
on several floors, uses the ordinary export with the requested bounds. The
same fallback applies to streaming JPEG XL, unsupported draw storage, multiple
scene reads per floor and requests that exceed the stacked bridge's budgets. The
warning describes the ordinary export and appears once per reason per session.
The exporter continues to choose its output location and encoding.

## Recording and limits

The exporter still owns the tile targets, command submission, readback and
encoding. The bridge prepares the whole request on the producer and leaves the
original tiles in place until every private plan passes. It uses one worker
job, a reusable color attachment, the exporter's tile depth, and a separate
color attachment per tile extent when a scene reader needs one. The request is
charged for all tiles and layers, including scene-prefix replay. These checks
bound the draw and nominal attachment payload. They do not measure driver
residency or guarantee a safe full-map export at every resolution.

The bridge borrows the exporter's texture and mesh retirement windows. It
releases its task-owned data after the exporter completes the worker, including
when an export iterator is cancelled or no longer advances. A fault after
recording every tile can leave the fence outcome uncertain. The bridge keeps
its private images and declines further stacked jobs in that session. Native
device-loss recovery remains the responsibility of the engine and exporter.
Ordinary gameplay adds no new tick, draw or polling hook.

## Regression

Run `aasb.progress-scheduled-export` through the RimWorld Test Framework on a
disposable rev893 standalone profile with Harmony, the pinned Progress
Renderer and AASB in that order after Core and the framework bridge. Combine the
test sources by appending `Tests/ProgressRendererExport.cs` to
`Tests/StackedRender.cs` in the disposable test directory. Include the exporter
and AASB DLLs as extension references. Use the `StackedFixture` configuration
from the header of `Tests/StackedRender.cs` with width 126, upper 1, lower 1, tile
13, seed 71001, and parameter `second=1` to generate a second banded foreground.
Run the adapter with `--rendered`.

The scenario forces scheduler eligibility and then waits for the real map
component to queue and save each file. It checks the decoded background JPG
against concrete and restored PNGs, checks same-level smoothing and a scheduled
level change, and verifies that a manual request preserves scheduler history.
It then checks two ordinary mixed-home exports and the next stacked export.
All files go to the framework's disposable output directory.
