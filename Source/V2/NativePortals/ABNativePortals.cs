using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Unity.Collections.LowLevel.Unsafe;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow;

[StaticConstructorOnStartup]
internal static class ABNativePortals
{
    private const string HarmonyId = "astryl.asabovesobelow.nativeportals";
    private static readonly ConditionalWeakTable<Map, Geometry> graphs = new();
    private static readonly ConcurrentDictionary<IntPtr, SearchContext> pending = new();
    // Prepare asks every link end the same two permission questions for one pawn; an elevator shaft is up to
    // 4 lanes x 42 level pairs, so the answers are kept for the one request.
    [ThreadStatic] private static Dictionary<Building_Door, bool> passable;
    private static bool active;
    private static readonly List<Link> NoLinks = new();
    private delegate void PatherAction(Pawn_PathFollower pather);
    private static PatherAction setupNextCell, arrive;
    private static AccessTools.FieldRef<Pawn_PathFollower, int> lastEnteredCellTick, lastMovedTick;
    private static AccessTools.FieldRef<Pawn_PathFollower, float> movePercentage;
    private static AccessTools.FieldRef<Pawn_PathFollower, bool> willCollide;
    private static AccessTools.FieldRef<Pawn_PathFollower, Pawn> lastBlocker;

    internal readonly struct Link
    {
        public readonly Building_Door Near, Far;
        public readonly IntVec3 Entry, Exit;
        public readonly int Delay;

        internal Link(Building_Door near, Building_Door far, IntVec3 entry, IntVec3 exit, int delay)
        {
            Near = near;
            Far = far;
            Entry = entry;
            Exit = exit;
            Delay = delay;
        }
    }

    internal readonly struct Edge
    {
        public readonly int Exit, Cost;

        internal Edge(int exit, int cost)
        {
            Exit = exit;
            Cost = cost;
        }
    }

    private sealed class Geometry
    {
        public readonly List<Link> Links = new();
        // BeforeMove looks a link up by the cell the pawn stands on, CanCarry by its two ends. Both used to walk
        // the whole list, which an elevator shaft makes long (8 lanes per level pair for a 2x2 car).
        public readonly Dictionary<IntVec3, List<Link>> ByEntry = new();
        public readonly Dictionary<(Building_Door, Building_Door), List<Link>> ByPair = new();

        public void Add(Link link)
        {
            Links.Add(link);
            if (!ByEntry.TryGetValue(link.Entry, out List<Link> here))
                ByEntry[link.Entry] = here = new List<Link>();
            here.Add(link);
            if (!ByPair.TryGetValue((link.Near, link.Far), out List<Link> pair))
                ByPair[(link.Near, link.Far)] = pair = new List<Link>();
            pair.Add(link);
        }
    }

    internal sealed class SearchContext
    {
        public int Slot;
        public bool CanProject;
        public Dictionary<int, Edge[]> Edges;
    }

