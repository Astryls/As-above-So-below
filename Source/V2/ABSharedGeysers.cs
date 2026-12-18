using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// One steam geyser count per banded colony (#101).
    ///
    /// The original generation pass rolls vanilla's count once, with the biome, mutator and any
    /// mod factors that <c>CalculateFinalCount</c> applies, and places half of it (rounded up)
    /// on the ground. Floor decoration then spreads what the ground did not place over the
    /// extra floors: an even split, with the remainder going to a seeded choice of floors. Each
    /// floor tries its share at the step's usual place in the replay; a floor that cannot place
    /// its share passes the rest to the next floor. Anything still left is retried after all
    /// floors are decorated, on floors that had room, and finally on the ground.
    ///
    /// Every attempt is the native scatterer under a floor scope, so its validators, spacing,
    /// clear-space lump, used-rect reservations and footprint checks all apply.
    ///
    /// The count is taken where <c>GenStep_ScatterThings.Generate</c> asks for it, after the
    /// full virtual call and any mod patches on <c>CalculateFinalCount</c>. A floor attempt
    /// skips that call and uses its request, so no count patch runs again per floor.
    /// Only steps that floor decoration replays (<c>ABBandDressing.Eligible</c>) are shared.
    /// </summary>
    internal static class ABSharedGeysers
    {
        private sealed class Budget
        {
            internal GenStepParams parms;
            internal int total;
            internal int groundShare;
            internal int groundPlaced;
            internal bool groundCounted;
            internal readonly Dictionary<int, int> quota = new Dictionary<int, int>();
            internal readonly Dictionary<int, int> floorPlaced = new Dictionary<int, int>();
            internal readonly HashSet<int> full = new HashSet<int>();
            internal readonly List<int> order = new List<int>();
            internal int carry;
            internal int retriedOnGround;
        }

        /// <summary>The outcome of one budget, for logs and tests.</summary>
        internal struct Report
        {
            internal string def;
            internal int total;
            internal int groundShare;
            internal int groundPlaced;
            internal int floorsPlaced;
            internal int groundRetryPlaced;
            internal int unplaced;
        }

        private static readonly Dictionary<GenStep_ScatterGeysers, Budget> budgets
            = new Dictionary<GenStep_ScatterGeysers, Budget>();

        internal static readonly List<Report> lastReports = new List<Report>();

        private static GenStep_ScatterGeysers forcedStep;

        private static int forcedCount;

        private static readonly AccessTools.FieldRef<GenStep_Scatterer, List<IntVec3>> UsedSpots =
            AccessTools.FieldRefAccess<GenStep_Scatterer, List<IntVec3>>("usedSpots");

        private static readonly AccessTools.FieldRef<GenStep_ScatterThings, IntVec3> ClusterCenter =
            AccessTools.FieldRefAccess<GenStep_ScatterThings, IntVec3>("clusterCenter");

        private static readonly AccessTools.FieldRef<GenStep_ScatterThings, int> LeftInCluster =
            AccessTools.FieldRefAccess<GenStep_ScatterThings, int>("leftInCluster");

        internal static int GroundShare(int total) => total <= 0 ? 0 : (total + 1) / 2;

        /// <summary>Splits <paramref name="remaining"/> over <paramref name="order"/>: everyone
        /// gets the even part and the first floors in the order get one more.</summary>
        internal static Dictionary<int, int> Split(int remaining, IList<int> order)
        {
            var quota = new Dictionary<int, int>();
            int n = order.Count;
            for (int i = 0; i < n; i++)
            {
                quota[order[i]] = n == 0 || remaining <= 0 ? 0 : remaining / n + (i < remaining % n ? 1 : 0);
            }
            return quota;
        }

        internal static void ClearGeneration()
        {
            budgets.Clear();
            forcedStep = null;
            forcedCount = 0;
        }

        internal static bool Handles(GenStep step) => Shares(step);

        /// <summary>True for the original pass of a stacked colony (or its map preview), when
        /// decoration will run on the extra floors.</summary>
        private static bool OriginalStackedPass(Map map, out bool real)
        {
            real = false;
            if (map == null || ABBandDressing.Active || ABBandScope.Active
                || !ABBandDressing.FeaturesEnabled
                || !ReferenceEquals(map, MapGenerator.mapBeingGenerated))
            {
                return false;
            }
            if (MapPreviewCompat.IsGeneratingMap(map))
            {
                return ABBandedGeneration.TryInferredSurfaceRect(map, out _, out _);
            }
            real = ABBandedGeneration.RealGenerationInFlight(map)
                && ABBandedGeneration.TryPendingSurfaceRect(map, out _, out _);
            return real;
        }

        private static readonly Func<GenStep_Scatterer, Map, int> CalculateFinalCount =
            AccessTools.MethodDelegate<Func<GenStep_Scatterer, Map, int>>(
                AccessTools.Method(typeof(GenStep_Scatterer), "CalculateFinalCount"), null, true);

        /// <summary>True once the count call in <c>GenStep_ScatterThings.Generate</c> is routed
        /// through <see cref="Count"/>. Without it no budget is made, so the ground keeps
        /// vanilla's whole count and the floors place none.</summary>
        internal static bool CountIntercepted { get; private set; }

        /// <summary>True when this step's count is shared across the colony's floors.</summary>
        internal static bool Shares(GenStep step) =>
            step is GenStep_ScatterGeysers && ABBandDressing.Eligible(step.def, step);

        /// <summary>Replaces <c>CalculateFinalCount(map)</c> in <c>GenStep_ScatterThings.Generate</c>.</summary>
        internal static int Count(GenStep_Scatterer step, Map map)
        {
            if (forcedStep != null && ReferenceEquals(step, forcedStep))
            {
                return forcedCount;
            }
            int result = CalculateFinalCount(step, map);
            try
            {
                if (step is GenStep_ScatterGeysers geysers && Shares(geysers)
                    && OriginalStackedPass(map, out bool real))
                {
                    int total = Math.Max(0, result);
                    result = GroundShare(total);
                    if (real)
                    {
                        budgets[geysers] = new Budget { total = total, groundShare = result };
                    }
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: shared geyser count failed; keeping the step's own: " + e, 651120501);
            }
            return result;
        }

        private static void BeforeGenerate(GenStep_ScatterThings step, Map map, out int state)
        {
            state = -1;
            if (step is GenStep_ScatterGeysers && forcedStep == null && map != null
                && !ABBandDressing.Active && !ABBandScope.Active
                && ABBandedGeneration.RealGenerationInFlight(map))
            {
                state = map.listerThings.ThingsOfDef(step.thingDef).Count;
            }
        }

        /// <summary>Records what the ground pass placed and clears the step's per-run state,
        /// which vanilla leaves set when it stops early or throws.</summary>
        private static void AfterGenerate(GenStep_ScatterThings step, Map map, GenStepParams parms, int state)
        {
            if (state < 0 || !(step is GenStep_ScatterGeysers geysers)
                || !budgets.TryGetValue(geysers, out Budget b) || b.groundCounted)
            {
                return;
            }
            b.groundPlaced = Math.Max(0, map.listerThings.ThingsOfDef(step.thingDef).Count - state);
            b.groundCounted = true;
            b.parms = parms;
            ResetStepState(geysers);
        }

        private static void ResetStepState(GenStep_ScatterThings step)
        {
            UsedSpots(step).Clear();
            ClusterCenter(step) = IntVec3.Invalid;
            LeftInCluster(step) = 0;
        }

        /// <summary>Sets each budget's floor quotas. Called once, before floors are decorated.</summary>
        internal static void BeginDressing(Map map, ABBandMap bands)
        {
            lastReports.Clear();
            foreach (KeyValuePair<GenStep_ScatterGeysers, Budget> pair in budgets)
            {
                Budget b = pair.Value;
                b.quota.Clear();
                b.floorPlaced.Clear();
                b.full.Clear();
                b.order.Clear();
                b.carry = 0;
                b.retriedOnGround = 0;
                for (int i = 0; i < bands.bandCount; i++)
                {
                    if (i != bands.surfaceBand)
                    {
                        b.order.Add(i);
                    }
                }
                Rand.PushState(Gen.HashCombineInt(map.Tile.GetHashCode(),
                    Gen.HashCombineInt(pair.Key.def?.index ?? 0, 1013904223)));
                try
                {
                    b.order.Shuffle();
                }
                finally
                {
                    Rand.PopState();
                }
                int remaining = Math.Max(0, b.total - b.groundPlaced);
                foreach (KeyValuePair<int, int> q in Split(remaining, b.order))
                {
                    b.quota[q.Key] = q.Value;
                }
            }
        }

        /// <summary>The step's turn on one floor, under the floor's scope and seed.</summary>
        internal static void PlaceFloorShare(Map map, int band, CellRect rect, GenStep step, GenStepParams parms)
        {
            var geysers = (GenStep_ScatterGeysers)step;
            if (!budgets.TryGetValue(geysers, out Budget b))
            {
                // No count was taken on the ground: the map skipped this step, or the count
                // call was not intercepted. Don't multiply it per floor.
                ABLog.Dev("Shared geysers: " + (step.def?.defName ?? step.ToString())
                    + " has no colony budget; not placed on floor " + band + ".");
                return;
            }
            b.quota.TryGetValue(band, out int share);
            b.quota[band] = 0;
            int request = share + b.carry;
            b.carry = 0;
            if (request <= 0)
            {
                return;
            }
            int placed = Run(geysers, map, rect, request, parms);
            Add(b.floorPlaced, band, placed);
            if (placed < request)
            {
                b.full.Add(band);
                b.carry = request - placed;
            }
        }

        /// <summary>Retries what is left on floors that still had room, then on the ground.</summary>
        internal static void FinishDressing(Map map, ABBandMap bands,
            IReadOnlyDictionary<int, List<CellRect>> floorReservations)
        {
            foreach (KeyValuePair<GenStep_ScatterGeysers, Budget> pair in budgets)
            {
                GenStep_ScatterGeysers step = pair.Key;
                Budget b = pair.Value;
                GenStepParams parms = b.parms;
                // Shares of floors whose turn never came (an ineligible subclass, a failed floor).
                foreach (int band in b.order)
                {
                    if (b.quota.TryGetValue(band, out int unused) && unused > 0)
                    {
                        b.carry += unused;
                        b.quota[band] = 0;
                    }
                }
                for (int k = 0; k < b.order.Count && b.carry > 0; k++)
                {
                    int band = b.order[k];
                    if (b.full.Contains(band))
                    {
                        continue;
                    }
                    floorReservations.TryGetValue(band, out List<CellRect> reserved);
                    int placed = RunScoped(step, map, band, bands.RectOfBand(band), band > bands.surfaceBand,
                        b.carry, parms, reserved ?? new List<CellRect>());
                    Add(b.floorPlaced, band, placed);
                    if (placed < b.carry)
                    {
                        b.full.Add(band);
                    }
                    b.carry -= placed;
                }
                if (b.carry > 0)
                {
                    int placed = RunScoped(step, map, bands.surfaceBand, bands.RectOfBand(bands.surfaceBand),
                        false, b.carry, parms, null);
                    b.retriedOnGround = placed;
                    b.carry -= placed;
                }

                int floors = 0;
                foreach (int n in b.floorPlaced.Values)
                {
                    floors += n;
                }
                var report = new Report
                {
                    def = step.def?.defName ?? step.GetType().Name,
                    total = b.total,
                    groundShare = b.groundShare,
                    groundPlaced = b.groundPlaced,
                    floorsPlaced = floors,
                    groundRetryPlaced = b.retriedOnGround,
                    unplaced = b.carry,
                };
                lastReports.Add(report);
                ABLog.Dev("Shared geysers (" + report.def + "): colony budget " + report.total
                    + ", ground share " + report.groundShare + ", ground placed " + report.groundPlaced
                    + ", extra floors placed " + report.floorsPlaced + ", ground retry placed "
                    + report.groundRetryPlaced + ", unplaced " + report.unplaced + ".");
            }
        }

        private static int RunScoped(GenStep_ScatterGeysers step, Map map, int band, CellRect rect, bool sky,
            int request, GenStepParams parms, List<CellRect> reservations)
        {
            // null keeps the colony's own reservations (the ground's).
            List<CellRect> saved = MapGenerator.UsedRects;
            if (reservations != null)
            {
                MapGenerator.SetVar(MapGenerator.UsedRectsName, reservations);
            }
            ABBandScope.Push(map, rect, sky, guardTerrain: true);
            Rand.PushState(Gen.HashCombineInt(map.Tile.GetHashCode(),
                Gen.HashCombineInt(step.def?.index ?? 0, Gen.HashCombineInt(band * 7919, 374761393))));
            try
            {
                return Run(step, map, rect, request, parms);
            }
            finally
            {
                Rand.PopState();
                ABBandScope.Pop();
                MapGenerator.SetVar(MapGenerator.UsedRectsName, saved);
            }
        }

        /// <summary>Runs the native step for <paramref name="request"/> placements and returns how
        /// many landed. Spacing starts from the geysers already on this floor. The step's
        /// per-run state is cleared afterwards, even if it stops early or throws.</summary>
        private static int Run(GenStep_ScatterGeysers step, Map map, CellRect rect, int request,
            GenStepParams parms)
        {
            ResetStepState(step);
            List<IntVec3> used = UsedSpots(step);
            List<Thing> existing = map.listerThings.ThingsOfDef(step.thingDef);
            for (int i = 0; i < existing.Count; i++)
            {
                if (rect.Contains(existing[i].Position))
                {
                    used.Add(existing[i].Position);
                }
            }
            int before = existing.Count;
            forcedStep = step;
            forcedCount = request;
            Patch_GenStep_Scatterer_ABBandScopeCell.ResetSweepBudget();
            try
            {
                step.Generate(map, parms);
            }
            catch (Exception e)
            {
                // Whatever landed before the throw still counts; the rest carries on.
                ABLog.Dev("Shared geysers: placement failed (ignored): " + e.Message);
            }
            finally
            {
                forcedStep = null;
                forcedCount = 0;
                ResetStepState(step);
            }
            return Math.Max(0, map.listerThings.ThingsOfDef(step.thingDef).Count - before);
        }

        private static void Add(Dictionary<int, int> d, int key, int value)
        {
            d.TryGetValue(key, out int v);
            d[key] = v + value;
        }

        [HarmonyPatch(typeof(GenStep_ScatterThings), nameof(GenStep_ScatterThings.Generate))]
        internal static class Patch_ScatterThings_ABSharedGeysers
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo target = AccessTools.Method(typeof(GenStep_Scatterer), "CalculateFinalCount");
                MethodInfo replacement = AccessTools.Method(typeof(ABSharedGeysers), nameof(Count));
                var codes = new List<CodeInstruction>(instructions);
                int found = 0;
                foreach (CodeInstruction code in codes)
                {
                    if ((code.opcode == OpCodes.Callvirt || code.opcode == OpCodes.Call)
                        && code.operand is MethodInfo m && m == target)
                    {
                        code.opcode = OpCodes.Call;
                        code.operand = replacement;
                        found++;
                    }
                }
                CountIntercepted = found == 1;
                if (found != 1)
                {
                    Log.Warning(ABLog.Tag + " V2: GenStep_ScatterThings.Generate has " + found
                        + " count calls, expected 1; steam geysers will not be shared across floors.");
                }
                return codes;
            }

            private static void Prefix(GenStep_ScatterThings __instance, Map map, out int __state) =>
                BeforeGenerate(__instance, map, out __state);

            private static void Finalizer(GenStep_ScatterThings __instance, Map map, GenStepParams parms,
                int __state)
            {
                try
                {
                    AfterGenerate(__instance, map, parms, __state);
                }
                catch (Exception e)
                {
                    Log.ErrorOnce(ABLog.Tag + " V2: shared geyser ground count failed: " + e, 651120502);
                }
            }
        }
    }
}
