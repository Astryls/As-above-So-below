using System.Linq;
using AASBVehicleRamps;
using Rwtf;
using SmashTools;
using Vehicles;
using Verse;
using Verse.AI;

public sealed class VehicleRampSharedRegion : RampCase
{
    private const string Bulldog = "VVE_Bulldog";
    private const string Marshal = "VVE_Marshal";

    public override string Id => "ramps.shared-region";

    public override string Intent => "A Bulldog uses both directions of a ramp on the Marshal's region grid";

    public override string[] RequiredPackages => new[]
    {
        "astryl.AsAboveSoBelow2", "SmashPhil.VehicleFramework", "OskarPotocki.VanillaVehiclesExpanded",
        "OskarPotocki.VanillaVehiclesExpandedTier3",
    };

    public override string[] RequiredDefs => new[] { "AB2_VehicleRampDown", "AB2_VehicleRampUp", Bulldog, Marshal };

    protected override void Arrange(Context c)
    {
        var west = new IntVec3(41, 0, 33);
        var east = new IntVec3(67, 0, 97);
        SpawnRamp("AB2_VehicleRampDown", new IntVec3(56, 0, 97), Rot4.West);
        // Prevent the Marshal from fitting lengthwise along this mouth while leaving the east-west lane open.
        SpawnWall(new IntVec3(52, 0, 35));
        var marshal = SpawnVehicle(Marshal, new IntVec3(77, 0, 105), Rot4.West);
        var bulldog = SpawnVehicle(Bulldog, west, Rot4.East);
        var pathing = c.Map.GetCachedMapComponent<VehiclePathingSystem>();
        // RWTF discovers the adapter before the ramp assembly loads. Keep RampEdge out of closure fields.
        RampEdge Climb() => Table.EdgesFor(bulldog.VehicleDef.size).Single(edge => edge.Climbs);
        Thing blocker = null;

        Step(Wait(90));
        Step(ctx =>
        {
            pathing.GridOwners.TransferOwnership(marshal.VehicleDef);
            pathing.RegenerateGrids(VehiclePathingSystem.GridSelection.All, VehiclePathingSystem.GridDeferment.Forced);
            var climb = Climb();
            ctx.Check("Marshal owns the Bulldog's shared grid", bulldog.VehicleDef.size == new IntVec2(3, 5)
                && marshal.VehicleDef.size == new IntVec2(3, 6)
                && pathing[bulldog.VehicleDef].VehicleRegionGridManager.CreatedFor == marshal.VehicleDef);
            CheckWestRegions(ctx, pathing, bulldog, climb);
            ReachCaches.Clear(ctx.Map);
            var before = ReachCounters();
            var reachable = Reach(bulldog, west, east);
            ctx.Check("clear lane joins the floors through region links", reachable && Since(before).ByRegionLinks);

            blocker = SpawnWall(new IntVec3(climb.EntryLane.minX - 1, 0, climb.EntryLane.minZ));
            return true;
        });
        Step(Wait(90));
        Step(ctx =>
        {
            CheckWestRegions(ctx, pathing, bulldog, Climb());
            ReachCaches.Clear(ctx.Map);
            ctx.Check("wall in the added row closes the region link", !Reach(bulldog, west, east));
            blocker.Destroy();
            return true;
        });
        Step(Wait(90));
        Step(ctx =>
        {
            ReachCaches.Clear(ctx.Map);
            CheckMoveMenu(ctx, bulldog, east);
            return true;
        });
        Step(Drive(() => bulldog, east, "Bulldog climb"));
        Step(ctx =>
        {
            var climb = Climb();
            CheckCrossing(ctx, "climb", LastCrossing(), climb.Entry, climb.Exit);
            CheckMoveMenu(ctx, bulldog, west);
            return true;
        });
        Step(Drive(() => bulldog, west, "Bulldog descent"));
        Step(ctx =>
        {
            var climb = Climb();
            CheckCrossing(ctx, "descent", LastCrossing(), climb.Exit, climb.Entry);
            ctx.Check("Bulldog crossed twice", RampDiagnostics.Crossings == 2);
            return true;
        });
    }

    private static void CheckWestRegions(Context c, VehiclePathingSystem pathing, VehiclePawn bulldog, RampEdge climb)
    {
        var manager = pathing[bulldog.VehicleDef].VehicleRegionGridManager;
        var grid = manager[VehicleRegionGridManager.GetGridType(TraverseParms.For(bulldog))].DirectGrid;
        var outwardCell = climb.Entry + climb.Group.EntryOutward;
        c.Check("west crossing has no region and its outward neighbor has a valid region",
            grid[climb.EntryIndex] == null && grid[c.Map.cellIndices.CellToIndex(outwardCell)] is { valid: true });
    }

    private static void CheckMoveMenu(Context c, VehiclePawn vehicle, IntVec3 goal)
    {
        c.Check("vehicle move menu accepts " + goal,
            PathingHelper.TryFindNearestStandableCell(vehicle, goal, out var destination) && destination == goal
            && FloatMenuOptionProvider_OrderVehicle.VehicleCanGoto(vehicle, destination).Accepted);
    }
}
