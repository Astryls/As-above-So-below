using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AsAboveSoBelow;

internal static class ABGravshipDeckTransfer
{
    private static readonly ConditionalWeakTable<Gravship, ABGravshipDecks> Payloads = new();

    [ThreadStatic] internal static ABGravshipDeckLayout Departing;
    [ThreadStatic] internal static ABGravshipDecks Arriving;
    [ThreadStatic] private static (Thing thing, Map map, IntVec3 cell) restoring;

    internal static ABGravshipDecks Payload(Gravship ship) => Payloads.TryGetValue(ship, out var payload) ? payload : null;

    internal static void Attach(Gravship ship, ABGravshipDecks payload)
    {
        Payloads.Remove(ship);
        if (payload != null)
            Payloads.Add(ship, payload);
    }

    internal static bool RestoresAt(Thing thing, Map map, IntVec3 cell) =>
        restoring.thing == thing && restoring.map == map && restoring.cell == cell;

    internal static bool DepartingEnd(Building_ABStairs2 end) =>
        Departing?.Links.Any(link => link.Lower == end || link.Upper == end) == true;

    internal static bool ArrivingEnd(Building_ABStairs2 end) =>
        Arriving?.Links.Any(link => link.Lower == end || link.Upper == end) == true;

    internal static ABGravshipDecks Capture(ABGravshipDeckLayout layout)
    {
        var payload = new ABGravshipDecks { Links = layout.Links };
        Map map = layout.Map;
        var bands = ABBands.CompOf(map);
        foreach (var (offset, cells) in layout.Decks)
        {
            var deck = new ABGravshipDeck { Offset = offset };
            var origin = bands.Translate(layout.Origin, bands.BandForLevel(offset));
            foreach (var cell in cells)
            {
                var room = cell.GetRoom(map);
                var designation = map.designationManager.AllDesignationsAt(cell).FirstOrDefault(d =>
                    !d.target.HasThing && (d.def == DesignationDefOf.RemoveFloor
                        || d.def == DesignationDefOf.PaintFloor || d.def == DesignationDefOf.RemovePaintFloor));
                deck.Cells.Add(new ABGravshipDeckCell
                {
                    Local = cell - origin,
                    Terrain = map.terrainGrid.TopTerrainAt(cell),
                    Under = map.terrainGrid.UnderTerrainAt(cell),
                    Foundation = map.terrainGrid.FoundationAt(cell),
                    Roof = map.roofGrid.RoofAt(cell),
                    Color = map.terrainGrid.ColorAt(cell),
                    Gas = map.gasGrid.GetDirect(cell),
                    Indoor = room != null && !room.UsesOutdoorTemperature,
                    Temperature = room?.Temperature ?? 0f,
                    Vacuum = room?.Vacuum ?? 0f,
                    Home = map.areaManager.Home[cell],
                    BuildRoof = map.areaManager.BuildRoof[cell],
                    NoRoof = map.areaManager.NoRoof[cell],
                    Designation = designation?.def,
                    DesignationColor = designation?.colorDef
                });
            }

            var things = cells.SelectMany(cell => cell.GetThingList(map)).Distinct()
                .Where(thing => !ABGravshipDeckLayout.Transient(thing)).ToList();
            foreach (var thing in things)
                deck.Objects.Add(new ABGravshipDeckObject
                {
                    Thing = thing,
                    Position = new PositionData(thing.Position - origin, thing.Rotation, thing is Pawn { Drafted: true }),
                    PowerOn = thing.TryGetComp<CompPowerTrader>()?.PowerOn == true
                });

            foreach (var area in map.areaManager.AllAreas.OfType<Area_Allowed>())
            {
                var owned = cells.Where(cell => area[cell]).Select(cell => cell - origin).ToList();
                if (owned.Count > 0)
                    deck.Areas.Add(new ABGravshipDeckArea
                    {
                        Label = area.Label,
                        RenamableLabel = area.RenamableLabel,
                        Color = area.Color,
                        Cells = owned,
                        Assigned = things.OfType<Pawn>()
                            .Where(pawn => pawn.playerSettings?.AreaRestrictionInPawnCurrentMap == area).ToList()
                    });
            }

            foreach (var zone in cells.Select(cell => map.zoneManager.ZoneAt(cell)).OfType<Zone>().Distinct())
            {
                var saved = new ABGravshipDeckZone
                {
                    Label = zone.label, Hidden = zone.Hidden, Cells = zone.Cells.Select(cell => cell - origin).ToList()
                };
                if (zone is Zone_Stockpile stock)
                {
                    saved.Settings = new StorageSettings();
                    saved.Settings.CopyFrom(stock.settings);
                }
                else if (zone is Zone_Growing grow)
                {
                    saved.Growing = true;
                    saved.Plant = grow.PlantDefToGrow;
                    saved.AllowSow = grow.allowSow;
                    saved.AllowCut = grow.allowCut;
                }
                deck.Zones.Add(saved);
            }

            payload.Decks.Add(deck);
        }
        return payload;
    }

