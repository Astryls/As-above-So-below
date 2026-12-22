using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Trees, buildings and other tall printed things that stand under an opening and stick out
    /// over this floor's solid cells. Their own floor's image is hidden there, so this layer
    /// prints them again, with vanilla's Print and materials, into this floor.
    ///
    /// A layer owns the things whose position lies below its section, and draws, in this order:
    ///  - the things' shapes, before anything else in the floor's image, then a clear over them.
    ///    Only their depth stays, just over the drop shadow's (SectionLayer_ABStackedShade.Depth)
    ///    and under all else, so the shadow at the edge skips them;
    ///  - after the floor's things, a depth-only mask over the open cells the copies touch,
    ///    which keeps the copies on solid cells;
    ///  - the copies, and over them this floor's own tall things that stand further south, cut to
    ///    the cells the copies cover.
    ///
    /// Vertices keep the thing's real x and z, which the plant shader's wind reads, and are moved
    /// up the floors by the draw's matrix. Their height is replaced by one that grows with each
    /// row south, so depth sorts everything here front to back.
    /// </summary>
    [StaticConstructorOnStartup]
    public class SectionLayer_ABOverhang : SectionLayer
    {
        /// <summary>A print past its footprint by less than this, in cells, overhangs nothing.</summary>
        private const float MinOverhang = 0.25f;

        /// <summary>Room for the wind's sway around a print, in cells.</summary>
        private const float Sway = 0.15f;

        /// <summary>Before all terrain (vanilla's lowest map queue is 1999); the clear is one
        /// later, so every section's shapes come before every section's clear.</summary>
        private const int ShapeQueue = 100;

        // Heights of the shapes, all between the shadow's depth and y 0, the lowest terrain.
        private const float ShapeLow = -0.15f, ShapeSpan = 0.1f;

        // Heights over the altitude the copies stand on, within the 0.366 to the next one: the
        // mask's place in the draw order, the copies' range, and the mask's depth over them.
        private const float GroupLow = 0.13f, CopyLow = 0.02f, CopySpan = 0.18f, MaskDepth = 0.21f;

        private static readonly AccessTools.FieldRef<MapDrawer, Section[,]> SectionsRef =
            AccessTools.FieldRefAccess<MapDrawer, Section[,]>("sections");

        /// <summary>Rand's state stack. Plant.Print pushes and pops with no finally, so a print
        /// that throws leaves its state on the stack.</summary>
        private static readonly Stack<ulong> randStack =
            (Stack<ulong>)AccessTools.Field(typeof(Rand), "stateStack")?.GetValue(null);

        private static readonly AccessTools.FieldRef<Plant, float> GrowthRef =
            AccessTools.FieldRefAccess<Plant, float>("growthInt");

        private static Material maskMat, clearMat;

        private static int reach;

        private struct Copy
        {
            public CellRect cells;
            public int row, floor;
        }

        private struct Vertex
        {
            public Vector3 pos, uv, uv2, normal;
            public Color color;
        }

        // Printed geometry by material and how many floors it is moved up. 0 is this floor's own.
        private readonly Dictionary<(Material mat, int levels), LayerSubMesh> pieces = new Dictionary<(Material, int), LayerSubMesh>();
        private readonly List<(LayerSubMesh sub, int levels)> pieceList = new List<(LayerSubMesh, int)>();
        private LayerSubMesh mask, clear;

        // Growth of this section's unfinished plants when it last printed them. A wild plant
        // grows without a reprint, and a copy must match the plant as it is drawn.
        private readonly Dictionary<Plant, float> printedGrowth = new Dictionary<Plant, float>();
        private CellRect bounds;

        // Working state of one rebuild.
        private readonly List<Copy> copies = new List<Copy>();
        private readonly HashSet<IntVec3> touched = new HashSet<IntVec3>();

        private static List<LayerSubMesh> scratch;

        private static List<Vertex> clipIn, clipOut;

        public SectionLayer_ABOverhang(Section section) : base(section)
        {
            relevantChangeTypes = (ulong)MapMeshFlagDefOf.Terrain | (ulong)ABDefOf.AB_StackedOverhang;
            bounds = section.CellRect;
        }

        private static bool Enabled => ABStacked.On && (ABMod.Settings?.crownsOverEdges ?? true);

        public override bool Visible => Enabled && DebugViewSettings.drawThingsPrinted;

        /// <summary>Whether anything overhangs this floor from below this section.</summary>
        internal bool HasCopies => copies.Count > 0;

        private static Material MaskMat => maskMat ?? (maskMat =
            new Material(DefDatabase<ShaderDef>.GetNamed(ABStacked.OverhangMaskShaderName).Shader) { name = "ABOverhangMask" });

        /// <summary>Takes the shapes' colour back out. The pipeline patch knows it by name.</summary>
        private static Material ClearMat => clearMat ?? (clearMat =
            new Material(DefDatabase<ShaderDef>.GetNamed(ABStacked.ClearCornerShaderName).Shader)
            {
                name = ABStackedWaylith.ClearShapesMaterialName,
                renderQueue = ShapeQueue + 1,
                color = Color.clear,
            });

        /// <summary>How far from a thing's position its print can reach, over all defs, in cells.</summary>
        internal static int Reach
        {
            get
            {
                if (reach == 0)
                {
                    float most = 1f;
                    foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
                    {
                        if (!PrintsHigh(def) || def.graphicData == null)
                        {
                            continue;
                        }
                        float size = Mathf.Max(def.graphicData.drawSize.x, def.graphicData.drawSize.y);
                        // A plant's print stands on its cell's south edge.
                        size = def.plant != null ? size * def.plant.visualSizeRange.max : size / 2f;
                        most = Mathf.Max(most, size + Mathf.Max(def.size.x, def.size.z) / 2f);
                    }
                    reach = Mathf.CeilToInt(most);
                }
                return reach;
            }
        }

        public override CellRect GetBoundaryRect() => bounds;

        /// <summary>The meshes keep the bounds of their own vertices: they lie on other floors and
        /// their heights order the draws.</summary>
        public override void RefreshSubMeshBounds()
        {
        }

        public override void Regenerate()
        {
            ClearSubMeshes(MeshParts.All);
            copies.Clear();
            touched.Clear();
            bounds = section.CellRect;
            // RegenerateDirtyLayers leaves it set; see Patch_SectionLayerThings_ABOverhang.
            Dirty = false;
            if (!Enabled || !ABStackedWaylith.Check())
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
                foreach (IntVec3 cell in section.CellRect)
                {
                    int floor = bands.BandOf(cell);
                    if (floor > 0 && !bands.InGutter(cell) && Open(map, cell))
                    {
                        CopyFromBelow(map, bands, cell, floor);
                    }
                }
                if (copies.Count == 0)
                {
                    return;
                }
                // A section can hold the end of one floor and the start of the next.
                int last = -1;
                for (int i = 0; i < copies.Count; i++)
                {
                    if (copies[i].floor > last)
                    {
                        last = copies[i].floor;
                        PrintInFront(map, bands, last);
                    }
                }
                CoverCells(map);
                for (int i = 0; i < subMeshes.Count; i++)
                {
                    if (subMeshes[i].verts.Count > 0)
                    {
                        subMeshes[i].FinalizeMesh(MeshParts.All);
                    }
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "overhang layer");
            }
            finally
            {
                DropScratch();
            }
        }

        public override void DrawLayer()
        {
            if (!Visible || copies.Count == 0)
            {
                return;
            }
            // On the floor in view the copies stay under its pawns and items.
            float y = (ABStacked.InBandPass ? AltitudeLayer.PawnState : AltitudeLayer.Building).AltitudeFor() + GroupLow;
            int slot = ABBands.CompOf(section.map).Slot;
            foreach (var (sub, levels) in pieceList)
            {
                if (!sub.finalized || sub.disabled)
                {
                    continue;
                }
                float z = levels * slot;
                Graphics.DrawMesh(sub.mesh, Flattened(y + CopyLow, CopySpan, z), sub.material, sub.renderLayer);
                if (levels > 0)
                {
                    Graphics.DrawMesh(sub.mesh, Flattened(ShapeLow, ShapeSpan, z), sub.material, sub.renderLayer, null, 0, null,
                        UnityEngine.Rendering.ShadowCastingMode.On, true, ShapeQueue);
                }
            }
            if (mask != null && mask.finalized)
            {
                Graphics.DrawMesh(mask.mesh, Matrix4x4.Translate(new Vector3(0f, y, 0f)), mask.material, 0);
            }
            if (clear != null && clear.finalized)
            {
                Graphics.DrawMesh(clear.mesh, Matrix4x4.identity, clear.material, 0);
            }
        }

        private static Matrix4x4 Flattened(float low, float span, float z) =>
            Matrix4x4.TRS(new Vector3(0f, low, z), Quaternion.identity, new Vector3(1f, span, 1f));

        private static bool Open(Map map, IntVec3 c) => ABStacked.ShowsLowerFloor(map.terrainGrid.TerrainAt(c));

        private static bool PrintsHigh(ThingDef def) =>
            def.drawerType != DrawerType.None && def.drawerType != DrawerType.RealtimeOnly && def.altitudeLayer >= AltitudeLayer.Building;

        /// <summary>Whether the thing's section prints it (SectionLayer_Things.Regenerate), and high
        /// enough to stand out: graves, sleeping spots and geysers lie flat.</summary>
        private static bool Printed(Map map, Thing t)
        {
            ThingDef def = t.def;
            IntVec3 c = t.Position;
            if (!PrintsHigh(def) || (!def.seeThroughFog && map.fogGrid.IsFogged(c)) || !Patch_SectionLayer_ABHideCarrierUnderColumn.ShouldPrint(t)
                || AdaptiveStorageCompat.HidesFromSectionLayer(t, map))
            {
                return false;
            }
            if (def.hideAtSnowOrSandDepth < 1f && Mathf.Max(map.snowGrid.GetDepth(c), c.GetSandDepth(map)) > def.hideAtSnowOrSandDepth)
            {
                return false;
            }
            return def.plant == null || def.plant.showInFrozenWater || c.GetTerrain(map) != TerrainDefOf.ThinIce;
        }

        /// <summary>Whether <paramref name="t"/> may overhang the floor <paramref name="levels"/>
        /// above its own: every floor between shows its whole footprint, and its nominal size
        /// meets a solid cell there. The print itself decides.</summary>
        private static bool MayOverhang(Map map, ABBandMap bands, Thing t, int band, int levels)
        {
            // One-cell items stick out by less than MinOverhang, and stockpiles change often.
            if (t.def.category == ThingCategory.Item && Mathf.Max(t.DrawSize.x, t.DrawSize.y) <= 1f)
            {
                return false;
            }
            CellRect cells = t.OccupiedRect();
            CellRect drawn = ABStackedCull.DrawExtent(t);
            if (levels > 1 && drawn.maxZ - cells.maxZ < levels)
            {
                return false;
            }
            if (!TouchesSolid(map, bands, drawn.MovedBy(0, levels * bands.Slot), band + levels))
            {
                return false;
            }
            for (int up = 1; up <= levels; up++)
            {
                foreach (IntVec3 c in cells.MovedBy(0, up * bands.Slot))
                {
                    if (!c.InBounds(map) || !Open(map, c))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool TouchesSolid(Map map, ABBandMap bands, CellRect r, int band)
        {
            foreach (IntVec3 c in r.ClipInsideRect(bands.RectOfBand(band)))
            {
                if (!Open(map, c))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Whether a thing in <paramref name="rect"/> on floor <paramref name="from"/> may
        /// overhang floor <paramref name="to"/>.</summary>
        private static bool AnyMayOverhang(Map map, ABBandMap bands, CellRect rect, int from, int to)
        {
            foreach (IntVec3 c in rect)
            {
                if (!Open(map, bands.Translate(c, to)))
                {
                    continue;
                }
                List<Thing> things = map.thingGrid.ThingsListAtFast(c);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i].Position == c && Printed(map, things[i]) && MayOverhang(map, bands, things[i], from, to - from))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void CopyFromBelow(Map map, ABBandMap bands, IntVec3 cell, int floor)
        {
            for (int band = floor - 1; band >= 0; band--)
            {
                IntVec3 below = bands.Translate(cell, band);
                List<Thing> things = map.thingGrid.ThingsListAtFast(below);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t.Position == below && Printed(map, t) && MayOverhang(map, bands, t, band, floor - band))
                    {
                        CopyUp(map, bands, t, band, floor - band);
                    }
                }
                if (!Open(map, below))
                {
                    return;
                }
            }
        }

        private void CopyUp(Map map, ABBandMap bands, Thing t, int band, int levels)
        {
            if (!TryPrint(t, out Bounds print))
            {
                return;
            }
            CellRect cells = t.OccupiedRect();
            float north = print.max.z - (cells.maxZ + 1);
            float side = Mathf.Max(cells.minX - print.min.x, print.max.x - (cells.maxX + 1), cells.minZ - print.min.z);
            int floors = north >= MinOverhang ? Mathf.CeilToInt(north) : side >= MinOverhang ? 1 : 0;
            int dz = levels * bands.Slot;
            if (levels > floors || !TouchesSolid(map, bands, CellsOf(print, 0f).MovedBy(0, dz), band + levels))
            {
                return;
            }
            CellRect whole = CellsOf(print, Sway);
            // ClipInsideRect changes the rect it is called on.
            CellRect kept = whole;
            kept.ClipInsideRect(bands.RectOfBand(band));
            CellRect swept = kept.MovedBy(0, dz);
            copies.Add(new Copy { cells = swept, row = cells.minZ + dz, floor = band + levels });
            bounds = bounds.Encapsulate(swept.ClipInsideMap(map));
            foreach (IntVec3 c in swept)
            {
                touched.Add(c);
            }
            foreach (LayerSubMesh sub in scratch)
            {
                if (!Skipped(sub))
                {
                    SetHeights(sub.verts, print, bands, cells.minZ);
                    if (kept == whole)
                    {
                        Append(sub, PieceFor(sub.material, levels));
                    }
                    else
                    {
                        // Past the floor's edge lie the rows of the next floor.
                        AppendCut(sub, PieceFor(sub.material, levels), kept);
                    }
                }
            }
        }

        private static CellRect CellsOf(Bounds b, float margin) => CellRect.FromLimits(
            Mathf.FloorToInt(b.min.x - margin), Mathf.FloorToInt(b.min.z - margin),
            Mathf.CeilToInt(b.max.x + margin) - 1, Mathf.CeilToInt(b.max.z + margin) - 1);

        /// <summary>This floor's tall things that stand further south than a copy and overlap it,
        /// printed again in the cells it covers. They are cut there rather than masked: a mask's
        /// depth on solid cells would also hide the ground shadows drawn later.</summary>
        private void PrintInFront(Map map, ABBandMap bands, int floor)
        {
            CellRect all = CellRect.Empty;
            int lastRow = -1;
            for (int i = 0; i < copies.Count; i++)
            {
                if (copies[i].floor == floor)
                {
                    all = lastRow < 0 ? copies[i].cells : all.Encapsulate(copies[i].cells);
                    lastRow = Mathf.Max(lastRow, copies[i].row);
                }
            }
            CellRect search = all.ExpandedBy(Reach);
            search.maxZ = Mathf.Min(search.maxZ, lastRow - 1 + Reach);
            var covered = new HashSet<IntVec3>();
            foreach (IntVec3 cell in search.ClipInsideRect(bands.RectOfBand(floor)))
            {
                List<Thing> things = map.thingGrid.ThingsListAtFast(cell);
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t.Position != cell || !Printed(map, t))
                    {
                        continue;
                    }
                    int row = t.OccupiedRect().minZ;
                    covered.Clear();
                    CollectCovered(map, bands, floor, row, ABStackedCull.DrawExtent(t), covered);
                    if (covered.Count == 0 || !TryPrint(t, out Bounds print))
                    {
                        continue;
                    }
                    covered.Clear();
                    CollectCovered(map, bands, floor, row, CellsOf(print, 0f), covered);
                    if (covered.Count == 0)
                    {
                        continue;
                    }
                    foreach (LayerSubMesh sub in scratch)
                    {
                        if (!Skipped(sub))
                        {
                            SetHeights(sub.verts, print, bands, row);
                            AppendCut(sub, PieceFor(sub.material, 0), covered);
                        }
                    }
                }
            }
        }

        /// <summary>The solid cells of <paramref name="drawn"/> under a copy that stands further
        /// north than <paramref name="row"/>.</summary>
        private void CollectCovered(Map map, ABBandMap bands, int floor, int row, CellRect drawn, HashSet<IntVec3> into)
        {
            CellRect band = bands.RectOfBand(floor);
            for (int i = 0; i < copies.Count; i++)
            {
                if (copies[i].floor != floor || copies[i].row <= row || !copies[i].cells.Overlaps(drawn))
                {
                    continue;
                }
                foreach (IntVec3 c in copies[i].cells.ClipInsideRect(drawn).ClipInsideRect(band))
                {
                    if (!Open(map, c))
                    {
                        into.Add(c);
                    }
                }
            }
        }

        /// <summary>The clear over every cell the copies touch, and the mask over the open ones.</summary>
        private void CoverCells(Map map)
        {
            clear ??= AddSubMesh(ClearMat);
            foreach (IntVec3 c in touched)
            {
                AddQuad(clear, c);
                if (Open(map, c))
                {
                    mask ??= AddSubMesh(MaskMat);
                    AddQuad(mask, c);
                    for (int i = 0; i < 4; i++)
                    {
                        // AB_HeightOffset lifts the depth it writes by this.
                        mask.uvs.Add(new Vector3(MaskDepth, 0f, 0f));
                    }
                }
            }
        }

        private static void AddQuad(LayerSubMesh sub, IntVec3 c)
        {
            int v = sub.verts.Count;
            sub.verts.Add(new Vector3(c.x, 0f, c.z));
            sub.verts.Add(new Vector3(c.x, 0f, c.z + 1));
            sub.verts.Add(new Vector3(c.x + 1, 0f, c.z + 1));
            sub.verts.Add(new Vector3(c.x + 1, 0f, c.z));
            sub.tris.Add(v); sub.tris.Add(v + 1); sub.tris.Add(v + 2);
            sub.tris.Add(v); sub.tris.Add(v + 2); sub.tris.Add(v + 3);
        }

        private LayerSubMesh AddSubMesh(Material mat)
        {
            LayerSubMesh sub = CreateFreeSubMesh(mat, Map);
            subMeshes.Add(sub);
            return sub;
        }

        private LayerSubMesh PieceFor(Material mat, int levels)
        {
            if (!pieces.TryGetValue((mat, levels), out LayerSubMesh sub))
            {
                sub = AddSubMesh(mat);
                pieces.Add((mat, levels), sub);
                pieceList.Add((sub, levels));
            }
            return sub;
        }

        /// <summary>Prints the thing into <see cref="scratch"/>. Print is virtual and patched by
        /// other mods: a thing that cannot print loses its copy, not the whole layer.</summary>
        private bool TryPrint(Thing t, out Bounds print)
        {
            print = default;
            scratch ??= new List<LayerSubMesh>();
            foreach (LayerSubMesh sub in scratch)
            {
                sub.Clear(MeshParts.All);
                sub.pollution.Clear();
            }
            Plant plant = t as Plant;
            float grown = 0f;
            if (plant != null)
            {
                float printed = PrintedGrowth(plant);
                grown = GrowthRef(plant);
                GrowthRef(plant) = printed;
            }
            List<LayerSubMesh> own = subMeshes;
            int randDepth = randStack?.Count ?? 0;
            subMeshes = scratch;
            try
            {
                t.Print(this);
            }
            catch (Exception e)
            {
                while (randStack != null && randStack.Count > randDepth)
                {
                    Rand.PopState();
                }
                Log.ErrorOnce(ABLog.Tag + " " + t.def.defName + " could not be printed over the edge of the floor above, so it is cut off there. " + e,
                    t.def.shortHash ^ 0x2C70);
                return false;
            }
            finally
            {
                subMeshes = own;
                if (plant != null)
                {
                    GrowthRef(plant) = grown;
                }
            }
            bool any = false;
            foreach (LayerSubMesh sub in scratch)
            {
                if (Skipped(sub))
                {
                    continue;
                }
                foreach (Vector3 v in sub.verts)
                {
                    if (any)
                    {
                        print.Encapsulate(v);
                    }
                    else
                    {
                        print = new Bounds(v, Vector3.zero);
                        any = true;
                    }
                }
            }
            return any;
        }

        private float PrintedGrowth(Plant plant)
        {
            Section home = SectionsRef(Map.mapDrawer)[plant.Position.x / Section.Size, plant.Position.z / Section.Size];
            return home != null && LayerOf(home).printedGrowth.TryGetValue(plant, out float growth) ? growth : GrowthRef(plant);
        }

        private void RecordGrowth()
        {
            printedGrowth.Clear();
            foreach (IntVec3 c in section.CellRect)
            {
                Plant plant = c.GetPlant(Map);
                if (plant != null && GrowthRef(plant) < 1f)
                {
                    printedGrowth[plant] = GrowthRef(plant);
                }
            }
        }

        /// <summary>A thing's sun shadow falls on its own floor only.</summary>
        private static bool Skipped(LayerSubMesh sub) => sub.verts.Count == 0 || sub.material == MatBases.SunShadowFade;

        private static void DropScratch()
        {
            if (scratch == null)
            {
                return;
            }
            foreach (LayerSubMesh sub in scratch)
            {
                UnityEngine.Object.Destroy(sub.mesh);
            }
            scratch.Clear();
        }

        /// <summary>Heights in 0..1: a step for each row of the floor, higher to the south, and the
        /// print's own order of heights inside the step.</summary>
        private static void SetHeights(List<Vector3> verts, Bounds print, ABBandMap bands, int southRow)
        {
            float step = 1f / bands.Slot;
            float low = 1f - (southRow % bands.Slot + 1) * step;
            float scale = print.size.y > 0f ? 0.9f * step / print.size.y : 0f;
            for (int i = 0; i < verts.Count; i++)
            {
                Vector3 v = verts[i];
                v.y = low + (v.y - print.min.y) * scale;
                verts[i] = v;
            }
        }

        private static void Append(LayerSubMesh from, LayerSubMesh to)
        {
            int offset = to.verts.Count;
            to.verts.AddRange(from.verts);
            to.colors.AddRange(from.colors);
            to.uvs.AddRange(from.uvs);
            to.uvsChannelTwo.AddRange(from.uvsChannelTwo);
            to.normals.AddRange(from.normals);
            foreach (int i in from.tris)
            {
                to.tris.Add(offset + i);
            }
        }

        /// <summary>Appends the parts of each triangle inside <paramref name="cells"/>.</summary>
        private static void AppendCut(LayerSubMesh from, LayerSubMesh to, IEnumerable<IntVec3> cells)
        {
            clipIn ??= new List<Vertex>();
            clipOut ??= new List<Vertex>();
            int n = from.verts.Count;
            bool colors = from.colors.Count == n, uvs = from.uvs.Count == n, uvs2 = from.uvsChannelTwo.Count == n, normals = from.normals.Count == n;
            Vertex At(int i) => new Vertex
            {
                pos = from.verts[i],
                color = colors ? (Color)from.colors[i] : Color.white,
                uv = uvs ? from.uvs[i] : Vector3.zero,
                uv2 = uvs2 ? from.uvsChannelTwo[i] : Vector3.zero,
                normal = normals ? from.normals[i] : Vector3.zero,
            };
            foreach (IntVec3 c in cells)
            {
                for (int t = 0; t < from.tris.Count; t += 3)
                {
                    clipIn.Clear();
                    clipIn.Add(At(from.tris[t]));
                    clipIn.Add(At(from.tris[t + 1]));
                    clipIn.Add(At(from.tris[t + 2]));
                    Cut(1f, 0f, -c.x);
                    Cut(-1f, 0f, c.x + 1);
                    Cut(0f, 1f, -c.z);
                    Cut(0f, -1f, c.z + 1);
                    int first = to.verts.Count;
                    foreach (Vertex v in clipIn)
                    {
                        to.verts.Add(v.pos);
                        if (colors) to.colors.Add(v.color);
                        if (uvs) to.uvs.Add(v.uv);
                        if (uvs2) to.uvsChannelTwo.Add(v.uv2);
                        if (normals) to.normals.Add(v.normal);
                    }
                    for (int i = 2; i < clipIn.Count; i++)
                    {
                        to.tris.Add(first);
                        to.tris.Add(first + i - 1);
                        to.tris.Add(first + i);
                    }
                }
            }
        }

        /// <summary>Keeps the part of the polygon in <see cref="clipIn"/> where
        /// ax + bz + d is not negative.</summary>
        private static void Cut(float a, float b, float d)
        {
            clipOut.Clear();
            for (int i = 0; i < clipIn.Count; i++)
            {
                Vertex p = clipIn[i], q = clipIn[(i + 1) % clipIn.Count];
                float dp = a * p.pos.x + b * p.pos.z + d, dq = a * q.pos.x + b * q.pos.z + d;
                if (dp >= 0f)
                {
                    clipOut.Add(p);
                }
                if (dp >= 0f != dq >= 0f)
                {
                    float t = dp / (dp - dq);
                    clipOut.Add(new Vertex
                    {
                        pos = Vector3.Lerp(p.pos, q.pos, t),
                        color = Color.Lerp(p.color, q.color, t),
                        uv = Vector3.Lerp(p.uv, q.uv, t),
                        uv2 = Vector3.Lerp(p.uv2, q.uv2, t),
                        normal = Vector3.Lerp(p.normal, q.normal, t),
                    });
                }
            }
            (clipIn, clipOut) = (clipOut.Count < 3 ? Emptied(clipOut) : clipOut, clipIn);
        }

        private static List<Vertex> Emptied(List<Vertex> list)
        {
            list.Clear();
            return list;
        }

        /// <summary>The things at <paramref name="loc"/> changed: the layers over that cell, through
        /// open cells, may copy one or may have copied one that is gone.</summary>
        internal static void ThingsChanged(Map map, ABBandMap bands, IntVec3 loc, int band)
        {
            Section[,] sections = SectionsRef(map.mapDrawer);
            if (sections == null || !Enabled)
            {
                return;
            }
            for (int floor = band + 1; floor < bands.bandCount; floor++)
            {
                IntVec3 above = bands.Translate(loc, floor);
                if (!Open(map, above))
                {
                    return;
                }
                Section section = sections[above.x / Section.Size, above.z / Section.Size];
                if (section != null && (LayerOf(section).HasCopies || AnyMayOverhang(map, bands, CellRect.SingleCell(loc), band, floor)))
                {
                    MarkDirty(section);
                }
            }
        }

        /// <summary>Terrain at <paramref name="c"/> changed: on this floor and those above, any
        /// overhang within reach may appear, go or be trimmed differently.</summary>
        internal static void TerrainChanged(Map map, IntVec3 c)
        {
            Section[,] sections = SectionsRef(map.mapDrawer);
            ABBandMap bands = ABBands.CompOf(map);
            if (sections == null || bands == null || !bands.Banded || !Enabled)
            {
                return;
            }
            for (int floor = Mathf.Max(1, bands.BandOf(c)); floor < bands.bandCount; floor++)
            {
                foreach (Section section in SectionsIn(sections, CellRect.CenteredOn(bands.Translate(c, floor), Reach).ClipInsideRect(bands.RectOfBand(floor))))
                {
                    MarkDirty(section);
                }
            }
        }

        /// <summary>A section printed its things again. That is also when wild growth shows, which
        /// sends no change of its own, so the growth is noted, copies of those things are printed
        /// again too, and so are the copies these things may stand in front of.</summary>
        internal static void SectionPrinted(Section printed)
        {
            Map map = printed.map;
            Section[,] sections = SectionsRef(map.mapDrawer);
            ABBandMap bands = ABBands.CompOf(map);
            if (sections == null || bands == null || !bands.Banded)
            {
                return;
            }
            LayerOf(printed).RecordGrowth();
            if (Current.ProgramState != ProgramState.Playing || !Enabled)
            {
                return;
            }
            CellRect rect = printed.CellRect;
            int last = bands.BandOf(rect.Max);
            for (int band = bands.BandOf(rect.Min); band <= last; band++)
            {
                CellRect part = rect;
                part.ClipInsideRect(bands.RectOfBand(band));
                if (part.Area == 0)
                {
                    continue;
                }
                foreach (Section section in SectionsIn(sections, part.ExpandedBy(Reach).ClipInsideRect(bands.RectOfBand(band))))
                {
                    if (LayerOf(section).HasCopies)
                    {
                        MarkDirty(section);
                    }
                }
                for (int floor = band + 1; floor < bands.bandCount; floor++)
                {
                    bool may = AnyMayOverhang(map, bands, part, band, floor);
                    foreach (Section section in SectionsIn(sections, part.MovedBy(0, (floor - band) * bands.Slot)))
                    {
                        if (may || LayerOf(section).HasCopies)
                        {
                            MarkDirty(section);
                        }
                    }
                }
            }
        }

        private static SectionLayer_ABOverhang LayerOf(Section section) =>
            (SectionLayer_ABOverhang)section.GetLayer(typeof(SectionLayer_ABOverhang));

        private static void MarkDirty(Section section) => section.dirtyFlags |= (ulong)ABDefOf.AB_StackedOverhang;

        /// <summary>The sections made so far that <paramref name="r"/> touches.</summary>
        private static IEnumerable<Section> SectionsIn(Section[,] sections, CellRect r)
        {
            for (int x = r.minX / Section.Size; x <= r.maxX / Section.Size; x++)
            {
                for (int z = r.minZ / Section.Size; z <= r.maxZ / Section.Size; z++)
                {
                    if (sections[x, z] != null)
                    {
                        yield return sections[x, z];
                    }
                }
            }
        }
    }

    /// <summary>Section.RegenerateDirtyLayers, which rebuilds the sections of floors out of view,
    /// leaves a layer's Dirty set, so any later change to the section would print its things
    /// again, and that print would dirty the sections beside it: a loop. A print clears it.</summary>
    [HarmonyPatch(typeof(SectionLayer_Things), nameof(SectionLayer_Things.Regenerate))]
    public static class Patch_SectionLayerThings_ABOverhang
    {
        private static void Postfix(SectionLayer_Things __instance, Section ___section)
        {
            if (__instance is SectionLayer_ThingsGeneral)
            {
                __instance.Dirty = false;
                SectionLayer_ABOverhang.SectionPrinted(___section);
            }
        }
    }
}
