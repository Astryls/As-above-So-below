using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// The band curtain: an opaque backdrop over everything outside the current band.
    ///
    /// ON A SPACE MAP THE CURTAIN HIDES WITHOUT PAINTING. See <see cref="DepthCurtain"/>.
    ///
    /// WHY IT EXISTS. Patch_CameraDriver_ABClipViewToBand stops the other bands DRAWING,
    /// which is the correct half - but RimWorld's map camera does not clear to a background
    /// colour. It relies on the map mesh covering the screen, so any region where nothing is
    /// drawn is never written to and shows undefined GPU memory: flat blocks of arbitrary
    /// colour (observed as a full-screen red field with a blue rectangle in it). That is why
    /// the symptom looked like a shader or texture fault and was neither - `AB2: shader
    /// report` came back clean on every material this mod draws with, because nothing was
    /// drawing wrongly. Nothing was drawing at all.
    ///
    /// WHY IT USES THE ENGINE'S OWN MATERIAL. RimWorld already paints the area outside the
    /// map with MapEdgeClipDrawer, and the curtain sits directly against it, so any
    /// difference reads as a seam. Two attempts at hardcoding a colour both failed:
    ///
    ///   1. Color.black - visibly darker than the engine backdrop.
    ///   2. #1e1e1e in a plain solid-colour material - still wrong, because vanilla's clip
    ///      material is `new Color(0.1f, 0.1f, 0.1f)` as FLOATS. A float colour and a
    ///      Color32 are not interchangeable: the conversion depends on the project's colour
    ///      space, so 0.1f does not land on 25/255 on screen. Matching it by eye is chasing
    ///      a moving target.
    ///
    /// So the curtain now draws with `map.MapEdgeMaterial` - the exact material vanilla
    /// uses. It matches by construction in any colour space, and it inherits the variants
    /// for free: the Metal Hell material under Anomaly, a WorldObjectDef override, or a
    /// generator's custom clipper shader and texture. The MaterialPropertyBlock mirrors
    /// MapEdgeClipDrawer.DrawClippers, because a textured clipper tiles from
    /// MainTextureScale/MainTextureOffset and would sample wrongly without it.
    /// </summary>
    /// <remarks>
    /// [StaticConstructorOnStartup] is required, not decorative: RimWorld's startup
    /// reflection scan flags any type holding a static Unity asset field (here the
    /// MaterialPropertyBlock, same rule as Texture2D/Material) and warns "probably needs a
    /// StaticConstructorOnStartup attribute ... All assets must be loaded in the main
    /// thread". The attribute alone silences it and grants permission to run the static
    /// initialisers on the main thread during startup; no static constructor is needed.
    /// </remarks>
    [StaticConstructorOnStartup]
    public static class ABBandCurtain
    {
        /// <summary>How far past the map the curtain extends. The camera can be zoomed out
        /// far enough to show space beyond the map bounds, and that space has exactly the
        /// same undefined-framebuffer problem. Matches vanilla's own 500-cell clip size
        /// doubled, so the curtain always outruns the view.</summary>
        private const float Overhang = 1000f;

        /// <summary>The same altitude vanilla's clippers use, so the curtain and the map-edge
        /// clip sort identically instead of one tinting the other. An earlier version sat at
        /// MetaOverlays with a forced render queue, which was solving the wrong problem:
        /// altitude is NOT draw order (queue decides, altitude only breaks ties within a
        /// queue), and once the material is vanilla's the whole question disappears.</summary>
        private static readonly float Altitude = AltitudeLayer.WorldClipper.AltitudeFor();

        private static readonly MaterialPropertyBlock PropertyBlock = new MaterialPropertyBlock();

        /// <summary>
        /// THE SPACE-MAP CURTAIN WRITES DEPTH AND NO COLOUR.
        ///
        /// A space map has the planet rendered behind it, so the grey clip material is
        /// wrong there (it painted a block over the planet above and below the level). The
        /// first fix was to draw no curtain at all on those maps, which handed the job to
        /// the view clip alone - and the view clip works per SECTION. A section is 17 cells
        /// and the slot is not a multiple of 17, so the section astride each seam belongs to
        /// both levels, overlaps the clipped view whenever the camera nears the band edge,
        /// and draws all of its content: up to twelve rows of the level ABOVE were visible
        /// from the surface (the enemy ship's stern "positioned on our second layer" in the
        /// orbit report was exactly that - the see-below print of its bottom rows, in band
        /// 1's straddling section, seen from band 0).
        ///
        /// This quad hides those rows the way a wall hides what is behind it: it is drawn
        /// FIRST (render queue 1000, before any map material), writes its depth at the
        /// clipper altitude, and leaves the colour buffer untouched (blend Zero/One). Every
        /// map shader depth-tests (on 1.7 with the engine's fixed GreaterOrEqual, reverse Z)
        /// and sits at a lower altitude, so
        /// every fragment they would put in the curtain's region is rejected and the
        /// planet the world camera composites behind the map stays exactly as it was.
        /// Silhouettes and MetaOverlays are ABOVE the clipper altitude and still draw,
        /// which is the same rule vanilla's own clippers apply, and the skyfaller relay
        /// (Silhouettes altitude) keeps drawing over the curtain as before.
        ///
        /// On 1.7 (Waylith) there is no <c>Hidden/Internal-Colored</c>: Shader.Find only
        /// resolves ShaderDefs, and the Unity state properties (_SrcBlend, _ZWrite, _ZTest,
        /// _Cull) are read by nothing. Waylith's MaterialBindingCache.ResolvePipelineState
        /// reads its own five instead: _BlendSrc/_BlendDst (Unity BlendMode numbering),
        /// _ZWriteMode, _CullMode, and _ZTestMode, all through TryGetFloat, which skips an
        /// Int-typed property: SetInt is silently ignored, so these must be SetFloat.
        /// _ZTestMode is a plain on/off where 0 and 8
        /// (Always) mean OFF. Vulkan writes no depth with the test off, so the curtain asks
        /// for the test ON (4): its compare is the engine's fixed GreaterOrEqual (reverse Z),
        /// and drawn first at the clipper altitude it passes against the cleared buffer
        /// exactly as ZTest Always did. The shader is the game's own SolidColor ShaderDef.
        /// Resolved once; a failure (null) draws no curtain on space maps and says so once
        /// under verbose.
        /// </summary>
        private static Material DepthCurtain
        {
            get
            {
                if (depthCurtainResolved)
                {
                    return depthCurtain;
                }
                depthCurtainResolved = true;
                try
                {
                    Shader shader = ShaderDatabase.SolidColor;
                    if (shader == null)
                    {
                        ABLog.Dev("V2 band curtain: ShaderDatabase.SolidColor is null;"
                            + " space maps keep the clip-only curtain.");
                        return null;
                    }
                    Material m = new Material(shader)
                    {
                        hideFlags = HideFlags.HideAndDontSave,
                        renderQueue = 1000, // Background: ahead of every map material
                    };
                    m.SetFloat("_BlendSrc", 0f); // Zero
                    m.SetFloat("_BlendDst", 1f); // One: colour and alpha left as they were
                    m.SetFloat("_CullMode", 0f);
                    m.SetFloat("_ZWriteMode", 1f);
                    m.SetFloat("_ZTestMode", 4f);
                    depthCurtain = m;
                }
                catch (Exception e)
                {
                    ABLog.Dev("V2 band curtain: depth material failed (" + e.Message
                        + "); space maps keep the clip-only curtain.");
                    depthCurtain = null;
                }
                return depthCurtain;
            }
        }

        private static Material depthCurtain;

        private static bool depthCurtainResolved;

        /// <summary>
        /// THE DEPTH CURTAIN TAKES VANILLA'S EXTERIOR STAMP WITH IT, SO THE CURTAIN PUTS IT BACK.
        ///
        /// On a space map vanilla draws <c>MapDrawLayer_ExteriorLightingOverlay</c> past the
        /// map edge - a LightOverlay quad with vertex colour (0,0,0,0) plus a ShadowMask
        /// quad - for one reason: the planet OUTSIDE the map must darken with the sky in
        /// step with the planet INSIDE it, or the map edge shows as a hard line every hour
        /// but noon. It sits at the lighting altitude, which is BELOW the clipper altitude
        /// this curtain writes depth at, so every fragment of it inside the curtained region
        /// is depth-rejected. The level and the exterior beside it then dimmed with the sky
        /// while the strip above and below the level stayed at full brightness: the
        /// rectangle in the orbit report, which came and went with the hour and ignored
        /// every lighting bisect, because it was never the lighting layer's doing.
        ///
        /// So the curtain re-stamps what it hid, at its own altitude plus one increment so
        /// it survives its own depth write, with vanilla's materials and vanilla's
        /// all-transparent vertex colour, on vanilla's own render layer (GravshipExclude,
        /// so the gravship capture camera ignores it exactly as it ignores vanilla's).
        /// </summary>
        private static readonly int ExteriorRenderLayer = LayerMask.NameToLayer("GravshipExclude");

        private static readonly float StampAltitude = AltitudeLayer.WorldClipper.AltitudeFor()
            + Altitudes.AltInc;

        /// <summary>A unit quad whose vertex colours are all (0,0,0,0) - the colour vanilla
        /// writes into its exterior overlay. MeshPool's planes are white-vertexed, which is
        /// a different picture through the same material.</summary>
        private static Mesh ZeroColourQuad
        {
            get
            {
                if (zeroColourQuad != null)
                {
                    return zeroColourQuad;
                }
                Mesh m = new Mesh { name = "AB_ExteriorStamp" };
                m.SetVertices(new System.Collections.Generic.List<Vector3>
                {
                    new Vector3(-0.5f, 0f, -0.5f),
                    new Vector3(-0.5f, 0f, 0.5f),
                    new Vector3(0.5f, 0f, 0.5f),
                    new Vector3(0.5f, 0f, -0.5f),
                });
                m.SetTriangles(new System.Collections.Generic.List<int> { 0, 1, 2, 0, 2, 3 }, 0);
                Color32 clear = new Color32(0, 0, 0, 0);
                m.SetColors(new System.Collections.Generic.List<Color32> { clear, clear, clear, clear });
                m.UploadMeshData(markNoLongerReadable: false);
                zeroColourQuad = m;
                return zeroColourQuad;
            }
        }

        private static Mesh zeroColourQuad;

        /// <summary>Dev bisect: draw no curtain at all on space maps (the pre-depth-curtain
        /// behaviour), to tell the curtain's effect apart from everything else.</summary>
        internal static bool SpaceCurtainOff;

        public static void Draw(Map map)
        {
            // Own switch, NOT the shared Rendering one (§46): any cosmetic layer tripping
            // Rendering used to kill the curtain with it, and a dead curtain means the
            // neighbouring band's straddling sections show through as clickable ghosts.
            if (map == null || !ABGuard.On(ABGuard.Curtain))
            {
                return;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return;
            }
            // NO PAINT OVER A REAL BACKGROUND. A space map (disableMapClippers) has the
            // planet rendered behind it by the world camera, so the region past a band
            // edge is not undefined memory - it is the planet, exactly what vanilla shows
            // past the map edge on an orbital map. Painting the clip material there put a
            // grey block over the planet above and below the level (the orbit report), so
            // those maps get the depth-only curtain instead: same quads, no colour. See
            // DepthCurtain and ABSpaceBackdrop.
            bool backdrop = ABSpaceBackdrop.HasWorldBackdrop(map);
            if (backdrop && SpaceCurtainOff)
            {
                return;
            }
            Material mat = backdrop ? DepthCurtain : map.MapEdgeMaterial;
            if (mat == null)
            {
                return;
            }
            // RenderBand, not CurrentBand: while a Progress Renderer capture is in flight
            // the curtain must spare the level being photographed, or the image is a sheet
            // of clip material. The camera clamp deliberately does NOT follow this.
            CellRect band = bands.RectOfBand(ABBandView.RenderBand(map));

            float centreX = map.Size.x * 0.5f;
            float width = map.Size.x + Overhang * 2f;

            // Below the band: from far under the map up to the band's bottom edge.
            DrawQuad(mat, centreX, width, -Overhang, band.minZ);

            // Above the band. CellRect.maxZ is INCLUSIVE, so the band occupies world z up
            // to maxZ + 1 - starting the quad at maxZ would shave the band's top row.
            DrawQuad(mat, centreX, width, band.maxZ + 1, map.Size.z + Overhang);

            if (backdrop)
            {
                // Re-stamp what the depth quads just hid. See ExteriorRenderLayer.
                DrawExteriorStamp(centreX, width, -Overhang, band.minZ);
                DrawExteriorStamp(centreX, width, band.maxZ + 1, map.Size.z + Overhang);
            }
        }

        private static void DrawExteriorStamp(float centreX, float width, float bottom, float top)
        {
            float height = top - bottom;
            if (height <= 0f)
            {
                return;
            }
            Mesh quad = ZeroColourQuad;
            if (quad == null)
            {
                return;
            }
            Matrix4x4 matrix = default(Matrix4x4);
            matrix.SetTRS(new Vector3(centreX, StampAltitude, (bottom + top) * 0.5f),
                Quaternion.identity, new Vector3(width, 1f, height));
            Graphics.DrawMesh(quad, matrix, MatBases.LightOverlay, ExteriorRenderLayer);
            Graphics.DrawMesh(quad, matrix, MatBases.ShadowMask, ExteriorRenderLayer);
        }

        private static void DrawQuad(Material mat, float centreX, float width,
            float bottom, float top)
        {
            float height = top - bottom;
            if (height <= 0f)
            {
                return;
            }
            Vector3 scale = new Vector3(width, 1f, height);
            Vector3 pos = new Vector3(centreX, 0f, (bottom + top) * 0.5f);

            // Mirrors MapEdgeClipDrawer: a textured clipper tiles from these, and without
            // them it would sample a single stretched texel across the whole quad.
            PropertyBlock.SetVector(ShaderPropertyIDs.MainTextureScale, scale);
            PropertyBlock.SetVector(ShaderPropertyIDs.MainTextureOffset, pos);

            Matrix4x4 matrix = default(Matrix4x4);
            matrix.SetTRS(pos.WithYOffset(Altitude), Quaternion.identity, scale);
            Graphics.DrawMesh(MeshPool.plane10, matrix, mat, 0, null, 0, PropertyBlock);
        }
    }

    /// <summary>Runs right after the map mesh, so the curtain lands over any region the
    /// section pass left untouched.
    ///
    /// The skyfaller relay rides along here because it is the mirror image of the curtain:
    /// the curtain paints the region outside the band, and the relay is the one thing that
    /// is deliberately allowed to draw OVER that paint. Issuing them from the same hook keeps
    /// the pair together. Draw order between the two does not matter - both go into the
    /// transparent queue and sort by altitude - but reading them side by side does.</summary>
    [HarmonyPatch(typeof(MapDrawer), nameof(MapDrawer.DrawMapMesh))]
    public static class Patch_MapDrawer_ABBandCurtain
    {
        private static readonly AccessTools.FieldRef<MapDrawer, Map> MapRef =
            AccessTools.FieldRefAccess<MapDrawer, Map>("map");

        private static void Postfix(MapDrawer __instance)
        {
            Map map = null;
            try
            {
                map = MapRef(__instance);
                ABBandCurtain.Draw(map);
            }
            catch (Exception e)
            {
                // Trip the curtain's OWN switch: the failure surfaces in the subsystem
                // health panel and as an in-game message instead of one buried log line -
                // a silently dead curtain is exactly the §46 ghosting report.
                ABGuard.Disable(ABGuard.Curtain, e, "V2 band curtain");
            }
            try
            {
                ABSkyfallerRelay.Draw(map);
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: skyfaller relay threw: " + e, 331880418);
            }
        }
    }
}
