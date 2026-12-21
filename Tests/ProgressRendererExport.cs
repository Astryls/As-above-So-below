// Append this file to StackedRender.cs for the RWTF adapter. See docs/PROGRESS_RENDERER.md.
namespace ProgressRendererTests
{
    using ProgressRenderer;

    public sealed class ScheduledExport : Rwtf.Scenario
    {
        public override string Id => "aasb.progress-scheduled-export";
        public override string Intent => "Verify scheduled image content, crop smoothing and ordinary fallback on a loaded banded colony";
        public override string EvidenceLevel => "direct-api";
        public override string ProgressionMode => "native-frames-v1";
        public override string[] SupportedGameVersions => new[] { "1.7" };
        public override string[] RequiredPackages => new[] { "neptimus7.progressrenderer", "astryl.AsAboveSoBelow2" };
        public override FixtureProvider Fixture => new ExportFixture();

        private sealed class ExportFixture : FixtureProvider
        {
            private readonly StackedFixture colony = new();
            private int owner;
            public override FixtureContract Contract => colony.Contract;
            public override void Prepare(Context c)
            {
                if (!Path.IsPathFullyQualified(c.Output) || c.Output != Environment.GetEnvironmentVariable("RWTF_OUTPUT"))
                    throw new InvalidOperationException("Expected the framework's disposable output directory.");
                PrModSettings.ExportPath = Path.Combine(c.Output, "unexpected");
                GameComponentProgressManager.Enabled = false;
            }
            public override void Setup(Context c)
            {
                colony.Setup(c);
                owner = c.Map.uniqueID;
            }
            public override void Validate(Context c, string stage)
            {
                var home = Find.Maps.SingleOrDefault(m => m.uniqueID == owner);
                var bands = ABBands.CompOf(home);
                bool valid = home != null && home.IsPlayerHome && home.Size.x == int.Parse(c.Parameter("width", "126")) &&
                    bands is { Banded: true } && bands.bandCount == 1 + StackedFixture.Lower(c) + StackedFixture.Upper(c) &&
                    bands.surfaceBand == StackedFixture.Lower(c);
                c.Check("export owner fixture " + stage, valid);
                c.Event("fixture-validation", new { stage, supported = true, passed = valid, invariants = Contract.Invariants });
            }
        }

        private int density = 32;
        private static readonly string[] ScheduledStages =
        {
            "background-concrete", "background-wood", "background-restored", "same-level",
            "manual-surface", "scheduled-surface", "mixed-home", "mixed-home-repeat", "retry"
        };
        private static readonly string[] EdgeStages = { "edge-start", "edge-first", "edge-second", "edge-end" };
        private static readonly int[] EdgeHeights = { 832, 842, 853, 864 };
        private static readonly string[] RimStages = { "rim-cold", "rim-warm", "rim-drop-off", "rim-engine-off", "rim-restored" };
        private static readonly FieldInfo LastHour = AccessTools.Field(typeof(MapComponent_RenderManager), "lastRenderedHour");
        private static readonly FieldInfo Counter = AccessTools.Field(typeof(MapComponent_RenderManager), "lastRenderedCounter");
        private static readonly FieldInfo TargetStartZ = AccessTools.Field(typeof(MapComponent_RenderManager), "rsTargetStartZ");
        private static readonly FieldInfo QueueBusy = AccessTools.Field(typeof(ProgressRenderer.Utils), "_isProcessing");
        private static readonly FieldInfo EncodingTask = AccessTools.Field(typeof(MapComponent_RenderManager), "encodingTask");
        private readonly List<Designation> markers = new();
        private readonly List<CaptureSavedInfo> saved = new();
        private readonly Stopwatch deadline = new();
        private StackedPixels.Image concrete, wood, restored, ordinary;
        private string[] stages;
        private Map map, player;
        private ABBandMap bands;
        private MapComponent_RenderManager manager;
        private IntVec3 patch;
        private CellRect lower, upper, shifted, smoothed, mixed;
        private int frame, stage, clock, originalClock, previousCounter, originalLevel;
        private float previousTarget;
        private Vector3 camera;
        private CellRect view;
        private bool issued, zones, roof, configured, comparison, expectFresh;
        private Material reader;
        private readonly List<LayerSubMesh> signals = new();
        private bool edge, rim, originalDropShadow, originalDrawShadows, warmedRim;
        private float previousClearAlpha;
        private int warmFrames, liveRedirects;
        private StackedPixels.Image edgeConcrete, edgeWood, coldRim;
        private string startup;
        private WorkerFault fault;
        private static ScheduledExport observing;
        private readonly Harmony observer = new("local.aasb.export.route");
        private int stackedSubmissions;
        private string Stage => stages[stage];
        private bool Manual => Stage == "manual-surface";
        private bool Mixed => Stage.StartsWith("mixed-home", StringComparison.Ordinal);
        private bool Busy => manager.Rendering || (bool)QueueBusy.GetValue(null) ||
            EncodingTask.GetValue(manager) is System.Threading.Tasks.Task { IsCompleted: false };

        private static bool SkipAncientShrines() => false;

