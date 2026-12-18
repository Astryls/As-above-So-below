using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Where things falling from the sky come down on a banded map (issue #66).
    ///
    /// A drop picks a column (x, z within a floor) and falls from the top floor down, as
    /// ABSkyTrace describes. Skyfallers other than pods are treated as able to break thin
    /// roofs; pods (ABPodDescent) trace with their caller's permission. An exposed wall top
    /// is neither a landing nor a path, so its column has no landing. Nothing lands in the
    /// basement or a gap.
    ///
    /// "Ground floor only" is a compatibility fallback: drops target the ground floor as
    /// vanilla does, ignoring the floors above and below, and vanilla's own roof rules and
    /// roof punching apply to the ground floor's roofs. While the map is being generated
    /// every drop also lands on the ground floor, and the finder patches (the re-bases and
    /// the skyfaller cell search) stay out of the way entirely.
    ///
    /// Patches: gates make vanilla's validators accept only landings
    /// (`CanPhysicallyDropInto`, `SkyfallerCanLandAt`, `ShuttleCanLandHere`); a re-base moves a
    /// requested cell to its column's landing (`TryFindDropSpotNear`); `RandomDropSpot`, the quest
    /// reward and quest drop-spot searches and `TryFindSkyfallerCell` keep their own rules but draw
    /// landed columns; a spawn-time backstop moves an incoming skyfaller whose fall cannot stop at
    /// its cell. The trade spot prefers a landing the colony can reach, near its column and then
    /// anywhere, and keeps vanilla's spot when there is none. Quest rewards keep vanilla's
    /// reachable-first search with its unreachable fallback, and the quest drop spot its hard reach
    /// rule. The close raid centre search keeps vanilla's anchors and rounds and lands each
    /// candidate's column; a mech cluster lands whole on one floor.
    /// </summary>
    public static class ABSkyLanding
    {
        /// <summary>How many random candidates a colony-reach search checks for a route to the
        /// colony before any landing is accepted. `CanReachColony` is slow when it fails.</summary>
        public const int ReachChecks = 50;

        /// <summary>Rooftop terrain: the top side of a roof on the floor below, built or thin
        /// rock.</summary>
        public static bool IsRooftopTerrain(TerrainDef t)
        {
            return ABBands.IsRooftop(t);
        }

        /// <summary>A rooftop with no floor laid on it and nothing built on it. It counts as
        /// the roof of the cell below, so a drop passes through to that cell.</summary>
        public static bool IsBareRooftop(Map map, IntVec3 c)
        {
            return IsBareRooftop(map, c, map.terrainGrid.TerrainAt(c));
        }

        private static bool IsBareRooftop(Map map, IntVec3 c, TerrainDef terrain)
        {
            return IsRooftopTerrain(terrain) && c.GetFirstBuilding(map) == null;
        }

        /// <summary>True when a drop that can break thin roofs falls through this sky cell to the
        /// floor below.</summary>
        public static bool Passes(Map map, IntVec3 c)
        {
            ABBandMap bands = ABBands.CompOf(map);
            return bands.BandOf(c) > bands.surfaceBand
                && ABSkyTrace.Crosses(map, bands, c - new IntVec3(0, 0, bands.Slot), true);
        }

        /// <summary>True when sky floors can take drops: "All floors" mode, and not while the map
        /// is being generated.</summary>
        public static bool SkyFloorsLand(Map map)
        {
            return ABRandomFloors.AnyFloor(map);
        }

        /// <summary>The floor a drop at column (x, <paramref name="localZ"/>) lands on. A blocked
        /// column answers the floor where it stops (the wall top), which is not a landing.</summary>
        public static int HitBand(Map map, ABBandMap bands, int x, int localZ)
        {
            return Math.Min(ABSkyTrace.Column(map, bands, x, localZ, true).Band, bands.bandCount - 1);
        }

        private static int LocalZ(ABBandMap bands, IntVec3 c) => ABSkyTrace.LocalZ(bands, c);

        /// <summary>The landing of column (x, <paramref name="localZ"/>) for a drop that can break
        /// thin roofs. False for a blocked column, whose stop is not a landing.</summary>
        internal static bool TryLandColumn(Map map, ABBandMap bands, int x, int localZ, out IntVec3 cell)
        {
            ABSkyTraceResult r = ABSkyTrace.Column(map, bands, x, localZ, true);
            cell = r.Lands ? r.Cell : IntVec3.Invalid;
            return r.Lands;
        }

        /// <summary>True when a drop at this cell's column lands on this cell. Never true in the
        /// basement or a gap. Always true on a map that is not banded.</summary>
        public static bool IsLanding(Map map, ABBandMap bands, IntVec3 c)
        {
            if (bands == null || !bands.Banded)
            {
                return true;
            }
            if (!c.InBounds(map) || bands.InGutter(c))
            {
                return false;
            }
            int band = bands.BandOf(c);
            if (band < bands.surfaceBand)
            {
                return false;
            }
            ABSkyTraceResult r = ABSkyTrace.Column(map, bands, c, true);
            return r.Lands && r.Band == band;
        }

        /// <summary>True when every floor above the cell lets a drop through.</summary>
        public static bool ClearAbove(Map map, ABBandMap bands, IntVec3 c)
        {
            if (!SkyFloorsLand(map))
            {
                return true;
            }
            return ABSkyTrace.Column(map, bands, c, true).Band <= bands.BandOf(c);
        }

        /// <summary>The landing in this cell's column. Works for basement, gap, open-air and
        /// covered cells; never returns a basement or gap cell. A blocked column answers the
        /// cell where it stops, which IsLanding refuses.</summary>
        public static IntVec3 Resolve(Map map, ABBandMap bands, IntVec3 c)
        {
            if (bands == null || !bands.Banded || !c.InBounds(map))
            {
                return c;
            }
            int localZ = LocalZ(bands, c);
            return new IntVec3(c.x, 0, HitBand(map, bands, c.x, localZ) * bands.Slot + localZ);
        }

        /// <summary>Every cell of the rect is a landing, all on one floor.</summary>
        public static bool FootprintIsLanding(Map map, ABBandMap bands, CellRect r)
        {
            if (bands == null || !bands.Banded)
            {
                return true;
            }
            int band = -1;
            for (int z = r.minZ; z <= r.maxZ; z++)
            {
                for (int x = r.minX; x <= r.maxX; x++)
                {
                    IntVec3 c = new IntVec3(x, 0, z);
                    if (!IsLanding(map, bands, c))
                    {
                        return false;
                    }
                    int b = bands.BandOf(c);
                    if (band < 0)
                    {
                        band = b;
                    }
                    else if (b != band)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// A random landing that passes <paramref name="validator"/>: a uniform column, then the
        /// floor it lands on. A blocked column is skipped. The first <paramref name="reachChecks"/> candidates that pass are
        /// also asked for a route to the colony, and the first reachable one wins; after that
        /// the first candidate that passed is taken, reachable or not.
        /// </summary>
        public static bool TryRandomLanding(Map map, ABBandMap bands, Predicate<IntVec3> validator, int tries,
            int reachChecks, out IntVec3 cell)
        {
            return TryRandomLanding(map, bands, validator, tries, reachChecks, out cell, out _);
        }

        /// <summary>As above; <paramref name="reached"/> says whether the answer passed a reach
        /// check.</summary>
        public static bool TryRandomLanding(Map map, ABBandMap bands, Predicate<IntVec3> validator, int tries,
            int reachChecks, out IntVec3 cell, out bool reached)
        {
            reached = false;
            IntVec3 fallback = IntVec3.Invalid;
            int width = map.Size.x;
            int height = bands.bandHeight;
            for (int i = 0; i < tries; i++)
            {
                int x = Rand.Range(0, width);
                int localZ = Rand.Range(0, height);
                if (!TryLandColumn(map, bands, x, localZ, out IntVec3 c) || (validator != null && !validator(c)))
                {
                    continue;
                }
                if (reachChecks <= 0)
                {
                    cell = fallback.IsValid ? fallback : c;
                    return true;
                }
                reachChecks--;
                if (map.reachability.CanReachColony(c))
                {
                    cell = c;
                    reached = true;
                    return true;
                }
                if (!fallback.IsValid)
                {
                    fallback = c;
                }
            }
            cell = fallback;
            return fallback.IsValid;
        }

        /// <summary>
        /// A landing in a column near <paramref name="anchor"/>'s column. Each round draws up to
        /// 20 columns within the round's radius (<paramref name="radius"/> plus
        /// <paramref name="grow"/> per round) of the anchor's column, lands each by the ray
        /// cast, skips blocked columns, and takes the first that passes <paramref name="validator"/>. In the first
        /// <paramref name="reachRounds"/> rounds that cell must also reach the colony; after
        /// that the first cell that passed is taken. Measured in columns, so a colony in the
        /// basement or under a plateau gets the landing above it, then landings around that.
        /// </summary>
        public static bool TryLandingNearColumn(Map map, ABBandMap bands, IntVec3 anchor, int radius, int grow,
            int rounds, int reachRounds, Predicate<IntVec3> validator, out IntVec3 cell, out bool reached)
        {
            reached = false;
            IntVec3 fallback = IntVec3.Invalid;
            int width = map.Size.x;
            int height = bands.bandHeight;
            int ax = anchor.x;
            int az = LocalZ(bands, anchor);
            for (int round = 0; round < rounds; round++)
            {
                int r = radius + round * grow;
                IntVec3 found = IntVec3.Invalid;
                for (int k = 0; k < 20; k++)
                {
                    int dx = Rand.RangeInclusive(-r, r);
                    int dz = Rand.RangeInclusive(-r, r);
                    int x = ax + dx;
                    int localZ = az + dz;
                    if ((long)dx * dx + (long)dz * dz > (long)r * r
                        || x < 0 || x >= width || localZ < 0 || localZ >= height)
                    {
                        continue;
                    }
                    if (TryLandColumn(map, bands, x, localZ, out IntVec3 c) && (validator == null || validator(c)))
                    {
                        found = c;
                        break;
                    }
                }
                if (!found.IsValid)
                {
                    continue;
                }
                if (round >= reachRounds)
                {
                    cell = fallback.IsValid ? fallback : found;
                    return true;
                }
                if (map.reachability.CanReachColony(found))
                {
                    cell = found;
                    reached = true;
                    return true;
                }
                if (!fallback.IsValid)
                {
                    fallback = found;
                }
            }
            cell = fallback;
            return fallback.IsValid;
        }

        /// <summary>Find a reachable landing at the requested cell, near its column, or anywhere.
        /// Failed reach checks are costly, so limit the searches to 30 near and 50 anywhere.</summary>
        internal static bool TryFindColonyLanding(Map map, ABBandMap bands, IntVec3 cell,
            Predicate<IntVec3> validator, string what, out IntVec3 result)
        {
            if (cell.IsValid && cell.InBounds(map) && validator(cell) && map.reachability.CanReachColony(cell))
            {
                result = cell;
                return true;
            }
            if (cell.IsValid && cell.InBounds(map)
                && TryLandingNearColumn(map, bands, cell, 6, 2, 30, 30, validator, out result, out bool reachedNear)
                && reachedNear)
            {
                ABLog.Dev(what + " moved to a landing the colony can reach, near its column: " + cell + " -> " + result + ".");
                return true;
            }
            if (TryRandomLanding(map, bands, validator, 300, ReachChecks, out result, out bool reachedAnywhere)
                && reachedAnywhere)
            {
                ABLog.Dev(what + " moved to a landing the colony can reach: " + cell + " -> " + result + ".");
                return true;
            }
            result = IntVec3.Invalid;
            return false;
        }

        /// <summary>The cells a mech cluster at <paramref name="center"/> covers: its buildings'
        /// rect, stretched to take in its mechs' cells (which can lie outside it).</summary>
        public static CellRect ClusterRect(MechClusterSketch sketch, IntVec3 center)
        {
            CellRect r = sketch.buildingsSketch != null && sketch.buildingsSketch.Entities.Count > 0
                ? sketch.buildingsSketch.OccupiedRect.MovedBy(center)
                : CellRect.SingleCell(center);
            if (sketch.pawns != null)
            {
                for (int i = 0; i < sketch.pawns.Count; i++)
                {
                    r = r.Encapsulate(sketch.pawns[i].position + center);
                }
            }
            return r;
        }

        internal static ABBandMap ClusterBands(Map map)
        {
            ABBandMap bands = ABBands.CompOf(map);
            return bands != null && bands.Banded && !ABRandomFloors.Generating(map) ? bands : null;
        }

        private sealed class ClusterPlacement
        {
            private readonly Map map;
            private readonly ABBandMap bands;
            private readonly MechClusterSketch sketch;
            private readonly CellRect footprint;
            private readonly ThingDef pod;

            internal ClusterPlacement(Map map, ABBandMap bands, MechClusterSketch sketch, bool dropInPods)
            {
                this.map = map;
                this.bands = bands;
                this.sketch = sketch;
                footprint = ClusterRect(sketch, IntVec3.Zero);
                if (dropInPods && ABPodDescent.BandsWithSky(map) != null)
                {
                    pod = Faction.OfMechanoids.def.dropPodIncoming ?? ThingDefOf.DropPodIncoming;
                }
            }

            private bool PodKeepsPosition(IntVec3 cell, Rot4 rotation) =>
                pod == null || ABPodDescent.CanLandAt(map, bands, cell, pod.rotatable ? rotation : Rot4.North,
                    pod.size, pod.skyfaller.hitRoof);

            internal float Score(IntVec3 center)
            {
                CellRect occupied = footprint.MovedBy(center);
                if (!center.InBounds(map) || bands.InGutter(center)
                    || bands.BandOf(center) != bands.BandOf(occupied.CenterCell)
                    || !FootprintIsLanding(map, bands, occupied)
                    || sketch.buildingsSketch.IsSpawningBlocked(map, center, Faction.OfMechanoids))
                {
                    return -1f;
                }
                foreach (SketchEntity entity in sketch.buildingsSketch.Entities)
                {
                    if (entity is SketchThing thing && !PodKeepsPosition(center + thing.pos, thing.rot))
                    {
                        return -1f;
                    }
                    foreach (IntVec3 cell in entity.OccupiedRect)
                    {
                        // The vanilla callback offsets the occupied rect by the entity's spawn cell.
                        if (BlocksSkyfallers(map, cell + center) || BlocksSkyfallers(map, cell + center + entity.pos))
                        {
                            return -1f;
                        }
                    }
                }
                if (sketch.pawns != null)
                {
                    foreach (MechClusterSketch.Mech mech in sketch.pawns)
                    {
                        IntVec3 cell = mech.position + center;
                        if (!cell.Standable(map) || !PodKeepsPosition(cell, Rot4.North))
                        {
                            return -1f;
                        }
                        foreach (SketchEntity entity in sketch.buildingsSketch.Entities)
                        {
                            if (entity is SketchThing thing && thing.def.passability == Traversability.Impassable
                                && entity.OccupiedRect.Contains(mech.position))
                            {
                                return -1f;
                            }
                        }
                    }
                }
                return MechClusterUtility.GetClusterPositionScore(center, map, sketch);
            }

            internal IntVec3 Find()
            {
                IntVec3 best = IntVec3.Invalid;
                float bestScore = -1f;
                for (int i = 0; i < 200; i++)
                {
                    int x = Rand.Range(0, map.Size.x);
                    int localZ = Rand.Range(0, bands.bandHeight);
                    IntVec3 center = new IntVec3(x, 0, HitBand(map, bands, x, localZ) * bands.Slot + localZ);
                    float score = Score(center);
                    if (score >= 0f && score > bestScore)
                    {
                        best = center;
                        bestScore = score;
                        if (score >= 100f)
                        {
                            return best;
                        }
                    }
                }
                return best.IsValid ? best : FindExhaustive();
            }

            private IntVec3 FindExhaustive()
            {
                int lastBand = SkyFloorsLand(map) ? bands.bandCount - 1 : bands.surfaceBand;
                for (int band = bands.surfaceBand; band <= lastBand; band++)
                {
                    CellRect floor = bands.RectOfBand(band);
                    int minZ = Math.Max(floor.minZ, floor.minZ - footprint.minZ);
                    int maxZ = Math.Min(floor.maxZ, floor.maxZ - footprint.maxZ);
                    int minX = Math.Max(floor.minX, floor.minX - footprint.minX);
                    int maxX = Math.Min(floor.maxX, floor.maxX - footprint.maxX);
                    for (int z = minZ; z <= maxZ; z++)
                    {
                        for (int x = minX; x <= maxX; x++)
                        {
                            IntVec3 center = new IntVec3(x, 0, z);
                            if (Score(center) >= 0f)
                            {
                                return center;
                            }
                        }
                    }
                }
                return IntVec3.Invalid;
            }
        }

        internal static IntVec3 FitCluster(Map map, ABBandMap bands, MechClusterSketch sketch, IntVec3 center,
            bool dropInPods, bool nearRequestedCenter)
        {
            if (Faction.OfMechanoids == null || sketch?.buildingsSketch == null)
            {
                return IntVec3.Invalid;
            }

            var placement = new ClusterPlacement(map, bands, sketch, dropInPods);
            if (placement.Score(center) >= 0f)
            {
                return center;
            }
            if (nearRequestedCenter && center.InBounds(map))
            {
                IntVec3 landing = Resolve(map, bands, center);
                bool Fits(IntVec3 c) => placement.Score(c) >= 0f;
                if (Fits(landing))
                {
                    return landing;
                }
                if (TryLandingNearColumn(map, bands, landing, 4, 2, 15, 0, Fits, out IntVec3 near, out _))
                {
                    return near;
                }
            }
            return placement.Find();
        }

        private static bool BlocksSkyfallers(Map map, IntVec3 cell)
        {
            if (!cell.InBounds(map))
            {
                return false;
            }
            List<Thing> things = cell.GetThingList(map);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i].def.preventSkyfallersLandingOn)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The backstop's test for pods, and for every skyfaller with "Ground floor only": true
        /// when an incoming skyfaller at <paramref name="c"/> could not have fallen there. That is
        /// a cell in the basement or a gap, on open air, under a surface that stops drops, or
        /// (with sky floors off) on any floor but the ground.
        /// </summary>
        public static bool CannotFallTo(Map map, ABBandMap bands, IntVec3 c)
        {
            if (!c.InBounds(map))
            {
                return false;
            }
            if (bands.InGutter(c))
            {
                return true;
            }
            int band = bands.BandOf(c);
            if (band < bands.surfaceBand)
            {
                return true;
            }
            if (band > bands.surfaceBand)
            {
                if (!SkyFloorsLand(map) || map.terrainGrid.TerrainAt(c) == ABDefOf.AB_OpenAir)
                {
                    return true;
                }
            }
            // Only a real surface above refuses the cell. A blocked column (a wall top, or a top
            // floor roof that cannot be crossed) has no landing to move to, so a deliberately
            // placed skyfaller stays where it was asked.
            ABSkyTraceResult r = ABSkyTrace.Column(map, bands, c, true);
            return r.Lands && r.Band > band;
        }

        /// <summary>The landing in this cell's column, or a standable landing near it on the
        /// same floor, or a standable ground-floor cell near the column. Used by the backstop for
        /// pods, with "Ground floor only", and for a skyfaller spawned in a gap.</summary>
        public static IntVec3 ResolveStandable(Map map, ABBandMap bands, IntVec3 c)
        {
            IntVec3 r = Resolve(map, bands, c);
            if (r.Standable(map))
            {
                return r;
            }
            int band = bands.BandOf(r);
            if (CellFinder.TryFindRandomCellNear(r, map, 8,
                    x => bands.BandOf(x) == band && IsLanding(map, bands, x) && x.Standable(map), out IntVec3 near))
            {
                return near;
            }
            if (ABBandSafety.TryFindSurfaceCell(map, bands, r, true, out IntVec3 ground)
                && IsLanding(map, bands, ground))
            {
                return ground;
            }
            return r;
        }

        /// <summary>
        /// Where an incoming skyfaller other than a pod, spawned at <paramref name="c"/> with sky
        /// floors on, lands: the end of the fall in its column when a surface above stops the fall
        /// higher (this covers the basement), otherwise <paramref name="c"/>. With
        /// <paramref name="throughOpenAir"/>, open air does not stop the fall either. A gap cell is
        /// moved out of the gap. A blocked column has no end, so its cell is kept, and no
        /// neighbouring cell is substituted for an end that is not standable.
        /// </summary>
        public static IntVec3 FallEnd(Map map, ABBandMap bands, IntVec3 c, bool throughOpenAir)
        {
            if (!c.InBounds(map))
            {
                return c;
            }
            if (bands.InGutter(c))
            {
                return ResolveStandable(map, bands, c);
            }
            ABSkyTraceResult r = ABSkyTrace.Column(map, bands, c, true);
            if (!r.Lands)
            {
                return c;
            }
            int band = bands.BandOf(c);
            if (r.Band > band)
            {
                return r.Cell;
            }
            if (throughOpenAir && band > bands.surfaceBand && map.terrainGrid.TerrainAt(c) == ABDefOf.AB_OpenAir)
            {
                return r.Cell;
            }
            return c;
        }
    }

    /// <summary>G1: `IsGoodDropSpot` and every finder built on it accept only landings.</summary>
    [HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.CanPhysicallyDropInto))]
    internal static class Patch_DropCellFinder_ABCanPhysicallyDropInto
    {
        private static void Postfix(ref bool __result, IntVec3 c, Map map, bool canRoofPunch)
        {
            if (!__result)
            {
                return;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands != null && bands.Banded)
                {
                    __result = ABPodDescent.BandsWithSky(map) != null
                        ? ABPodDescent.IsLanding(map, bands, c, canRoofPunch)
                        : ABSkyLanding.IsLanding(map, bands, c);
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: drop landing check threw; using vanilla's answer: " + e, 661120401);
            }
        }
    }

    /// <summary>G2: a skyfaller or shuttle footprint must be all landings, on one floor.</summary>
    [HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.SkyfallerCanLandAt))]
    internal static class Patch_DropCellFinder_ABSkyfallerCanLandAt
    {
        private static void Postfix(ref bool __result, IntVec3 c, Map map, IntVec2 size)
        {
            if (!__result)
            {
                return;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands != null && bands.Banded
                    && !ABSkyLanding.FootprintIsLanding(map, bands, GenAdj.OccupiedRect(c, Rot4.North, size)))
                {
                    __result = false;
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: skyfaller footprint check threw; using vanilla's answer: " + e,
                    661120402);
            }
        }
    }

    /// <summary>
    /// G3: meteorites, ship chunks, the warped obelisk, volcanic debris and orbital debris (and mods
    /// that use `TryFindSkyfallerCell`). Vanilla's method runs as written, with its validator, flags,
    /// extra validator, out value and patches from other mods. Only its two candidate searches change
    /// on a banded map: the near search and the not-edge search keep vanilla's draws, budgets and
    /// exhaustive pass, but draw columns (x and the row within a floor) and hand the validator the
    /// landing each column ends on. The near radius is measured in columns, so later ship chunks land
    /// within 5 columns of the first, each on its own column's landing. The whole footprint must be
    /// landings on one floor. Off a banded map and during generation vanilla's searches run unchanged.
    /// </summary>
    [HarmonyPatch(typeof(CellFinderLoose), nameof(CellFinderLoose.TryFindSkyfallerCell))]
    internal static class Patch_CellFinderLoose_ABSkyfallerCell
    {
        private static readonly MethodInfo Near = AccessTools.Method(typeof(CellFinder), nameof(CellFinder.TryFindRandomCellNear));
        private static readonly MethodInfo NotEdge = AccessTools.Method(typeof(CellFinderLoose),
            nameof(CellFinderLoose.TryFindRandomNotEdgeCellWith));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            MethodInfo near = AccessTools.Method(typeof(Patch_CellFinderLoose_ABSkyfallerCell), nameof(LandedNear));
            MethodInfo notEdge = AccessTools.Method(typeof(Patch_CellFinderLoose_ABSkyfallerCell), nameof(LandedNotEdge));
            if (Near == null || NotEdge == null || near == null || notEdge == null)
            {
                Log.Error(ABLog.Tag + " V2: skyfaller cell search methods not found; skyfallers use vanilla's cells.");
                return codes;
            }
            int nearAt = -1, notEdgeAt = -1, nearCount = 0, notEdgeCount = 0;
            for (int i = 0; i < codes.Count; i++)
            {
                if (codes[i].Calls(Near))
                {
                    nearAt = i;
                    nearCount++;
                }
                else if (codes[i].Calls(NotEdge))
                {
                    notEdgeAt = i;
                    notEdgeCount++;
                }
            }
            if (nearCount != 1 || notEdgeCount != 1)
            {
                Log.Error(ABLog.Tag + " V2: TryFindSkyfallerCell has " + nearCount + " near and " + notEdgeCount
                    + " not-edge searches, expected 1 each; skyfallers use vanilla's cells.");
                return codes;
            }
            // Each replacement takes the skyfaller def as an extra last argument.
            codes[nearAt].operand = near;
            codes[notEdgeAt].operand = notEdge;
            codes.Insert(Math.Max(nearAt, notEdgeAt), new CodeInstruction(OpCodes.Ldarg_0));
            codes.Insert(Math.Min(nearAt, notEdgeAt), new CodeInstruction(OpCodes.Ldarg_0));
            return codes;
        }

        /// <summary>The map's bands when this search draws landed columns, else null.</summary>
        private static ABBandMap Bands(Map map, ThingDef skyfaller)
        {
            ABBandMap bands = ABBands.CompOf(map);
            return bands != null && bands.Banded && skyfaller != null && !ABRandomFloors.Generating(map) ? bands : null;
        }

        /// <summary>The landing of column (x, <paramref name="localZ"/>) when the skyfaller's footprint there
        /// is all landings on one floor and <paramref name="validator"/> accepts it.</summary>
        private static bool TryColumn(Map map, ABBandMap bands, int x, int localZ, IntVec2 size,
            Predicate<IntVec3> validator, out IntVec3 cell)
        {
            cell = IntVec3.Invalid;
            if (x < 0 || x >= map.Size.x || localZ < 0 || localZ >= bands.bandHeight
                || !ABSkyLanding.TryLandColumn(map, bands, x, localZ, out IntVec3 landing)
                || !ABSkyLanding.FootprintIsLanding(map, bands, GenAdj.OccupiedRect(landing, Rot4.North, size))
                || !validator(landing))
            {
                return false;
            }
            cell = landing;
            return true;
        }

        /// <summary>`CellFinder.TryFindRandomCellNear` over columns: the same square, clamps, draws and
        /// exhaustive pass, with x and the row within a floor. Fails with <paramref name="root"/>, as vanilla.</summary>
        internal static bool LandedNear(IntVec3 root, Map map, int squareRadius, Predicate<IntVec3> validator,
            out IntVec3 result, int maxTries, ThingDef skyfaller)
        {
            ABBandMap bands = Bands(map, skyfaller);
            if (bands == null)
            {
                return CellFinder.TryFindRandomCellNear(root, map, squareRadius, validator, out result, maxTries);
            }
            IntVec2 size = skyfaller.size;
            int rz = root.z >= 0 ? ABSkyTrace.LocalZ(bands, root) : root.z;
            int minX = root.x - squareRadius;
            int maxX = root.x + squareRadius;
            int minZ = rz - squareRadius;
            int maxZ = rz + squareRadius;
            int area = unchecked((maxX - minX + 1) * (maxZ - minZ + 1));
            // Vanilla clamps the top to the size, one past the last cell; that cell fails like vanilla's.
            minX = Math.Max(minX, 0);
            minZ = Math.Max(minZ, 0);
            maxX = Math.Min(maxX, map.Size.x);
            maxZ = Math.Min(maxZ, bands.bandHeight);
            bool bounded = maxTries >= 0 && maxTries < area;
            int tries = bounded ? maxTries : 20;
            for (int i = 0; i < tries; i++)
            {
                int x = Rand.RangeInclusive(minX, maxX);
                int z = Rand.RangeInclusive(minZ, maxZ);
                if (TryColumn(map, bands, x, z, size, validator, out result))
                {
                    return true;
                }
            }
            if (!bounded)
            {
                var xs = new List<int>();
                var zs = new List<int>();
                for (int x = minX; x <= maxX; x++)
                {
                    xs.Add(x);
                }
                for (int z = minZ; z <= maxZ; z++)
                {
                    zs.Add(z);
                }
                xs.Shuffle();
                zs.Shuffle();
                foreach (int x in xs)
                {
                    foreach (int z in zs)
                    {
                        if (TryColumn(map, bands, x, z, size, validator, out result))
                        {
                            return true;
                        }
                    }
                }
            }
            result = root;
            return false;
        }

        /// <summary>`CellFinderLoose.TryFindRandomNotEdgeCellWith` over columns: 1000 draws at least
        /// <paramref name="minEdgeDistance"/> from a floor's edge, as `CellFinder.RandomNotEdgeCell`
        /// draws them on the ground floor.</summary>
        internal static bool LandedNotEdge(int minEdgeDistance, Predicate<IntVec3> validator, Map map, out IntVec3 result,
            ThingDef skyfaller)
        {
            ABBandMap bands = Bands(map, skyfaller);
            if (bands == null)
            {
                return CellFinderLoose.TryFindRandomNotEdgeCellWith(minEdgeDistance, validator, map, out result);
            }
            IntVec2 size = skyfaller.size;
            int margin = Math.Max(0, minEdgeDistance);
            CellRect ground = bands.RectOfBand(bands.surfaceBand);
            if (ABRandomFloors.MarginFits(ground, margin))
            {
                for (int i = 0; i < 1000; i++)
                {
                    IntVec3 c = ABRandomFloors.NotEdgeCellIn(ground, margin);
                    if (TryColumn(map, bands, c.x, c.z - ground.minZ, size, validator, out result))
                    {
                        return true;
                    }
                }
            }
            result = IntVec3.Invalid;
            return false;
        }
    }

    /// <summary>G4: the player's shuttle targeter, permit shuttles and shuttles dropped by
    /// transporters refuse a footprint that is not all landings on one floor, and say
    /// why.</summary>
    [HarmonyPatch(typeof(RoyalTitlePermitWorker_CallShuttle), nameof(RoyalTitlePermitWorker_CallShuttle.ShuttleCanLandHere))]
    internal static class Patch_CallShuttle_ABShuttleCanLandHere
    {
        private static void Postfix(LocalTargetInfo target, Map map, ThingDef shuttleDef, Rot4? rot,
            ref AcceptanceReport __result)
        {
            if (!__result.Accepted || map == null || !target.IsValid)
            {
                return;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                ThingDef def = shuttleDef ?? ThingDefOf.Shuttle;
                CellRect rect = GenAdj.OccupiedRect(target.Cell, rot ?? def.defaultPlacingRot, def.size);
                if (ABSkyLanding.FootprintIsLanding(map, bands, rect))
                {
                    return;
                }
                bool covered = false;
                foreach (IntVec3 c in rect)
                {
                    if (c.InBounds(map) && !bands.InGutter(c) && !ABSkyLanding.ClearAbove(map, bands, c))
                    {
                        covered = true;
                        break;
                    }
                }
                __result = new AcceptanceReport("ShuttleCannotLand".Translate() + ": "
                    + (covered ? "AB_ShuttleBlockedAbove" : "AB_ShuttleNoLanding").Translate());
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: shuttle landing check threw; using vanilla's answer: " + e, 661120404);
            }
        }
    }

    /// <summary>R1: a drop aimed at a point (transport pods, `DropThingsNear`, specific-location
    /// raids, quest and reward drops) searches around the landing in that point's column. Aimed
    /// under a plateau it lands on the plateau; aimed at a basement colonist it lands on the
    /// ground above. The 8-argument overload calls this one.</summary>
    [HarmonyPatch]
    internal static class Patch_DropCellFinder_ABDropSpotNear
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(DropCellFinder), nameof(DropCellFinder.TryFindDropSpotNear), new[]
            {
                typeof(IntVec3), typeof(Map), typeof(IntVec3).MakeByRefType(), typeof(bool), typeof(bool), typeof(int),
                typeof(bool), typeof(IntVec2?), typeof(bool)
            });
        }

        private static void Prefix(ref IntVec3 center, Map map, bool canRoofPunch)
        {
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !center.IsValid || !center.InBounds(map)
                    || ABRandomFloors.Generating(map))
                {
                    return;
                }
                // The search's own validator checks the footprint; the centre is the column's end
                // with the caller's roof permission. A blocked column has no landing, so the
                // search starts from the ground floor in that column.
                IntVec3 landing;
                if (ABPodDescent.BandsWithSky(map) != null)
                {
                    ABSkyTraceResult r = ABSkyTrace.Column(map, bands, center, canRoofPunch);
                    landing = r.Lands ? r.Cell : ABSkyTrace.OnBand(bands, center, bands.surfaceBand);
                }
                else
                {
                    landing = ABSkyLanding.Resolve(map, bands, center);
                }
                if (landing != center)
                {
                    ABLog.Dev("Drop centre moved to its column's landing: " + center + " -> " + landing + ".");
                    center = landing;
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: drop centre re-base threw; using the requested centre: " + e, 661120405);
            }
        }
    }

    /// <summary>
    /// R2: vanilla's `RandomDropSpot` keeps its two passes, predicates, 1000-draw budgets and
    /// Invalid on failure. Only the candidate source of each pass changes: on a banded map with
    /// sky floors in play a draw is a uniform column, and the predicate sees the cell where a drop
    /// that can break thin roofs ends in it. A blocked column fails the draw. `FindSafeLandingSpot`
    /// and the other callers take these cells unchanged.
    /// </summary>
    [HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.RandomDropSpot))]
    internal static class Patch_DropCellFinder_ABRandomDropSpot
    {
        private static readonly MethodInfo RandomCellWith = AccessTools.Method(typeof(CellFinderLoose),
            nameof(CellFinderLoose.RandomCellWith), new[] { typeof(Predicate<IntVec3>), typeof(Map), typeof(int) });

        // Called through a delegate so the JIT cannot inline past other mods' patches on it.
        private static readonly Func<Predicate<IntVec3>, Map, int, IntVec3> VanillaRandomCellWith = CellFinderLoose.RandomCellWith;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            MethodInfo landed = AccessTools.Method(typeof(Patch_DropCellFinder_ABRandomDropSpot), nameof(LandedCellWith));
            if (RandomCellWith == null || landed == null)
            {
                Log.Error(ABLog.Tag + " V2: RandomDropSpot search methods not found; random drops use vanilla's cells.");
                return codes;
            }
            var calls = new List<CodeInstruction>();
            foreach (CodeInstruction code in codes)
            {
                if (code.Calls(RandomCellWith))
                {
                    calls.Add(code);
                }
            }
            if (calls.Count != 2)
            {
                Log.Error(ABLog.Tag + " V2: RandomDropSpot has " + calls.Count
                    + " random cell searches, expected 2; random drops use vanilla's cells.");
                return codes;
            }
            foreach (CodeInstruction code in calls)
            {
                code.operand = landed;
            }
            return codes;
        }

        /// <summary>`CellFinderLoose.RandomCellWith` with landed columns as its candidates. Off a banded
        /// map, or with ground-only floors, it calls vanilla's `RandomCellWith`.</summary>
        internal static IntVec3 LandedCellWith(Predicate<IntVec3> validator, Map map, int maxTries)
        {
            if (!Projects(map))
            {
                return VanillaRandomCellWith(validator, map, maxTries);
            }
            TryLandedCellWith(validator, map, maxTries, out IntVec3 cell);
            return cell;
        }

        private static bool Projects(Map map)
        {
            ABBandMap bands = ABBands.CompOf(map);
            return bands != null && bands.Banded && ABRandomFloors.AnyFloor(map);
        }

        /// <summary>`CellFinderLoose.TryGetRandomCellWith` with landed columns as its candidates. Off a
        /// banded map, or with ground-only floors, it is vanilla's search.</summary>
        internal static bool TryLandedCellWith(Predicate<IntVec3> validator, Map map, int maxTries, out IntVec3 result)
        {
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !ABRandomFloors.AnyFloor(map))
                {
                    return CellFinderLoose.TryGetRandomCellWith(validator, map, maxTries, out result);
                }
                int width = map.Size.x;
                int height = bands.bandHeight;
                for (int i = 0; i < maxTries; i++)
                {
                    int x = Rand.Range(0, width);
                    int localZ = Rand.Range(0, height);
                    if (ABSkyLanding.TryLandColumn(map, bands, x, localZ, out result) && validator(result))
                    {
                        return true;
                    }
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: random drop spot threw; using vanilla's: " + e, 661120406);
                return CellFinderLoose.TryGetRandomCellWith(validator, map, maxTries, out result);
            }
            result = IntVec3.Invalid;
            return false;
        }

        /// <summary>Point each call to `CellFinderLoose.TryGetRandomCellWith` in
        /// <paramref name="instructions"/> at `TryLandedCellWith`. Leaves the method unchanged unless
        /// it has exactly <paramref name="expected"/> such calls.</summary>
        internal static IEnumerable<CodeInstruction> LandTryGetRandomCell(IEnumerable<CodeInstruction> instructions,
            int expected, string what)
        {
            MethodInfo vanilla = AccessTools.Method(typeof(CellFinderLoose), nameof(CellFinderLoose.TryGetRandomCellWith),
                new[] { typeof(Predicate<IntVec3>), typeof(Map), typeof(int), typeof(IntVec3).MakeByRefType() });
            MethodInfo landed = AccessTools.Method(typeof(Patch_DropCellFinder_ABRandomDropSpot), nameof(TryLandedCellWith));
            var codes = new List<CodeInstruction>(instructions);
            if (vanilla == null || landed == null)
            {
                Log.Error(ABLog.Tag + " V2: " + what + " search methods not found; it uses vanilla's cells.");
                return codes;
            }
            var calls = codes.Where(code => code.Calls(vanilla)).ToList();
            if (calls.Count != expected)
            {
                Log.Error(ABLog.Tag + " V2: " + what + " has " + calls.Count + " random cell searches, expected "
                    + expected + "; it uses vanilla's cells.");
                return codes;
            }
            foreach (CodeInstruction code in calls)
            {
                code.operand = landed;
            }
            return codes;
        }
    }

    /// <summary>
    /// R3, the backstop. With sky floors on, an incoming skyfaller other than a pod is moved only
    /// where a surface above stops its fall (`FallEnd`), to that surface in the same column, or
    /// out of a gap. Open air and blocked columns are kept as asked: a skyfaller spawned there on
    /// purpose (dev tools, other mods) gets vanilla's result. Vanilla callers that pick cells
    /// without the gates rely on the move: ship landing beacon zones, flying animals, quest cells
    /// from walkable or buildable searches. Shuttle arrivals are settled earlier, open air
    /// included (Patch_ShipJob_Arrive_ABCell). With "Ground floor only", and for pods, the older
    /// rule applies (`CannotFallTo`, `ResolveStandable`); with sky floors on, ABPodDescent places
    /// pods. Leaving skyfallers, gravship landings, loads and generation are left alone.
    /// </summary>
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.Spawn), new Type[]
    {
        typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4), typeof(WipeMode), typeof(bool), typeof(bool)
    })]
    internal static class Patch_GenSpawn_ABSkyfallerLanding
    {
        private static void Prefix(Thing newThing, ref IntVec3 loc, Map map, bool respawningAfterLoad)
        {
            if (respawningAfterLoad || !(newThing is Skyfaller) || map == null)
            {
                return;
            }
            try
            {
                if (newThing.def.skyfaller == null || newThing.def.skyfaller.reversed
                    || VanillaGravshipCompat.IsLandingStructure(newThing))
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || ABRandomFloors.Generating(map))
                {
                    return;
                }
                IntVec3 moved;
                bool pod = newThing is DropPodIncoming;
                if (pod && ABPodDescent.BandsWithSky(map) != null)
                {
                    return;
                }
                if (pod || !ABSkyLanding.SkyFloorsLand(map))
                {
                    if (!ABSkyLanding.CannotFallTo(map, bands, loc))
                    {
                        return;
                    }
                    moved = ABSkyLanding.ResolveStandable(map, bands, loc);
                }
                else
                {
                    moved = ABSkyLanding.FallEnd(map, bands, loc, throughOpenAir: false);
                    if (moved == loc)
                    {
                        return;
                    }
                }
                ABLog.Dev("Incoming " + newThing.def.defName + " moved to a landing: " + loc + " -> " + moved + ".");
                loc = moved;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: skyfaller landing backstop threw; spawning where asked: " + e,
                    661120407);
            }
        }
    }

    /// <summary>
    /// A transport ship arrival (quest shuttles, permits, the player's shuttles) whose cell is
    /// under a surface, in the basement or on open air takes the end of the fall in that column,
    /// before its passengers leave the world. Left on open air, vanilla cannot place the shuttle
    /// or its contents. Sky floors on only; any other cell is kept.
    /// </summary>
    [HarmonyPatch(typeof(ShipJob_Arrive), nameof(ShipJob_Arrive.TryStart))]
    internal static class Patch_ShipJob_Arrive_ABCell
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo cell = AccessTools.Field(typeof(ShipJob_Arrive), nameof(ShipJob_Arrive.cell));
            MethodInfo best = AccessTools.Method(typeof(DropCellFinder), nameof(DropCellFinder.GetBestShuttleLandingSpot),
                new[] { typeof(Map), typeof(Faction) });
            MethodInfo getMap = AccessTools.PropertyGetter(typeof(MapParent), nameof(MapParent.Map));
            int call = code.FindIndex(instruction => instruction.Calls(best));
            int parent = code.FindLastIndex(call < 0 ? 0 : call, instruction => instruction.Calls(getMap)) - 1;
            int after = call + 2;
            if (call < 0 || parent < 0 || !code[parent].IsLdloc() || !code[call + 1].StoresField(cell)
                || after >= code.Count || code[after].labels.Count == 0)
            {
                throw new InvalidOperationException("Unexpected shuttle arrival path");
            }
            code.InsertRange(after, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[after]),
                new CodeInstruction(code[parent].opcode, code[parent].operand),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Patch_ShipJob_Arrive_ABCell), nameof(Land)))
            });
            return code;
        }

        private static void Land(ShipJob_Arrive job, MapParent mapParent)
        {
            try
            {
                Map map = mapParent?.Map;
                ABBandMap bands = map == null ? null : ABBands.CompOf(map);
                if (bands == null || !bands.Banded || ABRandomFloors.Generating(map) || !ABSkyLanding.SkyFloorsLand(map)
                    || !job.cell.IsValid)
                {
                    return;
                }
                IntVec3 end = ABSkyLanding.FallEnd(map, bands, job.cell, throughOpenAir: true);
                if (end != job.cell)
                {
                    ABLog.Dev("Shuttle arrival moved to a landing: " + job.cell + " -> " + end + ".");
                    job.cell = end;
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: shuttle arrival landing threw; arriving where asked: " + e, 661120408);
            }
        }
    }

    /// <summary>
    /// The trade spot (trade ships, ransom, royal rewards, quest drops that use it, and the
    /// centre drops that borrow it) is meant to be by the colony. With sky floors in play a
    /// beacon's column can land on a plateau the colony cannot reach. Vanilla's spot is kept
    /// when the colony can reach it, or when no reachable landing turns up near its column or
    /// anywhere; otherwise the reachable landing is used.
    /// </summary>
    [HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.TradeDropSpot))]
    internal static class Patch_DropCellFinder_ABTradeDropSpot
    {
        private static void Postfix(Map map, ref IntVec3 __result)
        {
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !__result.IsValid || !ABRandomFloors.AnyFloor(map))
                {
                    return;
                }
                if (ABSkyLanding.TryFindColonyLanding(map, bands, __result,
                        c => DropCellFinder.IsGoodDropSpot(c, map, false, false), "Trade drop", out IntVec3 found))
                {
                    __result = found;
                }
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: trade drop reach check threw; using vanilla's spot: " + e, 661120408);
            }
        }
    }

    /// <summary>Quest reward pods keep vanilla's order: a random unroofed cell the colony can
    /// reach, then `RandomDropSpot`. With sky floors in play the first search draws landed
    /// columns, so a cell under a plateau is never taken for the landing above it.</summary>
    [HarmonyPatch(typeof(QuestPart_DropPods), "GetRandomDropSpot")]
    internal static class Patch_QuestPart_DropPods_ABDropSpot
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Patch_DropCellFinder_ABRandomDropSpot.LandTryGetRandomCell(instructions, 1, "QuestPart_DropPods.GetRandomDropSpot");
    }

    /// <summary>The quest generator keeps vanilla's search (standable, unroofed, explored, away
    /// from the edge, reachable by the colony, or no spot). With sky floors in play it draws
    /// landed columns.</summary>
    [HarmonyPatch(typeof(QuestNode_GetDropSpot), "TryFindDropSpot")]
    internal static class Patch_QuestNode_GetDropSpot_ABDropSpot
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            Patch_DropCellFinder_ABRandomDropSpot.LandTryGetRandomCell(instructions, 1, "QuestNode_GetDropSpot.TryFindDropSpot");
    }

    /// <summary>
    /// Centre-drop raids, transport pods that arrive by centre drop and mech clusters that drop close
    /// to the colony. Vanilla's search runs as written: its anchor (a random colonist, or a colony
    /// building's drop spot, or the map centre), its close-walk or square candidate, its 300 rounds,
    /// its roof, indoor and fog checks, and its failure with a random cell. On a banded map with
    /// sky floors in play each candidate is moved to where a drop in its column lands, with the
    /// caller's roof permission, before vanilla checks it. The square search draws rows of the
    /// anchor's floor, so it never reaches across a seam into another floor's rows. A colony in the
    /// basement or under a plateau therefore gets the landing above the cells near it. A blocked
    /// column keeps its cell,
    /// which the landing gate refuses. With "Ground floor only" the column ends on the ground floor.
    /// </summary>
    [HarmonyPatch(typeof(DropCellFinder), nameof(DropCellFinder.TryFindRaidDropCenterClose))]
    internal static class Patch_DropCellFinder_ABRaidDropCenterClose
    {
        private static readonly MethodInfo Closewalk = AccessTools.Method(typeof(CellFinder),
            nameof(CellFinder.RandomClosewalkCellNear));
        private static readonly MethodInfo Near = AccessTools.Method(typeof(CellFinder), nameof(CellFinder.TryFindRandomCellNear));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            MethodInfo closewalk = AccessTools.Method(typeof(Patch_DropCellFinder_ABRaidDropCenterClose), nameof(LandedClosewalk));
            MethodInfo near = AccessTools.Method(typeof(Patch_DropCellFinder_ABRaidDropCenterClose), nameof(LandedNear));
            if (Closewalk == null || Near == null || closewalk == null || near == null)
            {
                Log.Error(ABLog.Tag + " V2: raid drop centre search methods not found; raid centres use vanilla's cells.");
                return codes;
            }
            int closewalkAt = codes.FindIndex(code => code.Calls(Closewalk));
            int nearAt = codes.FindIndex(code => code.Calls(Near));
            int closewalkCount = codes.Count(code => code.Calls(Closewalk));
            int nearCount = codes.Count(code => code.Calls(Near));
            if (closewalkCount != 1 || nearCount != 1)
            {
                Log.Error(ABLog.Tag + " V2: TryFindRaidDropCenterClose has " + closewalkCount + " close-walk and " + nearCount
                    + " near searches, expected 1 each; raid centres use vanilla's cells.");
                return codes;
            }
            // Each replacement takes the caller's roof permission (argument 2) as an extra last argument.
            codes[closewalkAt].operand = closewalk;
            codes[nearAt].operand = near;
            codes.Insert(Math.Max(closewalkAt, nearAt), new CodeInstruction(OpCodes.Ldarg_2));
            codes.Insert(Math.Min(closewalkAt, nearAt), new CodeInstruction(OpCodes.Ldarg_2));
            return codes;
        }

        internal static IntVec3 LandedClosewalk(IntVec3 root, Map map, int radius, Predicate<IntVec3> extraValidator,
            bool canRoofPunch)
        {
            return Land(CellFinder.RandomClosewalkCellNear(root, map, radius, extraValidator), map, canRoofPunch);
        }

        /// <summary>`CellFinder.TryFindRandomCellNear` over the columns of the anchor's floor: vanilla's square,
        /// clamps, budget and draws, with x and the row within a floor, so the square never crosses a seam into
        /// another floor. Each candidate is its column's landing. Vanilla's one-past-the-end draws stay off the map.
        /// Fails with <paramref name="root"/>, as vanilla.</summary>
        internal static bool LandedNear(IntVec3 root, Map map, int squareRadius, Predicate<IntVec3> validator,
            out IntVec3 result, int maxTries, bool canRoofPunch)
        {
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !root.InBounds(map) || ABRandomFloors.Generating(map))
            {
                return CellFinder.TryFindRandomCellNear(root, map, squareRadius, validator, out result, maxTries);
            }
            int band = bands.BandOf(root);
            int rz = ABSkyTrace.LocalZ(bands, root);
            int minX = root.x - squareRadius;
            int maxX = root.x + squareRadius;
            int minZ = rz - squareRadius;
            int maxZ = rz + squareRadius;
            int area = unchecked((maxX - minX + 1) * (maxZ - minZ + 1));
            minX = Math.Max(minX, 0);
            minZ = Math.Max(minZ, 0);
            maxX = Math.Min(maxX, map.Size.x);
            maxZ = Math.Min(maxZ, bands.bandHeight);
            bool bounded = maxTries >= 0 && maxTries < area;
            int tries = bounded ? maxTries : 20;
            for (int i = 0; i < tries; i++)
            {
                int x = Rand.RangeInclusive(minX, maxX);
                int z = Rand.RangeInclusive(minZ, maxZ);
                IntVec3 c = Candidate(map, bands, band, x, z, canRoofPunch);
                if (validator == null || validator(c))
                {
                    result = c;
                    return true;
                }
            }
            if (!bounded)
            {
                var xs = new List<int>();
                var zs = new List<int>();
                for (int x = minX; x <= maxX; x++)
                {
                    xs.Add(x);
                }
                for (int z = minZ; z <= maxZ; z++)
                {
                    zs.Add(z);
                }
                xs.Shuffle();
                zs.Shuffle();
                foreach (int x in xs)
                {
                    foreach (int z in zs)
                    {
                        IntVec3 c = Candidate(map, bands, band, x, z, canRoofPunch);
                        if (validator == null || validator(c))
                        {
                            result = c;
                            return true;
                        }
                    }
                }
            }
            result = root;
            return false;
        }

        /// <summary>The landing of column (x, <paramref name="localZ"/>), or the cell on <paramref name="band"/> when
        /// the column is blocked. A draw one past the last column or row is off the map, which the gate refuses.</summary>
        private static IntVec3 Candidate(Map map, ABBandMap bands, int band, int x, int localZ, bool canRoofPunch)
        {
            if (x >= map.Size.x || localZ >= bands.bandHeight)
            {
                return new IntVec3(x, 0, map.Size.z);
            }
            return Land(new IntVec3(x, 0, band * bands.Slot + localZ), map, canRoofPunch);
        }

        /// <summary>Where a drop in <paramref name="c"/>'s column lands, or <paramref name="c"/> when the map is not
        /// banded, is being generated, or the column is blocked.</summary>
        internal static IntVec3 Land(IntVec3 c, Map map, bool canRoofPunch)
        {
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !c.IsValid || !c.InBounds(map) || ABRandomFloors.Generating(map))
                {
                    return c;
                }
                ABSkyTraceResult r = ABSkyTrace.Column(map, bands, c, canRoofPunch);
                return r.Lands ? r.Cell : c;
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: raid drop centre column threw; using vanilla's cell: " + e, 661120411);
                return c;
            }
        }
    }

    [HarmonyPatch(typeof(MechClusterUtility), nameof(MechClusterUtility.FindClusterPosition))]
    internal static class Patch_MechClusterUtility_ABFindClusterPosition
    {
        private static void Postfix(Map map, MechClusterSketch sketch, ref IntVec3 __result)
        {
            ABBandMap bands = ABSkyLanding.ClusterBands(map);
            if (bands != null)
            {
                __result = ABSkyLanding.FitCluster(map, bands, sketch, __result,
                    dropInPods: true, nearRequestedCenter: false);
            }
        }
    }

    [HarmonyPatch(typeof(MechClusterUtility), nameof(MechClusterUtility.SpawnCluster))]
    internal static class Patch_MechClusterUtility_ABSpawnCluster
    {
        private static bool Prefix(ref IntVec3 center, Map map, MechClusterSketch sketch, bool dropInPods,
            ref List<Thing> __result)
        {
            ABBandMap bands = ABSkyLanding.ClusterBands(map);
            if (bands == null)
            {
                return true;
            }
            // An invalid center from FindClusterPosition already represents an exhausted search.
            if (center.IsValid)
            {
                center = ABSkyLanding.FitCluster(map, bands, sketch, center, dropInPods, nearRequestedCenter: true);
                if (center.IsValid)
                {
                    return true;
                }
            }
            __result = new List<Thing>();
            return false;
        }
    }

    [HarmonyPatch(typeof(PawnsArrivalModeWorker_ClusterDrop), nameof(PawnsArrivalModeWorker_ClusterDrop.TryResolveRaidSpawnCenter))]
    internal static class Patch_ClusterDrop_ABResolve
    {
        private static bool Prefix(IncidentParms parms, ref bool __result)
        {
            if (!parms.spawnCenter.IsValid || !(parms.target is Map map) || ABSkyLanding.ClusterBands(map) is not ABBandMap bands)
            {
                return true;
            }
            parms.spawnCenter = ABSkyLanding.FitCluster(map, bands, parms.mechClusterSketch, parms.spawnCenter,
                dropInPods: true, nearRequestedCenter: true);
            parms.spawnRotation = Rot4.Random;
            __result = parms.spawnCenter.IsValid;
            return false;
        }

        private static void Postfix(IncidentParms parms, ref bool __result)
        {
            if (parms.target is Map map && ABSkyLanding.ClusterBands(map) != null)
            {
                __result &= parms.spawnCenter.IsValid;
            }
        }
    }

    [HarmonyPatch(typeof(QuestPart_MechCluster), nameof(QuestPart_MechCluster.Notify_QuestSignalReceived))]
    internal static class Patch_QuestPart_MechCluster_ABSpawn
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo spawn = AccessTools.Method(typeof(MechClusterUtility), nameof(MechClusterUtility.SpawnCluster));
            int call = code.FindIndex(instruction => instruction.Calls(spawn));
            if (call < 0 || code[call + 1].opcode != OpCodes.Pop || code[code.Count - 1].opcode != OpCodes.Ret)
            {
                throw new InvalidOperationException("Unexpected quest mech cluster spawn path");
            }

            Label done = generator.DefineLabel();
            code[code.Count - 1].labels.Add(done);
            code[call + 1] = new CodeInstruction(OpCodes.Brfalse, done).MoveLabelsFrom(code[call + 1]);
            code[call].operand = AccessTools.Method(typeof(Patch_QuestPart_MechCluster_ABSpawn), nameof(Spawn));
            code.InsertRange(call, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[call]),
                new CodeInstruction(OpCodes.Ldflda, AccessTools.Field(typeof(QuestPart_MechCluster), "spawnedClusterPos"))
            });
            return code;
        }

        private static bool Spawn(IntVec3 center, Map map, MechClusterSketch sketch, bool dropInPods,
            bool canAssaultColony, string questTag, ref IntVec3 spawnedCenter)
        {
            ABBandMap bands = ABSkyLanding.ClusterBands(map);
            if (bands != null)
            {
                center = ABSkyLanding.FitCluster(map, bands, sketch, center, dropInPods, nearRequestedCenter: true);
            }
            if (!center.IsValid || MechClusterUtility.SpawnCluster(center, map, sketch, dropInPods, canAssaultColony, questTag).Count == 0)
            {
                spawnedCenter = IntVec3.Invalid;
                return false;
            }
            spawnedCenter = center;
            return true;
        }
    }

    [HarmonyPatch(typeof(Verb_MechCluster), "TryCastShot")]
    internal static class Patch_Verb_MechCluster_ABSpawn
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo spawn = AccessTools.Method(typeof(MechClusterUtility), nameof(MechClusterUtility.SpawnCluster));
            int call = code.FindIndex(instruction => instruction.Calls(spawn));
            if (call < 0 || code[call + 1].opcode != OpCodes.Pop)
            {
                throw new InvalidOperationException("Unexpected mech cluster verb spawn path");
            }

            Label failed = generator.DefineLabel();
            code[call + 1] = new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(List<Thing>), nameof(List<Thing>.Count)))
                .MoveLabelsFrom(code[call + 1]);
            code.Insert(call + 2, new CodeInstruction(OpCodes.Brfalse, failed));
            code.Add(new CodeInstruction(OpCodes.Ldc_I4_0).WithLabels(failed));
            code.Add(new CodeInstruction(OpCodes.Ret));
            return code;
        }
    }
}
