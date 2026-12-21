using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow;

internal static class ABRegisteredPortalRegionSearch
{
    internal static void Install(Harmony harmony)
    {
        var worker = AccessTools.Inner(typeof(RegionTraverser), "BFSWorker");
        harmony.Patch(AccessTools.Method(worker, "BreadthFirstTraverseWork"),
            transpiler: new HarmonyMethod(typeof(ABRegisteredPortalRegionSearch), nameof(ExtendLinks)));
    }

    private static IEnumerable<CodeInstruction> ExtendLinks(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var codes = instructions.ToList();
        var links = AccessTools.Field(typeof(Region), nameof(Region.links));
        if (codes.Count(code => code.LoadsField(links)) != 2)
            throw new InvalidOperationException("Unsupported region search link loop.");

        var query = generator.DeclareLocal(typeof(Dictionary<Region, List<RegionLink>>));
        var resolve = AccessTools.Method(typeof(ABRegisteredPortalRegionSearch), nameof(LinksFor));
        var build = AccessTools.Method(typeof(ABRegisteredPortalRegionSearch), nameof(BuildLinks));
        yield return new CodeInstruction(OpCodes.Ldarg_1);
        yield return new CodeInstruction(OpCodes.Ldarg_3);
        yield return new CodeInstruction(OpCodes.Call, build);
        yield return new CodeInstruction(OpCodes.Stloc, query);
        foreach (var code in codes)
        {
            if (code.LoadsField(links))
            {
                var loadQuery = new CodeInstruction(OpCodes.Ldloc, query);
                loadQuery.labels.AddRange(code.labels);
                loadQuery.blocks.AddRange(code.blocks);
                yield return loadQuery;
                yield return new CodeInstruction(OpCodes.Call, resolve);
            }
            else
            {
                yield return code;
            }
        }
    }

    private static readonly AccessTools.FieldRef<RegionProcessorClosestThingReachable, TraverseParms> Parameters =
        AccessTools.FieldRefAccess<RegionProcessorClosestThingReachable, TraverseParms>("traverseParams");

    private static Dictionary<Region, List<RegionLink>> BuildLinks(Region root, RegionProcessor processor)
    {
        if (processor?.Target is not RegionProcessorClosestThingReachable search
            || Parameters(search).pawn is not { Spawned: true } pawn || pawn.Map != root.Map
            || ABRegisteredPortals.For(pawn.Map) is not { } portals)
            return null;

        Map map = pawn.Map;
        var costs = new Dictionary<object, int>();
        Dictionary<Region, List<RegionLink>> byEntry = null;
        foreach (var portal in portals.Values)
        {
            if (portal.DelayFor(pawn, costs) < 0)
                continue;

            var from = map.regionGrid.GetValidRegionAt_NoRebuild(portal.Entry);
            var to = map.regionGrid.GetValidRegionAt_NoRebuild(portal.Exit);
            if (from == null || to == null || from == to)
                continue;

            // Append to the vanilla neighbors for this search only. An exit-only link
            // preserves direction without changing districts or the reachability cache.
            byEntry ??= new();
            if (!byEntry.TryGetValue(from, out var links))
                byEntry.Add(from, links = new List<RegionLink>(from.links));
            links.Add(new RegionLink { RegionB = to });
        }
        return byEntry;
    }

    private static List<RegionLink> LinksFor(Region region, Dictionary<Region, List<RegionLink>> links) =>
        links != null && links.TryGetValue(region, out var extended) ? extended : region.links;
}
