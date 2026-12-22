using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Terrain, building, fog and roof changes also dirty the same-floor rim and wall-corner
    /// layers within <see cref="RimReach"/>. The legacy projected rock root fill additionally
    /// needs AB_StackedBelow when its terrain sample changes on a lower floor.
    /// </summary>
    [HarmonyPatch(typeof(MapDrawer), nameof(MapDrawer.MapMeshDirty),
        new Type[] { typeof(IntVec3), typeof(ulong), typeof(bool), typeof(bool) })]
    public static class Patch_MapDrawer_ABStackedRimSignal
    {
        private static readonly AccessTools.FieldRef<MapDrawer, Map> MapRef =
            AccessTools.FieldRefAccess<MapDrawer, Map>("map");

        private static bool sending;

        /// <summary>How far from a cell the rim art reads: the rim's fades ask whether a neighbour
        /// is a rim tile, which reads that neighbour's neighbours, and a rock wall's corners read
        /// its eight neighbours' columns.</summary>
        private const int RimReach = 2;

        public static int StackedMirrors;

        private static void Postfix(MapDrawer __instance, IntVec3 loc, ulong dirtyFlags)
        {
            // MapMeshDirty itself does nothing outside play (map generation writes every cell).
            if (sending || Current.ProgramState != ProgramState.Playing)
            {
                return;
            }
            try
            {
                Map map = MapRef(__instance);
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                int fromBand = bands.BandOf(loc);
                if (fromBand < 0)
                {
                    return;
                }
                Send(map, bands, loc, fromBand, dirtyFlags);
            }
            catch (Exception e)
            {
                sending = false;
                Log.ErrorOnce(ABLog.Tag + " V2: rim signal threw: " + e, 762195871);
            }
        }

        /// <summary>How far above a changed wall the rooftop is rebuilt: a rooftop's colour is
        /// read from its whole room below, and auto roofed rooms are at most about 18 cells
        /// across (AutoBuildRoofAreaSetter's 320 cell limit).</summary>
        private const int RoofReach = 12;

        /// <summary>How far a tree's crown reaches over the floor above, in cells.</summary>
        private const int CrownReach = 2;

        /// <summary>
        /// The floor above draws from this one in two places that stacked rendering does not
        /// otherwise rebuild: roof edges and rooftop colour (walls, roofs and paint below) and
        /// tree crowns over an edge (plants below an opening). Paint and plants arrive as Things.
        /// </summary>
        private static void SendUp(Map map, ABBandMap bands, IntVec3 loc, int fromBand, ulong dirtyFlags)
        {
            ulong wallFlags = (ulong)MapMeshFlagDefOf.Buildings | (ulong)MapMeshFlagDefOf.Roofs;
            ulong things = (ulong)MapMeshFlagDefOf.Things;
            if ((dirtyFlags & (wallFlags | things)) == 0 || !bands.BandExists(fromBand + 1) || bands.InGutter(loc))
            {
                return;
            }
            IntVec3 above = bands.Translate(loc, fromBand + 1);
            if (!above.InBounds(map) || bands.InGutter(above))
            {
                return;
            }
            CellRect band = bands.RectOfBand(fromBand + 1);
            sending = true;
            try
            {
                bool wallChange = (dirtyFlags & wallFlags) != 0
                    || ((dirtyFlags & things) != 0 && (map.edificeGrid[loc]?.def.holdsRoof ?? false));
                if (wallChange)
                {
                    SectionLayer_ABRoofEdge.DirtySections(map, CellRect.CenteredOn(above, RoofReach).ClipInsideRect(band),
                        (ulong)ABDefOf.AB_StackedRoofEdge);
                    // In vacuum a roof below changes no terrain above (ABRoofEdge.RoofLook), so
                    // the drop shadow at the roof look's edge is not rebuilt by a terrain change.
                    if ((dirtyFlags & (ulong)MapMeshFlagDefOf.Roofs) != 0 && ABOrbitRules.InVacuum(map))
                    {
                        SectionLayer_ABRoofEdge.DirtySections(map, CellRect.CenteredOn(above, SectionLayer_ABStackedShade.Apron).ClipInsideRect(band),
                            (ulong)ABDefOf.AB_StackedShade);
                    }
                    // A wall built on the floor above links to the rim over this wall
                    // (Patch_Graphic_Linked_ABRoofEdgeLink), so it reprints when the rim comes or
                    // goes. Walls print in the things layer, the heaviest there is.
                    if (AnyEdgeWallAround(map, bands, above, 1, fromBand + 1))
                    {
                        map.mapDrawer.MapMeshDirty(above, (ulong)MapMeshFlagDefOf.Things, regenAdjacentCells: true, regenAdjacentSections: false);
                    }
                }
                if ((dirtyFlags & things) != 0 && ABStacked.ShowsLowerFloor(map.terrainGrid.TerrainAt(above)))
                {
                    SectionLayer_ABRoofEdge.DirtySections(map, CellRect.CenteredOn(above, CrownReach).ClipInsideRect(band),
                        (ulong)ABDefOf.AB_StackedCrown);
                }
            }
            finally
            {
                sending = false;
            }
        }

        private static void Send(Map map, ABBandMap bands, IntVec3 loc, int fromBand, ulong dirtyFlags)
        {
            SendUp(map, bands, loc, fromBand, dirtyFlags);
            ulong seen = (ulong)MapMeshFlagDefOf.Terrain | (ulong)MapMeshFlagDefOf.Buildings
                | (ulong)MapMeshFlagDefOf.FogOfWar | (ulong)MapMeshFlagDefOf.Roofs;
            if ((dirtyFlags & seen) == 0 || bands.InGutter(loc))
            {
                return;
            }
            sending = true;
            try
            {
                // A rooftop laid or lifted beside a wall on this floor changes that wall's links
                // to the rim (Patch_Graphic_Linked_ABRoofEdgeLink), and so does fog over it.
                // Whether a cell is a rim reads the drops all round it, so the reach is the rim's.
                if ((dirtyFlags & ((ulong)MapMeshFlagDefOf.Terrain | (ulong)MapMeshFlagDefOf.FogOfWar)) != 0 && fromBand > 0
                    && AnyEdgeWallAround(map, bands, loc, RimReach, fromBand))
                {
                    DirtyAround(map, bands, loc, fromBand, (ulong)MapMeshFlagDefOf.Things);
                }
                if (fromBand > bands.surfaceBand)
                {
                    DirtyAround(map, bands, loc, fromBand, (ulong)ABDefOf.AB_StackedRim);
                }
                if (ABStackedWaylith.Check())
                {
                    return;
                }

                for (int b = fromBand + 1; b < bands.bandCount; b++)
                {
                    IntVec3 above = bands.Translate(loc, b);
                    if (!above.InBounds(map) || bands.InGutter(above))
                    {
                        break;
                    }
                    DirtyAround(map, bands, above, b, (ulong)ABDefOf.AB_StackedBelow);
                    StackedMirrors++;
                    // Floors further up see this cell only through open air here.
                    if (!AnyOpenAround(map, bands, above))
                    {
                        break;
                    }
                }
            }
            finally
            {
                sending = false;
            }
        }

        /// <summary>Every section within <see cref="RimReach"/> of <paramref name="c"/> on its
        /// floor. A custom flag dirties only the cell's own section, so each section the reach
        /// touches is named: the rect's corners cover them all.</summary>
        private static void DirtyAround(Map map, ABBandMap bands, IntVec3 c, int band, ulong flag)
        {
            CellRect r = CellRect.CenteredOn(c, RimReach).ClipInsideMap(map).ClipInsideRect(bands.RectOfBand(band));
            map.mapDrawer.MapMeshDirty(new IntVec3(r.minX, 0, r.minZ), flag);
            map.mapDrawer.MapMeshDirty(new IntVec3(r.minX, 0, r.maxZ), flag);
            map.mapDrawer.MapMeshDirty(new IntVec3(r.maxX, 0, r.minZ), flag);
            map.mapDrawer.MapMeshDirty(new IntVec3(r.maxX, 0, r.maxZ), flag);
        }

        private static bool AnyEdgeWallAround(Map map, ABBandMap bands, IntVec3 c, int radius, int band)
        {
            CellRect r = CellRect.CenteredOn(c, radius).ClipInsideMap(map).ClipInsideRect(bands.RectOfBand(band));
            foreach (IntVec3 n in r)
            {
                if (ABRoofEdge.IsEdgeWall(map.edificeGrid[n]))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Whether any cell of the 3x3 around <paramref name="c"/> shows the floor
        /// below. The root fill samples neighbours, so an opaque cell next to an open one still
        /// passes the change up.</summary>
        private static bool AnyOpenAround(Map map, ABBandMap bands, IntVec3 c)
        {
            TerrainGrid terrain = map.terrainGrid;
            for (int i = 0; i < 9; i++)
            {
                IntVec3 n = i == 8 ? c : c + GenAdj.AdjacentCells[i];
                if (!n.InBounds(map) || bands.InGutter(n))
                {
                    continue;
                }
                if (ABBands.ShowsBelow(terrain.TerrainAt(n)))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
