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

    internal static bool EmptyUpperTerrain(TerrainDef terrain, bool orbital) =>
        terrain == ABDefOf.AB_OpenAir || orbital && terrain == TerrainDefOf.Space;

    internal static bool CanLandAt(Map map, IntVec3 cell, TerrainAffordanceDef need)
    {
        if (map.terrainGrid.FoundationAt(cell)?.IsSubstructure == true)
            return false;

        // A mixed footprint can span existing ground and temporary footing. The
        // landing classifier separately protects all terrain plans on either.
        TerrainDef terrain = cell.GetTerrain(map);
        return terrain == TerrainDefOf.Space || terrain == ABDefOf.AB_OrbitalLanding
            || need == null || cell.GetAffordances(map).Contains(need);
    }

    internal static bool CanStartLink(Map map, ThingDef link, IntVec3 origin, Rot4 rotation,
        CellRect footprint, bool visibleOnly, Thing ignore, ThingDef stuff)
    {
        if (!InVacuum(map))
            return true;

        bool hasFog = false;
        foreach (IntVec3 cell in footprint)
        {
            if (!cell.InBounds(map))
                return false;
            if (visibleOnly && cell.Fogged(map))
            {
                hasFog = true;
                continue;
            }

            if (cell.GetTerrain(map) == TerrainDefOf.Space || map.terrainGrid.FoundationAt(cell)?.IsSubstructure == true)
                return false;
        }

        if (!hasFog)
            return GenConstruct.CanBuildOnTerrain(link, origin, map, rotation, ignore, stuff);

        // Vanilla scans the entire rectangle. For a partially explored link, check only
        // visible affordances and terrain plans until completion can inspect every cell.
        TerrainAffordanceDef need = link.GetTerrainAffordanceNeed(stuff);
        if (need == null)
            return true;

        foreach (IntVec3 cell in footprint)
        {
            if (cell.Fogged(map))
                continue;
            if (!cell.GetAffordances(map).Contains(need))
                return false;
            foreach (Thing plan in cell.GetThingList(map))
                if (plan != ignore && plan.def.entityDefToBuild is TerrainDef terrain && !terrain.affordances.Contains(need))
                    return false;
        }
        return true;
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