    static ABNativePortals()
    {
        var harmony = new Harmony(HarmonyId);
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(ABNativePortalKernel).TypeHandle);
            harmony.Patch(Require(typeof(PathFinderJob), nameof(PathFinderJob.Execute)),
                transpiler: new HarmonyMethod(typeof(ABNativePortalKernel), nameof(ABNativePortalKernel.Rewrite)));
            harmony.Patch(Require(typeof(PathFinder), "ParameterizePathJob"),
                postfix: Hook(nameof(Prepare)));
            Type follower = typeof(Pawn_PathFollower);
            MethodInfo setup = Require(follower, "SetupMoveIntoNextCell");
            harmony.Patch(setup, prefix: Hook(nameof(BeforeMove)));
            setupNextCell = AccessTools.MethodDelegate<PatherAction>(setup);
            arrive = AccessTools.MethodDelegate<PatherAction>(Require(follower, "PatherArrived"));
            lastEnteredCellTick = AccessTools.FieldRefAccess<Pawn_PathFollower, int>("lastEnteredCellTick");
            lastMovedTick = AccessTools.FieldRefAccess<Pawn_PathFollower, int>("lastMovedTick");
            movePercentage = AccessTools.FieldRefAccess<Pawn_PathFollower, float>("cachedMovePercentage");
            willCollide = AccessTools.FieldRefAccess<Pawn_PathFollower, bool>("cachedWillCollideNextCell");
            lastBlocker = AccessTools.FieldRefAccess<Pawn_PathFollower, Pawn>("lastBlocker");
            harmony.Patch(Require(follower, "TryEnterNextPathCell"), prefix: Hook(nameof(WhileHolding)));
            harmony.Patch(Require(follower, "NeedNewPath"), prefix: Hook(nameof(WhileHolding)));
            active = true;
            Log.Message(ABLog.Tag + " Native portal pathfinding active for stairs, ladders and elevators.");
        }
        catch (Exception exception)
        {
            harmony.UnpatchAll(HarmonyId);
            Log.Warning(ABLog.Tag + " Native portal pathfinding unavailable. " + exception);
        }
    }

    private static MethodInfo Require(Type type, string name, Type[] parameters = null) =>
        AccessTools.Method(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

    private static HarmonyMethod Hook(string name) => new(typeof(ABNativePortals), name);

    internal static void Invalidate(Map map)
    {
        if (map != null)
            graphs.Remove(map);
    }

    private static Geometry GraphFor(Map map) => graphs.GetValue(map, BuildGraph);

    /// <summary>Every stair crossing on the map (one per direction). Read only.</summary>
    internal static List<Link> LinksFor(Map map) => GraphFor(map).Links;

    private static Geometry BuildGraph(Map map)
    {
        var geometry = new Geometry();
        foreach (var pair in ABWormhole.PortalPairs(map))
        {
            if (ElevatorCrossable(pair.Key, pair.Value, out int ride))
            {
                AddElevatorLanes(geometry, pair.Key, pair.Value, ride);
                continue;
            }

            if (!Crossable(pair.Key, pair.Value, out ABApproach first, out ABApproach second, out int firstDelay,
                    out int secondDelay))
            {
                continue;
            }

            geometry.Add(new Link(pair.Key, pair.Value, first.mouth, second.mouth, firstDelay));
            geometry.Add(new Link(pair.Value, pair.Key, second.mouth, first.mouth, secondDelay));
        }
        return geometry;
    }

    /// <summary>Whether native routing can cross between these two link ends: both directional (not the elevator),
    /// both with a portal delay, both mouths on a level, on different levels. The ONE rule: ABWormhole only stitches
    /// regions for pairs that pass it, so region reachability never offers a trip the pather cannot make.</summary>
    // Without the pathfinder hooks nothing can cross, so nothing may be stitched: CanReach would offer every
    // cross-level job forever.
    internal static bool Crossable(Building_Door a, Building_Door b) =>
        active && (Crossable(a, b, out _, out _, out _, out _) || ElevatorCrossable(a, b, out _));

    /// <summary>Two cars of one elevator shaft on different levels. A car has no open side: every footprint cell
    /// is a lane of its own, entered from any direction, and its counterpart is the cell at the same offset in the
    /// other car. The ride costs the same both ways, so one delay serves both directions.</summary>
    internal static bool ElevatorCrossable(Building_Door a, Building_Door b, out int ride)
    {
        ride = 0;
        if (a is not Building_ABStairs2 ca || b is not Building_ABStairs2 cb || !ca.LinksAllLevels || !cb.LinksAllLevels
            || !a.Spawned || !b.Spawned || a.Map != b.Map || !ABBands.Banded(a.Map))
            return false;
        Map map = a.Map;
        CellRect ra = a.OccupiedRect(), rb = b.OccupiedRect();
        if (ra.Width != rb.Width || ra.Height != rb.Height || ABBands.SameBand(map, a.Position, b.Position))
            return false;
        foreach (IntVec3 cell in ra)
            if (!cell.InBounds(map) || ABBands.InGutter(map, cell))
                return false;
        foreach (IntVec3 cell in rb)
            if (!cell.InBounds(map) || ABBands.InGutter(map, cell))
                return false;
        return ABStairAnim.TryPortalDelay(a, b, out ride);
    }

    private static void AddElevatorLanes(Geometry geometry, Building_Door a, Building_Door b, int ride)
    {
        CellRect ra = a.OccupiedRect(), rb = b.OccupiedRect();
        for (int dz = 0; dz < ra.Height; dz++)
        {
            for (int dx = 0; dx < ra.Width; dx++)
            {
                var ca = new IntVec3(ra.minX + dx, 0, ra.minZ + dz);
                var cb = new IntVec3(rb.minX + dx, 0, rb.minZ + dz);
                geometry.Add(new Link(a, b, ca, cb, ride));
                geometry.Add(new Link(b, a, cb, ca, ride));
            }
        }
    }

    /// <summary>Whether this pair's crossing can be taken at all: for stairs both mouths, for an elevator any one
    /// lane (a car with a crate on one cell still rides from the other three).</summary>
    internal static bool AnyMouthWalkable(Map map, Building_Door a, Building_Door b)
    {
        if (ElevatorCrossable(a, b, out _))
        {
            CellRect ra = a.OccupiedRect(), rb = b.OccupiedRect();
            for (int dz = 0; dz < ra.Height; dz++)
                for (int dx = 0; dx < ra.Width; dx++)
                    if (new IntVec3(ra.minX + dx, 0, ra.minZ + dz).Walkable(map)
                        && new IntVec3(rb.minX + dx, 0, rb.minZ + dz).Walkable(map))
                        return true;
            return false;
        }
        return Crossable(a, b, out ABApproach first, out ABApproach second, out _, out _)
            && first.mouth.Walkable(map) && second.mouth.Walkable(map);
    }

    internal static bool Crossable(Building_Door a, Building_Door b, out ABApproach first, out ABApproach second,
        out int firstDelay, out int secondDelay)
    {
        first = default;
        second = default;
        firstDelay = secondDelay = 0;
        if (a == null || b == null || !a.Spawned || !b.Spawned || a.Map != b.Map)
            return false;
        Map map = a.Map;
        return ABStairAnim.TryPortalDelay(a, out firstDelay) && ABStairAnim.TryPortalDelay(b, out secondDelay)
            && ABLinkApproach.TryGet(a, out first) && ABLinkApproach.TryGet(b, out second)
            && first.mouth.InBounds(map) && second.mouth.InBounds(map)
            && !ABBands.InGutter(map, first.mouth) && !ABBands.InGutter(map, second.mouth)
            && !ABBands.SameBand(map, first.mouth, second.mouth);
    }

    // Native routing is the only crossing implementation: every banded map uses it. A pair it cannot cross is
    // simply not a crossing (and not stitched), instead of switching the whole map to another planner.
    internal static bool UsesNativeRouting(Map map) =>
        active && map != null && ABBands.Banded(map);

    internal static bool CanUseMouths(Map map, Pawn pawn, Link link)
    {
        if (!link.Near.Spawned || !link.Far.Spawned || link.Near.Map != map || link.Far.Map != map)
            return false;

        // Test the live grid even when the geometry is cached. New requests must omit
        // a blocked edge so replanning from a rejected carry cannot select it again.
        if (pawn == null)
            return link.Entry.Walkable(map) && link.Exit.Walkable(map);

        return link.Entry.WalkableBy(map, pawn) && link.Exit.WalkableBy(map, pawn)
            && !link.Near.IsForbiddenToPass(pawn) && !link.Far.IsForbiddenToPass(pawn)
            && link.Near.CanPhysicallyPass(pawn) && link.Far.CanPhysicallyPass(pawn);
    }

    internal static bool CanCarry(Pawn pawn, Building_Door near, Building_Door far) =>
        GraphFor(pawn.Map).ByPair.TryGetValue((near, far), out List<Link> lanes)
        && lanes.Exists(link => CanUseMouths(pawn.Map, pawn, link));

    internal static bool CanCommit(Pawn pawn, Link planned)
    {
        Map map = pawn.Map;
        if (map == null || pawn.Position != planned.Entry || !CanUseMouths(map, pawn, planned))
            return false;
        if (ElevatorCrossable(planned.Near, planned.Far, out int ride))
        {
            if (ride != planned.Delay)
                return false;
        }
        else if (!Crossable(planned.Near, planned.Far, out ABApproach near, out ABApproach far, out _, out _)
            || near.mouth != planned.Entry || far.mouth != planned.Exit)
            return false;

        return GraphFor(map).ByPair.TryGetValue((planned.Near, planned.Far), out List<Link> lanes)
            && lanes.Exists(link => link.Entry == planned.Entry && link.Exit == planned.Exit);
    }

    internal static void Replan(Pawn pawn, LocalTargetInfo destination, PathEndMode endMode)
    {
        pawn.pather.StopDead();
        if (ValidDestination(pawn, destination))
            pawn.pather.StartPath(destination, endMode);
        else if (pawn.CurJob != null)
            pawn.jobs.EndCurrentJob(JobCondition.Incompletable, false);
    }

    internal static bool ValidDestination(Pawn pawn, LocalTargetInfo destination) =>
        destination.IsValid && (!destination.HasThing
            || (!destination.ThingDestroyed && destination.Thing.Spawned && destination.Thing.Map == pawn.Map));

    internal static void ParkAtMouth(Pawn pawn)
    {
        Pawn_PathFollower pather = pawn.pather;
        pather.nextCell = pawn.Position;
        pather.nextCellCostLeft = 0f;
        pather.nextCellCostTotal = 1f;
        movePercentage(pather) = 0f;
        willCollide(pather) = false;
        lastBlocker(pather) = null;
    }

    internal static void LandAtMouth(Pawn pawn)
    {
        // Only the pather owns the pooled path. Leave Peek(0) at the new position,
        // just as vanilla does after walking into a previously selected cell.
        pawn.Position = pawn.pather.curPath.ConsumeNextNode();
        ParkAtMouth(pawn);
        lastEnteredCellTick(pawn.pather) = lastMovedTick(pawn.pather) = GenTicks.TicksGame;
        pawn.Drawer.tweener.ResetTweenedPosToRoot();
    }

    internal static void ResumeAtMouth(Pawn pawn, LocalTargetInfo destination, PathEndMode endMode)
    {
        Pawn_PathFollower pather = pawn.pather;
        if (pawn.CanReachImmediate(destination, endMode))
            arrive(pather);
        else if (pather.curPath.NodesLeftCount > 1 && CanResumeNextStep(pawn, pather.curPath))
            setupNextCell(pather);
        else
            Replan(pawn, destination, endMode);
    }

    private static bool CanResumeNextStep(Pawn pawn, PawnPath path)
    {
        Map map = pawn.Map;
        IntVec3 mouth = pawn.Position;
        IntVec3 next = NextMoveCell(path, mouth);
        if (IsPortalMove(map, mouth, next))
            return true; // BeforeMove validates the next portal, including its live permissions.

        // Vanilla consumes the step before checking WalkableBy and requests from nextCell.
        // Check the live step while nextCell is still the mouth. Vanilla handles pawn traffic.
        if (!next.InBounds(map) || !next.WalkableBy(map, pawn))
            return false;

        Job job = pawn.CurJob;
        if (next.GetDoor(map) is Building_Door door
            && (door.IsForbiddenToPass(pawn) || (door.BlocksPawn(pawn) && !door.CanPhysicallyPass(pawn)
                && job?.canBashDoors != true && !pawn.HostileTo(door))))
            return false;

        if (!mouth.AdjacentToDiagonal(next))
            return true;

        PathingContext context = map.pathing.For(pawn);
        bool canBashFences = job?.canBashFences == true;
        return !PathUtility.BlocksDiagonalMovement(mouth.x, next.z, context, canBashFences)
            && !PathUtility.BlocksDiagonalMovement(next.x, mouth.z, context, canBashFences);
    }

    private static void Prepare(ref PathFinderJob job, PathRequest request)
    {
        if (!UsesNativeRouting(request.map))
            return;

        Pawn pawn = request.TraverseParms.pawn;
        if (ABWormholePather.IsYieldPath(pawn, request.Target))
            return;

        bool animated = ABMod.Settings?.transitAnim == true;
        var links = new Dictionary<int, List<Edge>>();
        passable ??= new Dictionary<Building_Door, bool>();
        passable.Clear();
        int slot = ABBands.CompOf(request.map).Slot;
        bool canProject = slot > 0 && ABNativePortalKernel.ValidMoveCosts(job.moveTicksCardinal, job.moveTicksDiagonal);
        foreach (Link link in GraphFor(request.map).Links)
        {
            if (!CanUseMouthsCached(request.map, pawn, link))
                continue;
            int from = job.indices.CellToIndex(link.Entry);
            int to = job.indices.CellToIndex(link.Exit);
            if (!links.TryGetValue(from, out List<Edge> edges))
            {
                edges = new List<Edge>();
                links.Add(from, edges);
            }
            int delay = animated ? link.Delay : 0;
            edges.Add(new Edge(to, delay));
            if (canProject && ABNativePortalKernel.Octile(link.Entry.x - link.Exit.x,
                link.Entry.z % slot - link.Exit.z % slot, job.moveTicksCardinal, job.moveTicksDiagonal) > delay)
                canProject = false;
        }

        if (links.Count == 0)
            return;

        pending[PathKey(ref job)] = new SearchContext
        {
            Slot = slot,
            CanProject = canProject,
            Edges = links.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray())
        };
    }

    // CanUseMouths with each end's permission asked once per request. Same answer, link for link.
    private static bool CanUseMouthsCached(Map map, Pawn pawn, Link link)
    {
        if (!link.Near.Spawned || !link.Far.Spawned || link.Near.Map != map || link.Far.Map != map)
            return false;
        if (pawn == null)
            return link.Entry.Walkable(map) && link.Exit.Walkable(map);
        return link.Entry.WalkableBy(map, pawn) && link.Exit.WalkableBy(map, pawn)
            && Passable(pawn, link.Near) && Passable(pawn, link.Far);
    }

    private static bool Passable(Pawn pawn, Building_Door end)
    {
        if (!passable.TryGetValue(end, out bool ok))
        {
            ok = !end.IsForbiddenToPass(pawn) && end.CanPhysicallyPass(pawn);
            passable[end] = ok;
        }
        return ok;
    }

    private static unsafe IntPtr PathKey(ref PathFinderJob job) =>
        (IntPtr)NativeListUnsafeUtility.GetUnsafePtr(job.path);

    internal static void TakeContext(ref PathFinderJob job, out SearchContext context) =>
        pending.TryRemove(PathKey(ref job), out context);

    // The current cell remains the physical next cell while the portal edge is held.
    // Skip re-entering it or replanning just because the far mouth is occupied.
    // The rest of PatherTick still handles arrival, displacement and queued requests.
    private static bool WhileHolding(Pawn ___pawn) => !ABWormholePather.PausesNativePath(___pawn);

    // Setup consumes Peek(1), skipping it if it repeats the cell already selected.
    private static IntVec3 NextMoveCell(PawnPath path, IntVec3 nextCell) =>
        path.Peek(1) == nextCell && path.NodesLeftCount > 2 ? path.Peek(2) : path.Peek(1);

    private static bool IsPortalMove(Map map, IntVec3 from, IntVec3 to) =>
        (Math.Abs(to.x - from.x) > 1 || Math.Abs(to.z - from.z) > 1) && !ABBands.SameBand(map, from, to);

    private static bool BeforeMove(Pawn_PathFollower __instance, Pawn ___pawn, PawnPath ___curPath,
        IntVec3 ___nextCell, PathEndMode ___peMode)
    {
        if (!active || ___curPath == null || ___curPath.NodesLeftCount < 2
            || ___pawn?.Map == null || !ABBands.Banded(___pawn.Map))
            return true;

        IntVec3 next = NextMoveCell(___curPath, ___nextCell);
        IntVec3 at = ___pawn.Position;
        if (!IsPortalMove(___pawn.Map, at, next))
            return true;

        // StartPath can leave the previous path moving while its replacement is queued.
        // Stop consuming the old path here, and let the normal pather claim the new one.
        if (__instance.curPathRequest != null)
        {
            __instance.DisposeAndClearCurPath();
            return false;
        }

        LocalTargetInfo destination = __instance.Destination;
        Geometry graph = GraphFor(___pawn.Map);
        foreach (Link link in graph.ByEntry.TryGetValue(at, out List<Link> here) ? here : NoLinks)
        {
            if (link.Entry == at && link.Exit == next && ___curPath.Peek(0) == at && ___curPath.Peek(1) == next
                && CanCommit(___pawn, link))
            {
                ABWormholePather.CarryNative(___pawn, link, destination, ___peMode);
                return false;
            }
        }

        // The path's permission snapshot may be stale by the time the pawn reaches it.
        Invalidate(___pawn.Map);
        Replan(___pawn, destination, ___peMode);
        return false;
    }
}
