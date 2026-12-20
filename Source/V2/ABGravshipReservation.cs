using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using static RimWorld.GravshipPlacementUtility;

namespace AsAboveSoBelow;

[HarmonyPatch]
internal static class ABGravshipReservation
{
    private const string Key = "AB_GravshipClearance";
    private record Clearance(IntVec3 Root, int Level, HashSet<IntVec3> Cells, ClearMode Mode);

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(GenStep_ReserveGravshipArea), "Generate");
        yield return AccessTools.Method(typeof(GenStep_GravshipMarker), "Generate");
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var clear = AccessTools.Method(typeof(GravshipPlacementUtility), nameof(ClearArea));
        int calls = 0;
        foreach (var i in instructions)
        {
            if (!i.Calls(clear)) yield return i;
            else
            {
                calls++;
                yield return new CodeInstruction(OpCodes.Ldarg_2).MoveLabelsFrom(i);
                yield return CodeInstruction.Call(typeof(ABGravshipReservation), nameof(Reserve));
            }
        }
        if (calls != (original.DeclaringType == typeof(GenStep_ReserveGravshipArea) ? 2 : 1))
            throw new InvalidOperationException("Missing gravship generation clearing");
    }

    private static void Reserve(Map map, IntVec3 root, HashSet<IntVec3> cells, ClearMode mode, GenStepParams parms)
    {
        var ship = parms.gravship;
        if (!ship.Foundations.Keys.Any(c => c.y != 0))
        {
            ClearArea(map, root, cells, mode);
            return;
        }

        // Odyssey chooses one site using the outline. Clear only the actual
        // decks there, retaining its separate irregular rock pass.
        foreach (var deck in ship.Foundations.Keys.GroupBy(c => c.y))
        {
            var area = mode == ClearMode.NaturalRockOnly ? cells :
                GetCellsAdjacentToSubstructure(deck.Select(c => new CellRect(c.x, c.z, 1, 1)), GenStep_GravshipMarker.ClearEdgeRadius);
            if (deck.Key == 0) ClearArea(map, root, area, mode);
            else MapGenerator.GetOrGenerateVar<List<Clearance>>(Key).Add(new Clearance(root, deck.Key, area, mode));
        }
    }

    [ThreadStatic] private static bool clearingUpper;

    internal static void ClearAfterCarve(Map map, ABBandMap bands)
    {
        if (!MapGenerator.TryGetVar<List<Clearance>>(Key, out var steps)) return;
        foreach (var step in steps)
        {
            int band = bands.BandForLevel(step.Level);
            if (!bands.BandExists(band)) continue;
            var root = bands.Translate(step.Root, band);
            var rect = bands.RectOfBand(band);
            var cells = step.Cells.Where(c => rect.Contains(root + c)).ToHashSet();
            clearingUpper = true;
            try { ClearArea(map, root, cells, step.Mode); }
            finally { clearingUpper = false; }
        }
    }

    [HarmonyPatch(typeof(GravshipPlacementUtility), "GetReplacementTerrain")]
    private static class KeepAir
    {
        private static bool Prefix(TerrainDef original) => !clearingUpper || original != ABDefOf.AB_OpenAir;
    }

    [HarmonyPatch(typeof(GenStep_ReserveGravshipArea), nameof(GenStep_ReserveGravshipArea.SetStartSpot))]
    private static class ProjectExhaust
    {
        private static void Prefix(ref HashSet<IntVec3> cells)
        {
            if (cells.Any(c => c.y != 0))
                cells = cells.Select(c => new IntVec3(c.x, 0, c.z)).ToHashSet();
        }
    }
}
