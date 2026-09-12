using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Keep idle wandering inside the pawn's own band.
    ///
    /// This is the graph/geometry dividing line biting in an unusual direction. Cross-band
    /// CanReach is the feature that makes hauling, work scanning and storage free - but
    /// vanilla's wander-root picker treats "reachable" as "a sensible place to idle", and on
    /// a banded map that silently includes the whole column.
    ///
    /// WanderUtility.GetColonyWanderRoot chooses from three map-wide sources, every one of
    /// them gated on nothing but pawn.CanReach:
    ///   1. gatherSpotLister.activeSpots
    ///   2. listerBuildings.allBuildingsColonist  (the 35-cell LengthHorizontalSquared &lt;= 1225
    ///      check only guards the EARLY RETURN; the candidateCells fallback has no limit)
    ///   3. mapPawns.FreeColonistsSpawned positions
    ///
    /// So an idle colonist on the sky band can pick a root on the surface, path toward it,
    /// get segmented to the stairwell and transit - just to stand somewhere. Several idle
    /// pawns doing that at once is the reported "pawns bunch up at the stairs when
    /// wandering": they were not stuck, they were all commuting to idle.
    ///
    /// Falling back to pawn.Position is exactly what vanilla itself returns when it finds no
    /// candidate, so the result stays inside the method's own contract and the pawn simply
    /// wanders locally. Deliberately NOT done by re-picking a same-band candidate: that would
    /// duplicate vanilla's selection logic and drift from it on every update.
    ///
    /// Only the COLONY root is corrected. Other wander givers root at the pawn's own position
    /// or a duty location, both of which are already in-band.
    ///
    /// ⚠ EXCEPT A COLONY ANIMAL ON A LEVEL WITH NO COLONY ON IT. Tame animals idle through
    /// the same JobGiver_WanderColony, and vanilla's root is what brings a pet back toward
    /// the base after it followed its master somewhere. Clamping that to the pet's own
    /// position stranded it: a pet that went up with a drafted master stayed on the upper
    /// level for good once the master was undrafted (field report). So for a player-faction
    /// animal whose band holds no home-area colony building and no colonist, vanilla's
    /// cross-band root stands and the animal commutes home - once, because the home band
    /// has candidates and the clamp applies again there. Colonists keep the clamp: they
    /// were the "bunch up at the stairs to idle" report, and work brings them home anyway.
    /// </summary>
    [HarmonyPatch(typeof(WanderUtility), nameof(WanderUtility.GetColonyWanderRoot))]
    public static class Patch_WanderUtility_ABKeepRootInBand
    {
        private static void Postfix(Pawn pawn, ref IntVec3 __result)
        {
            try
            {
                if (pawn == null || !pawn.Spawned || !__result.IsValid)
                {
                    return;
                }
                Map map = pawn.Map;
                if (map == null || !ABBands.Banded(map))
                {
                    return;
                }
                // A COLONY ANIMAL ON A LEVEL WITH NO COLONIST FOLLOWS THE PEOPLE. This has
                // to be decided BEFORE the same-band test, and it has to pick the root
                // itself: vanilla's building loop returns early on the first home-area
                // building within 35 cells of the pawn, so a pet beside an upstairs bedroom
                // is handed a root next to that bed - same level, "nothing to fix" - and its
                // colonist fallback is never reached. Waiting for vanilla to volunteer a
                // cross-band root (the previous version) therefore never fired on any
                // level that had a room on it (field report, run #8: the dog stayed by an
                // empty bed while every colonist worked below).
                if (pawn.RaceProps != null && pawn.RaceProps.Animal
                    && pawn.Faction == Faction.OfPlayer
                    && !BandHasColonyPresence(map, pawn)
                    && TryColonistRoot(map, pawn, out IntVec3 home))
                {
                    __result = home; // cross-band: the wander dest will be segmented
                    return;
                }
                if (ABBands.SameBand(map, pawn.Position, __result))
                {
                    return;
                }
                __result = pawn.Position;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Movement, e, "V2 wander root band clamp");
            }
        }

        /// <summary>
        /// Is there a free colonist on the animal's own level? That - not "a colony
        /// building" - is what a player means by the pet being home. The first version
        /// counted home-area walls and chill buildings too, exactly as GetColonyWanderRoot
        /// does, and on the test map the upper level had a bedroom: by that test the dog
        /// was already "at the colony" and stayed up there beside an empty bed while every
        /// colonist worked below (field report, run #7). Vanilla's root prefers buildings
        /// only as a proxy for where colonists are; on a stacked colony the proxy fails, so
        /// the animal follows the people. A level with no colonist on it lets vanilla's
        /// cross-band root stand; once the animal is on a level with colonists the clamp
        /// applies again, and it idles there like any other tame animal.
        /// </summary>
        private static bool BandHasColonyPresence(Map map, Pawn pawn)
        {
            IntVec3 pos = pawn.Position;
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn c = colonists[i];
                if (c != null && c != pawn && c.Spawned && !c.Downed
                    && ABBands.SameBand(map, c.Position, pos))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The root vanilla's own colonist fallback would have produced: a free colonist's
        /// position the animal can reach (the same test GetColonyWanderRoot applies at its
        /// last step - not forbidden, reachable at Danger.None). Prefers the master, if the
        /// animal has one, so a pet goes back to its person rather than to whoever is
        /// nearest by list order; otherwise a random reachable colonist, as vanilla does.
        /// </summary>
        private static bool TryColonistRoot(Map map, Pawn pawn, out IntVec3 root)
        {
            root = IntVec3.Invalid;
            Pawn master = pawn.playerSettings?.Master;
            if (master != null && master.Spawned && master.Map == map && !master.Downed
                && !master.Position.IsForbidden(pawn)
                && pawn.CanReach(master.Position, PathEndMode.Touch, Danger.None))
            {
                root = master.Position;
                return true;
            }
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
            int seen = 0;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn c = colonists[i];
                if (c == null || c == pawn || !c.Spawned || c.Downed
                    || c.Position.IsForbidden(pawn)
                    || !pawn.CanReach(c.Position, PathEndMode.Touch, Danger.None))
                {
                    continue;
                }
                // Reservoir pick of one: vanilla's TryRandomElement, without the LINQ.
                seen++;
                if (Rand.Range(0, seen) == 0)
                {
                    root = c.Position;
                }
            }
            return root.IsValid;
        }
    }
}
