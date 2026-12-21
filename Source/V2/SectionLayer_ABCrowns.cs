using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Tree crowns over the edge of a floor. A tree on the floor below, standing under an
    /// opening, is drawn into that floor's image, so the part of its crown that reaches over
    /// this floor's edge is hidden under this floor's ground. This layer prints the tree again,
    /// with vanilla's own Plant.Print, moved up into this floor and dimmed as the floor below
    /// is (ABStacked.TintPerLevel), so the crown hangs over the edge.
    ///
    /// Only plants larger than a cell (drawn size over <see cref="MinSize"/>) whose crown
    /// reaches a solid cell of this floor; their sun shadow is left to the floor below.
    /// Rebuilt when this floor's terrain changes or the rim signal sends AB_StackedCrown up
    /// from a plant change below. Stacked rendering only.
    /// </summary>
    public class SectionLayer_ABCrowns : SectionLayer
    {
        private const float MinSize = 1.05f;

        private readonly List<int> vertsBefore = new List<int>();

        private static readonly Dictionary<Material, Material> dimmed = new Dictionary<Material, Material>();

        private static float dimmedTint = -1f;

        public SectionLayer_ABCrowns(Section section) : base(section)
        {
            relevantChangeTypes = (ulong)MapMeshFlagDefOf.Terrain | (ulong)ABDefOf.AB_StackedRim | (ulong)ABDefOf.AB_StackedCrown;
        }

        private static bool Enabled => ABStacked.On && (ABMod.Settings?.crownsOverEdges ?? true);

        public override bool Visible => Enabled;

        public override void Regenerate()
        {
            ClearSubMeshes(MeshParts.All);
            if (!Enabled || !ABStackedWaylith.Check())
            {
                return;
            }
            Map map = section.map;
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                bool printed = false;
                foreach (IntVec3 cell in section.CellRect)
                {
                    int band = bands.BandOf(cell);
                    if (band <= 0 || !ABRoofEdge.DropAt(map, bands, cell))
                    {
                        continue;
                    }
                    IntVec3 below = bands.Translate(cell, band - 1);
                    if (!below.InBounds(map) || map.fogGrid.IsFogged(below))
                    {
                        continue;
                    }
                    Plant plant = below.GetPlant(map);
                    if (plant == null || plant.def.graphicData == null || plant.def.plant == null)
                    {
                        continue;
                    }
                    float size = plant.def.graphicData.drawSize.x * plant.def.plant.visualSizeRange.LerpThroughRange(plant.Growth);
                    if (size <= MinSize || !CrownMeetsFloor(map, bands, cell, size))
                    {
                        continue;
                    }
                    // Plant.Print is vanilla's, and other mods patch it and subclass Plant: one
                    // plant that cannot print loses its crown, not the whole of stacked rendering.
                    try
                    {
                        PrintRaised(plant, cell.z - below.z);
                        printed = true;
                    }
                    catch (Exception e)
                    {
                        Log.ErrorOnce(ABLog.Tag + " Tree crown: " + plant.def.defName + " could not be printed over the edge above; its crown stays under the floor. " + e,
                            plant.def.shortHash ^ 0x2C70);
                    }
                }
                if (printed)
                {
                    Dim();
                    FinalizeMesh(MeshParts.All);
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "tree crown layer");
            }
        }

        /// <summary>Whether a crown of <paramref name="size"/> centred on <paramref name="cell"/>
        /// covers part of a solid cell of this floor, where the floor below's image is hidden.</summary>
        private static bool CrownMeetsFloor(Map map, ABBandMap bands, IntVec3 cell, float size)
        {
            int reach = Mathf.CeilToInt(size * 0.5f - 0.5f);
            int band = bands.BandOf(cell);
            for (int dx = -reach; dx <= reach; dx++)
            {
                for (int dz = -reach; dz <= reach; dz++)
                {
                    IntVec3 n = new IntVec3(cell.x + dx, 0, cell.z + dz);
                    if (n.InBounds(map) && !bands.InGutter(n) && bands.BandOf(n) == band
                        && !ABBands.ShowsBelow(map.terrainGrid.TerrainAt(n)))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Vanilla's print of the plant, then every vertex it added moved
        /// <paramref name="dz"/> cells north, into this floor.</summary>
        private void PrintRaised(Plant plant, int dz)
        {
            vertsBefore.Clear();
            for (int i = 0; i < subMeshes.Count; i++)
            {
                vertsBefore.Add(subMeshes[i].verts.Count);
            }
            plant.Print(this);
            for (int i = 0; i < subMeshes.Count; i++)
            {
                List<Vector3> verts = subMeshes[i].verts;
                for (int v = i < vertsBefore.Count ? vertsBefore[i] : 0; v < verts.Count; v++)
                {
                    Vector3 p = verts[v];
                    p.z += dz;
                    verts[v] = p;
                }
            }
        }

        /// <summary>
        /// Moves each printed submesh onto a dimmed copy of its material, and drops the sun
        /// shadow. The originals stay in the list, empty: GetSubMesh finds submeshes by
        /// material, so swapping a submesh's material in place would make a new one on every
        /// rebuild.
        /// </summary>
        private void Dim()
        {
            float tint = ABStacked.TintPerLevel;
            if (tint != dimmedTint)
            {
                foreach (Material old in dimmed.Values)
                {
                    UnityEngine.Object.Destroy(old);
                }
                dimmed.Clear();
                dimmedTint = tint;
            }
            int count = subMeshes.Count;
            for (int i = 0; i < count; i++)
            {
                LayerSubMesh source = subMeshes[i];
                if (source.verts.Count == 0 || dimmed.ContainsValue(source.material))
                {
                    continue;
                }
                if (source.material == MatBases.SunShadowFade)
                {
                    source.Clear(MeshParts.All);
                    continue;
                }
                if (!dimmed.TryGetValue(source.material, out Material copy))
                {
                    copy = new Material(source.material) { name = source.material.name + " (AB crown)" };
                    copy.color = source.material.color * new Color(tint, tint, tint, 1f);
                    dimmed[source.material] = copy;
                }
                LayerSubMesh target = GetSubMesh(copy);
                int offset = target.verts.Count;
                target.verts.AddRange(source.verts);
                target.uvs.AddRange(source.uvs);
                target.colors.AddRange(source.colors);
                target.uvsChannelTwo.AddRange(source.uvsChannelTwo);
                for (int t = 0; t < source.tris.Count; t++)
                {
                    target.tris.Add(source.tris[t] + offset);
                }
                source.Clear(MeshParts.All);
            }
        }
    }
}
