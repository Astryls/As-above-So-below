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
        var sites = Enumerable.Range(0, codes.Count).Where(i => codes[i].LoadsField(links)).ToArray();
        var count = AccessTools.PropertyGetter(typeof(List<RegionLink>), nameof(List<RegionLink>.Count));
        var item = AccessTools.PropertyGetter(typeof(List<RegionLink>), "Item");
        if (sites.Length != 2 || !codes[sites[0] + 2].Calls(item) || !codes[sites[1] + 1].Calls(count))
            throw new InvalidOperationException("Unsupported region search link loop.");

        codes[sites[0] + 2].opcode = OpCodes.Call;
        codes[sites[0] + 2].operand = AccessTools.Method(typeof(ABRegisteredPortalRegionSearch), nameof(LinkAt));
        codes[sites[1] + 1].opcode = OpCodes.Call;
        codes[sites[1] + 1].operand = AccessTools.Method(typeof(ABRegisteredPortalRegionSearch), nameof(LinkCount));
        var query = generator.DeclareLocal(typeof(SearchLinks));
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

    private sealed class SearchLinks
    {
        internal Dictionary<Region, List<RegionLink>> Individual;
        internal HashSet<Region> TravelEntries;
        internal List<RegionLink> TravelExits;
    }

    private static SearchLinks BuildLinks(Region root, RegionProcessor processor)
    {
        if (processor?.Target is not RegionProcessorClosestThingReachable search
            || Parameters(search).pawn is not { Spawned: true } pawn || pawn.Map != root.Map)
            return null;

        Map map = pawn.Map;
        var portals = ABRegisteredPortals.For(map);
        var travel = ABRegisteredPortals.NetworkFor(map)?.Query(pawn);
        SearchLinks result = null;
        if (portals != null)
            foreach (var portal in portals.Values)
            {
                if (portal.DelayFor(pawn) < 0)
                    continue;

                var from = map.regionGrid.GetValidRegionAt_NoRebuild(portal.Entry);
                var to = map.regionGrid.GetValidRegionAt_NoRebuild(portal.Exit);
                if (from == null || to == null || from == to)
                    continue;

                result ??= new();
                result.Individual ??= new();
                if (!result.Individual.TryGetValue(from, out var links))
                    result.Individual.Add(from, links = new());
                links.Add(new RegionLink { RegionB = to });
            }

        if (travel != null)
        {
            // Vanilla skips the current region because it is already closed. All other
            // exit regions are available from every eligible entry region.
            var seenExits = new HashSet<Region>();
            var exits = new List<RegionLink>();
            foreach (var exit in travel.Exits)
            {
                var region = map.regionGrid.GetValidRegionAt_NoRebuild(exit.Cell);
                if (region != null && seenExits.Add(region))
                    exits.Add(new RegionLink { RegionB = region });
            }
            if (exits.Count > 0)
            {
                result ??= new();
                result.TravelExits = exits;
                result.TravelEntries = new();
                foreach (var entry in travel.Entries)
                {
                    var region = map.regionGrid.GetValidRegionAt_NoRebuild(entry.Cell);
                    if (region != null)
                        result.TravelEntries.Add(region);
                }
            }
        }
        return result;
    }

    private readonly record struct RegionLinks(List<RegionLink> Vanilla, List<RegionLink> Individual,
        List<RegionLink> Travel);

    private static RegionLinks LinksFor(Region region, SearchLinks links) =>
        new(region.links, links?.Individual?.GetValueOrDefault(region),
            links?.TravelEntries?.Contains(region) == true ? links.TravelExits : null);

    private static int LinkCount(RegionLinks links) =>
        links.Vanilla.Count + (links.Individual?.Count ?? 0) + (links.Travel?.Count ?? 0);

    private static RegionLink LinkAt(RegionLinks links, int index)
    {
        if (index < links.Vanilla.Count)
            return links.Vanilla[index];
        index -= links.Vanilla.Count;
        int individual = links.Individual?.Count ?? 0;
        return index < individual ? links.Individual[index] : links.Travel[index - individual];
    }
}
