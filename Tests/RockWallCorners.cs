using System;
using System.IO;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using Rwtf;
using UnityEngine;
using Verse;

// Build with StackedWalls.cs and run as a rendered native-frames scenario using WallFixture's contract.
public sealed class RockWallCorners : WallCase
{
    private static readonly string[] Directions = { "north", "east", "south", "west" };
    private static readonly IntVec3 Centre = new IntVec3(54, 0, 64 + 32);
    private TerrainDef air, top, gravel, detail, ledge;
    private ThingDef slate;
    private bool oldScreenshotMode;
    private bool oldCache, oldDim, oldDropShadow;
    private float oldFalloff;
    private FloatRange oldZoom;
    private int oldStart, fixedTick;
    private readonly bool[] exposed = new bool[4];
    private bool sameFloorUnchanged;
    private bool nightExposed;
    private bool CaptureOnly(Context c) => c.Parameter("captureOnly", "0") == "1";

    public override string Id => "walls.rock-corners";
    public override string Intent => "Issue #165: a rock wall's drop-facing corner shows detail below while its ledge-facing corner stays on the current floor";
    public override string EvidenceLevel => "direct-api";

    protected override void Arrange(Context c)
    {
        air = c.Def<TerrainDef>("AB_OpenAir");
        top = c.Def<TerrainDef>("AB_MountainTop");
        gravel = c.Def<TerrainDef>("Gravel");
        detail = c.Def<TerrainDef>("SterileTile");
        ledge = c.Def<TerrainDef>("FlagstoneSandstone");
        slate = c.Def<ThingDef>("Slate");
        oldScreenshotMode = ((UIRoot_Play)Find.UIRoot).screenshotMode.Active;
        oldCache = ABMod.Settings.cacheLowerFloors;
        oldDim = ABMod.Settings.depthFalloff;
        oldDropShadow = ABStacked.DropShadow;
        ABStacked.DropShadow = true;
        oldFalloff = ABMod.Settings.depthFalloffPerLevel;
        oldStart = Find.TickManager.gameStartAbsTick;
        oldZoom = Find.CameraDriver.config.sizeRange;
        Find.CameraDriver.config.sizeRange = new FloatRange(4f, oldZoom.max);
        ABMod.Settings.cacheLowerFloors = false;
        ABMod.Settings.depthFalloff = true;
        ABMod.Settings.depthFalloffPerLevel = .7f;
        for (int i = 0; i < Directions.Length; i++)
        {
            int turn = i;
            Step(() =>
            {
                ArrangeLayout(c, turn, true);
                SetHour(c.Map, 12);
                View(Centre, 4f);
            });
            Step(() => Shot(Directions[turn] + "-day-gravel"));
            Step(() => ChangeBelow(c, detail));
            Step(() => Shot(Directions[turn] + "-day-detail"));
            Step(() => ReadPair(c, turn, true));
        }

        Step(() =>
        {
            ArrangeLayout(c, 0, true);
            SetHour(c.Map, 0);
        });
        Step(() => Shot("north-night-gravel"));
        Step(() => ChangeBelow(c, detail));
        Step(() => Shot("north-night-detail"));
        Step(() => ReadPair(c, 0, true, night: true));

        Step(() =>
        {
            ArrangeLayout(c, 0, true);
            SetHour(c.Map, 12);
            ABStacked.DropShadow = false;
        });
        Step(() => Shot("north-day-no-drop-shadow"));
        Step(() =>
        {
            ABStacked.DropShadow = true;
            var bands = ABBands.CompOf(c.Map);
            IntVec3 below = bands.Translate(Centre, bands.surfaceBand);
            c.Map.fogGrid.Refog(CellRect.CenteredOn(below, 1));
            c.Check("the fog control covers the lower floor only", below.Fogged(c.Map) && !Centre.Fogged(c.Map));
        });
        Step(() => Shot("north-day-lower-fog"));
        Step(() =>
        {
            c.Map.fogGrid.Refog(CellRect.SingleCell(Centre));
            if (!CaptureOnly(c))
                c.Check("a fogged wall has no clear sectors", ReadSectors(c.Map) == 0);
        });

        // A nearby drop keeps the compositor active for the all-land control.
        Step(() =>
        {
            ArrangeLayout(c, 0, false);
            SetHour(c.Map, 12);
        });
        Step(() => Shot("land-day-gravel"));
        Step(() => ChangeBelow(c, detail));
        Step(() => Shot("land-day-detail"));
        Step(() => ReadPair(c, 0, false));
    }

