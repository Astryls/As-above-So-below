using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using Rwtf;
using Verse;

// Issue #163 phase 1: one vertical trace for falling things. Joined with SkyLanding.cs, RandomFloors.cs and FloorEdges.cs
// into one adapter (see SkyLanding.cs). Pod and trace helpers are called by reflection, so the same adapter runs against
// the build before the change and records how it behaved.
//
//   aasb.sky-landing.geometry         All floors: an exposed wall top is neither a landing nor a path; a roof over a wall
//                                     is a landing and is not punched; bare, built-on, floored and item-covered rooftops;
//                                     top-floor thin, thick and wall-held roofs with and without punching; a rotated
//                                     non-square footprint at a plateau edge; footprints that cross a gap row. Forced ship chunks on blocked
//                                     columns stay where asked; a pawn on open air or a wall top makes no surface. A pod in
//                                     flight whose target gains a finished floor above it does not land under it. A thick
//                                     roof, or a thin one without punching, under open air or a wall top blocks the fall
//                                     with no surface on the air.
//   aasb.sky-landing.ground-only-punch Ground floor only: drops target the ground as vanilla does, ignoring the floors above
//                                     and below. Pods aimed at a roofed ground cell under a floored rooftop and under the
//                                     plateau keep their cell and vanilla punches the ground roof. A no-punch drop avoids
//                                     roofed ground.

public static class SG
{
    private static readonly Type Pod = AccessTools.TypeByName("AsAboveSoBelow.ABPodDescent");
    private static readonly Type Trace = AccessTools.TypeByName("AsAboveSoBelow.ABSkyTrace");

    public static IntVec3 PodResolve(Map map, IntVec3 c, Rot4 rot, IntVec2 size, bool punch) =>
        (IntVec3)AccessTools.Method(Pod, "Resolve").Invoke(null, new object[] { map, SL.Bands(map), c, rot, size, punch });

    public static bool PodCanLandAt(Map map, IntVec3 c, Rot4 rot, IntVec2 size, bool punch) =>
        (bool)AccessTools.Method(Pod, "CanLandAt").Invoke(null, new object[] { map, SL.Bands(map), c, rot, size, punch });

    /// <summary>The new trace's answer for a column, or "absent" on a build without it.</summary>
    public static string Column(Map map, IntVec3 c, bool punch)
    {
        var m = Trace == null ? null : AccessTools.Method(Trace, "Column", new[] { typeof(Map), typeof(ABBandMap), typeof(IntVec3), typeof(bool) });
        return m == null ? "absent" : m.Invoke(null, new object[] { map, SL.Bands(map), c, punch }).ToString();
    }

    public static string Footprint(Map map, IntVec3 c, Rot4 rot, IntVec2 size, bool punch)
    {
        var m = Trace == null ? null : AccessTools.Method(Trace, "Footprint");
        return m == null ? "absent" : m.Invoke(null, new object[] { map, SL.Bands(map), c, rot, size, punch }).ToString();
    }

    /// <summary>Set sky terrain and roofs directly, with the roof sync suspended.</summary>
    public static void Raw(Action action)
    {
        var roofSync = AccessTools.Field(AccessTools.TypeByName("AsAboveSoBelow.ABSkySync"), "Suspended");
        var prior = roofSync.GetValue(null);
        roofSync.SetValue(null, true);
        try
        {
            action();
        }
        finally
        {
            roofSync.SetValue(null, prior);
        }
    }
}

public sealed class SkyGeometryScenario : SkyLandingCase
{
    // Fixture cells beyond SL.Build.
    private static readonly IntVec3 RoofedWall = new IntVec3(132, 0, 85), RoofedWallTop = new IntVec3(132, 0, 149);
    private static readonly IntVec3 ItemTop = new IntVec3(127, 0, 150);
    private static readonly IntVec3 TopThin = new IntVec3(100, 0, 160), TopThick = new IntVec3(104, 0, 160),
        TopWall = new IntVec3(108, 0, 160);
    private static readonly IntVec3 LiveAim = new IntVec3(129, 0, 86), LiveTop = new IntVec3(129, 0, 150);

    private DropPodIncoming livePod;
    private IntVec3 liveLast = IntVec3.Invalid;
    private int liveFrom;

    public override string Id => "aasb.sky-landing.geometry";
    public override string Intent => "One vertical trace: wall tops, roofs over walls, rooftops, top-floor roofs, rotated and gap footprints, live geometry";

