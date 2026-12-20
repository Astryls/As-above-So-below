# Stacked gravship transport

Use the [membership configuration](GravshipMembership.md) with `Tests/GravshipFloors.cs` and case `floors.gravship.travel`. Run once per rotation with a fresh tag and the ground destination. Use only this parameter, varying the value from 0 (north) through 3 (west).

```json
"parameters": { "rotation": "1" }
```

The fixture adds an upper deck to the anchored 100-cell home. A surface pilot and an upper passenger share horizontal coordinates. Two cargo stacks occupy matching stockpiles, with separate allowed areas. A constructed roof beneath the upper stack tests whether departure exposes open air. A sealed upper cabin carries a temperature reading. The extra column extends beyond the surface deck.

The scenario starts after the ritual, exercises the console and tile picker, and lets the controller launch. It checks the native ship, rotates it and saves during flight. After reload it rechecks identities, local offsets, rotation and the retained source.

RWTF has no further native frames after this checkpoint. The adapter removes the ship from the world object list and invokes the controller's placement method directly on a cleared 150-cell map with a basement. A silver stack sits under the overhang. Placement must leave it on the surface and restore the two decks, including the cabin temperature. This isolates placement from landing selection, automatic map clearing and the rest of the landing sequence. Cutscenes are disabled. For the flat regression run the anchored capacity case in the membership instructions.
