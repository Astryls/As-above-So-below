using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Invalidate the changed column for terrain and covering building edits.
    ///
    /// The ordinary terrain, foundation, temporary terrain and color writers
    /// funnel through DoTerrainChangedEffects. Under-terrain and unsafe gravship
    /// writes bypass it and have their own patches.
    ///
    /// Other columns remain valid. Bulk rewrites still invalidate the whole map.
    /// </summary>
    [HarmonyPatch(typeof(TerrainGrid), "DoTerrainChangedEffects")]
    public static class Patch_TerrainGrid_ABSeeBelowDirty
    {
        private static void Postfix(Map ___map, IntVec3 c)
        {
            ABBands.CompOf(___map)?.DirtySeeBelowColumn(c);
        }
    }

    // The under-layer can change which terrain is visible over a foundation.
    [HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.SetUnderTerrain))]
    public static class Patch_TerrainGrid_ABSeeBelowDirtyUnder
    {
        private static void Postfix(Map ___map, IntVec3 __0)
        {
            ABBands.CompOf(___map)?.DirtySeeBelowColumn(__0);
        }
    }

    /// <summary>
    /// TryResolveVisibleBelow stops on a level whose see-through cell holds a covering
    /// building (ABBands.CoveredAt, #21), so its per-terrain-version cache must also turn
    /// over when such a building appears or goes. Only covering buildings on see-through
    /// terrain matter, which in play is a wall built on, or removed from, a wall top.
    /// </summary>
    [HarmonyPatch(typeof(EdificeGrid), nameof(EdificeGrid.Register))]
    public static class Patch_EdificeGrid_ABSeeBelowDirty
    {
        internal static void Dirty(Map map, Building ed)
        {
            if (map == null || ed == null || ed.def == null || !ed.def.coversFloor)
            {
                return;
            }
            ABBandMap bands = ABBands.CompOf(map);
            foreach (IntVec3 c in ed.OccupiedRect())
            {
                if (!c.InBounds(map) || !ABBands.SeesThrough(map.terrainGrid.TerrainAt(c)))
                {
                    continue;
                }
                bands?.DirtySeeBelowColumn(c);
            }
        }

        private static void Postfix(Map ___map, Building ed)
        {
            Dirty(___map, ed);
        }
    }

    [HarmonyPatch(typeof(EdificeGrid), nameof(EdificeGrid.DeRegister))]
    public static class Patch_EdificeGrid_ABSeeBelowDirtyRemove
    {
        private static void Postfix(Map ___map, Building ed)
        {
            Patch_EdificeGrid_ABSeeBelowDirty.Dirty(___map, ed);
        }
    }

    /// <summary>See above: the one TerrainGrid writer that bypasses
    /// DoTerrainChangedEffects. Gravship moves rewrite terrain wholesale.</summary>
    [HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.RemoveGravshipTerrainUnsafe))]
    public static class Patch_TerrainGrid_ABSeeBelowDirtyGravship
    {
        private static void Postfix(Map ___map)
        {
            ABBands.CompOf(___map)?.DirtySeeBelowCache();
            ABPollutionCount.Invalidate(___map);
        }
    }
}