    internal static void RemoveCapturedRoofs(ABGravshipDeckLayout layout)
    {
        // Odyssey has recorded the surface roofs. Remove both decks' roofs before either
        // deck loses its holders, so the collapse resolver sees no unsupported ship roofs.
        foreach (var cell in layout.Decks.Values.SelectMany(cells => cells).Concat(layout.Surface))
            if (cell.Roofed(layout.Map))
                layout.Map.roofGrid.SetRoof(cell, null);
    }

    internal static void ClearSource(ABGravshipDeckLayout layout)
    {
        var map = layout.Map;
        foreach (var cells in layout.Decks.Values)
        {
            foreach (var zone in cells.Select(cell => map.zoneManager.ZoneAt(cell)).OfType<Zone>().Distinct().ToList())
                zone.Delete();
            foreach (var cell in cells)
            {
                map.terrainGrid.RemoveGravshipTerrainUnsafe(cell, map.cellIndices.CellToIndex(cell));
                map.terrainGrid.SetTerrain(cell, ABDefOf.AB_OpenAir);
                map.gasGrid.ClearCellUnsafe(cell);
                foreach (var designation in map.designationManager.AllDesignationsAt(cell).ToList())
                    map.designationManager.RemoveDesignation(designation);
                map.areaManager.Home[cell] = false;
                map.areaManager.BuildRoof[cell] = false;
                map.areaManager.NoRoof[cell] = false;
                foreach (var area in map.areaManager.AllAreas.OfType<Area_Allowed>())
                    area[cell] = false;
            }
        }
    }

    internal static void RefreshSource(ABGravshipDeckLayout layout)
    {
        foreach (var cell in layout.Surface.Concat(layout.Decks.Values.SelectMany(deck => deck)))
            ABSkySync.SyncAbove(layout.Map, cell);
        layout.Map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
    }

    internal static string CheckCapacity(int above, int below, Map map)
    {
        var bands = ABBands.CompOf(map);
        int availableBelow = bands is { Banded: true } ? bands.surfaceBand : 0;
        int availableAbove = bands is { Banded: true } ? bands.bandCount - bands.surfaceBand - 1 : 0;
        return above <= availableAbove && below <= availableBelow
            ? null
            : "AB_GravshipDecksCapacity".Translate(above, below, availableAbove, availableBelow);
    }

    internal static string LandingProblem(Gravship ship, Map map, IntVec3 root, Rot4 rotation)
    {
        if (Payload(ship) is not { } payload)
            return null;
        if (!map.Tile.Layer.IsRootSurface)
            return "AB_GravshipDecksGroundOnly".Translate();
        if (CheckCapacity(payload.Above, payload.Below, map) is { } shortage)
            return shortage;

        var bands = ABBands.CompOf(map);
        var surface = bands.RectOfBand(bands.surfaceBand);
        if (!surface.Contains(root) || ship.Foundations.Keys.Any(local => !surface.Contains(root + local)))
            return "AB_GravshipDecksBoundary".Translate();

        foreach (var deck in payload.Decks)
        {
            int band = bands.BandForLevel(deck.Offset);
            var origin = bands.Translate(root, band);
            var rect = bands.RectOfBand(band).ContractedBy(1);
            var cells = deck.Cells.Select(saved => At(origin, saved.Local, rotation)).ToHashSet();
            if (cells.Any(cell => !rect.Contains(cell)))
                return "AB_GravshipDecksBoundary".Translate();
            if (cells.Any(cell => !EmptyLandingCell(map, cell)))
                return "AB_GravshipDecksLandingBlocked".Translate(deck.Offset);

            var needsClearAbove = deck.Cells.Where(saved => saved.Roof != null)
                .Select(saved => At(origin, saved.Local, rotation)).ToHashSet();
            foreach (var item in deck.Objects)
            {
                var position = item.Placement(rotation);
                var footprint = GenAdj.OccupiedRect(origin + position.local, position.rotation, item.Thing.def.Size);
                if (!footprint.Cells.All(cells.Contains))
                    return "AB_GravshipDecksBoundary".Translate();
                if (item.Thing.def.holdsRoof)
                    needsClearAbove.UnionWith(footprint);
            }
            if (bands.BandExists(band + 1)
                && needsClearAbove.Any(cell => !EmptyLandingCell(map, bands.Translate(cell, band + 1))))
                return "AB_GravshipDecksLandingBlocked".Translate(deck.Offset + 1);
        }
        return null;
    }