    private void SetHour(Map map, int hour)
    {
        Find.TickManager.gameStartAbsTick += hour * GenDate.TicksPerHour - GenLocalDate.DayTick(map);
        fixedTick = Find.TickManager.TicksAbs;
    }

    protected override void EachFrame(Context c)
    {
        if (fixedTick != 0)
            Find.TickManager.gameStartAbsTick += fixedTick - Find.TickManager.TicksAbs;
    }

    private void ArrangeLayout(Context c, int turn, bool drop)
    {
        Map map = c.Map;
        var bands = ABBands.CompOf(map);
        var sync = AccessTools.Field(typeof(ABSkySync), "Suspended");
        object before = sync.GetValue(null);
        sync.SetValue(null, true);
        try
        {
            foreach (IntVec3 upper in CellRect.CenteredOn(Centre, 4))
            {
                IntVec3 below = bands.Translate(upper, bands.surfaceBand);
                foreach (IntVec3 cell in new[] { upper, below })
                {
                    foreach (Thing thing in cell.GetThingList(map).ToArray())
                        thing.Destroy();
                    map.roofGrid.SetRoof(cell, null);
                    map.fogGrid.Unfog(cell);
                }
                map.terrainGrid.SetTerrain(upper, ledge);
                map.terrainGrid.SetTerrain(below, gravel);
            }
            foreach (var offset in new[] { IntVec3.Zero, IntVec3.South, IntVec3.East })
            {
                var cell = Centre + Rotate(offset, turn);
                map.terrainGrid.SetTerrain(cell, top);
                GenSpawn.Spawn(slate, cell, map);
            }
            for (int x = -2; x <= 2; x++)
            {
                for (int z = drop ? 1 : 2; z <= 4; z++)
                    map.terrainGrid.SetTerrain(Centre + Rotate(new IntVec3(x, 0, z), turn), air);
            }
        }
        finally
        {
            sync.SetValue(null, before);
        }

        map.mapDrawer.RegenerateEverythingNow();
        ((UIRoot_Play)Find.UIRoot).screenshotMode.Active = true;
        IntVec3 opening = Centre + Rotate(IntVec3.North, turn);
        IntVec3 land = Centre + Rotate(IntVec3.West, turn);
        c.Check("wall, opening and ledge match the fixture", Centre.GetEdifice(map)?.def == slate
            && ABBands.SeesThrough(map.terrainGrid.TerrainAt(opening)) == drop
            && map.terrainGrid.TerrainAt(land) == ledge
            && !opening.Fogged(map) && !bands.Translate(opening, bands.surfaceBand).Fogged(map),
            new { turn, drop, centre = Centre.ToString(), opening = opening.ToString(), land = land.ToString() });

        if (!CaptureOnly(c))
        {
            int rotated = 0b00011100 << (turn * 2);
            byte expected = drop ? (byte)(rotated | (rotated >> 8)) : (byte)0;
            byte actual = ReadSectors(map);
            c.Check("corner sectors split the opening from the ledge", actual == expected, new { turn, drop, expected, actual });

            int upperBand = bands.BandOf(Centre);
            int reached = ABStackedReach.Compute(map, bands, upperBand, CellRect.SingleCell(Centre));
            c.Check("reach seeds a clipped wall corner only when it has an opening",
                reached == (drop ? bands.surfaceBand : upperBand), new { turn, drop, reached });
        }
    }

    private static byte ReadSectors(Map map)
    {
        var classify = AccessTools.Method(typeof(SectionLayer_ABRockRootFill), "ClearedSectors");
        return (byte)classify.Invoke(null, new object[] { map, ABBands.CompOf(map), Centre });
    }

    private void ChangeBelow(Context c, TerrainDef terrain)
    {
        var bands = ABBands.CompOf(c.Map);
        c.Map.terrainGrid.SetTerrain(bands.Translate(Centre, bands.surfaceBand), terrain);
    }

