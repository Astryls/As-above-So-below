using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using RimWorld;
using Rwtf;
using Verse;

// Build with WorkshopParity.cs and load Smarter Construction.
public sealed class SmarterConstructionPocket : Rwtf.Scenario
{
    public override string Id => "aasb.stair-pocket";
    public override string Intent => "Only offer an enclosed construction spot when the stair can be reached after building.";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "dhultgren.smarterconstruction" };
    public override FixtureProvider Fixture => new WorkshopParityFixture("AB2_StairsUp");

    private static readonly IntVec3 Inside = new(62, 0, 30);
    private static readonly IntVec3 Outside = new(60, 0, 30);
    private Thing divider;
    private Thing target;
    private int frame;
    private bool blockedSafe, openSafe;

    public override void Setup(Context c)
    {
        var wall = c.Def<ThingDef>("Wall");
        var gap = new IntVec3(61, 0, 30);
        foreach (var cell in new CellRect(61, 28, 6, 6))
        {
            if (cell == gap || (cell.x != 61 && cell.x != 63 && cell.x != 66 && cell.z != 28 && cell.z != 33))
                continue;
            var piece = GenSpawn.Spawn(ThingMaker.MakeThing(wall, ThingDefOf.Steel), cell, c.Map);
            piece.SetFaction(Faction.OfPlayer);
            if (cell == new IntVec3(63, 0, 30))
                divider = piece;
        }
        target = GenConstruct.PlaceBlueprintForBuild(wall, gap, c.Map, Rot4.North, Faction.OfPlayer, ThingDefOf.Steel);
        Find.CameraDriver.SetRootPosAndSize(Inside.ToVector3Shifted(), 9f);
    }

    private bool IsSafe(Context c, string stage)
    {
        var method = AccessTools.Method(AccessTools.TypeByName("SmarterConstruction.Core.ClosedRegionDetector"),
            "FindSafeConstructionSpots", new[] { typeof(Thing) });
        var spots = (HashSet<IntVec3>)method.Invoke(null, new object[] { target });
        c.Check(stage + " outside remains safe", spots.Contains(Outside));
        c.Event("stair-pocket", new { stage, insideSafe = spots.Contains(Inside), outsideSafe = spots.Contains(Outside) });
        if (Environment.GetEnvironmentVariable("RWTF_RENDERED") == "1")
            UnityEngine.ScreenCapture.CaptureScreenshot(Path.Combine(c.Output, stage + ".png"));
        return spots.Contains(Inside);
    }

    public override bool AdvanceNative(Context c)
    {
        switch (++frame)
        {
            case 30: blockedSafe = IsSafe(c, "blocked"); break;
            case 50: divider.Destroy(); break;
            case 80: openSafe = IsSafe(c, "accessible"); break;
        }
        return frame >= 100;
    }

    public override void Assert(Context c)
    {
        c.Check("divider prevents escape", !blockedSafe);
        c.Check("same stair accessible through gap", openSafe);
    }
}
