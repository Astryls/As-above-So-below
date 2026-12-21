using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Refuses a new construction order whose footprint touches an exposed wall top: the
    /// unroofed top of a wall, door, column or rock on the level below. A real roof below
    /// turns the cell into rooftop, which accepts work as usual.
    ///
    /// Build, copy, install, reinstall, auto-rebuild, trap rearm and prefab placement all
    /// reach CanPlaceBlueprintAt_NewTemp (the older CanPlaceBlueprintAt delegates to it), so
    /// this one postfix covers every vanilla route that creates player construction.
    ///
    /// Only placement is refused. AB_WallTop keeps its Light, Medium and Heavy affordances
    /// on purpose: vanilla's terrain-change recheck (TerrainGrid.DoTerrainChangedEffects)
    /// cancels any blueprint or frame whose CanBuildOnTerrain fails, so removing them would
    /// cancel existing orders and stocked frames when a roof over a wall is removed. Orders
    /// and finishes made before a roof came off therefore stay and can still be finished.
    ///
    /// The test reads the top layer only. A floor already lying on a wall top is its own
    /// walkable surface and is not exposed, so work on it is decided by vanilla's rules.
    /// </summary>
    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.CanPlaceBlueprintAt_NewTemp))]
    public static class Patch_GenConstruct_ABWallTopPlacement
    {
        public static void Postfix(BuildableDef entDef, IntVec3 center, Rot4 rot, Map map,
            ref AcceptanceReport __result)
        {
            if (!__result.Accepted || map == null || entDef == null || ABDefOf.AB_WallTop == null)
            {
                return;
            }
            foreach (IntVec3 c in GenAdj.OccupiedRect(center, rot, entDef.Size))
            {
                if (c.InBounds(map) && map.terrainGrid.TerrainAt(c) == ABDefOf.AB_WallTop)
                {
                    __result = new AcceptanceReport("AB_WallTopNeedsRoof".Translate());
                    return;
                }
            }
        }
    }
}
