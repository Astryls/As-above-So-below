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
using Verse.AI.Group;

/// <summary>Roof edges show the real walls of the floor below. Needs StackedFixture (StackedRender.cs).</summary>
public sealed class RoofEdges : Rwtf.Scenario
{
    public override string Id => "aasb.roof-edges";
    public override string Intent => "Roof edges show the floor below's own walls, whatever the light, dim and haze, and leave no meshes behind";
    public override string EvidenceLevel => "direct-api";
    public override string ProgressionMode => "native-frames-v1";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };
    public override FixtureProvider Fixture => new StackedFixture();

    Context c; Map m; ABBandMap b; IntVec3 mid, step; int s0; long tickAbs;
    IEnumerator<bool> seq; readonly List<string> shots = new List<string>();
    Vector3 cam; float size; (float per, float haze, float drain, object mode, bool dim) old;
    System.Reflection.FieldInfo ModeField => AccessTools.Field(typeof(ABSettings), "roofEdgeMode");
    string P(string n) => Path.Combine(c.Output, n + ".png");
    IntVec3 At(int x, int z, int up = 0) => mid + new IntVec3(x, 0, z) + new IntVec3(0, 0, step.z * up);

    void Put(ThingDef def, IntVec3 q, string stuff)
    {
        var w = ThingMaker.MakeThing(def, ThingDef.Named(stuff)); w.SetFaction(Faction.OfPlayer);
        GenSpawn.Spawn(w, q, m);
    }

    void Room(IEnumerable<IntVec3> cells, int up, string stuff)
    {
        var all = cells.ToList(); var set = new HashSet<IntVec3>(all);
        foreach (var q in all)
        {
            var p = q + new IntVec3(0, 0, step.z * up);
            m.terrainGrid.SetTerrain(p, up == 0 ? TerrainDefOf.WoodPlankFloor : ABDefOf.AB_RoofSurface);
            if (GenAdj.AdjacentCells.Any(d => !set.Contains(q + d))) Put(ThingDefOf.Wall, p, stuff);
        }
        foreach (var q in all)
        {
            var p = q + new IntVec3(0, 0, step.z * up);
            m.roofGrid.SetRoof(p, RoofDefOf.RoofConstructed);
            m.terrainGrid.SetTerrain(p + step, ABDefOf.AB_RoofSurface);
        }
    }

    IEnumerable<IntVec3> Rect(int x, int z, int w, int h) => new CellRect(mid.x + x, mid.z + z, w, h).Cells;

    void Colonist(IntVec3 p)
    {
        Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, canGeneratePawnRelations: false, forceGenerateNewPawn: true));
        GenSpawn.Spawn(pawn, p, m); pawn.drafter.Drafted = true; pawn.Rotation = Rot4.South;
    }

    void Hour(int h) { Find.TickManager.gameStartAbsTick = 10 * GenDate.TicksPerDay + h * GenDate.TicksPerHour - Find.TickManager.TicksGame; tickAbs = Find.TickManager.TicksAbs; }

    public override void Setup(Context ctx)
    {
        c = ctx; m = c.Map; b = ABBands.CompOf(m); step = IntVec3.North * b.Slot; s0 = b.surfaceBand;
        var s = ABMod.Settings;
        old = (s.depthFalloffPerLevel, s.hazeBelow, s.drainBelow, ModeField.GetValue(s), s.depthFalloff);
        s.depthFalloff = true;
        mid = b.RectOfBand(s0).CenterCell;
        for (int up = 0; up <= 3; up++)
            foreach (var q in CellRect.CenteredOn(mid, 34))
            {
                var p = q + new IntVec3(0, 0, step.z * up);
                if (!p.InBounds(m)) continue;
                m.roofGrid.SetRoof(p, null);
                foreach (var t in p.GetThingList(m).ToArray())
                    if (!(t is Pawn) && !t.Destroyed && t.def.destroyable) t.Destroy(DestroyMode.Vanish);
                m.fogGrid.Unfog(p); m.snowGrid.SetDepth(p, 0f);
                m.terrainGrid.SetTerrain(p, up == 0 ? TerrainDefOf.Soil : ABDefOf.AB_OpenAir);
            }
        // House: its south wall runs on east as an open garden wall; one inside wall; a door in the north wall.
        Room(Rect(-6, -3, 8, 8), 0, "BlocksLimestone");
        for (int x = 2; x <= 7; x++) Put(ThingDefOf.Wall, At(x, -3), "BlocksLimestone");
        for (int z = -2; z <= 3; z++) Put(ThingDefOf.Wall, At(-3, z), "BlocksLimestone");
        At(-1, 4).GetEdifice(m).Destroy(DestroyMode.Vanish); Put(ThingDefOf.Door, At(-1, 4), "WoodLog");
        foreach (var p in new[] { At(-5, 3), At(0, 3), At(0, 0), At(-1, -2), At(-5, -4), At(-1, -4), At(4, -4), At(5, -2), At(2, 1), At(-5, 5) }) Colonist(p);
        Put(ThingDef.Named("TorchLamp"), At(1, -6), (object)null);
        // L shape: an inner corner.
        Room(Rect(14, -4, 10, 5).Concat(Rect(14, 1, 5, 5)).Distinct(), 0, "BlocksMarble");
        // Plus shape: all four inner corners.
        Room(Rect(-24, -1, 12, 4).Concat(Rect(-20, -5, 4, 12)).Distinct(), 0, "BlocksMarble");
        // Two storeys: a room on the west half of a roof, its walls on the walls below, and a wall running from it onto the roof's east edge.
        Room(Rect(-6, 14, 12, 7), 0, "BlocksSandstone");
        Room(Rect(-6, 14, 6, 7), 1, "BlocksGranite");
        for (int x = 0; x <= 2; x++) Put(ThingDefOf.Wall, At(x, 14, 1), "BlocksGranite");
        m.weatherManager.curWeather = m.weatherManager.lastWeather = WeatherDefOf.Clear;
        Screen.SetResolution(1920, 1200, FullScreenMode.Windowed);
        Hour(12);
        c.Event("site", new { mid = mid.ToString(), slot = b.Slot, s0, falloff = old.per, mode = old.mode.ToString() });
        ((UIRoot_Play)Find.UIRoot).screenshotMode.Active = true;
        seq = Run().GetEnumerator();
    }

    void Put(ThingDef def, IntVec3 q, object noStuff)
    {
        var t = ThingMaker.MakeThing(def); t.SetFaction(Faction.OfPlayer); GenSpawn.Spawn(t, q, m); t.TryGetComp<CompRefuelable>()?.Refuel(20f);
    }

    public override bool AdvanceNative(Context ctx)
    {
        Find.TickManager.gameStartAbsTick += (int)(tickAbs - Find.TickManager.TicksAbs);
        bool done = !seq.MoveNext();
        if (size > 0) Find.CameraDriver.SetRootPosAndSize(cam, size);
        return done;
    }

    /// <summary>The closest the game's own camera goes. Any closer and the camera sits under the
    /// light overlay, so the viewed floor stays bright at night.</summary>
    const float Zoom = 11f;

    IEnumerable<bool> Shot(string name, int up, int mode, float x, float z, float zoom = Zoom, float per = 0.85f, float haze = 0f, float drain = 0f)
    {
        var s = ABMod.Settings;
        ModeField.SetValue(s, Enum.ToObject(ModeField.FieldType, mode));
        s.depthFalloffPerLevel = per; s.hazeBelow = haze; s.drainBelow = drain;
        ABStacked.Invalidate(); m.mapDrawer.WholeMapChanged(ulong.MaxValue);
        cam = At(0, 0, up).ToVector3() + new Vector3(x, 0f, z); size = zoom; ABBandView.SetBand(m, s0 + up, false);
        for (int i = 0; i < 45; i++) yield return true;
        ScreenCapture.CaptureScreenshot(P(name)); shots.Add(name);
        double asked = Time.realtimeSinceStartupAsDouble;
        while (!StackedPixels.Written(P(name)) && Time.realtimeSinceStartupAsDouble - asked < StackedPixels.WriteSeconds) yield return true;
        for (int i = 0; i < 5; i++) yield return true;
        c.Event("shot", new { name, up, mode, x, z, zoom, per, haze, drain, stacked = ABStacked.On });
    }

    /// <summary>Mean brightness of part of a cell in a shot taken at (x, z) with this zoom.</summary>
    float Luma(string name, float x, float z, float zoom, float x0, float z0, float x1, float z1)
    {
        var tex = new Texture2D(2, 2); tex.LoadImage(File.ReadAllBytes(P(name)));
        float k = tex.height / (2f * zoom), sum = 0f; int n = 0;
        for (int px = (int)((x0 - x) * k + tex.width / 2f); px < (x1 - x) * k + tex.width / 2f; px++)
            for (int py = (int)((z0 - z) * k + tex.height / 2f); py < (z1 - z) * k + tex.height / 2f; py++)
            { Color q = tex.GetPixel(px, py); sum += .2126f * q.r + .7152f * q.g + .0722f * q.b; n++; }
        UnityEngine.Object.Destroy(tex);
        return 255f * sum / n;
    }

    /// <summary>The house's south wall face against the garden wall it runs into.</summary>
    void Matches(string name)
    {
        float house = Luma(name, 1f, 0f, Zoom, -3.5f, -2.85f, -1.8f, -2.65f), garden = Luma(name, 1f, 0f, Zoom, 5.3f, -2.85f, 7f, -2.65f);
        c.Check(name + ": the roof edge's wall is as bright as the open wall it runs into", Mathf.Abs(house - garden) <= 2f + 0.04f * garden, new { house, garden });
    }

    /// <summary>Brighter ground view times the dim: the wall is the floor below's own.</summary>
    void Dimmed(string name, float per)
    {
        float below = Luma("ground", 1f, 0f, Zoom, -3.5f, -2.85f, -1.8f, -2.65f), seen = Luma(name, 1f, 0f, Zoom, -3.5f, -2.85f, -1.8f, -2.65f);
        c.Check(name + ": the wall is the ground floor's, dimmed", Mathf.Abs(seen - below * per) <= 3f + 0.04f * below, new { below, seen, per });
    }

    IEnumerable<SectionLayer> Layers()
    {
        for (int x = 0; x < m.Size.x; x += 17) for (int z = 0; z < m.Size.z; z += 17)
            yield return m.mapDrawer.SectionAt(new IntVec3(x, 0, z)).GetLayer(typeof(SectionLayer_ABRoofEdge));
    }

    IEnumerable<bool> Run()
    {
        for (int i = 0; i < 60; i++) yield return true;
        const int Half = 1, Full = 2, Off = 0;
        foreach (var w in Shot("ground", 0, Half, 1f, 0f)) yield return w;
        foreach (var w in Shot("half", 1, Half, 1f, 0f)) yield return w;
        foreach (var w in Shot("full", 1, Full, 1f, 0f)) yield return w;
        foreach (var w in Shot("off", 1, Off, 1f, 0f)) yield return w;
        foreach (var w in Shot("dim60", 1, Half, 1f, 0f, per: 0.6f)) yield return w;
        foreach (var w in Shot("haze", 1, Half, 1f, 0f, haze: 0.3f, drain: 0.6f)) yield return w;
        foreach (var w in Shot("two-up", 2, Half, 1f, 0f)) yield return w;
        foreach (var w in Shot("three-up", 3, Half, 1f, 0f)) yield return w;
        foreach (var w in Shot("lshape", 1, Half, 19f, 1f)) yield return w;
        foreach (var w in Shot("lshape-ground", 0, Half, 19f, 1f)) yield return w;
        foreach (var w in Shot("plus", 1, Half, -18f, 1f)) yield return w;
        foreach (var w in Shot("storeys", 1, Half, 0f, 17.5f)) yield return w;
        foreach (var w in Shot("storeys-top", 2, Half, 0f, 17.5f)) yield return w;
        foreach (var w in Shot("storeys-off", 1, Off, 0f, 17.5f)) yield return w;
        Hour(23);
        foreach (var w in Shot("night", 1, Half, 1f, 0f)) yield return w;
        foreach (var w in Shot("night-ground", 0, Half, 1f, 0f)) yield return w;
        float noon = Luma("half", 1f, 0f, Zoom, -2f, 0.2f, 0f, 2.8f), dark = Luma("night", 1f, 0f, Zoom, -2f, 0.2f, 0f, 2.8f);
        c.Check("night: the rooftop darkens too", dark < 0.8f * noon, new { noon, dark });
        Hour(12);
        foreach (string n in new[] { "half", "dim60", "haze", "two-up", "three-up" }) Matches(n);
        Dimmed("half", 0.85f); Dimmed("dim60", 0.6f); Dimmed("two-up", 0.85f * 0.85f); Dimmed("three-up", 0.85f * 0.85f * 0.85f);

        // Nothing of a wall is drawn by the layer, and brightness changes leave no meshes behind.
        ModeField.SetValue(ABMod.Settings, Enum.ToObject(ModeField.FieldType, Half));
        var counts = new List<int>();
        for (int i = 0; i <= 10; i++)
        {
            ABMod.Settings.depthFalloffPerLevel = i % 2 == 0 ? 0.85f : 0.6f;
            m.mapDrawer.RegenerateLayerNow(typeof(SectionLayer_ABRoofEdge));
            for (int k = 0; k < 4; k++) yield return true;
            counts.Add(Layers().Sum(l => l.subMeshes.Count));
        }
        c.Check("brightness changes leave no meshes behind", counts.Last() == counts[0], new { counts });
        var own = new HashSet<Texture> { BaseContent.WhiteTex, ABDefOf.AB_RoofSurface.graphic.MatSingle.mainTexture };
        var drawn = Layers().SelectMany(l => l.subMeshes).Where(x => x.verts.Count > 0 && x.material != null).ToList();
        c.Check("the layer draws only the rooftop's own art", drawn.Count > 0 && drawn.All(x => x.material.name == ABStackedWaylith.RoofCutMaterialName || own.Contains(x.material.mainTexture)),
            new { names = drawn.Select(x => x.material.name + ": " + x.material.mainTexture?.name).Distinct().ToArray() });

        // Taking a wall down and putting it back below updates the floor above by itself.
        var gone = At(-6, 0);
        int Cuts() => Layers().Sum(l => l.subMeshes.Where(x => x.material != null).Sum(x => x.verts.Count));
        ABMod.Settings.depthFalloffPerLevel = 0.85f;
        foreach (var w in Shot("rebuild-0", 1, Half, 1f, 0f)) yield return w;
        int full = Cuts(); gone.GetEdifice(m).Destroy(DestroyMode.Vanish);
        for (int k = 0; k < 20; k++) yield return true;
        int less = Cuts(); Put(ThingDefOf.Wall, gone, "BlocksLimestone");
        for (int k = 0; k < 20; k++) yield return true;
        c.Check("a wall removed or built below updates the edge", less != full && Cuts() == full, new { full, less, back = Cuts() });

        foreach (var q in CellRect.CenteredOn(mid, 30)) { m.snowGrid.SetDepth(q, 0.9f); if ((q + step).GetTerrain(m) == ABDefOf.AB_RoofSurface) m.snowGrid.SetDepth(q + step, 0.9f); }
        foreach (var w in Shot("snow", 1, Half, 1f, 0f)) yield return w;
        Matches("snow");
        float snowy = Luma("snow", 1f, 0f, Zoom, 2.02f, -2.85f, 2.4f, -2.65f), far = Luma("snow", 1f, 0f, Zoom, 3f, -2.85f, 3.4f, -2.65f);
        c.Check("snow: none of the roof's snow lies over the wall beside it", Mathf.Abs(snowy - far) <= 2f + 0.04f * far, new { snowy, far });
        foreach (var w in Shot("snow-full", 1, Full, 1f, 0f)) yield return w;
    }

    public override void Assert(Context c)
    {
        c.Check("stacked rendering stayed on", ABStacked.On);
        c.Check("all screenshots written", shots.All(n => StackedPixels.Written(P(n))), new { total = shots.Count });
    }

    public override void Teardown(Context c)
    {
        var s = ABMod.Settings;
        (s.depthFalloffPerLevel, s.hazeBelow, s.drainBelow, s.depthFalloff) = (old.per, old.haze, old.drain, old.dim);
        ModeField.SetValue(s, old.mode);
    }
}