        private static Map Foreground(Context c, Map owner)
        {
            if (c.Parameter("second", "0") != "1") return StackedFixture.Other;
            int tile = Enumerable.Range(0, Find.WorldGrid.TilesCount)
                .First(i => !Find.WorldGrid[i].WaterCovered && !Find.WorldObjects.AnyWorldObjectAt(i) &&
                    Find.WorldGrid[i].PrimaryBiome == owner.Biome && Find.WorldGrid[i].hilliness == Hilliness.Mountainous);
            var parent = (MapParent)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            parent.Tile = tile;
            parent.SetFaction(Faction.OfPlayer);
            Find.WorldObjects.Add(parent);
            var method = AccessTools.Method(typeof(GenStep_ScatterShrines), "ScatterAt");
            var fixture = new Harmony("local.aasb.progress.foreground");
            fixture.Patch(method, prefix: new HarmonyMethod(typeof(ScheduledExport), nameof(SkipAncientShrines)));
            try
            {
                c.Event("intervention", new { purpose = "Omit shrine spawning in the extra one-faction fixture", tile });
                return MapGenerator.GenerateMap(new IntVec3(126, 1, 126), parent, parent.MapGeneratorDef);
            }
            finally { fixture.Unpatch(method, HarmonyPatchType.Prefix, fixture.Id); }
        }

        public override void Setup(Context c)
        {
            map = c.Map;
            bands = ABBands.CompOf(map);
            string foreground = c.Parameter("foreground", "background");
            comparison = c.Parameter("mixedComparison", "0") == "1";
            expectFresh = foreground == "unbanded";
            edge = c.Parameter("smoothedEdge", "0") == "1";
            rim = c.Parameter("atlasRim", "0") == "1";
            startup = c.Parameter("startup", "");
            string faultMode = c.Parameter("workerFault", "");
            if (faultMode != "") fault = new WorkerFault(faultMode);
            bool scene = c.Parameter("selectedReader", "0") == "1";
            stages = scene ? new[] { "reader-red", "reader-green", "reader-restored" } : rim ? RimStages : edge ? EdgeStages : comparison ? new[] { "mixed-home", "mixed-home-repeat" } :
                startup != "" ? new[] { "startup-ordinary" } : fault != null ? new[] { "worker-fault", "worker-next" } :
                foreground == "owner"
                ? new[] { "background-concrete", "reference-wood", "mixed-home", "mixed-home-repeat", "retry" }
                : ScheduledStages;
            player = foreground == "owner" ? map : expectFresh ? StackedFixture.Other : Foreground(c, map);
            manager = map.GetComponent<MapComponent_RenderManager>();
            Require(Find.Maps.Contains(player) && map.IsPlayerHome && bands.BandExists(bands.surfaceBand + 1),
                "Expected a loaded home colony with a level above.");
            manager.AutomaticRenderingEnabled = false;
            foreach (Map resident in Find.Maps)
                resident.GetComponent<MapComponent_RenderManager>().AutomaticRenderingEnabled = false;
            originalClock = Find.TickManager.gameStartAbsTick;
            originalLevel = ABMod.Settings.progressRendererLevel;
            originalDropShadow = ABStacked.DropShadow;
            originalDrawShadows = DebugViewSettings.drawShadows;
            configured = true;
            ABMod.Settings.progressRendererLevel = ProgressRendererCompat.LevelViewed;
            if (startup != "") CheckStartup(c, startup);
            PrModSettings.RenderFeedback = RenderFeedback.None;
            PrModSettings.FrameHomeArea = false;
            PrModSettings.ScaleOutputImage = false;
            if (scene || fault?.Second == true) density = 130;
            PrModSettings.PixelsPerCell = density;
            PrModSettings.JPGQuality = 93;
            PrModSettings.ExcludedHours = 0;
            PrModSettings.SmoothRenderAreaSteps = 1;
            PrModSettings.RenderWeather = false;
            PrModSettings.RenderGameConditions = false;
            PrModSettings.CreateSubdirs = false;

            var offset = IntVec3.North * bands.Slot;
            var interior = bands.RectOfBand(bands.surfaceBand).ContractedBy(25);
            patch = interior.Cells.OrderBy(cell => (cell - interior.CenterCell).LengthHorizontalSquared)
                .First(cell => CellRect.CenteredOn(cell, 6).Cells.All(q => q.GetEdifice(map) == null &&
                    !q.GetTerrain(map).IsWater && !q.Roofed(map) && (q + offset).GetTerrain(map) == ABDefOf.AB_OpenAir));
            if (edge)
            {
                Require(map.Size.x == 126 && bands.RectOfBand(bands.surfaceBand + 1).Contains(new IntVec3(0, 0, 300)) &&
                    bands.RectOfBand(bands.surfaceBand + 1).Contains(new IntVec3(125, 0, 326)),
                    "The 126-cell edge test needs rows 300 through 326 on the same upper level.");
                patch = new IntVec3(63, 0, 314 - offset.z);
            }
            foreach (var cell in CellRect.CenteredOn(patch, 6))
            {
                foreach (var position in new[] { cell, cell + offset })
                {
                    foreach (var thing in position.GetThingList(map).ToArray())
                        if (thing is not Pawn && thing.def.destroyable) thing.Destroy(DestroyMode.Vanish);
                    map.roofGrid.SetRoof(position, null);
                    map.fogGrid.Unfog(position);
                    map.snowGrid.SetDepth(position, 0);
                }
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Concrete);
                if (edge) map.terrainGrid.SetTerrain(cell + offset, ABDefOf.AB_OpenAir);
            }
            // Keep the color reference and reader outside the control floor's shadow.
            foreach (var cell in CellRect.CenteredOn(patch + offset + IntVec3.East * (scene ? 5 : 4), scene ? 0 : 1))
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Concrete);
            if (rim)
            {
                Require(expectFresh, "The atlas rim test needs an unbanded foreground before the first capture.");
                var cell = patch + offset;
                map.terrainGrid.SetTerrain(cell, ABDefOf.AB_MountainTop);
                var isAtlas = AccessTools.Method(typeof(SectionLayer_ABMountainCap), "IsAtlasRimCell");
                Require((bool)isAtlas.Invoke(null, new object[] { map, bands, cell }), "Expected an actual atlas rim cell.");
            }