    protected override void Arrange(Context c)
    {
        Do(() =>
        {
            RF.SetMode("AllFloors");
            SL.Build(c);
            Colonist(SL.ColonistAt);
            // Open air over ground: a clear, unroofed, standable ground cell whose column falls to the ground.
            var airColumns = Enumerable.Range(80, 40).Select(x => new IntVec3(x, 0, 160 - SL.Slot))
                .Where(g => g.x != TopThin.x && g.x != TopThick.x && g.x != TopWall.x
                    && (g + new IntVec3(0, 0, SL.Slot)).GetTerrain(Map).defName == "AB_OpenAir"
                    && g.GetRoof(Map) == null && g.GetEdifice(Map) == null && g.Standable(Map)
                    && SG.Column(Map, g, false).StartsWith("Ground"))
                .Take(3).ToArray();
            c.Check("found three clear open-air columns over open ground", airColumns.Length == 3,
                airColumns.Select(g => g.ToString()).ToArray());
            IntVec3 airThick = airColumns.ElementAtOrDefault(0), airThin = airColumns.ElementAtOrDefault(1),
                staleWall = airColumns.ElementAtOrDefault(2);
            SG.Raw(() =>
            {
                // A real roof under open air or under a wall top blocks the fall but is nothing to stand on.
                if (airColumns.Length == 3)
                {
                    Map.roofGrid.SetRoof(airThick, RoofDefOf.RoofRockThick);
                    Map.roofGrid.SetRoof(airThin, RoofDefOf.RoofConstructed);
                    FloorEdgesFixture.Clear(Map, staleWall);
                    RF.Spawn(c, "Wall", staleWall);
                    Map.roofGrid.SetRoof(staleWall, RoofDefOf.RoofConstructed);
                    Map.terrainGrid.SetTerrain(staleWall + new IntVec3(0, 0, SL.Slot), c.Def<TerrainDef>("AB_WallTop"));
                }
                Map.roofGrid.SetRoof(RoofedWall, RoofDefOf.RoofConstructed);
                Map.terrainGrid.SetTerrain(RoofedWallTop, c.Def<TerrainDef>("AB_RoofSurface"));
                Map.roofGrid.SetRoof(TopThin, RoofDefOf.RoofConstructed);
                Map.roofGrid.SetRoof(TopThick, RoofDefOf.RoofRockThick);
                FloorEdgesFixture.Clear(Map, TopWall);
                RF.Spawn(c, "Wall", TopWall);
                Map.roofGrid.SetRoof(TopWall, RoofDefOf.RoofConstructed);
            });
            var steel = ThingMaker.MakeThing(ThingDefOf.Steel);
            GenSpawn.Spawn(steel, ItemTop, Map);
            Map.roofCollapseBuffer.Clear();
            Map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
            c.Event("fixture", new
            {
                roofedWall = new { roof = RoofedWall.GetRoof(Map)?.defName, edifice = RoofedWall.GetEdifice(Map)?.def.defName, top = RoofedWallTop.GetTerrain(Map).defName },
                wallTop = new IntVec3(122, 0, 149).GetTerrain(Map).defName,
                topThin = TopThin.GetRoof(Map)?.defName, topThick = TopThick.GetRoof(Map)?.defName,
                topWall = new { roof = TopWall.GetRoof(Map)?.defName, edifice = TopWall.GetEdifice(Map)?.def.defName },
            });

            var bands = SL.Bands(Map);
            var one = IntVec2.One;
            var rows = new List<object>();
            int wrong = 0;
            void Probe(string name, object got, object want)
            {
                bool ok = Equals(got, want);
                if (!ok)
                    wrong++;
                rows.Add(new { name, got = got?.ToString(), want = want?.ToString(), ok });
            }
            IntVec3 wall = new IntVec3(122, 0, 85), wallTop = new IntVec3(122, 0, 149);

            // Exposed wall top: neither a landing nor a path.
            Probe("wall top: IsLanding(wall top)", ABSkyLanding.IsLanding(Map, bands, wallTop), false);
            Probe("wall top: IsLanding(wall below)", ABSkyLanding.IsLanding(Map, bands, wall), false);
            Probe("wall top: pod Resolve, punch", SG.PodResolve(Map, wall, Rot4.North, one, true), IntVec3.Invalid);
            Probe("wall top: pod Resolve, no punch", SG.PodResolve(Map, wallTop, Rot4.North, one, false), IntVec3.Invalid);
            Probe("wall top: CanPhysicallyDropInto(wall top, punch)", DropCellFinder.CanPhysicallyDropInto(wallTop, Map, true), false);
            Probe("wall top: CanPhysicallyDropInto(wall, punch)", DropCellFinder.CanPhysicallyDropInto(wall, Map, true), false);

            // A real roof over a wall: an upper landing, never punched.
            Probe("roof over wall: IsLanding(rooftop)", ABSkyLanding.IsLanding(Map, bands, RoofedWallTop), true);
            Probe("roof over wall: IsLanding(wall)", ABSkyLanding.IsLanding(Map, bands, RoofedWall), false);
            Probe("roof over wall: Resolve(wall)", ABSkyLanding.Resolve(Map, bands, RoofedWall), RoofedWallTop);
            Probe("roof over wall: pod Resolve, punch", SG.PodResolve(Map, RoofedWall, Rot4.North, one, true), RoofedWallTop);
            Probe("roof over wall: CanPhysicallyDropInto(rooftop, punch)", DropCellFinder.CanPhysicallyDropInto(RoofedWallTop, Map, true), true);

            // Rooftops over the room.
            Probe("bare rooftop: pod Resolve, punch", SG.PodResolve(Map, new IntVec3(129, 0, 86), Rot4.North, one, true), new IntVec3(129, 0, 86));
            Probe("bare rooftop: pod Resolve, no punch", SG.PodResolve(Map, new IntVec3(129, 0, 86), Rot4.North, one, false), new IntVec3(129, 0, 150));
            Probe("item on rooftop: pod Resolve, punch", SG.PodResolve(Map, new IntVec3(127, 0, 86), Rot4.North, one, true), new IntVec3(127, 0, 86));
            Probe("built-on rooftop: pod Resolve, punch", SG.PodResolve(Map, SL.BuiltOn - new IntVec3(0, 0, SL.Slot), Rot4.North, one, true), SL.BuiltOn);
            Probe("floored rooftop: pod Resolve, punch", SG.PodResolve(Map, new IntVec3(124, 0, 82), Rot4.North, one, true), new IntVec3(124, 0, 146));
            Probe("mountaintop: pod Resolve, punch", SG.PodResolve(Map, new IntVec3(160, 0, 108), Rot4.North, one, true), new IntVec3(160, 0, 172));

            // The top floor's own roof has no surface above it.
            IntVec3 thinGround = TopThin - new IntVec3(0, 0, SL.Slot);
            Probe("top thin roof: pod Resolve, punch", SG.PodResolve(Map, thinGround, Rot4.North, one, true), thinGround);
            Probe("top thin roof: pod Resolve, no punch", SG.PodResolve(Map, thinGround, Rot4.North, one, false), IntVec3.Invalid);
            Probe("top thin roof: CanPhysicallyDropInto(ground, no punch)", DropCellFinder.CanPhysicallyDropInto(thinGround, Map, false), false);
            Probe("top thick roof: pod Resolve, punch", SG.PodResolve(Map, TopThick - new IntVec3(0, 0, SL.Slot), Rot4.North, one, true), IntVec3.Invalid);
            Probe("top roof over wall: pod Resolve, punch", SG.PodResolve(Map, TopWall - new IntVec3(0, 0, SL.Slot), Rot4.North, one, true), IntVec3.Invalid);
            Probe("top roof over wall: IsLanding(ground)", ABSkyLanding.IsLanding(Map, bands, TopWall - new IntVec3(0, 0, SL.Slot)), false);

            // A roof that blocks the fall with open air or a wall top above it: no surface appears on the air.
            var up = new IntVec3(0, 0, SL.Slot);
            c.Event("air-roof-fixture", new
            {
                airThick = new { ground = airThick.ToString(), roof = airThick.GetRoof(Map)?.defName, top = (airThick + up).GetTerrain(Map).defName },
                airThin = new { ground = airThin.ToString(), roof = airThin.GetRoof(Map)?.defName, top = (airThin + up).GetTerrain(Map).defName },
                staleWall = new { ground = staleWall.ToString(), roof = staleWall.GetRoof(Map)?.defName, edifice = staleWall.GetEdifice(Map)?.def.defName, top = (staleWall + up).GetTerrain(Map).defName },
            });
            Probe("thick roof under open air: column, punch", SG.Column(Map, airThick, true).StartsWith("Blocked@2"), true);
            Probe("thick roof under open air: IsLanding(air)", ABSkyLanding.IsLanding(Map, bands, airThick + up), false);
            Probe("thick roof under open air: IsLanding(ground)", ABSkyLanding.IsLanding(Map, bands, airThick), false);
            Probe("thick roof under open air: pod Resolve, punch", SG.PodResolve(Map, airThick, Rot4.North, one, true), IntVec3.Invalid);
            Probe("thick roof under open air: pod Resolve(air), punch", SG.PodResolve(Map, airThick + up, Rot4.North, one, true), IntVec3.Invalid);
            Probe("thick roof under open air: CanPhysicallyDropInto(ground, punch)", DropCellFinder.CanPhysicallyDropInto(airThick, Map, true), false);
            Probe("thick roof under open air: CanPhysicallyDropInto(air, punch)", DropCellFinder.CanPhysicallyDropInto(airThick + up, Map, true), false);
            Probe("thin roof under open air: column, no punch", SG.Column(Map, airThin, false).StartsWith("Blocked@2"), true);
            Probe("thin roof under open air: pod Resolve, no punch", SG.PodResolve(Map, airThin, Rot4.North, one, false), IntVec3.Invalid);
            Probe("thin roof under open air: pod Resolve(air), no punch", SG.PodResolve(Map, airThin + up, Rot4.North, one, false), IntVec3.Invalid);
            Probe("thin roof under open air: IsLanding(air)", ABSkyLanding.IsLanding(Map, bands, airThin + up), false);
            Probe("thin roof under open air: CanPhysicallyDropInto(ground, no punch)", DropCellFinder.CanPhysicallyDropInto(airThin, Map, false), false);
            Probe("thin roof under open air: column, punch", SG.Column(Map, airThin, true), "Ground@1 " + airThin + " punches 1");
            Probe("thin roof under open air: pod Resolve, punch", SG.PodResolve(Map, airThin, Rot4.North, one, true), airThin);
            Probe("roof over wall under wall top: column, punch", SG.Column(Map, staleWall, true).StartsWith("Blocked@2"), true);
            Probe("roof over wall under wall top: IsLanding(wall top)", ABSkyLanding.IsLanding(Map, bands, staleWall + up), false);
            Probe("roof over wall under wall top: pod Resolve, punch", SG.PodResolve(Map, staleWall, Rot4.North, one, true), IntVec3.Invalid);

            // A rotated non-square footprint at the plateau's east edge (x 70), and footprints crossing a gap row.
            var tall = new IntVec2(1, 3);
            IntVec3 edge = new IntVec3(70, 0, 150), inside = new IntVec3(69, 0, 150);
            Probe("plateau edge 1x3 north: pod Resolve", SG.PodResolve(Map, edge, Rot4.North, tall, true), edge);
            Probe("plateau edge 1x3 north: CanLandAt", SG.PodCanLandAt(Map, edge, Rot4.North, tall, true), true);
            Probe("plateau edge 1x3 east (half over open air): pod Resolve", SG.PodResolve(Map, edge, Rot4.East, tall, true), IntVec3.Invalid);
            Probe("plateau edge 1x3 east: CanLandAt", SG.PodCanLandAt(Map, edge, Rot4.East, tall, true), false);
            Probe("plateau inside 1x3 east: pod Resolve", SG.PodResolve(Map, inside, Rot4.East, tall, true), inside);
            Probe("plateau inside 1x3 east: CanLandAt", SG.PodCanLandAt(Map, inside, Rot4.East, tall, true), true);
            Probe("ground 1x3 north into the gap row: pod Resolve", SG.PodResolve(Map, new IntVec3(100, 0, 125), Rot4.North, tall, true), IntVec3.Invalid);
            // The fixture seals the ground floor's top row (z 125) with rock, so stay clear of it.
            Probe("ground 1x3 north below the gap: pod Resolve", SG.PodResolve(Map, new IntVec3(100, 0, 122), Rot4.North, tall, true), new IntVec3(100, 0, 122));
            Probe("ground 1x3 north across the floor's bottom row: pod Resolve", SG.PodResolve(Map, new IntVec3(100, 0, 64), Rot4.North, tall, true), IntVec3.Invalid);
            Probe("gap cell: CanPhysicallyDropInto", DropCellFinder.CanPhysicallyDropInto(new IntVec3(100, 0, 126), Map, true), false);

            var trace = new Dictionary<string, string>
            {
                ["wall"] = SG.Column(Map, wall, true),
                ["roofedWall"] = SG.Column(Map, RoofedWall, true),
                ["room punch"] = SG.Column(Map, new IntVec3(129, 0, 86), true),
                ["room no punch"] = SG.Column(Map, new IntVec3(129, 0, 86), false),
                ["top thin punch"] = SG.Column(Map, thinGround, true),
                ["top thin no punch"] = SG.Column(Map, thinGround, false),
                ["top wall"] = SG.Column(Map, TopWall, true),
                ["edge east"] = SG.Footprint(Map, edge, Rot4.East, tall, true),
            };
            c.Event("trace", trace);
            c.Event("geometry-probes", rows);
            c.Check("every geometry probe gives the expected answer", wrong == 0, rows.Where(r => !(bool)r.GetType().GetProperty("ok").GetValue(r)).ToArray());

            // Forced non-pod skyfallers: a ship chunk spawned deliberately where ordinary finders refuse stays where it was
            // asked (no landing is invented for a blocked column). Each is removed before impact.
            var forced = new List<object>();
            int forcedWrong = 0;
            foreach (var (name, at) in new[]
            {
                ("ground under top thick roof", TopThick - new IntVec3(0, 0, SL.Slot)),
                ("ground under top roof over wall", TopWall - new IntVec3(0, 0, SL.Slot)),
                ("bare wall top", wallTop),
            })
            {
                bool refused = !ABSkyLanding.IsLanding(Map, bands, at) && !DropCellFinder.CanPhysicallyDropInto(at, Map, true);
                var chunk = SkyfallerMaker.SpawnSkyfaller(ThingDefOf.ShipChunkIncoming, ThingDefOf.ShipChunk, at, Map);
                IntVec3 got = chunk.Position;
                bool ok = refused && got == at && chunk.Spawned;
                chunk.Destroy(DestroyMode.Vanish);
                if (!ok)
                    forcedWrong++;
                forced.Add(new { name, asked = at.ToString(), got = got.ToString(), refused, removed = chunk.Destroyed, ok });
            }
            c.Event("forced-skyfallers", forced);
            c.Check("forced ship chunks stay where asked; ordinary geometry refuses those cells", forcedWrong == 0, forced.ToArray());

            // A transient pawn on open air or a bare wall top does not make a surface; one on a rooftop does.
            IntVec3 openAir = CellRect.WholeMap(Map).Cells.First(x => SL.BandOf(Map, x) == 2 && !SL.Bands(Map).InGutter(x)
                && x.GetTerrain(Map).defName == "AB_OpenAir" && !airColumns.Contains(x - up) && SG.Column(Map, x, true).StartsWith("Ground"));
            var pawnRows = new List<object>();
            int pawnWrong = 0;
            foreach (var (name, top) in new[] { ("open air", openAir), ("bare wall top", wallTop), ("bare rooftop", new IntVec3(129, 0, 150)) })
            {
                IntVec3 below = top - new IntVec3(0, 0, SL.Slot);
                string before = SG.Column(Map, below, true);
                var pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
                GenSpawn.Spawn(pawn, top, Map);
                string with = SG.Column(Map, below, true);
                pawn.Destroy(DestroyMode.Vanish);
                bool ok = name == "bare rooftop" ? with.StartsWith("Surface@2") && before.StartsWith("Ground") : with == before;
                if (!ok)
                    pawnWrong++;
                pawnRows.Add(new { name, top = top.ToString(), before, with, ok });
            }
            c.Event("pawn-surface-probes", pawnRows);
            c.Check("a pawn makes a surface only on a rooftop, not on open air or a wall top", pawnWrong == 0, pawnRows.ToArray());

            // Live geometry: a punching pod aimed into the room; a floor is laid on the rooftop above it mid-flight.
            liveFrom = Rec.Spawns.Count;
            DropPodUtility.MakeDropPodAt(LiveAim, Map, SL.Pod(c, 7));
            livePod = Rec.Spawns.Skip(liveFrom).Select(s => s.thing).OfType<DropPodIncoming>().FirstOrDefault();
            c.Check("the live pod spawned at its aimed room cell", livePod != null && livePod.Position == LiveAim,
                livePod?.Position.ToString());
            if (livePod != null)
            {
                c.Event("live-pod", new { at = livePod.Position.ToString(), ticksToImpact = livePod.ticksToImpact });
                Map.terrainGrid.SetTerrain(LiveTop, c.Def<TerrainDef>("Concrete"));
                c.Event("live-change", new { top = LiveTop.GetTerrain(Map).defName, roof = LiveAim.GetRoof(Map)?.defName });
            }
        });
        Until("the live pod lands", () =>
        {
            if (livePod != null && livePod.Spawned)
                liveLast = livePod.Position;
            return livePod == null || !livePod.Spawned;
        }, 3000);
        Until("its pod has opened", () => !Map.listerThings.AllThings.Any(t => t is ActiveTransporter), 3000);
        Hold(30);
    }

