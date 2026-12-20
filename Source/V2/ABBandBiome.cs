using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// V2 - the per-band biome bridge, and the answer to ABBandEnv's standing regression.
    ///
    /// THE PROBLEM. V1 gave every level a real BiomeDef for free: each level was a pocket
    /// map, so <c>PocketMapProperties.biome</c> / <c>pocketTileInfo.PrimaryBiome</c> was a
    /// single assignment and every biome-scoped system followed it for the life of the
    /// save. V2 has ONE Map on a real world tile, and <c>Map.Biome</c> is get-only and
    /// derived from that tile. Assigning it is not possible, and faking it would turn the
    /// player's surface colony into a fungal forest too.
    ///
    /// THE SOLUTION, and why it is not the pattern the architecture notes reject.
    /// RimWorld 1.6 ships a genuinely per-CELL biome API for Odyssey's mixed-biome maps:
    /// <c>map.BiomeAt(cell)</c>, which delegates to
    /// <c>MixedBiomeMapComponent.GetBiomeAt(cell)</c>. Vanilla routes its own biome-scoped
    /// systems through it - WildPlantSpawner uses it for plant CHOICE, density, regrow
    /// days and cave-plant commonality; WildAnimalSpawner for animal choice, commonality
    /// and scaria; MapGenUtility for water, beach, mud and riverbank terrain.
    ///
    /// So there is exactly one honest choke point, it takes the cell as a PARAMETER, and
    /// answering it correctly per band fixes every downstream consumer at once. This is
    /// emphatically NOT the rejected design: what was ruled out was a contextual
    /// <c>map.Biome</c> GETTER driven by an ambient "current cell" latch - lying to vanilla
    /// behind a global, which is what made V1 unmaintainable. A cell-parameterized query
    /// answered from the cell it was handed is the opposite: no ambient state, no latch,
    /// no ordering hazard, and it is precisely the case ABBandEnv's own header describes
    /// as "a postfix away".
    ///
    /// SCOPE. The surface band is deliberately left to vanilla. Overriding it would
    /// clobber Odyssey's real mixed-biome grid on the one band where that grid is
    /// meaningful, so the prefix only claims cells whose level is non-zero.
    /// </summary>
    [HarmonyPatch(typeof(MixedBiomeMapComponent), nameof(MixedBiomeMapComponent.GetBiomeAt))]
    public static class Patch_MixedBiome_ABBandBiomeAt
    {
        /// <summary>
        /// One-entry memo, held as a SINGLE IMMUTABLE OBJECT rather than two static fields.
        ///
        /// GetBiomeAt is called per cell inside WildPlantSpawner's scan loops, so a
        /// ConditionalWeakTable probe per call is not acceptable; in practice every call in a
        /// burst comes from the same map. But the pair must be published TOGETHER: two loose
        /// statics can be read torn - the map from one entry and the component from another -
        /// handing back the wrong map's band layout intermittently and only under load. That
        /// is the exact hazard ABBands.CompMemo was built to close, with the reasoning
        /// written out two hundred lines away; this copy had drifted back to the broken
        /// shape. Reference assignment is atomic, so one object read once into a local is
        /// consistent by construction - no lock, no volatile, no cost.
        /// </summary>
        private sealed class BandsMemo
        {
            public readonly Map map;

            public readonly ABBandMap bands;

            public BandsMemo(Map map, ABBandMap bands)
            {
                this.map = map;
                this.bands = bands;
            }
        }

        private static BandsMemo memo;

        private static ABBandMap BandsOf(Map map)
        {
            BandsMemo m = memo;
            if (m != null && ReferenceEquals(m.map, map))
            {
                return m.bands;
            }
            ABBandMap bands = ABBands.CompOf(map);
            memo = new BandsMemo(map, bands);
            return bands;
        }

        /// <summary>Dropped when a map goes away, so a recycled Map reference can never
        /// be answered from a stale component.</summary>
        public static void Forget()
        {
            memo = null;
        }

        private static bool Prefix(MixedBiomeMapComponent __instance, IntVec3 cell,
            ref BiomeDef __result)
        {
            try
            {
                Map map = __instance?.map;
                if (map == null)
                {
                    return true;
                }
                ABBandMap bands = BandsOf(map);
                if (bands == null || !bands.Banded)
                {
                    return true;
                }
                if (!cell.InBounds(map))
                {
                    return true; // vanilla's own out-of-bounds contract
                }
                int level = bands.LevelOf(cell);
                if (level == 0)
                {
                    return true; // surface stays vanilla, mixed-biome grid included
                }
                // Pass the already-memoized component through: this runs per cell inside
                // WildPlantSpawner's scan loops, and the map-only overload would re-resolve
                // it from the CWT twice more on every call.
                BiomeDef band = ABBandEnv.BiomeOf(map, bands, cell);
                if (band == null)
                {
                    return true;
                }
                __result = band;
                return false;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.LevelGen, e, "V2 per-band biome lookup");
            }
            return true;
        }
    }

    /// <summary>
    /// THE SAME ANSWER, ONE SEAM HIGHER - because Geological Landforms does not come through
    /// the component.
    ///
    /// Vanilla's <c>MapGenUtility.BiomeAt(map, c)</c> is a one-line extension that delegates
    /// to <c>MixedBiomeMapComponent.GetBiomeAt</c>, which the prefix above answers per band.
    /// GL 1.7 (the shipped 1.6 build, read from the decompiled 1.7.13.1 assembly:
    /// <c>GeologicalLandforms.Patches.Patch_RimWorld_MapGenUtility.BiomeAt_Prefix</c>; the
    /// fetched v1.6.0 GitHub source predates it and transpiles WildPlantSpawner instead)
    /// prefixes <c>MapGenUtility.BiomeAt</c> itself at priority 600 and returns its own
    /// <c>BiomeGrid</c> whenever that grid is enabled -
    /// which it is on every map with a biome transition, a biome variant or a landform that
    /// authors biomes. That prefix returns false, so the component is never reached and every
    /// level's plants and animals were read off GL's grid, whose rows outside the surface
    /// band hold the transition function sampled far out of range (its <c>SetBiomes</c>
    /// walks the whole stacked column). Basements lost their cave biome; sky levels grew the
    /// neighbouring tile's flora.
    ///
    /// This prefix sits ABOVE GL's (VeryHigh = 700) and claims only cells whose level is
    /// non-zero, exactly like the component prefix; a surface cell falls through to GL or to
    /// vanilla untouched. Returning false here skips every lower-priority prefix as well as
    /// the original, which is the documented Harmony contract and the whole point.
    ///
    /// Not GL-conditional: the seam is vanilla's, the answer is the same one the component
    /// gives, and it is exactly as correct with no third party present.
    /// </summary>
    [HarmonyPatch(typeof(MapGenUtility), nameof(MapGenUtility.BiomeAt))]
    [HarmonyPriority(Priority.VeryHigh)]
    public static class Patch_MapGenUtility_ABBandBiomeAt
    {
        private static bool Prefix(Map map, IntVec3 c, ref BiomeDef __result)
        {
            try
            {
                if (map == null)
                {
                    return true;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !c.InBounds(map))
                {
                    return true;
                }
                if (bands.LevelOf(c) == 0)
                {
                    return true; // the surface is GL's or vanilla's to answer
                }
                BiomeDef band = ABBandEnv.BiomeOf(map, bands, c);
                if (band == null)
                {
                    return true;
                }
                __result = band;
                return false;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.LevelGen, e, "V2 per-band MapGenUtility.BiomeAt");
            }
            return true;
        }
    }
}
