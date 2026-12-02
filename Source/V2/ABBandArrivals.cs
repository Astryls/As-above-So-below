using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// ARRIVING AND LEAVING VIA OTHER LEVELS - raids over the ridge, visitors down the
    /// tunnel, and the config that governs both.
    ///
    /// ⚠ WHAT WAS TRUE BEFORE THIS FILE, because half the job is bringing EXISTING behaviour
    /// under control rather than adding new behaviour:
    ///   * ARRIVALS were surface-only BY ACCIDENT, not by rule. Every walk-in funnels through
    ///     RCellFinder.TryFindRandomPawnEntryCell, whose validator demands standable +
    ///     CanReachColony edge cells - sky-band edges are open air and the basement edge is
    ///     solid rock, so the surface always won. Carve a tunnel to the map edge, though, and
    ///     nothing in vanilla would ever USE it.
    ///   * DEPARTURES aimed at the stack, not the surface. TryFindBestExitSpot samples
    ///     cells up to 116 cells from the pawn, projects each to the nearest edge IN RAW
    ///     STACK COORDINATES and validates with CanReach. For a visitor upstairs that is
    ///     usually the sky band's own edge, which open air leaves unreachable, so unless a
    ///     sample reached the surface band the search failed and the visitor never left.
    ///     ABBandExitSpots now falls back to the surface band's sides.
    ///
    /// THE SHAPE: one entry chokepoint, two exit chokepoints, and a [ThreadStatic] category
    /// latch around the call sites that know WHO is arriving (the finder itself does not).
    /// Unlatched callers - Anomaly emergences, creep joiners, sappers' PassAllDestroyable
    /// fallback - stay vanilla by construction: participation is an allowlist.
    ///
    /// ⚠⚠ EVERY PATH OUT OF THIS FILE FALLS BACK TO VANILLA. An incident that cannot find an
    /// off-surface entry cell arrives on the surface; a pawn whose allowed exits are all
    /// unreachable keeps the exit vanilla chose, even if its band is disallowed. Flavor must
    /// never break a raid or trap a pawn on the map - the fallback is load-bearing, the same
    /// way the §41c deny rule's inverse is.
    ///
    /// ⚠ BAND CHOICE IS CAPACITY-PROPORTIONAL (user's call): each eligible band's weight is
    /// its count of standable, unfogged edge cells, surface included. Mountain worlds trend
    /// toward ridge arrivals, flat worlds trend toward ~0 naturally, and there is no tuning
    /// slider to get wrong. Eligibility per direction and per category comes from the
    /// Arrivals settings tab; reachability-to-colony stays enforced per candidate cell, so
    /// an unconnected level never hosts an arrival no matter what the toggles say.
    /// </summary>
    public static class ABBandArrivals
    {
        public enum Category
        {
            Raider,
            Friendly,
            Animal
        }

        // Observe-only counters, surfaced in `AB2: combat report`.
        public static int offSurfaceArrivals;

        public static int arrivalFallbacks;

        public static int exitsRedirected;

        public static int exitsKeptDisallowed;

        public static void ResetCounters()
        {
            offSurfaceArrivals = 0;
            arrivalFallbacks = 0;
            exitsRedirected = 0;
            exitsKeptDisallowed = 0;
        }

        public static string CounterReport()
        {
            return "arrivals: offSurface=" + offSurfaceArrivals + " fellBack="
                + arrivalFallbacks + " | exits: redirected=" + exitsRedirected
                + " keptDisallowed=" + exitsKeptDisallowed;
        }

        /// <summary>The category the CURRENT entry-cell search is being run for. Null means
        /// "nobody we know" and the search stays vanilla. Set only by the latch patches
        /// below, cleared in their Finalizers (§18a: prefix state releases in a Finalizer).</summary>
        [ThreadStatic]
        internal static Category? current;

        internal static Category ClassifyFaction(Faction f)
        {
            if (f == null)
            {
                return Category.Friendly; // quest refugees and the like
            }
            Faction player = Faction.OfPlayerSilentFail;
            return player != null && f.HostileTo(player) ? Category.Raider : Category.Friendly;
        }

        internal static Category ClassifyPawn(Pawn p)
        {
            if (p.Faction == null || p.RaceProps == null || p.RaceProps.Animal)
            {
                return Category.Animal;
            }
            return ClassifyFaction(p.Faction);
        }

        internal static bool ArriveAllowed(Category c, bool upper)
        {
            ABSettings s = ABMod.Settings;
            if (s == null || !s.crossLevelTravel)
            {
                return false;
            }
            switch (c)
            {
                case Category.Raider: return upper ? s.raiderArriveUpper : s.raiderArriveLower;
                case Category.Animal: return upper ? s.animalArriveUpper : s.animalArriveLower;
                default: return upper ? s.friendlyArriveUpper : s.friendlyArriveLower;
            }
        }

        internal static bool LeaveAllowed(Category c, bool upper)
        {
            ABSettings s = ABMod.Settings;
            if (s == null || !s.crossLevelTravel)
            {
                return false;
            }
            switch (c)
            {
                case Category.Raider: return upper ? s.raiderLeaveUpper : s.raiderLeaveLower;
                case Category.Animal: return upper ? s.animalLeaveUpper : s.animalLeaveLower;
                default: return upper ? s.friendlyLeaveUpper : s.friendlyLeaveLower;
            }
        }

        // ---- edge capacity ---------------------------------------------------

        private sealed class EdgeCapacity
        {
            public int computedAtTick = -99999;

            public int[] standableEdgeCells;
        }

        private static readonly ConditionalWeakTable<Map, EdgeCapacity> capacity =
            new ConditionalWeakTable<Map, EdgeCapacity>();

        private const int CapacityTtlTicks = 2500;

        /// <summary>Standable, unfogged cells on each band's four sides, seams included, since
        /// each level's sides are its edges (see ABBandExitRing). One band's perimeter per
        /// band scanned per refresh, at most once per <see cref="CapacityTtlTicks"/> -
        /// arrival decisions are rare, terrain at map edges changes rarely, and a slightly
        /// stale weight only skews flavor.</summary>
        internal static int[] EdgeCellsPerBand(Map map, ABBandMap bands)
        {
            EdgeCapacity cap = capacity.GetValue(map, _ => new EdgeCapacity());
            int now = Find.TickManager != null ? Find.TickManager.TicksGame : 0;
            if (cap.standableEdgeCells != null
                && now - cap.computedAtTick < CapacityTtlTicks)
            {
                return cap.standableEdgeCells;
            }
            int[] counts = new int[bands.bandCount];
            FogGrid fog = map.fogGrid;
            for (int b = 0; b < bands.bandCount; b++)
            {
                int n = 0;
                foreach (IntVec3 c in bands.RectOfBand(b).EdgeCells)
                {
                    if (c.InBounds(map) && c.Standable(map) && !fog.IsFogged(c)) n++;
                }
                counts[b] = n;
            }
            cap.standableEdgeCells = counts;
            cap.computedAtTick = now;
            return counts;
        }

        /// <summary>Weighted pick over the surface plus every toggled band with capacity.
        /// Returns the surface when the dice say so or nothing else qualifies.</summary>
        internal static int PickArrivalBand(Map map, ABBandMap bands, Category cat)
        {
            int surface = bands.surfaceBand;
            int[] cells = EdgeCellsPerBand(map, bands);
            // Unopened bands need no special skip: they are fogged, so their edge cells
            // fail the capacity scan's fog test, and CanReachColony refuses the stragglers.
            int roll = Rand.RangeInclusive(1, TotalWeight(bands, cells, cat, surface));
            int acc = Mathf.Max(cells[surface], 1);
            if (roll <= acc)
            {
                return surface;
            }
            for (int b = 0; b < bands.bandCount; b++)
            {
                if (b == surface || !ArriveAllowed(cat, b > surface) || cells[b] <= 0)
                {
                    continue;
                }
                acc += cells[b];
                if (roll <= acc)
                {
                    return b;
                }
            }
            return surface;
        }

        private static int TotalWeight(ABBandMap bands, int[] cells, Category cat, int surface)
        {
            int total = Mathf.Max(cells[surface], 1);
            for (int b = 0; b < bands.bandCount; b++)
            {
                if (b != surface && ArriveAllowed(cat, b > surface) && cells[b] > 0)
                {
                    total += cells[b];
                }
            }
            return total;
        }

        /// <summary>Bands this pawn may exit from, nearest-to-its-own first. The surface is
        /// always allowed - forbidding every exit would trap pawns on the map, and the
        /// fallback in the postfix guards even that.</summary>
        internal static void AllowedExitBands(ABBandMap bands, Category cat, int pawnBand,
            List<int> outBands)
        {
            outBands.Clear();
            int surface = bands.surfaceBand;
            for (int b = 0; b < bands.bandCount; b++)
            {
                if (b == surface
                    || (b > surface && LeaveAllowed(cat, upper: true))
                    || (b < surface && LeaveAllowed(cat, upper: false)))
                {
                    outBands.Add(b);
                }
            }
            int Key(int b) => Mathf.Abs(b - pawnBand) * 16 + Mathf.Abs(b - surface);
            outBands.Sort((a, b2) => Key(a).CompareTo(Key(b2)));
        }
    }

    /// <summary>
    /// THE ENTRY CHOKEPOINT. Every walk-in in the game - raids, visitors, traders, herds,
    /// manhunters, ~25 call sites - funnels through this one method; the latch tells us who
    /// is walking, and no latch means vanilla untouched.
    /// </summary>
    [HarmonyPatch(typeof(RCellFinder), nameof(RCellFinder.TryFindRandomPawnEntryCell))]
    public static class Patch_RCellFinder_ABBandArrival
    {
        private static bool Prefix(ref IntVec3 result, Map map, float roadChance,
            bool allowFogged, Predicate<IntVec3> extraValidator, ref bool __result)
        {
            try
            {
                ABBandArrivals.Category? cat = ABBandArrivals.current;
                if (cat == null || map == null)
                {
                    return true;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return true;
                }
                int chosen = ABBandArrivals.PickArrivalBand(map, bands, cat.Value);
                if (chosen == bands.surfaceBand)
                {
                    return true; // the dice said surface: vanilla is the surface expert
                }
                // Vanilla's own validator, restricted to the chosen band. CanReachColony is
                // the load-bearing clause: an unconnected level can never host an arrival,
                // whatever the toggles say.
                bool ok = ABBandSafety.TryRandomBandEdgeCell(map, chosen, null,
                    (IntVec3 c) => c.Standable(map)
                        && (allowFogged || !c.Fogged(map))
                        && (map.TileInfo.AllowRoofedEdgeWalkIn || !map.roofGrid.Roofed(c))
                        && map.reachability.CanReachColony(c)
                        && (extraValidator == null || extraValidator(c)),
                    out IntVec3 found);
                if (!ok)
                {
                    // No standable, colony-connected edge on that band right now. Fall back
                    // to vanilla's surface search: flavor never breaks an incident.
                    ABBandArrivals.arrivalFallbacks++;
                    return true;
                }
                result = found;
                __result = true;
                ABBandArrivals.offSurfaceArrivals++;
                ABLog.Dev("Cross-level arrival: " + cat.Value + " entering on band " + chosen
                    + " (level " + (chosen - bands.surfaceBand) + ") at " + found + ".");
                return false;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Movement, e, "V2 cross-level arrival");
            }
            return true;
        }
    }

    /// <summary>
    /// EXIT CHOKEPOINT ONE: the "best" exit, used by fleeing raiders, departing guests and
    /// trade caravans. Vanilla's answer lands on whatever band the pawn stands on; when that
    /// band's exits are disallowed for this category, redirect to the nearest allowed band
    /// the pawn can actually reach - and when nothing allowed is reachable, keep vanilla's
    /// answer, because a disallowed exit beats a pawn trapped on the map forever.
    /// </summary>
    [HarmonyPatch(typeof(RCellFinder), nameof(RCellFinder.TryFindBestExitSpot))]
    public static class Patch_RCellFinder_ABBandExitBest
    {
        private static bool Prefix(Pawn pawn, ref IntVec3 spot, TraverseMode mode,
            bool canBash, ref bool __result)
        {
            return !ABBandExitSpots.TryBestBandSide(pawn, mode, canBash, ref spot,
                ref __result);
        }

        private static void Postfix(Pawn pawn, ref IntVec3 spot, TraverseMode mode,
            bool canBash, ref bool __result)
        {
            ABBandExitSpots.FallBackToSurface(pawn, mode, canBash, ref spot, ref __result);
            ABBandExits.Redirect(pawn, ref spot, mode, canBash, ref __result);
        }
    }

    /// <summary>EXIT CHOKEPOINT TWO: the "random" exit, used by roaming and panicking
    /// animals and a handful of mental states. Same rule, same fallback.</summary>
    [HarmonyPatch(typeof(RCellFinder), nameof(RCellFinder.TryFindRandomExitSpot))]
    public static class Patch_RCellFinder_ABBandExitRandom
    {
        private static bool Prefix(Pawn pawn, ref IntVec3 spot, TraverseMode mode,
            ref bool __result)
        {
            return !ABBandExitSpots.TryRandomBandSide(pawn, mode, ref spot, ref __result);
        }

        private static void Postfix(Pawn pawn, ref IntVec3 spot, TraverseMode mode,
            ref bool __result)
        {
            ABBandExits.Redirect(pawn, ref spot, mode, canBash: false, ref __result);
        }
    }

    /// <summary>
    /// Exit spots on each band's own four sides.
    ///
    /// Vanilla's two exit finders aim at the edges of the whole stack. TryFindBestExitSpot
    /// projects a cell near the pawn onto the nearest edge of CellRect.WholeMap, and
    /// TryFindRandomExitSpot moves a random cell onto a random side of it. A band's seam
    /// sides are not edges of the stack, so neither search ever lands on one, even for a
    /// pawn standing next to it.
    ///
    /// The prefixes below run the same searches against the pawn's own band's rect. Like
    /// the exit ring, they act only where the exit grid is in use: exit jobs leave at a seam
    /// only through ExitMapGrid.IsExitCell, so without the grid a pawn sent to a seam would
    /// stand there forever. Every path falls back to vanilla's search.
    ///
    /// The postfix helper covers a pawn on another band whose best exit search failed. From
    /// a sky band, vanilla projects onto the stack's edges, which open air usually makes
    /// unreachable, so the search fails and the pawn never leaves. It first looks for a side
    /// of its own band the pawn can reach without leaving the band, which a random search
    /// can miss on any one call and almost never finds when it is the farther side. Failing
    /// that, it aims at the surface side nearest the pawn's position translated to the
    /// surface band, reached by stairs.
    /// </summary>
    internal static class ABBandExitSpots
    {
        private static readonly Func<IntVec3, Pawn, bool, bool> IsGoodDestinationFor =
            AccessTools.MethodDelegate<Func<IntVec3, Pawn, bool, bool>>(
                AccessTools.Method(typeof(RCellFinder), "IsGoodDestinationFor"));

        /// <summary>The dig and bash modes, whose vanilla branch already uses pawn entry
        /// cells, which ABBandEdges keeps on the surface perimeter.</summary>
        private static bool Destroying(TraverseMode mode)
        {
            return mode == TraverseMode.PassAllDestroyableThings
                || mode == TraverseMode.PassAllDestroyableThingsNotWater
                || mode == TraverseMode.PassAllDestroyablePlayerOwnedThings;
        }

        private static bool Banded(Pawn pawn, out ABBandMap bands, out CellRect own)
        {
            bands = null;
            own = default;
            if (pawn == null || !pawn.Spawned || !ABGuard.On(ABGuard.Movement))
            {
                return false;
            }
            bands = ABBands.CompOf(pawn.Map);
            if (bands == null || !bands.Banded || bands.InGutter(pawn.Position))
            {
                return false;
            }
            own = bands.RectOfBand(bands.BandOf(pawn.Position));
            return true;
        }

        /// <summary>The cell on <paramref name="r"/>'s outer row nearest to
        /// <paramref name="c"/>; with <paramref name="seams"/> false, on its west or east
        /// side only.</summary>
        internal static IntVec3 NearestSide(CellRect r, IntVec3 c, bool seams)
        {
            c = r.ClosestCellTo(c);
            int best = c.x - r.minX;
            IntVec3 result = new IntVec3(r.minX, 0, c.z);
            if (seams && r.maxZ - c.z < best)
            {
                best = r.maxZ - c.z;
                result = new IntVec3(c.x, 0, r.maxZ);
            }
            if (r.maxX - c.x < best)
            {
                best = r.maxX - c.x;
                result = new IntVec3(r.maxX, 0, c.z);
            }
            if (seams && c.z - r.minZ < best)
            {
                result = new IntVec3(c.x, 0, r.minZ);
            }
            return result;
        }

        private static readonly List<IntVec3> edgeCells = new List<IntVec3>();

        /// <summary>A usable side cell of the pawn's band (ABBandExitRing.OnUsableSide) in
        /// the nearest region, by region traversal, that reaches a side, without leaving the
        /// band. Reachability.CanReachMapEdge would cross the stair links (ABWormhole) and
        /// find the surface band's edges.</summary>
        private static bool TryEdgeInBand(Pawn pawn, ABBandMap bands, CellRect band,
            TraverseMode mode, bool canBash, out IntVec3 result)
        {
            result = IntVec3.Invalid;
            Map map = pawn.Map;
            Region region = pawn.Position.GetRegion(map);
            if (region == null)
            {
                return false;
            }
            TraverseParms traverseParms = TraverseParms.For(pawn, Danger.Deadly, mode, canBash);
            edgeCells.Clear();
            try
            {
                RegionTraverser.BreadthFirstTraverse(region,
                    (Region from, Region r) => r.Allows(traverseParms, isDestination: false)
                        && band.Contains(r.extentsClose.Min) && band.Contains(r.extentsClose.Max),
                    delegate (Region r)
                    {
                        CellRect e = r.extentsClose;
                        if (e.minX != band.minX && e.maxX != band.maxX
                            && e.minZ != band.minZ && e.maxZ != band.maxZ)
                        {
                            return false;
                        }
                        foreach (IntVec3 c in r.Cells)
                        {
                            if (ABBandExitRing.OnUsableSide(map, bands, c) && c.Standable(map)
                                && IsGoodDestinationFor(c, pawn, true))
                            {
                                edgeCells.Add(c);
                            }
                        }
                        return edgeCells.Count > 0;
                    });
                for (int i = 0; i < 10 && edgeCells.Count > 0; i++)
                {
                    IntVec3 c = edgeCells.RandomElement();
                    if (pawn.CanReach(c, Verse.AI.PathEndMode.OnCell, Danger.Deadly, canBash,
                        canBashFences: false, mode))
                    {
                        result = c;
                        return true;
                    }
                }
                return false;
            }
            finally
            {
                edgeCells.Clear();
            }
        }

        /// <summary>Vanilla's best exit search on a band's rect: a random cell near
        /// <paramref name="from"/>, in a radius growing by 4 per try, projected onto the
        /// band's nearest side.</summary>
        private static bool TryBestSide(Pawn pawn, CellRect r, IntVec3 from, bool seams,
            TraverseMode mode, bool canBash, out IntVec3 spot)
        {
            Map map = pawn.Map;
            int radius = 0;
            for (int i = 0; i < 30; i++)
            {
                bool found = CellFinder.TryFindRandomCellNear(from, map, radius,
                    (IntVec3 x) => r.Contains(x), out IntVec3 near);
                radius += 4;
                if (!found)
                {
                    continue;
                }
                IntVec3 c = NearestSide(r, near, seams);
                if (IsGoodDestinationFor(c, pawn, true) && pawn.CanReach(c,
                    Verse.AI.PathEndMode.OnCell, Danger.Deadly, canBash, canBashFences: false,
                    mode))
                {
                    spot = c;
                    return true;
                }
            }
            spot = IntVec3.Invalid;
            return false;
        }

        /// <summary>The best exit search on the pawn's own band, with the exit grid in use.
        /// True when it decided the result.</summary>
        internal static bool TryBestBandSide(Pawn pawn, TraverseMode mode, bool canBash,
            ref IntVec3 spot, ref bool __result)
        {
            if (Destroying(mode))
            {
                return false;
            }
            try
            {
                if (!Banded(pawn, out _, out CellRect own)
                    || !pawn.Map.exitMapGrid.MapUsesExitGrid)
                {
                    return false;
                }
                if (TryBestSide(pawn, own, pawn.Position, true, mode, canBash, out IntVec3 c))
                {
                    spot = c;
                    __result = true;
                    return true;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Movement, e, "V2 band best exit", pawn);
            }
            return false;
        }

        /// <summary>For a pawn off the surface band whose best exit search failed: a side of
        /// its own band if it can reach one, else the same search around its position
        /// translated to the surface band.</summary>
        internal static void FallBackToSurface(Pawn pawn, TraverseMode mode, bool canBash,
            ref IntVec3 spot, ref bool __result)
        {
            if (__result || Destroying(mode))
            {
                return;
            }
            try
            {
                if (!Banded(pawn, out ABBandMap bands, out CellRect own)
                    || bands.BandOf(pawn.Position) == bands.surfaceBand)
                {
                    return;
                }
                if (TryEdgeInBand(pawn, bands, own, mode, canBash, out IntVec3 edge))
                {
                    spot = edge;
                    __result = true;
                    return;
                }
                CellRect surface = bands.RectOfBand(bands.surfaceBand);
                IntVec3 from = surface.ClosestCellTo(bands.Translate(pawn.Position,
                    bands.surfaceBand));
                if (TryBestSide(pawn, surface, from, pawn.Map.exitMapGrid.MapUsesExitGrid,
                    mode, canBash, out IntVec3 c))
                {
                    spot = c;
                    __result = true;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Movement, e, "V2 surface exit fallback", pawn);
            }
        }

        /// <summary>Vanilla's random exit search on a band's rect: a random cell moved onto
        /// a random side, Danger.Some for 15 tries, then Danger.Deadly.</summary>
        private static bool TryRandomSide(Pawn pawn, CellRect r, TraverseMode mode,
            out IntVec3 spot)
        {
            for (int i = 1; i <= 40; i++)
            {
                IntVec3 c = r.RandomCell;
                switch (Rand.RangeInclusive(0, 3))
                {
                    case 0: c.x = r.minX; break;
                    case 1: c.x = r.maxX; break;
                    case 2: c.z = r.minZ; break;
                    default: c.z = r.maxZ; break;
                }
                if (IsGoodDestinationFor(c, pawn, true) && pawn.CanReach(c,
                    Verse.AI.PathEndMode.OnCell, i > 15 ? Danger.Deadly : Danger.Some,
                    canBashDoors: false, canBashFences: false, mode))
                {
                    spot = c;
                    return true;
                }
            }
            spot = IntVec3.Invalid;
            return false;
        }

        /// <summary>The random exit search on the pawn's own band, then, off the surface
        /// band, on the surface band, with the exit grid in use. True when it decided the
        /// result.</summary>
        internal static bool TryRandomBandSide(Pawn pawn, TraverseMode mode, ref IntVec3 spot,
            ref bool __result)
        {
            try
            {
                if (!Banded(pawn, out ABBandMap bands, out CellRect own)
                    || !pawn.Map.exitMapGrid.MapUsesExitGrid)
                {
                    return false;
                }
                if (TryRandomSide(pawn, own, mode, out IntVec3 c)
                    || (bands.BandOf(pawn.Position) != bands.surfaceBand
                        && TryRandomSide(pawn, bands.RectOfBand(bands.surfaceBand), mode, out c)))
                {
                    spot = c;
                    __result = true;
                    return true;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Movement, e, "V2 band random exit", pawn);
            }
            return false;
        }
    }

    internal static class ABBandExits
    {
        [ThreadStatic]
        private static List<int> scratch;

        internal static void Redirect(Pawn pawn, ref IntVec3 spot, TraverseMode mode,
            bool canBash, ref bool __result)
        {
            try
            {
                if (!__result || pawn == null || !pawn.Spawned)
                {
                    return;
                }
                // ⚠ NEVER TOUCH PLAYER PAWNS. Colonists leaving with a caravan, slaves in a
                // rebellion, player animals being released - their exit semantics belong to
                // the player and to vanilla, not to the NPC travel toggles.
                if (pawn.Faction == Faction.OfPlayerSilentFail)
                {
                    return;
                }
                ABSettings s = ABMod.Settings;
                if (s == null || !s.crossLevelTravel)
                {
                    return;
                }
                Map map = pawn.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                ABBandArrivals.Category cat = ABBandArrivals.ClassifyPawn(pawn);
                int surface = bands.surfaceBand;
                int spotBand = bands.BandOf(spot);
                bool allowed = spotBand == surface
                    || (spotBand > surface && ABBandArrivals.LeaveAllowed(cat, upper: true))
                    || (spotBand < surface && ABBandArrivals.LeaveAllowed(cat, upper: false));
                if (allowed)
                {
                    return;
                }
                if (scratch == null)
                {
                    scratch = new List<int>();
                }
                ABBandArrivals.AllowedExitBands(bands, cat,
                    bands.BandOf(pawn.Position), scratch);
                for (int i = 0; i < scratch.Count; i++)
                {
                    int b = scratch[i];
                    if (ABBandSafety.TryRandomBandEdgeCell(map, b, null,
                        (IntVec3 c) => ABBandExitRing.OnUsableSide(map, bands, c)
                            && c.Standable(map) && !c.Fogged(map)
                            && pawn.CanReach(c, Verse.AI.PathEndMode.OnCell, Danger.Deadly,
                                canBash, canBashFences: false, mode),
                        out IntVec3 found))
                    {
                        spot = found;
                        ABBandArrivals.exitsRedirected++;
                        return;
                    }
                }
                // Nothing allowed is reachable. Keep vanilla's spot: a pawn that leaves via
                // a disallowed level is a flavor miss; a pawn that can never leave is a bug.
                ABBandArrivals.exitsKeptDisallowed++;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Movement, e, "V2 cross-level exit");
            }
        }
    }

    // ---- the category latches ---------------------------------------------
    //
    // The entry finder cannot know who is arriving, but its CALLERS can. Each latch is a
    // prefix that sets the category and a Finalizer that clears it - a Finalizer, not a
    // postfix, because Harmony runs finalizers even when the original throws, and a latch
    // left set would silently re-band the NEXT unrelated arrival (§18a).

    [HarmonyPatch(typeof(PawnsArrivalModeWorker_EdgeWalkIn),
        nameof(PawnsArrivalModeWorker_EdgeWalkIn.TryResolveRaidSpawnCenter))]
    public static class Patch_EdgeWalkIn_ABArrivalLatch
    {
        private static void Prefix(IncidentParms parms)
        {
            ABBandArrivals.current = ABBandArrivals.ClassifyFaction(parms?.faction);
        }

        private static void Finalizer()
        {
            ABBandArrivals.current = null;
        }
    }

    /// <summary>The Distributed workers pick a fresh entry cell PER GROUP inside Arrive, so
    /// the latch has to cover the whole call. Groups may land on different levels, which is
    /// a feature: a two-pronged raid over the ridge and through the front door.</summary>
    [HarmonyPatch]
    public static class Patch_EdgeWalkInDistributed_ABArrivalLatch
    {
        private static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(PawnsArrivalModeWorker_EdgeWalkInDistributed),
                "Arrive");
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static void Prefix(IncidentParms parms)
        {
            ABBandArrivals.current = ABBandArrivals.ClassifyFaction(parms?.faction);
        }

        private static void Finalizer()
        {
            ABBandArrivals.current = null;
        }
    }

    [HarmonyPatch(typeof(IncidentWorker_NeutralGroup), "TryResolveParmsGeneral")]
    public static class Patch_NeutralGroup_ABArrivalLatch
    {
        private static void Prefix()
        {
            ABBandArrivals.current = ABBandArrivals.Category.Friendly;
        }

        private static void Finalizer()
        {
            ABBandArrivals.current = null;
        }
    }

    /// <summary>
    /// The animal incidents each call the entry finder from their own TryExecuteWorker.
    /// One latch class per def-worker, all four lines long, all Prepare-guarded so a future
    /// vanilla rename degrades to "that incident stays surface-only" instead of a startup
    /// error. Herd migration, wanderers, thrumbos, beavers, manhunters: through holes in the
    /// world, in and out.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_AnimalIncidents_ABArrivalLatch
    {
        private static readonly Type[] Workers =
        {
            typeof(IncidentWorker_AggressiveAnimals),
            typeof(IncidentWorker_FarmAnimalsWanderIn),
            typeof(IncidentWorker_HerdMigration),
            typeof(IncidentWorker_ThrumboPasses),
            typeof(IncidentWorker_Alphabeavers)
        };

        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            for (int i = 0; i < Workers.Length; i++)
            {
                System.Reflection.MethodBase m =
                    AccessTools.Method(Workers[i], "TryExecuteWorker");
                if (m != null)
                {
                    yield return m;
                }
            }
        }

        private static void Prefix()
        {
            ABBandArrivals.current = ABBandArrivals.Category.Animal;
        }

        private static void Finalizer()
        {
            ABBandArrivals.current = null;
        }
    }
}
