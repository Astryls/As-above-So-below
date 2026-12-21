# Rendered gravship flight

Use the [membership fixture](GravshipMembership.md), `Tests/GravshipFloors.cs`, the 1.7 rendered runner and 9000 native ticks. Run each row under a fresh tag. Leave `TO` at ground.

| Case | Parameters |
| --- | --- |
| `floors.gravship.surface` | `{"flightView":"surface","capacity":"true","abandon":"true"}` |
| `floors.gravship.landing` | `{"flightView":"surface","rotation":"1","abandon":"true"}` |
| `floors.gravship.landing` | `{"flightView":"upper","rotation":"0","abandon":"true"}` |

The fixture starts after the ritual. It drives the pilot console and enabled picker and confirmation buttons with native cutscenes on. It skips nearby settlement candidates so world travel spans multiple ticks. The stacked landing fixture still exercises the move designator and obstruction checks. Flight leaves Odyssey's thruster list intact. The landing preview checks the packed upper thruster in all four orientations.

For the upper run the adapter supplies a Page Up event directly to the floor input component on the source map and selects +1 before confirming the landing marker. During each stacked cutscene it supplies a floor key while the camera is locked. Check that the key is left unconsumed. The normal landing marker jumps to the engine floor before the cutscene.

Inspect the `flight` events in `events.jsonl` for tick, ship ID, endpoints, native traveled fraction and world DrawPos. Each changed fraction must move the same ship forward in planet view. The unanchored runs require a mapless interval. Inspect `flight-*.png` in numeric order to see both cutscenes and the world transition. Verify that the camera follows the engine floor and the ship stays visible until it flies away. The adapter checks landed identities and repeats them after reload.

The stacked runs paint the lower steel tiles red and the upper tiles blue. Inspect `departure.png` and `arrival.png` for the ship textures used by Odyssey. The adapter records both native masked images before compositing. It compares all 178 occupied cell centers against the expected source deck and checks that no output pixel is opaque where both sources are transparent. This preserves native hull edges and avoids assuming fixed lighting. It rotates the samples with the landing marker. Check the upper cabin, freight and thruster in the moving image. The gold stack on the upper wing must be visible above the stationary silver. Both items must keep their identities and floors after reload.

Use the [upper equipment landing case](GravshipLanding.md) to isolate upper propulsion. The cutscene cases omit the launch ritual and third-party camera and scheduling mods.