    protected override void Verify(Context c)
    {
        var steel = Map.listerThings.ThingsOfDef(ThingDefOf.Steel).Where(t => t.stackCount == 7).Select(t => t.Position).ToList();
        c.Event("live-result", new
        {
            last = liveLast.ToString(), where = SL.Where(Map, liveLast), steel = steel.Select(p => p + " " + SL.Where(Map, p)).ToArray(),
            roof = LiveAim.GetRoof(Map)?.defName, top = LiveTop.GetTerrain(Map).defName,
        });
        c.Check("the pod did not land under the newly finished floor, and the roof under it is intact",
            liveLast.IsValid && liveLast != LiveAim && LiveAim.GetRoof(Map) != null && LiveTop.GetTerrain(Map).defName == "Concrete"
            && !SL.Bands(Map).InGutter(liveLast) && SL.BandOf(Map, liveLast) >= 1 && liveLast.GetTerrain(Map).defName != "AB_OpenAir",
            liveLast + " " + SL.Where(Map, liveLast));
        c.Check("the pod's steel arrived once, at its final landing",
            steel.Count == 1 && steel[0].DistanceTo(liveLast) <= 2f, steel.Select(p => p.ToString()).ToArray());
    }
}

public sealed class SkyGroundOnlyPunchScenario : SkyLandingCase
{
    private static readonly IntVec3 UnderFloored = new IntVec3(124, 0, 82), Floored = new IntVec3(124, 0, 146);
    private static readonly IntVec3 UnderPlateau = new IntVec3(45, 0, 95), PlateauAbove = new IntVec3(45, 0, 159);
    private static readonly IntVec3 Room = new IntVec3(129, 0, 86);
    private readonly Dictionary<string, DropPodIncoming> pods = new Dictionary<string, DropPodIncoming>();
    private readonly Dictionary<string, IntVec3> last = new Dictionary<string, IntVec3>();
    private int noPunchFrom, noPunchEnd;

