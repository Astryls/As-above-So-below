# Gravship construction on upper floors

Use RimWorld 1.7 with Odyssey, Harmony and the mod enabled. Add the mod assembly to the framework extension references. Merge this fragment into the local RWTF config.

```json
{
  "fixtureMode": "scenario",
  "fixtureContract": {
    "id": "foundation-0",
    "version": "1",
    "intent": "generated desert functional fixture",
    "horizonTicks": 10000,
    "capabilities": [
      "generated-map",
      "named-subjects",
      "environment",
      "save-reload"
    ],
    "interventions": [
      "storyteller-disabled",
      "random-diseases-disabled",
      "random-mental-states-disabled",
      "fixed-weather-temperature",
      "setup-pawn-world-retirement",
      "ambient-wildlife-disabled"
    ],
    "invariants": {
      "population": 1,
      "mapSize": 100,
      "outdoorC": 21
    }
  },
  "progression": {
    "mode": "native-frames-v1",
    "frameLimit": 9000,
    "wallSeconds": 240
  }
}
```

Run with a fresh tag on the standalone test installation.

```sh
rwtf --config "$CONFIG" build --version 1.7 --adapter "$PWD/Tests/GravshipConstruction.cs"
rwtf --config "$CONFIG" run --version 1.7 --case floors.gravship.build --ticks 9000 --timeout 300 --rendered --tag "$TAG"
rwtf --config "$CONFIG" validate "$WORKSPACE/runs/$TAG"
```

Use `parameters.baseline` set to the string `"true"` only when testing the unmodified 5ecf80c build. The baseline expects upper placement refusal and checks the historical terrain behavior with directly seeded foundations after reload.

The fixture supplies a ground engine, its starting foundation and active extender, stairs, supporting roofs, a skilled builder and materials. It sets the engine inspection flag. The designator must accept each order before designation. The builder receives jobs from the vanilla construction work givers, with both material counts verified on the completed frame. The upper edge rests on a roof beyond the surface foundation. Adjacent open air and unroofed wall tops remain ineligible.

The scenario checks the foundations again after reload. It then uses direct terrain calls on empty cells to compare roof loss with no foundation, a bare foundation and a finished foundation. These controls exercise terrain ownership independently of deconstruction jobs. The test excludes automatic work selection, active upper-floor facility links, ship membership and flight.
