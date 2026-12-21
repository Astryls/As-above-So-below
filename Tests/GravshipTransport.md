# Stacked gravship transport

Use the [membership configuration](GravshipMembership.md) with `Tests/GravshipFloors.cs` and case `floors.gravship.travel`. Run once per rotation with a fresh tag and the ground destination. Use only this parameter, varying the value from 0 (north) through 3 (west).

```json
"parameters": { "rotation": "1" }
```

For the paired stair regression, add `"pairedStairs": "true"` to the rotation parameters. Run `floors.gravship.travel` for in-flight reload and direct placement, then `floors.gravship.landing` for native landing and landed reload. Check that both original IDs and reciprocal references survive, with aligned endpoints and one runtime link after placement. Inspect the logs for destroyed things and null keys in `exteriorDoors`.

Run `floors.gravship.stairs` twice on an anchored source.

- With default parameters, the stationary upper end obstructs both surface cells. Confirm the warning and check that the original linked pair remains at home through landing and reload.
- With `"basementStairs": "true"`, the lower end is below the departure path. Only the surface end travels. Check removal of the old basement end and creation of a new reciprocal end at the destination, including its identity after reload.

The fixture adds an upper deck to the anchored 100-cell home. A surface pilot and an upper passenger share horizontal coordinates. Two cargo stacks occupy matching stockpiles, with separate allowed areas. A constructed roof beneath the upper stack tests whether departure exposes open air. A sealed upper cabin carries a temperature reading. The extra column extends beyond the surface deck.

The scenario starts after the ritual, exercises the console and tile picker, and lets the controller launch. It checks the native ship, rotates it and saves during flight. After reload it rechecks identities, local offsets, rotation and the retained source.

RWTF has no further native frames after this checkpoint. The adapter removes the ship from the world object list and invokes the controller's placement method directly on a cleared 150-cell map with a basement. A silver stack sits under the overhang. Placement must leave it on the surface and restore the two decks, including the cabin temperature. This isolates placement from landing selection, automatic map clearing and the rest of the landing sequence. Cutscenes are disabled. For the flat regression run the anchored capacity case in the membership instructions.

## Carried passengers and hauling

Use the same adapter and ground fixture with these parameters.

| Case | Parameters | Checkpoint |
| --- | --- | --- |
| `floors.gravship.landing` | `{"rotation":"1","passengers":"true","abandon":"true"}` | After [native arrival](GravshipLanding.md) |
| `floors.gravship.travel` | `{"rotation":"3","passengers":"true"}` | In flight, followed by direct placement as above |

On each deck a neutral visitor waits beside a colonist with a 17-steel haul order and a separate stack of 11. The adapter opens the pre-launch warning directly and checks both names. It lets jobs run under the final floor prompt until both workers hold their stacks. Immediately before Odyssey creates the ship, the adapter sets up an anesthetized colonist in each drafted carrier's arms. Each patient has a distinct allowed area covering the same horizontal freight cell plus a cell beyond the hull.

Check one combined kidnapping penalty and its adjusted goodwill effect, separate steel stacks, empty haulers' hands, and both patients' original IDs, deck positions and assigned areas. Each destination area must contain only its rotated freight cell. This exercises ordered hauling and direct carrying setup. It does not test autonomous hauling, rescue decisions or the launch ritual.