    public override string Id => "aasb.sky-landing.ground-only-punch";
    public override string Intent => "Ground floor only: vanilla ground targeting and roof punching, ignoring the floors above";

    protected override void Arrange(Context c)
    {
        Do(() =>
        {
            SL.Build(c);
            Colonist(SL.ColonistAt);
            SG.Raw(() => Map.roofGrid.SetRoof(UnderPlateau, RoofDefOf.RoofConstructed));
            Map.roofCollapseBuffer.Clear();
            Map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
            RF.SetMode("GroundFloorOnly");
            var bands = SL.Bands(Map);
            c.Event("fixture", new
            {
                underFloored = UnderFloored.GetRoof(Map)?.defName, floored = Floored.GetTerrain(Map).defName,
                underPlateau = UnderPlateau.GetRoof(Map)?.defName, plateau = PlateauAbove.GetTerrain(Map).defName,
            });
            var gate = new
            {
                underFlooredPunch = DropCellFinder.CanPhysicallyDropInto(UnderFloored, Map, true),
                underFlooredNoPunch = DropCellFinder.CanPhysicallyDropInto(UnderFloored, Map, false),
                underPlateauPunch = DropCellFinder.CanPhysicallyDropInto(UnderPlateau, Map, true),
                plateau = DropCellFinder.CanPhysicallyDropInto(PlateauAbove, Map, true),
                basement = DropCellFinder.CanPhysicallyDropInto(new IntVec3(150, 0, 30), Map, true),
                landingUnderPlateau = ABSkyLanding.IsLanding(Map, bands, UnderPlateau),
                resolvePlateau = ABSkyLanding.Resolve(Map, bands, PlateauAbove).ToString(),
                traceUnderFloored = SG.Column(Map, UnderFloored, true),
            };
            c.Event("gate", gate);
            c.Check("ground only: vanilla's roof rule decides ground cells under upper floors; upper floors and the basement refuse",
                gate.underFlooredPunch && !gate.underFlooredNoPunch && gate.underPlateauPunch && !gate.plateau && !gate.basement
                && gate.landingUnderPlateau && gate.resolvePlateau == UnderPlateau.ToString(), gate);

            foreach (var (name, aim) in new[] { ("under-floored", UnderFloored), ("under-plateau", UnderPlateau) })
            {
                int from = Rec.Spawns.Count;
                DropPodUtility.MakeDropPodAt(aim, Map, SL.Pod(c, name == "under-floored" ? 11 : 13));
                var pod = Rec.Spawns.Skip(from).Select(s => s.thing).OfType<DropPodIncoming>().FirstOrDefault();
                pods[name] = pod;
                c.Event("pod-spawn", new { name, aim = aim.ToString(), at = pod?.Position.ToString() });
                c.Check("ground only: the pod aimed at " + name + " ground keeps its cell", pod != null && pod.Position == aim,
                    pod?.Position.ToString());
            }
            noPunchFrom = Rec.Spawns.Count;
            for (int i = 0; i < 4; i++)
                DropPodUtility.DropThingsNear(Room, Map, new[] { ThingMaker.MakeThing(ThingDefOf.Steel) }, canRoofPunch: false);
            noPunchEnd = Rec.Spawns.Count;
            c.Event("no-punch", Spawned(noPunchFrom));
        });
        Until("the pods land", () =>
        {
            foreach (var kv in pods)
                if (kv.Value != null && kv.Value.Spawned)
                    last[kv.Key] = kv.Value.Position;
            return pods.Values.All(p => p == null || !p.Spawned) && Rec.Spawns.All(s => s.thing == null || !s.thing.Spawned);
        }, 3000);
        Until("the pods have opened", () => !Map.listerThings.AllThings.Any(t => t is ActiveTransporter), 3000);
        Hold(30);
        Do(() => RF.SetMode("AllFloors"));
    }

