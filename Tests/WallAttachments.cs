using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using Rwtf;
using UnityEngine;
using Verse;

// Issue #396: a wall attachment hangs on the outer face of an upper wall, over the open tile beside it.
// Build it together with Tests/OrbitTiles.cs (the map, the plots and the helpers). Needs Odyssey for the oxygen pump.
//
//   aasb.wall-attachments.ground / .orbit    A colonist delivers steel for one wall lamp and installs another. Attachments keep
//                                            their tile as blueprint, frame, finished building and after a reload. Power, the
//                                            wall's removal, and what still falls.
//   aasb.wall-attachments.film               --rendered only, on the ground: a colonist installs the lamp, saved as frames.
//
// Colonists can't finish a new attachment here, in vanilla's own Space either: JobDriver_ConstructFinishFrame sends them onto
// the attachment's tile, which is impassable. Installing one only needs a walkable tile beside it.
public abstract class WallAttachments : OrbitTiles
{
    protected static readonly IntVec3 Lit = new(5, 0, 1);
    protected ThingDef Lamp => c.Def<ThingDef>("WallLamp");

    public override void Setup(Context ctx)
    {
        Bind(ctx);
        ClearPlots();
        // A geyser's steam would cover the pictures.
        foreach (var t in map.listerThings.ThingsOfDef(ThingDefOf.SteamGeyser).ToList()) t.DeSpawn();
        // Ground floor: a 5x5 room. Its roof reaches two tiles past the walls, so nothing stands under the upper floor's edge.
        foreach (var x in CellRect.CenteredOn(At(0, 0), 2).EdgeCells) Build(ThingDefOf.Wall, x);
        foreach (var x in CellRect.CenteredOn(At(0, 0), 4).Cells) Roof(x, RoofDefOf.RoofConstructed);
        // A ledge north of the lamp: vanilla lets a colonist reach it from beside it, not diagonally past the wall.
        for (int z = 2; z <= 4; z++) Roof(At(5, z), RoofDefOf.RoofConstructed);
        // Upstairs: a wall along the east edge with open tiles beside it.
        for (int z = -3; z <= 1; z++) Build(ThingDefOf.Wall, At(4, z, 1));
    }

    protected Pawn Builder(IntVec3 x)
    {
        Pawn p;
        do p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
        while (p.WorkTypeIsDisabled(WorkTypeDefOf.Construction));
        p.workSettings.EnableAndInitialize();
        foreach (var d in DefDatabase<WorkTypeDef>.AllDefs) if (!p.WorkTypeIsDisabled(d)) p.workSettings.SetPriority(d, d == WorkTypeDefOf.Construction ? 3 : 0);
        p.skills.GetSkill(SkillDefOf.Construction).Level = 20;
        GenSpawn.Spawn(p, x, map);
        if (Orbit) foreach (var d in new[] { "Apparel_Vacsuit", "Apparel_VacsuitHelmet" })
            p.apparel.Wear((Apparel)ThingMaker.MakeThing(c.Def<ThingDef>(d)), false);
        return p;
    }

    // An uninstalled lamp upstairs, and a plan to install it on the outer face.
    protected Thing PlanInstall(IntVec3 at)
    {
        var lamp = ThingMaker.MakeThing(Lamp);
        lamp.SetFactionDirect(Faction.OfPlayer);
        var mini = (MinifiedThing)GenSpawn.Spawn(lamp.MakeMinified(), At(0, 3, 1), map);
        GenConstruct.PlaceBlueprintForInstall(mini, at, map, Rot4.West, Faction.OfPlayer);
        return lamp;
    }

    // Memories of pawns that are gone would warn on saving.
    protected void Dismiss(Pawn p)
    {
        p.Destroy();
        foreach (var x in map.mapPawns.AllPawns) x.needs?.mood?.thoughts.memories.Memories.Clear();
    }

    protected bool Hangs(Thing t, IntVec3 at) => t != null && t.Spawned && t.Position == at && GenConstruct.GetWallAttachedTo(t)?.Position == at + IntVec3.West;
    protected object Where(Thing t) => new { asked = Rel(Shift(mid + Lit, 1)), got = t == null ? "none" : Rel(t.Position), wall = t is { Spawned: true } ? GenConstruct.GetWallAttachedTo(t)?.ToString() : null };
    protected string Rel(IntVec3 x) => (Shift(x, -bands.LevelOf(x)) - mid) + " level " + bands.LevelOf(x);
}

public abstract class WallAttachmentsBuilt : WallAttachments
{
    private static readonly List<(int id, IntVec3 at, IntVec3 wall)> kept = new();

