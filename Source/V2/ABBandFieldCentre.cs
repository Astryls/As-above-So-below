using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.Noise;

namespace AsAboveSoBelow
{
    /// <summary>
    /// §100  "THE MIDDLE OF THE MAP" IS THE MIDDLE OF THE SURFACE BAND - FOR BOTH IDIOMS.
    ///
    /// Vanilla's terrain features (Odyssey's tile mutators) park their noise fields on the
    /// map centre in one of two ways, and the two are not the same number on a stacked map:
    ///
    ///   1. <c>new Translate(-map.Center.x, 0, -map.Center.z, field)</c>. Cliffs, Chasm,
    ///      Basin, Cavern, Hollow, Bay, Cove, Fjord, Peninsula, Headwater, HotSprings,
    ///      Iceberg's berg, Plateau, and the Center-anchored halves of VLE's LoneIsland and
    ///      Crater. <c>Patch_Map_ABSurfaceCenter</c> (ABStructureFit) already answers
    ///      <c>Map.Center</c> with the SURFACE band's centre for the whole generation window,
    ///      so all of these have been landing on the level since it shipped.
    ///
    ///   2. <c>new Translate(-Size.x/2, 0, -Size.z/2, field)</c>. Valley, Mountain, Crevasse,
    ///      MixedBiome, Iceberg's coast, CoastalAtoll, CoastalIsland, the two DistFromPoint
    ///      modules of VLE's LoneIsland - and <c>MapNoiseUtility.FalloffAtAngle</c>, which
    ///      every coast-facing worker (Coast itself, and the coast-side clause of Cliffs,
    ///      Chasm, Basin, Cavern, Hollow and Valley) folds into its field. <c>Size.z</c> is the
    ///      whole STACK, so this idiom centres the field on the middle of the column.
    ///
    /// With the default level plan (one below, one above) the surface IS the middle band and
    /// the two idioms agree to within a gutter row, which is why every terrain feature looked
    /// right in testing. With any other plan - two sky levels, no basement, an orbital
    /// colony - idiom 2 lands the field in a band the carve is about to erase: a valley or a
    /// mountain ridge simply does not appear on the surface, and a bay or fjord, which is
    /// idiom 1 for its shape SmoothMin'd with idiom 2 for its coast, comes out with the shape
    /// on the level and the sea a band away. ABWaterV2's coast sampler papered over exactly
    /// one reader of exactly one of these fields (<c>Coast.GetNoiseValue</c>) by remapping
    /// the SAMPLE into a stack-centred window; that fixed the plain coast and could never fix
    /// a field mixing both idioms, because one sample coordinate cannot satisfy two centres.
    ///
    /// THE FIX IS AT THE FIELD, AT THE ONE CONSTRUCTOR EVERY POSITIONED FIELD GOES THROUGH.
    /// <c>Verse.Noise.Translate(x, y, z, input)</c> is the only module that carries a
    /// position; every centring above ends in one. While a banded map is being generated,
    /// a translate whose z is exactly half the stack height (to within half a cell, so int
    /// and float derivations both match) is the sentence "centre this on the map", and it is
    /// rewritten to centre on the surface band instead. Idiom 2 then means what idiom 1
    /// already means, and every field on the map - vanilla, VLE, anything written later that
    /// copies the vanilla pattern - is surface-centred. Which in turn lets
    /// <c>ABBandLocal</c>'s remap stop being a stack-centred window and become a plain fold
    /// of every band onto the surface band's rows (identity for the surface itself).
    ///
    /// ⚠ BOTH AXES MUST MATCH. Every half-height idiom in vanilla also passes
    /// <c>x = -Size.x / 2</c> (FalloffAtAngle, Valley, Mountain, Crevasse, MixedBiome, Iceberg,
    /// CoastalAtoll, CoastalIsland: all of them). A field anchored at a POINT - the lake noise
    /// at <c>-lakeCenter</c>, CaveLakes and LavaCaves at <c>-allCell</c>, Biomes! Caverns'
    /// tubes at a random cell - has an arbitrary x, and its z can land on half the stack
    /// height by chance (GetLakeCenter rolls z over 80% of the stack, and on a two-below-one-
    /// above plan the stack centre is the surface band's first row). Matching z alone would
    /// have moved such a lake's field half a band while <c>waterInfo.lakeCenter</c>, which the
    /// river anchors on, stayed put. Requiring x too NARROWS that to a point rolled at exactly
    /// the stack centre on both axes; the lake is then excluded outright, because
    /// <c>TileMutatorWorker_Lake.Init</c> writes <c>waterInfo.lakeCenter</c> before it builds
    /// the translate, so a translate that equals <c>-lakeCenter</c> is recognised and left
    /// alone (LakeWithIsland and LavaCrater translate by the same point). What remains is a
    /// cave pocket or a cavern tube rolled onto the exact stack-centre cell during the vanilla
    /// pass, a one-in-(width x stack-height) event whose worst outcome is one moved pocket.
    ///
    /// ⚠ EXACT MATCH ONLY, AND HERE IS THE REJECTED ALTERNATIVE. CoastalAtoll's third module
    /// is translated by <c>-Size.z * (0.5 ± 0.08)</c>, a jittered centre, and it was tempting
    /// to match "any z within 40-60% of the stack" and rescale the fraction onto the band.
    /// That range also contains every LAKE CENTRE on a symmetric plan (the lake noise is
    /// <c>Translate(-lakeCenter)</c>, and GetLakeCenter is pinned inside the surface band,
    /// which is the middle of the stack), so a lake rolled a little north of centre would
    /// have had its field moved while <c>waterInfo.lakeCenter</c> stayed put, and the river
    /// that anchors on lakeCenter would have run past a lake that was no longer there.
    /// The atoll's jittered module stays stack-centred on asymmetric plans; that is one
    /// residual on one worker, recorded, against a whole class of features on every worker.
    ///
    /// ⚠ NOT WHILE THE CARVE OR A BAND SCOPE IS RUNNING. The Biomes! Caverns gensteps
    /// ABCavernGen replays into a basement translate by RANDOM cells, and a random cell's z
    /// can equal half the stack height by coincidence; redirecting that to the surface would
    /// delete a cavern tube. Vanilla's mutators have all run by the time the carve starts, so
    /// standing down there costs nothing.
    ///
    /// Map Preview sets <c>mapBeingGenerated</c> too and the layout is inferred from the size,
    /// so the preview and the real map agree - as they already did for <c>Map.Center</c>.
    /// </summary>
    [HarmonyPatch(typeof(Translate), MethodType.Constructor,
        new[] { typeof(double), typeof(double), typeof(double), typeof(ModuleBase) })]
    public static class Patch_Translate_ABSurfaceCentre
    {
        /// <summary>Translates rewritten so far this session, cumulative. Observe-only: the
        /// carve narrates it under verbose logging so a run can tell "nothing needed moving"
        /// from "the patch never fired".</summary>
        internal static int redirected;

