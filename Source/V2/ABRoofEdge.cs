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
        /// <summary>The rooftop cut back to show the strip of the wall that faces the drop, deeper on the south face.</summary>
        Half,
        /// <summary>The rooftop cut away over the whole wall.</summary>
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
    /// not edges, by the operator's choice: the edge is the building's outline only. A door has
    /// no linked art, so a door in the outer wall leaves a gap of rooftop in the edge.
    ///
    /// Drops here are see-through cells only, not gutter rows: the end of a floor is not an
    /// edge a building could stand at. A laid floor on the rooftop is left alone: it shows as
    /// a balcony square, as the mountain cap leaves laid floors.
    ///
    /// The walls belong to the floor below and are only ever drawn there. SectionLayer_ABRoofEdge
    /// cuts the rooftop back over them; the stacked solid pass and lower-floor reach read
    /// <see cref="TryEdge"/> so the floor below shows through the cut.
    /// </summary>
    internal static class ABRoofEdge
    {
        /// <summary>Half mode strip depths, in cells. The south face of a RimWorld wall is the
        /// part the oblique view shows most, the north edge the least.</summary>
        internal const float SouthDepth = 0.45f, NorthDepth = 0.15f, SideDepth = 0.325f;

        internal static ABRoofEdgeMode Mode => ABMod.Settings?.roofEdgeMode ?? ABRoofEdgeMode.Half;

        /// <summary>A built roof holder drawn with linked art. Rock is the cap's business, collapsed
        /// and raised rocks included; smoothed stone is mineable but built, and counts.</summary>
        internal static bool IsEdgeWall(Building b)
        {
            return IsBuiltRoofHolder(b) && b.Graphic is Graphic_Linked;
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
            return n.InBounds(map) && !bands.InGutter(n) && ABStacked.ShowsLowerFloor(map.terrainGrid.TerrainAt(n));
        }

        /// <summary>The see-through sides of <paramref name="c"/>: N 1, E 2, S 4, W 8, vanilla's
        /// LinkDirections order.</summary>
        internal static int DropMask(Map map, ABBandMap bands, IntVec3 c)
        {
            return (DropAt(map, bands, c + IntVec3.North) ? 1 : 0) | (DropAt(map, bands, c + IntVec3.East) ? 2 : 0)
                | (DropAt(map, bands, c + IntVec3.South) ? 4 : 0) | (DropAt(map, bands, c + IntVec3.West) ? 8 : 0);
        }

        /// <summary>True when the rooftop at <paramref name="c"/> is cut back in the current mode.
        /// <paramref name="drops"/> are the see-through sides.</summary>
        internal static bool TryEdge(Map map, ABBandMap bands, IntVec3 c, out int drops)
        {
            drops = 0;
            return Mode != ABRoofEdgeMode.Off && IsEdgeCell(map, bands, c, out drops);
        }

        private static bool IsEdgeCell(Map map, ABBandMap bands, IntVec3 c, out int drops)
        {
            drops = 0;
            if (!c.InBounds(map) || bands.InGutter(c))
            {
                return false;
            }
            // Cheapest test first: almost every cell a caller asks about is not a bare rooftop.
            if (map.terrainGrid.TerrainAt(c) != ABDefOf.AB_RoofSurface)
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
            return IsEdgeWall(map.edificeGrid[below]);
        }

        /// <summary>The rooftop a half edge leaves of a cell, notches aside, in local coordinates
        /// (0..1).</summary>
        internal static Rect InnerRect(int drops)
        {
            return Rect.MinMaxRect((drops & 8) != 0 ? SideDepth : 0f, (drops & 4) != 0 ? SouthDepth : 0f,
                (drops & 2) != 0 ? 1f - SideDepth : 1f, (drops & 1) != 0 ? 1f - NorthDepth : 1f);
        }

        /// <summary>The strip a half edge cuts on one dropped side (bit as in
        /// <see cref="DropMask"/>), local 0..1.</summary>
        internal static Rect StripRect(int side)
        {
            switch (side)
            {
                case 1: return Rect.MinMaxRect(0f, 1f - NorthDepth, 1f, 1f);
                case 2: return Rect.MinMaxRect(1f - SideDepth, 0f, 1f, 1f);
                case 4: return Rect.MinMaxRect(0f, 0f, 1f, SouthDepth);
                default: return Rect.MinMaxRect(0f, 0f, SideDepth, 1f);
            }
        }

        /// <summary>What a half edge also cuts at an inner corner, where two edge neighbours turn
        /// around a see-through diagonal: without it their strips leave a notch of rooftop.</summary>
        internal static Rect NotchRect(int dx, int dz)
        {
            return Rect.MinMaxRect(dx > 0 ? 1f - SideDepth : 0f, dz > 0 ? 1f - NorthDepth : 0f,
                dx > 0 ? 1f : SideDepth, dz > 0 ? 1f : SouthDepth);
        }

        /// <summary>The rooftop left of a cell, as up to three rects stacked south to north. A
        /// part that is not there has no height.</summary>
        internal struct RoofParts
        {
            internal Rect south, middle, north;

            internal bool Any => middle.height > 0f;
        }

        /// <summary>The rooftop left of an edge cell in the current mode: what the stacked solid
        /// pass keeps opaque.</summary>
        internal static RoofParts RoofLeft(Map map, ABBandMap bands, IntVec3 c, int drops)
        {
            RoofParts parts = default;
            if (Mode == ABRoofEdgeMode.Full)
            {
                return parts;
            }
            Rect inner = InnerRect(drops);
            float z0 = inner.yMin, z1 = inner.yMax;
            bool sw = HasNotch(map, bands, c, drops, -1, -1), se = HasNotch(map, bands, c, drops, 1, -1);
            bool nw = HasNotch(map, bands, c, drops, -1, 1), ne = HasNotch(map, bands, c, drops, 1, 1);
            if (sw || se)
            {
                z0 = SouthDepth;
                parts.south = Rect.MinMaxRect(sw ? SideDepth : inner.xMin, inner.yMin, se ? 1f - SideDepth : inner.xMax, z0);
            }
            if (nw || ne)
            {
                z1 = 1f - NorthDepth;
                parts.north = Rect.MinMaxRect(nw ? SideDepth : inner.xMin, z1, ne ? 1f - SideDepth : inner.xMax, inner.yMax);
            }
            parts.middle = Rect.MinMaxRect(inner.xMin, z0, inner.xMax, z1);
            return parts;
        }

        internal static bool HasNotch(Map map, ABBandMap bands, IntVec3 c, int drops, int dx, int dz)
        {
            int side = dx > 0 ? 2 : 8;
            int end = dz > 0 ? 1 : 4;
            if ((drops & (side | end)) != 0 || !DropAt(map, bands, c + new IntVec3(dx, 0, dz)))
            {
                return false;
            }
            return IsEdgeCell(map, bands, c + new IntVec3(dx, 0, 0), out _)
                && IsEdgeCell(map, bands, c + new IntVec3(0, 0, dz), out _);
        }

        /// <summary>How dark a rooftop is against the walls it stands on, so the edge reads.</summary>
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
