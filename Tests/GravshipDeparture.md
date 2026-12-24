# Obstructed departure

Use the standalone Odyssey 1.7 rendered [membership fixture](GravshipMembership.md) with zero population, both extension references and an empty parameters object. Select `Tests/GravshipDeparture.cs`, case `floors.gravship.departure`, 9000 ticks and 300 seconds.

This is a direct API test starting immediately after the ritual. It calls the console and Odyssey's own dialog and tile picker callbacks. It uses a three-level desert map, a fueled engine, the selected console, six thrusters and a drafted pilot. A wall on a stationary floor sits between two traveling decks. The upper deck has another way to reach the engine. The adjoining lower spur has none.

The test checks the ship with no obstruction, isolated mountain terrain and a thick roof directly on the deck. It checks that a power column and a riser on a hull wall travel under a roof, although each puts a connector on the rooftop above. A riser stays when its wall is blocked or stands off the ship. A real conduit on the rooftop still blocks, alone or beside a connector. The column and the riser stay aboard for the flight. It cuts off the engine, selected console, tanks and thrusters in turn. It temporarily expands the deck beyond support, then returns to the original size. It moves the pilot onto the spur for the unanchored warning and returns them before launch. The anchored path checks Back, cancellation, changes before commitment and no fuel or tree effects on refusal. The accepted trip checks retained foundations, obstruction and cargo by ID and the native ship in flight, then repeats those checks after reload. This case ends in transit. It does not run the ritual or simulate autonomous survival.

For the unobstructed stacked flight control, use the [transport case](GravshipTransport.md) with rotation 0.

For an isolated control set `"parameters": {"bare":"true"}`. This removes generated doors from the desert source map before warmup, records their count and checks their absence before launch. All original checks still run. It does not avoid #273: on 1.7.5041 `bare` hit it in 3 of 3 runs.

Every anchored takeoff logs the vanilla #273 error from the source map's vacuum rebuild ([#377](https://github.com/ZadesSC/As-above-So-below/issues/377)). The scenario declares it as a known game error, so a match is recorded as `expected-log-error` and does not fail the run. Any other error still fails it.
