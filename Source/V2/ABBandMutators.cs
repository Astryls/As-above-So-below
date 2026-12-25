using System;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using Verse;
using Verse.Noise;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Repeats the tile's landmark terrain on upper floors, one call to TileMutatorWorker.GeneratePostTerrain per mutator.
    /// The other hooks shape the ground's mountains, place structures or run after the fog, and stay on the ground.
    /// Anything that is not listed below runs, so other mods' terrain appears upstairs too.
    /// </summary>
    internal static class ABBandMutators
    {
        /// <summary>The ground's own water, caves and landforms. Mutators derived from these stay on the ground as well.</summary>
        private static readonly Type[] GroundWorkers =
        {
            typeof(TileMutatorWorker_Coast), typeof(TileMutatorWorker_River), typeof(TileMutatorWorker_Lake),
            typeof(TileMutatorWorker_Caves), typeof(TileMutatorWorker_Crevasse), typeof(TileMutatorWorker_Dunes),
            typeof(TileMutatorWorker_IceDunes),
        };

        /// <summary>The same for mods whose workers derive straight from TileMutatorWorker.</summary>
        private static readonly string[] GroundWorkersOfMods =
        {
            "GeologicalLandforms.TileMutatorWorker_Landform",
            // Vanilla Landmarks Expanded
            "VanillaExplorationExpanded.TileMutatorWorker_CalmBasin",
            "VanillaExplorationExpanded.TileMutatorWorker_Crater",
            "VanillaExplorationExpanded.TileMutatorWorker_DetachedIceberg",
            "VanillaExplorationExpanded.TileMutatorWorker_GreaterTerraformingScar",
            "VanillaExplorationExpanded.TileMutatorWorker_LoneIsland",
            "VanillaExplorationExpanded.TileMutatorWorker_PebbleDunes",
            "VanillaExplorationExpanded.TileMutatorWorker_PermafrostBasin",
            "VanillaExplorationExpanded.TileMutatorWorker_QuicksandDunes",
        };

        internal static int workersRun;

        /// <summary>Whether the worker has its own GeneratePostTerrain. Skips the empty base method.</summary>
        private static bool ImplementsPostTerrain(TileMutatorWorker worker)
        {
            try
            {
                MethodInfo m = worker.GetType().GetMethod(
                    nameof(TileMutatorWorker.GeneratePostTerrain),
                    BindingFlags.Instance | BindingFlags.Public);
                return m != null && m.DeclaringType != typeof(TileMutatorWorker);
            }
            catch
            {
                return true; // cannot tell - let it run, the guard bounds it anyway
            }
        }

        internal static bool Enabled => ABMod.Settings?.bandLandmarks ?? true;

        private static bool Cleared(TileMutatorWorker worker)
        {
            if (worker == null)
            {
                return false;
            }
            for (int i = 0; i < GroundWorkers.Length; i++)
            {
                if (GroundWorkers[i].IsInstanceOfType(worker))
                {
                    return false;
                }
            }
            for (Type type = worker.GetType(); type != typeof(TileMutatorWorker); type = type.BaseType)
            {
                if (Array.IndexOf(GroundWorkersOfMods, type.FullName) >= 0)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Runs the tile's mutators on one floor, inside its scope. Must come before scattering and planting,
        /// which check the terrain.</summary>
        internal static void DressBand(Map map, int band)
        {
            if (!Enabled || map?.TileInfo == null)
            {
                return;
            }
            List<TileMutatorDef> mutators = map.TileInfo.Mutators as List<TileMutatorDef>
                ?? new List<TileMutatorDef>(map.TileInfo.Mutators);
            if (mutators.Count == 0)
            {
                return;
            }
            if (!ABBandLocal.TryBandGeometry(map, out _, out int slot, out int offset))
            {
                return;
            }
            for (int i = 0; i < mutators.Count; i++)
            {
                TileMutatorWorker worker = mutators[i]?.Worker;
                if (!Cleared(worker) || !ImplementsPostTerrain(worker))
                {
                    continue;
                }
                List<KeyValuePair<FieldInfo, ModuleBase>> saved = WrapNoiseFields(worker, slot, offset);
                try
                {
                    worker.GeneratePostTerrain(map);
                    workersRun++;
                    ABLog.Dev("Band dressing: mutator " + mutators[i].defName + " ("
                        + worker.GetType().Name + ") re-run on band " + band + ".");
                }
                catch (Exception e)
                {
                    ABLog.Dev("Band dressing: mutator " + mutators[i].defName
                        + " failed on band " + band + " (ignored): " + e.Message);
                }
                finally
                {
                    RestoreNoiseFields(worker, saved);
                    // The worker belongs to its def and is used again after this map.
                }
            }
        }

        /// <summary>Shifts the worker's noise fields to this floor. Mutators centre them on the ground and sample them
        /// by map position. A field that is already shifted is left alone.</summary>
        private static List<KeyValuePair<FieldInfo, ModuleBase>> WrapNoiseFields(
            TileMutatorWorker worker, int slot, int offset)
        {
            List<KeyValuePair<FieldInfo, ModuleBase>> saved = null;
            try
            {
                FieldInfo[] fields = worker.GetType().GetFields(BindingFlags.Instance
                    | BindingFlags.Public | BindingFlags.NonPublic);
                for (int i = 0; i < fields.Length; i++)
                {
                    if (!typeof(ModuleBase).IsAssignableFrom(fields[i].FieldType))
                    {
                        continue;
                    }
                    ModuleBase current = fields[i].GetValue(worker) as ModuleBase;
                    if (current == null || current is ABBandLocal.BandLocalModule)
                    {
                        continue;
                    }
                    (saved ?? (saved = new List<KeyValuePair<FieldInfo, ModuleBase>>()))
                        .Add(new KeyValuePair<FieldInfo, ModuleBase>(fields[i], current));
                    fields[i].SetValue(worker, ABBandLocal.Wrap(current, slot, offset));
                }
            }
            catch (Exception e)
            {
                ABLog.Dev("Band dressing: could not rebind noise fields on "
                    + worker.GetType().Name + " (" + e.Message + "); running unwrapped.");
            }
            return saved;
        }

        private static void RestoreNoiseFields(TileMutatorWorker worker,
            List<KeyValuePair<FieldInfo, ModuleBase>> saved)
        {
            if (saved == null || worker == null)
            {
                return;
            }
            for (int i = 0; i < saved.Count; i++)
            {
                try
                {
                    saved[i].Key.SetValue(worker, saved[i].Value);
                }
                catch (Exception e)
                {
                    Log.Warning(ABLog.Tag + " could not restore mutator noise field "
                        + saved[i].Key.Name + " on " + worker.GetType().Name + " ("
                        + e.Message + "); it stays band-local for the rest of this session.");
                }
            }
        }
    }
}
