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
