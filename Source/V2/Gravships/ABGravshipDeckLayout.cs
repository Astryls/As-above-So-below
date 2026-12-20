using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace AsAboveSoBelow;

internal sealed class ABGravshipDeckLayout
{
    internal Map Map { get; }
    internal IntVec3 Origin { get; }
    internal HashSet<IntVec3> Surface { get; }
    internal Dictionary<int, HashSet<IntVec3>> Decks { get; } = new();
    internal List<ABGravshipStairPair> Links { get; } = new();

    private ABGravshipDeckLayout(Building_GravEngine engine)
    {
        Map = engine.Map;
        Origin = engine.Position;
        Surface = new HashSet<IntVec3>(engine.ValidSubstructure);
    }

    internal static string Inspect(Building_GravEngine engine, out ABGravshipDeckLayout layout)
    {
        layout = null;
        Map map = engine.Map;
        if (!ABV2.Enabled || ABBands.CompOf(map) is not { Banded: true } bands)
            return null;

        var surface = engine.ValidSubstructure;
        var ends = surface.SelectMany(cell => cell.GetThingList(map)).OfType<Building_ABStairs2>().Distinct().ToList();
        if (ends.Count == 0)
            return null;
        if (ABMod.Settings?.experimentalGravshipDecks != true)
            return "AB_GravshipDecksDisabled".Translate();
        if (!map.Tile.Layer.IsRootSurface || bands.LevelOf(engine.Position) != 0 || !bands.BandExists(bands.surfaceBand + 1))
            return "AB_GravshipDecksGroundOnly".Translate();

        var candidate = new ABGravshipDeckLayout(engine);
        var surfaceRect = bands.RectOfBand(bands.surfaceBand);
        if (!surface.All(surfaceRect.Contains))
            return "AB_GravshipDecksBoundary".Translate();

        int upperBand = bands.surfaceBand + 1;
        var projected = surface.Select(cell => bands.Translate(cell, upperBand)).ToHashSet();
        var upper = new HashSet<IntVec3>();
        var pending = new Queue<IntVec3>();
        foreach (var end in ends)
        {
            if (end.Faction != Faction.OfPlayer || end.LinksAllLevels || end.LevelDelta != 1
                || end.Counterparts.Count != 1 || !end.OccupiedRect().Cells.All(surface.Contains))
                return "AB_GravshipDecksExternalLink".Translate(end.LabelCap);
            var far = end.Counterparts[0];
            if (far == null || !far.Spawned || far.Map != map || far.Faction != Faction.OfPlayer
                || far.LevelDelta != -1 || far.Counterparts.Count != 1 || far.Counterparts[0] != end
                || far.Position != bands.Translate(end.Position, upperBand)
                || !far.OccupiedRect().Cells.All(projected.Contains))
                return "AB_GravshipDecksExternalLink".Translate(end.LabelCap);

            candidate.Links.Add(new ABGravshipStairPair { Lower = end, Upper = far });
            foreach (var cell in far.OccupiedRect())
                pending.Enqueue(cell);
        }

        // The carried deck is the part of the supported roof reachable from a ship link.
        // A solid edge into a neighboring platform makes the ownership ambiguous.
        var grid = map.terrainGrid;
        while (pending.TryDequeue(out IntVec3 cell))
        {
            var below = bands.Translate(cell, bands.surfaceBand);
            var derived = grid.BaseTerrainAt(cell);
            bool builtRoof = map.roofGrid.RoofAt(below) == RoofDefOf.RoofConstructed;
            bool builtWall = ABSkySync.UnroofedTerrain(map, below) == ABDefOf.AB_WallTop;
            if (!projected.Contains(cell) || grid.TempTerrainAt(cell) != null || (derived != ABDefOf.AB_RoofSurface || !builtRoof)
                && (derived != ABDefOf.AB_WallTop || !builtWall))
                return "AB_GravshipDecksAmbiguous".Translate();

            if (!upper.Add(cell))
                continue;
            foreach (IntVec3 delta in GenAdj.CardinalDirections)
            {
                var neighbor = cell + delta;
                if (neighbor.InBounds(map) && bands.BandOf(neighbor) == upperBand && !bands.InGutter(neighbor)
                    && grid.TerrainAt(neighbor) != ABDefOf.AB_OpenAir && !upper.Contains(neighbor))
                    pending.Enqueue(neighbor);
            }
        }

        var upperThings = upper.SelectMany(cell => cell.GetThingList(map)).Distinct();
        var farEnds = candidate.Links.Select(link => link.Upper).ToHashSet();
        foreach (var thing in upperThings)
        {
            if (Transient(thing))
                continue;
            if (thing is Building_ABStairs2 up && !farEnds.Contains(up))
                return "AB_GravshipDecksExternalLink".Translate(thing.LabelCap);
            if (!thing.def.bringAlongOnGravship || thing is Plant || thing.def.category == ThingCategory.Filth
                || thing is Building_GravEngine || thing.TryGetComp<CompGravshipFacility>() != null
                || thing.def.building?.isAttachment == true)
                return "AB_GravshipDecksUnsupportedThing".Translate(thing.LabelCap);
            if (!thing.OccupiedRect().Cells.All(upper.Contains))
                return "AB_GravshipDecksPartialThing".Translate(thing.LabelCap);
        }
        if (projected.Except(upper).Any(cell =>
            (map.roofGrid.RoofAt(bands.Translate(cell, bands.surfaceBand)) == RoofDefOf.RoofConstructed
                || ABSkySync.UnroofedTerrain(map, bands.Translate(cell, bands.surfaceBand)) == ABDefOf.AB_WallTop)
            && cell.GetThingList(map).Any(OccupiesDeck)))
            return "AB_GravshipDecksAmbiguous".Translate();

        if (bands.BandExists(upperBand + 1) && upper.Any(cell =>
        {
            IntVec3 higher = bands.Translate(cell, upperBand + 1);
            return higher.GetThingList(map).Any(OccupiesDeck) || higher.Roofed(map)
                || grid.FoundationAt(higher) != null || grid.UnderTerrainAt(higher) != null;
        }))
            return "AB_GravshipDecksHeight".Translate();

        foreach (var zone in upper.Select(cell => map.zoneManager.ZoneAt(cell)).OfType<Zone>().Distinct())
            if (zone is not Zone_Stockpile && zone is not Zone_Growing || !zone.Cells.All(upper.Contains))
                return "AB_GravshipDecksZone".Translate(zone.label);

        if (!RoofsTravelWithSupports(map, surface) || !RoofsTravelWithSupports(map, upper))
            return "AB_GravshipDecksRoof".Translate();

        candidate.Decks.Add(1, upper);
        layout = candidate;
        return null;
    }

