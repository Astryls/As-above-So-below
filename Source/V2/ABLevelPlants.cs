using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Vanilla's wild plant spawner for one level. Levels share a map, so the map's own spawner
    /// mixes their biomes, plant counts and sizes. Each level gets a spawner of its own, and
    /// <see cref="Patch_WildPlantSpawner_ABLevelReads"/> makes vanilla's code read the level
    /// wherever it would read the whole map.
    /// </summary>
    internal sealed class ABLevelPlants : WildPlantSpawner
    {
        internal readonly ABMapPlants owner;

        internal readonly CellRect rect;

        /// <summary>The level's own biome, or null when it uses the tile's.</summary>
        internal readonly BiomeDef biome;

        internal readonly Dictionary<ThingDef, int> counts = new Dictionary<ThingDef, int>();

        internal int total;

        internal int refreshedAt;

        private readonly Map map;

        private readonly Dictionary<Region, (float desired, int cells)> edgeRegions =
            new Dictionary<Region, (float desired, int cells)>();

        private static readonly Func<WildPlantSpawner, bool> anyIgnoreFertility =
            AccessTools.MethodDelegate<Func<WildPlantSpawner, bool>>(
                AccessTools.PropertyGetter(typeof(WildPlantSpawner), "HaveAnyPlantsWhichIgnoreFertility"));

        internal ABLevelPlants(Map map, ABMapPlants owner, CellRect rect, BiomeDef biome) : base(map)
        {
            this.map = map;
            this.owner = owner;
            this.rect = rect;
            this.biome = biome;
            refreshedAt = Find.TickManager.TicksGame;
        }

        /// <summary>Vanilla's GetDesiredPlantsCountIn, for the part of the region on this level.</summary>
        internal float DesiredInside(Region reg, IntVec3 forCell, float plantDensityFactor)
        {
            if (!edgeRegions.TryGetValue(reg, out (float desired, int cells) inside))
            {
                foreach (IntVec3 cell in reg.Cells)
                {
                    if (rect.Contains(cell))
                    {
                        inside.desired += GetBaseDesiredPlantsCountAt(cell);
                        inside.cells++;
                    }
                }
                edgeRegions[reg] = inside;
            }
            float fertility = map.fertilityGrid.FertilityAt(forCell);
            if (fertility <= 0f && anyIgnoreFertility(this))
            {
                fertility = 1f;
            }
            return Mathf.Min(inside.desired * map.BiomeAt(forCell).plantDensity * plantDensityFactor * fertility,
                inside.cells);
        }

        internal void Count(ThingDef plant)
        {
            counts[plant] = counts.GetValueOrDefault(plant, 0) + 1;
            total++;
        }
    }

    /// <summary>The level spawners of one map.</summary>
    internal sealed class ABMapPlants
    {
        // Vanilla renews its totals once per pass over the map, which takes 10,000 ticks.
        private const int StaleTicks = 20000;

        private static readonly ConditionalWeakTable<WildPlantSpawner, ABMapPlants> cache =
            new ConditionalWeakTable<WildPlantSpawner, ABMapPlants>();

        private static readonly AccessTools.FieldRef<WildPlantSpawner, bool> hasTotals =
            AccessTools.FieldRefAccess<WildPlantSpawner, bool>("hasWholeMapNumDesiredPlantsCalculated");

        private static readonly AccessTools.FieldRef<WildPlantSpawner, float> desiredPlants =
            AccessTools.FieldRefAccess<WildPlantSpawner, float>("calculatedWholeMapNumDesiredPlants");

        private readonly Dictionary<int, ABLevelPlants> levels = new Dictionary<int, ABLevelPlants>();

        private IntVec3[] order;

        private int countedPlants = -1;

        /// <summary>The spawner for this cell's level, or null on a map without levels.</summary>
        internal static ABLevelPlants At(WildPlantSpawner spawner, Map map, IntVec3 cell)
        {
            ABBandMap bands = ABBands.CompOf(map);
            if (bands != null && bands.Banded)
            {
                ABLevelPlants level = cache.GetOrCreateValue(spawner).Level(map, bands, bands.BandOf(cell));
                return level.rect.Contains(cell) ? level : null;
            }
            // The surface is planted before the map is split into levels.
            return ABBandedGeneration.TryPendingSurfaceRect(map, out CellRect surface, out _)
                && surface.Contains(cell)
                ? cache.GetOrCreateValue(spawner).Level(map, -1, surface, null)
                : null;
        }

        internal static ABLevelPlants Surface(WildPlantSpawner spawner, Map map)
        {
            ABBandMap bands = ABBands.CompOf(map);
            return bands != null && bands.Banded
                ? cache.GetOrCreateValue(spawner).Level(map, bands, bands.surfaceBand)
                : null;
        }

        internal ABLevelPlants Level(Map map, ABBandMap bands, int band)
        {
            CellRect rect = bands.RectOfBand(band);
            bool usesTileBiome = band == bands.surfaceBand
                || (band > bands.surfaceBand && ABMod.Settings != null && ABMod.Settings.skyBiomeInherit)
                || ABOrbitRules.InVacuum(map);
            return Level(map, band, rect,
                usesTileBiome ? null : ABBandEnv.BiomeOverride(map, bands, rect.CenterCell));
        }

        private ABLevelPlants Level(Map map, int key, CellRect rect, BiomeDef biome)
        {
            if (!levels.TryGetValue(key, out ABLevelPlants level) || level.rect != rect
                || level.biome != biome)
            {
                if (key >= 0)
                {
                    levels.Remove(-1);
                }
                levels[key] = level = new ABLevelPlants(map, this, rect, biome);
                countedPlants = -1;
            }
            return level;
        }

        internal static float Desired(ABLevelPlants level)
        {
            int now = Find.TickManager.TicksGame;
            if (now - level.refreshedAt > StaleTicks)
            {
                level.refreshedAt = now;
                hasTotals(level) = false;
            }
            _ = level.CachedChanceFromDensity;
            return desiredPlants(level);
        }

        /// <summary>Keeps every level's plant counts in step with the map's.</summary>
        internal void Recount(ListerThings lister)
        {
            List<Thing> plants = lister.ThingsInGroup(ThingRequestGroup.NonStumpPlant);
            if (plants.Count == countedPlants)
            {
                return;
            }
            countedPlants = plants.Count;
            foreach (ABLevelPlants level in levels.Values)
            {
                level.counts.Clear();
                level.total = 0;
            }
            foreach (Thing plant in plants)
            {
                foreach (ABLevelPlants level in levels.Values)
                {
                    if (level.rect.Contains(plant.Position))
                    {
                        level.Count(plant.def);
                        break;
                    }
                }
            }
        }

        internal void Added(ABLevelPlants level, Plant plant)
        {
            if (plant != null && countedPlants >= 0)
            {
                level.Count(plant.def);
                countedPlants++;
            }
        }

        internal IntVec3 CellInRandomOrder(CellRect rect, int index)
        {
            if (order == null || order.Length != rect.Area)
            {
                order = new CellRect(0, 0, rect.Width, rect.Height).Cells.InRandomOrder().ToArray();
            }
            return rect.Min + order[index];
        }
    }

    /// <summary>Replaces the whole-map reads inside vanilla's spawner.</summary>
    [HarmonyPatch]
    internal static class Patch_WildPlantSpawner_ABLevelReads
    {
        private static readonly string[] methods =
        {
            "CachePlantCommonalitiesIfShould", "GetCommonalityOfPlant", "GetCommonalityPctOfPlant",
            "PlantChoiceWeight", "SaturatedAt", "WildPlantSpawnerTickInternal",
            "get_CurrentWholeMapNumDesiredPlants", "get_CurrentWholeMapNumNonZeroFertilityCells"
        };

        private static readonly Dictionary<MethodInfo, MethodInfo> reads = new Dictionary<MethodInfo, MethodInfo>
        {
            [AccessTools.PropertyGetter(typeof(Map), nameof(Map.Biome))] = Read(nameof(Biome)),
            [AccessTools.PropertyGetter(typeof(Map), nameof(Map.Biomes))] = Read(nameof(Biomes)),
            [AccessTools.PropertyGetter(typeof(Map), nameof(Map.Area))] = Read(nameof(Area)),
            [AccessTools.PropertyGetter(typeof(Map), nameof(Map.Size))] = Read(nameof(Size)),
            [AccessTools.Method(typeof(MapGenUtility), nameof(MapGenUtility.IsMixedBiome))] = Read(nameof(IsMixedBiome)),
            [AccessTools.Method(typeof(CellRect), nameof(CellRect.WholeMap))] = Read(nameof(WholeMap)),
            [AccessTools.Method(typeof(MapCellsInRandomOrder), nameof(MapCellsInRandomOrder.Get))] = Read(nameof(Cell)),
            [AccessTools.Method(typeof(ListerThings), nameof(ListerThings.ThingsOfDef))] = Read(nameof(CountOfDef)),
            [AccessTools.Method(typeof(ListerThings), nameof(ListerThings.ThingsInGroup))] = Read(nameof(CountInGroup))
        };

        private static readonly MethodInfo listCount =
            AccessTools.PropertyGetter(typeof(List<Thing>), nameof(List<Thing>.Count));

        private static readonly HashSet<string> done = new HashSet<string>();

        /// <summary>False when a game update moved any of the reads. Vanilla then runs as is.</summary>
        internal static bool Ready => done.Count == methods.Length;

        private static MethodInfo Read(string name) =>
            AccessTools.Method(typeof(Patch_WildPlantSpawner_ABLevelReads), name);

        private static IEnumerable<MethodBase> TargetMethods() =>
            methods.Select(name => (MethodBase)AccessTools.Method(typeof(WildPlantSpawner), name));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase original)
        {
            List<CodeInstruction> code = instructions.ToList();
            bool replaced = false;
            for (int i = 0; i < code.Count; i++)
            {
                if (!(code[i].operand is MethodInfo called) || !reads.TryGetValue(called, out MethodInfo read))
                {
                    continue;
                }
                bool counts = read.ReturnType == typeof(int) && called.DeclaringType == typeof(ListerThings);
                if (counts && !code[i + 1].Calls(listCount))
                {
                    done.Remove(original.Name);
                    return code;
                }
                code[i].opcode = OpCodes.Ldarg_0;
                code[i].operand = null;
                code.Insert(i + 1, new CodeInstruction(OpCodes.Call, read));
                if (counts)
                {
                    code.RemoveAt(i + 2);
                }
                replaced = true;
            }
            if (replaced)
            {
                done.Add(original.Name);
            }
            else
            {
                done.Remove(original.Name);
            }
            return code;
        }

        private static BiomeDef Biome(Map map, WildPlantSpawner spawner) =>
            (spawner as ABLevelPlants)?.biome ?? map.Biome;

        private static IEnumerable<BiomeDef> Biomes(Map map, WildPlantSpawner spawner) =>
            spawner is ABLevelPlants level && level.biome != null ? new[] { level.biome } : map.Biomes;

        private static bool IsMixedBiome(Map map, WildPlantSpawner spawner) =>
            (spawner as ABLevelPlants)?.biome == null && MapGenUtility.IsMixedBiome(map);

        private static int Area(Map map, WildPlantSpawner spawner) =>
            spawner is ABLevelPlants level ? level.rect.Area : map.Area;

        private static IntVec3 Size(Map map, WildPlantSpawner spawner) =>
            spawner is ABLevelPlants level ? new IntVec3(level.rect.Width, 1, level.rect.Height) : map.Size;

        private static CellRect WholeMap(Map map, WildPlantSpawner spawner) =>
            spawner is ABLevelPlants level ? level.rect : CellRect.WholeMap(map);

        private static IntVec3 Cell(MapCellsInRandomOrder cells, int index, WildPlantSpawner spawner) =>
            spawner is ABLevelPlants level ? level.owner.CellInRandomOrder(level.rect, index) : cells.Get(index);

        private static int CountOfDef(ListerThings lister, ThingDef def, WildPlantSpawner spawner)
        {
            if (!(spawner is ABLevelPlants level))
            {
                return lister.ThingsOfDef(def).Count;
            }
            level.owner.Recount(lister);
            return level.counts.GetValueOrDefault(def, 0);
        }

        private static int CountInGroup(ListerThings lister, ThingRequestGroup group, WildPlantSpawner spawner)
        {
            if (!(spawner is ABLevelPlants level))
            {
                return lister.ThingsInGroup(group).Count;
            }
            level.owner.Recount(lister);
            return level.total;
        }
    }

    /// <summary>Sends the map spawner's work to the spawner of the level it concerns.</summary>
    [HarmonyPatch(typeof(WildPlantSpawner))]
    internal static class Patch_WildPlantSpawner_ABLevelRouting
    {
        private static readonly Action<WildPlantSpawner> tick = AccessTools.MethodDelegate<Action<WildPlantSpawner>>(
            AccessTools.Method(typeof(WildPlantSpawner), "WildPlantSpawnerTickInternal"));

        private static bool Skip(WildPlantSpawner spawner) =>
            spawner is ABLevelPlants || !Patch_WildPlantSpawner_ABLevelReads.Ready || !ABGuard.On(ABGuard.Flora);

        private static bool Failed(Exception e)
        {
            ABGuard.Disable(ABGuard.Flora, e, "V2 per-level wild plants");
            return true;
        }

        // Last, so a mod that replaces the whole tick still can. Biomes! Caverns does on its cavern tiles.
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyPatch("WildPlantSpawnerTickInternal")]
        private static bool Tick(WildPlantSpawner __instance, Map ___map)
        {
            if (Skip(__instance))
            {
                return true;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(___map);
                if (bands == null || !bands.Banded)
                {
                    return true;
                }
                for (int band = 0; band < bands.bandCount; band++)
                {
                    ABLevelPlants level = ABMapPlants.At(__instance, ___map, bands.RectOfBand(band).CenterCell);
                    level.refreshedAt = Find.TickManager.TicksGame;
                    tick(level);
                }
                return false;
            }
            catch (Exception e)
            {
                return Failed(e);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(WildPlantSpawner.CheckSpawnWildPlantAt))]
        private static bool CheckSpawn(WildPlantSpawner __instance, Map ___map, IntVec3 c,
            float plantDensityFactor, bool setRandomGrowth, ref bool __result)
        {
            if (Skip(__instance))
            {
                return true;
            }
            try
            {
                ABLevelPlants level = ABMapPlants.At(__instance, ___map, c);
                if (level == null)
                {
                    return true;
                }
                __result = level.CheckSpawnWildPlantAt(c, plantDensityFactor, ABMapPlants.Desired(level),
                    setRandomGrowth);
                return false;
            }
            catch (Exception e)
            {
                return Failed(e);
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(WildPlantSpawner.CheckSpawnWildPlantAt))]
        private static void Spawned(WildPlantSpawner __instance, Map ___map, IntVec3 c, bool __result)
        {
            if (__result && __instance is ABLevelPlants level)
            {
                level.owner.Added(level, c.GetPlant(___map));
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(WildPlantSpawner.GetBaseDesiredPlantsCountAt))]
        private static bool BaseDesired(WildPlantSpawner __instance, Map ___map, IntVec3 c, ref float __result)
        {
            if (Skip(__instance))
            {
                return true;
            }
            try
            {
                ABLevelPlants level = ABMapPlants.At(__instance, ___map, c);
                if (level == null)
                {
                    return true;
                }
                __result = level.GetBaseDesiredPlantsCountAt(c);
                return false;
            }
            catch (Exception e)
            {
                return Failed(e);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(WildPlantSpawner.GetDesiredPlantsCountAt))]
        private static bool DesiredAt(WildPlantSpawner __instance, Map ___map, IntVec3 forCell,
            float plantDensityFactor, ref float __result)
        {
            if (Skip(__instance))
            {
                return true;
            }
            try
            {
                ABLevelPlants level = ABMapPlants.At(__instance, ___map, forCell);
                if (level == null)
                {
                    return true;
                }
                __result = level.GetDesiredPlantsCountAt(forCell, plantDensityFactor);
                return false;
            }
            catch (Exception e)
            {
                return Failed(e);
            }
        }

        // Pasture estimates read this from the map's spawner, which no longer keeps its own totals.
        [HarmonyPrefix]
        [HarmonyPatch(nameof(WildPlantSpawner.CachedChanceFromDensity), MethodType.Getter)]
        private static bool ChanceFromDensity(WildPlantSpawner __instance, Map ___map, ref float __result)
        {
            if (Skip(__instance))
            {
                return true;
            }
            try
            {
                ABLevelPlants surface = ABMapPlants.Surface(__instance, ___map);
                if (surface == null)
                {
                    return true;
                }
                ABMapPlants.Desired(surface);
                __result = surface.CachedChanceFromDensity;
                return false;
            }
            catch (Exception e)
            {
                return Failed(e);
            }
        }

        // While the surface is planted, regions still run across its edges.
        [HarmonyPrefix]
        [HarmonyPatch(nameof(WildPlantSpawner.GetDesiredPlantsCountIn))]
        private static bool DesiredIn(WildPlantSpawner __instance, Region reg, IntVec3 forCell,
            float plantDensityFactor, ref float __result)
        {
            if (!(__instance is ABLevelPlants level) || reg.extentsClose.FullyContainedWithin(level.rect))
            {
                return true;
            }
            __result = level.DesiredInside(reg, forCell, plantDensityFactor);
            return false;
        }
    }
}
