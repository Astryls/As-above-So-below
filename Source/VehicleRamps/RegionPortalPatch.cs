using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using AsAboveSoBelow;
using HarmonyLib;
using Verse;
using Vehicles;

namespace AASBVehicleRamps;

/// <summary>
/// Transpiler on Vehicle Framework's region search, <c>ChunkSearch.CanReach(in Data)</c>. Each region the search
/// dequeues is passed to <see cref="LinkRamps"/>, which treats a usable ramp crossing as a link between the
/// regions at its mouths. The exit region goes through VF's own
/// <c>RegionReachable</c>, so the visited marker, passability, <c>Allows(traverseParms)</c> and the destination check
/// are VF's. One search therefore covers every floor joined by ramps, and each region is visited at most once.
/// The call is injected right after the dequeue (outside the method's try blocks, so it may return true directly)
/// rather than after the link loop; the visiting order changes but not the answer.
/// <para>
/// No region index outlives a query. VF rebuilds its regions whenever walkability changes (also on its dedicated
/// thread), so a retained region-to-edge index would need its own invalidation. Instead, at the first dequeue of each
/// query (after VF's <c>Prepare</c> has brought the region grid up to date), the usable edges are grouped by their
/// entry regions in pooled buffers; every dequeue then costs one
/// dictionary lookup. The buffers grow only when a table has more edges than before, so the steady state allocates
/// nothing. Both mouths must have clear lanes. That check reads live map terrain and things, so links are offered
/// only on the main thread.
/// </para>
/// </summary>
public static class RegionPortalPatch
{
    private static readonly MethodInfo DequeueMethod =
        AccessTools.Method(typeof(Queue<VehicleRegion>), nameof(Queue<VehicleRegion>.Dequeue));

    private delegate bool StableRegionReachable(ChunkSearch search, VehicleRegion region, in TraverseParms parms);
    private delegate bool PublishingRegionReachable(ChunkSearch search, VehicleRegion region, in TraverseParms parms,
        ref bool skippedUnpublishedRegion);

    private static StableRegionReachable s_stableReachable;
    private static PublishingRegionReachable s_publishingReachable;

    // Per-query state for the main thread. A query is one CanReach call, identified by its ChunkSearch and the
    // search's ReachedIndex, which VF increments in Prepare before every search.
    private static ChunkSearch s_search;
    private static uint s_index;
    private static bool s_active;
    private static RampCrossings s_crossings;
    private static VehicleRegion[] s_grid;
    private static Map s_map;
    private static VehicleDef s_def;

    // Entry region -> first edge index; s_slotNext links the other edges in the same region.
    private static readonly Dictionary<VehicleRegion, int> s_firstSlot =
        new Dictionary<VehicleRegion, int>(ReferenceEqualityComparer.Instance);
    private static int[] s_slotNext = new int[0];

    public static MethodInfo Dequeue => DequeueMethod;

