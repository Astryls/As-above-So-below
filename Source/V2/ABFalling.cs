using System.Collections.Generic;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Pawns on a rooftop that becomes a bare wall top are moved to the nearest walkable cell of the
    /// same floor, as vanilla does when a pawn is on an unwalkable cell.
    /// </summary>
    internal static class ABFalling
    {
        /// <summary>Anything larger than one cell is a vehicle from a mod, which only that mod can move.</summary>
        private static bool Movable(Pawn pawn) => pawn.def.size == IntVec2.One;

        /// <summary>Whether every pawn on the cell has somewhere to go if it becomes a wall top.
        /// A cell that opens waits for them.</summary>
        internal static bool CanClear(Map map, IntVec3 cell, bool opens)
        {
            List<Thing> things = map.thingGrid.ThingsListAtFast(cell);
            for (int i = 0; i < things.Count; i++)
            {
                if (!(things[i] is Pawn pawn) || pawn.Flying)
                {
                    continue;
                }
                if (Current.ProgramState != ProgramState.Playing || !Movable(pawn)
                    || opens || !CanStepAside(pawn))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Whether <see cref="CellFinder.TryFindBestPawnStandCell"/> can leave this cell: its
        /// search only spreads through walkable neighbours.</summary>
        private static bool CanStepAside(Pawn pawn)
        {
            for (int i = 0; i < 4; i++)
            {
                IntVec3 c = pawn.Position + GenAdj.CardinalDirections[i];
                if (c.InBounds(pawn.Map) && c.WalkableBy(pawn.Map, pawn)
                    && (!(c.GetEdifice(pawn.Map) is Building_Door door) || door.CanPhysicallyPass(pawn)))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Move everyone off a cell that has just become a wall top.</summary>
        internal static void Settle(Map map, IntVec3 cell)
        {
            if (Current.ProgramState != ProgramState.Playing)
            {
                return;
            }
            if (map.terrainGrid.TerrainAt(cell) != ABDefOf.AB_WallTop)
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
                StepAside(pawn);
            }
        }

        private static bool StepAside(Pawn pawn)
        {
            if (!CellFinder.TryFindBestPawnStandCell(pawn, out IntVec3 cell) || cell == pawn.Position)
            {
                return false;
            }
            pawn.Position = cell;
            pawn.Notify_Teleported(endCurrentJob: true, resetTweenedPos: false);
            return true;
        }
    }
}
