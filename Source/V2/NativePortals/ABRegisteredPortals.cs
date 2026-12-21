using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow;

internal static class ABRegisteredPortals
{
    private const string HarmonyId = "astryl.asabovesobelow.registeredportals";
    private static ConditionalWeakTable<Map, Dictionary<int, Portal>> maps;
    private static ConditionalWeakTable<PawnPath, PortalSteps> pathSteps;
    private static ConditionalWeakTable<Map, TravelNetwork> networks;
    private static readonly ConditionalWeakTable<PathRequest, Portal> detours = new();
    private static int lastId;
    [ThreadStatic] private static bool checkingSegments;

    internal static bool Enabled;

    private sealed class PortalSteps
    {
        internal readonly Dictionary<int, int> Ids = new();
        internal TraverseParms TraverseParms;
    }

    internal sealed class Portal : IDisposable
    {
        internal readonly Map Map;
        internal readonly int Id;
        internal readonly IntVec3 Entry, Exit;
        private readonly Func<Pawn, int> delayFor;
        internal readonly Action<Pawn> Landed;
        internal readonly Action<Pawn> Arrived;
        internal readonly Func<Pawn, int> WaitTicks;
        internal readonly Thing Focus;
        private bool removed;

        internal Portal(Map map, int id, IntVec3 entry, IntVec3 exit, Func<Pawn, int> delayFor, Action<Pawn> landed,
            Action<Pawn> arrived = null, Func<Pawn, int> waitTicks = null, Thing focus = null)
        {
            Map = map;
            Id = id;
            Entry = entry;
            Exit = exit;
            this.delayFor = delayFor;
            Landed = landed;
            Arrived = arrived;
            WaitTicks = waitTicks;
            Focus = focus;
        }

        internal int DelayFor(Pawn pawn)
        {
            if (removed || !pawn.Spawned || pawn.Map != Map)
                return -1;
            return WaitTicks != null || (Entry.WalkableBy(Map, pawn) && Exit.WalkableBy(Map, pawn)) ? delayFor(pawn) : -1;
        }

        public void Dispose()
        {
            if (removed)
                return;
            removed = true;
            var portals = For(Map);
            if (portals?.Remove(Id) == true && portals.Count == 0)
                maps.Remove(Map);
        }
    }

    // Register on the game thread. Dispose when the physical connection disappears.
    // Return a nonnegative hold cost or a negative value for a pawn that cannot use the edge now.
    // The cost callback is read-only and also runs during reachability and while holding.
    internal static Portal Register(Map map, IntVec3 entry, IntVec3 exit, Func<Pawn, int> delayFor,
        Action<Pawn> landed)
    {
        if (delayFor == null)
            throw new ArgumentNullException(nameof(delayFor));
        if (map == null || !entry.InBounds(map) || !exit.InBounds(map) || entry == exit
            || entry.y != 0 || exit.y != 0 || ABBands.InGutter(map, entry) || ABBands.InGutter(map, exit))
            throw new ArgumentException("Portal endpoints must be distinct playable cells on the map.");
        Enable();
        var portal = new Portal(map, NewId(), entry, exit, delayFor, landed);
        maps.GetOrCreateValue(map).Add(portal.Id, portal);
        return portal;
    }

    internal static int NewId() => checked(++lastId);

    internal static void AddNetwork(Map map, TravelNetwork network) => networks.Add(map, network);

    internal static void RemoveNetwork(Map map) => networks.Remove(map);

    internal static TravelNetwork NetworkFor(Map map) =>
        networks.TryGetValue(map, out var network) ? network : null;

    internal abstract class TravelNetwork
    {
        internal abstract TravelQuery Query(Pawn pawn, bool detour = false, Portal avoided = null);
        internal abstract ABNativePortals.TravelEdges Prepare(Pawn pawn, Portal avoided);
        internal abstract Portal Resolve(int id, IntVec3 entry, IntVec3 exit);
    }

    internal readonly record struct Mouth(IntVec3 Cell, int Site, int Wait);

    internal sealed class TravelQuery
    {
        internal readonly List<Mouth> Entries, Exits;
        internal readonly int SkipCost;

        internal TravelQuery(List<Mouth> entries, List<Mouth> exits, int skipCost)
        {
            Entries = entries;
            Exits = exits;
            SkipCost = skipCost;
        }
    }

    internal static Portal Resolve(Map map, int id, IntVec3 entry, IntVec3 exit) =>
        For(map)?.GetValueOrDefault(id) ?? NetworkFor(map)?.Resolve(id, entry, exit);

    internal static Dictionary<int, Portal> For(Map map) =>
        maps.TryGetValue(map, out var portals) ? portals : null;

