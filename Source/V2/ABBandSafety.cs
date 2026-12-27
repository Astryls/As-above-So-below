using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Keeps pawns and structures out of the gap between floors. The gap has no rooms or paths, so a pawn there is stuck.
    /// Also measures the distance to the map's edge from the edge of a cell's own floor.
    /// </summary>
    public static class ABBandSafety
    {
        /// <summary>The least distance, in rows, between a scattered structure and the top or bottom of its floor.
        /// It grows with the floor, so that small floors keep enough room to place anything.</summary>
        internal static int SeamMarginFor(int bandHeight)
        {
            return Mathf.Clamp(bandHeight / 24, 4, 12);
        }

        /// <summary>Ticks between checks for pawns in the gap.</summary>
        private const int SweepInterval = 120;

        // ---- scatterer footprints -----------------------------------------

        /// <summary>GenStep_ScatterRuinsSimple.EffectiveRectAt, which shrines override.</summary>
        private static Func<GenStep_ScatterRuinsSimple, IntVec3, CellRect> ruinFootprint;

        /// <summary>The same method on other scatterers, by type. Null when a type has none.</summary>
        private static readonly Dictionary<Type, MethodInfo> foreignFootprints =
            new Dictionary<Type, MethodInfo>();

        private static bool footprintResolved;

        /// <summary>The area a scatterer builds on at this cell, or the cell alone if it does not say. Looks for
        /// EffectiveRectAt by name, so that other mods' scatterers that copy vanilla's method are covered.</summary>
        internal static CellRect FootprintAt(GenStep_Scatterer step, IntVec3 loc)
        {
            CellRect single = CellRect.SingleCell(loc);
            if (step == null)
            {
                return single;
            }
            try
            {
                if (!footprintResolved)
                {
                    footprintResolved = true;
                    ruinFootprint = BuildRuinFootprint();
                }
                CellRect r;
                if (step is GenStep_ScatterRuinsSimple ruins && ruinFootprint != null)
                {
                    r = ruinFootprint(ruins, loc);
                }
                else
                {
                    MethodInfo m = ForeignFootprint(step.GetType());
                    if (m == null)
                    {
                        return single;
                    }
                    r = (CellRect)m.Invoke(step, new object[] { loc });
                }
                // The area is empty until the scatterer has chosen a size.
                return r.Width > 0 && r.Height > 0 ? r : single;
            }
            catch
            {
                ruinFootprint = null;
                return single;
            }
        }

        private static Func<GenStep_ScatterRuinsSimple, IntVec3, CellRect> BuildRuinFootprint()
        {
            try
            {
                MethodInfo m = AccessTools.Method(typeof(GenStep_ScatterRuinsSimple),
                    "EffectiveRectAt", new Type[] { typeof(IntVec3) });
                if (m == null)
                {
                    return null;
                }
                return (Func<GenStep_ScatterRuinsSimple, IntVec3, CellRect>)Delegate.CreateDelegate(
                    typeof(Func<GenStep_ScatterRuinsSimple, IntVec3, CellRect>), m);
            }
            catch
            {
                // Only the chosen cell is checked then.
                return null;
            }
        }

        private static MethodInfo ForeignFootprint(Type type)
        {
            if (foreignFootprints.TryGetValue(type, out MethodInfo cached))
            {
                return cached;
            }
            MethodInfo found = null;
            try
            {
                MethodInfo m = AccessTools.Method(type, "EffectiveRectAt",
                    new Type[] { typeof(IntVec3) });
                if (m != null && m.ReturnType == typeof(CellRect) && !m.IsStatic)
                {
                    found = m;
                }
            }
            catch
            {
            }
            foreignFootprints[type] = found;
            return found;
        }

        // ---- geometry ------------------------------------------------------

        /// <summary>The void: outside the map, or in a seam between two bands.</summary>
        public static bool InVoid(Map map, ABBandMap bands, IntVec3 c)
        {
            if (map == null || bands == null || !bands.Banded)
            {
                return false;
            }
            return !c.InBounds(map) || bands.InGutter(c);
        }

        /// <summary>The floor a cell belongs to. Works during generation too, when ABBandMap.Banded is still false,
        /// by using the planned layout.</summary>
        public static bool TryBandRectOf(Map map, IntVec3 c, out CellRect band)
        {
            band = default(CellRect);
            if (map == null)
            {
                return false;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands != null && bands.Banded)
            {
                band = bands.RectOfBand(bands.BandOf(c));
                return true;
            }
            if (ABBandedGeneration.TryPendingSurfaceRect(map, out CellRect surface, out int slot)
                && slot > 0 && surface.Height > 0)
            {
                int index = Mathf.Max(0, c.z / slot);
                band = new CellRect(surface.minX, index * slot, surface.Width, surface.Height);
                return true;
            }
            return false;
        }

        /// <summary>The same place on the ground floor.</summary>
        public static IntVec3 ToSurface(Map map, ABBandMap bands, IntVec3 c)
        {
            int slot = bands.Slot;
            int within = ((c.z % slot) + slot) % slot;
            within = Mathf.Clamp(within, 0, bands.bandHeight - 1);
            return new IntVec3(
                Mathf.Clamp(c.x, 0, map.Size.x - 1), 0,
                bands.surfaceBand * slot + within);
        }

        /// <summary>A cell on the ground floor near the same place. The ground always exists and can be reached.</summary>
        public static bool TryFindSurfaceCell(Map map, ABBandMap bands, IntVec3 hint,
            bool needStandable, out IntVec3 result)
        {
            result = IntVec3.Invalid;
            if (map == null || bands == null || !bands.Banded)
            {
                return false;
            }
            CellRect surface = bands.RectOfBand(bands.surfaceBand);
            IntVec3 seed = ToSurface(map, bands, hint);
            Predicate<IntVec3> ok = delegate(IntVec3 c)
            {
                if (!c.InBounds(map) || !surface.Contains(c))
                {
                    return false;
                }
                return !needStandable || c.Standable(map);
            };

            if (ok(seed))
            {
                result = seed;
                return true;
            }
            if (CellFinder.TryFindRandomCellNear(seed, map, 24, ok, out result))
            {
                return true;
            }
            if (CellFinder.TryFindRandomCellNear(seed, map, 64, ok, out result))
            {
                return true;
            }
            // Deterministic sweep so this never silently fails on a crowded level.
            foreach (IntVec3 c in surface)
            {
                if (ok(c))
                {
                    result = c;
                    return true;
                }
            }
            // Last resort: somewhere real beats the void even if something is standing there.
            result = surface.CenterCell;
            return result.InBounds(map);
        }

        // ---- the sweep -----------------------------------------------------

        /// <summary>Moves pawns in the gap to the ground. A teleport or another mod can put one there without a spawn.</summary>
        [ABGameTick(80)]
        public static void SweepVoid()
        {
            try
            {
                if (Current.ProgramState != ProgramState.Playing
                    || Scribe.mode != LoadSaveMode.Inactive
                    || Find.TickManager == null
                    || Find.TickManager.TicksGame % SweepInterval != 0)
                {
                    return;
                }
                List<Map> maps = Find.Maps;
                if (maps == null)
                {
                    return;
                }
                for (int i = 0; i < maps.Count; i++)
                {
                    Map map = maps[i];
                    ABBandMap bands = ABBands.CompOf(map);
                    if (bands == null || !bands.Banded)
                    {
                        continue;
                    }
                    IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
                    for (int j = pawns.Count - 1; j >= 0; j--)
                    {
                        Pawn p = pawns[j];
                        if (p == null || !p.Spawned || p.Destroyed)
                        {
                            continue;
                        }
                        if (!bands.InGutter(p.Position))
                        {
                            continue;
                        }
                        if (TryFindSurfaceCell(map, bands, p.Position, true, out IntVec3 safe))
                        {
                            ABLog.Dev("Void sweep: " + p.LabelShortCap + " was in the seam at "
                                + p.Position + "; moved to " + safe + ".");
                            p.Position = safe;
                            p.Notify_Teleported();
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: void sweep threw: " + e, 419772601);
            }
        }
    }

    /// <summary>A pawn spawned in the gap between floors appears on the ground instead. Every GenSpawn.Spawn overload
    /// ends up here. Does nothing while a map generates; RescueStrandedColonists covers that.</summary>
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.Spawn), new Type[]
    {
        typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4), typeof(WipeMode),
        typeof(bool), typeof(bool)
    })]
    public static class Patch_GenSpawn_ABNoVoidSpawn
    {
        private static void Prefix(Thing newThing, ref IntVec3 loc, Map map, bool respawningAfterLoad)
        {
            try
            {
                if (respawningAfterLoad || map == null || !(newThing is Pawn))
                {
                    return;
                }
                if (ABBandedGeneration.CarveInProgress)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !ABBandSafety.InVoid(map, bands, loc))
                {
                    return;
                }
                if (ABBandSafety.TryFindSurfaceCell(map, bands, loc, true, out IntVec3 safe))
                {
                    ABLog.Dev("Void spawn intercepted: " + newThing.LabelShortCap + " at " + loc
                        + " -> " + safe + ".");
                    loc = safe;
                }
            }
            catch
            {
                // Never let the safety net be the thing that breaks a spawn.
            }
        }
    }

    /// <summary>Measures from the edge of the cell's own floor, so a structure's edge margin holds on every floor.</summary>
    [HarmonyPatch(typeof(GenGrid), nameof(GenGrid.CloseToEdge))]
    public static class Patch_GenGrid_ABBandCloseToEdge
    {
        private static bool Prefix(IntVec3 c, Map map, int edgeDist, ref bool __result)
        {
            try
            {
                if (!ABBandSafety.TryBandRectOf(map, c, out CellRect band))
                {
                    return true; // ordinary map
                }
                __result = c.x < band.minX + edgeDist
                    || c.x > band.maxX - edgeDist
                    || c.z < band.minZ + edgeDist
                    || c.z > band.maxZ - edgeDist;
                return false;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: band-local CloseToEdge threw (vanilla used): " + e, 447120949);
                return true;
            }
        }
    }

    /// <summary>
    /// Keeps a scattered structure's whole area inside its floor, <see cref="ABBandSafety.SeamMarginFor"/> rows from its
    /// top and bottom, or less if the structure is too tall for that. One taller than the floor is let through:
    /// ABStructureFit reports it. The left and right edges are the map's own.
    /// </summary>
    [HarmonyPatch(typeof(GenStep_Scatterer), "CanScatterAt")]
    public static class Patch_GenStep_Scatterer_ABBandSeam
    {
        private static void Postfix(GenStep_Scatterer __instance, IntVec3 loc, Map map, ref bool __result)
        {
            try
            {
                if (!__result)
                {
                    return;
                }

                if (!ABBandScope.Allows(map, loc))
                {
                    __result = false;
                    return;
                }

                foreach (IntVec3 item in ABBandSafety.FootprintAt(__instance, loc))
                {
                    if (item.InBounds(map))
                    {
                        TerrainDef terrainDef = map.terrainGrid.TerrainAt(item);
                        if (ABBands.IsRooftop(terrainDef) || terrainDef == ABDefOf.AB_WallTop)
                        {
                            __result = false;
                            return;
                        }
                    }
                }

                // A step that treats the floor as its map keeps vanilla's own edge rules.
                if (ABBandScope.FloorIsMap && ABBandScope.AppliesTo(map) || !ABBandSafety.TryBandRectOf(map, loc, out var band))
                {
                    return;
                }

                CellRect cellRect = ABBandSafety.FootprintAt(__instance, loc);
                int num = band.Height - cellRect.Height;
                if (num >= 0)
                {
                    int num2 = ABBandSafety.SeamMarginFor(band.Height);
                    if (2 * num2 > num)
                    {
                        num2 = num / 2;
                    }

                    if (cellRect.minZ < band.minZ + num2 || cellRect.maxZ > band.maxZ - num2)
                    {
                        __result = false;
                    }
                }
            }
            catch
            {
            }
        }
    }
}

namespace AsAboveSoBelow
{
    [HarmonyPatch(typeof(IntVec3Utility), nameof(IntVec3Utility.DistanceToEdge))]
    internal static class Patch_IntVec3Utility_ABBandDistanceToEdge
    {
        private static bool Prefix(IntVec3 v, Map map, ref int __result)
        {
            if (!ABBandSafety.TryBandRectOf(map, v, out CellRect band))
            {
                return true;
            }

            int x = Math.Min(v.x - band.minX, band.maxX - v.x);
            int z = Math.Min(v.z - band.minZ, band.maxZ - v.z);
            __result = Math.Max(0, Math.Min(x, z));
            return false;
        }
    }
}