    protected override void Verify(Context c)
    {
        var result = new
        {
            last = last.ToDictionary(kv => kv.Key, kv => kv.Value.ToString()),
            underFlooredRoof = UnderFloored.GetRoof(Map)?.defName, flooredTop = Floored.GetTerrain(Map).defName,
            underPlateauRoof = UnderPlateau.GetRoof(Map)?.defName, plateauTop = PlateauAbove.GetTerrain(Map).defName,
            steel11 = Map.listerThings.ThingsOfDef(ThingDefOf.Steel).Where(t => t.stackCount == 11).Select(t => t.Position.ToString()).ToArray(),
            steel13 = Map.listerThings.ThingsOfDef(ThingDefOf.Steel).Where(t => t.stackCount == 13).Select(t => t.Position.ToString()).ToArray(),
        };
        c.Event("result", result);
        c.Check("ground only: both pods landed on their aimed ground cells",
            last.TryGetValue("under-floored", out var a) && a == UnderFloored && last.TryGetValue("under-plateau", out var b) && b == UnderPlateau,
            result.last);
        c.Check("ground only: vanilla punched both ground roofs, despite the floors above them",
            result.underFlooredRoof == null && result.underPlateauRoof == null, result);
        c.Check("ground only: the cargo is on the ground floor at the aimed cells",
            result.steel11.Length == 1 && Map.listerThings.ThingsOfDef(ThingDefOf.Steel).Where(t => t.stackCount == 11).All(t => t.Position.DistanceTo(UnderFloored) <= 2f)
            && result.steel13.Length == 1 && Map.listerThings.ThingsOfDef(ThingDefOf.Steel).Where(t => t.stackCount == 13).All(t => t.Position.DistanceTo(UnderPlateau) <= 2f),
            result);
        var noPunch = Rec.Spawns.Skip(noPunchFrom).Take(noPunchEnd - noPunchFrom).ToList();
        c.Check("ground only: no-punch drops aimed at the room land on unroofed ground-floor cells",
            noPunch.Count == 4 && noPunch.All(s => SL.BandOf(Map, s.cell) == 1 && !s.cell.Roofed(Map)),
            noPunch.Select(s => s.cell + " " + SL.Where(Map, s.cell)).ToArray());
    }
}

