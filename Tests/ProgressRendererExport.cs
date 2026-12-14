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
            startup = c.Parameter("startup", "");
            string faultMode = c.Parameter("workerFault", "");
            if (faultMode != "") fault = new WorkerFault(faultMode);
            stages = startup != "" ? new[] { "startup-ordinary" } : fault != null ? new[] { "worker-fault", "worker-next" } :
                comparison ? new[] { "mixed-home", "mixed-home-repeat" } : foreground == "owner"
                ? new[] { "mixed-home", "mixed-home-repeat", "retry" }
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
            configured = true;
            ABMod.Settings.progressRendererLevel = ProgressRendererCompat.LevelViewed;
            if (startup != "") CheckStartup(c, startup);
            PrModSettings.RenderFeedback = RenderFeedback.None;
            PrModSettings.FrameHomeArea = false;
            PrModSettings.ScaleOutputImage = false;
            if (fault?.Second == true) density = 130;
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
            }
            foreach (var cell in CellRect.CenteredOn(patch + offset + IntVec3.East * 4, 1))
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Concrete);

            lower = CellRect.CenteredOn(patch, 6);
            upper = fault?.Second == true ?
                new CellRect(patch.x - 37, patch.z + offset.z - 3, 75, 7) : CellRect.CenteredOn(patch + offset, 6);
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
                liveRendererInstalled = ABStackedWaylith.Installed, exportHooks = ExportHookCount()
            });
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
            if (frame++ == 0)
            {
                deadline.Restart();
                stackedSubmissions = 0;
                if (Stage == "same-level") SetMarkers(lower, shifted);
                if (Mixed)
                {
                    SetMarkers(lower, upper);
                    map.areaManager.Home[patch] = true;
                    map.areaManager.Home[new IntVec3(upper.maxX, 0, upper.maxZ)] = true;
                }
                PrModSettings.FrameHomeArea = Mixed;
                PrModSettings.SmoothRenderAreaSteps = Mixed ? 0 : 1;
                PrModSettings.ExportPath = Path.Combine(c.Output, Stage);
                PrModSettings.Encoding = Stage == "background-wood" ? EncodingType.UnityJPG : EncodingType.UnityPNG;
                var terrain = Stage is "background-wood" or "mixed-home-repeat" or "retry" or "worker-next"
                    ? TerrainDefOf.WoodPlankFloor : TerrainDefOf.Concrete;
                foreach (var cell in CellRect.CenteredOn(patch, 2)) map.terrainGrid.SetTerrain(cell, terrain);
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
                if (expectFresh && stage < 3)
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
            CellRect crop = Stage switch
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
            Require(image != null && image.w == crop.Width * density && image.h == crop.Height * density, $"Wrong image dimensions for {Stage}.");
            var sample = new RectInt((patch.x - crop.minX - 1) * density,
                (upper.CenterCell.z - crop.minZ - 1) * density, 3 * density, 3 * density);
            int projected = -1, nativeSurface = -1, lowerSolid = -1, upperSolid = -1;
            var solid = new RectInt(sample.x + 4 * density, sample.y, sample.width, sample.height);
            switch (Stage)
            {
                case "background-concrete": concrete = image; break;
                case "background-wood":
                    wood = image;
                    Require(ChangedPixels(concrete, wood, sample, 12) == sample.width * sample.height,
                        "The scheduled JPG did not show the lower-floor edit.");
                    Require(ExportHookCount() == 6 && stackedSubmissions == 1 && (!expectFresh || !ABStackedWaylith.Installed),
                        "Scheduled capture must use the installed export hooks without needing a gameplay renderer.");
                    break;
                case "background-restored": restored = image; break;
                case "mixed-home":
                    Require(comparison || stackedSubmissions == 0, "A mixed crop must use the ordinary worker route.");
                    ordinary = image;
                    break;
                case "mixed-home-repeat":
                    projected = ChangedPixels(ordinary, image, sample, 8);
                    var native = new RectInt(sample.x, (patch.z - crop.minZ) * density, sample.width, sample.height);
                    nativeSurface = ChangedPixels(ordinary, image, native, 8);
                    lowerSolid = Math.Min(SolidPixels(ordinary, native), SolidPixels(image, native));
                    upperSolid = SolidPixels(image, solid);
                    if (!comparison)
                    {
                        Require(stackedSubmissions == 0, "A mixed crop must use the ordinary worker route.");
                        Require(projected == 0, "The mixed crop projected a lower edit into the upper opening.");
                        int nativePixels = native.width * native.height;
                        Require(nativeSurface == nativePixels && lowerSolid >= nativePixels - nativePixels / 100,
                            "The mixed crop lost solid terrain or the edit at its native surface rows.");
                        Require(upperSolid == solid.width * solid.height && ChangedPixels(ordinary, image, solid, 0) == 0,
                            "The fixed upper solid strip must appear in both mixed crops.");
                    }
                    break;
                case "retry":
                    if (!comparison)
                    {
                        int changed = concrete != null ? ChangedPixels(concrete, image, sample, 8) :
                            ChangedPixels(ordinary, image, new RectInt(sample.x,
                                (upper.CenterCell.z - mixed.minZ - 1) * density, sample.width, sample.height), sample, 8);
                        Require(changed == sample.width * sample.height, "The next unambiguous export should show the lower edit.");
                        Require(stackedSubmissions == 1, "The next unambiguous export must submit a stacked job.");
                    }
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
                exportHooks = ExportHookCount(), stackedSubmissions,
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
            MapComponent_RenderManager.CaptureSaved -= OnSaved;
            PrModSettings.FrameHomeArea = false;
            GameComponentProgressManager.Enabled = manager.AutomaticRenderingEnabled = false;
            ABMod.Settings.progressRendererLevel = originalLevel;
            Find.TickManager.gameStartAbsTick = originalClock;
        }

        private void CheckView()
        {
            var compat = typeof(ProgressRendererCompat);
            Require(Find.CurrentMap == player && Find.Camera.transform.position == camera && Find.CameraDriver.CurrentViewRect.Equals(view) &&
                Find.PlaySettings.showZones == zones && Find.PlaySettings.showRoofOverlay == roof &&
                AccessTools.Field(compat, "pinnedMap").GetValue(null) == null &&
                AccessTools.Field(compat, "PhysicalExportMap")?.GetValue(null) == null &&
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
            private bool checkedRetirement;
            public bool Second { get; }
            public int StackedTiles { get; private set; }
            public bool Retired => job != null && (bool)Read(job, "released") && Read(null, "active") == null;

            internal WorkerFault(string mode)
            {
                Require(mode is "first" or "second", "Set workerFault to first or second.");
                Second = mode == "second";
            }

            private static object Read(object instance, string field) => AccessTools.Field(Bridge, field).GetValue(instance);

            internal void Install()
            {
                Require(ExportHookCount() == 6, "The worker fault test requires the supported bridge.");
                probe = this;
                hooks.Patch(AccessTools.DeclaredMethod(Bridge, "VerifyRenderer"),
                    prefix: new HarmonyMethod(typeof(WorkerFault), nameof(BeforeAllocation)));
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
                if (!probe.Second) throw new InvalidOperationException("Controlled worker refusal before allocation.");
            }

            private static void BeforeStackedTile()
            {
                ++probe.StackedTiles;
                if (!probe.Second || probe.StackedTiles != 2) return;
                Require((int)Read(probe.job, "framesRecorded") == 1 && probe.image.GpuResource != null,
                    "Expected the first tile recorded and a live private image before the second tile.");
                throw new InvalidOperationException("Controlled worker interruption before second stacked tile submission.");
            }

            internal void CheckRetirement(Context c)
            {
                if (checkedRetirement) return;
                var task = (System.Threading.Tasks.Task)Read(job, "pending");
                Require(task.IsCompleted && task.IsFaulted == Second && image.GpuResource == null &&
                    ((System.Collections.IList)Read(job, "owned")).Count == 0 &&
                    ((System.Collections.IList)Read(job, "plans")).Count == 0 &&
                    (bool)Read(null, "stackingDisabled"), "The real worker must finish, release private state, and stop taking stacked jobs.");
                c.Event("worker-fault-retired", new { Second, StackedTiles, task = task.Status.ToString(),
                    privateImageDetached = image.GpuResource == null });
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
