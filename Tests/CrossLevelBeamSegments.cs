using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Rwtf;
using UnityEngine;
using Verse;

// An instant vanilla beam (the beam repeater) drawn across floors. Build with
// Tests/CrossLevelFire3.cs (ThreeLevelFixture), Tests/CrossLevelFireShow.cs and
// Tests/CrossLevelFire.cs (VRec, used by the three-level scenario in the same adapter).
//
// Uses the three-level layout from CrossLevelFire3.cs: open air at band-local 2..21 on
// bands 1 and 2 (band 1 is solid at x 100..110), band 2's floor strip at local 22..25.
// A shot from the strip (local 22) to the ground (local 6) crosses band 2's floor at
// local 18.5 and band 1's at local 10.5.
//
// Every beam mote MoteMaker.MakeInteractionOverlay makes is recorded with its two
// endpoints. Each case checks the ordered visuals: one per floor the beam crossed, each
// inside its own floor, joined end to start one storey apart, none empty, the start offset
// applied once at the muzzle, the last ending where the beam's single impact landed.
// Under --rendered the shots are photographed on each floor.
public sealed class CrossLevelBeamSegmentsScenario : Rwtf.Scenario
{
    private const int Slot = ThreeLevel.Slot;
    private const int BandHeight = 62;
    private const float StartOffset = 0.5f;

    private static readonly IntVec3 DownShooterCell = new IntVec3(40, 0, 2 * Slot + 22);
    private static readonly IntVec3 DownTargetCell = new IntVec3(40, 0, 6);
    private static readonly IntVec3 UpShooterCell = new IntVec3(30, 0, 6);
    private static readonly IntVec3 UpTargetCell = new IntVec3(30, 0, 2 * Slot + 22);
    private static readonly IntVec3 SolidShooterCell = new IntVec3(104, 0, 2 * Slot + 22);
    private static readonly IntVec3 SolidTargetCell = new IntVec3(104, 0, 6);
    private static readonly IntVec3 WallShooterCell = new IntVec3(85, 0, 2 * Slot + 22);
    private static readonly IntVec3 WallTargetCell = new IntVec3(85, 0, 6);
    private static readonly IntVec3 WallCell = new IntVec3(85, 0, Slot + 14);
    private static readonly IntVec3 MissShooterCell = new IntVec3(20, 0, 2 * Slot + 22);
    private static readonly IntVec3 MissTargetCell = new IntVec3(20, 0, 6);
    private static readonly IntVec3 MissCell = new IntVec3(23, 0, 4);
    private static readonly IntVec3 SameShooterCell = new IntVec3(150, 0, 2 * Slot + 22);
    private static readonly IntVec3 SameTargetCell = new IntVec3(154, 0, 2 * Slot + 24);
    private static readonly IntVec3 CastShooterCell = new IntVec3(10, 0, 2 * Slot + 22);
    private static readonly IntVec3 CastTargetCell = new IntVec3(10, 0, 6);

    private readonly Dictionary<string, Pawn> pawns = new Dictionary<string, Pawn>();
    private readonly List<Func<Context, bool>> steps = new List<Func<Context, bool>>();
    private readonly List<Mote> spawned = new List<Mote>();
    private int stepIndex;
    private bool done, built;

