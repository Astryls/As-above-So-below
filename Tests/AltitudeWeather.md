# Altitude weather baseline for #243

The results and reproduction below describe the pre-removal game behavior.
Use the fixture at commit `caa854b5bb09366a5e2fa40a6ce1bbf9d4ac2425`
to reproduce those results. The current fixture uses the same config and
expects every outdoor floor and off-map HUD read to report the 12 °C map
temperature in both arms. The Standard arm exercises both nonzero saved
snapshots and live settings. It also checks warm and cool room temperatures,
zero snow buildup during warm rain, map-temperature melt, and a checkpoint
reload with the saved snow and climate snapshots.

`aasb.altitude-weather` runs against the production AASB assembly from
`b25c9557564d90a18e8a84427643430af14082f2`. The adapter creates a seven-floor Desert
settlement and compares the shipped all-zero defaults with the shipped Standard
preset. The preset is applied only during generation, then the adapter restores
the live settings. Measurements for Standard therefore exercise the saved map
climate against live defaults. Each configuration starts a fresh game.

The fixture fixes the surface at 12 °C, checks generation snow before making
test pads, and uses a warm enclosed room on +3. It samples native cell temperature
and the actual HUD getter with a controlled mouse cell. In steady rain without
native snowfall, it records precipitation draw dispatch and the material alpha
for each viewed floor, then advances native game ticks to test ground accumulation.
A roofed outdoor cell, an enclosed room and an unroofed cell directly below a
solid upper floor distinguish the legacy coverage rules. After changing to clear
weather, it starts the snow probes at equal depths and measures melt after a full
cell sweep. The framework reload checks saved climate, snow, temperature and
colonist identity in a replacement game.

## Vanilla paths checked

- `GenTemperature.TryGetTemperatureForCell` resolves the cell through native room
  temperature. `Room.UsesOutdoorTemperature` distinguishes thermally open rooms.
  Vanilla `GlobalControls.TemperatureString` selects an indoor or outdoors label
  and reads room or map temperature. The case also checks the AASB current-floor
  readout when the pointer is beyond the map edge.
- `SteadyEnvironmentEffects.SteadyEnvironmentEffectsTick` sets outdoor melt
  from the map's outdoor temperature and visits consecutive shuffled cells.
  `DoCellSteadyEffects` uses room temperature for interior melt and checks the
  local roof for outdoor snowfall. The indoor and outdoor probes enter those
  paths through actual game ticks. The adapter calls neither the climate postfix
  nor the snow internals under test.
- `WeatherManager.DrawAllWeather` dispatches weather workers for the map.
  `SkyManager.SkyManagerUpdate` sets overlay color and alpha before the dispatch
  probe. Visibility evidence covers precipitation draw calls with positive
  material alpha during steady weather. Pixel-level masking, animation and
  weather fades are outside this fixture.

## Reproduce

Use RimWorld 1.7, RWTF host and SDK `f88f282bf1aece42ab9271aaef5c947cabd040fb`,
a Steam-disabled standalone game, Harmony and the AASB baseline package.
Stage ordinary AASB runtime content and its Release DLL on Scratch. Use a
disposable profile and the shared game lease. The recorded run used a private
copy of the standalone snapshot because the shared Mods directory already
exposed a different AASB package.

Supply two local JSON files with the same local absolute launcher, game, SDK,
workspace, and mod paths. The relevant config fields are below. Use
`"standard"` instead of `"default"` for the second file.

```json
{
  "schemaVersion": 1,
  "launcher": "/scratch/launch.py",
  "workspace": "/scratch/weather-workspace",
  "sdkSource": "/sdk/RimWorldTestFramework",
  "games": {
    "1.7": {
      "root": "/scratch/Game",
      "managed": "/scratch/Game/RimWorld.app/Contents/MacOS",
      "extensionReferenceMode": "runtime"
    }
  },
  "mods": [
    {"packageId": "brrainz.harmony", "path": "/mods/Harmony"},
    {"packageId": "astryl.AsAboveSoBelow2", "path": "/scratch/mod"}
  ],
  "extensionReferences": [
    "/mods/Harmony/1.7/Assemblies/0Harmony.dll",
    "/scratch/mod/1.7/Assemblies/AsAboveSoBelow.dll"
  ],
  "initialWorldRecipe": "finite-no-pawn-v2",
  "fixtureMode": "scenario",
  "fixtureContract": {
    "id": "aasb-altitude-weather",
    "version": "1",
    "intent": "Exercise temperature and snow on a terrestrial seven-floor map",
    "horizonTicks": 7000,
    "capabilities": ["generated-map", "environment", "save-reload"],
    "interventions": [
      "controlled-generation-temperature", "prepared-floor-and-roof-probes",
      "isolated-weather-and-wildlife", "controlled-room-temperature",
      "controlled-hud-mouse-cell", "observed-overlay-dispatch", "prepared-melt-depth",
      "direct-weather-transitions"
    ],
    "invariants": {"bandCount": 7, "surfaceBand": 3, "surfaceC": 12}
  },
  "parameters": {"climate": "default"}
}
```

