using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow;

// Keep both native predicates, processors and limits. Only the adjacency of
// this particular fill changes, and only on banded maps.
[HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.GetConnectedSubstructure))]
internal static class ABGravshipMembership
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var fill = AccessTools.Method(typeof(FloodFiller), nameof(FloodFiller.FloodFill), new[] {
            typeof(IntVec3), typeof(Predicate<IntVec3>), typeof(Func<IntVec3, bool>), typeof(int),
            typeof(bool), typeof(IEnumerable<IntVec3>) });
        var code = instructions.ToList();
        int i = code.FindIndex(x => x.Calls(fill));
        if (i < 0) throw new InvalidOperationException("Missing gravship flood fill");
        code.Insert(i, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[i]));
        code[i + 1] = CodeInstruction.Call(typeof(ABGravshipMembership), nameof(Fill));
        return code;
    }

    private static void Fill(FloodFiller original, IntVec3 root, Predicate<IntVec3> pass,
        Func<IntVec3, bool> process, int limit, bool rememberParents, IEnumerable<IntVec3> extraRoots,
        Building_GravEngine engine)
    {
        var map = engine.Map;
        var bands = ABBands.CompOf(map);
        if (bands == null || !bands.Banded)
        {
            original.FloodFill(root, pass, process, limit, rememberParents, extraRoots);
            return;
        }

        Traverse(map, bands, root, pass, process, limit);
    }

    internal static void Traverse(Map map, ABBandMap bands, IntVec3 root, Predicate<IntVec3> pass,
        Func<IntVec3, bool> process, int limit)
    {
        if (bands.LevelOf(root) < 0 || bands.InGutter(root) || !pass(root)) return;
        var visited = new HashSet<IntVec3> { root };
        var queue = new Queue<IntVec3>();
        queue.Enqueue(root);
        int count = 0;
        while (queue.TryDequeue(out var cell))
        {
            if (process(cell) || ++count == limit) break;
            foreach (var offset in GenAdj.CardinalDirectionsAround)
            {
                var next = cell + offset;
                if (next.InBounds(map) && !bands.InGutter(next)) Visit(next);
            }
            int band = bands.BandOf(cell);
            if (bands.BandExists(band + 1))
            {
                var above = bands.Translate(cell, band + 1);
                if (OpenEdge(map, cell, above)) Visit(above);
            }
            if (band > bands.surfaceBand)
            {
                var below = bands.Translate(cell, band - 1);
                if (OpenEdge(map, below, cell)) Visit(below);
            }
        }

        void Visit(IntVec3 next)
        {
            if (!visited.Contains(next) && pass(next))
            {
                visited.Add(next);
                queue.Enqueue(next);
            }
        }
    }

    private static bool OpenEdge(Map map, IntVec3 lower, IntVec3 upper)
    {
        // Ground under the lower deck and roofs above the upper deck do not
        // intersect this edge. BaseTerrainAt sees through the deck and finish.
        var terrain = map.terrainGrid.BaseTerrainAt(upper);
        return map.roofGrid.RoofAt(lower)?.isNatural != true
            && !(terrain.natural && terrain != TerrainDefOf.Space)
            && !ABRockTops.IsMountainTop(terrain)
            && lower.GetEdifice(map)?.def.building?.isNaturalRock != true
            && upper.GetEdifice(map)?.def.building?.isNaturalRock != true;
    }

    internal static void Dirty(Map map, IntVec3 cell)
    {
        if (map.substructureGrid != null && cell.InBounds(map) && map.terrainGrid?.FoundationAt(cell)?.IsSubstructure == true
            && ABBands.CompOf(map)?.Banded == true)
            map.substructureGrid.MarkDirty();
    }
}

[HarmonyPatch(typeof(RoofGrid), nameof(RoofGrid.SetRoof))]
internal static class ABGravshipRoof
{
    private static void Postfix(Map ___map, IntVec3 c) => ABGravshipMembership.Dirty(___map, c);
}

[HarmonyPatch]
internal static class ABGravshipRock
{
    private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(EdificeGrid), nameof(EdificeGrid.Register));
        yield return AccessTools.Method(typeof(EdificeGrid), nameof(EdificeGrid.DeRegister));
    }

    private static void Postfix(Map ___map, Building ed)
    {
        if (ed.def.building?.isNaturalRock == true)
            foreach (var cell in ed.OccupiedRect()) ABGravshipMembership.Dirty(___map, cell);
    }
}

[HarmonyPatch]
internal static class ABGravshipGround
{
    private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(TerrainGrid), nameof(TerrainGrid.SetUnderTerrain));
        yield return AccessTools.Method(typeof(TerrainGrid), "DoTerrainChangedEffects");
    }

    private static void Postfix(Map ___map, IntVec3 c) => ABGravshipMembership.Dirty(___map, c);
}

// Let the original overlay own linked providers, validity, fog, exclusions,
// preview cells, colours and border merging. Project its two radial searches.
[HarmonyPatch(typeof(SubstructureGrid), nameof(SubstructureGrid.DrawSubstructureFootprint))]
internal static class ABGravshipOverlay
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var position = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Position));
        var radial = AccessTools.Method(typeof(GenRadial), nameof(GenRadial.RadialCellsAround),
            new[] { typeof(IntVec3), typeof(float), typeof(bool) });
        int replaced = 0;
        var code = instructions.ToList();
        for (int i = 0; i < code.Count; i++)
        {
            if (!code[i].Calls(radial)) continue;
            int start = code.FindLastIndex(i, x => x.Calls(position));
            if (start < 0) throw new InvalidOperationException("Missing footprint maker");
            code[start].opcode = OpCodes.Nop;
            code[start].operand = null;
            code[i].operand = AccessTools.Method(typeof(ABGravshipOverlay), nameof(Cells));
            replaced++;
        }
        if (replaced != 2) throw new InvalidOperationException("Missing gravship field");
        return code;
    }

    private static IEnumerable<IntVec3> Cells(Thing maker, float radius, bool useCenter)
    {
        var bands = ABBands.CompOf(maker.Map);
        if (bands == null || !bands.Banded) return GenRadial.RadialCellsAround(maker.Position, radius, useCenter);
        int band = ABBandView.CurrentBand(maker.Map);
        if (!ABGravshipFootprint.TryCenter(maker, bands, band, out var center))
            return Enumerable.Empty<IntVec3>();
        var rect = bands.RectOfBand(band);
        return GenRadial.RadialCellsAround(center, radius, useCenter).Where(cell => rect.Contains(cell));
    }
}

// Vanilla substitutes the map's default ground for impassable terrain under
// a finish. A deck supplies its own support, so retain the actual upper layer.
[HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.SetTerrain))]
internal static class ABGravshipDeckFinish
{
    private static void Prefix(TerrainGrid __instance, Map ___map, IntVec3 c, TerrainDef newTerr, out TerrainDef __state)
    {
        __state = null;
        if (newTerr?.layerable != true || !c.InBounds(___map) || __instance.FoundationAt(c)?.IsSubstructure != true
            || __instance.UnderTerrainAt(c) != null || ABBands.CompOf(___map)?.LevelOf(c) is not > 0) return;
        var ground = __instance.TopTerrainAt(c);
        if (ground == ABDefOf.AB_OpenAir || ground == ABDefOf.AB_WallTop) __state = ground;
    }

    private static void Postfix(TerrainGrid __instance, IntVec3 c, TerrainDef __state)
    {
        if (__state != null && __instance.UnderTerrainAt(c) != null)
            __instance.SetUnderTerrain(c, __state);
    }
}