    public override string Id => "aasb.cross-level-beam-segments";
    public override string Intent => "An instant vanilla beam draws one visual per floor it crosses, joined at each crossing, with one impact";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "ludeon.rimworld.odyssey" };
    public override string[] RequiredDefs => new[] { "Gun_BeamRepeater", "Bullet_BeamRepeater", "Mote_BeamRepeaterLaser" };
    public override FixtureProvider Fixture => new ThreeLevelFixture();

    public override void Setup(Context c)
    {
        ThreeLevel.Layout(c);
        Pawn Shooter(string name, IntVec3 at)
        {
            var p = CrossLevelFireShow.SpawnClean(c, name, at);
            ThreeLevel.MakeShooter(c, p, "Gun_BeamRepeater");
            return pawns[name] = p;
        }
        Pawn Target(string name, IntVec3 at)
        {
            var p = CrossLevelFireShow.SpawnClean(c, name, at);
            p.drafter.Drafted = true;
            return pawns[name] = p;
        }
        Shooter("down-shooter", DownShooterCell);
        Target("down-target", DownTargetCell);
        Shooter("up-shooter", UpShooterCell);
        Target("up-target", UpTargetCell);
        Shooter("solid-shooter", SolidShooterCell);
        Target("solid-target", SolidTargetCell);
        Shooter("wall-shooter", WallShooterCell);
        Target("wall-target", WallTargetCell);
        Shooter("miss-shooter", MissShooterCell);
        Target("miss-target", MissTargetCell);
        Shooter("same-shooter", SameShooterCell);
        Target("same-target", SameTargetCell);
        Shooter("cast-shooter", CastShooterCell);
        Target("cast-target", CastTargetCell);
        // The wall stands on a floor tile between band 1's two crossings.
        c.Map.terrainGrid.SetTerrain(WallCell, c.Def<TerrainDef>("AB_RoofSurface"));
        GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), WallCell, c.Map);
        c.Map.regionAndRoomUpdater.RebuildAllRegionsAndRooms();
        BeamRec.Install();
        CrossLevelFireShow.Daylight(true);
        c.Check("the layout is open air under the beams and solid at x 100..110 on band 1",
            c.Map.terrainGrid.TerrainAt(new IntVec3(40, 0, Slot + 10)).defName == "AB_OpenAir"
            && c.Map.terrainGrid.TerrainAt(new IntVec3(40, 0, 2 * Slot + 18)).defName == "AB_OpenAir"
            && c.Map.terrainGrid.TerrainAt(new IntVec3(104, 0, Slot + 10)).defName == "AB_RoofSurface"
            && WallCell.GetEdifice(c.Map)?.def == ThingDefOf.Wall);
    }

    public override bool AdvanceNative(Context c)
    {
        if (done)
            return true;
        if (!built)
        {
            built = true;
            var closed = CrossLevelFireShow.CloseDialogs(always: true);
            c.Check("no force-pausing dialog is left open", !Find.WindowStack.Windows.Any(w => w.forcePause), new { closed });
            BuildSteps();
            return false;
        }
        while (stepIndex < steps.Count)
        {
            if (!steps[stepIndex](c))
                return false;
            stepIndex++;
        }
        done = true;
        return true;
    }

    private static Vector2 Center(IntVec3 cell) => new Vector2(cell.x + 0.5f, cell.z + 0.5f);

    private static int BandOf(Vector3 p) => Mathf.FloorToInt(p.z) / Slot;

    private static bool InFloor(Vector3 p, int band)
    {
        int z = Mathf.FloorToInt(p.z);
        return z / Slot == band && z % Slot < BandHeight;
    }

    /// <summary>Launch a beam the way a verb does, without its hit roll.</summary>
    private Shot Launch(Context c, string shooter, LocalTargetInfo used, LocalTargetInfo intended,
        ProjectileHitFlags flags = ProjectileHitFlags.All)
    {
        Pawn p = pawns[shooter];
        var shot = new Shot { muzzle = p.DrawPos };
        BeamRec.Begin();
        try
        {
            var beam = (Projectile)GenSpawn.Spawn(c.Def<ThingDef>("Bullet_BeamRepeater"), p.Position, c.Map);
            shot.beam = beam;
            beam.Launch(p, p.DrawPos, used, intended, flags, false, p.equipment.Primary);
        }
        finally
        {
            BeamRec.End(shot);
        }
        spawned.AddRange(shot.visuals.Select(v => v.mote).Where(m => m != null));
        return shot;
    }

    private Shot Cast(string shooter, Pawn target)
    {
        var shot = new Shot();
        BeamRec.Begin();
        try
        {
            shot.fired = CrossLevelFireShow.CastShot(pawns[shooter].equipment.PrimaryEq.PrimaryVerb, target);
        }
        finally
        {
            BeamRec.End(shot);
        }
        spawned.AddRange(shot.visuals.Select(v => v.mote).Where(m => m != null));
        return shot;
    }

    /// <summary>The checks every cross-floor case shares.</summary>
    private void CheckSegments(Context c, string name, Shot shot, int[] bands, Vector3? muzzle,
        Vector2? end = null, IntVec3? impactCell = null)
    {
        var v = shot.visuals;
        var detail = shot.Describe();
        c.Check(name + ": one visual per floor crossed, in order, each inside its own floor",
            v.Count == bands.Length && v.Select((s, i) => InFloor(s.start, bands[i]) && InFloor(s.end, bands[i])).All(x => x),
            detail);
        c.Check(name + ": no empty visual", v.All(s => (s.end - s.start).Yto0().magnitude > 0.05f), detail);
        bool joined = true;
        for (int i = 1; i < v.Count && i < bands.Length; i++)
        {
            float rise = (bands[i] - bands[i - 1]) * Slot;
            joined &= Mathf.Abs(v[i].start.x - v[i - 1].end.x) < 0.002f
                && Mathf.Abs(v[i].start.z - v[i - 1].end.z - rise) < 0.002f;
        }
        c.Check(name + ": each visual starts where the previous one met its floor, one storey away", joined, detail);
        if (muzzle is Vector3 m && v.Count > 0)
        {
            Vector3 dir = (v[0].end - m).Yto0().normalized;
            Vector3 expected = m.Yto0() + dir * StartOffset;
            c.Check(name + ": the first visual starts the beam's start offset from the muzzle, and only it is offset",
                (v[0].start.Yto0() - expected).magnitude < 0.002f, new { muzzle = m.ToString("F3"), expected = expected.ToString("F3"), detail });
        }
        var impacts = BeamRec.ImpactsOf(shot.beam);
        Vector3 dest = shot.destination;
        c.Check(name + ": the beam impacts once, where its last visual ends",
            impacts.Count == 1 && v.Count > 0 && (v[v.Count - 1].end.Yto0() - dest.Yto0()).magnitude < 0.002f
            && v[v.Count - 1].endCell == impacts[0].cell && BandOf(dest) == bands[bands.Length - 1],
            new { impacts = impacts.Select(i => i.cell + " " + i.hit).ToArray(), destination = dest.ToString("F3"), detail });
        if (end is Vector2 e)
            c.Check(name + ": the last visual ends at " + e.ToString("F2"),
                v.Count > 0 && new Vector2(v[v.Count - 1].end.x - e.x, v[v.Count - 1].end.z - e.y).magnitude < 0.002f, detail);
        if (impactCell is IntVec3 cell)
            c.Check(name + ": the impact lands in " + cell, impacts.Count == 1 && impacts[0].cell == cell,
                new { impacts = impacts.Select(i => i.cell.ToString()).ToArray() });
        c.Event("beam-segments", new { name, detail });
    }

    private void BuildSteps()
    {
        steps.Add(c =>
        {
            var shot = Launch(c, "down-shooter", pawns["down-target"], pawns["down-target"]);
            CheckSegments(c, "down two floors", shot, new[] { 2, 1, 0 }, shot.muzzle,
                new Vector2(40.5f, 6.5f), DownTargetCell);
            c.Check("down two floors: the beam hits its target", BeamRec.ImpactsOf(shot.beam).FirstOrDefault().hit == pawns["down-target"]);
            return true;
        });
        steps.Add(c =>
        {
            var shot = Launch(c, "up-shooter", pawns["up-target"], pawns["up-target"]);
            CheckSegments(c, "up two floors", shot, new[] { 0, 1, 2 }, shot.muzzle,
                new Vector2(30.5f, 2 * Slot + 22.5f), UpTargetCell);
            return true;
        });
        steps.Add(c =>
        {
            int before = pawns["solid-target"].health.hediffSet.hediffs.Count;
            var shot = Launch(c, "solid-shooter", pawns["solid-target"], pawns["solid-target"]);
            CheckSegments(c, "closed middle floor", shot, new[] { 2, 1 }, shot.muzzle,
                new Vector2(104.5f, Slot + 10.5f), new IntVec3(104, 0, Slot + 10));
            c.Check("closed middle floor: nothing is drawn or hit below it",
                shot.visuals.All(s => BandOf(s.start) > 0) && pawns["solid-target"].health.hediffSet.hediffs.Count == before);
            return true;
        });
        steps.Add(c =>
        {
            int before = pawns["wall-target"].health.hediffSet.hediffs.Count;
            var shot = Launch(c, "wall-shooter", pawns["wall-target"], pawns["wall-target"]);
            CheckSegments(c, "wall on the middle floor", shot, new[] { 2, 1 }, shot.muzzle,
                Center(WallCell), WallCell);
            c.Check("wall on the middle floor: the target below is not hit",
                pawns["wall-target"].health.hediffSet.hediffs.Count == before);
            return true;
        });
        steps.Add(c =>
        {
            int before = pawns["miss-target"].health.hediffSet.hediffs.Count;
            var shot = Launch(c, "miss-shooter", MissCell, pawns["miss-target"], ProjectileHitFlags.NonTargetWorld);
            CheckSegments(c, "miss to the ground", shot, new[] { 2, 1, 0 }, shot.muzzle,
                Center(MissCell), MissCell);
            c.Check("miss to the ground: the intended target is not hit",
                pawns["miss-target"].health.hediffSet.hediffs.Count == before);
            return true;
        });
        steps.Add(c =>
        {
            var shot = Launch(c, "same-shooter", pawns["same-target"], pawns["same-target"]);
            var v = shot.visuals;
            var impacts = BeamRec.ImpactsOf(shot.beam);
            c.Check("same floor: vanilla draws one visual from the shooter to the target and impacts once",
                v.Count == 1 && v[0].a.Thing == pawns["same-shooter"] && v[0].b.Thing == pawns["same-target"]
                && v[0].offsetB == Vector3.zero && Mathf.Abs(v[0].offsetA.magnitude - StartOffset) < 0.002f
                && impacts.Count == 1 && impacts[0].hit == pawns["same-target"],
                new { detail = shot.Describe(), impacts = impacts.Select(i => i.cell + " " + i.hit).ToArray() });
            return true;
        });
        steps.Add(c =>
        {
            var shot = Cast("cast-shooter", pawns["cast-target"]);
            var impacts = BeamRec.ImpactsOf(shot.beam);
            int last = impacts.Count == 1 ? BandOf(impacts[0].cell.ToVector3Shifted()) : -1;
            c.Check("real cast: the verb fires one beam", shot.fired && shot.beam != null, shot.Describe());
            if (last == 0)
                CheckSegments(c, "real cast", shot, new[] { 2, 1, 0 }, null);
            else
                c.Check("real cast: the beam reaches the ground", false, new { last, detail = shot.Describe() });
            return true;
        });
        int waitUntil = -1;
        steps.Add(c =>
        {
            if (waitUntil < 0)
                waitUntil = Find.TickManager.TicksGame + 90;
            if (Find.TickManager.TicksGame < waitUntil)
                return false;
            c.Check("every beam visual is gone after 90 ticks", spawned.Count > 0 && spawned.All(m => !m.Spawned),
                new { count = spawned.Count, lingering = spawned.Count(m => m.Spawned) });
            return true;
        });
        ShowSteps();
    }

    // Photographs (--rendered): a beam held on screen while the view switches floors. Its
    // motes' spawn tick is renewed every frame (a test-only intervention) so they stay solid.
    private void ShowSteps()
    {
        Show("down", "down-shooter", "down-target", DownShooterCell, DownTargetCell);
        Show("closed", "solid-shooter", "solid-target", SolidShooterCell, SolidTargetCell);
    }

    private void Show(string name, string shooter, string target, IntVec3 from, IntVec3 to)
    {
        Shot shot = null;
        int stage = 0, wait = 0;
        steps.Add(c =>
        {
            if (!CrossLevelFireShow.Enabled)
                return true;
            if (shot != null)
                foreach (var s in shot.visuals)
                    if (s.mote != null && s.mote.Spawned)
                        s.mote.spawnTick = Find.TickManager.TicksGame - 6;
            switch (stage)
            {
                case 0:
                    shot = Launch(c, shooter, pawns[target], pawns[target]);
                    c.Event("beam-show", new { name, detail = shot.Describe() });
                    stage = 1;
                    return false;
                case 1:
                case 3:
                case 5:
                    int band = 2 - (stage - 1) / 2;
                    CrossLevelFireShow.ViewLevel(c.Map, band);
                    Find.CameraDriver.SetRootPosAndSize(new Vector3(from.x + 0.5f, 0f, band * Slot + 14f), 11f);
                    wait = 20;
                    stage++;
                    return false;
                case 2:
                case 4:
                case 6:
                    if (--wait > 0)
                        return false;
                    int viewed = 2 - (stage - 2) / 2;
                    var marks = new List<object>();
                    foreach (var s in shot.visuals)
                    {
                        float shift = (viewed - BandOf(s.start)) * Slot;
                        marks.Add("visual start (band " + BandOf(s.start) + ")");
                        marks.Add(s.start + new Vector3(0f, 0f, shift));
                        marks.Add("visual end (band " + BandOf(s.end) + ")");
                        marks.Add(s.end + new Vector3(0f, 0f, shift));
                    }
                    CrossLevelFireShow.Capture(c, "beam-" + name + "-viewing-band" + viewed, marks.ToArray());
                    c.Check(name + " photograph on band " + viewed + ": every visual is still spawned",
                        shot.visuals.All(s => s.mote != null && s.mote.Spawned));
                    stage++;
                    return false;
                default:
                    foreach (var s in shot.visuals)
                        if (s.mote != null && s.mote.Spawned)
                            s.mote.Destroy();
                    return true;
            }
        });
    }

    public override void Assert(Context c) => c.Check("the beam segment checks ran", done);

    public override void AfterReload(Context c)
    {
        c.Check("after reload the beam shooters still hold beam repeaters",
            c.Subject<Pawn>("down-shooter").equipment.Primary?.def.defName == "Gun_BeamRepeater");
    }

    public override void Teardown(Context c)
    {
        CrossLevelFireShow.Daylight(false);
        BeamRec.Uninstall();
    }

    public sealed class Visual
    {
        public TargetInfo a, b;
        public Vector3 offsetA, offsetB, start, end;
        public IntVec3 endCell;
        public Mote mote;

        public override string ToString() => start.ToString("F3") + " -> " + end.ToString("F3")
            + " [" + a.Cell + " .. " + b.Cell + "]";
    }

    public sealed class Shot
    {
        public Projectile beam;
        public Vector3 muzzle, destination;
        public bool fired;
        public readonly List<Visual> visuals = new List<Visual>();

        public object Describe() => new
        {
            beam = beam?.ThingID,
            destination = destination.ToString("F3"),
            visuals = visuals.Select(v => v.ToString()).ToArray()
        };
    }

    public struct Impact
    {
        public IntVec3 cell;
        public Thing hit;
    }

    /// <summary>Records the beam visuals and impacts made while a shot is being recorded.</summary>
    public static class BeamRec
    {
        private static Harmony harmony;
        private static Shot current;
        private static readonly List<Visual> visuals = new List<Visual>();
        private static readonly List<Projectile> beams = new List<Projectile>();
        private static readonly Dictionary<Projectile, Vector3> destinations = new Dictionary<Projectile, Vector3>();
        private static readonly Dictionary<Projectile, List<Impact>> impacts = new Dictionary<Projectile, List<Impact>>();
        private static bool recording;

        private static readonly AccessTools.FieldRef<Projectile, Vector3> DestinationRef =
            AccessTools.FieldRefAccess<Projectile, Vector3>("destination");

        public static void Install()
        {
            if (harmony != null)
                return;
            harmony = new Harmony("aasb.test.cross-level-beam-segments");
            harmony.Patch(AccessTools.Method(typeof(MoteMaker), nameof(MoteMaker.MakeInteractionOverlay),
                new[] { typeof(ThingDef), typeof(TargetInfo), typeof(TargetInfo), typeof(Vector3), typeof(Vector3) }),
                postfix: new HarmonyMethod(typeof(BeamRec), nameof(Overlay)));
            harmony.Patch(AccessTools.Method(typeof(Projectile), nameof(Projectile.Launch), new[]
            {
                typeof(Thing), typeof(Vector3), typeof(LocalTargetInfo), typeof(LocalTargetInfo),
                typeof(ProjectileHitFlags), typeof(bool), typeof(Thing), typeof(ThingDef)
            }), postfix: new HarmonyMethod(typeof(BeamRec), nameof(Launched)) { priority = Priority.Last });
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Projectile), "Impact"),
                prefix: new HarmonyMethod(typeof(BeamRec), nameof(Impacted)));
        }

        public static void Uninstall()
        {
            harmony?.UnpatchAll(harmony.Id);
            harmony = null;
        }

        public static void Begin()
        {
            visuals.Clear();
            beams.Clear();
            recording = true;
        }

        public static void End(Shot shot)
        {
            recording = false;
            shot.visuals.AddRange(visuals);
            shot.beam = shot.beam ?? beams.FirstOrDefault();
            if (shot.beam != null && destinations.TryGetValue(shot.beam, out var d))
                shot.destination = d;
            visuals.Clear();
            beams.Clear();
        }

        public static List<Impact> ImpactsOf(Projectile p) =>
            p != null && impacts.TryGetValue(p, out var list) ? list : new List<Impact>();

        private static Vector3 Point(TargetInfo t, Vector3 offset) =>
            (t.HasThing ? t.Thing.DrawPos.Yto0() : t.Cell.ToVector3Shifted().Yto0()) + offset.Yto0();

        private static void Overlay(ThingDef moteDef, TargetInfo A, TargetInfo B, Vector3 offsetA, Vector3 offsetB,
            MoteDualAttached __result)
        {
            if (!recording || moteDef?.defName != "Mote_BeamRepeaterLaser")
                return;
            visuals.Add(new Visual
            {
                a = A, b = B, offsetA = offsetA, offsetB = offsetB,
                start = Point(A, offsetA), end = Point(B, offsetB),
                endCell = B.Cell, mote = __result
            });
        }

        private static void Launched(Projectile __instance)
        {
            if (!recording || !(__instance is Beam))
                return;
            beams.Add(__instance);
            destinations[__instance] = DestinationRef(__instance);
        }

        private static void Impacted(Projectile __instance, Thing hitThing)
        {
            if (!(__instance is Beam) || !destinations.ContainsKey(__instance))
                return;
            if (!impacts.TryGetValue(__instance, out var list))
                impacts[__instance] = list = new List<Impact>();
            list.Add(new Impact { cell = __instance.Position, hit = hitThing });
        }
    }
}