// Use the four-floor relay fixture so two live roofs can separate the sky from the room.
public sealed class SkyFlightScenario : SkyLandingCase
{
    public override string Id => "aasb.sky-landing.flight";
    public override FixtureProvider Fixture => new FloorEdgesFixture(4);
    public override string Intent => "A pod crosses two roofs in order after reload and stays visible until each crossing";

    private static readonly IntVec3 Room = new IntVec3(129, 0, 86);
    private static readonly IntVec3 Up = new IntVec3(0, 0, SL.Slot);
    private static readonly IntVec3 Trade = new IntVec3(124, 0, 87);
    private string podId, tradeId;
    private static readonly MethodInfo Visible = AccessTools.Method(typeof(ABSkyfallerRelay), "PassingThrough");

    protected override void Arrange(Context c)
    {
        Do(() =>
        {
            RF.SetMode("AllFloors");
            SL.Build(c);
            Colonist(SL.ColonistAt);
            var air = c.Def<TerrainDef>("AB_OpenAir");
            foreach (var cell in SL.Bands(Map).RectOfBand(3))
            {
                FloorEdgesFixture.Clear(Map, cell);
                Map.terrainGrid.SetTerrain(cell, air);
                Map.roofGrid.SetRoof(cell, null);
            }
            var middle = Room + Up;
            RF.Spawn(c, "Wall", middle + IntVec3.East * 2);
            Map.roofGrid.SetRoof(middle, RoofDefOf.RoofConstructed);
            Map.roofCollapseBuffer.Clear();
            c.Check("two constructed roofs and an exposed trade rooftop",
                Room.Roofed(Map) && middle.Roofed(Map) && Trade.Roofed(Map) && !(Trade + Up).Roofed(Map));
            DropPodUtility.MakeDropPodAt(Room, Map, SL.Pod(c, 17));
            TradeUtility.SpawnDropPod(Trade, Map, PodPerm.Steel(21));
            var pods = Rec.Spawns.Select(s => s.thing).OfType<DropPodIncoming>().ToList();
            c.Check("direct pod aims through both roofs and trade stops on its rooftop",
                pods.Count == 2 && pods[0].Position == Room && pods[1].Position == Trade + Up, Spawned());
            podId = pods[0].ThingID;
            tradeId = pods[1].ThingID;
        });
    }

