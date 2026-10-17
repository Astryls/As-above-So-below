using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Vanilla's `PathGridJob.Execute` for one run of live cells, in this assembly (card #1147).
    ///
    /// Run #2 measured the live half of the grid job at about 180 ns a cell on 1.7, against
    /// about 4 ns for a plain write. The runtime config lists Assembly-CSharp as the only
    /// JIT-patchable assembly, which keeps its small private helpers (CellIsPassable,
    /// DestroyableBuilding, CostForCell, the CellIndices indexer) as real calls; this copy
    /// lives outside that list, hoists every per-job constant (traverse mode, tuning, which
    /// optional grids are present) out of the loop, and calls only UnityStubs accessors.
    ///
    /// ⚠ IT MUST STAY VANILLA'S DECISION LIST, IN VANILLA'S ORDER, WITH VANILLA'S ARITHMETIC.
    /// Every line below names the vanilla line it stands for. The float expressions are the
    /// same expressions (ushort -> int -> float, times the tuning float, Mathf.RoundToInt,
    /// which is the same UnityStubs function vanilla calls), so they round identically.
    /// `AB2: bench path grid air skip` compares the whole output against vanilla's job on
    /// every cell; a single mismatch there means this file is wrong.
    ///
    /// ⚠ A MOD THAT PATCHES THE VANILLA JOB IS NOT OVERRULED. If anything has a Harmony
    /// patch on Execute, CellIsPassable, DestroyableBuilding or CostForCell, Usable is
    /// false and live runs go through vanilla's own Execute instead.
    /// </summary>
    public static class ABPathGridFastEval
    {
        // Off by default. Run #4 measured it warm: 19.5 ns per live cell against vanilla's
        // 9.5 ns once the tiered JIT has optimised vanilla's Execute (by the 11th grid job).
        // It only won on the first ten jobs after load, when vanilla still runs unoptimised
        // code. Kept behind the dev toggle so the comparison can be repeated.
        public static bool Enabled = false;

        private static bool checkedForeign;

        private static bool foreignPatched;

        internal static string foreignOwners = "";

        public static bool Usable => Enabled && !ForeignPatched;

        /// <summary>Checked once, at the first banded grid job: Harmony patches go in at
        /// startup.</summary>
        public static bool ForeignPatched
        {
            get
            {
                if (!checkedForeign)
                {
                    checkedForeign = true;
                    foreach (string name in new[] { "Execute", "CellIsPassable", "DestroyableBuilding", "CostForCell" })
                    {
                        MethodInfo m = AccessTools.Method(typeof(PathGridJob), name);
                        if (m == null)
                        {
                            foreignPatched = true;
                            foreignOwners += " (" + name + " missing)";
                            continue;
                        }
                        Patches info = Harmony.GetPatchInfo(m);
                        if (info != null && info.Owners.Count > 0)
                        {
                            foreignPatched = true;
                            foreignOwners += " " + name + ": " + string.Join(", ", info.Owners) + ";";
                        }
                    }
                    if (foreignPatched)
                    {
                        Log.Warning(ABLog.Tag + " path grid fast evaluator stands down: PathGridJob is"
                            + " patched or changed (" + foreignOwners.Trim() + "). Live cells use"
                            + " vanilla's own Execute.");
                    }
                }
                return foreignPatched;
            }
        }

        // Straight to optimised code: the tiered JIT's first tier is unoptimised, and a method
        // called a few hundred times per grid job can sit there a long while.
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal static void EvaluateLive(ref PathGridJob job, int start, int end)
        {
            var tp = job.traverseParams;
            var tuning = job.tuning;
            var grid = job.grid;
            var pathGridDirect = job.pathGridDirect;
            var building = job.building;
            var buildingDestroyable = job.buildingDestroyable;
            var player = job.player;
            var fence = job.fence;
            var water = job.water;
            var perceptualCost = job.perceptualCost;
            var avoidGrid = job.avoidGrid;
            var allowedGrid = job.allowedGrid;
            var buildingHitPoints = job.buildingHitPoints;
            var factionCosts = job.factionCosts;
            var persistentDanger = job.persistentDanger;
            var darknessDanger = job.darknessDanger;
            var lordGrid = job.lordGrid;
            var fogged = job.fogged;
            var custom = job.custom;

            // Execute's first two lines.
            bool passAllDestroyableThings = tp.mode == TraverseMode.PassAllDestroyableThings
                || tp.mode == TraverseMode.PassAllDestroyableThingsNotWater;
            bool passWater = tp.mode != TraverseMode.NoPassClosedDoorsOrWater
                && tp.mode != TraverseMode.PassAllDestroyableThingsNotWater;
            bool fenceMakesDestroyable = tp.fenceBlocked && tp.canBashFences;
            bool fenceBlocksOutright = tp.fenceBlocked && !tp.canBashFences;
            bool playerOwnedOnly = tp.mode == TraverseMode.PassAllDestroyablePlayerOwnedThings;
            bool fenceDoorCost = tp.fenceBlocked && passAllDestroyableThings;
            bool hasCustom = custom.Length > 0;
            bool hasAvoid = avoidGrid.Length > 0;
            bool hasAllowed = allowedGrid.Length > 0;
            bool hasLord = lordGrid.Length > 0;
            bool waterCostMaybe = tuning.costWater >= 0;
            bool perceptualAlways = tuning.costWater <= 0;
            CellRect targetBuildable = tp.targetBuildable;
            bool noTargetBuildable = targetBuildable.Area == 0;
            int sizeX = job.indicies.SizeX;

            int x = start % sizeX;
            int z = start / sizeX;
            for (int index = start; index < end; index++, x++)
            {
                if (x == sizeX)
                {
                    x = 0;
                    z++;
                }
                int direct = pathGridDirect[index];

                // DestroyableBuilding(index)
                bool destroyable;
                if (direct < 10000)
                {
                    destroyable = false;
                }
                else if (fenceMakesDestroyable && fence.IsSet(index))
                {
                    destroyable = true;
                }
                else if (!building.IsSet(index) || !buildingDestroyable.IsSet(index))
                {
                    destroyable = false;
                }
                else if (playerOwnedOnly && player.IsSet(index))
                {
                    destroyable = true;
                }
                else
                {
                    destroyable = passAllDestroyableThings;
                }

                // CellIsPassable(index)
                if ((direct >= 10000 && !destroyable)
                    || (hasCustom && custom[index] >= 10000)
                    || (!passWater && water.IsSet(index))
                    || (fenceBlocksOutright && fence.IsSet(index)))
                {
                    grid[index] = 10000;
                    continue;
                }

                // CostForCell(index)
                int num;
                if (destroyable)
                {
                    num = tuning.costBlockedWallBase
                        + Mathf.RoundToInt((float)(int)buildingHitPoints[index] * tuning.costBlockedWallExtraPerHitPoint);
                }
                else if (!waterCostMaybe || !water.IsSet(index))
                {
                    num = direct;
                }
                else
                {
                    num = tuning.costWater;
                }
                if (perceptualAlways || !water.IsSet(index))
                {
                    num += perceptualCost[index];
                }
                if (hasAvoid)
                {
                    num += avoidGrid[index] * 8;
                }
                if (hasAllowed && !allowedGrid.IsSet(index))
                {
                    num += 600;
                }
                if (fenceDoorCost && fence.IsSet(index))
                {
                    num += tuning.costBlockedDoor
                        + Mathf.RoundToInt((float)(int)buildingHitPoints[index] * tuning.costBlockedDoorPerHitPoint);
                }
                if (noTargetBuildable || !(x >= targetBuildable.minX && x <= targetBuildable.maxX
                    && z >= targetBuildable.minZ && z <= targetBuildable.maxZ))
                {
                    num += factionCosts[index];
                }
                if (tp.avoidPersistentDanger && persistentDanger.IsSet(index))
                {
                    num += tuning.costDanger;
                }
                else if (tp.avoidDarknessDanger && darknessDanger.IsSet(index))
                {
                    num += tuning.costDanger;
                }
                if (hasLord && !lordGrid.IsSet(index))
                {
                    num += tuning.costOffLordWalkGrid;
                }
                if (tp.avoidFog && fogged.IsSet(index))
                {
                    num += 600;
                }
                if (hasCustom)
                {
                    num += custom[index];
                }
                grid[index] = num;
            }
        }
    }
}
