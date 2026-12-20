using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow;

[HarmonyPatch]
internal static class ABGravshipDeckBoarding
{
    internal static bool Onboard(Building_GravEngine engine, IntVec3 cell)
    {
        if (engine.ValidSubstructureAt(cell))
            return true;
        if (ABMod.Settings?.experimentalGravshipDecks != true
            || ABBands.CompOf(engine.Map) is not { Banded: true } bands || bands.LevelOf(cell) <= 0 || bands.InGutter(cell)
            || !engine.ValidSubstructureAt(bands.Translate(cell, bands.surfaceBand)))
            return false;
        var layout = ABGravshipDeckTransfer.Departing;
        if (layout?.Engine != engine && ABGravshipDeckLayout.Inspect(engine, out layout) != null)
            return false;
        return layout != null && layout.Decks.TryGetValue(bands.LevelOf(cell), out var deck) && deck.Contains(cell);
    }

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(GravshipUtility), "IsOnboardGravship_NewTemp");
        yield return AccessTools.Method(typeof(StageEndTrigger_RoleArrivedAndSpectatorsOnSubstructure), "ArrivedCheck");
        yield return AccessTools.Method(typeof(JobDriver_BoardOrLeaveGravship), "CheckFailedToBoardOrLeave");
        yield return AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.PreLaunchConfirmation));
        yield return AccessTools.Method(typeof(GravshipUtility), "ConsideredKidnapped");
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getter = AccessTools.PropertyGetter(typeof(Building_GravEngine), nameof(Building_GravEngine.ValidSubstructure));
        var contains = AccessTools.Method(typeof(HashSet<IntVec3>), nameof(HashSet<IntVec3>.Contains));
        var original = AccessTools.Method(typeof(Building_GravEngine), nameof(Building_GravEngine.ValidSubstructureAt));
        var replacement = AccessTools.Method(typeof(ABGravshipDeckBoarding), nameof(Onboard));
        bool foundGetter = false;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(getter))
            {
                foundGetter = true;
                instruction.opcode = OpCodes.Nop;
                instruction.operand = null;
            }
            else if (instruction.Calls(original) || foundGetter && instruction.Calls(contains))
            {
                foundGetter = false;
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }
            yield return instruction;
        }
    }
}