    private static IntVec3 Rotate(IntVec3 offset, int turn)
    {
        for (int i = 0; i < turn; i++)
            offset = new IntVec3(offset.z, 0, -offset.x);
        return offset;
    }

    private void ReadPair(Context c, int turn, bool drop, bool night = false)
    {
        string prefix = (drop ? Directions[turn] : "land") + (night ? "-night-" : "-day-");
        var a = new Texture2D(2, 2);
        var b = new Texture2D(2, 2);
        try
        {
            if (!File.Exists(ShotPath(prefix + "gravel")) || !File.Exists(ShotPath(prefix + "detail"))
                || !a.LoadImage(File.ReadAllBytes(ShotPath(prefix + "gravel")))
                || !b.LoadImage(File.ReadAllBytes(ShotPath(prefix + "detail"))))
                return;

            var view = Find.Camera;
            Vector3 lo = view.WorldToScreenPoint(Centre.ToVector3());
            Vector3 hi = view.WorldToScreenPoint(Centre.ToVector3() + new Vector3(1f, 0f, 1f));
            float threshold = night ? 1.5f : 3f;
            float minSquared = threshold * threshold / (255f * 255f);
            int changedDrop = 0, changedLand = 0, changedOther = 0;
            for (int y = Mathf.CeilToInt(lo.y); y < hi.y; y++)
            {
                for (int x = Mathf.CeilToInt(lo.x); x < hi.x; x++)
                {
                    Vector3 delta = (Vector4)(a.GetPixel(x, y) - b.GetPixel(x, y));
                    if (delta.sqrMagnitude < minSquared)
                        continue;
                    float dx = (x + .5f - lo.x) / (hi.x - lo.x) - .5f;
                    float dz = (y + .5f - lo.y) / (hi.y - lo.y) - .5f;
                    for (int i = 0; i < turn; i++)
                        (dx, dz) = (-dz, dx);
                    if (dz > Mathf.Abs(dx) + .025f)
                        changedDrop++;
                    else if (-dx > Mathf.Abs(dz) + .025f)
                        changedLand++;
                    else
                        changedOther++;
                }
            }

            if (night)
                nightExposed = changedDrop > 2 && changedLand == 0;
            else if (drop)
                exposed[turn] = changedDrop > 2 && changedLand == 0;
            else
                sameFloorUnchanged = changedDrop + changedLand + changedOther == 0;

            c.Event("rock-corner-pixels", new
            {
                turn, drop, night, changedDrop, changedLand, changedOther,
                x0 = lo.x, y0 = lo.y, x1 = hi.x, y1 = hi.y, imageWidth = a.width, imageHeight = a.height
            });
        }
        finally
        {
            UnityEngine.Object.Destroy(a);
            UnityEngine.Object.Destroy(b);
        }
    }

    protected override void Verify(Context c)
    {
        if (!CaptureOnly(c))
        {
            for (int turn = 0; turn < Directions.Length; turn++)
                c.Check(Directions[turn] + " drop-facing pixels reveal lower detail while the ledge stays unchanged", exposed[turn]);
            c.Check("visible drop-facing pixels reveal lower detail at night", nightExposed);
            c.Check("the all-land wall is unaffected by changing the lower floor", sameFloorUnchanged);
        }
    }

    public override void AfterReload(Context c)
    {
        Map map = c.Map;
        var bands = ABBands.CompOf(map);
        c.Check("the final control layout and lower detail survive reload", Centre.GetEdifice(map)?.def == slate
            && map.terrainGrid.TerrainAt(Centre) == top
            && map.terrainGrid.TerrainAt(Centre + IntVec3.North) == ledge
            && map.terrainGrid.TerrainAt(bands.Translate(Centre, bands.surfaceBand)) == detail);
    }

    public override void Teardown(Context c)
    {
        ABMod.Settings.cacheLowerFloors = oldCache;
        ABMod.Settings.depthFalloff = oldDim;
        ABStacked.DropShadow = oldDropShadow;
        ABMod.Settings.depthFalloffPerLevel = oldFalloff;
        Find.TickManager.gameStartAbsTick = oldStart;
        Find.CameraDriver.config.sizeRange = oldZoom;
        ((UIRoot_Play)Find.UIRoot).screenshotMode.Active = oldScreenshotMode;
        base.Teardown(c);
    }
}
