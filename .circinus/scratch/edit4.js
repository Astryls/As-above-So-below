const fs = require("fs");
const p = "Source/V2/ABDevTools.V2SelectionProbe.cs";
let s = fs.readFileSync(p, "utf8");
function rep(a, b) { if (!s.includes(a)) throw new Error(a.slice(0, 60)); s = s.replace(a, b); }
rep(`    /// <summary>
    /// Reported on 1.7: from a sky level, a thing selected on the level below gets no
    /// selection brackets, and the click-and-drag rectangle does not draw. Selection itself
    /// works. This records what each draw path saw so one run says which half is failing:
    /// the bracket lift (did it run, did it lift the position into the viewed band) and
    /// the drag box (was it active and valid, which rect, which GUI colour).
    /// </summary>`, `    /// <summary>
    /// Reported on 1.7 (run #5): from a sky level, a thing selected on the level below got no
    /// selection brackets. This says whether the bracket drawer reaches the lift, how many of
    /// its calls and pivot reads the transpiler rewrote, and where each selected thing's
    /// bracket lands against the view.
    /// </summary>`);
rep(`            foreach (object o in Find.Selector.SelectedObjects)
            {`, `            try
            {
            foreach (object o in Find.Selector.SelectedObjects)
            {`);
rep(`            // The probe's own Calc calls above are not the draw path's: put its readout back.
            Patch_SelectionBrackets_ABBelow.calls = drawCalls;
            Patch_SelectionBrackets_ABBelow.localized = drawLifts;
            Patch_SelectionBrackets_ABBelow.lastIn = drawIn;
            Patch_SelectionBrackets_ABBelow.lastOut = drawOut;`, `            }
            finally
            {
                // The probe's own Calc calls above are not the draw path's: put its readout back.
                Patch_SelectionBrackets_ABBelow.calls = drawCalls;
                Patch_SelectionBrackets_ABBelow.localized = drawLifts;
                Patch_SelectionBrackets_ABBelow.lastIn = drawIn;
                Patch_SelectionBrackets_ABBelow.lastOut = drawOut;
            }`);
s = s.replace("using System.Reflection;\n", "").replace("using HarmonyLib;\n", "");
fs.writeFileSync(p, s);
console.log("ok");
