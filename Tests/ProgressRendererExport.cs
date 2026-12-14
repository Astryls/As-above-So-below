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
            public override FixtureContract Contract => colony.Contract;
            public override void Prepare(Context c)
            {
                if (!Path.IsPathFullyQualified(c.Output) || c.Output != Environment.GetEnvironmentVariable("RWTF_OUTPUT"))
                    throw new InvalidOperationException("Expected the framework's disposable output directory.");
                PrModSettings.ExportPath = Path.Combine(c.Output, "unexpected");
                GameComponentProgressManager.Enabled = false;
            }
            public override void Setup(Context c) => colony.Setup(c);
            public override void Validate(Context c, string stage) => colony.Validate(c, stage);
        }

        private const int Density = 32;
        private static readonly string[] Stages =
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
        private Map map, player;
        private ABBandMap bands;
        private MapComponent_RenderManager manager;
        private IntVec3 patch;
        private CellRect lower, upper, shifted, smoothed, mixed;
        private int frame, stage, clock, originalClock, previousCounter, originalLevel;
        private float previousTarget;
        private Vector3 camera;
        private bool issued, zones, roof, configured;
        private string Stage => Stages[stage];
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
            player = Foreground(c, map);
            manager = map.GetComponent<MapComponent_RenderManager>();
            Require(player != map && Find.Maps.Contains(player) && map.IsPlayerHome && bands.BandExists(bands.surfaceBand + 1),
                "Expected a loaded home colony with a level above and a separate foreground map.");
            manager.AutomaticRenderingEnabled = false;
            foreach (Map resident in Find.Maps)
                resident.GetComponent<MapComponent_RenderManager>().AutomaticRenderingEnabled = false;
            originalClock = Find.TickManager.gameStartAbsTick;
            originalLevel = ABMod.Settings.progressRendererLevel;
            configured = true;
            ABMod.Settings.progressRendererLevel = ProgressRendererCompat.LevelViewed;
            PrModSettings.RenderFeedback = RenderFeedback.None;
            PrModSettings.FrameHomeArea = false;
            PrModSettings.ScaleOutputImage = false;
            PrModSettings.PixelsPerCell = Density;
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

            lower = CellRect.CenteredOn(patch, 6);
            upper = CellRect.CenteredOn(patch + offset, 6);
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
            if (ABBands.CompOf(player) is { Banded: true } foreground)
                ABBandView.SetBand(player, foreground.surfaceBand, false);
            Require(Find.CurrentMap == player, "The capture colony must be inactive before any request is queued.");
            MapComponent_RenderManager.CaptureSaved += OnSaved;
            c.Event("export-inputs", new
            {
                owner = map.uniqueID, foreground = player.uniqueID, foregroundBanded = ABBands.CompOf(player)?.Banded ?? false,
                version = VersionControl.CurrentVersionStringWithRev, aasb = typeof(ABBandView).Module.ModuleVersionId.ToString(),
                exporter = typeof(MapComponent_RenderManager).Module.ModuleVersionId.ToString()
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

        public override bool AdvanceNative(Context c)
        {
            if (stage == Stages.Length) return true;
            if (frame++ == 0)
            {
                deadline.Restart();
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
                var terrain = Stage is "background-wood" or "mixed-home-repeat" or "retry"
                    ? TerrainDefOf.WoodPlankFloor : TerrainDefOf.Concrete;
                foreach (var cell in CellRect.CenteredOn(patch, 2)) map.terrainGrid.SetTerrain(cell, terrain);
                int band = Stage is "manual-surface" or "scheduled-surface" ? bands.surfaceBand : bands.surfaceBand + 1;
                ABBandView.SetBand(map, band, false);
                previousCounter = (int)Counter.GetValue(manager);
                previousTarget = (float)TargetStartZ.GetValue(manager);
                clock = 10 * GenDate.TicksPerDay + 12 * GenDate.TicksPerHour;
                camera = Find.Camera.transform.position;
                zones = Find.PlaySettings.showZones;
                roof = Find.PlaySettings.showRoofOverlay;
            }

            Require(deadline.Elapsed.TotalSeconds < 20 && frame < 3000, $"No completed file for {Stage}.");
            Find.TickManager.gameStartAbsTick = clock - Find.TickManager.TicksGame;
            if (frame < 30) return false;
            if (!issued)
            {
                camera = Find.Camera.transform.position;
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

            if (saved.Count <= stage || Busy) return false;
            GameComponentProgressManager.Enabled = manager.AutomaticRenderingEnabled = false;
            var file = saved[stage];
            CellRect crop = Stage switch
            {
                "same-level" => smoothed,
                "manual-surface" or "scheduled-surface" => lower,
                "mixed-home" or "mixed-home-repeat" => mixed,
                _ => upper
            };
            Require(saved.Count == stage + 1 && file.MapId == map.uniqueID && file.MapBounds.Equals(crop), $"Wrong owner or crop for {Stage}: {file.MapBounds} expected {crop}.");
            Require((int)Counter.GetValue(manager) == previousCounter + (Manual ? 0 : 1), $"Wrong queue route for {Stage}.");
            Require(!Manual || (float)TargetStartZ.GetValue(manager) == previousTarget, "Manual capture changed automatic smoothing history.");
            Require(Find.CurrentMap == player && Find.Camera.transform.position == camera &&
                Find.PlaySettings.showZones == zones && Find.PlaySettings.showRoofOverlay == roof &&
                !ABStacked.InPassNow && ABStacked.PassFailures == 0, $"Gameplay state changed during {Stage}.");

            var image = StackedPixels.Load(file.FilePath);
            Require(image != null && image.w == crop.Width * Density && image.h == crop.Height * Density, $"Wrong image dimensions for {Stage}.");
            var sample = new RectInt((patch.x - crop.minX - 1) * Density,
                (upper.CenterCell.z - crop.minZ - 1) * Density, 3 * Density, 3 * Density);
            switch (Stage)
            {
                case "background-concrete": concrete = image; break;
                case "background-wood":
                    wood = image;
                    Require(ChangedPixels(concrete, wood, sample, 12) == sample.width * sample.height,
                        "The scheduled JPG did not show the lower-floor edit.");
                    break;
                case "background-restored": restored = image; break;
                case "mixed-home": ordinary = image; break;
                case "mixed-home-repeat":
                    Require(ChangedPixels(ordinary, image, sample, 8) == 0,
                        "The ambiguous crop unexpectedly shows the lower edit through the opening.");
                    break;
                case "retry":
                    Require(ChangedPixels(concrete, image, sample, 8) == sample.width * sample.height,
                        "The next unambiguous export should show the lower edit.");
                    break;
            }
            c.Event("scheduled-file", new
            {
                stage = Stage, manual = Manual, foreground = player.uniqueID, file.MapId, file.FilePath,
                crop = new[] { crop.minX, crop.minZ, crop.maxX, crop.maxZ }, image.w, image.h,
                sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.FilePath)))
            });
            stage++;
            frame = 0;
            issued = false;
            return stage == Stages.Length;
        }

        public override void Assert(Context c)
        {
            var center = new RectInt(5 * Density, 5 * Density, 3 * Density, 3 * Density);
            c.Check("scheduled JPG shows the lower edit", ChangedPixels(concrete, wood, center, 12) == center.width * center.height);
            c.Check("scheduled PNG restores the same lower pixels", ChangedPixels(concrete, restored, center, 0) == 0);
            c.Check("all requests produced a real file", stage == Stages.Length && saved.Count == Stages.Length);
            Teardown(c);
        }

        public override void AfterReload(Context c) =>
            c.Check("continued with a fresh loaded colony", !ReferenceEquals(c.Map, player) && !ABStacked.InPassNow);

        public override void Teardown(Context c)
        {
            if (!configured) return;
            configured = false;
            MapComponent_RenderManager.CaptureSaved -= OnSaved;
            PrModSettings.FrameHomeArea = false;
            GameComponentProgressManager.Enabled = manager.AutomaticRenderingEnabled = false;
            ABMod.Settings.progressRendererLevel = originalLevel;
            Find.TickManager.gameStartAbsTick = originalClock;
        }

        private static int ChangedPixels(StackedPixels.Image first, StackedPixels.Image second, RectInt area, int tolerance)
        {
            Require(first.w == second.w && first.h == second.h && area.xMin >= 0 && area.yMin >= 0 &&
                area.xMax <= first.w && area.yMax <= first.h, "The export sample must use image coordinates.");
            int changed = 0;
            for (int y = area.yMin; y < area.yMax; y++)
                for (int x = area.xMin; x < area.xMax; x++)
                {
                    var a = first.px[y * first.w + x];
                    var b = second.px[y * second.w + x];
                    if (Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b))) > tolerance)
                        changed++;
                }
            return changed;
        }

        private static void Require(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException(detail);
        }
    }
}