From the source checkout, set `evidence` to the local directory with the two
configs and `workspace` to the common configured RWTF workspace. Use fresh tags.

```sh
export PYTHONPATH=/sdk/RimWorldTestFramework/src/python
python3 -m rwtf --config "$evidence/default.json" build --version 1.7   --adapter "$PWD/Tests/AltitudeWeather.cs"
for climate in default standard; do
  python3 -m rwtf --config "$evidence/$climate.json" run --version 1.7     --case aasb.altitude-weather --ticks 600 --rendered --timeout 320 --tag "$climate"
  python3 -m rwtf --config "$evidence/$climate.json" validate "$workspace/runs/$climate"
done
```

The fixture covers one terrestrial biome with controlled weather, temperature
and test geometry. The save includes one colonist for the upgrade check.

## Recorded results

Both arms passed 85 framework checks with zero failures on RimWorld
`1.7.5028 rev893`. The harness confirmed Steam startup failed, reported zero
unexpected errors, and audited clean process and mod-link cleanup. The Waylith
runtime emitted native allocation warnings during shutdown.

| Observation | Default | Standard |
| --- | --- | --- |
| Outdoors, floors −3 through +3, in °C | 12, 12, 12, 12, 12, 12, 12 | 6, 6, 6, 12, 5, −4, −23 |
| Generation snow | Zero on all floors | 332 cells on +2 and 586 on +3, with maximum depths 0.2 and 1.0 |
| Rain buildup | Zero on all probes | +2 and +3 accumulated 0.046 at their centre probes |
| Precipitation draw during rain | Rain on 0 through +3, none underground | Rain on 0 and +1, snow on +2 and +3, none underground |
| Clear weather after starting at 0.8 snow depth | 0.7304 on every outdoor floor | 0.77912 underground, 0.7304 on 0, 0.7855 on +1, and 0.8 on +2 and +3 |

In both arms the +3 room and its HUD read 21 °C during the controlled temperature
probe. Its indoor snow then melted in clear weather. The Standard roofed
outdoor probe and enclosed room remained at zero depth during rain. The
unroofed +2 probe with solid terrain on +3 directly above accumulated about
0.048. This records the legacy behavior of the roof check in
`Patch_SteadyEnvironmentEffects_ABBandSnow.Postfix`. If the coverage rule changes,
keep the roof and upper-floor-only probes distinct.

The run directories are `private-workspace/runs/default-3` and
`private-workspace/runs/standard-2` below the local Scratch evidence directory.
Read `events.jsonl`, `game.log`, `manifest.json` and `result.json` in each.
The earlier `standard-1` attempt exposed invalid fixture geometry. The three
basement probes were in thermally indoor rooms, and the one-cell upper room
failed preconditions. The accepted runs used open strips to the map edge
underground and a supported three-by-three interior upstairs.

`LegacyStandard243.rws` is a byte-for-byte copy of the Standard checkpoint
reloaded by RWTF at tick 6310. Its SHA-256 is
`39552a007eb996ef603ad12ddb3c8eacf8b9a96876305fd136271c442d54c749`.
Copy it into the Saves folder of a disposable profile. Keep the run's package
order of Core, RWTF bridge, Harmony and AASB, and swap in the candidate AASB
package for the upgrade test. The seven-floor settlement is map ID 1, tile 259.
The save also contains RWTF's starting placeholder map. The legacy settlement
contains the Standard sky and deep climate tables and 0.8 snow depth on the
+3 centre probe at `(42, 0, 558)`. The same-assembly reload verified both the
saved snow and the −23 °C readout after reapplying the controlled 12 °C surface.
On an ordinary load the outdoor temperature follows the world and season.
