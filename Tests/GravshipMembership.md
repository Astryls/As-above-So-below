# Gravship membership and flat launch controls

Use the [construction fixture configuration](GravshipConstruction.md) with population **0**, and include both Harmony and the mod DLL in extension references. Use Odyssey 1.7, standalone rendered native frames, a fresh workspace for each adapter and a fresh tag per run.

For the flat control use `Tests/GravshipFloors.cs` and case `floors.gravship.surface`. Use the following parameters and repeat with each combination of `abandon` and `thick`.

```json
"parameters": { "capacity": "true", "abandon": "false", "thick": "true" }
```

The scenario expands an in-range deck around the working engine, reads the actual support stat and compares the ordered loose and valid sets at support minus one, at support, and one and ninety over. It reads the native cell colours and confirmation dialog. It marks the last valid cell with gold and the first excess cell with steel. Both runs exercise the thick roof warning. Only the thick run keeps that roof for takeoff. The test uses the console after the ritual and flies via native picker and landing callbacks. An anchored run reacquires the empty original map. With no anchor, validation switches to the 150-cell destination and checks the single pilot by ID. Both repeat cargo and source checks after reload.

For the stacked case clear the parameters, use `Tests/GravshipMembership.cs` and case `floors.gravship.membership`. This direct API scenario supplies foundations and changes barriers. It uses the real overlay with the substructure designator selected, then saves and reloads. Inspect `field-0.png` through `field-3.png` in the run directory. This case excludes stacked flight, construction jobs and upper facility activation.

```sh
rwtf --config "$CONFIG" build --version 1.7 --adapter "$PWD/Tests/$ADAPTER.cs"
rwtf --config "$CONFIG" run --version 1.7 --case "$CASE" --ticks 9000 --timeout 300 --rendered --tag "$TAG"
rwtf --config "$CONFIG" validate "$WORKSPACE/runs/$TAG"
```

## Equipment and extender coverage

Use the same standalone rendered configuration and adapter as the stacked case, with case `floors.gravship.facilities` and empty parameters. The scenario generates a surface, a basement and five upper levels. It supplies the foundations and buildings directly, finishes Basic Gravtech for the build designator, fills the tank and calls the thruster's native rare tick after changing its exhaust path. Power and shield charging advance in game frames.

Check the extender designator on +2, the active field on +4 and the cutoff at +5. The case compares the console that wins during spawn and during relinking, including a tie on horizontal distance. A machining table and two cabinets check ordinary facility links. A natural roof blocks the sole path to the upper decks, then its removal restores support. A second extender exercises loose support before removal of both providers. After the first extender returns, the scenario checks six linked equipment types, thrust range and remaining fuel before and after save and reload.

The adapter records native link endpoints while switching from +4 to ground with the console selected, then to +2 with the engine selected. Inspect `equipment-link-0.png` and `equipment-link-2.png` for those views.

Inspect `equipment-console.png` for the selected upper console, `equipment-engine.png` for the overlapping field on +2 and `equipment-extended.png`, `equipment-blocked.png` and `equipment-restored.png` for the +4 overlay. This case covers placement checks, activation and fuel consumption. It excludes construction jobs, piloting, launch direction in flight, shield interception and third-party equipment.

After reload the equipment fixture expires the earlier fuel check’s cooldown. It verifies the surface engine can launch from an upper console, then minifies the engine and places that same engine on +2 using the spawn API. Its extender, fuel and thrust must still work, but launch must be refused with and without a grav anchor. This exercises the reinstall result without running a hauling job.
