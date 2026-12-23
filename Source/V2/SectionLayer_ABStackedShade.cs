using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Solid terrain darkens adjacent open air and space so the lower floor reads as
    /// lying under the edge. Wall tops and gutter rows are excluded.
    /// </summary>
    public class SectionLayer_ABStackedShade : SectionLayer
    {
        /// <summary>How far the shadow reaches into the open area, in cells.</summary>
        internal const float Reach = 2.5f;

        /// <summary>Darkening at the foot of the solid (0 = none, 1 = black).</summary>
        internal const float ShadowStrength = 0.3f;

        /// <summary>Cells around the section read for casters.</summary>
        internal const int Apron = 3;

        private const int Side = Section.Size + 2 * Apron;

        [ThreadStatic]
        private static int[] casterBands;

        [ThreadStatic]
        private static Color32[] fan;

        private static readonly Vector2[] FanPoints =
        {
            new Vector2(0f, 0f), new Vector2(0f, 0.5f), new Vector2(0f, 1f), new Vector2(0.5f, 1f),
            new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0.5f, 0.5f),
        };

        public SectionLayer_ABStackedShade(Section section) : base(section)
        {
            relevantChangeTypes = (ulong)MapMeshFlagDefOf.Terrain | (ulong)ABDefOf.AB_StackedShade
                | (ulong)ABDefOf.AB_StackedRoofEdge;
        }

        public override bool Visible => ABStacked.On && !ABStackedWaylith.RestartRequired &&
            ABStacked.DropShadow && DebugViewSettings.drawShadows;

        /// <summary>Over the floor below's image and this floor's terrain, under its things.</summary>
        internal static float Altitude => AltitudeLayer.Floor.AltitudeFor();

        /// <summary>The depth the shadow is tested at: under everything, the shapes of what
        /// overhangs included (SectionLayer_ABOverhang), so it skips them. In an open cell only
        /// the art of <see cref="ArtInOpening"/> writes depth between here and
        /// <see cref="Altitude"/>.</summary>
        internal const float Depth = -0.2f;

        /// <summary>Whether this floor draws art that writes depth under the shadow in an open
        /// cell: vanilla's rock edge on a space map, which hangs up to two cells down. The shadow
        /// stays at its own height there and darkens it, and any overhang behind it. Roof edges
        /// draw nothing there since #355: their cut shows the real wall below, in the floor
        /// below's image, and the cut writes no depth (AB_ClearCorner).</summary>
        private static bool ArtInOpening(Map map, ABBandMap bands, IntVec3 cell, bool space)
        {
            return space && (HasSpaceEdge(map, cell + IntVec3.North) || HasSpaceEdge(map, cell + IntVec3.North * 2));
        }

        private static bool HasSpaceEdge(Map map, IntVec3 c)
        {
            return c.InBounds(map) && map.terrainGrid.BaseTerrainAt(c)?.spaceEdgeGraphicData != null;
        }

        internal static float ShadowAt(float distance)
        {
            if (distance >= Reach)
            {
                return 1f;
            }
            float t = 1f - distance / Reach;
            return 1f - ShadowStrength * t * t;
        }

        public override void Regenerate()
        {
            ClearSubMeshes(MeshParts.All);
            if (!ABStacked.On || !ABStackedWaylith.Check())
            {
                return;
            }
            try
            {
                Map map = section.map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                CellRect rect = section.CellRect;
                TerrainGrid grid = map.terrainGrid;
                int[] cast = casterBands ?? (casterBands = new int[Side * Side]);
                CellRect apron = rect.ExpandedBy(Apron);
                bool hasCaster = false;
                foreach (IntVec3 cell in apron)
                {
                    int band = cell.InBounds(map) ? bands.BandOf(cell) : 0;
                    bool casts = band > 0 && !bands.InGutter(cell) && !ABStacked.ShowsLowerFloor(grid.TerrainAt(cell));
                    cast[(cell.x - apron.minX) * Side + (cell.z - apron.minZ)] = casts ? band : 0;
                    hasCaster |= casts;
                }
                if (!hasCaster)
                {
                    return;
                }

                Color32[] colors = fan ?? (fan = new Color32[9]);
                LayerSubMesh sub = null;
                float y = Altitude;
                bool space = !map.Tile.Valid || map.Tile.LayerDef.isSpace;
                foreach (IntVec3 cell in rect)
                {
                    int band = bands.BandOf(cell);
                    if (band <= 0 || bands.InGutter(cell))
                    {
                        continue;
                    }
                    TerrainDef terrain = grid.TerrainAt(cell);
                    if (terrain != ABDefOf.AB_OpenAir && terrain != TerrainDefOf.Space)
                    {
                        continue;
                    }

                    bool nearbyCaster = false;
                    for (int x = cell.x - Apron; x <= cell.x + Apron && !nearbyCaster; x++)
                    {
                        for (int z = cell.z - Apron; z <= cell.z + Apron; z++)
                        {
                            if (cast[(x - apron.minX) * Side + (z - apron.minZ)] == band)
                            {
                                nearbyCaster = true;
                                break;
                            }
                        }
                    }
                    if (!nearbyCaster)
                    {
                        continue;
                    }

                    bool dark = false;
                    for (int v = 0; v < 9; v++)
                    {
                        float px = cell.x + FanPoints[v].x, pz = cell.z + FanPoints[v].y;
                        float best = Reach;
                        for (int x = cell.x - Apron; x <= cell.x + Apron; x++)
                        {
                            for (int z = cell.z - Apron; z <= cell.z + Apron; z++)
                            {
                                if (cast[(x - apron.minX) * Side + (z - apron.minZ)] != band)
                                {
                                    continue;
                                }
                                float ddx = Mathf.Max(0f, Mathf.Max(x - px, px - (x + 1)));
                                float ddz = Mathf.Max(0f, Mathf.Max(z - pz, pz - (z + 1)));
                                float d = Mathf.Sqrt(ddx * ddx + ddz * ddz);
                                if (d < best)
                                {
                                    best = d;
                                }
                            }
                        }
                        byte b = (byte)Mathf.RoundToInt(255f * ShadowAt(best));
                        dark |= b < 255;
                        colors[v] = new Color32(0, 0, 0, (byte)(255 - b));
                    }
                    if (dark)
                    {
                        sub = sub ?? GetSubMesh(ABStacked.ShadeMat);
                        ABNineFan.AddFan(sub, cell.x, cell.z, y, colors);
                        // AB_HeightOffset moves the vertices by this.
                        var offset = new Vector3(ArtInOpening(map, bands, cell, space) ? 0f : Depth - y, 0f, 0f);
                        for (int v = 0; v < 9; v++)
                        {
                            sub.uvs.Add(offset);
                        }
                    }
                }
                if (sub != null && sub.verts.Count > 0)
                {
                    FinalizeMesh(MeshParts.All);
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "stacked drop shadow layer");
            }
        }

        /// <summary>Dirties this layer in the sections other than <paramref name="c"/>'s own
        /// that lie within <see cref="Apron"/> cells of it.</summary>
        internal static void DirtyAround(Map map, IntVec3 c)
        {
            MapDrawer drawer = map?.mapDrawer;
            if (drawer == null || !ABBands.Banded(map))
            {
                return;
            }
            int sx = c.x / Section.Size, sz = c.z / Section.Size;
            ulong flag = (ulong)ABDefOf.AB_StackedShade;
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0)
                    {
                        continue;
                    }
                    IntVec3 n = new IntVec3(c.x + dx * Apron, 0, c.z + dz * Apron);
                    if (!n.InBounds(map) || (n.x / Section.Size == sx && n.z / Section.Size == sz))
                    {
                        continue;
                    }
                    drawer.MapMeshDirty(n, flag, regenAdjacentCells: false, regenAdjacentSections: false);
                }
            }
        }
    }
}
