using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Stops vanilla's whole-map GenStep_RocksFromGrid from spawning rock on any floor but the
    /// ground floor. Those floors are cleared and generated on their own afterwards, and destroying
    /// tens of thousands of rocks is far slower than never making them.
    ///
    /// Only the spawn is skipped. The step still sets roofs and scatters ore. The flag is set only
    /// while the step runs, so other spawns cost one bool check.
    /// </summary>
    public static class ABDoomedBands
    {
        /// <summary>Master switch for skipping rock on every floor but the ground, exposed as a dev
        /// toggle so the fix can be A/B'd against a baseline on the same tile.
        ///
        /// Its state is STAMPED INTO THE PROFILE REPORT deliberately. Bisect toggles
        /// persist in the pinned debug palette across runs, and run #172 opened with a
        /// stale `belowWater=False` that mimicked a fixed bug exactly. A toggle that can
        /// silently invalidate a measurement must announce itself inside that
        /// measurement.</summary>
        public static bool SkipRockInSkyBands = true;

        /// <summary>True only while GenStep_RocksFromGrid.Generate is on the stack.</summary>
        internal static bool InRocksFromGrid;

        /// <summary>What we PREVENTED, by def. The counterpart to the destroyed census in
        /// ABGenProfile: with the skip on, suppressed should be large and destroyed should
        /// collapse, and the two together are a conservation check rather than a single
        /// number that has to be taken on trust.</summary>
        internal static readonly Dictionary<string, int> suppressed = new Dictionary<string, int>();

        internal static void NoteSuppressed(ThingDef def)
        {
            string key = def != null ? def.defName : "(null)";
            suppressed.TryGetValue(key, out int n);
            suppressed[key] = n + 1;
        }

        internal static void Reset()
        {
            suppressed.Clear();
            InRocksFromGrid = false;
        }

        /// <summary>
        /// Is this cell on a floor whose rock from the whole-map pass gets cleared?
        ///
        /// Reads the PENDING layout, not the component: ABBandMap.Setup only runs in the
        /// GenerateMap postfix, so for the whole of generation bands.Banded is still false
        /// and every band helper answers as if the map were ordinary.
        /// </summary>
        internal static bool InDoomedBand(Map map, IntVec3 c)
        {
            // While a floor is being made, its rock is wanted.
            if (ABBandedGeneration.CarveInProgress)
            {
                return false;
            }
            if (!ABBandedGeneration.TryPendingSurfaceRect(map, out CellRect surface, out int slot)
                || slot <= 0)
            {
                return false;
            }
            if (surface.Contains(c))
            {
                return false;
            }
            int surfaceBand = surface.minZ / slot;
            int band = c.z / slot;
            return band != surfaceBand;
        }
    }

    /// <summary>Marks the window in which a cancelled spawn is known to be carve fodder.
    /// A prefix/postfix pair rather than a transpiler because we are not changing what the
    /// genstep does, only what one of its callees is allowed to do while it runs.</summary>
    [HarmonyPatch(typeof(GenStep_RocksFromGrid), nameof(GenStep_RocksFromGrid.Generate))]
    public static class Patch_GenStep_RocksFromGrid_ABScope
    {
        private static void Prefix()
        {
            ABDoomedBands.InRocksFromGrid = true;
        }

        private static void Postfix()
        {
            ABDoomedBands.InRocksFromGrid = false;
        }
    }

    /// <summary>
    /// The interception itself.
    ///
    /// Patched on the ThingDef overload rather than the Thing funnel that
    /// Patch_GenSpawn_ABNoVoidSpawn uses, because this overload is the one RocksFromGrid
    /// calls and cancelling here happens BEFORE ThingMaker.MakeThing - so we skip the
    /// allocation too, not just the spawn.
    ///
    /// Returning null is safe for this caller specifically: RocksFromGrid discards the
    /// return value, and the scope flag guarantees no other caller can reach this branch.
    /// </summary>
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.Spawn), new Type[]
    {
        typeof(ThingDef), typeof(IntVec3), typeof(Map), typeof(WipeMode)
    })]
    public static class Patch_GenSpawn_ABSkipDoomedRock
    {
        private static bool Prefix(ThingDef def, IntVec3 loc, Map map, ref Thing __result)
        {
            if (!ABDoomedBands.InRocksFromGrid || !ABDoomedBands.SkipRockInSkyBands)
            {
                return true;
            }
            try
            {
                if (map == null || !ABDoomedBands.InDoomedBand(map, loc))
                {
                    return true;
                }
                ABDoomedBands.NoteSuppressed(def);
                __result = null;
                return false;
            }
            catch
            {
                return true; // never let the optimisation be the thing that breaks generation
            }
        }
    }
}
