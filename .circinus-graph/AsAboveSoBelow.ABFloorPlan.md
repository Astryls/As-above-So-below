---
class: AsAboveSoBelow.ABFloorPlan
file: Source/V2/ABFloorPlan.cs
code: a2549903fa2e
---
Works out how many floors a new map gets. Defaults come from the current game's ABGameComp, or from the mod settings before a game exists, and Normalize clamps them to the limit of 7 floors, or 16 when more are allowed. When the total is too high, floors above win and basements are cut. The 16 is the size of fixed arrays in the stacked renderer, so it cannot be raised here alone. Space tiles get no extra floors unless ABOrbitRules supports the start.
