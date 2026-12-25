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