    internal static void Enable()
    {
        if (Enabled)
            return;
        if (!ABNativePortals.Active)
            throw new InvalidOperationException("Native portal pathfinding is unavailable.");

        var harmony = new Harmony(HarmonyId);
        try
        {
            harmony.Patch(AccessTools.Method(typeof(PawnPath), "Initialize"), postfix: Hook(nameof(ReadSteps)));
            harmony.Patch(AccessTools.Method(typeof(PathRequest), nameof(PathRequest.Resolve)),
                postfix: Hook(nameof(RecordTraverseParms)));
            harmony.Patch(AccessTools.Method(typeof(PawnPath), nameof(PawnPath.ReleaseToPool)),
                prefix: Hook(nameof(ForgetSteps)));
            harmony.Patch(ReachabilityMethod, postfix: Hook(nameof(ExtendReachability)));
            ABRegisteredPortalRegionSearch.Install(harmony);
            harmony.Patch(AccessTools.Method(typeof(Pawn_PathFollower), nameof(Pawn_PathFollower.StartPath)),
                transpiler: Hook(nameof(UsePawnForStartGate)));
            maps = new();
            networks = new();
            pathSteps = new();
            Enabled = true;
        }
        catch
        {
            harmony.UnpatchAll(HarmonyId);
            throw;
        }
    }

    private static HarmonyMethod Hook(string name) => new(typeof(ABRegisteredPortals), name);

    private static System.Reflection.MethodInfo ReachabilityMethod =>
        AccessTools.Method(typeof(Reachability), nameof(Reachability.CanReach),
            new[] { typeof(IntVec3), typeof(LocalTargetInfo), typeof(PathEndMode), typeof(TraverseParms) });

    private static void ReadSteps(PawnPath __instance)
    {
        var nodes = __instance.NodesReversed;
        if (nodes.Count == 0 || nodes[nodes.Count - 1].y != -1)
            return;

        var steps = new PortalSteps();
        for (int i = 0; i < nodes.Count; i++)
        {
            IntVec3 cell = nodes[i];
            if (cell.y > 0)
                steps.Ids.Add(i, cell.y);
            cell.y = 0;
            nodes[i] = cell;
        }
        pathSteps.Add(__instance, steps);
    }

    private static void RecordTraverseParms(PathRequest __instance, PawnPath p)
    {
        if (p != null && pathSteps.TryGetValue(p, out var steps))
            steps.TraverseParms = __instance.TraverseParms;
    }

    private static void ForgetSteps(PawnPath __instance) => pathSteps.Remove(__instance);

    internal static int NextPortalId(PawnPath path) =>
        pathSteps.TryGetValue(path, out var steps) && steps.Ids.TryGetValue(path.NodesLeftCount - 2, out int id) ? id : 0;

    internal static bool CanReachAfterTravel(Portal portal, PawnPath path, LocalTargetInfo destination, PathEndMode endMode)
    {
        pathSteps.TryGetValue(path, out var steps);
        var reachability = portal.Map.reachability;
        IntVec3 from = portal.Exit;
        checkingSegments = true;
        try
        {
            if (reachability.CanReach(from, destination, endMode, steps.TraverseParms))
                return true;

            // A mixed route can have another registered hop. Check the walking legs
            // of this tail without letting reachability route back through this crossing.
            var nodes = path.NodesReversed;
            for (int i = path.NodesLeftCount - 3; i >= 0; i--)
            {
                if (!steps.Ids.TryGetValue(i, out int id))
                    continue;
                if (Resolve(portal.Map, id, nodes[i + 1], nodes[i]) is not { } onward
                    || onward.DelayFor(steps.TraverseParms.pawn) < 0
                    || !reachability.CanReach(from, nodes[i + 1], PathEndMode.OnCell, steps.TraverseParms))
                    return false;
                from = nodes[i];
            }
            return from != portal.Exit && reachability.CanReach(from, destination, endMode, steps.TraverseParms);
        }
        finally
        {
            checkingSegments = false;
        }
    }

    internal static Portal AvoidedPortal(PathRequest request) =>
        detours.TryGetValue(request, out var portal) ? portal : null;

    internal static PathRequest RequestDetour(Pawn pawn, Portal occupied, PawnPath path, LocalTargetInfo destination,
        PathEndMode endMode)
    {
        if (!pathSteps.TryGetValue(path, out var steps))
            return null;

        Map map = pawn.Map;
        // A skip-only order should keep waiting when neither walking nor another
        // unoccupied crossing can get to its destination.
        if (!CanReachThroughPortals(map, pawn.Position, destination, endMode, steps.TraverseParms, detour: true))
            return null;

        var request = map.pathFinder.CreateRequest(pawn.Position, destination, null, steps.TraverseParms,
            PathFinderCostTuning.For(pawn), endMode, pawn);
        detours.Add(request, occupied);
        map.pathFinder.PushRequest(request);
        return request;
    }

