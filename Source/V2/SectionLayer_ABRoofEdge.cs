using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// What a rooftop shows of the building under it, and the edges of upper floors:
    ///  - Roof edges (ABRoofEdge): the rooftop is cut back over the outer walls of the floor
    ///    below, the whole cell (Full) or the strips facing the drops (Half), so the real walls
    ///    show in that floor's own image, with its own light, shadows, dim, haze and draw order.
    ///    Nothing of the floor below is drawn here.
    ///  - Rooftop colour: a bare rooftop takes the colour of the walls it stands on
    ///    (ABRoofEdge.RoofColour), drawn as the rooftop's own terrain material in that colour.
    ///    A rooftop the player painted keeps the paint.
    ///  - Edge outline: a thin dark line along every side of a solid cell that faces a
    ///    see-through cell, where no rock lip or roof edge already shows one:
    ///    balconies, rooftops past their walls, and the like.
    /// Everything here is cached with the section and rebuilt only on a change: the rim signal
    /// (Patch_MapDrawer_ABStackedRimSignal) sends AB_StackedRoofEdge up from the floor below.
    /// Kill switch: Rendering.
    /// </summary>
    [StaticConstructorOnStartup]
    public class SectionLayer_ABRoofEdge : SectionLayer
    {
        /// <summary>Outline width, in cells.</summary>
        private const float LineWidth = 0.06f;

        private static readonly Color LineColour = new Color(0f, 0f, 0f, 0.5f);

        private static readonly Dictionary<Room, Color?> roomColours = new Dictionary<Room, Color?>();

        private static readonly Dictionary<Color32, Material> roofMats = new Dictionary<Color32, Material>();

        private static Material lineMat;

        /// <summary>The rooftop's own black outline where it is cut back, as wide and as dark as the
        /// outline vanilla's wall atlases draw on their unlinked sides.</summary>
        private const float WallLineWidth = 0.05f;

        private static Material wallLineMat;

        private static Material cutMat;

        /// <summary>Cuts the rooftop: AB_ClearCorner in clear, so it leaves no coverage at
        /// all. The cap's ClearMat leaves the drop shadow's, which would darken the wall below, and
        /// a Progress Renderer export sets that one's by name, so this has its own name. Drawn after vanilla's snow and sand, so theirs is cut back too.</summary>
        private static Material CutMat => cutMat ?? (cutMat =
            new Material(DefDatabase<ShaderDef>.GetNamed(ABStacked.ClearCornerShaderName).Shader)
            {
                name = ABStackedWaylith.RoofCutMaterialName,
                renderQueue = Mathf.Max(MatBases.Snow.renderQueue, MatBases.Sand.renderQueue) + 1,
                color = Color.clear,
            });

        private static Material WallLineMat
        {
            get
            {
                if (wallLineMat == null)
                {
                    wallLineMat = new Material(MaterialPool.MatFrom(BaseContent.WhiteTex, ShaderDatabase.Transparent, new Color(0f, 0f, 0f, 0.92f)))
                    {
                        name = "ABRoofEdgeWallLine",
                        renderQueue = MatBases.Snow.renderQueue - 1,
                    };
                }
                return wallLineMat;
            }
        }

        public SectionLayer_ABRoofEdge(Section section) : base(section)
        {
            relevantChangeTypes = (ulong)MapMeshFlagDefOf.Terrain | (ulong)MapMeshFlagDefOf.Buildings
                | (ulong)MapMeshFlagDefOf.FogOfWar | (ulong)ABDefOf.AB_StackedRim | (ulong)ABDefOf.AB_StackedRoofEdge;
        }

        public override bool Visible => ABGuard.On(ABGuard.Rendering);

        /// <summary>Over the floor's terrain, laid floors included (they draw under it by queue),
        /// and under vanilla's snow and sand.</summary>
        private static Material LineMat
        {
            get
            {
                if (lineMat == null)
                {
                    lineMat = new Material(MaterialPool.MatFrom(BaseContent.WhiteTex, ShaderDatabase.Transparent, LineColour))
                    {
                        name = "ABRoofEdgeLine",
                        renderQueue = MatBases.Snow.renderQueue - 1,
                    };
                }
                return lineMat;
            }
        }

        /// <summary>The rooftop's own terrain material in <paramref name="colour"/>, the way vanilla
        /// colours painted terrain (TerrainGrid.GetMaterial), at the cap's low queue so it draws
        /// over the rooftop.</summary>
        private static Material RoofMat(Color colour)
        {
            Color32 key = colour;
            if (roofMats.TryGetValue(key, out Material mat))
            {
                return mat;
            }
            Graphic g = ABDefOf.AB_RoofSurface.graphic;
            Material coloured = g?.GetColoredVersion(g.Shader, colour, Color.white)?.MatSingle;
            if (coloured != null)
            {
                mat = new Material(coloured) { renderQueue = SectionLayer_ABMountainCap.LowQueue };
            }
            roofMats[key] = mat;
            return mat;
        }

        public override void Regenerate()
        {
            ClearSubMeshes(MeshParts.All);
            Map map = section.map;
            if (!ABGuard.On(ABGuard.Rendering))
            {
                return;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                ABSettings s = ABMod.Settings;
                ABRoofEdgeMode mode = ABRoofEdge.Mode;
                bool tint = s == null || s.rooftopTint;
                bool outline = s == null || s.edgeOutline;
                if (mode == ABRoofEdgeMode.Off && !tint && !outline)
                {
                    return;
                }
                // Without stacked compositing there is nothing under the rooftop to show.
                bool cut = ABStackedWaylith.Check();
                float y = SectionLayer_ABMountainCap.Altitude;
                float lineY = AltitudeLayer.Terrain.AltitudeFor() + 0.02f;
                TerrainGrid grid = map.terrainGrid;
                bool emitted = false;
                roomColours.Clear();
                foreach (IntVec3 cell in section.CellRect)
                {
                    int band = bands.BandOf(cell);
                    if (band <= 0 || bands.InGutter(cell))
                    {
                        continue;
                    }
                    TerrainDef top = grid.TerrainAt(cell);
                    if (ABStacked.ShowsLowerFloor(top))
                    {
                        continue;
                    }
                    int drops = 0;
                    bool edge = cut && ABRoofEdge.TryEdge(map, bands, cell, out drops);
                    if (edge)
                    {
                        EmitCut(map, bands, cell, drops, mode, lineY);
                        emitted = true;
                    }
                    if (tint && top == ABDefOf.AB_RoofSurface && grid.ColorAt(cell) == null)
                    {
                        emitted |= EmitRoofColour(map, bands, cell, band, y);
                    }
                    if (outline && !edge)
                    {
                        emitted |= EmitOutline(map, bands, cell, lineY);
                    }
                }
                roomColours.Clear();
                if (emitted)
                {
                    FinalizeMesh(MeshParts.All);
                }
            }
            catch (Exception e)
            {
                roomColours.Clear();
                ABGuard.Disable(ABGuard.Rendering, e, "roof edge layer");
            }
        }

        private void EmitCut(Map map, ABBandMap bands, IntVec3 cell, int drops, ABRoofEdgeMode mode, float y)
        {
            LayerSubMesh cuts = GetSubMesh(CutMat);
            // Vanilla blends a cell's snow and sand half a cell into its neighbours. In the open air
            // beside a cut that would lie over the walls and people below.
            foreach (IntVec3 d in GenAdj.AdjacentCells)
            {
                if (ABRoofEdge.DropAt(map, bands, cell + d))
                {
                    AddRect(cuts, cell + d, new Rect(0f, 0f, 1f, 1f), y);
                }
            }
            if (mode == ABRoofEdgeMode.Full)
            {
                AddRect(cuts, cell, new Rect(0f, 0f, 1f, 1f), y);
                return;
            }
            for (int side = 1; side <= 8; side <<= 1)
            {
                if ((drops & side) != 0)
                {
                    AddRect(cuts, cell, ABRoofEdge.StripRect(side), y);
                }
            }
            // Outlines lie on the rooftop side of a cut. Each line stops where a crossing strip begins.
            LayerSubMesh lines = GetSubMesh(WallLineMat);
            Rect inner = ABRoofEdge.InnerRect(drops);
            float w = WallLineWidth;
            if ((drops & 1) != 0) AddRect(lines, cell, Rect.MinMaxRect(inner.xMin, inner.yMax - w, inner.xMax, inner.yMax), y);
            if ((drops & 4) != 0) AddRect(lines, cell, Rect.MinMaxRect(inner.xMin, inner.yMin, inner.xMax, inner.yMin + w), y);
            if ((drops & 2) != 0) AddRect(lines, cell, Rect.MinMaxRect(inner.xMax - w, inner.yMin, inner.xMax, inner.yMax), y);
            if ((drops & 8) != 0) AddRect(lines, cell, Rect.MinMaxRect(inner.xMin, inner.yMin, inner.xMin + w, inner.yMax), y);
            for (int dx = -1; dx <= 1; dx += 2)
            {
                for (int dz = -1; dz <= 1; dz += 2)
                {
                    if (!ABRoofEdge.HasNotch(map, bands, cell, drops, dx, dz))
                    {
                        continue;
                    }
                    Rect notch = ABRoofEdge.NotchRect(dx, dz);
                    AddRect(cuts, cell, notch, y);
                    float edgeZ = dz > 0 ? notch.yMin : notch.yMax;
                    float edgeX = dx > 0 ? notch.xMin : notch.xMax;
                    // The line along z runs w past the notch's inner corner, so the two lines
                    // meet there instead of leaving a w by w gap.
                    float x0 = dx > 0 ? notch.xMin - w : notch.xMin;
                    float x1 = dx > 0 ? notch.xMax : notch.xMax + w;
                    AddRect(lines, cell, dz > 0
                        ? Rect.MinMaxRect(x0, edgeZ - w, x1, edgeZ)
                        : Rect.MinMaxRect(x0, edgeZ, x1, edgeZ + w), y);
                    AddRect(lines, cell, dx > 0
                        ? Rect.MinMaxRect(edgeX - w, notch.yMin, edgeX, notch.yMax)
                        : Rect.MinMaxRect(edgeX, notch.yMin, edgeX + w, notch.yMax), y);
                }
            }
        }

        private bool EmitRoofColour(Map map, ABBandMap bands, IntVec3 cell, int band, float y)
        {
            IntVec3 below = bands.Translate(cell, band - 1);
            if (!below.InBounds(map))
            {
                return false;
            }
            Color? colour = ABRoofEdge.RoofColour(map, below, roomColours);
            Material mat = colour.HasValue ? RoofMat(colour.Value) : null;
            if (mat == null)
            {
                return false;
            }
            // The whole cell: a cut draws later and clears its own part.
            AddRect(GetSubMesh(mat), cell, new Rect(0f, 0f, 1f, 1f), y);
            return true;
        }

        private bool EmitOutline(Map map, ABBandMap bands, IntVec3 cell, float y)
        {
            int drops = ABRoofEdge.DropMask(map, bands, cell);
            if (drops != 0 && bands.BandOf(cell) <= bands.surfaceBand)
            {
                // The surface deck of an orbital map already gets vanilla's substructure border
                // where it meets Space; a line there would double it.
                drops &= ~SpaceMask(map, cell);
            }
            if (drops == 0 || SectionLayer_ABMountainCap.CapDrawsOn(map, bands, cell))
            {
                return false;
            }
            LayerSubMesh sub = GetSubMesh(LineMat);
            if ((drops & 1) != 0) AddRect(sub, cell, Rect.MinMaxRect(0f, 1f - LineWidth, 1f, 1f), y);
            if ((drops & 2) != 0) AddRect(sub, cell, Rect.MinMaxRect(1f - LineWidth, 0f, 1f, 1f), y);
            if ((drops & 4) != 0) AddRect(sub, cell, Rect.MinMaxRect(0f, 0f, 1f, LineWidth), y);
            if ((drops & 8) != 0) AddRect(sub, cell, Rect.MinMaxRect(0f, 0f, LineWidth, 1f), y);
            return true;
        }

        private static int SpaceMask(Map map, IntVec3 c)
        {
            int mask = 0;
            for (int i = 0; i < 4; i++)
            {
                IntVec3 n = c + GenAdj.CardinalDirections[i];
                if (n.InBounds(map) && map.terrainGrid.TerrainAt(n) == TerrainDefOf.Space)
                {
                    mask |= SideBit(GenAdj.CardinalDirections[i]);
                }
            }
            return mask;
        }

        private static int SideBit(IntVec3 d) => d == IntVec3.North ? 1 : d == IntVec3.East ? 2 : d == IntVec3.South ? 4 : 8;

        private static readonly Color32 White = new Color32(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);

        /// <summary>Vanilla Printer_Plane tilts every plane: the north verts sit +0.01 higher.</summary>
        private const float NorthAltBias = 0.01f;

        /// <summary>A quad over the local rect <paramref name="r"/> (0..1) of <paramref name="cell"/>,
        /// with the same rect as UVs.</summary>
        private static void AddRect(LayerSubMesh sub, IntVec3 cell, Rect r, float y)
        {
            int vi = sub.verts.Count;
            float x0 = cell.x + r.xMin, x1 = cell.x + r.xMax, z0 = cell.z + r.yMin, z1 = cell.z + r.yMax;
            float yNorth = y + NorthAltBias * r.yMax;
            float ySouth = y + NorthAltBias * r.yMin;
            sub.verts.Add(new Vector3(x0, ySouth, z0));
            sub.verts.Add(new Vector3(x0, yNorth, z1));
            sub.verts.Add(new Vector3(x1, yNorth, z1));
            sub.verts.Add(new Vector3(x1, ySouth, z0));
            sub.uvs.Add(new Vector3(r.xMin, r.yMin, 0f));
            sub.uvs.Add(new Vector3(r.xMin, r.yMax, 0f));
            sub.uvs.Add(new Vector3(r.xMax, r.yMax, 0f));
            sub.uvs.Add(new Vector3(r.xMax, r.yMin, 0f));
            for (int i = 0; i < 4; i++)
            {
                sub.colors.Add(White);
            }
            sub.tris.Add(vi);
            sub.tris.Add(vi + 1);
            sub.tris.Add(vi + 2);
            sub.tris.Add(vi);
            sub.tris.Add(vi + 2);
            sub.tris.Add(vi + 3);
        }

        /// <summary>Dirties this layer and the stacked solid pass in every section that overlaps
        /// <paramref name="r"/>. A custom flag dirties only the named cell's own section.</summary>
        internal static void DirtySections(Map map, CellRect r, ulong flag)
        {
            r = r.ClipInsideMap(map);
            if (r.Area == 0)
            {
                return;
            }
            int sx0 = r.minX / Section.Size, sx1 = r.maxX / Section.Size;
            int sz0 = r.minZ / Section.Size, sz1 = r.maxZ / Section.Size;
            for (int sx = sx0; sx <= sx1; sx++)
            {
                for (int sz = sz0; sz <= sz1; sz++)
                {
                    IntVec3 c = new IntVec3(Mathf.Clamp(sx * Section.Size, r.minX, r.maxX), 0, Mathf.Clamp(sz * Section.Size, r.minZ, r.maxZ));
                    map.mapDrawer.MapMeshDirty(c, flag, regenAdjacentCells: false, regenAdjacentSections: false);
                }
            }
        }
    }
}