            lower = CellRect.CenteredOn(patch, 6);
            upper = fault?.Second == true ?
                new CellRect(patch.x - 37, patch.z + offset.z - 3, 75, 7) : CellRect.CenteredOn(patch + offset, 6);
            if (scene)
            {
                upper = new CellRect(patch.x - 62, patch.z + offset.z - 3, 75, 7);
                Require(upper.minX >= 0 && upper.maxX < map.Size.x, "Expected the pinned wide reader crop.");
                InstallReaders(offset);
            }
            shifted = CellRect.CenteredOn(patch + offset + IntVec3.East * 4, 6);
            smoothed = CellRect.CenteredOn(patch + offset + IntVec3.East * 2, 6);
            mixed = CellRect.FromLimits(upper.minX, patch.z, upper.maxX, upper.maxZ);
            SetMarkers(lower, upper);
            ABBandView.SetBand(map, bands.surfaceBand + 1, false);
            c.ReleaseEnvironment();
            Current.Game.CurrentMap = player;
            c.Rebind(false);
            c.ConfigureEnvironment(new EnvironmentPolicy
            {
                Weather = "Clear", Storyteller = false, RandomDiseases = false,
                RandomMentalStates = false, SuppressWildlife = true
            });
            if (player != map && ABBands.CompOf(player) is { Banded: true } playerBands)
                ABBandView.SetBand(player, playerBands.surfaceBand, false);
            Require(Find.CurrentMap == player && (!expectFresh ||
                ABBands.CompOf(player)?.Banded != true && !ABStackedWaylith.Installed),
                "Expected the requested foreground and, for the fresh case, no gameplay renderer installation.");
            MapComponent_RenderManager.CaptureSaved += OnSaved;
            observing = this;
            var capture = typeof(MapComponent_RenderManager).Assembly.GetType("ProgressRenderer.CaptureRenderPass", true);
            observer.Patch(AccessTools.DeclaredMethod(capture, "Submit"),
                postfix: new HarmonyMethod(typeof(ScheduledExport), nameof(ObserveSubmission)));
            fault?.Install();
            c.Event("export-inputs", new
            {
                owner = map.uniqueID, foreground = player.uniqueID, foregroundBanded = ABBands.CompOf(player)?.Banded ?? false,
                version = VersionControl.CurrentVersionStringWithRev, aasb = typeof(ABBandView).Module.ModuleVersionId.ToString(),
                exporter = typeof(MapComponent_RenderManager).Module.ModuleVersionId.ToString(),
                liveRendererInstalled = ABStackedWaylith.Installed, exportHooks = ExportHookCount(),
                coverage = CoverageHooks()
            });
            if (expectFresh) Require(CoverageHooks() == default, "Idle exporter installed gameplay coverage.");
        }

        // StackedGrab1 from Tests/TestDefs returns half the sampled RGB and opaque alpha.
        private void InstallReaders(IntVec3 offset)
        {
            LayerSubMesh Plane(IntVec3 cell, Material material, float y)
            {
                var layer = map.mapDrawer.SectionAt(cell).GetLayer(typeof(StackedProbeLayer));
                var mesh = new LayerSubMesh(new Mesh(), material);
                layer.subMeshes.Add(mesh);
                foreach (var corner in new[] { (0, 0), (0, 1), (1, 1), (1, 0) })
                {
                    mesh.verts.Add(new Vector3(cell.x + corner.Item1, y, cell.z + corner.Item2));
                    mesh.uvs.Add(new Vector3(corner.Item1, corner.Item2, 0));
                }
                mesh.tris.AddRange(new[] { 0, 1, 2, 0, 2, 3 });
                mesh.FinalizeMesh(MeshParts.All);
                return mesh;
            }
            reader = new Material(DefDatabase<ShaderDef>.GetNamed("StackedGrab1").Shader);
            foreach (int dx in new[] { 0, 2, 5 })
            {
                var cell = patch + IntVec3.East * dx;
                signals.Add(Plane(cell, Signal(Color.red), 6f));
                if (dx == 5) Plane(cell + offset, Signal(Color.blue), 6f);
                if (dx != 0) Plane(cell + offset, reader, 7f);
            }
        }

        private static Material Signal(Color color) =>
            MaterialPool.MatFrom(BaseContent.WhiteTex, ShaderDatabase.Cutout, color, 2400);

        private void CheckReader(Context c, StackedPixels.Image image)
        {
            Require(stackedSubmissions == 1 && image.w == 9750 && image.h == 910, "Expected one tiled stacked export.");
            bool green = stage == 1;
            // The direct control is in tile one. Both readers are in the 1558-wide second tile.
            int good = 0;
            for (int y = 423; y < 487; y++)
                for (int x = 8093; x < 8157; x++)
                {
                    int i = y * image.w + x;
                    var direct = image.px[i];
                    var open = image.px[i + 260];
                    var covered = image.px[i + 650];
                    if (direct.a == 255 && open.a == 255 && covered.a == 255 &&
                        (green ? direct.g > 160 && direct.r < 8 : direct.r > 160 && direct.g < 8) &&
                        Math.Abs(2 * open.r - direct.r) <= 4 && Math.Abs(2 * open.g - direct.g) <= 4 &&
                        open.b < 8 && covered.b > 80 && covered.b < 150 && covered.r < 8 && covered.g < 8) good++;
                }
            if (stage == 0) concrete = image;
            int drift = stage == 2 ? ChangedPixels(concrete, image, new RectInt(8093, 423, 714, 64), 0) : 0;
            c.Event("selected-reader", new { stage = Stage, good, drift, stackedSubmissions });
            c.Check("current lower signal, half-bright reader and opaque upper prefix " + Stage, good == 4096 && drift == 0);
        }

        private void SetMarkers(params CellRect[] rects)
        {
            foreach (var marker in markers) map.designationManager.RemoveDesignation(marker);
            markers.Clear();
            foreach (var crop in rects)
            {
                foreach (var cell in new[] { new IntVec3(crop.minX, 0, crop.minZ), new IntVec3(crop.maxX, 0, crop.maxZ) })
                {
                    var marker = new Designation(cell, DefDatabase<DesignationDef>.GetNamed("CornerMarker"));
                    map.designationManager.AddDesignation(marker);
                    markers.Add(marker);
                }
            }
        }

        private void OnSaved(CaptureSavedInfo info) => saved.Add(info);

        private static void ObserveSubmission()
        {
            var bridge = AccessTools.TypeByName("AsAboveSoBelow.ABProgressExport");
            if (bridge != null && ExportHookCount() != 0 && AccessTools.Field(bridge, "active").GetValue(null) != null)
                observing.stackedSubmissions++;
        }

        public override bool AdvanceNative(Context c)
        {
            if (stage == stages.Length) return true;
            if (rim && stage == 1 && !warmedRim && !VisitBandedColony(c)) return false;
            if (frame++ == 0)
            {
                deadline.Restart();
                stackedSubmissions = 0;
                if (reader != null)
                    foreach (var signal in signals) signal.material = Signal(stage == 1 ? Color.green : Color.red);
                if (Stage == "same-level") SetMarkers(lower, shifted);
                if (edge) SetMarkers(CellRect.FromLimits(0, 300, 125, stage == 0 ? 325 : 326));
                if (Mixed)
                {
                    SetMarkers(lower, upper);
                    map.areaManager.Home[patch] = true;
                    map.areaManager.Home[new IntVec3(upper.maxX, 0, upper.maxZ)] = true;
                }
                PrModSettings.FrameHomeArea = Mixed;
                PrModSettings.SmoothRenderAreaSteps = edge ? 2 : Mixed ? 0 : 1;
                PrModSettings.ExportPath = Path.Combine(c.Output, Stage);
                PrModSettings.Encoding = Stage == "background-wood" ? EncodingType.UnityJPG : EncodingType.UnityPNG;
                var terrain = Stage is "background-wood" or "reference-wood" or "mixed-home-repeat" or "retry" or "worker-next" or "edge-first" or "edge-end"
                    ? TerrainDefOf.WoodPlankFloor : TerrainDefOf.Concrete;
                foreach (var cell in CellRect.CenteredOn(patch, 2)) map.terrainGrid.SetTerrain(cell, terrain);
                if (rim)
                {
                    ABStacked.DropShadow = Stage != "rim-drop-off";
                    DebugViewSettings.drawShadows = Stage != "rim-engine-off";
                    previousClearAlpha = ClearAlpha();
                }
                int band = Stage is "manual-surface" or "scheduled-surface" ? bands.surfaceBand : bands.surfaceBand + 1;
                ABBandView.SetBand(map, band, false);
                previousCounter = (int)Counter.GetValue(manager);
                previousTarget = (float)TargetStartZ.GetValue(manager);
                clock = 10 * GenDate.TicksPerDay + 12 * GenDate.TicksPerHour;
                camera = Find.Camera.transform.position;
                view = Find.CameraDriver.CurrentViewRect;
                zones = Find.PlaySettings.showZones;
                roof = Find.PlaySettings.showRoofOverlay;
            }

            Require(deadline.Elapsed.TotalSeconds < 20 && frame < 3000, $"No completed file for {Stage}.");
            Find.TickManager.gameStartAbsTick = clock - Find.TickManager.TicksGame;
            if (frame < 30) return false;
            if (!issued)
            {
                camera = Find.Camera.transform.position;
                view = Find.CameraDriver.CurrentViewRect;
                if (expectFresh && !warmedRim)
                    Require(!ABStackedWaylith.Installed, "The gameplay renderer installed before the first background edit.");
                issued = true;
                if (Manual) manager.DoManualRendering(false);
                else
                {
                    LastHour.SetValue(manager, -999);
                    PrModSettings.TimeOfDay = MoreGenDate.HoursPassedInteger(clock, Find.WorldGrid.LongLatOf(map.Tile).x) % PrModSettings.Interval;
                    GameComponentProgressManager.Enabled = manager.AutomaticRenderingEnabled = true;
                }
                return false;
            }

            if (Busy) return false;
            if (fault != null)
            {
                if (Stage == "worker-fault")
                {
                    if (!fault.Retired) return false;
                    fault.CheckRetirement(c);
                    if (fault.Second)
                    {
                        var output = Path.Combine(c.Output, Stage);
                        Require(saved.Count == 0 && (!Directory.Exists(output) || !Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Any()),
                            "The partial stacked capture left an output file.");
                        Require(stackedSubmissions == 1, "The interrupted request must submit one committed stacked job.");
                        CheckView();
                        Require((int)Counter.GetValue(manager) == previousCounter + 1, "The failed job did not go through the scheduler.");
                        GameComponentProgressManager.Enabled = manager.AutomaticRenderingEnabled = false;
                        stage++;
                        frame = 0;
                        issued = false;
                        return false;
                    }
                }
                if (saved.Count < (Stage == "worker-fault" || fault.Second ? 1 : 2)) return false;
            }
            else if (saved.Count <= stage) return false;
            GameComponentProgressManager.Enabled = manager.AutomaticRenderingEnabled = false;
            var file = saved[^1];
            CellRect crop = edge ? stage switch
            {
                0 => CellRect.FromLimits(0, 300, 125, 325),
                3 => CellRect.FromLimits(0, 300, 125, 326),
                _ => CellRect.FromLimits(-1, 300, 126, 326)
            } : Stage switch
            {
                "same-level" => smoothed,
                "manual-surface" or "scheduled-surface" => lower,
                "mixed-home" or "mixed-home-repeat" => mixed,
                _ => upper
            };
            Require(saved.Count == stage + 1 - (fault?.Second == true ? 1 : 0) && file.MapId == map.uniqueID &&
                file.MapBounds.Equals(crop), $"Wrong owner or crop for {Stage}: {file.MapBounds} expected {crop}.");
            Require((int)Counter.GetValue(manager) == previousCounter + (Manual ? 0 : 1), $"Wrong queue route for {Stage}.");
            Require(!Manual || (float)TargetStartZ.GetValue(manager) == previousTarget, "Manual capture changed automatic smoothing history.");
            CheckView();

            var image = StackedPixels.Load(file.FilePath);
            Require(image != null && image.w == (edge ? 4032 : crop.Width * density) &&
                image.h == (edge ? EdgeHeights[stage] : crop.Height * density), $"Wrong image dimensions for {Stage}.");
            if (expectFresh && !warmedRim)
                Require(CoverageHooks() == default, "A background export left gameplay coverage hooks installed.");
            var sample = new RectInt((patch.x - crop.minX - 1) * density,
                (upper.CenterCell.z - crop.minZ - 1) * density, 3 * density, 3 * density);
            int projected = -1, nativeSurface = -1, lowerSolid = -1, upperSolid = -1;
            var solid = new RectInt(sample.x + 4 * density, sample.y, sample.width, sample.height);
            switch (Stage)
            {
                case "reader-red":
                case "reader-green":
                case "reader-restored":
                    CheckReader(c, image);
                    break;
                case "edge-start":
                case "edge-first":
                case "edge-second":
                case "edge-end":
                    CheckEdge(c, image);
                    break;
                case "rim-cold":
                case "rim-warm":
                case "rim-drop-off":
                case "rim-engine-off":
                case "rim-restored":
                    CheckRim(c, image, sample);
                    break;
                case "background-concrete":
                    Require(stackedSubmissions == 1 && SolidPixels(image, sample) >= sample.width * sample.height * 99 / 100,
                        "Expected one stacked request with visible concrete below.");
                    concrete = image;
                    break;
                case "reference-wood": wood = image; break;
                case "background-wood":
                    wood = image;
                    Require(ChangedPixels(concrete, wood, sample, 12) == sample.width * sample.height,
                        "The scheduled JPG did not show the lower-floor edit.");
                    Require(ExportHookCount() == 6 && stackedSubmissions == 1 && (!expectFresh || !ABStackedWaylith.Installed),
                        "Scheduled capture must use the installed export hooks without needing a gameplay renderer.");
                    break;
                case "background-restored": restored = image; break;
                case "mixed-home":
                    Require(stackedSubmissions == 0, "A mixed crop must use the ordinary worker route.");
                    ordinary = image;
                    break;
                case "mixed-home-repeat":
                    projected = ChangedPixels(ordinary, image, sample, 8);
                    var native = new RectInt(sample.x, (patch.z - crop.minZ) * density, sample.width, sample.height);
                    nativeSurface = ChangedPixels(ordinary, image, native, 8);
                    lowerSolid = Math.Min(SolidPixels(ordinary, native), SolidPixels(image, native));
                    upperSolid = Math.Min(SolidPixels(ordinary, solid), SolidPixels(image, solid));
                    Require(stackedSubmissions == 0, "A mixed crop must use the ordinary worker route.");
                    if (!comparison)
                    {
                        Require(projected == 0, "The mixed crop projected a lower edit into the upper opening.");
                        int nativePixels = native.width * native.height;
                        Require(nativeSurface == nativePixels && lowerSolid >= nativePixels - nativePixels / 100,
                            "The mixed crop lost solid terrain or the edit at its native surface rows.");
                        Require(upperSolid == solid.width * solid.height && ChangedPixels(ordinary, image, solid, 0) == 0,
                            "The fixed upper solid strip must appear in both mixed crops.");
                    }
                    break;
                case "retry":
                    Require(stackedSubmissions == 1 && ChangedPixels(wood, image, sample, 12) == 0 &&
                        ChangedPixels(concrete, image, sample, 12) == sample.width * sample.height,
                        "The next unambiguous stacked export must show current wood and reject stale concrete.");
                    break;
                case "worker-fault":
                case "worker-next":
                    Require(stackedSubmissions == (Stage == "worker-fault" ? 1 : 0) &&
                        fault.Retired && fault.StackedTiles == (fault.Second ? 2 : 0) &&
                        SolidPixels(image, solid) == solid.width * solid.height && SolidPixels(image, sample) == 0,
                        "Expected ordinary output with a solid upper strip, an open upper center, and no worker retry.");
                    break;
                case "startup-ordinary":
                    Require(ExportHookCount() == 0 && SolidPixels(image, solid) == solid.width * solid.height &&
                        SolidPixels(image, sample) == 0, "The original exporter must still save the ordinary upper image.");
                    break;
            }
            c.Event("scheduled-file", new
            {
                stage = Stage, manual = Manual, foreground = player.uniqueID, file.MapId, file.FilePath,
                crop = new[] { crop.minX, crop.minZ, crop.maxX, crop.maxZ }, image.w, image.h,
                projected, nativeSurface, lowerSolid, upperSolid, liveRendererInstalled = ABStackedWaylith.Installed,
                exportHooks = ExportHookCount(), stackedSubmissions, coverage = CoverageHooks(),
                sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.FilePath)))
            });
            stage++;
            frame = 0;
            issued = false;
            return stage == stages.Length;
        }

        public override void Assert(Context c)
        {
            var center = new RectInt(5 * density, 5 * density, 3 * density, 3 * density);
            if (stages == ScheduledStages)
            {
                c.Check("scheduled JPG shows the lower edit", ChangedPixels(concrete, wood, center, 12) == center.width * center.height);
                c.Check("scheduled PNG restores the same lower pixels", ChangedPixels(concrete, restored, center, 0) == 0);
            }
            c.Check("all successful requests produced a real file",
                stage == stages.Length && saved.Count == stages.Length - (fault?.Second == true ? 1 : 0));
            Teardown(c);
        }

        public override void AfterReload(Context c) =>
            c.Check("continued with a fresh loaded colony", !ReferenceEquals(c.Map, player) && !ABStacked.InPassNow);

        public override void Teardown(Context c)
        {
            if (!configured) return;
            configured = false;
            observer.UnpatchAll(observer.Id);
            observing = null;
            fault?.Uninstall();
            if (reader != null) UnityEngine.Object.Destroy(reader);
            MapComponent_RenderManager.CaptureSaved -= OnSaved;
            PrModSettings.FrameHomeArea = false;
            GameComponentProgressManager.Enabled = manager.AutomaticRenderingEnabled = false;
            ABMod.Settings.progressRendererLevel = originalLevel;
            ABStacked.DropShadow = originalDropShadow;
            DebugViewSettings.drawShadows = originalDrawShadows;
            Find.TickManager.gameStartAbsTick = originalClock;
        }

        private void CheckView()
        {
            var compat = typeof(ProgressRendererCompat);
            Require(Find.CurrentMap == player && Find.Camera.transform.position == camera && Find.CameraDriver.CurrentViewRect.Equals(view) &&
                Find.PlaySettings.showZones == zones && Find.PlaySettings.showRoofOverlay == roof &&
                AccessTools.Field(compat, "pinnedMap").GetValue(null) == null &&
                AccessTools.Field(compat, "PhysicalExportRows")?.GetValue(null) is not true &&
                !ABStacked.InPassNow && ABStacked.PassFailures == 0, $"Gameplay state changed during {Stage}.");
        }

        private static int ChangedPixels(StackedPixels.Image first, StackedPixels.Image second, RectInt area, int tolerance)
            => ChangedPixels(first, second, area, area, tolerance);

        private static int ChangedPixels(StackedPixels.Image first, StackedPixels.Image second, RectInt source, RectInt area, int tolerance)
        {
            Require(source.width == area.width && source.height == area.height && source.xMin >= 0 && source.yMin >= 0 &&
                source.xMax <= first.w && source.yMax <= first.h && area.xMin >= 0 && area.yMin >= 0 &&
                area.xMax <= second.w && area.yMax <= second.h, "The export sample must use image coordinates.");
            int changed = 0;
            for (int y = area.yMin; y < area.yMax; y++)
                for (int x = area.xMin; x < area.xMax; x++)
                {
                    var a = first.px[(source.y + y - area.y) * first.w + source.x + x - area.x];
                    var b = second.px[y * second.w + x];
                    if (Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b))) > tolerance)
                        changed++;
                }
            return changed;
        }

        private static int SolidPixels(StackedPixels.Image image, RectInt area)
        {
            int solid = 0;
            for (int y = area.yMin; y < area.yMax; y++)
                for (int x = area.xMin; x < area.xMax; x++)
                {
                    var pixel = image.px[y * image.w + x];
                    if (pixel.a >= 250 && Math.Max(pixel.r, Math.Max(pixel.g, pixel.b)) > 40) solid++;
                }
            return solid;
        }

        private static int ExportHookCount() => Harmony.GetAllPatchedMethods()
            .Count(method => Harmony.GetPatchInfo(method)?.Owners.Contains("astryl.asabovesobelow.export.rev893") == true);

        private readonly record struct CoverageCount(int Prefixes, int Finalizers);

        private static CoverageCount CoverageHooks()
        {
            const string owner = "astryl.asabovesobelow.stackedview";
            var method = AccessTools.DeclaredMethod(typeof(Waylith.Rendering.MeshPipelineCache), "GetOrCreatePipeline");
            var info = Harmony.GetPatchInfo(method);
            return new CoverageCount(info?.Prefixes.Count(p => p.owner == owner) ?? 0,
                info?.Finalizers.Count(p => p.owner == owner) ?? 0);
        }

        private void CheckEdge(Context c, StackedPixels.Image image)
        {
            // Metadata rounds outwards. The projection remains centred on the original
            // crop, so sample inside the uniform test pads using the native pixel origin.
            var sample = new RectInt(patch.x * density, 14 * density, density, density);
            var control = new RectInt(sample.x + 4 * density, sample.y, density, density);
            int count = density * density;
            if (stage == 0) edgeConcrete = image;
            if (stage == 1) edgeWood = image;
            int edited = ChangedPixels(edgeConcrete, image, sample, 8);
            int sameTerrain = ChangedPixels(stage % 2 == 0 ? edgeConcrete : edgeWood, image, sample, 8);
            int upperChanged = ChangedPixels(edgeConcrete, image, control, 8);
            c.Event("smoothed-edge", new { stage = Stage, stackedSubmissions, edited, sameTerrain, upperChanged });
            Require(stackedSubmissions == 1 && SolidPixels(image, sample) >= count * 99 / 100 &&
                SolidPixels(image, control) == count && sameTerrain <= count / 20 && upperChanged <= count / 20 &&
                (stage % 2 == 0 || edited >= count * 95 / 100),
                "Smoothed edge crop must retain the upper strip and show the current lower terrain.");
        }

        private static float ClearAlpha() =>
            (AccessTools.Field(typeof(SectionLayer_ABMountainCap), "clearMat").GetValue(null) as Material)?.color.a ?? 0f;

        private void CheckRim(Context c, StackedPixels.Image image, RectInt opening)
        {
            var sample = new RectInt(opening.x + density, opening.y + density, density, density);
            var openNeighbor = new RectInt(opening.x - density, opening.y - density, density, density);
            var solidNeighbor = new RectInt(sample.x + 3 * density, sample.y, density, density);
            if (Stage == "rim-cold") coldRim = image;
            int changed = ChangedPixels(coldRim, image, sample, 0);
            int strongChange = ChangedPixels(coldRim, image, sample, 8);
            int neighbor = ChangedPixels(coldRim, image, openNeighbor, 0);
            int solid = ChangedPixels(coldRim, image, solidNeighbor, 0);
            bool shadows = ABStacked.DropShadow && DebugViewSettings.drawShadows;
            c.Event("atlas-rim", new { stage = Stage, changed, strongChange, neighbor, solid, shadows,
                ABStacked.DropShadow, DebugViewSettings.drawShadows, previousClearAlpha, clearAlpha = ClearAlpha() });
            Require(stackedSubmissions == 1 && solid == 0 &&
                (shadows ? changed == 0 && neighbor == 0 : strongChange > 0) && ClearAlpha() == previousClearAlpha &&
                previousClearAlpha == (warmedRim ? 0.3f : 0f),
                "Atlas coverage must follow the job's flags and preserve the live material and neighboring cell.");
        }

        private bool VisitBandedColony(Context c)
        {
            if (warmFrames++ == 0)
            {
                Require(CoverageHooks() == default && !ABStackedWaylith.Installed,
                    "Gameplay coverage must still be absent after the cold export retires.");
                liveRedirects = ABStackedWaylith.RedirectedFrames;
                c.ReleaseForNativeTransition();
                Current.Game.CurrentMap = map;
                c.AcquireNativeMap();
                ABBandView.SetBand(map, bands.surfaceBand + 1, false);
                Find.CameraDriver.SetRootPosAndSize(upper.CenterCell.ToVector3Shifted(), 8f);
                deadline.Restart();
                return false;
            }
            Require(warmFrames < 600 && deadline.Elapsed.TotalSeconds < 8, "Expected real redirected gameplay frames.");
            if (!ABStackedWaylith.Installed || ABStackedWaylith.RedirectedFrames <= liveRedirects + 2) return false;
            var coverage = CoverageHooks();
            Require(coverage == new CoverageCount(1, 1) && ClearAlpha() == 0.3f && ABStacked.On,
                "Viewing the banded colony must install exactly one gameplay coverage pair and warm the rim material.");
            c.Event("live-coverage-installed", new { coverage, redirected = ABStackedWaylith.RedirectedFrames - liveRedirects });
            c.ReleaseForNativeTransition();
            Current.Game.CurrentMap = player;
            c.AcquireNativeMap();
            c.ConfigureEnvironment(new EnvironmentPolicy
            {
                Weather = "Clear", Storyteller = false, RandomDiseases = false,
                RandomMentalStates = false, SuppressWildlife = true
            });
            return warmedRim = true;
        }

        private static void CheckStartup(Context c, string mode)
        {
            const string owner = "astryl.asabovesobelow.export.rev893";
            int initially = ExportHookCount();
            var bridge = AccessTools.TypeByName("AsAboveSoBelow.ABProgressExport");
            var setter = AccessTools.PropertySetter(typeof(MapComponent_RenderManager), "Rendering");
            var retry = AccessTools.DeclaredMethod(typeof(ProgressRendererCompat), "InstallStackedExport");
            int partial = 0;
            bool removed = false;
            if (mode is "missing" or "rollback")
            {
                Require(initially == 6, "The supported startup control requires all six export targets first.");
                new Harmony(owner).UnpatchAll(owner);
                AccessTools.Field(bridge, "enabled").SetValue(null, false);
                AccessTools.Field(typeof(ProgressRendererCompat), "ResolveCaptureBand").SetValue(null, null);
                var control = new Harmony("local.aasb.export.startup");
                if (mode == "missing")
                {
                    var pass = typeof(MapComponent_RenderManager).Assembly.GetType("ProgressRenderer.CaptureRenderPass", true);
                    var prerequisite = AccessTools.Inner(pass, "RetainMeshBuffers");
                    var target = (MethodBase)AccessTools.DeclaredMethod(prerequisite, "TargetMethod").Invoke(null, null);
                    var prefix = AccessTools.DeclaredMethod(prerequisite, "Prefix");
                    var original = Harmony.GetPatchInfo(target).Prefixes.Single(p => p.PatchMethod == prefix);
                    var exporter = new Harmony(original.owner);
                    exporter.Unpatch(target, prefix);
                    removed = Harmony.GetPatchInfo(target)?.Prefixes.Any(p => p.PatchMethod == prefix) != true;
                    try { retry.Invoke(null, null); }
                    finally { exporter.Patch(target, prefix: new HarmonyMethod(prefix)); }
                    Require(removed, "The initializer must see an actually missing exporter prerequisite.");
                }
                else
                {
                    var target = AccessTools.DeclaredMethod(typeof(Harmony), nameof(Harmony.Patch));
                    try
                    {
                        control.Patch(target, prefix: new HarmonyMethod(typeof(ScheduledExport), nameof(InterruptInstall)));
                        retry.Invoke(null, null);
                        partial = hooksBeforeInstallFault;
                    }
                    finally { control.UnpatchAll(control.Id); }
                    Require(partial > 0, "Expected initialized targets before the injected failure.");
                }
            }
            else Require(mode is "mismatch" or "initializer" && initially == 0,
                "This control requires a refused startup with zero export targets.");
            bool legacy = Harmony.GetPatchInfo(setter).Owners.Contains(HarmonyBoot.Harmony.Id);
            Require(legacy && ExportHookCount() == 0, "Startup refusal must preserve the original bridge and shared Harmony owner.");
            c.Event("startup-refusal", new { mode, initially, partial, removed, legacy, final = ExportHookCount() });
        }

        private static int hooksBeforeInstallFault;
        private static void InterruptInstall(Harmony __instance, MethodBase original)
        {
            if (__instance.Id != "astryl.asabovesobelow.export.rev893" || original.Name != "QueueRenderTile") return;
            hooksBeforeInstallFault = ExportHookCount();
            throw new InvalidOperationException("Controlled optional install interruption.");
        }

        private sealed class WorkerFault
        {
            private static readonly Type Bridge = AccessTools.TypeByName("AsAboveSoBelow.ABProgressExport");
            private static WorkerFault probe;
            private readonly Harmony hooks = new("local.aasb.export.worker-fault");
            private object job;
            private Waylith.Rendering.Texture2D image;
            private Waylith.Rendering.GpuTextureAllocation allocation;
            private readonly string mode;
            private int reachedFault;
            private bool checkedRetirement;
            public bool Second { get; }
            public int StackedTiles { get; private set; }
            public bool Retired => job != null && (bool)Read(job, "released") && Read(null, "active") == null &&
                (allocation == null || allocation.Image.IsNull() && allocation.ImageView.IsNull());

            internal WorkerFault(string mode)
            {
                Require(mode is "first" or "allocation" or "second" or "broken-second", "Unknown worker fault control.");
                this.mode = mode;
                Second = mode is "second" or "broken-second";
            }

            private static object Read(object instance, string field) => AccessTools.Field(Bridge, field).GetValue(instance);

            internal void Install()
            {
                Require(ExportHookCount() == 6, "The worker fault test requires the supported bridge.");
                probe = this;
                hooks.Patch(AccessTools.DeclaredMethod(Bridge, "VerifyRenderer"),
                    postfix: new HarmonyMethod(typeof(WorkerFault), nameof(BeforeAllocation)));
                if (mode == "allocation")
                    hooks.Patch(AccessTools.DeclaredMethod(Bridge, "Allocate"),
                        postfix: new HarmonyMethod(typeof(WorkerFault), nameof(AfterAllocation)));
                hooks.Patch(AccessTools.DeclaredMethod(AccessTools.Inner(Bridge, "Record"), "RecordStackedTile"),
                    prefix: new HarmonyMethod(typeof(WorkerFault), nameof(BeforeStackedTile)));
            }

            private static void BeforeAllocation(object __instance)
            {
                Require(probe.job == null && Read(__instance, "originalLists") != null,
                    "Expected one published job with its original draw lists intact.");
                probe.job = __instance;
                probe.image = (Waylith.Rendering.Texture2D)Read(__instance, "scratch");
                Require(probe.image.GpuResource == null, "The first worker check must precede private allocation.");
                if (probe.mode != "first") return;
                System.Threading.Volatile.Write(ref probe.reachedFault, 1);
                throw new InvalidOperationException("Controlled worker refusal before allocation.");
            }

            private static void AfterAllocation(Waylith.Rendering.Texture2D scratch)
            {
                Require(ReferenceEquals(scratch, probe.image) && scratch.GpuResource != null &&
                    Read(probe.job, "originalLists") != null && (int)Read(probe.job, "framesRecorded") == 0,
                    "Expected the reusable floor allocated while the original lists are intact.");
                probe.allocation = scratch.GpuResource;
                System.Threading.Volatile.Write(ref probe.reachedFault, 1);
                throw new InvalidOperationException("Controlled worker refusal after first private allocation.");
            }

            private static void BeforeStackedTile()
            {
                ++probe.StackedTiles;
                if (!probe.Second || probe.StackedTiles != 2) return;
                int expectedTiles = probe.mode == "broken-second" ? 2 : 1;
                Require((int)Read(probe.job, "framesRecorded") == expectedTiles && probe.image.GpuResource != null &&
                    Read(probe.job, "originalLists") == null,
                    "Expected the first tile recorded and a live private image before the second tile.");
                probe.allocation = probe.image.GpuResource;
                System.Threading.Volatile.Write(ref probe.reachedFault, 1);
                throw new InvalidOperationException("Controlled worker interruption before second stacked tile submission.");
            }

            internal void CheckRetirement(Context c)
            {
                if (checkedRetirement) return;
                Require(System.Threading.Volatile.Read(ref reachedFault) == 1,
                    "The controlled fault was never reached after its worker preconditions.");
                var task = (System.Threading.Tasks.Task)Read(job, "pending");
                Require(task.IsCompleted && task.IsFaulted == Second && image.GpuResource == null &&
                    ((System.Collections.IList)Read(job, "owned")).Count == 0 &&
                    ((System.Collections.IList)Read(job, "plans")).Count == 0 &&
                    (bool)Read(null, "stackingDisabled"), "The real worker must finish, release private state, and stop taking stacked jobs.");
                c.Event("worker-fault-retired", new { mode, Second, StackedTiles, reachedFault, task = task.Status.ToString(),
                    privateImageDetached = image.GpuResource == null, checkedNativeHandles = allocation != null });
                checkedRetirement = true;
            }

            internal void Uninstall()
            {
                hooks.UnpatchAll(hooks.Id);
                probe = null;
            }
        }

        private static void Require(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException(detail);
        }
    }
}