        /// <summary>Half a cell: catches <c>(float)(-Size.z) / 2f</c>, <c>-Size.z / 2</c> (int)
        /// and <c>-Size.z * 0.5f</c> for odd and even heights alike, and nothing else.</summary>
        private const double Tolerance = 0.5;

        private static void Prefix(double x, ref double z)
        {
            try
            {
                Map map = MapGenerator.mapBeingGenerated;
                if (map == null || !ABGuard.On(ABGuard.LevelGen))
                {
                    return;
                }
                if (ABBandScope.Active || ABBandedGeneration.CarveInProgress)
                {
                    return; // post-carve dressing translates by real cells; see the banner
                }
                if (!ABBandLocal.TryBandGeometry(map, out int bandHeight, out _, out int surfaceMinZ))
                {
                    return; // ordinary map
                }
                double stackCentre = map.Size.z / 2.0;
                if (Math.Abs(z + stackCentre) > Tolerance || Math.Abs(x + map.Size.x / 2.0) > Tolerance)
                {
                    return; // not "the middle of the map" on both axes
                }
                IntVec3 lake = map.waterInfo != null ? map.waterInfo.lakeCenter : IntVec3.Invalid;
                if (lake.IsValid && Math.Abs(x + lake.x) <= Tolerance && Math.Abs(z + lake.z) <= Tolerance)
                {
                    return; // the lake's own anchor, wherever it rolled; the river depends on it
                }
                // Keep the caller's own sub-cell rounding (int vs float derivation) and move
                // the centre, so the only thing that changes is WHICH band it is the middle of.
                z += stackCentre - (surfaceMinZ + bandHeight / 2.0);
                redirected++;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: field-centre translate patch threw: " + e, 762195907);
            }
        }
    }

