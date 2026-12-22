using System;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// A wall built on an upper floor links to a roof edge beside it, as it would to the wall
    /// the edge shows: the wall below runs on into the wall above instead of the upper wall
    /// closing itself off with an outline where the rim meets it. The rim links back
    /// (ABRoofEdge.LinkMask). Vanilla links by the link grid, which knows nothing of a wall one
    /// floor down.
    /// </summary>
    [HarmonyPatch(typeof(Graphic_Linked), nameof(Graphic_Linked.ShouldLinkWith))]
    public static class Patch_Graphic_Linked_ABRoofEdgeLink
    {
        private static void Postfix(IntVec3 c, Thing parent, ref bool __result)
        {
            if (__result || !(parent is Building building) || !parent.Spawned || !ABGuard.On(ABGuard.Rendering))
            {
                return;
            }
            // A rooftop south of the wall is what the wall's face stands on: linking that way
            // would take the face off.
            if (c == parent.Position + IntVec3.South)
            {
                return;
            }
            Map map = parent.Map;
            // Every linked thing asks about every neighbour while its section prints: the
            // terrain test turns nearly all of them away before anything else is read.
            if (!c.InBounds(map) || map.terrainGrid.TerrainAt(c) != ABDefOf.AB_RoofSurface)
            {
                return;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !ABRoofEdge.IsEdgeWall(building))
                {
                    return;
                }
                // Linked exactly when the rim links back, so a side is never open on both.
                if (ABRoofEdge.TryEdge(map, bands, c, out Building wall, out _))
                {
                    IntVec3 d = parent.Position - c;
                    int bit = d == IntVec3.North ? 1 : d == IntVec3.East ? 2 : d == IntVec3.South ? 4 : d == IntVec3.West ? 8 : 0;
                    __result = bit != 0 && (ABRoofEdge.LinkMask(map, bands, c, wall) & bit) != 0;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "roof edge wall link");
            }
        }
    }
}
