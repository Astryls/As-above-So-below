using System;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AsAboveSoBelow;
internal static class ABOrbitRules
{
    internal static bool IsSpaceTile(PlanetTile tile)
    {
        if (!ModsConfig.OdysseyActive || !tile.Valid)
        {
            return false;
        }

        try
        {
            return tile.LayerDef?.isSpace ?? false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool InVacuum(Map map)
    {
        if (!ModsConfig.OdysseyActive || map == null)
        {
            return false;
        }

        try
        {
            return map.Biome?.inVacuum ?? false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool OrbitalLanding(Map map) => InVacuum(map) && IsSpaceTile(map.Tile);

    internal static bool CanLandAt(Map map, IntVec3 cell)
    {
        TerrainDef terrain = cell.GetTerrain(map);
        return terrain == TerrainDefOf.Space || terrain == ABDefOf.AB_OrbitalLanding || PlatformGround(map, cell);
    }

    internal static bool ProjectsUpperLevel(Map map, IntVec3 below)
    {
        return !InVacuum(map) || PlatformGround(map, below);
    }

    internal static bool LinkMayRise(Map map, CellRect footprint) => LinkMayRise(map, footprint, visibleOnly: false);

    /// <summary>With <paramref name="visibleOnly"/>, unexplored cells are skipped: placement and the
    /// construction gate must not read what the fog hides. Frame completion and the spawn check every cell.
    /// </summary>
    internal static bool LinkMayRise(Map map, CellRect footprint, bool visibleOnly)
    {
        if (!InVacuum(map))
        {
            return true;
        }

        foreach (IntVec3 item in footprint)
        {
            if (visibleOnly && item.InBounds(map) && item.Fogged(map))
            {
                continue;
            }

            if (!item.InBounds(map) || !PlatformGround(map, item))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool PlatformGround(Map map, IntVec3 c)
    {
        if (map == null || !c.InBounds(map))
        {
            return false;
        }

        TerrainGrid terrainGrid = map.terrainGrid;
        TerrainDef foundation = terrainGrid.FoundationAt(c);
        if (foundation != null)
            return foundation.bridge && !foundation.IsSubstructure && HasAffordance(foundation, TerrainAffordanceDefOf.Heavy);

        return IsPlatformDef(terrainGrid.BaseTerrainAt(c));
    }

    internal static bool IsPlatformDef(TerrainDef t)
    {
        if (t == null || t.exposesToVacuum || t.isFoundation || t.IsSubstructure)
        {
            return false;
        }

        // Odyssey generates these from the stone def. Hewn and smooth stone
        // need not be natural, and rough stone can be terraformable.
        if (ModsConfig.OdysseyActive && (t == TerrainDefOf.Vacstone_Rough
            || t == TerrainDefOf.Vacstone_RoughHewn || t == TerrainDefOf.Vacstone_Rough.smoothedTerrain))
            return true;

        if (t.natural && !t.canEverTerraform && !t.layerable && HasAffordance(t, TerrainAffordanceDefOf.Walkable) && HasAffordance(t, TerrainAffordanceDefOf.Heavy))
        {
            return true;
        }

        return t.defName != null && t.defName.IndexOf("Platform", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool HasAffordance(TerrainDef t, TerrainAffordanceDef a)
    {
        return a != null && t.affordances != null && t.affordances.Contains(a);
    }

    internal static bool SupportsStart()
    {
        if (!ModsConfig.OdysseyActive)
            return true;

        GameInitData init = Find.GameInitData;
        if (init != null && init.startingTile.Valid)
            return !IsSpaceTile(init.startingTile) || init.mapGeneratorDef == MapGeneratorDefOf.OrbitalRelay;

        // Advanced settings can open before the forced map has picked its tile.
        if (Find.Scenario != null)
        {
            foreach (ScenPart part in Find.Scenario.AllParts)
                if (part is ScenPart_ForcedMap forced && forced.layerDef?.isSpace == true)
                    return forced.mapGenerator == MapGeneratorDefOf.OrbitalRelay;
        }
        return true;
    }
}
