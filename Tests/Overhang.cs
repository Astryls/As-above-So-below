using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AsAboveSoBelow;
using HarmonyLib;
using RimWorld;
using Rwtf;
using UnityEngine;
using Verse;

// Trees and buildings that overhang the edge of the floor above (#350): SectionLayer_ABOverhang.
// Build with StackedRender.cs (StackedFixture, StackedPixels) and run rendered with native frames, width 126,
// upper 3, lower 1 and --ticks 99000. Parameter "set" picks the parts, comma separated:
//
//   rules    Which things are copied to which floors: reach, exact edge, graves, geysers, sleeping spots,
//            partly covered footprints, upper-floor roots, other art's materials and wind positions.
//   refresh  Adding, removing, growth with only a section reprint, terrain, fog, a Print that throws, and no
//            rebuilds while nothing changes.
//   pixels   Openings, mountain rims and wall faces are unchanged beside a copy apart from the drop shadow on
//            the object; order against pawns, blueprints, other copies and objects in front; the setting off.
//   perf     Rebuild and frame times on a ragged forest edge. Also runs on builds with SectionLayer_ABCrowns.
public sealed class OverhangScenario : Rwtf.Scenario
{
    public override string Id => "aasb.overhang";
    public override string Intent => "Tall things on a lower floor are drawn whole over the edge of the floor above";
    public override string EvidenceLevel => "direct-api";
    public override string ProgressionMode => "native-frames-v1";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2" };
    public override FixtureProvider Fixture => new StackedFixture();

    static readonly Type LayerType = AccessTools.TypeByName("AsAboveSoBelow.SectionLayer_ABOverhang")
        ?? AccessTools.TypeByName("AsAboveSoBelow.SectionLayer_ABCrowns");
    static readonly Harmony Patches = new Harmony("aasb.overhang.test");
    static int rebuilds, thingRebuilds;
    static Thing throwing;
    static bool expectError;

    Context c; Map m; ABBandMap b; IntVec3 mid, step; int s0; long tickAbs;
    IEnumerator<bool> seq;
    bool oldSway, oldDropShadow, oldSetting; float oldFalloff;
    FloatRange oldOak, oldPine; ThingDef oak, pine;
    Vector3 cam; float size;
    bool finished;

    IntVec3 G(int x, int z, int up = 0) => mid + new IntVec3(x, 0, z) + step * up;
    CellRect R(int x, int z, int w, int h, int up = 0) => new CellRect(G(x, z, up).x, G(x, z, up).z, w, h);
    string P(string n) => Path.Combine(c.Output, n + ".png");
    IEnumerable<bool> Frames(int n) { for (int i = 0; i < n; i++) yield return true; }

    public override void Setup(Context ctx)
    {
        c = ctx; m = c.Map; b = ABBands.CompOf(m); step = IntVec3.North * b.Slot; s0 = b.surfaceBand;
        oak = ThingDef.Named("Plant_TreeOak"); pine = ThingDef.Named("Plant_TreePine");
        oldOak = oak.plant.visualSizeRange; oldPine = pine.plant.visualSizeRange;
        oldSway = Prefs.PlantWindSway; Prefs.PlantWindSway = false;
        oldDropShadow = ABStacked.DropShadow; oldSetting = ABMod.Settings.crownsOverEdges;
        oldFalloff = ABMod.Settings.depthFalloffPerLevel;
        var region = b.RectOfBand(s0).ContractedBy(24);
        mid = region.Cells.OrderBy(p => (p - region.CenterCell).LengthHorizontalSquared).First(p =>
            CellRect.CenteredOn(p, 11).Cells.All(q => q.GetEdifice(m) == null && !q.GetTerrain(m).IsWater && (q + step).GetEdifice(m) == null));
        Reset();
        m.weatherManager.curWeather = m.weatherManager.lastWeather = WeatherDefOf.Clear;
        Screen.SetResolution(1920, 1200, FullScreenMode.Windowed);
        Find.TickManager.gameStartAbsTick = 10 * GenDate.TicksPerDay + 12 * GenDate.TicksPerHour - Find.TickManager.TicksGame;
        tickAbs = Find.TickManager.TicksAbs;
        ((UIRoot_Play)Find.UIRoot).screenshotMode.Active = true;
        Patches.Patch(AccessTools.Method(LayerType, "Regenerate"), postfix: new HarmonyMethod(typeof(OverhangScenario), nameof(CountRebuild)));
        Patches.Patch(AccessTools.Method(typeof(SectionLayer_Things), "Regenerate"), postfix: new HarmonyMethod(typeof(OverhangScenario), nameof(CountThings)));
        Patches.Patch(AccessTools.Method(typeof(Plant), "Print"), prefix: new HarmonyMethod(typeof(OverhangScenario), nameof(ThrowInPrint)));
        Patches.Patch(AccessTools.Method(typeof(Log), nameof(Log.Error), new[] { typeof(string) }), prefix: new HarmonyMethod(typeof(OverhangScenario), nameof(TakeError)));
        seq = Run().GetEnumerator();
    }