    internal static void Resolve(MethodInfo searchMethod, List<CodeInstruction> codes)
    {
        var search = typeof(ChunkSearch);
        MemberBinding.RequireProperty(search, nameof(ChunkSearch.ReachedIndex), typeof(uint), false);
        var regionTests = codes.Select(code => code.operand).OfType<MethodInfo>()
            .Where(method => method.DeclaringType == search && method.Name == "RegionReachable")
            .Distinct().ToArray();
        if (regionTests.Length != 1)
        {
            throw new InvalidOperationException("expected one RegionReachable overload in ChunkSearch.CanReach");
        }

        var test = regionTests[0];
        var parameters = test.GetParameters();
        if (test.IsStatic || test.ReturnType != typeof(bool) || parameters.Length < 2
            || parameters[0].ParameterType != typeof(VehicleRegion)
            || parameters[1].ParameterType != typeof(TraverseParms).MakeByRefType() || !parameters[1].IsIn)
        {
            throw new InvalidOperationException("unexpected ChunkSearch.RegionReachable signature");
        }

        var store = RequireAnchor(codes, searchMethod);
        s_stableReachable = null;
        s_publishingReachable = null;
        if (parameters.Length == 2)
        {
            s_stableReachable = test.CreateDelegate<StableRegionReachable>();
        }
        else if (parameters.Length == 3 && parameters[2].ParameterType == typeof(bool).MakeByRefType()
            && !parameters[2].IsIn && !parameters[2].IsOut)
        {
            var publication = MemberBinding.RequireProperty(typeof(VehicleRegion), "IsPublished", typeof(bool), false);
            if (PatchProcessor.GetOriginalInstructions(test).Count(code => code.Calls(publication.GetMethod)) != 1)
            {
                throw new InvalidOperationException("expected one IsPublished check in ChunkSearch.RegionReachable");
            }

            FindPublicationLocal(codes, searchMethod, store, test);
            s_publishingReachable = test.CreateDelegate<PublishingRegionReachable>();
        }
        else
        {
            throw new InvalidOperationException("unexpected ChunkSearch.RegionReachable signature");
        }
    }

    private static int RequireAnchor(List<CodeInstruction> codes, MethodBase original)
    {
        var failure = FindAnchor(codes, out var store);
        if (failure != null)
        {
            throw new InvalidOperationException(failure);
        }

        if (original.GetMethodBody().LocalVariables[codes[store].LocalIndex()].LocalType != typeof(VehicleRegion))
        {
            throw new InvalidOperationException("expected a VehicleRegion local after the region dequeue");
        }

        return store;
    }

    private static int FindPublicationLocal(List<CodeInstruction> codes, MethodBase original, int store,
        MethodInfo regionTest)
    {
        var calls = Enumerable.Range(0, codes.Count).Where(i => codes[i].Calls(regionTest)).ToArray();
        if (calls.Length != 2 || calls.Any(i => i <= store || (codes[i - 1].opcode != OpCodes.Ldloca
            && codes[i - 1].opcode != OpCodes.Ldloca_S)))
        {
            throw new InvalidOperationException("expected two RegionReachable calls with a publication flag local");
        }

        var local = codes[calls[0] - 1].LocalIndex();
        if (codes[calls[1] - 1].LocalIndex() != local
            || original.GetMethodBody().LocalVariables[local].LocalType != typeof(bool))
        {
            throw new InvalidOperationException("RegionReachable calls do not share a bool publication flag local");
        }

        var writes = Enumerable.Range(0, codes.Count)
            .Where(i => codes[i].IsStloc() && codes[i].LocalIndex() == local).ToArray();
        if (writes.Length != 1 || writes[0] <= 0 || writes[0] >= store || !codes[writes[0] - 1].LoadsConstant(0L))
        {
            throw new InvalidOperationException("expected the publication flag to be initialized before the region loop");
        }

        return local;
    }

