---
class: AsAboveSoBelow.ABFloorChooser
file: Source/V2/ABFloorChooser.cs
code: 47750c265588
---
Draws the floor count controls, and adds them below vanilla's options in the advanced settings for a new game. DrawControls and ControlsHeight are shared by the settlement dialog, the gravship dialog and the Floors tab in the mod settings, so a change to the rows shows in all four places and both methods must agree on the height. The height always includes the performance warning, so ticking the checkbox moves nothing. CheckboxRight is where the checkbox column ends; the Floors tab uses it to line up its own checkbox. The section is hidden when the start tile is in space, unless ABOrbitRules supports that start. A disabled step button is dimmed by colour, because the pieces of vanilla's button texture overlap and show a cross when they are transparent.