    static void CountRebuild() => rebuilds++;
    static void CountThings() => thingRebuilds++;
    static void ThrowInPrint(Plant __instance, SectionLayer layer)
    {
        if (__instance != throwing || layer.GetType() != LayerType) return;
        Rand.PushState(1);
        throw new InvalidOperationException("overhang test print");
    }
    static int errors;
    static bool TakeError(string text)
    {
        if (!expectError || !text.Contains("overhang test print")) return true;
        errors++;
        return false;
    }

    /// <summary>Clears the site: soil on the ground, open air on every floor above.</summary>
    void Reset()
    {
        foreach (var q in CellRect.CenteredOn(mid, 18))
            for (int k = 0; k <= 3; k++)
            {
                var p = q + step * k;
                if (!p.InBounds(m)) continue;
                foreach (var t in p.GetThingList(m).ToArray())
                    if (!t.Spawned) continue;
                    else if (t.def.destroyable || t is Pawn) t.Destroy(DestroyMode.Vanish);
                    else t.DeSpawn(); // a geyser: its steam would change the screenshots
                m.roofGrid.SetRoof(p, null); m.fogGrid.Unfog(p); m.snowGrid.SetDepth(p, 0f);
                m.terrainGrid.SetTerrain(p, k == 0 ? TerrainDefOf.Soil : ABDefOf.AB_OpenAir);
            }
        m.roofCollapseBuffer.Clear();
        oak.plant.visualSizeRange = oldOak; pine.plant.visualSizeRange = oldPine;
    }

    void Fill(CellRect r, TerrainDef t) { foreach (var q in r) m.terrainGrid.SetTerrain(q, t); }

    Plant Tree(ThingDef def, IntVec3 at, float growth = 1f)
    {
        var p = (Plant)ThingMaker.MakeThing(def); p.Growth = growth;
        return (Plant)GenSpawn.Spawn(p, at, m);
    }

    Thing Put(string def, IntVec3 at)
    {
        var d = ThingDef.Named(def);
        var t = ThingMaker.MakeThing(d, d.MadeFromStuff ? GenStuff.DefaultStuffFor(d) : null);
        if (d.CanHaveFaction) t.SetFactionDirect(Faction.OfPlayer);
        return GenSpawn.Spawn(t, at, m);
    }

