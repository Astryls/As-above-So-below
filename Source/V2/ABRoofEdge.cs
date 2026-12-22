using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>How the outer walls of a roofed building show on the rooftop above it.</summary>
    public enum ABRoofEdgeMode
    {
        /// <summary>A plain rooftop square, as before.</summary>
        Off,
        /// <summary>Only the strip of the wall that faces the drop, deeper on the south face.</summary>
        Half,
        /// <summary>The whole wall tile, like an unroofed wall top.</summary>
        Full,
    }

    /// <summary>
    /// The outer walls of a roofed building seen from the floor above. Vanilla's auto roof
    /// (AutoBuildRoofAreaSetter) roofs the wall cells as well as the room, so every one of them
    /// becomes rooftop above and a roofed building reads as a flat slab with no outline.
    ///
    /// A roof edge cell is a bare built rooftop (AB_RoofSurface) with nothing covering it, not
    /// fogged, standing on a roof holder drawn with linked art (any wall, smoothed stone, a
    /// modded wall), with a see-through cell beside it on at least one side, or only on a
    /// diagonal: the wall at a building's inside corner, where the outline turns. Interior walls are
    /// not edges, by the operator's choice: the rim is the building's outline only. A door has
    /// no linked art, so a door in the outer wall leaves a gap of rooftop in the rim. On an
    /// orbital map a roof look (<see cref="RoofLook"/>) stands in for the rooftop.
    ///
    /// Drops here are see-through cells only, not gutter rows: the end of a floor is not an
    /// edge a building could stand at. A laid floor on the rooftop is left alone: it shows as
    /// a balcony square, as the mountain cap leaves laid floors.
    ///
    /// SectionLayer_ABRoofEdge draws the rim; the stacked solid pass and lower-floor reach read
    /// <see cref="TryEdge"/> so the floor below shows through the cleared parts.
    /// </summary>
    internal static class ABRoofEdge
    {
        /// <summary>Half mode strip depths, in cells. The south face of a RimWorld wall is the
        /// part the oblique view shows most, the north edge the least.</summary>
        internal const float SouthDepth = 0.45f, NorthDepth = 0.15f, SideDepth = 0.325f;

        /// <summary>How much taller a two-storey wall's face is than a vanilla wall's, in cells.
        /// The face grows upward inside the wall's own cell, the way the game draws height, so
        /// nothing is drawn over the floor below's ground south of the wall (decision D32, which
        /// replaced the face hanging into the cell south: that clipped pawns and furniture).</summary>
        internal const float Rise = 0.40f;

        /// <summary>The top of a vanilla wall tile's face, its light bevel row included.</summary>
        internal const float FaceTop = SouthDepth;

        /// <summary>The top of a two-storey wall's face in its cell: the half rim's south strip
        /// on such a wall is this deep.</summary>
        internal const float TallTop = FaceTop + Rise;

        /// <summary>
        /// The tall face's mapping on a two-storey wall (decisions D22, D26), as three bands of
        /// the cell's local z, each sampled linearly: the foot outline 0..FootRow kept 1:1 so it
        /// is as thick as every other wall line; the face FootRow..TallTop showing the tile's
        /// face v FootRow..FaceTop stretched; and the tile's own top strip TallTop..1 as it is.
        /// The part of the tile between FaceTop and TallTop (the wall top's fill) is the part a
        /// taller face hides. Band <paramref name="band"/> spans z0..z1 and samples v0..v1.
        /// </summary>
        internal static void TallBand(int band, out float z0, out float z1, out float v0, out float v1)
        {
            switch (band)
            {
                case 0: z0 = 0f; z1 = FootRow; v0 = 0f; v1 = FootRow; return;
                case 1: z0 = FootRow; z1 = TallTop; v0 = FootRow; v1 = FaceTop; return;
                default: z0 = TallTop; z1 = 1f; v0 = TallTop; v1 = 1f; return;
            }
        }

        /// <summary>The dark outline row at the foot of a vanilla wall tile, in cells.</summary>
        internal const float FootRow = 0.05f;

        internal static ABRoofEdgeMode Mode => ABMod.Settings?.roofEdgeMode ?? ABRoofEdgeMode.Half;

        /// <summary>A roof holder whose art the rim can reuse: linked, so its atlas has a tile for
        /// every set of links. Rock is the cap's business, collapsed and raised rocks included;
        /// smoothed stone is mineable but built, and counts.</summary>
        internal static bool IsEdgeWall(Building b)
        {
            return IsBuiltRoofHolder(b) && SectionLayer_ABMountainCap.LinkedAtlasFor(b) != null;
        }

        private static bool IsBuiltRoofHolder(Building b)
        {
            return b != null && b.def.holdsRoof && (!b.def.mineable || b.def.IsSmoothed);
        }

        private static bool AnyDiagonalDrop(Map map, ABBandMap bands, IntVec3 c)
        {
            for (int i = 0; i < 4; i++)
            {
                if (DropAt(map, bands, c + GenAdj.DiagonalDirections[i]))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>A see-through cell of the floor: where a rim faces. Space counts, as it does
        /// for the composite (ABStacked.ShowsLowerFloor): an orbital deck beside Space shows the
        /// deck below there, so its rooftop edge shows the wall too.</summary>
        internal static bool DropAt(Map map, ABBandMap bands, IntVec3 n)
        {
            return n.InBounds(map) && !bands.InGutter(n) && ABStacked.ShowsLowerFloor(map, bands, n);
        }

        /// <summary>
        /// Space over a roof of the floor below, drawn as a rooftop that cannot be walked on
        /// (decision D36). On an orbital map ABSkySync never writes a rooftop: the floors above
        /// generate as Space, which it does not overwrite, and a substructure roof does not
        /// project one in vacuum. Without this the floor above looked straight into every roofed
        /// room. Space appears only on vacuum maps, so the terrain test alone keeps this off the
        /// ground.
        /// </summary>
        internal static bool RoofLook(Map map, ABBandMap bands, IntVec3 c)
        {
            if (map.terrainGrid.TerrainAt(c) != TerrainDefOf.Space || bands.InGutter(c))
            {
                return false;
            }
            int band = bands.BandOf(c);
            if (band <= 0)
            {
                return false;
            }
            IntVec3 below = bands.Translate(c, band - 1);
            return below.InBounds(map) && ABSkySync.IsRooftopRoof(map.roofGrid.RoofAt(below));
        }

        /// <summary>The see-through sides of <paramref name="c"/>: N 1, E 2, S 4, W 8, vanilla's
        /// LinkDirections order.</summary>
        internal static int DropMask(Map map, ABBandMap bands, IntVec3 c)
        {
            return (DropAt(map, bands, c + IntVec3.North) ? 1 : 0) | (DropAt(map, bands, c + IntVec3.East) ? 2 : 0)
                | (DropAt(map, bands, c + IntVec3.South) ? 4 : 0) | (DropAt(map, bands, c + IntVec3.West) ? 8 : 0);
        }

        /// <summary>True when the rim draws on <paramref name="c"/> in the current mode.
        /// <paramref name="wall"/> is the wall on the floor below, <paramref name="drops"/> the
        /// sides the rim faces.</summary>
        internal static bool TryEdge(Map map, ABBandMap bands, IntVec3 c, out Building wall, out int drops)
        {
            wall = null;
            drops = 0;
            return Mode != ABRoofEdgeMode.Off && SectionLayer_ABMountainCap.CapOn && IsEdgeCell(map, bands, c, out wall, out drops);
        }

        /// <summary><see cref="TryEdge"/> whatever the mode: also what decides whether a
        /// neighbouring rim links to this cell.</summary>
        internal static bool IsEdgeCell(Map map, ABBandMap bands, IntVec3 c, out Building wall, out int drops)
        {
            wall = null;
            drops = 0;
            if (!c.InBounds(map) || bands.InGutter(c))
            {
                return false;
            }
            // Cheapest test first: almost every cell a caller asks about is not a bare rooftop.
            if (map.terrainGrid.TerrainAt(c) != ABDefOf.AB_RoofSurface && !RoofLook(map, bands, c))
            {
                return false;
            }
            int band = bands.BandOf(c);
            if (band <= 0)
            {
                return false;
            }
            Building upper = map.edificeGrid[c];
            if ((upper != null && upper.def.coversFloor) || map.fogGrid.IsFogged(c))
            {
                return false;
            }
            drops = DropMask(map, bands, c);
            if (drops == 0 && !AnyDiagonalDrop(map, bands, c))
            {
                return false;
            }
            IntVec3 below = bands.Translate(c, band - 1);
            if (!below.InBounds(map))
            {
                return false;
            }
            wall = map.edificeGrid[below];
            return IsEdgeWall(wall);
        }

        /// <summary>
        /// The wall tile's links: towards a neighbour the wall below links to (vanilla's own
        /// Graphic_Linked.ShouldLinkWith, so stuff, link flags and Odyssey substructure all
        /// count) and whose cell above still shows that wall: another rim cell, a see-through
        /// cell (an unroofed wall top), or a wall built on the floor above that the rim runs into. An interior wall stays under the rooftop,
        /// so the rim ends there with the wall's own inner edge.
        /// </summary>
        internal static int LinkMask(Map map, ABBandMap bands, IntVec3 c, Building wall)
        {
            Graphic_Linked linked = (Graphic_Linked)wall.Graphic;
            IntVec3 below = wall.Position;
            int mask = 0;
            for (int i = 0; i < 4; i++)
            {
                IntVec3 d = GenAdj.CardinalDirections[i];
                if (linked.ShouldLinkWith(below + d, wall) && ShowsWallAbove(map, bands, c + d, wall))
                {
                    mask |= 1 << i;
                }
            }
            return mask;
        }

        /// <summary>A wall of the floor below whose face shows: the cell south of
        /// <paramref name="c"/> is see-through and the wall does not run on south under it.</summary>
        internal static bool RisesSouth(Map map, ABBandMap bands, IntVec3 c, Building lower)
        {
            return DropAt(map, bands, c + IntVec3.South)
                && !((Graphic_Linked)lower.Graphic).ShouldLinkWith(lower.Position + IntVec3.South, lower);
        }

        /// <summary>
        /// True when the wall at <paramref name="n"/> shows as two storeys, its face rising
        /// inside its own cell (TallBand), outside a rim (EmitRim asks RisesSouth itself):
        /// <paramref name="n"/> is a wall on this floor standing on a wall of the floor below, or
        /// a see-through cell over a wall of the floor below (an open wall, decision D31, so a
        /// run that leaves the roof keeps one face), and that wall's face shows (RisesSouth). <paramref name="lower"/> is the wall
        /// below; <paramref name="upper"/> the wall on this floor, if any.
        /// </summary>
        internal static bool TryTallFace(Map map, ABBandMap bands, IntVec3 n, out Building lower, out Building upper)
        {
            lower = null;
            upper = null;
            if (!n.InBounds(map) || bands.InGutter(n) || !DropAt(map, bands, n + IntVec3.South))
            {
                return false;
            }
            if (Mode == ABRoofEdgeMode.Off || !SectionLayer_ABMountainCap.CapOn)
            {
                return false;
            }
            int band = bands.BandOf(n);
            if (band <= 0)
            {
                return false;
            }
            IntVec3 below = bands.Translate(n, band - 1);
            Building low = below.InBounds(map) ? map.edificeGrid[below] : null;
            if (!IsEdgeWall(low) || !RisesSouth(map, bands, n, low))
            {
                return false;
            }
            Building up = map.edificeGrid[n];
            if (IsEdgeWall(up))
            {
                lower = low;
                upper = up;
                return true;
            }
            if (DropAt(map, bands, n) && !map.fogGrid.IsFogged(below))
            {
                lower = low;
                return true;
            }
            return false;
        }

        /// <summary>A wall built on this floor at <paramref name="n"/> that joins the rim of
        /// <paramref name="lower"/>: the rim links to it, and it links to the rim
        /// (Patch_Graphic_Linked_ABRoofEdgeLink), so the wall below runs on into it.</summary>
        internal static bool UpperWallJoins(Map map, IntVec3 n, Building lower)
        {
            Building up = map.edificeGrid[n];
            return IsEdgeWall(up) && (up.def.graphicData.linkFlags & lower.def.graphicData.linkFlags) != 0;
        }

        /// <summary>Whether vanilla's corner filler goes at the diagonal (dx, dz) of a rim cell:
        /// both sides beside it linked, and the diagonal linked and still showing the wall.</summary>
        internal static bool FillsCorner(Map map, ABBandMap bands, IntVec3 c, Building wall, int mask, int dx, int dz)
        {
            int side = dx > 0 ? 2 : 8;
            int end = dz > 0 ? 1 : 4;
            if ((mask & side) == 0 || (mask & end) == 0 || !(wall.Graphic is Graphic_LinkedCornerFiller linked))
            {
                return false;
            }
            IntVec3 d = new IntVec3(dx, 0, dz);
            return linked.ShouldLinkWith(wall.Position + d, wall) && ShowsWallAbove(map, bands, c + d, wall);
        }

        private static bool ShowsWallAbove(Map map, ABBandMap bands, IntVec3 n, Building lower)
        {
            if (!n.InBounds(map))
            {
                return true;
            }
            return DropAt(map, bands, n) || IsEdgeCell(map, bands, n, out _, out _) || UpperWallJoins(map, n, lower);
        }

        /// <summary>The cell rectangle a half rim leaves as rooftop: the cell less the strip on
        /// each dropped side, the south strip as deep as the wall's face (TallTop where it
        /// rises). Local coordinates, 0..1.</summary>
        internal static Rect InnerRect(int drops, bool tall)
        {
            float x0 = (drops & 8) != 0 ? SideDepth : 0f;
            float x1 = (drops & 2) != 0 ? 1f - SideDepth : 1f;
            float z0 = (drops & 4) != 0 ? (tall ? TallTop : SouthDepth) : 0f;
            float z1 = (drops & 1) != 0 ? 1f - NorthDepth : 1f;
            return Rect.MinMaxRect(x0, z0, x1, z1);
        }

        /// <summary>The strip of a half rim on one dropped side (bit as in <see cref="DropMask"/>),
        /// local 0..1.</summary>
        internal static Rect StripRect(int side, bool tall)
        {
            switch (side)
            {
                case 1: return Rect.MinMaxRect(0f, 1f - NorthDepth, 1f, 1f);
                case 2: return Rect.MinMaxRect(1f - SideDepth, 0f, 1f, 1f);
                case 4: return Rect.MinMaxRect(0f, 0f, 1f, tall ? TallTop : SouthDepth);
                default: return Rect.MinMaxRect(0f, 0f, SideDepth, 1f);
            }
        }

        /// <summary>The square a half rim adds at an inner corner, where two rim neighbours turn
        /// around a see-through diagonal: without it their strips leave a notch of rooftop.
        /// <paramref name="tall"/>: the neighbour whose south strip the notch meets rises.</summary>
        internal static Rect NotchRect(int dx, int dz, bool tall)
        {
            float x0 = dx > 0 ? 1f - SideDepth : 0f;
            float x1 = dx > 0 ? 1f : SideDepth;
            float z0 = dz > 0 ? 1f - NorthDepth : 0f;
            float z1 = dz > 0 ? 1f : (tall ? TallTop : SouthDepth);
            return Rect.MinMaxRect(x0, z0, x1, z1);
        }

        internal static bool HasNotch(Map map, ABBandMap bands, IntVec3 c, int drops, int dx, int dz)
        {
            int side = dx > 0 ? 2 : 8;
            int end = dz > 0 ? 1 : 4;
            if ((drops & (side | end)) != 0 || !DropAt(map, bands, c + new IntVec3(dx, 0, dz)))
            {
                return false;
            }
            return IsEdgeCell(map, bands, c + new IntVec3(dx, 0, 0), out _, out _)
                && IsEdgeCell(map, bands, c + new IntVec3(0, 0, dz), out _, out _);
        }

        /// <summary>How dark a rooftop is against the walls it stands on, so the rim reads.</summary>
        private const float RoofShade = 0.62f;

        /// <summary>
        /// The rooftop colour over <paramref name="below"/>: the stuff (or paint) colour of the
        /// walls below, darkened. A wall cell takes its own wall's colour; a room cell the most
        /// common colour among its room's roof-holding border walls. Null when there are none
        /// (a roof on columns over open ground, an outdoor room), which leaves the plain rooftop.
        /// </summary>
        internal static Color? RoofColour(Map map, IntVec3 below, Dictionary<Room, Color?> rooms)
        {
            Building b = map.edificeGrid[below];
            if (IsBuiltRoofHolder(b))
            {
                return Shade(b.DrawColor);
            }
            Room room = below.GetRoom(map);
            if (room == null)
            {
                return null;
            }
            if (rooms.TryGetValue(room, out Color? known))
            {
                return known;
            }
            Color? colour = null;
            if (!room.TouchesMapEdge && !room.PsychologicallyOutdoors)
            {
                colour = MostCommonWallColour(map, room);
            }
            rooms[room] = colour;
            return colour;
        }

        private static readonly Dictionary<Color32, int> votes = new Dictionary<Color32, int>();

        /// <summary>Room.BorderCells names a wall once per room cell beside it, so a long wall would
        /// outvote the rest, and a big room costs its area each time.</summary>
        private static readonly HashSet<IntVec3> counted = new HashSet<IntVec3>();

        private static Color? MostCommonWallColour(Map map, Room room)
        {
            votes.Clear();
            counted.Clear();
            foreach (IntVec3 c in room.BorderCells)
            {
                if (!c.InBounds(map) || !counted.Add(c))
                {
                    continue;
                }
                Building w = map.edificeGrid[c];
                if (!IsBuiltRoofHolder(w))
                {
                    continue;
                }
                Color32 key = w.DrawColor;
                votes.TryGetValue(key, out int n);
                votes[key] = n + 1;
            }
            Color32 best = default;
            int bestCount = 0;
            foreach (KeyValuePair<Color32, int> kv in votes)
            {
                if (kv.Value > bestCount)
                {
                    best = kv.Key;
                    bestCount = kv.Value;
                }
            }
            votes.Clear();
            counted.Clear();
            return bestCount > 0 ? Shade(best) : (Color?)null;
        }

        private static Color Shade(Color c)
        {
            return new Color(c.r * RoofShade, c.g * RoofShade, c.b * RoofShade, 1f);
        }
    }
}
