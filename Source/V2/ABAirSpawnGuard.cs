using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// NOTHING COMES TO REST ON OPEN AIR.
    ///
    /// Some mods place things after generation has finished and check only that a cell is
    /// empty, so open air above the colony looks like the best spot on the map. The carve has
    /// already run by then and cannot clean up after them.
    ///
    /// ⚠ WHY THIS IS NOT ABBandSafety's EXISTING NET, WHICH LOOKS LIKE IT SHOULD COVER IT.
    /// `Patch_GenSpawn_ABNoVoidSpawn` is scoped two ways that both exclude this case, and
    /// both scopes are correct for what that file is about:
    ///   * it only fires for `Thing is Pawn` - a wreck is a Building;
    ///   * `ABBandSafety.InVoid` means THE GUTTER (out of bounds, or the impassable seam
    ///     rows between bands). A sky band's `AB_OpenAir` is not the gutter: it is a
    ///     legitimate in-band cell that simply has nothing under it.
    /// So the two files answer different questions. That one says "never spawn into the
    /// seam"; this one says "never come to rest on a cell with no floor". Keeping them
    /// apart keeps each rationale readable, and Harmony runs both prefixes happily.
    ///
    /// THE INVARIANT, stated once so future work can lean on it: a Thing that rests on the
    /// ground may not occupy a cell whose terrain is `AB_OpenAir`, or `Space` on a floor above
    /// the ground floor. The exception over `Space` is buildings whose terrain needs vanilla
    /// finds met there, such as wall attachments. That is a property of
    /// the MAP, not of any one mod, so enforcing it here fixes every present and future
    /// scatterer that reaches the normal spawn API - which is the same argument
    /// ABBandedGeneration makes for carving after the gensteps rather than constraining
    /// each one.
    ///
    /// ⚠ RELOCATE, NEVER REJECT. Cancelling the spawn would leave the other mod holding a
    /// live, unspawned Thing it believes it placed, and silently delete content the player
    /// paid for. We only correct `loc` before vanilla reads it, exactly as
    /// `Patch_GenSpawn_ABNoVoidSpawn` does, so nothing downstream ever observes the bad
    /// cell.
    ///
    /// ⚠ THE CATEGORY WHITELIST IS LOAD-BEARING, NOT TIDINESS. Several things legitimately
    /// exist over open air and must not be dragged down: skyfallers in flight (§ABSkyfaller
    /// relay), PawnFlyers mid-leap between bands (§ABBandLeap/§ABBandJump), projectiles
    /// crossing a level (§41 combat), motes, flecks and gas. All of those are either a
    /// distinct C# type or a non-ground ThingCategory, and both tests are applied.
    ///
    /// Off during generation, on purpose. Gensteps run before the map is banded, so the
    /// `Banded` test turns the guard off for them. The carve and the band dressing run with
    /// `Banded` already true, inside `ABBandedGeneration.CarveInProgress`, and the guard
    /// returns early for that flag: the carve decides where band content goes.
    /// </summary>
    public static class ABAirSpawnGuard
    {
        /// <summary>A guard clause that silently early-returns is indistinguishable from an
        /// unimplemented feature (§14). Counted, and printed by the subsystem report.</summary>
        public static int intercepted;

        public static int relocationFailures;

        public static string lastIntercept = "none yet";

        public static void ResetStats()
        {
            intercepted = 0;
            relocationFailures = 0;
            lastIntercept = "none yet";
        }

        /// <summary>Unused here. The add-on "AASB2: Underground Ore x3" patches this method by name
        /// and throws at startup when it is missing (#384).</summary>
        internal static bool IsLooseDecoration(Thing t)
        {
            return t != null && t.Faction == null && !IsDerivedLevelSpawn(t) && RestsOnGround(t);
        }

        /// <summary>
        /// Does this Thing rest on the ground?
        ///
        /// Two independent tests, deliberately. The TYPE test catches the things that are
        /// airborne by definition and whose defs do not agree on a category (Skyfaller and
        /// PawnFlyer are Ethereal in vanilla but modded subclasses have been seen declaring
        /// Building). The CATEGORY test is the positive list: only these four kinds of thing
        /// have any business needing a floor.
        /// </summary>
        internal static bool RestsOnGround(Thing t)
        {
            if (t == null || t.def == null)
            {
                return false;
            }
            if (t is Mote || t is Projectile || t is Skyfaller || t is PawnFlyer
                || t is Filth || t is Gas)
            {
                return false;
            }
            ThingCategory cat = t.def.category;
            return cat == ThingCategory.Building
                || cat == ThingCategory.Item
                || cat == ThingCategory.Pawn
                || cat == ThingCategory.Plant;
        }

        /// <summary>Whether vanilla's terrain check alone passes for this building, frame or reinstalled building
        /// at <paramref name="loc"/>. Other placement rules are not checked. In Space it passes for wall attachments,
        /// which need no terrain affordance. Terrain frames and all blueprints are Ethereal, so they never reach this.</summary>
        private static bool VanillaTerrainAllows(Map map, IntVec3 loc, Rot4 rot, Thing t)
        {
            return t.def.category == ThingCategory.Building
                && GenConstruct.BuiltDefOf(t.def) is ThingDef built
                && (built.blueprintDef != null || built.installBlueprintDef != null || built.building?.isAttachment == true)
                && GenConstruct.CanBuildOnTerrain(built, loc, map, rot, t, t.Stuff);
        }

        /// <summary>True when ANY cell of the footprint is open air. On floors above the ground that
        /// includes Space, except where vanilla allows the building.
        ///
        /// "Any" rather than "all" because a 2x4 wreck half on a rooftop and half over the
        /// void is exactly as wrong as one entirely over the void, and reads worse.</summary>
        internal static bool Floating(Map map, IntVec3 loc, Rot4 rot, Thing t)
        {
            ABBandMap bands = ABBands.CompOf(map);
            bool space = false;
            foreach (IntVec3 c in GenAdj.OccupiedRect(loc, rot, t.def.Size))
            {
                if (!c.InBounds(map))
                {
                    continue; // out of bounds is ABBandSafety's problem, not ours
                }
                TerrainDef terrain = map.terrainGrid.TerrainAt(c);
                if (terrain == ABDefOf.AB_OpenAir)
                {
                    return true;
                }
                space |= ABBands.OpenOnFloor(bands, bands.BandOf(c), terrain);
            }
            return space && !VanillaTerrainAllows(map, loc, rot, t);
        }

        /// <summary>Every cell of the footprint is standable and not open air.</summary>
        private static bool FootprintOk(Map map, IntVec3 at, Rot4 rot, Thing t, CellRect limit)
        {
            TerrainDef air = ABDefOf.AB_OpenAir;
            foreach (IntVec3 c in GenAdj.OccupiedRect(at, rot, t.def.Size))
            {
                if (!c.InBounds(map) || !limit.Contains(c))
                {
                    return false;
                }
                if (map.terrainGrid.TerrainAt(c) == air || !c.Standable(map))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Find real ground for a thing that was about to be placed on air.
        ///
        /// The search walks down the same column floor by floor, stopping at the ground
        /// floor, and takes the first floor that can hold the footprint. If none can, it
        /// searches the ground floor around the column. It never goes below the ground floor:
        /// a thing falling from above cannot pass through it into the basement.
        /// </summary>
        internal static bool TryFindFooting(Map map, ABBandMap bands, IntVec3 loc, Rot4 rot,
            Thing t, out IntVec3 result)
        {
            result = IntVec3.Invalid;
            int from = bands.BandOf(loc);
            for (int band = from - 1; band >= bands.surfaceBand; band--)
            {
                if (!bands.BandExists(band))
                {
                    continue;
                }
                IntVec3 candidate = bands.Translate(loc, band);
                if (FootprintOk(map, candidate, rot, t, bands.RectOfBand(band)))
                {
                    result = candidate;
                    return true;
                }
            }

            // No floor down to the ground floor holds it in this column: search the ground
            // floor around the column.
            CellRect surface = bands.RectOfBand(bands.surfaceBand);
            IntVec3 seed = bands.Translate(loc, bands.surfaceBand);
            Predicate<IntVec3> ok = c => FootprintOk(map, c, rot, t, surface);
            if (ok(seed))
            {
                result = seed;
                return true;
            }
            if (CellFinder.TryFindRandomCellNear(seed, map, 24, ok, out result)
                || CellFinder.TryFindRandomCellNear(seed, map, 64, ok, out result))
            {
                return true;
            }
            // Deterministic sweep so a crowded surface cannot silently fail the net.
            foreach (IntVec3 c in surface)
            {
                if (ok(c))
                {
                    result = c;
                    return true;
                }
            }
            return false;
        }
        internal static bool IsDerivedLevelSpawn(Thing t)
        {
            return t is Building_ABStairs2 || ABColumnNetworks.IsCarrier(t.def);
        }

    }

    /// <summary>
    /// The choke point. Every overload of GenSpawn.Spawn funnels into this one, so a single
    /// prefix covers map scatterers, quest spawns, dev-mode placement and any mod that
    /// spawns through the normal API.
    /// </summary>
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.Spawn), new Type[]
    {
        typeof(Thing), typeof(IntVec3), typeof(Map), typeof(Rot4), typeof(WipeMode),
        typeof(bool), typeof(bool)
    })]
    public static class Patch_GenSpawn_ABNoAirSpawn
    {
        private static bool Prefix(Thing newThing, ref IntVec3 loc, Map map, Rot4 rot, bool respawningAfterLoad)
        {
            try
            {
                if (respawningAfterLoad || map == null)
                {
                    return true;
                }

                if (ABBandScope.Active && !ABAirSpawnGuard.IsDerivedLevelSpawn(newThing)
                    && !ABBandScope.AllowsSpawn(map, loc, rot, newThing.def))
                {
                    return false;
                }

                if (ABBandedGeneration.CarveInProgress)
                {
                    return true;
                }

                if (VanillaGravshipCompat.IsLandingStructure(newThing))
                {
                    ABBandMap aBBandMap = ABBands.CompOf(map);
                    if (aBBandMap != null && aBBandMap.Banded)
                    {
                        VanillaGravshipCompat.TryRedirectLanding(newThing, ref loc, map, aBBandMap);
                    }

                    return true;
                }

                if (!ABAirSpawnGuard.RestsOnGround(newThing))
                {
                    return true;
                }

                if (ABAirSpawnGuard.IsDerivedLevelSpawn(newThing))
                {
                    return true;
                }

                ABBandMap aBBandMap2 = ABBands.CompOf(map);
                if (aBBandMap2 == null || !aBBandMap2.Banded)
                {
                    return true;
                }

                // Odyssey packs attachments with their supporting wall. Their own
                // cell can be outside the hull, and moving them breaks that link.
                if (GravshipPlacementUtility.placingGravship && newThing.def.building?.isAttachment == true
                    && Find.CurrentGravship?.ContainsThing(newThing) == true)
                {
                    return true;
                }

                if (!ABAirSpawnGuard.Floating(map, loc, rot, newThing))
                {
                    return true;
                }

                if (ABAirSpawnGuard.TryFindFooting(map, aBBandMap2, loc, rot, newThing, out var result2))
                {
                    ABAirSpawnGuard.intercepted++;
                    string[] array2 = new string[5]
                    {
                        newThing.def.defName,
                        " ",
                        null,
                        null,
                        null
                    };
                    IntVec3 intVec = loc;
                    array2[2] = intVec.ToString();
                    array2[3] = " -> ";
                    intVec = result2;
                    array2[4] = intVec.ToString();
                    ABAirSpawnGuard.lastIntercept = string.Concat(array2);
                    ABLog.Dev("Air spawn intercepted: " + ABAirSpawnGuard.lastIntercept + ".");
                    loc = result2;
                }
                else
                {
                    ABAirSpawnGuard.relocationFailures++;
                    string defName = newThing.def.defName;
                    IntVec3 intVec = loc;
                    ABAirSpawnGuard.lastIntercept = defName + " " + intVec.ToString() + " -> NO FOOTING FOUND";
                }
            }
            catch
            {
            }

            return true;
        }
    }
}
