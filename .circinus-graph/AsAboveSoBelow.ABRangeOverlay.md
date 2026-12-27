---
class: AsAboveSoBelow.ABRangeOverlay
file: Source/V2/ABRangeOverlay.cs
code: cdf1b7141b9e
---
Works out which cells of the viewed floor belong in a range outline, for weapons, turrets and jump packs, when the caster may stand on another floor. Each cell is judged as the cell a click there goes to (ABCombatAbilities.TryPreviewCell, shared with the Skip and Flameball outlines), with the same solver the shot or jump uses, so outline and click must agree. That matters over Space down to the lowest floor, where the click stays on the viewed floor. The list ReachSet returns is the cache itself: draw it, do not keep or change it. It refreshes every 30 ticks or 120 frames, so a change to the map can show a moment late. ABShaft's counters are put back after a paint, or the combat report would count outline cells as shots.
