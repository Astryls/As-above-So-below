using System;
using RimWorld.Planet;

namespace AsAboveSoBelow;

internal static class ABFloorPlan
{
    internal const int StandardLimit = 7;

    // Floor indices also index the fixed arrays in the stacked renderer.
    internal const int TechnicalLimit = ABStackedWaylith.MaxFloors;

    internal static int Limit(bool allowMore) => allowMore ? TechnicalLimit : StandardLimit;

    internal static (int above, int below) Normalize(int above, int below, bool allowMore)
    {
        int extraFloors = Limit(allowMore) - 1;
        above = Math.Clamp(above, 0, extraFloors);
        return (above, Math.Clamp(below, 0, extraFloors - above));
    }

    internal static (int above, int below) CountsFor(PlanetTile tile)
    {
        if (!ABV2.Enabled || (ABOrbitRules.IsSpaceTile(tile) && !ABOrbitRules.SupportsStart()))
            return (0, 0);

        ABSettings settings = ABMod.Settings;
        return Normalize(settings?.upperLevels ?? 1, settings?.lowerLevels ?? 1,
            settings?.allowMoreFloors ?? false);
    }
}
