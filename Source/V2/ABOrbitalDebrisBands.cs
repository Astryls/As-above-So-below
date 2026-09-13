using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// ORBITAL DEBRIS PER LEVEL, NOT PER STACK.
    ///
    /// Odyssey's <c>MapDrawLayer_OrbitalDebris</c> scatters its clusters within
    /// <c>Size.x / 2</c> cells of <c>Map.Center</c> and parallaxes them against the same
    /// point. On a banded map the centre of the stack is the middle of a sky level, so
    /// every cluster landed there: the surface saw no debris at all, and the level above
    /// got all of it, sliding with the camera. VGE2's debris set makes it worse to look
    /// at, because its pieces are drawn as platform fragments and scrap, so the report
    /// read as "moving up a level moves parts of the platform out into space".
    ///
    /// The layer is left intact; only <c>Map.Center</c> is answered differently for the
    /// duration of its two calls, through the same prefix ABStructureFit already owns:
    ///   - while Regenerate runs, every ask returns the centre of a RANDOM band, so the
    ///     clusters vanilla counts for the whole area are spread over every level (its
    ///     Rand state is pushed and seeded by the map, so the spread is deterministic);
    ///   - while DrawLayer runs, it returns the centre of the VIEWED band, so the parallax
    ///     is measured from the level the camera is on, as it is on an ordinary map.
    /// Debris is decorative and drawn beneath terrain, so a cluster that straddles a seam
    /// is harmless: it shows only through Space and open air, in whichever band the
    /// camera is looking at.
    /// </summary>
    internal static class ABOrbitalDebrisBands
    {
        private enum Mode
        {
            None,
            SpreadAcrossBands,
            ViewedBand,
        }

        private static Mode mode;

        private static Map scopedMap;

        private static readonly AccessTools.FieldRef<MapDrawLayer, Map> LayerMap =
            AccessTools.FieldRefAccess<MapDrawLayer, Map>("map");

        /// <summary>Called from the Map.Center prefix. True when the layer is mid-call on
        /// this map and the answer should be a band centre instead of the stack's.</summary>
        internal static bool TryOverride(Map map, out IntVec3 centre)
        {
            centre = default(IntVec3);
            if (mode == Mode.None || !ReferenceEquals(map, scopedMap))
            {
                return false;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return false;
            }
            int band = mode == Mode.SpreadAcrossBands
                ? Rand.Range(0, bands.bandCount)
                : ABBandView.CurrentBand(map);
            centre = bands.RectOfBand(band).CenterCell;
            return true;
        }

        private static void Enter(MapDrawLayer layer, Mode m)
        {
            Map map = layer != null ? LayerMap(layer) : null;
            if (map == null || !ABBands.Banded(map))
            {
                return;
            }
            scopedMap = map;
            mode = m;
        }

        private static void Leave()
        {
            mode = Mode.None;
            scopedMap = null;
        }

        [HarmonyPatch(typeof(MapDrawLayer_OrbitalDebris), nameof(MapDrawLayer_OrbitalDebris.Regenerate))]
        public static class Patch_OrbitalDebris_ABRegenerateScope
        {
            private static void Prefix(MapDrawLayer_OrbitalDebris __instance)
            {
                try
                {
                    Enter(__instance, Mode.SpreadAcrossBands);
                }
                catch
                {
                    Leave();
                }
            }

            private static void Finalizer()
            {
                Leave();
            }
        }

        [HarmonyPatch(typeof(MapDrawLayer_OrbitalDebris), nameof(MapDrawLayer_OrbitalDebris.DrawLayer))]
        public static class Patch_OrbitalDebris_ABDrawScope
        {
            private static void Prefix(MapDrawLayer_OrbitalDebris __instance)
            {
                try
                {
                    Enter(__instance, Mode.ViewedBand);
                }
                catch
                {
                    Leave();
                }
            }

            private static void Finalizer()
            {
                Leave();
            }
        }
    }
}
