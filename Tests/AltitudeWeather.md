# Altitude weather regression for #243

The fixture generates a seven-floor Desert settlement at −12 °C on a tile
with a warm vanilla seasonal history. It expects zero generated snow on this
tile, where vanilla's seasonal generation rules do not seed snow.

The fixture checks these outcomes through the game entry points.

- Native cell temperature and the HUD report the same outdoor temperature across
  floors and beyond the map edge. The roofed upper room reports its own 4 °C and
  21 °C temperatures.
- Warm rain at 12 °C and rain at −12 °C leave total map snow depth at zero.
  Rain dispatches the active vanilla rain overlay from the surface through +3.
- Gentle snow at −12 °C accumulates on exposed floors 0 through +3, including
  through gaps in the floors above. A local roof, a solid upper floor, a solid
  floor beyond an intervening gap and an enclosed room all stay clear. Coverage
  probes distinguish local roofs and projected terrain using `ABBands.IsSolid`.
  A deliberately unroofed underground probe also stays clear. The native snow
  overlay dispatches from the surface through +3. Rain and snow overlays are
  suppressed on underground views.
- In clear weather at 12 °C, outdoor test snow melts at vanilla's map rate per
  cell visit and the upper interior melts by its room temperature. The framework
  reload preserves peak snow and colonist identity.
- The colony retains the configured wind factors from generation after the
  settings are restored and after the checkpoint reload.

Vanilla's `DoCellSteadyEffects` checks the local roof before invoking
`AddFallenSnowAt`. AASB checks for solid overhead terrain only when vanilla
adds fallen snow, using the live geometry on each higher floor in the column.
Vanilla calculates snowfall noise and depth and handles melt. The overlay checks
observe calls to the current weather worker's overlay instances with positive
material alpha. Per-pixel masking, animation, fades, rain wash and other rain
side effects are outside this fixture.

## Reproduce

Use RimWorld 1.7, RWTF host and SDK `f88f282bf1aece42ab9271aaef5c947cabd040fb`,
a Steam-disabled standalone game, Harmony and the AASB package under test.
Stage ordinary AASB runtime content and its Release DLL on Scratch. Use a
disposable profile and the shared game lease. The recorded run used a private
copy of the standalone snapshot because the shared Mods directory already
exposed a different AASB package.

Save a local `weather.json` and substitute absolute paths for the launcher,
game, SDK, workspace and mods.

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
    "version": "3",
    "intent": "Exercise temperature and snow on a terrestrial seven-floor map",
    "horizonTicks": 9600,
    "capabilities": ["generated-map", "environment", "save-reload"],
    "interventions": [
      "controlled-generation-temperature", "prepared-floor-and-roof-probes",
      "isolated-weather-and-wildlife", "controlled-outdoor-temperature", "controlled-room-temperature",
      "controlled-hud-mouse-cell", "observed-overlay-dispatch", "prepared-melt-depth",
      "direct-weather-transitions", "configured-generation-wind"
    ],
    "invariants": {"bandCount": 7, "surfaceBand": 3, "surfaceC": 12, "coldC": -12}
  }
}
```

From the source checkout, set `evidence` to the directory containing the JSON
file and `workspace` to the workspace configured in that file. Use a fresh
`weather_tag` for each run.

```sh
export PYTHONPATH=/sdk/RimWorldTestFramework/src/python
python3 -m rwtf --config "$evidence/weather.json" build --version 1.7 \
  --adapter "$PWD/Tests/AltitudeWeather.cs"
python3 -m rwtf --config "$evidence/weather.json" run --version 1.7 \
  --case aasb.altitude-weather --ticks 600 --rendered --timeout 320 --tag "$weather_tag"
python3 -m rwtf --config "$evidence/weather.json" validate "$workspace/runs/$weather_tag"
```

The fixture covers one terrestrial biome with controlled weather, temperature
and test geometry.

## Historical baseline before phases 2 and 3

The historical fixture at `caa854b5bb09366a5e2fa40a6ce1bbf9d4ac2425` ran against
production AASB `b25c9557564d90a18e8a84427643430af14082f2`. It generated both
arms at a controlled 12 °C surface temperature. The Standard arm applied its
preset during generation and restored live defaults before taking measurements.
Its rain scenario had zero native snowfall.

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
`Patch_SteadyEnvironmentEffects_ABBandSnow.Postfix`.

On the phase 2 build `9db5958d55d2c9f5623b24333b22754f5cd0d16d`, a separate
native snowfall probe used Gentle Snow at −12 °C with its rain rate temporarily
zeroed to isolate vanilla snowfall from legacy rain conversion. The exposed +3
probe accumulated 0.0368, the locally roofed probe stayed at zero, the unroofed
+2 probe under a solid +3 floor accumulated 0.05187 and the nearby +2 probe
under a gap accumulated 0.05021. These are snow depths after two cell sweeps.
The recorded run is `baseline-workspace/runs/native-baseline` in the phase 3
Scratch evidence directory.

The pre-removal run directories are `private-workspace/runs/default-3` and
`private-workspace/runs/standard-2` in the original baseline evidence directory.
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

## Historical save upgrade

Open the disposable copy with the candidate and check the seven-floor settlement,
its colonist and the 0.8 snow depth at `(42, 0, 558)` before advancing time.
After the next native room temperature update, compare outdoor temperatures on
all seven floors to the map's outdoor temperature. Let the game tick in
above-freezing weather until the existing snow starts to melt. Save under a
new name and reload it. Verify the same settlement and colonist, the new snow
depth and the original wind snapshot. The rewritten map XML should contain `AB2_climateWind` with the old
values and omit `AB2_climateSky` and `AB2_climateDeep`. Verify the original
file's SHA-256 again after the run.

To check settings compatibility, start the candidate with a disposable
`Mod_*_ABMod.xml` using the legacy `bandTemperatureOffsets`, `skyTempOffsets`
and `deepTempOffsets` keys and nondefault `skyWindFactors`. Confirm the Wind
tab shows those wind factors, then write and reload the settings. The rewritten
file should preserve `skyWindFactors` and omit the three temperature keys.

## SimpleFX compatibility

Build the same adapter and run `aasb.simplefx-weather` for 600 exercise
ticks with `--rendered`. Use the weather config above and replace the
fixture contract's ID with `aasb-simplefx-weather` and its intent with
`Exercise the registered SimpleFX hooks on a generated settlement`. Append
these four interventions to the existing contract.

- `controlled-camera-rectangle`
- `controlled-world-tile-temperature`
- `temporary-nonbanded-map`
- `scoped-simplefx-settings-and-observers`

Select Vapor Revaporized (Workshop-3238776309, 1.7) and a Splashes package
that exposes `SimpleFxSplashes.SplashesUtility.ProcessSplashes(Map)` in the
mod list. A disposable local assembly with that method can verify the
Splashes prefix's dispatch when the matching package is unavailable.
For the standalone AASB startup check, omit both packages and set
`"parameters": {"simplefx": "absent"}`.

The probe checks Harmony's registered prefixes and observes which original
methods execute and which Vapor flecks reach the game's fleck manager. It
calls the real Vapor method with controlled samples and runs the vanilla
steady-effects entry point on a heated and cooled room. The fixed camera
rectangle puts hidden and invalid cells inside Vapor's expanded view to
isolate floor filtering. The world tile temperature and AASB map outdoor
temperature are independent in the Vapor settings check. The probe calls
Splashes at surface, upper, underground and nonbanded views.
