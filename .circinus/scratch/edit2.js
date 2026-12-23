const fs = require("fs");
process.chdir("Source/V2");
function edit(p, pairs) { let s = fs.readFileSync(p, "utf8"); for (const [a, b] of pairs) { if (!s.includes(a)) throw new Error(p + ": " + a.slice(0, 60)); s = s.replace(a, b); } fs.writeFileSync(p, s); }
edit("ABBelowSelectionDraw.cs", [[`            if (pivot >= 0)
            {
                for (int i = code.Count - 1; i > lastCall; i--)
                {
                    if (code[i].IsLdloc() && LocalIndex(code[i]) == pivot)
                    {
                        code.Insert(i + 1, new CodeInstruction(OpCodes.Call, liftPivot));
                        pivotsLifted++;
                    }
                }
            }
            if (pivotsLifted != 2)
            {
                Log.Warning(ABLog.Tag + " selection brackets: lifted the draw pivot at " + pivotsLifted
                    + " site(s), expected 2; brackets of stacked items or zoomed-out pawns seen through the"
                    + " floor may sit off their thing.");
            }`, `            // Both reads or neither: lifting one of the two puts the corners back where they
            // started, or lifts them twice.
            List<int> sites = new List<int>();
            for (int i = lastCall + 1; pivot >= 0 && i < code.Count; i++)
            {
                if (code[i].IsLdloc() && code[i].opcode != OpCodes.Ldloca && code[i].opcode != OpCodes.Ldloca_S
                    && LocalIndex(code[i]) == pivot)
                {
                    sites.Add(i);
                }
            }
            if (sites.Count == 2)
            {
                code.Insert(sites[1] + 1, new CodeInstruction(OpCodes.Call, liftPivot));
                code.Insert(sites[0] + 1, new CodeInstruction(OpCodes.Call, liftPivot));
                pivotsLifted = 2;
            }
            else
            {
                Log.Warning(ABLog.Tag + " selection brackets: found " + sites.Count + " read(s) of the draw pivot,"
                    + " expected 2; left it alone, so brackets of stacked items or zoomed-out pawns seen"
                    + " through the floor may sit off their thing.");
            }`]]);
edit("ABPollutionCount.cs", [[`if (grid.IsPolluted(c) && !grid.EverPollutable(c))`, `if (grid.IsPolluted(c) && !c.GetTerrain(map).canBePolluted)`],
[`Unpollutes every cell that is polluted but no longer pollutable (open air
        /// that was polluted before AB_OpenAir set canBePolluted false).`, `Unpollutes every polluted cell whose terrain cannot be polluted (open air
        /// that was polluted before AB_OpenAir set canBePolluted false). Natural rock over
        /// polluted ground keeps it, as in vanilla.`]]);
edit("ABDevTools.V2SelectionProbe.cs", [[`        private static void Prefix(DragBox __instance)
        {
            if (!__instance.active)`, `        private static void Prefix(DragBox __instance)
        {
            if (!__instance.active || !Prefs.DevMode)`],
[`            int before = Patch_SelectionBrackets_ABBelow.calls;`, `            int drawCalls = Patch_SelectionBrackets_ABBelow.calls;
            int drawLifts = Patch_SelectionBrackets_ABBelow.localized;
            Vector3 drawIn = Patch_SelectionBrackets_ABBelow.lastIn;
            Vector3 drawOut = Patch_SelectionBrackets_ABBelow.lastOut;
            int sinceLast = drawCalls - probeSeenCalls;
            probeSeenCalls = drawCalls;`],
[`            sb.Append("\\n  direct calls just now reached the lift: ")
                .Append(Patch_SelectionBrackets_ABBelow.calls > before ? "yes" : "NO");`, `            // The probe's own Calc calls above are not the draw path's: put its readout back.
            Patch_SelectionBrackets_ABBelow.calls = drawCalls;
            Patch_SelectionBrackets_ABBelow.localized = drawLifts;
            Patch_SelectionBrackets_ABBelow.lastIn = drawIn;
            Patch_SelectionBrackets_ABBelow.lastOut = drawOut;
            sb.Append("\\n  the bracket drawer reached the lift ").Append(sinceLast)
                .Append(" time(s) since the previous probe").Append(sinceLast == 0 ? " (NEVER: brackets are not being lifted)" : "");`],
[`    public static partial class ABDevTools
    {`, `    public static partial class ABDevTools
    {
        private static int probeSeenCalls;
`]]);
edit("ABCombatCover.cs", [[`ABCombatCover.pointBlankRuleArmed = swapped == 1;`, `ABCombatCover.pointBlankRuleArmed = swapped >= 1;`]]);
console.log("ok");