    private static void ExtendReachability(IntVec3 start, LocalTargetInfo dest, PathEndMode peMode,
        TraverseParms traverseParams, Map ___map, ref bool __result)
    {
        if (!__result && !checkingSegments && traverseParams.pawn is { } pawn && pawn.Spawned && pawn.Map == ___map)
            __result = CanReachThroughPortals(___map, start, dest, peMode, traverseParams);
    }

    // StartPath uses a pawnless PassDoors query. Keep that gate, then test registered
    // routes with the moving pawn and the permissions used by its path request.
    private static IEnumerable<CodeInstruction> UsePawnForStartGate(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        int call = codes.FindIndex(code => code.Calls(ReachabilityMethod));
        if (call < 0 || codes.FindLastIndex(code => code.Calls(ReachabilityMethod)) != call)
            throw new InvalidOperationException("Unsupported StartPath reachability gate.");

        var loadFollower = new CodeInstruction(OpCodes.Ldarg_0);
        loadFollower.labels.AddRange(codes[call].labels);
        codes[call].labels.Clear();
        codes.Insert(call, loadFollower);
        codes.Insert(call + 1, new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(Pawn_PathFollower), "pawn")));
        codes[call + 2].opcode = OpCodes.Call;
        codes[call + 2].operand = AccessTools.Method(typeof(ABRegisteredPortals), nameof(StartGate));
        return codes;
    }

    private static bool StartGate(Reachability reachability, IntVec3 start, LocalTargetInfo dest, PathEndMode peMode,
        TraverseParms vanilla, Pawn pawn)
    {
        if (reachability.CanReach(start, dest, peMode, vanilla))
            return true;
        Job job = pawn.CurJob;
        return CanReachThroughPortals(pawn.Map, start, dest, peMode,
            TraverseParms.For(pawn, Danger.Deadly, canBashDoors: job?.canBashDoors == true,
                canBashFences: job?.canBashFences == true));
    }

    private static bool CanReachThroughPortals(Map map, IntVec3 start, LocalTargetInfo dest, PathEndMode endMode,
        TraverseParms parms, bool detour = false)
    {
        var portals = For(map);
        var network = NetworkFor(map);
        if ((portals == null && network == null) || !start.InBounds(map) || !dest.IsValid || !dest.Cell.InBounds(map)
            || (dest.HasThing && dest.Thing.MapHeld != map))
            return false;

        // Vanilla answers each walking leg with its original TraverseParms and cache.
        // Directed portal results depend on live state and stay outside that cache.
        checkingSegments = true;
        try
        {
            if (detour && map.reachability.CanReach(start, dest, endMode, parms))
                return true;

            var travel = network?.Query(parms.pawn, detour);
            if (travel == null && portals == null)
                return false;

            Dictionary<IntVec3, List<IntVec3>> usable = null;
            if (portals != null)
                foreach (Portal portal in portals.Values)
                {
                    if (portal.DelayFor(parms.pawn) < 0)
                        continue;
                    usable ??= new();
                    if (!usable.TryGetValue(portal.Entry, out var exits))
                        usable.Add(portal.Entry, exits = new());
                    exits.Add(portal.Exit);
                }

            var travelExits = travel == null ? null : new HashSet<IntVec3>();
            if (travel != null)
                foreach (var exit in travel.Exits)
                    travelExits.Add(exit.Cell);

            var open = new Queue<IntVec3>();
            var reached = new HashSet<IntVec3> { start };
            var entered = usable == null ? null : new HashSet<IntVec3>();
            open.Enqueue(start);
            while (open.Count > 0)
            {
                IntVec3 from = open.Dequeue();
                if (usable != null)
                    foreach (var pair in usable)
                    {
                        if (entered.Contains(pair.Key) || !CanWalkTo(pair.Key))
                            continue;
                        entered.Add(pair.Key);
                        foreach (IntVec3 exit in pair.Value)
                            if (Visit(exit))
                                return true;
                    }

                if (travelExits == null || travelExits.Count == 0)
                    continue;
                foreach (var entry in travel.Entries)
                {
                    if ((travelExits.Count == 1 && travelExits.Contains(entry.Cell)) || !CanWalkTo(entry.Cell))
                        continue;
                    // A reachable entrance opens every remaining exit except its own cell.
                    bool repeat = travelExits.Contains(entry.Cell) && !reached.Contains(entry.Cell);
                    foreach (IntVec3 exit in travelExits)
                        if (exit != entry.Cell && Visit(exit))
                            return true;
                    travelExits.Clear();
                    if (!repeat)
                        break;
                    travelExits.Add(entry.Cell);
                }

                bool CanWalkTo(IntVec3 cell) =>
                    map.reachability.CanReach(from, cell, PathEndMode.OnCell, parms);
            }
            return false;

            bool Visit(IntVec3 exit)
            {
                if (!reached.Add(exit))
                    return false;
                if (map.reachability.CanReach(exit, dest, endMode, parms))
                    return true;
                open.Enqueue(exit);
                return false;
            }
        }
        finally
        {
            checkingSegments = false;
        }
    }
}
