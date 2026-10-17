using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// The pollutable-cell count behind `PollutionGrid.TotalPollutionPercent`, cached per
    /// banded map (card #1147).
    ///
    /// Vanilla's getter rebuilds `AllPollutableCells` with a LINQ pass over every map cell
    /// each time it is read, and `PollutionTick` reads it on every tick that polluted or
    /// cleaned a cell (to write the world tile's pollution). A stacked map is the size of a
    /// very large vanilla map, so each of those ticks pays a scan of the whole tower. The
    /// count depends only on each cell's edifice (`def.EverPollutable`) and terrain
    /// (`canBePolluted`), so it is cached and marked stale by the map's own TerrainChanged,
    /// BuildingSpawned and BuildingDespawned events, with a full recount at least every
    /// RecountTicks in case a terrain layer is written somewhere that raises no event.
    /// The cells themselves are counted with vanilla's own rule (`EverPollutable`).
    ///
    /// Open air is not pollutable (AB_OpenAir sets canBePolluted false), which also keeps
    /// the gutters and the sky out of the denominator: the world tile's pollution share is
    /// the share of real ground.
    /// </summary>
    public static class ABPollutionCount
    {
        private const int RecountTicks = 2500;

        private sealed class Entry
        {
            public int count = -1;
            public bool stale = true;
            public int countedAt = -RecountTicks;
        }

        private static readonly ConditionalWeakTable<Map, Entry> entries = new ConditionalWeakTable<Map, Entry>();

        internal static bool broken;

        public static int recounts;

        public static int CountFor(Map map)
        {
            if (!entries.TryGetValue(map, out Entry e))
            {
                e = new Entry();
                entries.Add(map, e);
                map.events.TerrainChanged += _ => e.stale = true;
                map.events.BuildingSpawned += _ => e.stale = true;
                map.events.BuildingDespawned += _ => e.stale = true;
            }
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (e.stale || now - e.countedAt >= RecountTicks || now < e.countedAt)
            {
                PollutionGrid grid = map.pollutionGrid;
                int n = 0;
                foreach (IntVec3 c in map.AllCells)
                {
                    if (grid.EverPollutable(c))
                    {
                        n++;
                    }
                }
                e.count = n;
                e.stale = false;
                e.countedAt = now;
                recounts++;
            }
            return e.count;
        }
    }

    [HarmonyPatch(typeof(PollutionGrid), nameof(PollutionGrid.TotalPollutionPercent), MethodType.Getter)]
    public static class Patch_PollutionGrid_ABCachedPollutableCount
    {
        private static readonly AccessTools.FieldRef<PollutionGrid, Map> fMap =
            AccessTools.FieldRefAccess<PollutionGrid, Map>("map");

        private static bool Prefix(PollutionGrid __instance, ref float __result)
        {
            if (ABPollutionCount.broken)
            {
                return true;
            }
            try
            {
                Map map = fMap(__instance);
                if (map == null || !ABBands.Banded(map))
                {
                    return true;
                }
                __result = (float)__instance.TotalPollution / (float)ABPollutionCount.CountFor(map);
                return false;
            }
            catch (Exception e)
            {
                ABPollutionCount.broken = true;
                Log.Warning(ABLog.Tag + " pollution count cache failed (" + e.Message
                    + "); TotalPollutionPercent goes back to vanilla's scan for this session.");
                return true;
            }
        }
    }
}