    protected override IEnumerable<bool> Script()
    {
        kept.Clear();
        var at = At(Lit.x, Lit.z, 1);
        c.Check("the tile beside the wall is open", Grid.TerrainAt(at) == Open, See(at));

        // A colonist delivers the steel, which turns the blueprint into a frame.
        var builder = Builder(At(2, 2, 1));
        var steel = ThingMaker.MakeThing(ThingDefOf.Steel);
        steel.stackCount = 15;
        GenSpawn.Spawn(steel, At(1, 3, 1), map);
        GenConstruct.PlaceBlueprintForBuild(Lamp, at, map, Rot4.West, Faction.OfPlayer, null);
        Frame made = null;
        for (int i = 0; i < 1200 && made?.IsCompleted() != true; i++)
        {
            yield return false;
            made = (Frame)map.listerThings.ThingsOfDef(Lamp.frameDef).FirstOrDefault();
        }
        foreach (var w in Ticks(300)) yield return w;
        c.Check("steel delivered: the frame stays on the outer face", made?.IsCompleted() == true && Hangs(made, at), Where(made));
        c.Event("new lamp", new { finished = map.listerThings.ThingsOfDef(Lamp).Any(), made?.workDone, job = builder.CurJobDef?.defName });
        if (made is { Destroyed: false }) made.Destroy();

        // A colonist installs a lamp there.
        var lamp = PlanInstall(at);
        for (int i = 0; i < 1200 && !lamp.Spawned; i++) yield return false;
        c.Check("a colonist installs a wall lamp on the outer face", Hangs(lamp, at), Where(lamp));
        Dismiss(builder);
        if (!Hangs(lamp, at)) yield break;

        // Power: connected, cut and connected again.
        var trader = lamp.TryGetComp<CompPowerTrader>();
        c.Check("no transmitter: the lamp is off", !trader.PowerOn && trader.connectParent == null);
        var battery = (Building)Build(ThingDefOf.Battery, At(-2, 0, 1));
        battery.GetComp<CompPowerBattery>().SetStoredEnergyPct(1f);
        var cable = Enumerable.Range(-2, 6).Select(x => Build(ThingDefOf.PowerConduit, At(x, 1, 1))).ToList();
        for (int i = 0; i < 600 && !trader.PowerOn; i++) yield return false;
        c.Check("a cable by the wall powers it", trader.PowerOn && trader.PowerNet == battery.PowerComp.PowerNet, new { trader.PowerOn });
        foreach (var x in cable) x.Destroy();
        foreach (var w in Ticks(60)) yield return w;
        c.Check("the cable removed: off, and still on its wall", !trader.PowerOn && Hangs(lamp, at), Where(lamp));
        cable = Enumerable.Range(-2, 6).Select(x => Build(ThingDefOf.PowerConduit, At(x, 1, 1))).ToList();
        for (int i = 0; i < 600 && !trader.PowerOn; i++) yield return false;
        c.Check("the cable back: on", trader.PowerOn);

        // Blueprint, frame and building of a powered, an unpowered and a DLC attachment, one and two floors up.
        // The second floor stands on the first floor's roof.
        for (int x = -4; x <= 4; x++) for (int z = -4; z <= 4; z++) Roof(At(x, z, 1), RoofDefOf.RoofConstructed);
        for (int z = -3; z <= 1; z++) Build(ThingDefOf.Wall, At(4, z, 2));
        var defs = new[] { "WallLamp", "TorchWallLamp", "OxygenPump" };
        foreach (int level in new[] { 1, 2 })
            for (int i = 0; i < defs.Length; i++)
            {
                var def = c.Def<ThingDef>(defs[i]);
                var side = At(5, -1 - i, level);
                var allowed = GenConstruct.CanPlaceBlueprintAt(def, side, Rot4.West, map);
                var plan = GenConstruct.PlaceBlueprintForBuild(def, side, map, Rot4.West, Faction.OfPlayer, null);
                bool planned = Hangs(plan, side);
                plan.TryReplaceWithSolidThing(Keeper, out var frame, out _);
                bool framed = Hangs(frame, side);
                ((Frame)frame).CompleteConstruction(Keeper);
                var done = side.GetThingList(map).FirstOrDefault(t => t.def == def);
                c.Check($"{def.defName}, {level} up: blueprint, frame and building stay on the wall", Grid.TerrainAt(side) == Open && allowed.Accepted && planned && framed && Hangs(done, side),
                    new { side = Rel(side), allowed.Accepted, allowed.Reason, planned, framed, frame = Rel(frame.Position) });
                if (done != null) kept.Add((done.thingIDNumber, side, side + IntVec3.West));
            }
        kept.Add((lamp.thingIDNumber, at, at + IntVec3.West));
        foreach (var w in Ticks(60)) yield return w;

        // An attachment goes with its wall.
        var post = Build(ThingDefOf.Wall, At(-4, 0, 1));
        var gone = Build(Lamp, At(-5, 0, 1), Rot4.East);
        c.Check("a lamp on the west face hangs there", gone.Position == At(-5, 0, 1) && GenConstruct.GetWallAttachedTo(gone) == post);
        post.Destroy(DestroyMode.Deconstruct);
        foreach (var w in Ticks(5)) yield return w;
        c.Check("the wall removed: its lamp goes too", !gone.Spawned, new { gone.Spawned, gone.Destroyed });

        // Things that need ground still fall to the ground floor.
        var open = At(9, -6, 1);
        foreach (var (name, make) in new (string, Func<Thing>)[]
        {
            ("an item", () => ThingMaker.MakeThing(ThingDefOf.Steel)), ("a table", () => ThingMaker.MakeThing(c.Def<ThingDef>("Table1x2c"), ThingDefOf.Steel)),
            ("a standing lamp", () => ThingMaker.MakeThing(c.Def<ThingDef>("StandingLamp"))), ("a wall", () => ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel))
        })
        {
            var t = GenSpawn.Spawn(make(), open, map);
            c.Check(name + " spawned over the open tile still falls", t.Position == Shift(open, -1), Rel(t.Position));
            t.Destroy();
        }
    }

    public override void AfterReload(Context ctx)
    {
        base.AfterReload(ctx);
        foreach (var (id, at, wall) in kept)
        {
            var t = at.GetThingList(map).FirstOrDefault(x => x.thingIDNumber == id);
            c.Check($"after loading, {t?.def.defName ?? "the attachment"} at {Rel(at)} is on its wall", t != null && GenConstruct.GetWallAttachedTo(t)?.Position == wall);
        }
    }
}