    protected override void Verify(Context c)
    {
        c.Check("save while both are flying", Rec.Spawns.All(s => s.thing.Spawned));
    }

    public override void AfterReload(Context c)
    {
        var map = c.Map;
        var pods = map.listerThings.AllThings.OfType<DropPodIncoming>().ToList();
        var pod = pods.Single(p => p.ThingID == podId);
        var trade = pods.Single(p => p.ThingID == tradeId);
        int first = -1, second = -1;
        var mismatch = new List<string>();
        for (int i = 0; i < 600 && (pod.Spawned || trade.Spawned); i++)
        {
            if (pod.Spawned)
            {
                bool upper = (Room + Up).Roofed(map), lower = Room.Roofed(map);
                if (!upper && first < 0) first = pod.ticksToImpact;
                if (!lower && second < 0) second = pod.ticksToImpact;
                if (upper != (bool)Visible.Invoke(null, new object[] { pod, 2 })) mismatch.Add("upper " + pod.ticksToImpact);
                if (lower != (bool)Visible.Invoke(null, new object[] { pod, 1 })) mismatch.Add("lower " + pod.ticksToImpact);
            }
            Find.TickManager.DoSingleTick();
        }
        c.Check("upper roof opens first and vanilla opens the room roof at 15 ticks", first > second && second == 15,
            new { first, second });
        c.Check("the viewed floor keeps the pod visible until its roof opens", mismatch.Count == 0, mismatch);
        c.Check("both impact at the original endpoints and leave the trade roof intact",
            !pod.Spawned && !trade.Spawned && Trade.Roofed(map)
            && Room.GetThingList(map).Any(t => t is ActiveTransporter)
            && (Trade + Up).GetThingList(map).Any(t => t is ActiveTransporter));

        // A second arrival can share a column that the first pod opens during flight.
        var shared = new IntVec3(127, 0, 83);
        map.roofGrid.SetRoof(shared + Up, RoofDefOf.RoofConstructed);
        map.roofCollapseBuffer.Clear();
        DropPodUtility.MakeDropPodAt(shared, map, SL.Pod(c, 5));
        DropPodUtility.MakeDropPodAt(shared, map, SL.Pod(c, 6));
        var pair = map.listerThings.AllThings.OfType<DropPodIncoming>().ToArray();
        c.Check("both pods start above the same two roofs", pair.Length == 2 && pair.All(p => p.Position == shared)
            && shared.Roofed(map) && (shared + Up).Roofed(map));
        for (int i = 0; i < 600 && pair.Any(p => p.Spawned); i++)
            Find.TickManager.DoSingleTick();
        c.Check("overlapping flights finish in their column after both roofs open",
            pair.All(p => !p.Spawned && p.Position == shared) && !shared.Roofed(map) && !(shared + Up).Roofed(map));

        // Two flights change after launch. A roof above the highest floor has
        // no rooftop to catch a trade pod. The other pod loses its landing
        // after vanilla has already checked that floor's roof.
        var high = new IntVec3(41, 0, 222);
        var below = new IntVec3(130, 0, 89);
        var above = below + Up * 2;
        var gravel = c.Def<TerrainDef>("Gravel");
        map.terrainGrid.SetTerrain(high, gravel);
        map.terrainGrid.SetTerrain(above, gravel);
        TradeUtility.SpawnDropPod(high, map, PodPerm.Steel(14));
        DropPodUtility.MakeDropPodAt(above, map, SL.Pod(c, 15));
        var incoming = map.listerThings.AllThings.OfType<DropPodIncoming>().ToList();
        var late = incoming.Single(x => x.Position == high);
        var fall = incoming.Single(x => x.Position == above);
        map.roofGrid.SetRoof(high, RoofDefOf.RoofConstructed);
        map.roofCollapseBuffer.Clear();
        c.Check("the trade target gained a thin roof at the top of the map", high.Roofed(map)
            && SL.Bands(map).BandOf(high) == SL.Bands(map).bandCount - 1);
        for (int j = 0; j < 600 && fall.Spawned && fall.ticksToImpact > 10; j++)
            Find.TickManager.DoSingleTick();
        c.Check("the pod is still aimed above the intact room with ten ticks left",
            fall.Spawned && fall.ticksToImpact == 10 && fall.Position == above && below.Roofed(map));
        map.terrainGrid.SetTerrain(above, c.Def<TerrainDef>("AB_OpenAir"));
        map.roofGrid.SetRoof(below + Up, RoofDefOf.RoofConstructed);
        map.roofCollapseBuffer.Clear();
        c.Check("both new layers can be crossed", below.Roofed(map) && (below + Up).Roofed(map)
            && SG.PodResolve(map, above, Rot4.North, IntVec2.One, true) == below);
        for (int j = 0; j < 10; j++)
            Find.TickManager.DoSingleTick();
        c.Check("the falling pod opens both lower roofs and impacts on time",
            !fall.Spawned && fall.Position == below && !below.Roofed(map) && !(below + Up).Roofed(map),
            new { cell = fall.Position.ToString(), lower = below.Roofed(map), middle = (below + Up).Roofed(map) });
        for (int j = 0; j < 600 && late.Spawned; j++)
            Find.TickManager.DoSingleTick();
        c.Check("vanilla opens the new top-floor roof where no higher landing exists",
            !late.Spawned && late.Position == high && !high.Roofed(map));

        // The selected ground cell gains a roof after a trade pod commits. Changing
        // mode must leave that roof to the game's normal impact rule.
        var ground = new IntVec3(110, 0, 96);
        TradeUtility.SpawnDropPod(ground, map, PodPerm.Steel(13));
        var last = map.listerThings.AllThings.OfType<DropPodIncoming>().Single();
        c.Check("trade selected exposed ground before the mode change", last.Position == ground && !ground.Roofed(map));
        RF.SetMode("GroundFloorOnly");
        try
        {
            map.roofGrid.SetRoof(ground, RoofDefOf.RoofConstructed);
            map.roofCollapseBuffer.Clear();
            for (int i = 0; i < 600 && last.Spawned; i++)
                Find.TickManager.DoSingleTick();
            c.Check("ground-only lets vanilla punch the new ground roof", !last.Spawned && last.Position == ground && !ground.Roofed(map));
        }
        finally
        {
            RF.SetMode("AllFloors");
        }
    }
}

