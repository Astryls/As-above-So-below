using System;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// SPACE MAPS HAVE A REAL BACKGROUND, AND THREE OF OUR RENDER PATHS ASSUMED THEY DO NOT.
    ///
    /// Every space MapGeneratorDef (Odyssey's <c>SpaceMapGenerator</c> and everything that
    /// inherits it, VGE2's <c>VGE_EmptySpace</c> included) sets <c>renderWorld</c> and
    /// <c>disableMapClippers</c>. Together those mean: the WORLD camera draws the planet
    /// and the stars behind the map, and vanilla paints no grey clippers past the map edge
    /// because the planet is what you are supposed to see there.
    ///
    /// Three things in this mod exist purely to cover the UNDEFINED FRAMEBUFFER that an
    /// ordinary map leaves wherever nothing is drawn - the band curtain
    /// (<see cref="ABBandCurtain"/>), the see-below air mask in
    /// <c>SectionLayer_ABBelowV2</c>, and the ShadowMask unmask in
    /// <c>Patch_SectionLayer_Terrain_ABUnmaskShadows</c>. On a space map that memory is
    /// not undefined: the world camera has already written the planet into it. So on those
    /// maps the curtain painted a grey block over the planet above and below the level
    /// (the report's screenshot), the air mask turned the whole sky level into a black
    /// plane, and the unmask removed the one stamp vanilla puts on Space cells inside the
    /// map, leaving a hard seam at the map edge. <see cref="HasWorldBackdrop"/> is the one
    /// question all three now ask.
    /// </summary>
    internal static class ABSpaceBackdrop
    {
        /// <summary>True when the world is rendered behind this map, so an area nothing
        /// draws into shows the planet rather than garbage. Read from the generator's
        /// clipper flag rather than <c>renderWorld</c>: the clipper flag is the one vanilla
        /// itself keys the exterior stamps on (<c>MapDrawLayer_ExteriorLightingOverlay</c>),
        /// and the two are set together on every vanilla space generator.</summary>
        internal static bool HasWorldBackdrop(Map map)
        {
            return map != null && map.generatorDef != null && !map.DrawMapClippers;
        }

        /// <summary>Is this cell "the void" as vanilla understands it on a space map: Space
        /// terrain itself, or one of our see-through terrains whose visible ground, after
        /// the descent, is Space or nothing at all. These are the cells vanilla stamps a
        /// ShadowMask over (no shadow may fall on the planet), and the ones the see-below
        /// renderer must leave EMPTY so the planet shows through from the level above.</summary>
        internal static bool IsVoid(Map map, ABBandMap bands, IntVec3 cell)
        {
            TerrainDef t = map.terrainGrid.TerrainAt(cell);
            if (t == null)
            {
                return false;
            }
            if (t.exposesToVacuum)
            {
                return true;
            }
            if (!ABBands.ShowsBelow(t) || bands == null || !bands.Banded)
            {
                return false;
            }
            if (bands.BandOf(cell) <= 0 || bands.InGutter(cell))
            {
                // Nothing beneath the bottom band and nothing beneath a seam row. On a
                // space map that is the planet either way.
                return true;
            }
            if (!ABBands.TryResolveVisibleBelow(map, bands, cell, out IntVec3 below, out _))
            {
                return true;
            }
            TerrainDef under = map.terrainGrid.TerrainAt(below);
            return under == null || under.exposesToVacuum;
        }
    }

    /// <summary>
    /// THE PLANET BACKDROP IS PARALLAXED PER LEVEL, NOT PER STACK.
    ///
    /// <c>WorldCameraDriver.ApplyMapPositionToGameObject</c> places the world camera behind
    /// a space map from two inputs: <c>CameraDriver.ViewSpacePosition</c>, which is the
    /// map camera's position as a fraction of the WHOLE <c>Map.Size</c>, and the map size
    /// itself, which scales the parallax distance when the map is not square. On a banded
    /// map <c>Size.z</c> is the whole stack, so (a) the vertical fraction is the camera's
    /// place within the stack rather than within the level, and (b) the tall-map branch
    /// multiplies the parallax by <c>Size.z / 100</c>, where a square map of any size is not
    /// scaled at all. Measured against Odyssey's Orbit settings (2.5 per 100 cells): a
    /// vanilla 250x250 map moves the planet by 2.5 world units edge to edge; a three-band
    /// 250-wide stack moved it by 18.9, and the surface and sky levels each saw a different
    /// third of that range, so the planet sat off-centre on every level and jumped on every
    /// level switch.
    ///
    /// The prefix reproduces vanilla's arithmetic verbatim with the LEVEL substituted for
    /// the map: the fraction is measured within the viewed band's rows and the size is the
    /// band's own width and height. A band is square by construction (§2), so this lands
    /// in vanilla's square branch and the backdrop behaves exactly as it does on an
    /// ordinary orbital map. Ordinary maps are untouched: the prefix only claims banded
    /// ones. <c>GravshipCapturer</c> calls the same method for its skybox capture and gets
    /// the same answer, so the takeoff and landing cutscenes agree with play.
    /// </summary>
    [HarmonyPatch(typeof(WorldCameraDriver), nameof(WorldCameraDriver.ApplyMapPositionToGameObject))]
    public static class Patch_WorldCameraDriver_ABBandParallax
    {
        private static bool Prefix()
        {
            Map map = Find.CurrentMap;
            if (map == null || !ABGuard.On(ABGuard.Camera))
            {
                return true;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return true;
            }
            try
            {
                Vector3 anchor = map.ParentHolder is MapParent parent
                    ? parent.WorldCameraPosition
                    : Find.WorldGrid.GetTileCenter(map.Tile);
                if (anchor == Vector3.zero)
                {
                    return true; // vanilla's own early exit; let it take it
                }
                PlanetLayer layer = map.Tile.Layer;
                Camera worldCam = Find.WorldCamera;
                if (layer == null || worldCam == null)
                {
                    return true;
                }
                Vector3 down = -anchor.normalized;
                anchor += -down * layer.BackgroundWorldCameraOffset;
                Transform transform = worldCam.transform;
                transform.rotation = Quaternion.LookRotation(down, Vector3.up);
                float reach = layer.BackgroundWorldCameraParallaxDistancePer100Cells;
                if (reach == 0f)
                {
                    transform.position = anchor;
                    return false;
                }

                // Vanilla: InverseLerp(2, Size - 2, cameraPos) on both axes, then the
                // non-square scaling. Here the z axis is the viewed band's rows and the
                // "size" is the band's own width and height.
                CellRect band = bands.RectOfBand(ABBandView.CurrentBand(map));
                Vector3 cam = Find.Camera.transform.position;
                float fx = Mathf.InverseLerp(2f, map.Size.x - 2f, cam.x);
                float fy = Mathf.InverseLerp(band.minZ + 2f, band.maxZ + 1f - 2f, cam.z);
                int w = map.Size.x;
                int h = band.Height;
                float scaleX = 1f;
                float scaleZ = 1f;
                if (w > h)
                {
                    scaleZ = h / (float)w;
                    reach = reach * w / 100f;
                }
                else if (h > w)
                {
                    scaleX = w / (float)h;
                    reach = reach * h / 100f;
                }
                Vector3 up = transform.up;
                Vector3 right = transform.right;
                Vector3 alongUp = up * (fy * reach * scaleZ) - up * reach / 2f * scaleZ;
                Vector3 alongRight = right * (fx * reach * scaleX) - right * reach / 2f * scaleX;
                transform.position = anchor + alongUp + alongRight + layer.Origin;
                return false;
            }
            catch (Exception e)
            {
                // Per-frame path, same discipline as the band clamp: trip the switch once
                // rather than log every frame, and vanilla's own placement resumes.
                ABGuard.Disable(ABGuard.Camera, e, "V2 planet backdrop parallax");
                return true;
            }
        }
    }
}