public sealed class WallAttachmentsGround : WallAttachmentsBuilt
{
    public override string Id => "aasb.wall-attachments.ground";
    protected override string Kind => "ground";
}

public sealed class WallAttachmentsOrbit : WallAttachmentsBuilt
{
    public override string Id => "aasb.wall-attachments.orbit";
}

public sealed class WallAttachmentsFilm : WallAttachments
{
    public override string Id => "aasb.wall-attachments.film";
    protected override string Kind => "ground";

    // Without the fix, vanilla throws here every frame and the filming stops. Count the errors and carry on.
    private static int errors;
    private static Exception Count(Exception __exception)
    {
        if (__exception != null) errors++;
        return null;
    }

    public override void Setup(Context ctx)
    {
        base.Setup(ctx);
        errors = 0;
        new Harmony("aasb.tests.wall-attachments.film").Patch(AccessTools.Method(typeof(PowerConnectionMaker), nameof(PowerConnectionMaker.TryConnectToAnyPowerNet)),
            finalizer: new HarmonyMethod(typeof(WallAttachmentsFilm), nameof(Count)));
    }

    // Dusk: dark enough to see the lamp's light, light enough to see the floors.
    protected override void Prepare(Map map)
    {
        int now = GenTicks.TicksAbs, best = Enumerable.Range(0, 96).OrderBy(q => Mathf.Abs(GenCelestial.CelestialSunGlow(map, now + q * 625) - .35f)).First();
        Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + best * 625);
    }

    protected override IEnumerable<bool> Script()
    {
        Current.Game.CurrentMap = map;
        ((Building)Build(ThingDefOf.Battery, At(-1, -2, 1))).GetComp<CompPowerBattery>().SetStoredEnergyPct(1f);
        for (int x = -1; x <= 3; x++) Build(ThingDefOf.PowerConduit, At(x, -1, 1));
        var at = At(Lit.x, Lit.z, 1);
        var builder = Builder(At(-3, 1, 1));
        var lamp = PlanInstall(at);
        var folder = Path.Combine(c.Output, "film");
        Directory.CreateDirectory(folder);
        int done = -1;
        var log = new List<string>();
        for (int i = 0; i < 1200 && (done < 0 || i < done + 120); i++)
        {
            Look(1);
            if (i >= 40 && i % 2 == 0)
            {
                var name = $"f{i:D4}.png";
                ScreenCapture.CaptureScreenshot(Path.Combine(folder, name));
                log.Add($"{name} {Time.realtimeSinceStartup:F4} {Find.TickManager.TicksGame}");
            }
            yield return false;
            if (lamp.Spawned && done < 0) done = i;
        }
        File.WriteAllLines(Path.Combine(c.Output, "film.txt"), log);
        foreach (int level in new[] { 1, 0 })
        {
            for (int i = 0; i < 50; i++) { Look(level); yield return false; }
            ScreenCapture.CaptureScreenshot(Path.Combine(c.Output, level == 1 ? "upper-floor.png" : "ground-floor.png"));
            for (int i = 0; i < 10; i++) yield return false;
        }
        Find.UIRoot.screenshotMode.Active = false;
        c.Check("the lamp hangs on the upper wall", Hangs(lamp, at), Where(lamp));
        c.Check("no power errors", errors == 0, new { errors });
        Dismiss(builder);
        if (!Hangs(lamp, at)) lamp.Destroy();
    }

    private void Look(int level)
    {
        ABBandView.SetBand(map, bands.surfaceBand + level, false);
        Find.CameraDriver.SetRootPosAndSize(At(3, 0, level).ToVector3Shifted(), 7f);
        Find.UIRoot.screenshotMode.Active = true;
    }

    public override void AfterReload(Context ctx) { }
}
