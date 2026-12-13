using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    [HarmonyPatch]
    internal static class ABBandSunShadows
    {
        private const string ShaderName = "AB_BandSunShadow";
        private static Material bandMaterial;

        private static MethodBase TargetMethod() =>
            AccessTools.Method(typeof(MapDrawLayer).Assembly.GetType("Verse.SectionLayer_SunShadows"), "Regenerate");

        private static void Prefix(MapDrawLayer __instance)
        {
            if (bandMaterial == null)
                return;

            // Regenerate looks up its existing submesh by material.
            foreach (LayerSubMesh mesh in __instance.subMeshes)
                if (mesh.material == bandMaterial)
                    mesh.material = MatBases.SunShadow;
        }

        private static void Postfix(MapDrawLayer __instance, Map ___map)
        {
            ABBandMap bands = ABBands.CompOf(___map);
            if (bands == null || !bands.Banded)
                return;

            foreach (LayerSubMesh mesh in __instance.subMeshes)
            {
                if (!mesh.finalized || mesh.material != MatBases.SunShadow)
                    continue;
                if (bandMaterial == null && !Waylith.Rendering.ShaderRegistry.TryResolve(ShaderName, out _))
                    return;
                if (!WriteBandBounds(mesh.verts, mesh.tris, bands.Slot, bands.bandHeight,
                    bands.bandCount, mesh.uvs))
                {
                    Log.WarningOnce("[AASB] Unrecognized sun-shadow mesh layout. Using vanilla sun shadows.", 824610318);
                    continue;
                }

                if (bandMaterial == null)
                    bandMaterial = new Material(DefDatabase<ShaderDef>.GetNamed(ShaderName).Shader);
                SyncColor();
                mesh.mesh.SetUVs(0, mesh.uvs);
                mesh.material = bandMaterial;
            }
        }

        // Each rev893 caster emits a base quad followed by its extrusion edge quads.
        // Edge vertices repeat the base positions, including corners on the next row.
        internal static bool WriteBandBounds(List<Vector3> vertices, List<int> triangles,
            int slot, int height, int count, List<Vector3> bounds)
        {
            bounds.Clear();
            if (slot <= 0 || height <= 0 || height > slot || count < 2 || triangles.Count % 6 != 0)
                return false;

            int vertex = 0;
            int triangle = 0;
            while (triangle < triangles.Count)
            {
                int first = vertex;
                if (first + 4 > vertices.Count ||
                    triangles[triangle] != first || triangles[triangle + 1] != first + 1 ||
                    triangles[triangle + 2] != first + 2 || triangles[triangle + 3] != first ||
                    triangles[triangle + 4] != first + 2 || triangles[triangle + 5] != first + 3)
                    return false;

                vertex += 4;
                triangle += 6;
                while (triangle < triangles.Count && triangles[triangle] < vertex)
                {
                    if (vertex + 2 > vertices.Count)
                        return false;
                    for (int i = triangle; i < triangle + 6; i++)
                        if (triangles[i] < first || triangles[i] >= vertex + 2)
                            return false;

                    vertex += 2;
                    triangle += 6;
                }

                int band = Mathf.Clamp((int)vertices[first].z / slot, 0, count - 1);
                // Keep casts into adjacent gutters. Stop at the next playable floor.
                float minZ = band == 0 ? float.MinValue : (band - 1) * slot + height;
                float maxZ = band == count - 1 ? float.MaxValue : (band + 1) * slot;
                Vector3 range = new Vector3(minZ, maxZ, 0f);
                for (int i = first; i < vertex; i++)
                    bounds.Add(range);
            }
            return vertex == vertices.Count;
        }

        internal static void SyncColor()
        {
            if (bandMaterial != null)
            {
                Color color = MatBases.SunShadow.color;
                if (!bandMaterial.color.Equals(color))
                    bandMaterial.color = color;
            }
        }
    }

    [HarmonyPatch(typeof(SkyManager), nameof(SkyManager.SkyManagerUpdate))]
    internal static class ABBandSunShadowColor
    {
        private static void Postfix() => ABBandSunShadows.SyncColor();
    }
}