    /// <summary>
    /// §100b  PLATEAU: the one worker that scales a RANDOM OFFSET by the stack height.
    ///
    /// <c>TileMutatorWorker_Plateau.Init</c> centres on <c>map.Center</c> (surface, correct)
    /// and then jitters by <c>Size.x * r</c> in x and <c>Size.z * r</c> in z, r in ±0.2 per
    /// axis. Size.x is the band width, so x is fine; Size.z is the whole column, so on a
    /// three-band 190 map the z jitter is ±115 rows against a plateau radius of 76 - the
    /// plateau straddles the seam or misses the level outright about half the time, and on a
    /// seven-band map almost always. Same fault VanillaLandmarksCompat records for VLE's
    /// Crater, fixed the way that note says it should have been: the method's <c>Map.Size</c>
    /// reads are swapped for <see cref="BandSize"/>, which answers (x, y, bandHeight) during
    /// a banded generation, so <c>Size.x</c> is unchanged and <c>Size.z</c> is the band.
    /// The Center-derived offset goes through the <c>Translate</c> inside
    /// <c>CreateFalloffRadius</c> and is never within half a cell of the stack centre unless
    /// the jitter happens to put it there, in which case §100 moves it to the surface centre,
    /// which is where it was going anyway.
    ///
    /// Counted: a transpiler that matches nothing looks exactly like one that worked.
    /// </summary>
    [HarmonyPatch(typeof(TileMutatorWorker_Plateau), nameof(TileMutatorWorker_Plateau.Init))]
    public static class Patch_TileMutatorWorker_Plateau_ABBandSize
    {
        internal static int sizeSwaps;

        public static IntVec3 BandSize(Map map)
        {
            IntVec3 size = map.Size;
            try
            {
                if (ABGuard.On(ABGuard.LevelGen)
                    && ABBandLocal.TryBandGeometry(map, out int bandHeight, out _, out _)
                    && bandHeight > 0 && bandHeight < size.z)
                {
                    return new IntVec3(size.x, size.y, bandHeight);
                }
            }
            catch
            {
                // Real size: the plateau then jitters as vanilla, which is the pre-§100b state.
            }
            return size;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo getSize = AccessTools.DeclaredPropertyGetter(typeof(Map), nameof(Map.Size));
            MethodInfo band = AccessTools.DeclaredMethod(typeof(Patch_TileMutatorWorker_Plateau_ABBandSize), nameof(BandSize));
            int swapped = 0;
            foreach (CodeInstruction ci in instructions)
            {
                if (getSize != null && band != null && ci.Calls(getSize))
                {
                    yield return new CodeInstruction(OpCodes.Call, band).WithLabels(ci.labels).WithBlocks(ci.blocks);
                    swapped++;
                    continue;
                }
                yield return ci;
            }
            sizeSwaps = swapped;
            if (swapped == 0)
            {
                Log.WarningOnce(ABLog.Tag + " TileMutatorWorker_Plateau.Init has no Map.Size read to"
                    + " band-scale; plateaus keep vanilla's stack-height jitter on banded maps.",
                    762195908);
            }
        }
    }
}
