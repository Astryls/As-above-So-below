using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// THE LEVEL BELOW'S DRESSING, SEEN FROM ABOVE.
    ///
    /// The see-below renderer prints the ground and the things of the level beneath, but
    /// a platform in space is more than its floor: vanilla draws the gravship hull
    /// plating (<c>SectionLayer_GravshipHull</c>), the truss hanging under every
    /// substructure edge (<c>SectionLayer_SubstructureProps</c>), the props under bridges
    /// (<c>SectionLayer_BridgeProps</c>, in its space variant on an orbital map) and the
    /// rounded platform and asteroid edges (<c>SectionLayer_TerrainEdges</c>) in their own
    /// section layers, and VGE2 adds an armour hull of its own. None of that exists in the
    /// band above, so from the sky level a ship was a bare deck with its edges sawn off
    /// and an orbital platform lost its underside (the "scaffold isn't visible" and
    /// "platform lower areas aren't visible" reports).
    ///
    /// Rather than re-implement five layers, this runs THE LAYERS THEMSELVES against the
    /// level below and copies what they emit one band up. A <see cref="Section"/> is
    /// nothing but a bottom-left corner and a map: every one of those layers reads
    /// <c>section.CellRect</c> and the map's grids and touches nothing else. So an
    /// uninitialised Section whose <c>botLeft</c> is this section's corner minus the
    /// descent is a perfectly good stand-in - it is never registered with the map drawer,
    /// never drawn, and has no layer list of its own. The wanted layer types are
    /// instantiated on it by name, regenerated, and their sub-meshes are copied into the
    /// see-below layer's own sub-meshes with the descent added to z.
    ///
    /// ⚠ PER-QUAD VISIBILITY. Every one of these layers emits four verts and two
    /// triangles per piece, so each piece is tested on its own: the column above its
    /// centre must actually SHOW the level it came from (a piece under a rooftop, or
    /// under a level that is itself opaque, is not copied). A sub-mesh that does not
    /// have that quad layout is copied whole.
    ///
    /// ⚠ MASK MATERIALS ARE NOT COPIED. The hull layers emit extra copies of each piece
    /// in the gravship-mask and indoor-mask shaders for the capture camera and the roof
    /// darkening; those describe the level BELOW's masks and must not be stamped onto
    /// the level above.
    ///
    /// ⚠ THE PROXY LAYERS OWN UNITY MESHES, AND UNITY MAY TAKE THEM AWAY. GetSubMesh
    /// allocates one per material and their Regenerate uploads to it; the upload is
    /// cleared straight after copying. Run #1 of build 0008 caught the trap: the caches
    /// were ConditionalWeakTables, whose entries live in ephemerons that Unity's
    /// unused-asset sweep (Resources.UnloadUnusedAssets, which the autosaver runs) does
    /// not follow, so every proxy mesh was unloaded while its managed wrapper stayed, and
    /// the next Regenerate died inside Mesh.Clear with a native NullReferenceException
    /// whose Message is empty. Two guards now: the caches are ordinary dictionaries, so
    /// the meshes are reachable the way a real section's are; and every sub-mesh whose
    /// mesh has gone fake-null is given a fresh one before the layer regenerates, so
    /// whatever destroys one costs a re-upload rather than a dead layer. Entries are
    /// dropped per map in <see cref="ReleaseAll"/>, which also destroys the meshes.
    /// </summary>
    internal static class ABBelowForeignLayers
    {
        /// <summary>Layer types reproduced from the level below, by simple name: vanilla's
        /// platform and ship dressing plus VGE2's armour hull. Resolved once; a name with
        /// no type on this install is simply absent.</summary>
        private static readonly string[] WantedTypeNames =
        {
            "SectionLayer_SubstructureProps",
            "SectionLayer_GravshipHull",
            "SectionLayer_BridgeProps",
            "SectionLayer_TerrainEdges",
            "SectionLayer_GravshipArmorHull",
        };

        private static Type[] wantedTypes;

        private static bool typesResolved;

        private static AccessTools.FieldRef<Section, Map> sectionMap;

        private static bool sectionMapResolved;

        private sealed class Proxy
        {
            public int drop;

            public SectionLayer[] layers;
        }

        private sealed class Owner
        {
            public Map map;

            public readonly List<Proxy> proxies = new List<Proxy>();
        }

        // Strong on purpose; see the class comment. Both are pruned per map in ReleaseAll.
        private static readonly Dictionary<Section, Owner> owners = new Dictionary<Section, Owner>();

        private static readonly Dictionary<Map, List<Mesh>> meshesByMap = new Dictionary<Map, List<Mesh>>();

        internal static int proxiesBuilt;

        internal static int piecesCopied;

        private static Type[] Types()
        {
            if (typesResolved)
            {
                return wantedTypes;
            }
            typesResolved = true;
            List<Type> found = new List<Type>();
            try
            {
                foreach (Type t in typeof(SectionLayer).AllSubclassesNonAbstract())
                {
                    if (Array.IndexOf(WantedTypeNames, t.Name) >= 0
                        && t.GetConstructor(new[] { typeof(Section) }) != null)
                    {
                        found.Add(t);
                    }
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: could not enumerate section layers for the"
                    + " see-below dressing (" + e.Message + ").", 0x2B10C1);
            }
            wantedTypes = found.ToArray();
            return wantedTypes;
        }

        private static AccessTools.FieldRef<Section, Map> SectionMap
        {
            get
            {
                if (!sectionMapResolved)
                {
                    sectionMapResolved = true;
                    try
                    {
                        sectionMap = AccessTools.FieldRefAccess<Section, Map>("map");
                    }
                    catch (Exception e)
                    {
                        Log.WarningOnce(ABLog.Tag + " V2: Section.map not found (" + e.Message
                            + "); the level below is drawn without its hull and props.", 0x2B10C2);
                        sectionMap = null;
                    }
                }
                return sectionMap;
            }
        }

        /// <summary>Run the wanted layers against the level(s) below this section and copy
        /// their output into <paramref name="into"/>. Returns true when anything was
        /// added, so the caller knows to finalize.</summary>
        internal static bool Emit(SectionLayer into, Map map, ABBandMap bands, Section section,
            HashSet<int> drops)
        {
            if (into == null || map == null || bands == null || section == null
                || drops == null || drops.Count == 0 || !ABGuard.On(ABGuard.Rendering))
            {
                return false;
            }
            Type[] types = Types();
            if (types.Length == 0 || SectionMap == null)
            {
                return false;
            }
            bool added = false;
            try
            {
                if (!owners.TryGetValue(section, out Owner owner))
                {
                    owner = new Owner { map = map };
                    owners[section] = owner;
                }
                if (!ReferenceEquals(owner.map, map))
                {
                    owner.map = map;
                    owner.proxies.Clear();
                }
                foreach (int drop in drops)
                {
                    if (drop <= 0)
                    {
                        continue;
                    }
                    Proxy proxy = null;
                    for (int i = 0; i < owner.proxies.Count; i++)
                    {
                        if (owner.proxies[i].drop == drop)
                        {
                            proxy = owner.proxies[i];
                            break;
                        }
                    }
                    if (proxy == null)
                    {
                        proxy = Make(map, section, drop, types);
                        if (proxy == null)
                        {
                            continue;
                        }
                        owner.proxies.Add(proxy);
                    }
                    for (int i = 0; i < proxy.layers.Length; i++)
                    {
                        SectionLayer layer = proxy.layers[i];
                        if (layer == null)
                        {
                            continue;
                        }
                        try
                        {
                            if (!layer.Visible)
                            {
                                continue;
                            }
                            Revive(map, layer);
                            layer.Regenerate();
                        }
                        catch (Exception e)
                        {
                            // One foreign layer failing must not take the whole below view
                            // with it; report once per type, WITH the type and the top of
                            // the stack (the first report carried an empty Message and said
                            // nothing), and carry on with the rest.
                            Log.WarningOnce(ABLog.Tag + " V2: " + layer.GetType().Name
                                + " threw while drawing the level below; that dressing is"
                                + " skipped.\n" + Describe(e), layer.GetType().Name.GetHashCode());
                            proxy.layers[i] = null;
                            continue;
                        }
                        List<LayerSubMesh> subs = layer.subMeshes;
                        for (int s = 0; s < subs.Count; s++)
                        {
                            LayerSubMesh sm = subs[s];
                            Remember(map, sm);
                            if (sm.verts.Count == 0 || sm.material == null || IsMask(sm.material))
                            {
                                continue;
                            }
                            added |= Copy(into, map, bands, sm, drop);
                            // The proxy's own upload is never drawn; drop the GPU copy now
                            // rather than holding one per material per section per map.
                            if (sm.mesh != null)
                            {
                                sm.mesh.Clear();
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "V2 see-below dressing layers");
            }
            return added;
        }

        /// <summary>Type, message and the first few frames; a bare Message can be empty.</summary>
        private static string Describe(Exception e)
        {
            if (e == null)
            {
                return "(null exception)";
            }
            string text = e.GetType().FullName + ": " + e.Message;
            string stack = e.StackTrace ?? string.Empty;
            if (stack.Length > 900)
            {
                stack = stack.Substring(0, 900) + " ...";
            }
            if (e.InnerException != null)
            {
                text += " <- " + e.InnerException.GetType().FullName + ": " + e.InnerException.Message;
            }
            return text + "\n" + stack;
        }

        private static Proxy Make(Map map, Section section, int drop, Type[] types)
        {
            Section proxySection;
            try
            {
                proxySection = (Section)FormatterServices.GetUninitializedObject(typeof(Section));
                proxySection.botLeft = new IntVec3(section.botLeft.x, 0, section.botLeft.z - drop);
                SectionMap(proxySection) = map;
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: could not build a proxy section (" + e.Message
                    + "); the level below is drawn without its hull and props.", 0x2B10C3);
                return null;
            }
            SectionLayer[] layers = new SectionLayer[types.Length];
            int made = 0;
            for (int i = 0; i < types.Length; i++)
            {
                try
                {
                    layers[i] = (SectionLayer)Activator.CreateInstance(types[i], proxySection);
                    made++;
                }
                catch (Exception e)
                {
                    Log.WarningOnce(ABLog.Tag + " V2: " + types[i].Name + " could not be built on a"
                        + " proxy section (" + e.Message + "); that dressing is skipped below.",
                        types[i].Name.GetHashCode() ^ 0x5A5A);
                    layers[i] = null;
                }
            }
            if (made == 0)
            {
                return null;
            }
            proxiesBuilt++;
            return new Proxy { drop = drop, layers = layers };
        }

        private static bool IsMask(Material m)
        {
            Shader shader = m.shader;
            if (shader == null)
            {
                return false;
            }
            return shader == ShaderDatabase.GravshipMaskMasked
                || shader == ShaderDatabase.IndoorMaskMasked;
        }

        /// <summary>A sub-mesh whose Unity mesh has been destroyed or unloaded underneath
        /// it (fake-null) gets a fresh one, so the layer's own FinalizeMesh cannot die on
        /// it. Cheap: one fake-null check per sub-mesh per regenerate.</summary>
        private static void Revive(Map map, SectionLayer layer)
        {
            List<LayerSubMesh> subs = layer.subMeshes;
            for (int i = 0; i < subs.Count; i++)
            {
                LayerSubMesh sm = subs[i];
                if (sm.mesh == null)
                {
                    sm.mesh = new Mesh();
                    sm.finalized = false;
                    Remember(map, sm);
                }
            }
        }

        private static void Remember(Map map, LayerSubMesh sm)
        {
            if (sm?.mesh == null)
            {
                return;
            }
            if (!meshesByMap.TryGetValue(map, out List<Mesh> list))
            {
                list = new List<Mesh>();
                meshesByMap[map] = list;
            }
            if (!list.Contains(sm.mesh))
            {
                list.Add(sm.mesh);
            }
        }

        /// <summary>Drop every proxy this map owns and destroy the Unity meshes they
        /// allocated. Called from the band component when the map is removed.</summary>
        internal static void ReleaseAll(Map map)
        {
            if (map == null)
            {
                return;
            }
            List<Section> dead = null;
            foreach (KeyValuePair<Section, Owner> pair in owners)
            {
                if (ReferenceEquals(pair.Value.map, map))
                {
                    (dead ?? (dead = new List<Section>())).Add(pair.Key);
                }
            }
            if (dead != null)
            {
                for (int i = 0; i < dead.Count; i++)
                {
                    owners.Remove(dead[i]);
                }
            }
            if (!meshesByMap.TryGetValue(map, out List<Mesh> list))
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] != null)
                {
                    UnityEngine.Object.Destroy(list[i]);
                }
            }
            list.Clear();
            meshesByMap.Remove(map);
        }

        /// <summary>Copy one foreign sub-mesh into the owner, translated up by
        /// <paramref name="drop"/>, piece by piece where the layout allows it.</summary>
        private static bool Copy(SectionLayer into, Map map, ABBandMap bands, LayerSubMesh sm,
            int drop)
        {
            LayerSubMesh mine = into.GetSubMesh(sm.material);
            if (mine == null)
            {
                return false;
            }
            int vcount = sm.verts.Count;
            bool srcColors = sm.colors.Count == vcount;
            bool srcUvs = sm.uvs.Count == vcount;
            // Two sources sharing one material may disagree on whether they carry colours
            // or uvs, and Unity refuses a mesh whose colour or uv count is neither zero
            // nor the vertex count. Once either list is in use on the owner it is kept
            // full: earlier verts are padded, later verts get a neutral value.
            bool useColors = srcColors || mine.colors.Count > 0;
            bool useUvs = srcUvs || mine.uvs.Count > 0;
            Pad(mine, useColors, useUvs);
            bool quads = vcount % 4 == 0 && sm.tris.Count == vcount / 4 * 6;
            Vector3 lift = new Vector3(0f, 0f, drop);
            bool added = false;

            if (!quads)
            {
                int n = mine.verts.Count;
                for (int i = 0; i < vcount; i++)
                {
                    AddVert(mine, sm, i, lift, useColors, srcColors, useUvs, srcUvs);
                }
                for (int t = 0; t < sm.tris.Count; t++)
                {
                    mine.tris.Add(sm.tris[t] + n);
                }
                return vcount > 0;
            }

            for (int q = 0; q < vcount; q += 4)
            {
                Vector3 centre = (sm.verts[q] + sm.verts[q + 1] + sm.verts[q + 2] + sm.verts[q + 3]) * 0.25f;
                IntVec3 belowCell = new IntVec3(Mathf.FloorToInt(centre.x), 0, Mathf.FloorToInt(centre.z));
                IntVec3 above = new IntVec3(belowCell.x, 0, belowCell.z + drop);
                if (!belowCell.InBounds(map) || !above.InBounds(map)
                    || !ABBands.TryResolveVisibleFrom(map, bands, above, false, out IntVec3 seen, out _)
                    || bands.BandOf(seen) != bands.BandOf(belowCell))
                {
                    continue; // this column does not show the level the piece belongs to
                }
                int n = mine.verts.Count;
                for (int i = 0; i < 4; i++)
                {
                    AddVert(mine, sm, q + i, lift, useColors, srcColors, useUvs, srcUvs);
                }
                int triBase = q / 4 * 6;
                for (int t = 0; t < 6; t++)
                {
                    mine.tris.Add(sm.tris[triBase + t] - q + n);
                }
                added = true;
                piecesCopied++;
            }
            return added;
        }

        private static readonly Color32 White = new Color32(255, 255, 255, 255);

        private static void AddVert(LayerSubMesh mine, LayerSubMesh sm, int i, Vector3 lift,
            bool useColors, bool srcColors, bool useUvs, bool srcUvs)
        {
            mine.verts.Add(sm.verts[i] + lift);
            if (useColors)
            {
                mine.colors.Add(srcColors ? sm.colors[i] : White);
            }
            if (useUvs)
            {
                mine.uvs.Add(srcUvs ? sm.uvs[i] : Vector3.zero);
            }
        }

        /// <summary>Bring the owner's colour and uv lists up to its vertex count when they
        /// are in use, so every vertex added from here on keeps them full.</summary>
        private static void Pad(LayerSubMesh mine, bool useColors, bool useUvs)
        {
            int have = mine.verts.Count;
            if (useColors)
            {
                while (mine.colors.Count < have) mine.colors.Add(White);
            }
            if (useUvs)
            {
                while (mine.uvs.Count < have) mine.uvs.Add(Vector3.zero);
            }
        }
    }
}
