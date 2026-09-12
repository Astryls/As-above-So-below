using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace AsAboveSoBelow
{
    /// <summary>
    /// A LORD'S DEFEND POINT IS ON THE LEVEL ITS PAWNS STAND ON.
    ///
    /// <c>LordJob_DefendBase</c> takes a base centre and builds both of its toils around
    /// it. Callers overwhelmingly pass <c>map.Center</c> - VGE's landed enemy ships do,
    /// and so does every "defend this structure" lord written for a single-level map. At
    /// runtime <c>Map.Center</c> is the centre of the STACK: on a symmetric plan that
    /// happens to be the surface band, on any other (an orbital colony has no basement,
    /// so its centre row is the first row of the sky level) it is a cell the defenders
    /// cannot reach. They then spend the raid pathing at a point one level up.
    ///
    /// The generation-time <c>Map.Center</c> redirect (ABStructureFit) cannot help: these
    /// lords are made in play. And the centre cannot be corrected at the constructor,
    /// which knows no map and no pawns. <c>LordMaker.MakeNewLord</c> knows both, and it
    /// runs BEFORE <c>Lord.SetJob</c> builds the toils from the field - so a prefix here
    /// moves the anchor once, into the band the starting pawns occupy, and every toil
    /// that follows is built on the corrected cell. Same (x, in-band z): the caller meant
    /// "the middle", and the middle of the pawns' own level is the closest honest reading.
    ///
    /// Only <c>LordJob_DefendBase</c>, only when the anchor and the pawns disagree, only
    /// on banded maps. A lord with no spawned pawns is left alone; there is nothing to
    /// agree with.
    /// </summary>
    [HarmonyPatch(typeof(LordMaker), nameof(LordMaker.MakeNewLord))]
    public static class Patch_LordMaker_ABDefendBaseAnchor
    {
        private static AccessTools.FieldRef<LordJob_DefendBase, IntVec3> baseCenter;

        private static bool baseCenterResolved;

        internal static int anchorsMoved;

        private static AccessTools.FieldRef<LordJob_DefendBase, IntVec3> BaseCenter
        {
            get
            {
                if (!baseCenterResolved)
                {
                    baseCenterResolved = true;
                    try
                    {
                        baseCenter = AccessTools.FieldRefAccess<LordJob_DefendBase, IntVec3>("baseCenter");
                    }
                    catch (Exception e)
                    {
                        Log.WarningOnce(ABLog.Tag + " V2: LordJob_DefendBase.baseCenter not found ("
                            + e.Message + "); defend-base anchors are not band-corrected.",
                            0x2B10B1);
                        baseCenter = null;
                    }
                }
                return baseCenter;
            }
        }

        private static void Prefix(Faction faction, LordJob lordJob, Map map,
            IEnumerable<Pawn> startingPawns)
        {
            try
            {
                if (!(lordJob is LordJob_DefendBase defend) || map == null || startingPawns == null)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                AccessTools.FieldRef<LordJob_DefendBase, IntVec3> field = BaseCenter;
                if (field == null)
                {
                    return;
                }
                int pawnBand = -1;
                foreach (Pawn p in startingPawns)
                {
                    if (p != null && p.Spawned && p.Map == map)
                    {
                        pawnBand = bands.BandOf(p.Position);
                        break;
                    }
                }
                if (pawnBand < 0 || !bands.BandExists(pawnBand))
                {
                    return;
                }
                IntVec3 centre = field(defend);
                if (!centre.IsValid || !centre.InBounds(map))
                {
                    return;
                }
                if (bands.BandOf(centre) == pawnBand && !bands.InGutter(centre))
                {
                    return; // already on the pawns' level
                }
                CellRect target = bands.RectOfBand(pawnBand);
                IntVec3 moved = bands.Translate(centre, pawnBand);
                moved.z = Math.Min(Math.Max(moved.z, target.minZ), target.maxZ);
                if (!moved.InBounds(map))
                {
                    return;
                }
                field(defend) = moved;
                anchorsMoved++;
                ABLog.Dev("V2: defend-base anchor moved " + centre + " -> " + moved
                    + " onto band " + pawnBand + " (lord of " + (faction?.Name ?? "no faction")
                    + ").");
            }
            catch (Exception e)
            {
                Log.ErrorOnce(ABLog.Tag + " V2: defend-base anchor prefix threw: " + e, 762195991);
            }
        }
    }
}