    internal static bool Transient(Thing thing) => thing is Mote or Skyfaller
        || thing.def.category == ThingCategory.Ethereal && thing is not Blueprint && thing is not Frame;

    private static bool OccupiesDeck(Thing thing) => thing is Pawn or Building or Blueprint or Frame
        || thing.def.category == ThingCategory.Item;

    private static bool RoofsTravelWithSupports(Map map, HashSet<IntVec3> cells)
    {
        var visited = new HashSet<IntVec3>();
        var frontier = new Queue<IntVec3>();
        foreach (var cell in cells)
        {
            if (!cell.Roofed(map))
                continue;
            if (cell.GetRoof(map) != RoofDefOf.RoofConstructed || map.roofCollapseBuffer.IsMarkedToCollapse(cell)
                || GenAdj.CardinalDirections.Any(delta => (cell + delta).InBounds(map)
                    && (cell + delta).Roofed(map) && !cells.Contains(cell + delta)))
                return false;

            visited.Clear();
            frontier.Clear();
            frontier.Enqueue(cell);
            bool supported = false;
            // Use vanilla's roof-support radius, limiting its roof walk and holders to this deck.
            while (!supported && frontier.TryDequeue(out IntVec3 roof))
            {
                foreach (var delta in GenAdj.CardinalDirectionsAndInside)
                {
                    var near = roof + delta;
                    if (!cells.Contains(near) || !near.InHorDistOf(cell, 6.9f) || !visited.Add(near))
                        continue;
                    if (near.GetEdifice(map) is { } holder && holder.def.holdsRoof
                        && holder.def.bringAlongOnGravship && holder.OccupiedRect().Cells.All(cells.Contains))
                    {
                        supported = true;
                        break;
                    }
                    if (near.Roofed(map))
                        frontier.Enqueue(near);
                }
            }
            if (!supported)
                return false;
        }
        return true;
    }
}
