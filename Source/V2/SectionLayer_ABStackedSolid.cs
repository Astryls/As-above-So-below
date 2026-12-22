using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Stacked rendering's coverage for solid cells. Floors are layered by the alpha their
    /// draws leave, and terrain drawn with blending off writes whatever alpha its texture and
    /// colour give, which can be under 1. This layer sets the alpha to 1 over every cell that
    /// does not show the floor below, and leaves the colour alone (AB_StackedSolid). Gutter
    /// cells and cells whose terrain shows the floor below (ABStacked.ShowsLowerFloor) get nothing,
    /// so what overhangs them keeps its own coverage. Nor do the cells the mountain cap clears
    /// under its atlas edge tiles (SectionLayer_ABMountainCap.IsAtlasRimCell): their tiles'
    /// corners show the floor below. Natural rock walls keep coverage only on the
    /// portions the rock root fill leaves opaque. A roof edge (ABRoofEdge) keeps coverage
    /// only on the rooftop it leaves (ABRoofEdge.RoofLeft).
    ///
    /// One quad per run of solid cells in a row. Built from this floor only.
    /// </summary>
    public class SectionLayer_ABStackedSolid : SectionLayer
    {
        public SectionLayer_ABStackedSolid(Section section) : base(section)
        {
            relevantChangeTypes = (ulong)MapMeshFlagDefOf.Terrain | (ulong)MapMeshFlagDefOf.Buildings
                | (ulong)MapMeshFlagDefOf.FogOfWar | (ulong)ABDefOf.AB_StackedRim | (ulong)ABDefOf.AB_StackedRoofEdge;
        }

        public override bool Visible => ABStacked.On;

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
                LayerSubMesh sub = null;
                float y = AltitudeLayer.Floor.AltitudeFor();
                for (int z = rect.minZ; z <= rect.maxZ; z++)
                {
                    int start = -1;
                    for (int x = rect.minX; x <= rect.maxX + 1; x++)
                    {
                        bool solid = false;
                        byte cleared = 0;
                        if (x <= rect.maxX)
                        {
                            IntVec3 c = new IntVec3(x, 0, z);
                            solid = !bands.InGutter(c) && !ABStacked.ShowsLowerFloor(grid.TerrainAt(c))
                                && !SectionLayer_ABMountainCap.IsAtlasRimCell(map, bands, c);
                            if (solid && ABRoofEdge.TryEdge(map, bands, c, out int edgeDrops))
                            {
                                solid = false;
                                ABRoofEdge.RoofParts roof = ABRoofEdge.RoofLeft(map, bands, c, edgeDrops);
                                if (roof.Any)
                                {
                                    sub ??= GetSubMesh(ABStacked.SolidMat);
                                    AddPart(sub, x, z, roof.south, y);
                                    AddPart(sub, x, z, roof.middle, y);
                                    AddPart(sub, x, z, roof.north, y);
                                }
                            }
                            if (solid && bands.BandOf(c) > bands.surfaceBand)
                                cleared = SectionLayer_ABRockRootFill.ClearedSectors(map, bands, c);
                        }
                        if (cleared != 0 && cleared != SectionLayer_ABRockRootFill.AllSectors)
                        {
                            sub ??= GetSubMesh(ABStacked.SolidMat);
                            SectionLayer_ABRockRootFill.AddSectors(sub, new IntVec3(x, 0, z), y,
                                (byte)(SectionLayer_ABRockRootFill.AllSectors ^ cleared));
                        }
                        if (solid && cleared == 0)
                        {
                            if (start < 0)
                            {
                                start = x;
                            }
                            continue;
                        }
                        if (start < 0)
                        {
                            continue;
                        }
                        sub = sub ?? GetSubMesh(ABStacked.SolidMat);
                        AddQuad(sub, start, z, x, z + 1, y);
                        start = -1;
                    }
                }
                if (sub != null && sub.verts.Count > 0)
                {
                    FinalizeMesh(MeshParts.Verts | MeshParts.Tris);
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "stacked solid coverage layer");
            }
        }

        private static void AddPart(LayerSubMesh sub, int x, int z, Rect r, float y)
        {
            if (r.height > 0f)
            {
                AddQuad(sub, x + r.xMin, z + r.yMin, x + r.xMax, z + r.yMax, y);
            }
        }

        private static void AddQuad(LayerSubMesh sub, float x0, float z0, float x1, float z1, float y)
        {
            int v = sub.verts.Count;
            sub.verts.Add(new Vector3(x0, y, z0));
            sub.verts.Add(new Vector3(x0, y, z1));
            sub.verts.Add(new Vector3(x1, y, z1));
            sub.verts.Add(new Vector3(x1, y, z0));
            sub.tris.Add(v); sub.tris.Add(v + 1); sub.tris.Add(v + 2);
            sub.tris.Add(v); sub.tris.Add(v + 2); sub.tris.Add(v + 3);
        }
    }
}