    /// <summary>
    /// Exactly one <c>Queue&lt;VehicleRegion&gt;.Dequeue</c> call, immediately stored to a local outside every
    /// exception block, with no branch target right after the store; null on success. <paramref name="index"/> is
    /// the store instruction. The method must report its exception blocks (it has try/finally blocks today), so a
    /// missing block report cannot pass as "outside every block".
    /// </summary>
    public static string FindAnchor(List<CodeInstruction> codes, out int index)
    {
        index = -1;
        var found = 0;
        for (var i = 0; i < codes.Count; i++)
        {
            if (codes[i].Calls(DequeueMethod))
            {
                found++;
                index = i + 1;
            }
        }

        if (found != 1)
        {
            return "expected 1 Queue<VehicleRegion>.Dequeue call in ChunkSearch.CanReach, found " + found;
        }

        if (index + 1 >= codes.Count || !codes[index].IsStloc() || codes[index + 1].labels.Count != 0
            || codes[index + 1].blocks.Count != 0 || !codes[index + 1].IsLdloc()
            || codes[index + 1].LocalIndex() != codes[index].LocalIndex())
        {
            return "ChunkSearch.CanReach no longer stores the dequeued region in a local before using it";
        }

        var depth = 0;
        var anyBlock = false;
        for (var i = 0; i < codes.Count; i++)
        {
            foreach (var block in codes[i].blocks)
            {
                anyBlock = true;
                if (i > index)
                {
                    continue;
                }

                if (block.blockType == ExceptionBlockType.BeginExceptionBlock)
                {
                    depth++;
                }
                else if (block.blockType == ExceptionBlockType.EndExceptionBlock)
                {
                    depth--;
                }
            }
        }

        if (!anyBlock)
        {
            return "ChunkSearch.CanReach reports no exception blocks; the anchor's block depth cannot be checked";
        }

        return depth == 0 ? null : "the dequeued region is stored inside an exception block in ChunkSearch.CanReach";
    }

    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
        ILGenerator generator, MethodBase original)
    {
        var codes = new List<CodeInstruction>(instructions);
        var store = RequireAnchor(codes, original);

        // The insertion point is outside the link loop's try blocks, so a plain ret is valid here.
        var next = generator.DefineLabel();
        var inject = new List<CodeInstruction>
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            CodeInstruction.LoadLocal(codes[store].LocalIndex()),
            new CodeInstruction(OpCodes.Ldarg_1),
        };
        var callback = nameof(LinkRampsStable);
        if (s_publishingReachable != null)
        {
            // Pass the same flag VF uses for its native links and negative cache guard.
            var local = FindPublicationLocal(codes, original, store, s_publishingReachable.Method);
            inject.Add(CodeInstruction.LoadLocal(local, useAddress: true));
            callback = nameof(LinkRamps);
        }

        codes[store + 1].labels.Add(next);
        inject.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RegionPortalPatch), callback)));
        inject.Add(new CodeInstruction(OpCodes.Brfalse, next));
        inject.Add(new CodeInstruction(OpCodes.Ldc_I4_1));
        inject.Add(new CodeInstruction(OpCodes.Ret));
        codes.InsertRange(store + 1, inject);
        return ReachCaches.RewriteWrites(codes, 1);
    }

    public static bool LinkRampsStable(ChunkSearch search, VehicleRegion region, in ChunkSearch.Data data)
    {
        var unused = false;
        return LinkRamps(search, region, in data, ref unused);
    }

    /// <summary>
    /// Called for each region the search dequeues. Returns true when a crossing leads straight into a destination
    /// region; otherwise queues reachable exit regions through VF's <c>RegionReachable</c>.
    /// </summary>
    public static bool LinkRamps(ChunkSearch search, VehicleRegion region, in ChunkSearch.Data data,
        ref bool skippedUnpublishedRegion)
    {
        RampDiagnostics.Add(ref RampDiagnostics.ReachRegionsVisited);
        if (!UnityData.IsInMainThread)
        {
            return false;
        }

        if (!ReferenceEquals(search, s_search) || search.ReachedIndex != s_index)
        {
            Begin(search, in data);
        }

        if (!s_active || !s_firstSlot.TryGetValue(region, out var slot))
        {
            return false;
        }

        var edges = s_crossings.Edges;
        for (; slot >= 0; slot = s_slotNext[slot])
        {
            if (TryLink(search, in edges[slot], in data, ref skippedUnpublishedRegion))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Drops the per-query references so a removed map is not retained. Main thread only.</summary>
    public static void Forget()
    {
        s_search = null;
        s_active = false;
        s_crossings = null;
        s_grid = null;
        s_map = null;
        s_def = null;
        s_firstSlot.Clear();
    }

    private static bool TryLink(ChunkSearch search, in RampEdge edge, in ChunkSearch.Data data,
        ref bool skippedUnpublishedRegion)
    {
        var exitRegion = RegionAtMouth(search, s_grid, s_def, in edge, entry: false);
        if (exitRegion == null || (s_publishingReachable == null && !exitRegion.valid))
        {
            RampDiagnostics.Add(ref RampDiagnostics.ReachExitNoRegion);
            return false;
        }

        if (!RampClearance.IsClear(s_map, s_def, edge.EntryLane))
        {
            RampDiagnostics.Add(ref RampDiagnostics.ReachEntryRejected);
            return false;
        }

        if (!RampClearance.IsClear(s_map, s_def, edge.ExitLane))
        {
            RampDiagnostics.Add(ref RampDiagnostics.ReachExitRejected);
            return false;
        }

        RampDiagnostics.Add(ref RampDiagnostics.ReachPortalLinks);
        // VF's publishing search rejects unpublished regions and records them in the native cache flag.
        return s_publishingReachable != null
            ? s_publishingReachable(search, exitRegion, in data.traverseParms, ref skippedUnpublishedRegion)
            : s_stableReachable(search, exitRegion, in data.traverseParms);
    }

    private static VehicleRegion RegionAtMouth(ChunkSearch search, VehicleRegion[] grid, VehicleDef def,
        in RampEdge edge, bool entry)
    {
        var region = grid[entry ? edge.EntryIndex : edge.ExitIndex];
        if (region != null || search.regionGridManager.CreatedFor.size.z / 2 != edge.ApproachDistance + 1)
        {
            return region;
        }

        // A longer shared-grid owner can leave a shorter vehicle's crossing cell without a region.
        // Join the region one cell outward only if this vehicle can drive the entire extended lane.
        var outward = entry ? edge.Group.EntryOutward : edge.Group.ExitOutward;
        var anchor = (entry ? edge.Entry : edge.Exit) + outward;
        var lane = entry ? edge.EntryLane : edge.ExitLane;
        var extendedLane = lane.Encapsulate(lane.MovedBy(outward));
        var map = search.map;
        var floor = entry ? edge.EntryFloor : edge.ExitFloor;
        if (!extendedLane.InBounds(map) || ABBands.BandOf(map, extendedLane.Min) != floor
            || ABBands.BandOf(map, extendedLane.Max) != floor)
        {
            return null;
        }

        region = grid[map.cellIndices.CellToIndex(anchor)];
        return region != null && (region.valid || (!entry && s_publishingReachable != null))
            && RampClearance.IsClear(map, def, extendedLane) ? region : null;
    }

    private static void Begin(ChunkSearch search, in ChunkSearch.Data data)
    {
        s_search = search;
        s_index = search.ReachedIndex;
        s_active = false;
        s_firstSlot.Clear();
        if (RampDiagnostics.ReachMode != ReachTestMode.Normal)
        {
            return;
        }

        var def = (data.traverseParms.pawn as VehiclePawn)?.VehicleDef
            ?? PathPreviewReachPatch.SelectedDef(search) ?? search.regionGridManager.CreatedFor;
        var crossings = RampRegistry.FreshTable(search.map).ForSize(def.size);
        if (crossings == null || crossings.Edges.IsEmpty)
        {
            return;
        }

        var grid = search.regionGridManager[VehicleRegionGridManager.GetGridType(data.traverseParms)].DirectGrid;
        if (grid == null)
        {
            return;
        }

        var edges = crossings.Edges;
        if (s_slotNext.Length < edges.Length)
        {
            s_slotNext = new int[edges.Length];
        }

        for (var i = 0; i < edges.Length; i++)
        {
            var entryRegion = RegionAtMouth(search, grid, def, in edges[i], entry: true);
            if (entryRegion == null || !entryRegion.valid)
            {
                continue;
            }

            s_slotNext[i] = s_firstSlot.TryGetValue(entryRegion, out var first) ? first : -1;
            s_firstSlot[entryRegion] = i;
        }

        s_def = def;
        s_map = search.map;
        s_grid = grid;
        s_crossings = crossings;
        s_active = s_firstSlot.Count > 0;
    }
}
