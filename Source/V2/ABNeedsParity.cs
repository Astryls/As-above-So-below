using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// CROSS-LEVEL PARITY FOR THE VANILLA NEED SEARCHES.
    ///
    /// The region join makes every cross-level thing REACHABLE, and reachability is all
    /// that beds, hauling and work scanning ask - those work across levels untouched. The
    /// searches that pick by DISTANCE do not: vanilla measures a straight line, and on a
    /// banded map a thing one level up at the same (x,z) is a whole band height away by
    /// that line. So:
    ///
    ///  - FoodOptimality scores `300 - dist`: a meal upstairs scores ~0 against ~290 for
    ///    anything on the pawn's own level, and colonists eat the worst food on their floor
    ///    rather than walk to the cafeteria ("unwilling to go to a different floor to eat").
    ///  - TryFindChairOrSpot searches within `chairSearchRadius` (~32) of the pawn: a
    ///    dining room on another level is never inside the radius, so pawns eat standing.
    ///  - ClosestThing_Global_Reachable (joy buildings, several bill and haul searches)
    ///    ranks by straight line, so "closest" is wrong across levels.
    ///
    /// Each is answered here the way the pawn will actually WALK it: to the best link,
    /// across, and on - using the planner's cheap straight-line ranking, never the exact
    /// A* verification. Same-level candidates keep vanilla's number exactly, so a flat map
    /// and an ordinary same-level choice are untouched; only the categorically wrong
    /// cross-level number is replaced. Modded food, chairs, joy buildings and bills inherit
    /// the behaviour because the patches sit on the vanilla funnels, not on defs.
    /// </summary>
    internal static class ABBandDistance
    {
        /// <summary>Cross-level walk estimate between two cells, or false when they are on
        /// the same level (vanilla's own straight line is the right answer there) or no
        /// route exists (vanilla's number then correctly loses to anything reachable).</summary>
        public static bool TryCrossLevel(Map map, Pawn pawn, IntVec3 from, IntVec3 to,
            out float length)
        {
            length = 0f;
            if (map == null || !ABBands.Banded(map) || ABWormhole.PairCount(map) == 0
                || !from.InBounds(map) || !to.InBounds(map)
                || ABBands.SameBand(map, from, to))
            {
                return false;
            }
            return ABWormhole.TryEstimateTrip(map, from, to, pawn, out length);
        }

        /// <summary>
        /// Per-search memo: one planner run per destination island, then every further
        /// target on that island is priced as chain + (last anchor -> target). Keyed on the
        /// island id; valid for one scan only (see the scan prefixes below).
        /// </summary>
        internal sealed class IslandMemo
        {
            private struct Route
            {
                public bool ok;
                public IntVec3 anchor;
                public float chain;
            }

            private readonly Dictionary<int, Route> routes = new Dictionary<int, Route>();
            private Map map;
            private Pawn pawn;
            private IntVec3 root;
            private bool forbidAware;
            private int version = -1;

            public void Begin(Map map, Pawn pawn, IntVec3 root)
            {
                this.map = map;
                this.pawn = pawn;
                this.root = root;
                forbidAware = ABBandComponents.RespectsForbiddenDoors(pawn);
                version = ABBandComponents.Version;
                routes.Clear();
            }

            public void End()
            {
                map = null;
                pawn = null;
                routes.Clear();
            }

            public bool Active => map != null;

            /// <summary>Walk estimate from the scan root to `cell` on another level.
            /// False when same level or unreachable.</summary>
            public bool TryDistance(IntVec3 cell, bool manhattan, out float length)
            {
                length = 0f;
                if (map == null || !cell.InBounds(map) || ABBands.SameBand(map, root, cell))
                {
                    return false;
                }
                if (version != ABBandComponents.Version)
                {
                    routes.Clear();
                    version = ABBandComponents.Version;
                }
                int comp = ABBandComponents.ComponentOf(map, cell, forbidAware);
                if (comp < 0)
                {
                    // Unwalkable target (a joy building, a bench): its island is the one
                    // it is touched from - the first walkable same-band neighbour. Keyed on
                    // that so a room full of such buildings costs one planner run, not one
                    // per building.
                    for (int i = 0; i < 8 && comp < 0; i++)
                    {
                        IntVec3 nb = cell + GenAdj.AdjacentCells[i];
                        if (nb.InBounds(map) && ABBands.SameBand(map, nb, cell))
                        {
                            comp = ABBandComponents.ComponentOf(map, nb, forbidAware);
                        }
                    }
                    if (comp < 0)
                    {
                        return false; // touchable from nowhere; vanilla's number stands
                    }
                }
                if (!routes.TryGetValue(comp, out Route r))
                {
                    r.ok = ABWormhole.TryEstimateTrip(map, root, cell, pawn, out _,
                        out r.anchor, out r.chain) && r.anchor.IsValid;
                    routes[comp] = r;
                }
                if (!r.ok)
                {
                    return false;
                }
                IntVec3 d = r.anchor - cell;
                length = r.chain + (manhattan ? d.LengthManhattan : d.LengthHorizontal);
                return true;
            }
        }
    }

    // =====================================================================================
    // 1. FOOD: FoodOptimality's distance term
    // =====================================================================================

    /// <summary>
    /// SpawnedFoodSearchInnerScan measures `(root - food.Position).LengthManhattan` and
    /// hands it to FoodOptimality as `dist`. The scan is bracketed here so the
    /// FoodOptimality prefix knows the root and the getter; outside a scan FoodOptimality
    /// is left exactly alone (it is also called with distances that mean other things).
    /// </summary>
    [HarmonyPatch]
    public static class Patch_FoodUtility_ABInnerScanContext
    {
        [ThreadStatic]
        private static ABBandDistance.IslandMemo memo;

        [ThreadStatic]
        private static int depth;

        internal static ABBandDistance.IslandMemo Memo => depth > 0 ? memo : null;

        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(FoodUtility), "SpawnedFoodSearchInnerScan");
        }

        private static void Prefix(Pawn eater, IntVec3 root, TraverseParms traverseParams)
        {
            try
            {
                if (!UnityData.IsInMainThread)
                {
                    return; // the planner's statics are main-thread only
                }
                Pawn getter = traverseParams.pawn ?? eater;
                Map map = getter?.Map ?? eater?.Map;
                if (map == null || !ABBands.Banded(map) || ABWormhole.PairCount(map) == 0)
                {
                    return;
                }
                if (memo == null)
                {
                    memo = new ABBandDistance.IslandMemo();
                }
                memo.Begin(map, getter, root);
                depth++;
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: food scan context threw: " + e.Message, 0xAB2F00);
            }
        }

        /// <summary>A finalizer, not a postfix: a postfix is skipped when the original
        /// throws, which would leave the bracket open and every later FoodOptimality call
        /// rewritten against a stale root. Returns the exception unchanged.</summary>
        private static Exception Finalizer(Exception __exception)
        {
            if (depth > 0)
            {
                depth--;
                if (depth == 0)
                {
                    memo?.End();
                }
            }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(FoodUtility), nameof(FoodUtility.FoodOptimality))]
    public static class Patch_FoodUtility_ABFoodOptimalityDistance
    {
        private static void Prefix(Thing foodSource, ref float dist)
        {
            try
            {
                ABBandDistance.IslandMemo memo = Patch_FoodUtility_ABInnerScanContext.Memo;
                if (memo == null || !memo.Active || foodSource == null || !foodSource.Spawned)
                {
                    return;
                }
                if (memo.TryDistance(foodSource.Position, manhattan: true, out float walk))
                {
                    dist = walk;
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: food distance threw: " + e.Message, 0xAB2F01);
            }
        }
    }

    // =====================================================================================
    // 2. CHAIRS: a dining room on another level
    // =====================================================================================

    /// <summary>
    /// Vanilla's chair search is a region walk within `chairSearchRadius` (32) of the pawn.
    /// When it finds no chair on the pawn's own level, the radius is applied PER LEVEL: a
    /// link within the radius of the pawn, then a chair within the radius of that link's
    /// far end, ranked by the total walk. The crossing itself is not charged against the
    /// radius - a dining room one level up is the ordinary shape of a stacked colony, and
    /// charging the walk to the stairs against the same 32 cells meant no table more than a
    /// few cells from the far stairs was ever found. Reachability uses vanilla's own
    /// traverse (Danger.Deadly, as ClosestThingReachable does); the chair CELL keeps
    /// vanilla's Danger.None rule. The validator is vanilla's own list, item for item
    /// (BaseChairValidator is a local function and cannot be called).
    /// </summary>
    [HarmonyPatch(typeof(Toils_Ingest), nameof(Toils_Ingest.TryFindChairOrSpot))]
    public static class Patch_ToilsIngest_ABCrossLevelChair
    {
        private const float FlightCost = 7f;

        private static readonly List<KeyValuePair<Building_Door, Building_Door>> tmpPairs =
            new List<KeyValuePair<Building_Door, Building_Door>>();

        private static void Postfix(Pawn pawn, Thing ingestible, ref IntVec3 cell, ref bool __result)
        {
            try
            {
                if (pawn == null || !pawn.Spawned || ingestible == null || !UnityData.IsInMainThread)
                {
                    return;
                }
                Map map = pawn.Map;
                if (map == null || !ABBands.Banded(map) || ABWormhole.PairCount(map) == 0)
                {
                    return;
                }
                // A chair was found on this level: vanilla's answer stands.
                if (__result && cell.IsValid && IsSittable(cell.GetEdifice(map)))
                {
                    return;
                }
                float radius = 0f;
                IngestibleProperties props = ingestible.def?.ingestible;
                if (props != null)
                {
                    radius = props.chairSearchRadius;
                }
                else if (ingestible is Building_NutrientPasteDispenser d
                         && d.DispensableDef?.ingestible != null)
                {
                    radius = d.DispensableDef.ingestible.chairSearchRadius;
                }
                if (radius <= 0f)
                {
                    return;
                }
                if (!TryFindCrossLevelChair(pawn, map, radius, out IntVec3 seat))
                {
                    return;
                }
                cell = seat;
                __result = true;
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: cross-level chair search threw: " + e.Message,
                    0xAB2F02);
            }
        }

        private static bool IsSittable(Building b)
        {
            return b != null && b.def.building != null && b.def.building.isSittable;
        }

        private static bool TryFindCrossLevelChair(Pawn pawn, Map map, float radius, out IntVec3 seat)
        {
            seat = IntVec3.Invalid;
            tmpPairs.Clear();
            ABWormhole.CollectPairs(map, tmpPairs);
            IntVec3 from = pawn.Position;
            float best = float.MaxValue;
            Thing bestChair = null;
            for (int i = 0; i < tmpPairs.Count; i++)
            {
                if (!Consider(pawn, map, from, tmpPairs[i].Key, tmpPairs[i].Value, radius,
                        ref best, ref bestChair))
                {
                    Consider(pawn, map, from, tmpPairs[i].Value, tmpPairs[i].Key, radius,
                        ref best, ref bestChair);
                }
            }
            tmpPairs.Clear();
            if (bestChair == null)
            {
                return false;
            }
            return Toils_Ingest.TryFindFreeSittingSpotOnThing(bestChair, pawn, out seat);
        }

        /// <summary>One direction of one pair. Returns true when this end is on the pawn's
        /// level (so the reverse direction need not be tried).</summary>
        private static bool Consider(Pawn pawn, Map map, IntVec3 from, Building_Door near,
            Building_Door far, float radius, ref float best, ref Thing bestChair)
        {
            if (near == null || far == null || !near.Spawned || !far.Spawned
                || !ABBands.SameBand(map, near.Position, from))
            {
                return false;
            }
            if (ABBands.SameBand(map, far.Position, from))
            {
                return true; // same-level pair end; nothing to cross
            }
            float walkIn = (near.Position - from).LengthHorizontal;
            if (walkIn > radius || walkIn + FlightCost >= best)
            {
                return true;
            }
            if (!pawn.CanReach(near, PathEndMode.OnCell, Danger.Deadly))
            {
                return true;
            }
            IntVec3 farRoot = far.Position;
            Thing chair = GenClosest.ClosestThingReachable(farRoot, map,
                ThingRequest.ForGroup(ThingRequestGroup.BuildingArtificial), PathEndMode.OnCell,
                TraverseParms.For(pawn), radius,
                t => ChairValidator(pawn, t) && t.Position.GetDangerFor(pawn, t.Map) == Danger.None
                     && ABBands.SameBand(map, t.Position, farRoot));
            if (chair == null)
            {
                return true;
            }
            float total = walkIn + FlightCost + (chair.Position - farRoot).LengthHorizontal;
            if (total < best)
            {
                best = total;
                bestChair = chair;
            }
            return true;
        }

        /// <summary>Vanilla's BaseChairValidator, transcribed (Toils_Ingest.cs:130-181).</summary>
        private static bool ChairValidator(Pawn pawn, Thing t)
        {
            if (t.def.building == null || !t.def.building.isSittable)
            {
                return false;
            }
            if (t.Faction != pawn.Faction && pawn.Faction != null && pawn.Faction.IsPlayer)
            {
                return false;
            }
            if (!Toils_Ingest.TryFindFreeSittingSpotOnThing(t, pawn, out IntVec3 spot))
            {
                return false;
            }
            if (t.IsForbidden(pawn))
            {
                return false;
            }
            if (pawn.IsColonist && t.Position.Fogged(t.Map))
            {
                return false;
            }
            if (!pawn.CanReserve(t))
            {
                return false;
            }
            if (!t.IsSociallyProper(pawn))
            {
                return false;
            }
            if (t.IsBurning())
            {
                return false;
            }
            if (t.HostileTo(pawn))
            {
                return false;
            }
            for (int i = 0; i < 4; i++)
            {
                Building edifice = (spot + GenAdj.CardinalDirections[i]).GetEdifice(t.Map);
                if (edifice != null && edifice.def.surfaceType == SurfaceType.Eat)
                {
                    return true;
                }
            }
            return false;
        }
    }

    // =====================================================================================
    // 3. "CLOSEST THING" BY STRAIGHT LINE
    // =====================================================================================

    /// <summary>
    /// ClosestThing_Global_Reachable ranks the whole candidate set by straight-line
    /// distance from `center`. On a banded map with links, cross-level candidates are
    /// re-priced by their walk estimate; everything else is vanilla's body verbatim
    /// (Verse/GenClosest.cs:234-315), including the haul-source descent and the priority
    /// getter's tie-break on distance. Off banded maps, or with no links, vanilla runs.
    /// </summary>
    [HarmonyPatch(typeof(GenClosest), nameof(GenClosest.ClosestThing_Global_Reachable))]
    public static class Patch_GenClosest_ABGlobalReachableBandDistance
    {
        [ThreadStatic]
        private static ABBandDistance.IslandMemo memo;

        private static bool Prefix(IntVec3 center, Map map, IEnumerable<Thing> searchSet,
            PathEndMode peMode, TraverseParms traverseParams, float maxDistance,
            Predicate<Thing> validator, Func<Thing, float> priorityGetter,
            bool canLookInHaulableSources, ref Thing __result)
        {
            try
            {
                if (searchSet == null || map == null || !UnityData.IsInMainThread
                    || !ABBands.Banded(map) || ABWormhole.PairCount(map) == 0
                    || !center.InBounds(map))
                {
                    return true;
                }
                if (memo == null)
                {
                    memo = new ABBandDistance.IslandMemo();
                }
                memo.Begin(map, traverseParams.pawn, center);
                try
                {
                    __result = Search(center, map, searchSet, peMode, traverseParams, maxDistance,
                        validator, priorityGetter, canLookInHaulableSources, memo);
                }
                finally
                {
                    memo.End();
                }
                return false;
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: band-aware closest-thing threw; vanilla ran: "
                    + e.Message, 0xAB2F03);
                return true;
            }
        }

        private static Thing Search(IntVec3 center, Map map, IEnumerable<Thing> searchSet,
            PathEndMode peMode, TraverseParms traverseParams, float maxDistance,
            Predicate<Thing> validator, Func<Thing, float> priorityGetter,
            bool canLookInHaulableSources, ABBandDistance.IslandMemo memo)
        {
            Thing bestThing = null;
            float bestPrio = float.MinValue;
            float maxDistanceSquared = maxDistance * maxDistance;
            float closestDistSquared = 2.1474836E+09f;
            bool careAboutHaulSourceEnabled = canLookInHaulableSources
                                              && traverseParams.pawn != null
                                              && traverseParams.pawn.IsColonist;
            if (searchSet is IList<Thing> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    Process(list[i]);
                }
            }
            else if (searchSet is IList<Pawn> list2)
            {
                for (int j = 0; j < list2.Count; j++)
                {
                    Process(list2[j]);
                }
            }
            else if (searchSet is IList<Building> list3)
            {
                for (int k = 0; k < list3.Count; k++)
                {
                    Process(list3[k]);
                }
            }
            else
            {
                foreach (Thing item in searchSet)
                {
                    Process(item);
                }
            }
            return bestThing;

            void Process(Thing t)
            {
                if (t == null || !t.Spawned)
                {
                    return;
                }
                IntVec3 pos = t.PositionHeld;
                float num;
                if (memo.TryDistance(pos, manhattan: false, out float walk))
                {
                    num = walk * walk;
                }
                else
                {
                    num = (center - pos).LengthHorizontalSquared;
                }
                if (num > maxDistanceSquared || (priorityGetter == null && num >= closestDistSquared))
                {
                    return;
                }
                ValidateThing(t, num);
                if (canLookInHaulableSources && t is IHaulSource haulSource
                    && (!careAboutHaulSourceEnabled || haulSource.HaulSourceEnabled))
                {
                    ThingOwner held = haulSource.GetDirectlyHeldThings();
                    for (int l = 0; l < held.Count; l++)
                    {
                        ValidateThing(held[l], num);
                    }
                }
            }

            void ValidateThing(Thing t, float distSquared)
            {
                if (!map.reachability.CanReach(center, t.SpawnedParentOrMe, peMode, traverseParams)
                    || (validator != null && !validator(t)))
                {
                    return;
                }
                float num = 0f;
                if (priorityGetter != null)
                {
                    num = priorityGetter(t);
                    if (num < bestPrio
                        || (Mathf.Approximately(num, bestPrio) && distSquared >= closestDistSquared))
                    {
                        return;
                    }
                }
                bestThing = t;
                closestDistSquared = distSquared;
                bestPrio = num;
            }
        }
    }
}
