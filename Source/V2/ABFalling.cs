using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// What happens to pawns when the cell under them stops being ground. Over open air or Space they
    /// fall to the first solid floor below and are hurt. On a bare wall top they are moved to the
    /// nearest walkable cell of the same floor, as vanilla does when a pawn is on an unwalkable cell.
    /// </summary>
    internal static class ABFalling
    {
        /// <summary>Damage per floor fallen: what vanilla's thin roof does to a pawn it lands on.</summary>
        private static readonly IntRange DamagePerFloor = new IntRange(15, 30);

        /// <summary>True while a floor or foundation is taken up by hand, which never drops anyone
        /// who can step aside.</summary>
        internal static bool Deconstructing;

        /// <summary>Anything larger than one cell is a vehicle from a mod, which only that mod can move.</summary>
        internal static bool Movable(Pawn pawn) => pawn.def.size == IntVec2.One;

        /// <summary>The first cell below that is not open.</summary>
        internal static bool TryLanding(Map map, ABBandMap bands, IntVec3 from, out IntVec3 landing, out int floors)
        {
            int start = bands.BandOf(from);
            for (int band = start - 1; bands.BandExists(band); band--)
            {
                landing = bands.Translate(from, band);
                if (!ABBands.PassesThrough(map.terrainGrid.TerrainAt(landing)))
                {
                    floors = start - band;
                    return true;
                }
            }
            landing = IntVec3.Invalid;
            floors = 0;
            return false;
        }

        /// <summary>Whether every pawn on the cell has somewhere to go if it opens, or becomes a wall top.</summary>
        internal static bool CanClear(Map map, IntVec3 cell, bool opens)
        {
            List<Thing> things = map.thingGrid.ThingsListAtFast(cell);
            for (int i = 0; i < things.Count; i++)
            {
                if (!(things[i] is Pawn pawn) || pawn.Flying)
                {
                    continue;
                }
                // Nobody falls while a map loads: the cell waits for the first ticks.
                if (Current.ProgramState != ProgramState.Playing || !Movable(pawn)
                    || !(opens ? TryLanding(map, ABBands.CompOf(map), cell, out _, out _) || TryNearest(pawn, cell, out _)
                        : TryNeighbour(pawn, out _)))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Vanilla's test for a cell a pawn can be put on (Pawn_PathFollower.PawnCanOccupy).</summary>
        private static bool CanOccupy(Pawn pawn, IntVec3 c)
        {
            return c.WalkableBy(pawn.Map, pawn)
                && (!(c.GetDoor(pawn.Map) is Building_Door door) || door.PawnCanOpen(pawn) || door.Open);
        }

        /// <summary>The nearest cell to <paramref name="from"/> on its floor other than the pawn's own, searched
        /// as vanilla does for a pawn on an unwalkable cell.</summary>
        private static bool TryNearest(Pawn pawn, IntVec3 from, out IntVec3 cell)
        {
            ABBandMap bands = ABBands.CompOf(pawn.Map);
            CellRect floor = bands.RectOfBand(bands.BandOf(from));
            for (int i = 0; i < GenRadial.RadialPattern.Length; i++)
            {
                cell = from + GenRadial.RadialPattern[i];
                if (cell != pawn.Position && floor.Contains(cell) && CanOccupy(pawn, cell))
                {
                    return true;
                }
            }
            cell = IntVec3.Invalid;
            return false;
        }

        /// <summary>A neighbour the pawn can step to, whoever else stands on it.</summary>
        private static bool TryNeighbour(Pawn pawn, out IntVec3 cell)
        {
            for (int i = 0; i < 4; i++)
            {
                cell = pawn.Position + GenAdj.CardinalDirections[i];
                if (cell.InBounds(pawn.Map) && CanOccupy(pawn, cell))
                {
                    return true;
                }
            }
            cell = IntVec3.Invalid;
            return false;
        }

        /// <summary>Move everyone off a cell that has just opened or become a wall top.</summary>
        internal static void Settle(Map map, IntVec3 cell)
        {
            if (Current.ProgramState != ProgramState.Playing)
            {
                return;
            }
            TerrainDef terrain = map.terrainGrid.TerrainAt(cell);
            bool open = ABBands.PassesThrough(terrain);
            ABBandMap bands = ABBands.CompOf(map);
            if ((!open && terrain != ABDefOf.AB_WallTop) || bands == null || !bands.Banded)
            {
                return;
            }
            // Vanilla's own Space, with nothing under it: vanilla moves the pawn when it next walks.
            if (open && bands.BandOf(cell) <= bands.surfaceBand && !TryLanding(map, bands, cell, out _, out _))
            {
                return;
            }
            // Collected first: moving a pawn edits the cell's list.
            List<Pawn> pawns = null;
            List<Thing> things = map.thingGrid.ThingsListAtFast(cell);
            for (int i = 0; i < things.Count; i++)
            {
                if (things[i] is Pawn pawn && !pawn.Flying && Movable(pawn))
                {
                    (pawns ?? (pawns = new List<Pawn>())).Add(pawn);
                }
            }
            if (pawns == null)
            {
                return;
            }
            foreach (Pawn pawn in pawns)
            {
                if (!pawn.Spawned || pawn.Position != cell)
                {
                    continue;
                }
                // Another mod's damage or death code can throw here; that must not stop roof sync.
                try
                {
                    if (open && !Deconstructing && TryFall(pawn))
                    {
                        continue;
                    }
                    if (!StepAside(pawn, anywhere: open) && open)
                    {
                        TryFall(pawn);
                    }
                }
                catch (Exception e)
                {
                    Log.Error(ABLog.Tag + " V2: moving " + pawn.LabelShort + " off a lost floor threw: " + e);
                }
            }
        }

        /// <summary>Drop a pawn to the first solid floor below, or the next one down if that floor has
        /// nowhere to stand. False if there is none.</summary>
        internal static bool TryFall(Pawn pawn)
        {
            Map map = pawn.Map;
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !TryLanding(map, bands, pawn.Position, out IntVec3 landing, out int floors))
            {
                return false;
            }
            IntVec3 cell;
            while (!TryNearest(pawn, landing, out cell))
            {
                if (!TryLanding(map, bands, landing, out landing, out int more))
                {
                    return false;
                }
                floors += more;
            }
            bool reveal = pawn.Faction == Faction.OfPlayer && map.fogGrid.IsFogged(landing);
            bool ownWork = WorksUnderfoot(pawn);
            pawn.Position = cell;
            pawn.Notify_Teleported(endCurrentJob: !ownWork);
            if (reveal)
            {
                map.fogGrid.Unfog(landing);
                ABFogReveal.RevealBreach(map, bands, bands.BandOf(landing), CellRect.SingleCell(landing));
            }
            for (int i = 0; i < floors && !pawn.Dead && !pawn.Destroyed; i++)
            {
                DamageInfo hit = new DamageInfo(DamageDefOf.Crush, DamagePerFloor.RandomInRange, 0f, -1f, null, null, null,
                    DamageInfo.SourceCategory.Collapse);
                hit.SetBodyRegion(BodyPartHeight.Bottom, BodyPartDepth.Outside);
                pawn.TakeDamage(hit);
            }
            return true;
        }

        /// <summary>Move a pawn to the nearest free cell it can walk to, or with <paramref name="anywhere"/>
        /// to any cell of its floor if there is none.</summary>
        private static bool StepAside(Pawn pawn, bool anywhere)
        {
            // Vanilla's search passes over cells other pawns are in the way on, and may find none.
            if ((!CellFinder.TryFindBestPawnStandCell(pawn, out IntVec3 cell) || cell == pawn.Position)
                && !TryNeighbour(pawn, out cell) && !(anywhere && TryNearest(pawn, pawn.Position, out cell)))
            {
                return false;
            }
            bool ownWork = WorksUnderfoot(pawn);
            pawn.Position = cell;
            pawn.Notify_Teleported(endCurrentJob: !ownWork, resetTweenedPos: false);
            return true;
        }

        /// <summary>Vanilla's floor jobs still read their job after taking up the floor, so it can't be ended.</summary>
        private static bool WorksUnderfoot(Pawn pawn)
        {
            return pawn.jobs?.curDriver is JobDriver_AffectFloor && pawn.CurJob.targetA.Cell == pawn.Position;
        }
    }

    /// <summary>A foundation that goes takes the ground from under the pawns on it.</summary>
    [HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.RemoveFoundation))]
    internal static class Patch_TerrainGrid_ABFoundationFall
    {
        private static void Prefix(bool doLeavings, out bool __state)
        {
            __state = ABFalling.Deconstructing;
            ABFalling.Deconstructing = doLeavings;
        }

        private static void Postfix(Map ___map, IntVec3 c)
        {
            if (!ABGuard.On(ABGuard.RoofSync))
            {
                return;
            }
            try
            {
                ABFalling.Settle(___map, c);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "fall from a removed foundation");
            }
        }

        private static void Finalizer(bool __state)
        {
            ABFalling.Deconstructing = __state;
        }
    }

    /// <summary>Vanilla moves a pawn off an unwalkable cell when it next walks. One over an opening
    /// falls instead, however it got there.</summary>
    [HarmonyPatch(typeof(Pawn_PathFollower), nameof(Pawn_PathFollower.TryRecoverFromUnwalkablePosition))]
    internal static class Patch_PawnPathFollower_ABFall
    {
        private static bool Prefix(Pawn ___pawn, ref bool __result)
        {
            if (!ABGuard.On(ABGuard.RoofSync) || ___pawn.Flying || !ABFalling.Movable(___pawn)
                || !ABBands.PassesThrough(___pawn.Map.terrainGrid.TerrainAt(___pawn.Position))
                || ___pawn.Position.WalkableBy(___pawn.Map, ___pawn))
            {
                return true;
            }
            try
            {
                if (!ABFalling.TryFall(___pawn))
                {
                    return true;
                }
                // The path being started belonged to the job the fall ended.
                __result = false;
                return false;
            }
            catch (Exception e)
            {
                Log.Error(ABLog.Tag + " V2: a fall from an open cell threw: " + e);
                __result = false;
                return false;
            }
        }
    }
}