public sealed class SkyBlockedImpact : SkyLandingCase
{
    public override string Id => "aasb.sky-landing.blocked-impact";
    public override string Intent => "A wall appears after commitment. Vanilla impacts on schedule and places the receiver beside it.";

    protected override void Arrange(Context c)
    {
        var aim = new IntVec3(104, 0, 96);
        DropPodIncoming pod = null;
        ActiveTransporter receiver = null;
        Pawn passenger = null;
        int due = 0;
        Do(() =>
        {
            RF.SetMode("AllFloors");
            SL.Build(c);
            passenger = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            Track(passenger);
            var info = new ActiveTransporterInfo { openDelay = 110 };
            info.innerContainer.TryAdd(passenger);
            DropPodUtility.MakeDropPodAt(aim, Map, info);
            pod = Rec.Spawns.Select(s => s.thing).OfType<DropPodIncoming>().Single();
            receiver = (ActiveTransporter)pod.innerContainer.Single();
            due = Find.TickManager.TicksGame + pod.ticksToImpact;
            c.Check("the committed pod starts above exposed ground with its passenger",
                pod.Position == aim && SL.Landing(Map, aim) && info.innerContainer.Contains(passenger));
        });
        Hold(10);
        Do(() =>
        {
            RF.Spawn(c, "Wall", aim);
            // No other explored landing is available. Vanilla Near can still place the receiver.
            Map.fogGrid.Refog(CellRect.WholeMap(Map));
            Map.fogGrid.Unfog(aim);
            c.Check("the wall blocks the column before the final roof check",
                pod.Spawned && pod.ticksToImpact > 15 && !aim.Fogged(Map)
                && !ABSkyTrace.Column(Map, SL.Bands(Map), aim, true).Lands);
        });
        Until("impact by the original deadline", () => !pod.Spawned || Find.TickManager.TicksGame > due, 1000);
        Do(() => c.Check("impact kept the original column and vanilla placed the receiver beside the wall",
            !pod.Spawned && pod.Position == aim && aim.GetEdifice(Map)?.def == ThingDefOf.Wall
            && receiver.Spawned && receiver.Position.AdjacentTo8Way(aim) && receiver.Contents.innerContainer.Contains(passenger),
            new { due, tick = Find.TickManager.TicksGame, pod.ticksToImpact, at = pod.Position.ToString(), receiver = receiver.Position.ToString() }));
        Until("the passenger emerges", () => passenger.Spawned || Find.TickManager.TicksGame > due + 130, 1000);
        Do(() => c.Check("the same living passenger emerged on the wall's floor",
            passenger.Spawned && passenger.Map == Map && !passenger.Dead && SL.BandOf(Map, passenger.Position) == 1,
            new { passenger.ThingID, at = passenger.Position.ToString() }));
    }

    protected override void Verify(Context c) { }
}