    Pawn Colonist(IntVec3 p)
    {
        Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false, forceGenerateNewPawn: true));
        GenSpawn.Spawn(pawn, p, m); pawn.drafter.Drafted = true; pawn.Rotation = Rot4.South;
        return pawn;
    }

    void View(int up, float x, float z, float s)
    {
        cam = mid.ToVector3() + step.ToVector3() * up + new Vector3(x, 0, z); size = s;
        ABBandView.SetBand(m, s0 + up, false);
    }

    public override bool AdvanceNative(Context ctx)
    {
        Find.TickManager.gameStartAbsTick += (int)(tickAbs - Find.TickManager.TicksAbs);
        if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused) Find.TickManager.Pause();
        finished = !seq.MoveNext();
        if (size > 0) Find.CameraDriver.SetRootPosAndSize(cam, size);
        return finished;
    }

    StackedPixels.Image shot;
    IEnumerable<bool> Shot(string name, int settle = 20)
    {
        foreach (var w in Frames(settle)) yield return w;
        ScreenCapture.CaptureScreenshot(P(name));
        double asked = Time.realtimeSinceStartupAsDouble;
        while (!StackedPixels.Written(P(name)) && Time.realtimeSinceStartupAsDouble - asked < StackedPixels.WriteSeconds) yield return true;
        foreach (var w in Frames(4)) yield return w;
        shot = StackedPixels.Load(P(name));
    }

    // ---- The layer's own records ----

    static SectionLayer Layer(Section s) => s.GetLayer(LayerType);
    IEnumerable<SectionLayer> Layers()
    {
        foreach (Section s in (Section[,])AccessTools.Field(typeof(MapDrawer), "sections").GetValue(m.mapDrawer)) if (s != null) yield return Layer(s);
    }
    int CopiesOf(Thing t, int up)
    {
        var layer = Layer(m.mapDrawer.SectionAt(t.Position + step * up));
        int row = t.OccupiedRect().minZ + up * b.Slot, n = 0;
        foreach (object copy in (IEnumerable)AccessTools.Field(LayerType, "copies").GetValue(layer))
            if ((int)AccessTools.Field(copy.GetType(), "row").GetValue(copy) == row
                && ((CellRect)AccessTools.Field(copy.GetType(), "cells").GetValue(copy)).Contains(t.Position + step * up)) n++;
        return n;
    }
    string Floors(Thing t) => string.Join(",", Enumerable.Range(1, 3 - (b.BandOf(t.Position) - s0)).Select(k => CopiesOf(t, k)));
    /// <summary>Printed pieces of the layer over the thing: material, floors up, vertices.</summary>
    IEnumerable<(LayerSubMesh sub, int levels)> Pieces(IntVec3 at)
    {
        foreach (object p in (IEnumerable)AccessTools.Field(LayerType, "pieceList").GetValue(Layer(m.mapDrawer.SectionAt(at))))
        {
            var v = ((LayerSubMesh, int))p;
            if (v.Item1.verts.Count > 0) yield return v;
        }
    }

    IEnumerable<bool> Run()
    {
        foreach (var w in Frames(60)) yield return w;
        var sets = c.Parameter("set", "rules,refresh,pixels").Split(',');
        c.Event("site", new { mid = mid.ToString(), slot = b.Slot, s0, layer = LayerType.Name, reach = AccessTools.Property(LayerType, "Reach")?.GetValue(null) });
        if (sets.Contains("rules")) foreach (var w in Rules()) yield return w;
        if (sets.Contains("refresh")) foreach (var w in Refresh()) yield return w;
        if (sets.Contains("pixels")) foreach (var w in Pixels()) yield return w;
        if (sets.Contains("perf")) foreach (var w in Perf()) yield return w;
    }

    void Size(ThingDef def, float s) => def.plant.visualSizeRange = new FloatRange(0.3f, s);

    IEnumerable<bool> Rules()
    {
        Reset(); Size(oak, 2f); Size(pine, 4f);
        // The same solid strip on each floor, its south edge at row 0.
        for (int k = 1; k <= 3; k++) Fill(R(-16, 0, 33, 5, k), TerrainDefOf.WoodPlankFloor);
        var exact = Tree(oak, G(-14, -2)); var over = Tree(oak, G(-11, -1)); var tall = Tree(pine, G(-7, -1));
        var grave = Put("Grave", G(-3, -2)); var spot = Put("SleepingSpot", G(0, -2)); var geyser = Put("SteamGeyser", G(3, -2));
        var statue = Put("SculptureGrand", G(8, -2));
        var half = Put("SculptureGrand", G(12, -1));
        Fill(R(-16, -6, 4, 4, 1), TerrainDefOf.Soil); Fill(R(-16, -2, 4, 2, 2), ABDefOf.AB_OpenAir);
        // A tree on the first upper floor, under openings, one row south of the second floor's edge.
        Fill(R(-16, -10, 6, 4, 1), TerrainDefOf.Soil); Fill(R(-16, -8, 6, 2, 2), TerrainDefOf.WoodPlankFloor);
        var upper = Tree(pine, G(-13, -9, 1));
        View(3, -2, -2, 13);
        foreach (var w in Shot("rules-3")) yield return w;
        c.Check("rules: a tree that ends exactly at the edge is not copied", Floors(exact) == "0,0,0", new { got = Floors(exact) });
        c.Check("rules: one row north it is copied to one floor", Floors(over) == "1,0,0", new { got = Floors(over) });
        c.Check("rules: a print three cells past its footprint reaches three floors", Floors(tall) == "1,1,1", new { got = Floors(tall) });
        c.Check("rules: graves, sleeping spots and geysers are not copied",
            new[] { grave, spot, geyser }.All(t => Floors(t) == "0,0,0"), new { grave = Floors(grave), spot = Floors(spot), geyser = Floors(geyser) });
        c.Event("statue", new { at = statue.Position.ToString(), cells = statue.OccupiedRect().ToString(), draw = statue.DrawSize.ToString(), floors = Floors(statue), half = half.OccupiedRect().ToString(), halfFloors = Floors(half) });
        c.Check("rules: a building partly under the floor is not copied", Floors(half) == "0,0,0", new { got = Floors(half) });
        c.Check("rules: a building whose art passes its footprint is copied", Floors(statue).StartsWith("1"), new { got = Floors(statue) });
        c.Check("rules: a tree on an upper floor is copied to the floor over it", CopiesOf(upper, 1) == 1, new { got = Floors(upper) });
        // Original materials, and x and z left where the plant shader reads the wind.
        var things = m.mapDrawer.SectionAt(tall.Position).GetLayer(typeof(SectionLayer_ThingsGeneral));
        var own = new HashSet<Material>(things.subMeshes.Where(s => s.verts.Count > 0).Select(s => s.material));
        foreach (var t in new Thing[] { over, statue }) foreach (var s in m.mapDrawer.SectionAt(t.Position).GetLayer(typeof(SectionLayer_ThingsGeneral)).subMeshes) if (s.verts.Count > 0) own.Add(s.material);
        var pieces = Pieces(tall.Position + step).Where(p => p.levels == 1).ToList();
        c.Check("rules: copies use the things' own materials", pieces.Count > 0 && pieces.All(p => own.Contains(p.sub.material)), new { pieces = pieces.Select(p => p.sub.material.name).ToArray() });
        var real = new HashSet<(float, float)>(things.subMeshes.SelectMany(s => s.verts).Select(v => (v.x, v.z)));
        var mine = pieces.SelectMany(p => p.sub.verts).Where(v => Mathf.Abs(v.x - tall.DrawPos.x) < 2.2f).ToList();
        c.Check("rules: copies keep the real x and z", mine.Count > 0 && mine.All(v => real.Contains((v.x, v.z))), new { verts = mine.Count });
        View(1, -2, -2, 13); foreach (var w in Shot("rules-1")) yield return w;
        foreach (var w in Seam()) yield return w;
    }

    /// <summary>One section over the last rows of a floor and the first rows of the next, each with a copy.</summary>
    IEnumerable<bool> Seam()
    {
        Reset(); Size(pine, 4f);
        int end = b.RectOfBand(s0 + 1).maxZ, start = b.RectOfBand(s0 + 2).minZ;
        IntVec3 At(int dx, int z) => new IntVec3(mid.x + dx, 0, z);
        var north = CellRect.FromLimits(mid.x - 6, end - 4, mid.x + 6, end); var south = CellRect.FromLimits(mid.x - 6, start, mid.x + 6, start + 6);
        void Site(CellRect r, TerrainDef t)
        {
            foreach (var q in r)
            {
                foreach (var x in q.GetThingList(m).ToArray()) if (!x.Destroyed && (x.def.destroyable || x is Pawn)) x.Destroy(DestroyMode.Vanish);
                m.roofGrid.SetRoof(q, null); m.fogGrid.Unfog(q); m.terrainGrid.SetTerrain(q, t);
            }
            m.roofCollapseBuffer.Clear();
        }
        Site(north.MovedBy(0, -b.Slot), TerrainDefOf.Soil); Site(north, TerrainDefOf.WoodPlankFloor);
        Site(south.MovedBy(0, -2 * b.Slot), TerrainDefOf.Soil); Site(south.MovedBy(0, -b.Slot), TerrainDefOf.WoodPlankFloor); Site(south, TerrainDefOf.WoodPlankFloor); Site(south.MovedBy(0, b.Slot), TerrainDefOf.WoodPlankFloor);
        m.terrainGrid.SetTerrain(At(-3, end), ABDefOf.AB_OpenAir); m.terrainGrid.SetTerrain(At(3, start), ABDefOf.AB_OpenAir); m.terrainGrid.SetTerrain(At(0, start + b.Slot), ABDefOf.AB_OpenAir);
        var first = Tree(pine, At(-3, end - b.Slot)); var second = Tree(pine, At(3, start - b.Slot)); var third = Tree(pine, At(0, start), 0.5f);
        cam = At(0, start + 5).ToVector3Shifted(); size = 12; ABBandView.SetBand(m, s0 + 2, false); foreach (var w in Frames(20)) yield return w;
        c.Check("seam: one section holds copies on two floors", m.mapDrawer.SectionAt(At(0, end)) == m.mapDrawer.SectionAt(At(0, start)) && CopiesOf(first, 1) == 1 && CopiesOf(second, 1) == 1,
            new { end, start, first = CopiesOf(first, 1), second = CopiesOf(second, 1) });
        var layer = Layer(m.mapDrawer.SectionAt(At(0, start)));
        var masked = new HashSet<IntVec3>(((LayerSubMesh)AccessTools.Field(LayerType, "mask").GetValue(layer)).verts.Where((v, i) => i % 4 == 0).Select(v => v.ToIntVec3()));
        c.Check("seam: the mask lies on open cells only", masked.Count > 0 && masked.All(q => OpenAt(q)), new { masked = masked.Count, solid = masked.Count(q => !OpenAt(q)) });
        float TopOf(Thing t) => Pieces(t.Position + step).Where(p => p.levels == 1).SelectMany(p => p.sub.verts).Where(v => Mathf.Abs(v.x - t.DrawPos.x) < 2.2f && v.z > t.Position.z - 1).Select(v => v.z).DefaultIfEmpty(-1f).Max();
        float firstTop = TopOf(first), secondTop = TopOf(second), limit = end - b.Slot + 1;
        c.Check("seam: a copy ends where its floor ends", firstTop > limit - 0.01f && Pieces(first.Position + step).SelectMany(p => p.sub.verts).Where(v => Mathf.Abs(v.x - first.DrawPos.x) < 2.2f).All(v => v.z <= limit + 0.001f) && secondTop > start - b.Slot + 3f, new { firstTop, limit, secondTop });
        // The section that holds the third tree starts with rows of the floor below it.
        cam = At(0, start + 5 + b.Slot).ToVector3Shifted(); ABBandView.SetBand(m, s0 + 3, false); foreach (var w in Frames(20)) yield return w;
        float small = TopOf(third); third.Growth = 1f; m.mapDrawer.SectionAt(third.Position).GetLayer(typeof(SectionLayer_ThingsGeneral)).Regenerate(); foreach (var w in Frames(4)) yield return w;
        c.Check("seam: a reprint refreshes copies of both floors' things", small > 0f && TopOf(third) > small + 1f, new { small, after = TopOf(third) });
    }

    float Top(IntVec3 at) => Pieces(at).Where(p => p.levels > 0).SelectMany(p => p.sub.verts).Select(v => v.z).DefaultIfEmpty(-1f).Max();

    IEnumerable<bool> Refresh()
    {
        Reset(); Size(pine, 4f);
        Fill(R(-16, 0, 33, 5, 1), TerrainDefOf.WoodPlankFloor);
        View(1, 0, 0, 12); foreach (var w in Frames(20)) yield return w;
        var t = Tree(pine, G(0, -1), 0.5f); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: a new tree is copied", CopiesOf(t, 1) == 1);
        float before = Top(t.Position + step);
        t.Growth = 1f; foreach (var w in Frames(10)) yield return w;
        float silent = Top(t.Position + step);
        rebuilds = 0; m.terrainGrid.SetTerrain(G(5, 3, 1), TerrainDefOf.Concrete); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: a rebuild before that keeps the size the tree is drawn at", rebuilds > 0 && Top(t.Position + step) == before && t.Growth == 1f, new { rebuilds, before, now = Top(t.Position + step), t.Growth });
        m.mapDrawer.SectionAt(t.Position).GetLayer(typeof(SectionLayer_ThingsGeneral)).Regenerate(); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: growth shows when the tree's own section reprints", silent == before && Top(t.Position + step) > before + 1f, new { before, silent, after = Top(t.Position + step) });
        Fill(R(-3, 0, 7, 5, 1), ABDefOf.AB_OpenAir); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: opening the floor above removes the copy", CopiesOf(t, 1) == 0);
        Fill(R(-3, 0, 7, 5, 1), TerrainDefOf.WoodPlankFloor); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: closing it brings the copy back", CopiesOf(t, 1) == 1);
        m.terrainGrid.SetTerrain(t.Position + step, TerrainDefOf.WoodPlankFloor); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: a floor over the trunk removes the copy", CopiesOf(t, 1) == 0);
        m.terrainGrid.SetTerrain(t.Position + step, ABDefOf.AB_OpenAir); foreach (var w in Frames(4)) yield return w;
        m.fogGrid.Refog(CellRect.SingleCell(t.Position)); foreach (var w in Frames(4)) yield return w;
        int fogged = CopiesOf(t, 1);
        m.fogGrid.Unfog(t.Position); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: fog hides the copy and lifting it shows it", fogged == 0 && CopiesOf(t, 1) == 1, new { fogged, after = CopiesOf(t, 1) });
        // Idle: no loop, also after another change in the same sections. The live map around the site may redraw a section once.
        m.mapDrawer.MapMeshDirty(t.Position, MapMeshFlagDefOf.Roofs); foreach (var w in Frames(10)) yield return w;
        rebuilds = thingRebuilds = 0; foreach (var w in Frames(120)) yield return w;
        c.Check("refresh: nothing keeps rebuilding while nothing changes", rebuilds <= 4 && thingRebuilds <= 1, new { rebuilds, thingRebuilds });
        View(3, 0, 0, 12); foreach (var w in Frames(20)) yield return w;
        rebuilds = thingRebuilds = 0; m.mapDrawer.MapMeshDirty(t.Position, MapMeshFlagDefOf.Things); foreach (var w in Frames(120)) yield return w;
        c.Check("refresh: one change rebuilds each layer once or twice with the floor out of view", rebuilds > 0 && rebuilds <= 8 && thingRebuilds <= 4, new { rebuilds, thingRebuilds });
        // A Print that throws loses its own copy only, and leaves no Rand state.
        var stack = AccessTools.Field(typeof(Rand), "stateStack").GetValue(null) as ICollection;
        var good = Tree(pine, G(4, -1)); throwing = t; expectError = true; errors = 0; int depth = stack.Count;
        m.mapDrawer.MapMeshDirty(t.Position, MapMeshFlagDefOf.Things); foreach (var w in Frames(6)) yield return w;
        c.Check("refresh: a Print that throws loses only its own copy", CopiesOf(t, 1) == 0 && CopiesOf(good, 1) == 1 && errors == 1 && ABStacked.On,
            new { bad = CopiesOf(t, 1), good = CopiesOf(good, 1), errors });
        c.Check("refresh: no Rand state is left behind", stack.Count == depth, new { depth, after = stack.Count });
        throwing = null; expectError = false;
        good.Destroy(); foreach (var w in Frames(4)) yield return w;
        m.mapDrawer.MapMeshDirty(t.Position, MapMeshFlagDefOf.Things); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: it comes back on the next print", CopiesOf(t, 1) == 1);
        var at = t.Position; t.Destroy(); foreach (var w in Frames(4)) yield return w;
        c.Check("refresh: removing the tree removes the copy", !Pieces(at + step).Any());
    }

    static int Far(Color32 p, Color32 q) => Math.Max(Math.Abs(p.r - q.r), Math.Max(Math.Abs(p.g - q.g), Math.Abs(p.b - q.b)));

    void Setting(bool on)
    {
        ABMod.Settings.crownsOverEdges = on;
        m.mapDrawer.WholeMapChanged((ulong)Flag());
    }
    static MapMeshFlagDef Flag() => DefDatabase<MapMeshFlagDef>.GetNamedSilentFail("AB_StackedOverhang") ?? DefDatabase<MapMeshFlagDef>.GetNamed("AB_StackedCrown");

    /// <summary>Counts pixels of cells that pass the test, for each pixel index.</summary>
    void Each(CellRect cells, Func<IntVec3, bool> use, Action<int> pixel)
    {
        float sx = shot.w / (float)Screen.width, sy = shot.h / (float)Screen.height;
        foreach (var q in cells)
        {
            if (!use(q)) continue;
            var a = StackedPixels.Cells(CellRect.SingleCell(q), 0.03f);
            for (int y = (int)(a.yMin * sy); y < Math.Min(shot.h, (int)(a.yMax * sy)); y++)
                for (int x = (int)(a.xMin * sx); x < Math.Min(shot.w, (int)(a.xMax * sx)); x++) pixel(y * shot.w + x);
        }
    }

    bool OpenAt(IntVec3 q) => ABBands.SeesThrough(m.terrainGrid.TerrainAt(q));

    IEnumerable<bool> Pixels()
    {
        Reset(); Size(oak, 3f); Size(pine, 5f);
        // Mountain at the east: rock under thick roof gives a mountain top with its rim. A wall under the opening
        // at the west gives a wall face in an opening.
        foreach (var q in R(5, 0, 9, 7)) { GenSpawn.Spawn(ThingDefOf.Granite, q, m); m.roofGrid.SetRoof(q, RoofDefOf.RoofRockThick); }
        m.roofCollapseBuffer.Clear();
        Fill(R(-14, 0, 14, 7, 1), TerrainDefOf.WoodPlankFloor);
        for (int x = -14; x <= -10; x++) { var wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.WoodLog); wall.SetFactionDirect(Faction.OfPlayer); GenSpawn.Spawn(wall, G(x, -1), m); }
        View(1, 0, 1, 11);
        foreach (var w in Shot("rim-bare", 40)) yield return w; var bare = shot;
        var trees = new[] { Tree(pine, G(8, -1)), Tree(pine, G(4, 1)), Tree(oak, G(14, 2)), Tree(pine, G(-5, -1)), Tree(oak, G(-12, -2)), Tree(oak, G(0, 3)) };
        Setting(false); foreach (var w in Shot("rim-off")) yield return w; var off = shot;
        ABStacked.DropShadow = false; m.mapDrawer.WholeMapChanged(ulong.MaxValue); foreach (var w in Shot("rim-off-noshadow", 40)) yield return w; var clean = shot;
        ABStacked.DropShadow = oldDropShadow; m.mapDrawer.WholeMapChanged(ulong.MaxValue); Setting(true); foreach (var w in Shot("rim-on", 40)) yield return w; var on = shot;
        c.Event("rim-floors", new { floors = trees.Select(Floors).ToArray() });
        int total = 0, wrong = 0, lifted = 0, lost = 0; var bad = new Dictionary<IntVec3, int>(); IntVec3 cell = default;
        Each(R(-15, -5, 31, 13, 1), q => { cell = q; return OpenAt(q); }, i =>
        {
            total++;
            Color32 now = on.px[i], was = off.px[i], no = clean.px[i];
            if (Far(now, was) <= 6) return;
            if (Far(now, no) <= 6) lifted++;
            else { wrong++; bad[cell] = bad.TryGetValue(cell, out int n) ? n + 1 : 1; }
            if (Far(bare.px[i], was) <= 3) lost++;
        });
        c.Event("rim-pixels", new { total, wrong, lifted, lost, bad = bad.OrderByDescending(p => p.Value).Take(12).Select(p => (p.Key - mid - step) + "=" + p.Value).ToArray() });
        c.Check("pixels: openings change only where the drop shadow leaves an object", wrong < total * 0.001 && lifted > 200, new { total, wrong, lifted });
        c.Check("pixels: rims, wall faces and ground beside the objects are unchanged", lost < total * 0.001, new { total, lost });
        int drawn = 0; Each(R(-15, 0, 31, 8, 1), q => !OpenAt(q), i => { if (Far(on.px[i], off.px[i]) > 12) drawn++; });
        c.Check("pixels: the objects are drawn over solid cells", drawn > 2000, new { drawn });
        // The wind.
        Prefs.PlantWindSway = true; foreach (var w in Shot("sway", 30)) yield return w; Prefs.PlantWindSway = false;

        foreach (var w in Order()) yield return w;
    }

    IEnumerable<bool> Order()
    {
        Reset(); Size(oak, 3f); Size(pine, 6f);
        for (int k = 1; k <= 2; k++) Fill(R(-14, 0, 29, 8, k), TerrainDefOf.WoodPlankFloor);
        Fill(R(-14, 0, 29, 8, 2), ABDefOf.AB_OpenAir);
        // Two overlapping trees below, and a tree on the upper floor south of one of them.
        Fill(R(3, -4, 6, 4, 1), TerrainDefOf.WoodPlankFloor);
        var back = Tree(pine, G(-4, -1)); var near = Tree(pine, G(-6, -2)); var side = Tree(pine, G(1, -1));
        var front = Tree(oak, G(3, -2, 1));
        IntVec3 stand = G(-4, 2, 1);
        foreach (int up in new[] { 1, 2 })
        {
            string v = up == 1 ? "viewed" : "lower";
            View(up, 0, 0, 11);
            Setting(false); foreach (var w in Shot("order-off-" + v, 30)) yield return w; var off = shot;
            Setting(true); foreach (var w in Shot("order-on-" + v)) yield return w; var on = shot;
            var pawn = Colonist(stand); var beside = Colonist(G(4, -2, 1));
            foreach (var w in Shot("order-pawn-" + v)) yield return w; var with = shot;
            Setting(false); foreach (var w in Shot("order-pawn-off-" + v)) yield return w; int moved = 0;
            Each(CellRect.SingleCell(G(4, -2, up)), q => true, i => { if (Far(with.px[i], shot.px[i]) > 6) moved++; });
            c.Check("order: a pawn beside the tree in front is unchanged, " + v, moved == 0, new { moved });
            int leaf = 0, changed = 0;
            Each(CellRect.SingleCell(stand + step * (up - 1)), q => true, i => { if (Far(on.px[i], off.px[i]) > 25) { leaf++; if (Far(with.px[i], on.px[i]) > 12) changed++; } });
            c.Check("order: pawns are " + (up == 1 ? "over copies on the viewed floor" : "under copies on a lower floor"),
                leaf > 200 && (up == 1 ? changed > leaf * 0.3 : changed < leaf * 0.02), new { leaf, changed });
            pawn.Destroy(); beside.Destroy();
            // Front object: its own pixels are the same with and without the copies behind it.
            front.DeSpawn(); Setting(false); foreach (var w in Shot("order-nofront-" + v)) yield return w; var noFront = shot;
            GenSpawn.Spawn(front, G(3, -2, 1), m); Setting(true); foreach (var w in Frames(10)) yield return w;
            int own = 0, hidden = 0;
            Each(R(2, -2, 3, 3, up), q => !OpenAt(q + step * (1 - up)), i => { if (Far(off.px[i], noFront.px[i]) > 25) { own++; if (Far(on.px[i], off.px[i]) > 20) hidden++; } });
            c.Check("order: the tree in front stays in front, " + v, own > 300 && hidden < own * 0.05, new { own, hidden });
        }
        // Overlapping copies: the one that stands further south is higher all over.
        List<float> Heights(Thing t, float size)
        {
            float x = t.DrawPos.x, top = t.Position.z + size;
            return Pieces(t.Position + step).Where(p => p.levels == 1).SelectMany(p => p.sub.verts)
                .Where(q => Mathf.Abs(q.z - top) < 0.05f && Mathf.Abs(Mathf.Abs(q.x - x) - size / 2f) < 0.3f).Select(q => q.y).ToList();
        }
        var southern = Heights(near, 6f); var northern = Heights(back, 6f);
        c.Check("order: of two overlapping copies the southern one is in front", southern.Count > 0 && northern.Count > 0 && southern.Min() > northern.Max(),
            new { southern, northern });
        c.Check("order: the front tree is printed again over the copy", Pieces(side.Position + step).Any(p => p.levels == 0));
        View(1, 0, 0, 11);
        var blue = GenConstruct.PlaceBlueprintForBuild(ThingDefOf.Wall, stand, m, Rot4.North, Faction.OfPlayer, ThingDefOf.WoodLog);
        foreach (var w in Shot("order-blueprint")) yield return w; var b1 = shot;
        blue.Destroy(); foreach (var w in Shot("order-noblueprint")) yield return w;
        int seen = 0; Each(CellRect.SingleCell(stand), q => true, i => { if (Far(b1.px[i], shot.px[i]) > 8) seen++; });
        c.Check("order: blueprints draw over copies", seen > 500, new { seen });
        // At the screen's border: the trunks are off the bottom, the copies stay.
        View(1, -4, 14.2f, 11); foreach (var w in Shot("border")) yield return w; var edge = shot;
        Setting(false); foreach (var w in Shot("border-off")) yield return w;
        int kept = 0; Each(R(-7, 3, 6, 3, 1), q => true, i => { if (Far(edge.px[i], shot.px[i]) > 12) kept++; });
        c.Check("order: copies stay when their trunks leave the screen", kept > 500, new { kept });
        Setting(true);
    }

    IEnumerable<bool> Perf()
    {
        Reset(); Size(oak, 3f); Size(pine, 5f);
        // Every fourth column is open five cells deep, and each cell of the ground there has a tree.
        for (int k = 1; k <= 3; k++) foreach (var q in CellRect.CenteredOn(mid, 18)) if ((q.x & 3) != 0 || (q.z & 7) > 4) m.terrainGrid.SetTerrain(q + step * k, TerrainDefOf.WoodPlankFloor);
        int trees = 0; foreach (var q in CellRect.CenteredOn(mid, 18)) if ((q.x & 3) == 0 && (q.z & 7) <= 4) { Tree((trees++ & 1) == 0 ? pine : oak, q); }
        Prefs.PlantWindSway = true;
        double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        foreach (int up in new[] { 1, 3 })
        {
            View(up, 0, 0, 18); foreach (var w in Frames(60)) yield return w;
            for (int sample = 0; sample < 5; sample++)
            {
                long pass = ABStacked.TotalPassTicks, frames = ABStacked.PassFrames, sect = ABStacked.SectionTicks;
                foreach (var w in Frames(60)) yield return w;
                double n = Math.Max(1, ABStacked.PassFrames - frames);
                c.Event("perf-frame", new { up, sample, passMs = (ABStacked.TotalPassTicks - pass) * ms / n, sectionMs = (ABStacked.SectionTicks - sect) * ms / n,
                    keptSections = ABStackedWaylith.KeptSections, liveSections = ABStackedWaylith.LiveSections, commands = ABStackedWaylith.Commands, items = ABStackedWaylith.Items });
            }
        }
        // Times every section's layer, then every section's things, whose reprint also looks for overhangs.
        var sections = Layers().Select(l => (Section)AccessTools.Field(typeof(SectionLayer), "section").GetValue(l)).ToList();
        foreach (var type in new[] { LayerType, typeof(SectionLayer_ThingsGeneral) })
            for (int sample = 0; sample < 8; sample++)
            {
                var times = new List<double>();
                foreach (var s in sections) { var l = s.GetLayer(type); var sw = System.Diagnostics.Stopwatch.StartNew(); l.Regenerate(); times.Add(sw.Elapsed.TotalMilliseconds); }
                int verts = sections.Sum(s => Layer(s).subMeshes.Sum(q => q.verts.Count));
                c.Event("perf-rebuild", new { type = type.Name, sample, trees, verts, sections = sections.Count, totalMs = times.Sum(), worstMs = times.Max() });
                foreach (var w in Frames(5)) yield return w;
            }
        foreach (var w in Shot("perf")) yield return w;
    }

    public override void Assert(Context c)
    {
        c.Check("the scenario ran to its end", finished);
        c.Check("stacked rendering stayed on", ABStacked.On);
    }

    public override void Teardown(Context c)
    {
        Patches.UnpatchAll(Patches.Id);
        throwing = null; expectError = false;
        Prefs.PlantWindSway = oldSway; ABStacked.DropShadow = oldDropShadow;
        if (oak != null) oak.plant.visualSizeRange = oldOak;
        if (pine != null) pine.plant.visualSizeRange = oldPine;
        ABMod.Settings.crownsOverEdges = oldSetting; ABMod.Settings.depthFalloffPerLevel = oldFalloff;
    }
}
