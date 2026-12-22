using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// What a rooftop shows of the building under it, and the edges of upper floors:
    ///  - Roof edges (ABRoofEdge): the outer wall below drawn with its own atlas tile on the
    ///    rooftop cell over it, the whole tile (Full) or the strips facing the drops (Half).
    ///    Each drawn part is cleared first, as the mountain cap clears under its rock tiles, so
    ///    the tile's transparent edge shows the floor below rather than rooftop.
    ///  - Rooftop colour: a bare rooftop takes the colour of the walls it stands on
    ///    (ABRoofEdge.RoofColour), drawn as the rooftop's own terrain material in that colour.
    ///    A rooftop the player painted keeps the paint.
    ///  - Edge outline: a thin dark line along every side of a solid cell that faces a
    ///    see-through cell, where no rim art (rock lip or wall tile) already draws an edge:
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

        /// <summary>The black line where a half wall meets the rooftop, as wide and as dark as
        /// the outline vanilla's wall atlases draw on their own unlinked sides, so the strip reads
        /// as the top of the wall below standing out from under the roof.</summary>
        private const float WallLineWidth = 0.05f;

        private static Material wallLineMat;

        private static readonly Dictionary<int, Material> wallLineMatsByQueue = new Dictionary<int, Material>();

        private static readonly Dictionary<Material, Material> dimmedTiles = new Dictionary<Material, Material>();

        private static float dimmedTint = 1f;

        /// <summary>
        /// The wall below's tile as the floor below is drawn: darkened by ABStacked.TintPerLevel,
        /// as SectionLayer_ABCrowns dims crowns. Undimmed, the roof edge was brighter than the same
        /// wall seen through an opening beside it (decision D28). One level is right from any
        /// floor: viewed from further up, this floor is itself composited and dimmed again.
        /// </summary>
        private static Material Dimmed(Material tile)
        {
            float tint = ABStacked.TintPerLevel;
            if (tint != dimmedTint)
            {
                foreach (Material old in dimmedTiles.Values)
                {
                    UnityEngine.Object.Destroy(old);
                }
                dimmedTiles.Clear();
                dimmedTint = tint;
            }
            if (tint >= 1f)
            {
                return tile;
            }
            if (!dimmedTiles.TryGetValue(tile, out Material copy))
            {
                copy = new Material(tile) { name = tile.name + " (AB roof edge)" };
                copy.color = tile.color * new Color(tint, tint, tint, 1f);
                dimmedTiles[tile] = copy;
            }
            return copy;
        }

        /// <summary>The wall line in another queue: a line drawn on a wall's own print has to draw
        /// after the wall, and the wall's cutout queue is above the line's.</summary>
        private static Material WallLineMatAt(int queue)
        {
            if (!wallLineMatsByQueue.TryGetValue(queue, out Material mat))
            {
                mat = new Material(WallLineMat) { name = "ABRoofEdgeWallLineOnWall", renderQueue = queue };
                wallLineMatsByQueue[queue] = mat;
            }
            return mat;
        }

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
        /// over the rooftop and under the clears and tiles of rims.</summary>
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
                // A roof look draws whatever the settings: it is the only roof there is.
                if (mode == ABRoofEdgeMode.Off && !tint && !outline && !ABOrbitRules.InVacuum(map))
                {
                    return;
                }
                bool clear = ABStackedWaylith.Check();
                // Before any tile is cloned: QueueClone reads the cap's queue as it stands, and a
                // clone made before the cap computed it would keep the wrong queue for the session.
                _ = SectionLayer_ABMountainCap.LowQueue;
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
                    bool roofLook = ABRoofEdge.RoofLook(map, bands, cell);
                    if (!roofLook && ABStacked.ShowsLowerFloor(top))
                    {
                        if (mode != ABRoofEdgeMode.Off)
                        {
                            emitted |= EmitOpenFace(map, bands, cell, y);
                        }
                        continue;
                    }
                    if (mode != ABRoofEdgeMode.Off && ABRoofEdge.IsEdgeWall(map.edificeGrid[cell])
                        && ABRoofEdge.TryTallFace(map, bands, cell, out _, out Building upperWall) && upperWall != null)
                    {
                        emitted |= EmitFootCover(cell, upperWall);
                    }
                    Building wall = null;
                    int drops = 0;
                    bool edge = ABRoofEdge.TryEdge(map, bands, cell, out wall, out drops);
                    Rect roofPart = new Rect(0f, 0f, 1f, 1f);
                    if (edge && EmitRim(map, bands, cell, wall, drops, mode, clear, y, lineY))
                    {
                        emitted = true;
                        roofPart = mode == ABRoofEdgeMode.Full ? Rect.zero : ABRoofEdge.InnerRect(drops, ABRoofEdge.RisesSouth(map, bands, cell, wall));
                    }
                    if (roofLook && roofPart.width > 0f && roofPart.height > 0f)
                    {
                        emitted |= EmitRoofColour(map, bands, cell, band, roofPart, y, tint, plain: true);
                    }
                    else if (tint && top == ABDefOf.AB_RoofSurface && roofPart.width > 0f && roofPart.height > 0f && grid.ColorAt(cell) == null)
                    {
                        emitted |= EmitRoofColour(map, bands, cell, band, roofPart, y, true, plain: false);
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

        private bool EmitRim(Map map, ABBandMap bands, IntVec3 cell, Building wall, int drops, ABRoofEdgeMode mode, bool clear, float y, float lineY)
        {
            Material atlas = SectionLayer_ABMountainCap.LinkedAtlasFor(wall);
            if (atlas == null)
            {
                return false;
            }
            int mask = ABRoofEdge.LinkMask(map, bands, cell, wall);
            Material tile = SectionLayer_ABMountainCap.QueueClone(MaterialAtlasPool.SubMaterialFromAtlas(atlas, (LinkDirections)mask));
            if (tile == null)
            {
                return false;
            }
            LayerSubMesh tileMesh = GetSubMesh(Dimmed(tile));
            // The wall below has no wall south of it and the cell south is open: its face shows,
            // and rises as one tall face inside this cell (ABRoofEdge.TallBand).
            bool tall = ABRoofEdge.RisesSouth(map, bands, cell, wall);
            if (mode == ABRoofEdgeMode.Full)
            {
                if (clear)
                {
                    AddRect(GetSubMesh(SectionLayer_ABMountainCap.ClearMat), cell, new Rect(0f, 0f, 1f, 1f), y);
                }
                AddTileRect(tileMesh, cell, new Rect(0f, 0f, 1f, 1f), tall, y);
                for (int dx = -1; dx <= 1; dx += 2)
                {
                    for (int dz = -1; dz <= 1; dz += 2)
                    {
                        if (ABRoofEdge.FillsCorner(map, bands, cell, wall, mask, dx, dz))
                        {
                            SectionLayer_ABMountainCap.AddCornerFiller(tileMesh, map, cell, dx, dz, y);
                        }
                    }
                }
                return true;
            }

            for (int side = 1; side <= 8; side <<= 1)
            {
                if ((drops & side) == 0)
                {
                    continue;
                }
                Rect strip = ABRoofEdge.StripRect(side, tall);
                if (clear)
                {
                    AddRect(GetSubMesh(SectionLayer_ABMountainCap.ClearMat), cell, strip, y);
                }
                // Every strip takes the same mapping, so strips that overlap at a corner show the
                // same part of the tile and the tall face's end slant runs through both.
                AddTileRect(tileMesh, cell, strip, tall, y);
            }
            // The strips' inner edge, on the rooftop side so it lies in the part the stacked
            // solid pass keeps opaque. Each line stops where a crossing strip begins.
            LayerSubMesh lines = GetSubMesh(WallLineMat);
            Rect inner = ABRoofEdge.InnerRect(drops, tall);
            float w = WallLineWidth;
            // A rising wall open to the north too has no rooftop left between its strips: lines
            // there would lie on the face as a black bar.
            bool roofLeft = inner.height > w;
            if ((drops & 1) != 0 && roofLeft) AddRect(lines, cell, Rect.MinMaxRect(inner.xMin, inner.yMax - w, inner.xMax, inner.yMax), lineY);
            if ((drops & 4) != 0 && roofLeft)
            {
                // On a rising wall the south line sits at the notch row (TallTop is 1 - NorthDepth),
                // so it stops where a north notch's art begins instead of crossing it.
                float southX0 = inner.xMin, southX1 = inner.xMax;
                if (tall && ABRoofEdge.HasNotch(map, bands, cell, drops, 1, 1)) southX1 = Mathf.Min(southX1, ABRoofEdge.NotchRect(1, 1, false).xMin);
                if (tall && ABRoofEdge.HasNotch(map, bands, cell, drops, -1, 1)) southX0 = Mathf.Max(southX0, ABRoofEdge.NotchRect(-1, 1, false).xMax);
                AddRect(lines, cell, Rect.MinMaxRect(southX0, inner.yMin, southX1, inner.yMin + w), lineY);
            }
            if ((drops & 2) != 0) AddRect(lines, cell, Rect.MinMaxRect(inner.xMax - w, inner.yMin, inner.xMax, inner.yMax), lineY);
            if ((drops & 8) != 0) AddRect(lines, cell, Rect.MinMaxRect(inner.xMin, inner.yMin, inner.xMin + w, inner.yMax), lineY);
            // A wall built on this floor beside the rim links to it and so draws no outline on
            // that side; the line goes on the rooftop's edge instead. Not to the north: that
            // wall keeps its face (Patch_Graphic_Linked_ABRoofEdgeLink), and the face's own foot
            // is the line.
            // Bounds first: bands run the map's full width, so a rim can link off the map's
            // east or west edge (MapEdge link flag), and the edifice grid does not wrap safely.
            // To the south the line goes on the wall's own top edge, over its print, where the
            // outline of that wall's unlinked stretch beside it runs: on the rooftop side it would
            // sit one line width higher and show as a step.
            if ((mask & 4) != 0 && (cell + IntVec3.South).InBounds(map) && ABRoofEdge.UpperWallJoins(map, cell + IntVec3.South, wall))
            {
                // One queue past the wall's, so the line draws after it whatever order the
                // sections are drawn in. A queue of 0 or less means the shader's own, as the cap reads it.
                Material upperAtlas = SectionLayer_ABMountainCap.LinkedAtlasFor(map.edificeGrid[cell + IntVec3.South]);
                int wallQueue = upperAtlas.renderQueue > 0 ? upperAtlas.renderQueue : upperAtlas.shader.renderQueue;
                AddRect(GetSubMesh(WallLineMatAt(wallQueue + 1)), cell + IntVec3.South, Rect.MinMaxRect(inner.xMin, 1f - w, inner.xMax, 1f), FootCoverAltitude);
            }
            if ((mask & 2) != 0 && (cell + IntVec3.East).InBounds(map) && ABRoofEdge.UpperWallJoins(map, cell + IntVec3.East, wall)) AddRect(lines, cell, Rect.MinMaxRect(inner.xMax - w, inner.yMin, inner.xMax, inner.yMax), lineY);
            if ((mask & 8) != 0 && (cell + IntVec3.West).InBounds(map) && ABRoofEdge.UpperWallJoins(map, cell + IntVec3.West, wall)) AddRect(lines, cell, Rect.MinMaxRect(inner.xMin, inner.yMin, inner.xMin + w, inner.yMax), lineY);
            // Notches are drawn over the rooftop, not cleared: they lie inside the part the
            // stacked solid pass keeps opaque (ABRoofEdge.InnerRect).
            for (int dx = -1; dx <= 1; dx += 2)
            {
                for (int dz = -1; dz <= 1; dz += 2)
                {
                    if (ABRoofEdge.HasNotch(map, bands, cell, drops, dx, dz))
                    {
                        // Below the corner the notch meets the south strip of the rim beside it,
                        // as deep as that wall's face.
                        bool notchTall = dz < 0 && ABRoofEdge.IsEdgeCell(map, bands, cell + new IntVec3(dx, 0, 0), out Building side, out _)
                            && ABRoofEdge.RisesSouth(map, bands, cell + new IntVec3(dx, 0, 0), side);
                        Rect notch = ABRoofEdge.NotchRect(dx, dz, notchTall);
                        AddTileRect(tileMesh, cell, notch, notchTall, y);
                        // Its two edges that face the rooftop, outside the notch.
                        float edgeZ = dz > 0 ? notch.yMin : notch.yMax;
                        float edgeX = dx > 0 ? notch.xMin : notch.xMax;
                        // The line along z runs w past the notch's inner corner, so the two lines
                        // meet there instead of leaving a w by w gap.
                        float x0 = dx > 0 ? notch.xMin - w : notch.xMin;
                        float x1 = dx > 0 ? notch.xMax : notch.xMax + w;
                        // Under a north notch on a rising wall the cell's own face reaches the
                        // notch, so there is no rooftop for that line to edge.
                        if (dz < 0 || !tall)
                        {
                            AddRect(lines, cell, dz > 0
                                ? Rect.MinMaxRect(x0, edgeZ - w, x1, edgeZ)
                                : Rect.MinMaxRect(x0, edgeZ, x1, edgeZ + w), lineY);
                        }
                        AddRect(lines, cell, dx > 0
                            ? Rect.MinMaxRect(edgeX - w, notch.yMin, edgeX, notch.yMax)
                            : Rect.MinMaxRect(edgeX, notch.yMin, edgeX + w, notch.yMax), lineY);
                    }
                }
            }
            return true;
        }

        /// <summary>A part <paramref name="r"/> of a cell showing the same part of the tile, or,
        /// on a <paramref name="tall"/> wall, the tall face's mapping (ABRoofEdge.TallBand).</summary>
        private static void AddTileRect(LayerSubMesh sub, IntVec3 cell, Rect r, bool tall, float y)
        {
            if (!tall)
            {
                AddRect(sub, cell, r, y);
                return;
            }
            for (int band = 0; band < 3; band++)
            {
                ABRoofEdge.TallBand(band, out float z0, out float z1, out float v0, out float v1);
                float lo = Mathf.Max(r.yMin, z0), hi = Mathf.Min(r.yMax, z1);
                if (hi <= lo)
                {
                    continue;
                }
                float k = (v1 - v0) / (z1 - z0);
                AddRect(sub, cell, Rect.MinMaxRect(r.xMin, lo, r.xMax, hi),
                    Rect.MinMaxRect(r.xMin, v0 + (lo - z0) * k, r.xMax, v0 + (hi - z0) * k), y);
            }
        }

        /// <summary>
        /// The tall face of a wall of the floor below seen through this cell (decision D31). The
        /// floor below's image shows the wall as vanilla draws it; the face is redrawn over it
        /// up to TallTop, with the wall's vanilla links so the ends match the wall top left
        /// showing above it.
        /// </summary>
        private bool EmitOpenFace(Map map, ABBandMap bands, IntVec3 cell, float y)
        {
            if (!ABRoofEdge.TryTallFace(map, bands, cell, out Building lower, out Building upper) || upper != null)
            {
                return false;
            }
            Material atlas = SectionLayer_ABMountainCap.LinkedAtlasFor(lower);
            Material tile = atlas == null ? null : SectionLayer_ABMountainCap.QueueClone(MaterialAtlasPool.SubMaterialFromAtlas(atlas, (LinkDirections)VanillaLinks(lower, lower.Position)));
            if (tile == null)
            {
                return false;
            }
            AddTileRect(GetSubMesh(Dimmed(tile)), cell, new Rect(0f, 0f, 1f, ABRoofEdge.TallTop), true, y);
            return true;
        }

        private static int VanillaLinks(Building wall, IntVec3 at)
        {
            Graphic_Linked linked = (Graphic_Linked)wall.Graphic;
            int mask = 0;
            for (int i = 0; i < 4; i++)
            {
                if (linked.ShouldLinkWith(at + GenAdj.CardinalDirections[i], wall))
                {
                    mask |= 1 << i;
                }
            }
            return mask;
        }

        /// <summary>Just over vanilla's building layer, so the redrawn face lands on the wall's own print.</summary>
        private static float FootCoverAltitude => AltitudeLayer.Building.AltitudeFor() + 0.03f;

        /// <summary>
        /// A wall built on this floor standing on a wall of the floor below: its face is redrawn
        /// over vanilla's print as the same tall face as the rim beside it, and dimmed like it
        /// (decision D28), so the run reads as one wall. Above TallTop vanilla's top stays.
        /// </summary>
        private bool EmitFootCover(IntVec3 n, Building upper)
        {
            Material atlas = SectionLayer_ABMountainCap.LinkedAtlasFor(upper);
            if (atlas == null)
            {
                return false;
            }
            int mask = VanillaLinks(upper, n);
            if ((mask & 4) != 0)
            {
                return false;
            }
            // The wall's vanilla material, not a queue clone: it has to draw in the wall's queue.
            // Dimmed's copy keeps that queue.
            Material tile = MaterialAtlasPool.SubMaterialFromAtlas(atlas, (LinkDirections)mask);
            AddTileRect(GetSubMesh(Dimmed(tile)), n, new Rect(0f, 0f, 1f, ABRoofEdge.TallTop), true, FootCoverAltitude);
            return true;
        }

        /// <param name="plain">Draw the uncoloured rooftop when there is no wall colour: a roof
        /// look (ABRoofEdge.RoofLook) has no rooftop terrain under it to fall back on.</param>
        private bool EmitRoofColour(Map map, ABBandMap bands, IntVec3 cell, int band, Rect part, float y, bool tint, bool plain)
        {
            IntVec3 below = bands.Translate(cell, band - 1);
            if (!below.InBounds(map))
            {
                return false;
            }
            Color? colour = tint ? ABRoofEdge.RoofColour(map, below, roomColours) : null;
            if (!colour.HasValue && plain)
            {
                colour = Color.white;
            }
            Material mat = colour.HasValue ? RoofMat(colour.Value) : null;
            if (mat == null)
            {
                return false;
            }
            // The terrain shader samples the texture by mesh position, so the cell's part keeps
            // the rooftop's tiling: the UVs are the same local rect as the geometry.
            AddRect(GetSubMesh(mat), cell, part, y);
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
        /// with the same rect as UVs, so a part of an atlas tile shows that part of the tile.</summary>
        private static void AddRect(LayerSubMesh sub, IntVec3 cell, Rect r, float y)
        {
            AddRect(sub, cell, r, r, y);
        }

        /// <summary>A quad over the local rect <paramref name="r"/> showing the tile's part
        /// <paramref name="uv"/>, stretched to fit.</summary>
        private static void AddRect(LayerSubMesh sub, IntVec3 cell, Rect r, Rect uv, float y)
        {
            int vi = sub.verts.Count;
            float x0 = cell.x + r.xMin, x1 = cell.x + r.xMax, z0 = cell.z + r.yMin, z1 = cell.z + r.yMax;
            float yNorth = y + NorthAltBias * r.yMax;
            float ySouth = y + NorthAltBias * r.yMin;
            sub.verts.Add(new Vector3(x0, ySouth, z0));
            sub.verts.Add(new Vector3(x0, yNorth, z1));
            sub.verts.Add(new Vector3(x1, yNorth, z1));
            sub.verts.Add(new Vector3(x1, ySouth, z0));
            sub.uvs.Add(new Vector3(uv.xMin, uv.yMin, 0f));
            sub.uvs.Add(new Vector3(uv.xMin, uv.yMax, 0f));
            sub.uvs.Add(new Vector3(uv.xMax, uv.yMax, 0f));
            sub.uvs.Add(new Vector3(uv.xMax, uv.yMin, 0f));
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
