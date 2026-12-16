# Selection visibility

`aasb.selection-visibility` in [StackedRender.cs](StackedRender.cs) checks selection
between the surface and +1 on Mac RimWorld 1.7.5028 rev893. It compares selected
zone and plan outlines and thing brackets against deselected and empty views
through an opening, split cover, full cover and the reopened floor. Unselected
zone tint and plan fill are checked separately, alongside a lower-terrain swap
that verifies the cover. The case exercises a synthetic pointer with the real
selector, checks off-floor edit guards and performs own-floor edits. Native
reload checks that the probes were removed. OS input delivery and selection persistence
across saves are outside this case's scope.

At the pinned resolution and zoom, each 50 × 50 corner of the 112 × 112
bracket box must change by at least 40 pixels. The central 22 × 22 area
allows at most four changed pixels. This catches whole-cell substitutions
but can miss changes confined to the outer part of the cell. Covered views allow at most four
changed pixels across the entire box.

More than half of each visible zone or plan edge strip must change. This
rejects outlines that show just the ends of an edge. Both the selected and
reopened views are compared with both deselected controls. After reopening,
the original selected view and the reopened view must also agree within four
changed pixels across the subject box. The bracket and
edge checks ignore channel differences of eight or less.

In the `exposed` view, one open column separates the object from the cover.
The `half` view covers the object's own column. For zones and plans,
the case clicks both the covered centre and the adjacent open cell to the west.
Only the open cell should select the lower zone or plan. With steel in an open
stockpile, the first click should select the steel and the next the stockpile.

The synthetic drag box ends outside both marks, so a single click at release
cannot satisfy the test. It checks growing zones, stockpile exclusion and
plans of two colors on the same floor and through open, split and solid cover.
Vanilla scans both plans and retains the last one. A mixed-floor drag must
retain the upper plan on the final row after scanning both lower plans.
The case also invokes double-click selection for growing zones and checks
that fog hides a lower zone and steel takes priority over zones.

The edit checks test expansion and shrink eligibility at lower coordinates.
The projected upper cell starts empty, so its shrink refusal alone proves
nothing about cross-floor protection. The scenario also checks that shrinking
an upper mark leaves the lower footprint unchanged. It does not test expansion
at the projected upper cell.

## Run

Use RWTF host and SDK f88f282 or a compatible revision with rendered native
progression. Stage the ordinary mod package (`1.7`, `About`, `Defs`, `Languages`,
`Textures`, `LoadFolders.xml`, `LICENSE`) on Scratch. Use the default lower-floor
cache setting, Harmony, Core and the RWTF bridge. Start from a private standalone
copy with Steam disabled, no DLC or Control, and no staged test defs or shaders.
Keep the pointer off the game window and avoid input during capture.
Use a disposable colony. The scenario changes terrain, weather, time and display
settings and removes the probes without restoring the original map.
Use the host game lease and run both arms serially with fresh disposable profiles.

Save this example as `keep-0.json` with real absolute paths. For `keep-1.json`,
copy it, set `workspace` to `/scratch/selection/keep-1` or another new absolute
directory, and set `parameters.keep` to `"1"`. All other parameters match.
The value `"0"` forces live draws, and `"1"` exercises retained draws.

```json
{
  "schemaVersion": 1,
  "launcher": "/standalone/launch.py",
  "workspace": "/scratch/selection/keep-0",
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
  "progression": {"mode": "native-frames-v1", "frameLimit": 30000, "wallSeconds": 420},
  "parameters": {
    "biome": "TemperateForest", "hilliness": "Mountainous", "seed": "71001",
    "width": "126", "tile": "13", "upper": "3", "keep": "0"
  }
}
```

From the repository root, run these commands for each config. Set `run` to
`$workspace/runs/$tag` with the workspace from that config and a fresh tag.

```sh
rwtf --config "$config" build --version 1.7 --adapter "$PWD/Tests/StackedRender.cs"
rwtf --config "$config" run --version 1.7 --case aasb.selection-visibility --rendered --ticks 20000 --timeout 510 --tag "$tag"
rwtf --config "$config" validate "$run"
```

Review the `selection-result` events and the PNGs named by `selection-shot` in each run.
Require all checks to pass and verify Steam stayed uninitialized. Release the
private game and lease before starting the next arm. Retain the game and
launcher logs through shutdown.