    private static bool EmptyLandingCell(Map map, IntVec3 cell) =>
        map.terrainGrid.TopTerrainAt(cell) == ABDefOf.AB_OpenAir && map.terrainGrid.UnderTerrainAt(cell) == null
        && map.terrainGrid.FoundationAt(cell) == null && map.terrainGrid.TempTerrainAt(cell) == null && !cell.Roofed(map)
        && map.zoneManager.ZoneAt(cell) == null && cell.GetThingList(map).All(ABGravshipDeckLayout.Transient);

    private static IntVec3 At(IntVec3 origin, IntVec3 local, Rot4 rotation) =>
        origin + PrefabUtility.GetAdjustedLocalPosition(local, rotation);

    internal static void Restore(Gravship ship, Map map, IntVec3 root, List<Thing> spawned)
    {
        var payload = Payload(ship);
        var bands = ABBands.CompOf(map);
        var rotation = ship.Rotation;
        foreach (var deck in payload.Decks)
        {
            int band = bands.BandForLevel(deck.Offset);
            var origin = bands.Translate(root, band);
            foreach (var saved in deck.Cells)
            {
                var cell = At(origin, saved.Local, rotation);
                if (saved.Foundation != null)
                    map.terrainGrid.SetFoundation(cell, saved.Foundation);
                map.terrainGrid.SetTerrain(cell, saved.Terrain);
                if (saved.Under != null)
                    map.terrainGrid.SetUnderTerrain(cell, saved.Under);
                if (saved.Color != null)
                    map.terrainGrid.SetTerrainColor(cell, saved.Color);
            }

            foreach (var item in deck.Objects.OrderBy(item => item.Thing is Pawn ? int.MaxValue : GravshipUtility.ThingSpawnPriority(item.Thing)))
            {
                var thing = item.Thing;
                if (thing.Destroyed || thing is Pawn { Discarded: true })
                    continue;
                var position = item.Placement(rotation);
                var cell = origin + position.local;
                var prior = restoring;
                restoring = (thing, map, cell);
                try
                {
                    GenSpawn.Spawn(thing, cell, map, position.rotation);
                }
                finally
                {
                    restoring = prior;
                }
                if (thing is Pawn pawn)
                {
                    if (pawn.drafter != null)
                        pawn.drafter.Drafted = position.drafted;
                    if ((pawn.Downed || pawn.Deathresting) && map.thingGrid.ThingAt<Building_Bed>(cell) is { } bed)
                        RestUtility.TuckIntoBed(bed, pawn, pawn, rescued: false);
                }
                else
                    spawned.Add(thing);
                if (thing.TryGetComp<CompPowerTrader>() is { } power)
                    power.PowerOn = item.PowerOn;
            }

            foreach (var saved in deck.Cells)
            {
                var cell = At(origin, saved.Local, rotation);
                if (saved.Roof != null)
                    map.roofGrid.SetRoof(cell, saved.Roof);
                map.gasGrid.SetDirect(cell, saved.Gas);
                map.areaManager.Home[cell] = saved.Home;
                map.areaManager.BuildRoof[cell] = saved.BuildRoof;
                map.areaManager.NoRoof[cell] = saved.NoRoof;
                map.fogGrid.Unfog(cell);
                if (saved.Designation != null)
                    map.designationManager.AddDesignation(new Designation(cell, saved.Designation, saved.DesignationColor));
            }
            foreach (var zone in deck.Zones)
                zone.Restore(map, origin, rotation);
            foreach (var area in deck.Areas)
                area.Restore(map, origin, rotation);
            bands.Open(band);
        }

        foreach (var link in payload.Links)
        {
            link.Lower.AddCounterpart(link.Upper);
            link.Upper.AddCounterpart(link.Lower);
            ABWormhole.Link(link.Lower, link.Upper);
        }
    }

    internal static void FinishRestore(Gravship ship, Map map, IntVec3 root)
    {
        var payload = Payload(ship);
        var bands = ABBands.CompOf(map);
        foreach (IntVec3 local in ship.Foundations.Keys)
            ABSkySync.SyncAbove(map, root + local);
        foreach (var deck in payload.Decks)
        {
            var origin = bands.Translate(root, bands.BandForLevel(deck.Offset));
            foreach (var saved in deck.Cells)
                ABSkySync.SyncAbove(map, At(origin, saved.Local, ship.Rotation));
        }
        map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
        foreach (var deck in payload.Decks)
        {
            var origin = bands.Translate(root, bands.BandForLevel(deck.Offset));
            var restored = new HashSet<Room>();
            foreach (var saved in deck.Cells.Where(cell => cell.Indoor))
            {
                var room = At(origin, saved.Local, ship.Rotation).GetRoom(map);
                if (room != null && !room.UsesOutdoorTemperature && restored.Add(room))
                {
                    room.Temperature = saved.Temperature;
                    room.Vacuum = saved.Vacuum;
                }
            }
        }
        map.mapDrawer.RegenerateEverythingNow();
    }
}
