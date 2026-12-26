using System.Diagnostics;
using System.Reflection;
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Declares that a scatter worker supports floor-local replay.</summary>
    public sealed class ABBandScatterExtension : DefModExtension
    {
        // An opted-in scatterer must use the scoped placement API and make only floor-local
        // writes. Its Generate must leave map-wide state and per-run worker state intact.
    }

    /// <summary>Replays supported decoration on rebuilt floors before basement refog.</summary>
    internal static class ABBandDressing
    {
        // Inputs include steps supplied by tile mutators and mods. Vanilla can
        // still filter these before running them.
        private static readonly List<GenStepWithParams> ranSteps = new List<GenStepWithParams>();

        /// <summary>True while the other floors get their steps and plants.</summary>
        internal static bool Active;

        // ---- reporting (rule 29: report outcomes) ------------------------------------
        internal static int stepsRun;

        internal static int thingsPlaced;

        internal static int plantsPlaced;

        internal static string lastSummary = "no banded map dressed yet";

        // Each extra floor's used-rect reservations, kept for the shared geyser retry.
        private static readonly Dictionary<int, List<CellRect>> floorReservations
            = new Dictionary<int, List<CellRect>>();

        internal static void ClearGeneration()
        {
            ranSteps.Clear();
            floorReservations.Clear();
            ABSharedGeysers.ClearGeneration();
        }

        internal static void CaptureSteps(IEnumerable<GenStepWithParams> steps)
        {
            ClearGeneration();
            if (steps == null)
            {
                return;
            }
            foreach (GenStepWithParams s in steps)
            {
                // What belongs to a site stays on the ground floor.
                if (s.parms.sitePart == null)
                {
                    ranSteps.Add(s);
                }
            }
        }

        internal static IReadOnlyList<GenStepWithParams> CapturedSteps => ranSteps;

        internal static bool FeaturesEnabled => ABMod.Settings?.bandFeatures ?? true;

        // -------------------------------------------------------------------
        // The pass
        // -------------------------------------------------------------------

        /// <summary>
        /// Called from the tail of <c>CarveInner</c>, after the gutters exist and before the
        /// fog policy is applied. The ordering is load bearing at both ends: the gutters must
        /// already be open air so a scatterer cannot straddle a seam, and the basement refog
        /// must still be ahead of us so cave dressing is hidden until it is mined out, exactly
        /// like vanilla mountain content.
        /// </summary>
        internal static void Dress(Map map, ABBandMap bands)
        {
            stepsRun = 0;
            thingsPlaced = 0;
            plantsPlaced = 0;
            ABBandScope.airRejections = 0;
            ABBandScope.roofRejections = 0;
            ABBandScope.terrainRefusedOutOfBand = 0;
            ABBandScope.terrainRefusedVoid = 0;
            ABBandScope.terrainRefusedWaterAtDrop = 0;
            ABBandScope.terrainRefusedMountainTopOrRooftop = 0;
            ABBandBiomeTerrain.Reset();
            ABBandMutators.workersRun = 0;
            if (map == null || bands == null || !bands.Banded)
            {
                return;
            }

            Active = true;
            try
            {
                try
                {
                    map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
                }
                catch (Exception ex)
                {
                    ABLog.Dev("Band dressing: region rebuild declined (" + ex.Message + "); continuing with whatever regions exist.");
                }

                floorReservations.Clear();
                if (FeaturesEnabled)
                {
                    ABSharedGeysers.BeginDressing(map, bands);
                }
                for (int i = 0; i < bands.bandCount; i++)
                {
                    if (i != bands.surfaceBand)
                    {
                        CellRect rect = bands.RectOfBand(i);
                        bool sky = i > bands.surfaceBand;
                        Stopwatch stopwatch = Stopwatch.StartNew();
                        if (FeaturesEnabled && sky)
                        {
                            DressTerrain(map, bands, i, rect);
                        }
                        // Vanilla's order: pollution, scatterers and plants, snow.
                        if (sky)
                        {
                            ABFloorCover.Run<GenStep_Pollution>(map, i, rect);
                        }
                        if (FeaturesEnabled)
                        {
                            DressFeatures(map, bands, i, rect, sky);
                        }

                        DressFlora(map, bands, i, sky);
                        if (sky)
                        {
                            ABFloorCover.Run<GenStep_Snow>(map, i, rect);
                        }

                        ABGenProfile.Phase("BandDressing band " + i, stopwatch.Elapsed.TotalMilliseconds);
                    }
                }
                if (FeaturesEnabled)
                {
                    ABSharedGeysers.FinishDressing(map, bands, floorReservations);
                }

                lastSummary = stepsRun + " genstep run(s), " + ABBandMutators.workersRun + " mutator run(s), " + ABBandBiomeTerrain.cellsPainted + " biome terrain cell(s) on " + ABBandBiomeTerrain.bandsPainted + " band(s), " + thingsPlaced + " thing(s), " + plantsPlaced + " plant(s), " + ABBandScope.airRejections + " open-air cell(s) refused, " + ABBandScope.roofRejections + " rooftop spawn(s) refused, terrain writes refused: " + ABBandScope.terrainRefusedVoid + " void / " + ABBandScope.terrainRefusedOutOfBand + " out-of-band / " + ABBandScope.terrainRefusedWaterAtDrop + " water-at-drop / " + ABBandScope.terrainRefusedMountainTopOrRooftop + " mountain top, rooftop or wall top";
                ABLog.Dev("Band dressing complete: " + lastSummary + ".");
            }
            catch (Exception ex3)
            {
                Log.Error("[As above, So below] V2: band dressing failed: " + ex3);
            }
            finally
            {
                Active = false;
                ABBandScope.AssertNoneOutstanding("band dressing");
            }
        }

        /// <summary>Biome patches and the tile's mutators on an upper floor, before anything stands on it.
        /// Basements are vanilla underground floors: ABBasementGen gave them their terrain, and the
        /// surface tile's mutators do not apply there.</summary>
        private static void DressTerrain(Map map, ABBandMap bands, int band, CellRect rect)
        {
            ABBandScope.Push(map, rect, true, guardTerrain: true);
            try
            {
                // Mutators last, so a hot spring cuts through the biome's lava or marsh.
                ABBandBiomeTerrain.PaintBand(map, rect, ABBandRocks.BiomeOfBand(map, bands, band), band);
                ABBandMutators.DressBand(map, band);
            }
            catch (Exception e)
            {
                ABLog.Dev("Band dressing: mutator pass failed on band " + band + ": "
                    + e.Message);
            }
            finally
            {
                ABBandScope.Pop();
            }
        }

        private static void DressFeatures(Map map, ABBandMap bands, int band, CellRect rect, bool sky)
        {
            // Native scatterers may reserve a rectangle. Reservations from the ground
            // must survive replay, and each floor needs its own list for step-to-step spacing.
            List<CellRect> groundReservations = MapGenerator.UsedRects;
            var reservations = new List<CellRect>();
            floorReservations[band] = reservations;
            MapGenerator.SetVar(MapGenerator.UsedRectsName, reservations);
            try
            {
                ReplayScatters(map, band, rect, sky, sky ? null : ABBasementBiomes.ProfileFor(bands.basementBiome));
            }
            finally
            {
                MapGenerator.SetVar(MapGenerator.UsedRectsName, groundReservations);
            }
        }

        private static void ReplayScatters(Map map, int band, CellRect rect, bool sky, ABBasementBiomeDef profile)
        {
            for (int i = 0; i < ranSteps.Count; i++)
            {
                GenStepDef def = ranSteps[i].def;
                GenStep step = def?.genStep;
                // ABBasementGen already ran the biome's own formations on this floor.
                if (!Eligible(def, step) || ABBasementGen.IsFormation(profile, def))
                {
                    continue;
                }
                int before = map.listerThings.AllThings.Count;
                Patch_GenStep_Scatterer_ABBandScopeCell.ResetSweepBudget();
                ABFloorGenScope chunks = null;
                if (step is GenStep_RockChunks)
                {
                    chunks = new ABFloorGenScope(map, rect, rejectAir: sky, rockChunks: true);
                }
                else
                {
                    ABBandScope.Push(map, rect, sky, guardTerrain: true);
                }
                try
                {
                    if (chunks != null)
                    {
                        ShowRock(map, rect, sky, band, chunks);
                    }
                    // Vanilla reseeds per genstep so two maps with the same seed agree.
                    // Folding the band in keeps that property per band instead of giving
                    // every level of the stack an identical scatter (rule 19-adjacent: a
                    // shared seed is a shared answer).
                    Rand.PushState();
                    Rand.Seed = Gen.HashCombineInt(map.Tile.GetHashCode(),
                        Gen.HashCombineInt(def.index, band * 7919));
                    try
                    {
                        if (ABSharedGeysers.Handles(step))
                        {
                            ABSharedGeysers.PlaceFloorShare(map, band, rect, step, ranSteps[i].parms);
                        }
                        else
                        {
                            step.Generate(map, ranSteps[i].parms);
                        }
                    }
                    finally
                    {
                        Rand.PopState();
                    }
                    stepsRun++;
                }
                catch (Exception e)
                {
                    // One foreign scatterer throwing must not cost the band everything
                    // after it - the §98.b lesson, applied before it can bite again
                    // (rule 78: one try around N lookups makes N features one feature).
                    ABLog.Dev("Band dressing: genstep " + def.defName + " failed on band "
                        + band + " (ignored): " + e.Message);
                }
                finally
                {
                    if (chunks != null)
                    {
                        chunks.Dispose();
                    }
                    else
                    {
                        ABBandScope.Pop();
                    }
                }
                thingsPlaced += Mathf.Max(0, map.listerThings.AllThings.Count - before);
            }
        }

        /// <summary>Vanilla's plant step (GenStep_Plants) on one floor, with that floor's own plant
        /// spawner.</summary>
        private static void DressFlora(Map map, ABBandMap bands, int band, bool sky)
        {
            int placed = 0;
            try
            {
                ABFloorPlants.OnFloor(map, bands, band, spawner =>
                {
                    float density = spawner.CurrentPlantDensityFactor;
                    if (sky)
                    {
                        density *= Mathf.Clamp(ABMod.Settings?.skyVegetationDensity ?? 1f, 0f, 2f);
                    }
                    if (density <= 0f)
                    {
                        placed = -1;
                        return;
                    }
                    List<IntVec3> cells = bands.RectOfBand(band).Cells.ToList();
                    float desired = 0f;
                    foreach (IntVec3 c in cells)
                    {
                        desired += spawner.GetDesiredPlantsCountAt(c, density);
                    }
                    cells.Shuffle();
                    foreach (IntVec3 c in cells)
                    {
                        // Vanilla never asks whether a plant can stand on the cell. A plant that
                        // ignores fertility could end up on open air.
                        if (!Rand.Chance(0.001f) && map.terrainGrid.TerrainAt(c) != ABDefOf.AB_OpenAir
                            && spawner.CheckSpawnWildPlantAt(c, density, desired, true))
                        {
                            placed++;
                        }
                    }
                });
            }
            catch (Exception e)
            {
                Log.Error(ABLog.Tag + " V2: planting floor " + band + " failed: " + e);
            }
            plantsPlaced += Mathf.Max(0, placed);
        }

        /// <summary>Shows vanilla's rock chunk step this floor's rock. It keeps chunks off cells with
        /// high elevation, and the generator's elevation grid describes the ground only.</summary>
        private static void ShowRock(Map map, CellRect rect, bool sky, int band, ABFloorGenScope scope)
        {
            if (!sky)
            {
                // Vanilla ignores elevation underground and looks for the rock itself.
                scope.MakeUnderground(ABBandRocks.BiomeOfBand(map, ABBands.CompOf(map), band));
                return;
            }
            MapGenFloatGrid elevation = MapGenerator.Elevation;
            foreach (IntVec3 c in rect)
            {
                if (c.GetEdifice(map)?.def.building?.isNaturalRock == true)
                {
                    elevation[c] = 1f;
                }
            }
        }

        // -------------------------------------------------------------------
        // Selection
        // -------------------------------------------------------------------

        internal static bool Eligible(GenStepDef def, GenStep step)
        {
            if (def == null || step == null)
            {
                return false;
            }

            Type type = step.GetType();
            if (type == typeof(GenStep_RockChunks))
            {
                return true;
            }
            if (!(step is GenStep_Scatterer scatterer) || scatterer.isJunk
                || scatterer.nearPlayerStart || scatterer.nearMapCenter)
            {
                return false;
            }
            if (def.GetModExtension<ABBandScatterExtension>() != null)
            {
                return true;
            }

            if (type != typeof(GenStep_ScatterThings) && type != typeof(GenStep_ScatterGroup)
                && type != typeof(GenStep_ScatterGeysers) && type != typeof(GenStep_GeothermalVents)
                && type != typeof(GenStep_ScatterCaveDebris) && type != typeof(GenStep_ScatterRoadDebris))
            {
                return false;
            }

            // Item placement can merge with a stack through GenPlace without going through
            // GenSpawn. The native routines above cover buildings, plants and floor filth.
            return !(step is GenStep_ScatterThings single && single.thingDef?.category == ThingCategory.Item);
        }

    }

    /// <summary>
    /// Runs vanilla's scatterers and rock chunks on the ground alone. Vanilla works out their number from the
    /// map's width, which is already right for one floor; the other floors get their own run in <see cref="ABBandDressing"/>.
    /// A step that replaces Generate without calling the base is not covered.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_GenStep_ABSurfaceBandScope
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GenStep_Scatterer),
                nameof(GenStep_Scatterer.Generate));
            yield return AccessTools.Method(typeof(GenStep_RockChunks),
                nameof(GenStep_RockChunks.Generate));
        }

        private static void Prefix(GenStep __instance, Map map, MethodBase __originalMethod, out bool __state)
        {
            __state = false;
            // Every scatterer Generate passes through here - vanilla's own pass AND the
            // dressing pass's re-runs - which makes it the one place that can give the
            // exhaustive cell sweep a per-CALL budget instead of a per-instance one.
            Patch_GenStep_Scatterer_ABBandScopeCell.ResetSweepBudget();
            try
            {
                if (ABBandScope.Active || map == null)
                {
                    // Already scoped: a gravship destination, or the dressing pass.
                    if (ABBandScope.AppliesTo(map) && __originalMethod.DeclaringType == typeof(GenStep_RockChunks))
                    {
                        ABBandScope.ScopeRockChunkTerrain = true;
                    }
                    return;
                }
                if (!ABRandomFloors.TryGenerationRect(map, out CellRect surface))
                {
                    return; // ordinary unbanded generation
                }
                ABBandScope.Push(map, surface, false,
                    rockChunkPlacement: __originalMethod.DeclaringType == typeof(GenStep_RockChunks));
                // Patch_VanillaBounds_ABFloorEdge ends the map at the floor's edge for these two, so
                // they keep vanilla's search and are cut off or refused there, as at a map edge.
                ABBandScope.FloorIsMap = __instance.GetType() == typeof(GenStep_ScatterRuinsSimple)
                    || __instance.GetType() == typeof(GenStep_ScatterShrines);
                __state = true;
            }
            catch
            {
                __state = false;
            }
        }
        private static Exception Finalizer(Exception __exception, Map map, bool __state)
        {
            if (ABBandScope.AppliesTo(map))
            {
                ABBandScope.ScopeRockChunkTerrain = false;
            }
            if (__state)
            {
                try
                {
                    ABBandScope.Pop();
                }
                catch (Exception ex)
                {
                    Log.WarningOnce("[As above, So below] V2: band scope pop threw: " + ex.Message, 11218692);
                }
            }

            return __exception;
        }

    }
}
