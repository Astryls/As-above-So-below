using System;
using System.Buffers;
using System.Collections.Generic;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Every cell a pawn can dig to, from one flood. The pass rule is vanilla's
    /// `Reachability.CheckCellBasedReachability`, which floods once per destination and never
    /// takes a stair. This one can also take the crossings a path request for the pawn would
    /// get, so it matches what `FindPathNow` can path in the same mode.
    /// </summary>
    internal sealed class ABDigReach : IDisposable
    {
        private readonly int width;
        private readonly int area;
        private bool[] reached;

        private ABDigReach(Map map)
        {
            width = map.Size.x;
            area = map.cellIndices.NumGridCells;
            reached = ArrayPool<bool>.Shared.Rent(area);
            Array.Clear(reached, 0, area);
        }

        public void Dispose()
        {
            if (reached != null)
            {
                ArrayPool<bool>.Shared.Return(reached);
                reached = null;
            }
        }

        internal bool Contains(IntVec3 c) => reached[c.z * width + c.x];

        internal bool TouchesEdgeOf(CellRect floor)
        {
            foreach (IntVec3 c in floor.EdgeCells)
            {
                if (Contains(c))
                {
                    return true;
                }
            }
            return false;
        }

        internal static ABDigReach From(Pawn pawn, TraverseMode mode, Danger danger, bool crossFloors)
        {
            Map map = pawn.Map;
            var reach = new ABDigReach(map);
            int[] queue = ArrayPool<int>.Shared.Rent(reach.area);
            try
            {
                Dictionary<int, List<ABNativePortals.Edge>> crossings = null;
                ABNativePortals.TravelEdges travel = null;
                if (crossFloors)
                {
                    crossings = ABNativePortals.CrossingsFor(map, pawn, out travel);
                }
                reach.Flood(map, TraverseParms.For(pawn, danger, mode), map.cellIndices.CellToIndex(pawn.Position),
                    crossings, travel, queue);
                return reach;
            }
            catch
            {
                reach.Dispose();
                throw;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(queue);
            }
        }

        private void Flood(Map map, TraverseParms tp, int start, Dictionary<int, List<ABNativePortals.Edge>> crossings,
            ABNativePortals.TravelEdges travel, int[] queue)
        {
            bool notWater = tp.mode == TraverseMode.PassAllDestroyableThingsNotWater;
            bool playerOwned = tp.mode == TraverseMode.PassAllDestroyablePlayerOwnedThings;
            Faction player = Faction.OfPlayer;
            var pathGrid = map.pathing.For(tp).pathGrid;
            EdificeGrid edifices = map.edificeGrid;
            TerrainGrid terrain = map.terrainGrid;
            Region[] regions = map.regionGrid.DirectGrid;
            Region lastRegion = null;
            bool lastAllowed = true;
            HashSet<int> travelEntries = null;
            if (travel != null)
            {
                travelEntries = new HashSet<int>();
                foreach (var entry in travel.Entries)
                {
                    travelEntries.Add(entry.Cell);
                }
            }
            int count = 0;

            Visit(start);
            for (int head = 0; head < count; head++)
            {
                int i = queue[head];
                int x = i % width;
                if (x > 0)
                {
                    Visit(i - 1);
                }
                if (x < width - 1)
                {
                    Visit(i + 1);
                }
                if (i >= width)
                {
                    Visit(i - width);
                }
                if (i < area - width)
                {
                    Visit(i + width);
                }
                if (crossings != null && crossings.TryGetValue(i, out List<ABNativePortals.Edge> edges))
                {
                    foreach (ABNativePortals.Edge edge in edges)
                    {
                        Visit(edge.Exit);
                    }
                }
                // Any entrance of a travel network leads to all its exits.
                if (travelEntries != null && travelEntries.Contains(i))
                {
                    travelEntries = null;
                    foreach (var exit in travel.Exits)
                    {
                        Visit(exit.Cell);
                    }
                }
            }

            void Visit(int i)
            {
                if (!reached[i] && Passes(i))
                {
                    reached[i] = true;
                    queue[count++] = i;
                }
            }

            bool Passes(int i)
            {
                if (notWater && terrain.TerrainAt(i).IsWater)
                {
                    return false;
                }
                if (!pathGrid.WalkableFast(i))
                {
                    Building edifice = edifices[i];
                    if (edifice == null || !PathUtility.IsDestroyable(edifice)
                        || (playerOwned && edifice.Faction != player))
                    {
                        return false;
                    }
                }
                Region region = regions[i];
                if (region != lastRegion)
                {
                    lastRegion = region;
                    lastAllowed = region == null || region.Allows(tp, false);
                }
                return lastAllowed;
            }
        }
    }
}
