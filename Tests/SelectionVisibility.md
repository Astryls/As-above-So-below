# Selection visibility

`aasb.selection-visibility` in [StackedRender.cs](StackedRender.cs) checks selection
between the surface and +1 on Mac RimWorld 1.7.5028 rev893. It compares selected
zone and plan outlines and thing brackets against deselected and empty views
through an opening, split cover, full cover and the reopened floor. Unselected
zone tint and plan fill are checked separately, alongside a lower-terrain swap
that verifies the cover. The case exercises a synthetic pointer with the real
selector, checks off-floor edit guards and performs own-floor edits. Native
reload checks that the probes were removed. OS input delivery, drag gestures,
and selection persistence across saves are outside this case's scope.

## Run

Use RWTF host and SDK f88f282 or a compatible revision with rendered native
progression. Stage the ordinary mod package (`1.7`, `About`, `Defs`, `Languages`,
`Textures`, `LoadFolders.xml`, `LICENSE`) on Scratch. Use the default lower-floor
cache setting, Harmony, Core and the RWTF bridge. Start from a private standalone
copy with Steam disabled, no DLC or Control, and no staged test defs or shaders.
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
Require all checks to pass, Steam initialization to fail, and the private game
and lease to be released before starting the next arm. Retain the game and
launcher logs through shutdown.
