using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using RimWorld;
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

        internal static void Invalidate(Map map)
        {
            if (map != null && entries.TryGetValue(map, out Entry e))
            {
                e.stale = true;
            }
        }

        /// <summary>Unpollutes every polluted cell whose terrain cannot be polluted (open air
        /// that was polluted before AB_OpenAir set canBePolluted false). Natural rock over
        /// polluted ground keeps it, as in vanilla. No pawn can reach those
        /// cells to clean them, and leaving them in TrueCount over a count that excludes them
        /// overstates the world tile, past 100% when the sky is a large share.</summary>
        internal static void ClearAirPollution(Map map)
        {
            try
            {
                PollutionGrid grid = map.pollutionGrid;
                if (grid == null || grid.TotalPollution == 0)
                {
                    return;
                }
                int cleared = 0;
                foreach (IntVec3 c in map.AllCells)
                {
                    if (grid.IsPolluted(c) && !c.GetTerrain(map).canBePolluted)
                    {
                        grid.SetPolluted(c, false, silent: true);
                        cleared++;
                    }
                }
                if (cleared > 0)
                {
                    ABLog.Dev("pollution: cleared " + cleared + " polluted cell(s) that are not pollutable (open air, gutters).");
                }
            }
            catch (Exception e)
            {
                Log.Warning(ABLog.Tag + " pollution: clearing polluted open air failed (" + e.Message + ").");
            }
        }

        private static bool ChangesCount(Building b)
        {
            return b != null && b.def.IsEdifice() && !b.def.EverPollutable;
        }

        public static int CountFor(Map map)
        {
            if (!entries.TryGetValue(map, out Entry e))
            {
                e = new Entry();
                entries.Add(map, e);
                map.events.TerrainChanged += _ => e.stale = true;
                // Only an edifice whose def is never pollutable changes EverPollutable for its
                // cell; conduits, furniture and frames do not move the count.
                map.events.BuildingSpawned += b => { if (ChangesCount(b)) e.stale = true; };
                map.events.BuildingDespawned += b => { if (ChangesCount(b)) e.stale = true; };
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

    public static partial class ABDevTools
    {
        [DebugAction("As above", "AB2: check pollution count cache",
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2CheckPollutionCount()
        {
            Map map = Find.CurrentMap;
            long t0 = ABPerfStats.Now();
            int vanillaCount = map.pollutionGrid.AllPollutableCells.Count;
            long tScan = ABPerfStats.Now() - t0;
            ABPollutionCount.CountFor(map);
            t0 = ABPerfStats.Now();
            int cached = ABPollutionCount.CountFor(map);
            long tCached = ABPerfStats.Now() - t0;
            Log.Warning(ABLog.Tag + " pollutable cells: vanilla scan " + vanillaCount + " in "
                + ABPerfStats.MsOf(tScan).ToString("0.000") + " ms, cached " + cached + " in "
                + ABPerfStats.MsOf(tCached).ToString("0.000") + " ms"
                + (vanillaCount == cached ? " (MATCH)" : " (MISMATCH)") + ", " + ABPollutionCount.recounts
                + " recount(s) this session" + (ABPollutionCount.broken ? ", STOOD DOWN" : ""));
            Messages.Message("AB2: pollution count " + (vanillaCount == cached ? "matches" : "MISMATCH") + ", see log.",
                vanillaCount == cached ? MessageTypeDefOf.TaskCompletion : MessageTypeDefOf.RejectInput, false);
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
