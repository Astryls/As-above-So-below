using System;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// §56s  GL'S BIOME GRID TELLS THE TRUTH ABOUT EVERY LEVEL, NOT JUST THE SURFACE.
    ///
    /// <c>BiomeGrid.SetBiomes</c> (GL 1.7, shipped 1.6 build) walks the grid's OWN size,
    /// which is the whole stacked column, and evaluates the landform's biome function at
    /// every row. Rows [0, h) are the anchor and are correct; the transplant lifts them into
    /// the surface band. Every other row - every basement, every sky level, both gutters -
    /// holds the transition function sampled far outside its domain, which for a Biome
    /// Transitions tile is simply the neighbouring biome everywhere.
    ///
    /// Per-CELL reads no longer see that: <c>Patch_MapGenUtility_ABBandBiomeAt</c> sits above
    /// GL's prefix and answers off-surface cells itself. What still read the grid directly
    /// were GL's SET-level consumers - its <c>Map.Biomes</c> prefix (which feeds vanilla's
    /// plant-commonality and herd-migration unions), <c>IsMixedBiome</c>, its cell inspector,
    /// and the <c>AnimalDensityFactor</c> extension point - and those were describing a
    /// colony whose basement was, say, a tundra. This pass writes what <c>ABBandEnv.BiomeOf</c>
    /// says for every cell outside the surface band, so the grid and our own answer can never
    /// disagree. The surface band is not touched: it is GL's.
    ///
    /// ⚠ A CONSEQUENCE, STATED: with GL present the basement's cave biome (or AB_Underground)
    /// now appears in <c>map.Biomes</c>, exactly as a MixedBiome tile's second biome does in
    /// vanilla, so <c>WildPlantSpawner.CachePlantCommonalitiesIfShould</c> averages over one
    /// more biome. Without GL, <c>map.Biomes</c> is still the tile's own list. Writing the
    /// surface's primary biome instead would have kept those two identical at the price of
    /// GL's inspector lying about every basement cell; truth was preferred and the
    /// asymmetry is recorded in the schematic as open work rather than hidden here.
    ///
    /// HOW A CELL IS WRITTEN. A sky cell that inherits the surface (the default) gets the
    /// surface cell's whole ENTRY copied up via <c>SetEntry</c>, so biome VARIANT layers ride
    /// along and GL's entry list gains nothing; every other cell (a basement, an open-sky
    /// level with inheritance off) goes through <c>SetBiome</c>, whose <c>MakeEntry</c> returns
    /// the existing entry for that base biome (<c>IsEquivalent</c> before it ever allocates),
    /// so the entry list grows by at most one per distinct level biome, not per cell. The
    /// surface slot's gutter rows are GL's and are not touched either.
    ///
    /// Runs twice per map, both idempotent: once at the end of the in-window carve, when the
    /// bands first exist and the GL transplant (which runs inside the mutator hooks, long
    /// before) has already lifted the surface rows, and once from <c>ABBandMap.FinalizeInit</c>,
    /// which also repairs a save written by 1.5.x (GL scribes the grid, so the wrong rows are
    /// IN the save). The load-time pass may run on the loader thread; nothing here touches
    /// Unity.
    /// </summary>
    internal static class ABGLBiomeGridSync
    {
        /// <summary>Cells rewritten by the most recent pass. Observe-only; a pass that
        /// rewrites nothing on a freshly generated transition map means the grid was already
        /// right, which after the first pass is the expected answer.</summary>
        internal static int lastRewritten;

        internal static void Sync(Map map, ABBandMap bands, string why)
        {
            if (map == null || bands == null || !bands.Banded || !ABGuard.On(ABGuard.LevelGen))
            {
                return;
            }
            try
            {
                if (!GeologicalLandformsCompat.BiomeGridEnabled(map))
                {
                    return; // no GL, no grid, or a grid GL is not answering from
                }
                if (!GeologicalLandformsCompat.TryBiomeAccessors(map,
                        out Func<IntVec3, BiomeDef> read, out Action<IntVec3, BiomeDef> write))
                {
                    return;
                }
                // Entry copy is preferred for inheriting sky cells; when it cannot be bound the
                // def write still gives every cell the right biome, at the cost of one extra
                // entry per variant surface entry.
                bool entries = GeologicalLandformsCompat.TryEntryAccessors(map,
                    out Func<IntVec3, object> entryAt, out Action<IntVec3, object> setEntry);
                CellRect surface = bands.RectOfBand(bands.surfaceBand);
                int w = map.Size.x;
                int height = map.Size.z;
                int rewritten = 0;
                int copied = 0;
                for (int z = 0; z < height; z++)
                {
                    IntVec3 probe = new IntVec3(0, 0, z);
                    if (bands.LevelOf(probe) == 0)
                    {
                        continue; // the surface slot, gutter rows included, is GL's own output
                    }
                    bool sky = bands.LevelOf(probe) > 0;
                    for (int x = 0; x < w; x++)
                    {
                        IntVec3 c = new IntVec3(x, 0, z);
                        BiomeDef want = ABBandEnv.BiomeOf(map, bands, c);
                        if (want == null || ReferenceEquals(read(c), want))
                        {
                            continue;
                        }
                        if (sky && entries)
                        {
                            // Inheriting from the column below: carry the surface entry itself,
                            // variant layers and all. BiomeOf already read the surface cell
                            // through the same seam, so `want` IS that entry's biome whenever
                            // this branch is taken with inheritance on.
                            IntVec3 under = bands.Translate(c, bands.surfaceBand);
                            if (bands.InGutter(under))
                            {
                                under.z = surface.maxZ;
                            }
                            if (under.InBounds(map) && ReferenceEquals(read(under), want))
                            {
                                object entry = entryAt(under);
                                if (entry != null)
                                {
                                    setEntry(c, entry);
                                    copied++;
                                    continue;
                                }
                            }
                        }
                        write(c, want);
                        rewritten++;
                    }
                }
                lastRewritten = rewritten + copied;
                ABLog.Dev("V2: GL biome grid reconciled (" + why + "): " + copied
                    + " sky cell(s) given the surface entry beneath them, " + rewritten
                    + " cell(s) rewritten to their level's biome.");
            }
            catch (Exception e)
            {
                // A failed reconcile leaves GL's grid as it was - wrong off the surface, as in
                // 1.5.x - and never touches the per-cell answer, which does not read the grid.
                Log.ErrorOnce(ABLog.Tag + " V2: GL biome grid reconcile threw (" + why + "): " + e,
                    762195906);
            }
        }
    }
}
