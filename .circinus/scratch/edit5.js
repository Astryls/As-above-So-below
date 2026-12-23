const fs = require("fs");
const p = "Source/Debug/ShowcaseScenes.cs";
let s = fs.readFileSync(p, "utf8");
function rep(a, b) { if (!s.includes(a)) throw new Error(a.slice(0, 70)); s = s.replace(a, b); }

rep(`// Record in a throwaway colony (the quicktest map is ideal): stairs open the basement and a roof
// leaves its rooftop, which Stop does not undo.`, `// Record in a throwaway colony (the quicktest map is ideal). The stairs and the room are LEFT
// STANDING when the take ends: vanishing them would drop the roofs they hold (the landing apron,
// the room's roof) and, through the sky sync, strand whoever is upstairs on one floating tile.`);

rep(`        private static int savedViewBand = -1;

        private static CellRect? room;

        static partial void OnBegin()
        {
            Map? map = Home;
            ABBandMap? bands = map == null ? null : ABBands.CompOf(map);
            savedViewBand = bands != null && bands.Banded ? ABBandView.CurrentBand(map!) : -1;
            room = null;
        }

        static partial void OnStop()
        {
            Map? map = Home;
            if (map != null && savedViewBand >= 0)
            {
                ABBandView.SetBand(map, savedViewBand);
            }
        }`, `        private static Map? takeMap;

        private static int savedViewBand = -1;

        private static CellRect? room;

        private static Pawn? wolf;

        private static Pawn? shooter;

        static partial void OnBegin()
        {
            takeMap = Home;
            ABBandMap? bands = takeMap == null ? null : ABBands.CompOf(takeMap);
            savedViewBand = bands != null && bands.Banded ? ABBandView.CurrentBand(takeMap!) : -1;
            room = null;
            wolf = null;
            shooter = null;
        }

        // Also runs when the game is unloaded mid-take: touch nothing unless the take's map is still live.
        static partial void OnStop()
        {
            Map? map = takeMap;
            takeMap = null;
            if (map == null || Current.Game == null || !Find.Maps.Contains(map))
            {
                return;
            }
            RemoveWolf();
            if (shooter != null && shooter.Spawned && shooter.drafter != null)
            {
                shooter.drafter.Drafted = false;
            }
            if (savedViewBand >= 0)
            {
                ABBandView.SetBand(map, savedViewBand);
            }
        }

        /// <summary>The kit leaves spawned pawns to the scene that made them.</summary>
        private static void RemoveWolf()
        {
            if (wolf == null) return;
            if (wolf.Spawned) wolf.Destroy(DestroyMode.Vanish);
            else if (wolf.Corpse != null && wolf.Corpse.Spawned) wolf.Corpse.Destroy(DestroyMode.Vanish);
            wolf = null;
        }`);

rep(`        private static void View(Map map, int band, IntVec3 cell, float size)
        {
            ABBandView.SetBand(map, band, preserveXZ: false);
            FrameMap(cell, size);
        }`, `        private static bool View(Map map, int band, IntVec3 cell, float size)
        {
            if (!ABBandView.SetBand(map, band, preserveXZ: false)) return false;
            FrameMap(cell, size);
            return true;
        }`);

rep(`                if (r.ExpandedBy(openMargin).Cells.All(x => x.InBounds(map) && OpenAbove(map, bands, x)))`,
    `                if (openMargin <= 0 || r.ExpandedBy(openMargin).Cells.All(x => x.InBounds(map) && OpenAbove(map, bands, x)))`);
rep(`        private static IntVec3? FindSpot(`, `        /// <summary>A clear w x h spot near a cell; with openMargin above 0, open sky over it and that many
        /// cells around it on the level above.</summary>
        private static IntVec3? FindSpot(`);

rep(`            Thing placed = GenSpawn.Spawn(t, cell, map, Rot4.North, WipeMode.Vanish);
            made.Add(Made(placed));
            if (placed is Building_ABStairs2 link)
            {
                foreach (Building_ABStairs2 far in link.Counterparts)
                {
                    made.Add(Made((Thing)far));
                }
            }`, `            Thing placed = GenSpawn.Spawn(t, cell, map, Rot4.North, WipeMode.Vanish);
            made.Add(placed);
            if (placed is Building_ABStairs2 link)
            {
                made.AddRange(link.Counterparts);
            }`);

rep(`                Made(GenSpawn.Spawn(t, c, map, WipeMode.Vanish));`, `                GenSpawn.Spawn(t, c, map, WipeMode.Vanish);`);

rep(`            View(map, below, far.Position, 18f);`, `            if (!View(map, below, far.Position, 18f)) { Skip("the level below did not open"); yield break; }`);

rep(`            Pawn? shooter = SurfaceColonist(map, bands, p => p.equipment?.Primary?.def.IsRangedWeapon == true)
                ?? SurfaceColonist(map, bands);
            if (shooter == null) { Skip("no free colonist on the surface"); yield break; }`, `            Pawn? gunner = SurfaceColonist(map, bands, p => p.equipment?.Primary?.def.IsRangedWeapon == true)
                ?? SurfaceColonist(map, bands);
            if (gunner == null) { Skip("no free colonist on the surface"); yield break; }
            shooter = gunner;`);
rep(`                foreach (Wait? _ in BuildRoom(map, bands, shooter.Position, 0f)) { }`, `                foreach (Wait? _ in BuildRoom(map, bands, gunner.Position, 0f)) { }`);
rep(`                wolfCell = GenRadial.RadialCellsAround(wolfCell, 4f, true).FirstOrDefault(c => Clear(map, c) && !r.Contains(c));`,
    `                wolfCell = GenRadial.RadialCellsAround(wolfCell, 4f, true)
                    .Where(c => Clear(map, c) && !r.Contains(c)).DefaultIfEmpty(IntVec3.Invalid).First();`);
rep(`            if (shooter.equipment.Primary?.def.IsRangedWeapon != true)
            {
                ThingDef? rifle = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_BoltActionRifle");
                if (rifle == null) { Skip("no rifle def"); yield break; }
                shooter.equipment.DestroyAllEquipment();
                shooter.equipment.AddEquipment((ThingWithComps)Made(ThingMaker.MakeThing(rifle)));
            }
            shooter.Position = perch;
            shooter.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            View(map, sky, perch + new IntVec3(0, 0, -3), 20f);
            SelectThing(shooter);`, `            if (gunner.equipment.Primary?.def.IsRangedWeapon != true)
            {
                ThingDef? rifle = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_BoltActionRifle");
                if (rifle == null) { Skip("no rifle def"); yield break; }
                ThingWithComps? own = gunner.equipment.Primary;
                if (own != null)
                {
                    gunner.equipment.TryTransferEquipmentToContainer(own, gunner.inventory.innerContainer);
                }
                gunner.equipment.AddEquipment((ThingWithComps)Made(ThingMaker.MakeThing(rifle)));
            }
            gunner.Position = perch;
            gunner.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            View(map, sky, perch + new IntVec3(0, 0, -3), 20f);
            SelectThing(gunner);`);
rep(`            Pawn wolf = Made(PawnGenerator.GeneratePawn(kind, null));
            GenSpawn.Spawn(wolf, wolfCell, map);
            wolf.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Manhunter, forced: true);
            shooter.drafter.Drafted = true;
            shooter.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.AttackStatic, wolf), JobTag.Misc);
            yield return Until(() =>
            {
                if (wolf.Spawned && bands.BandOf(wolf.Position) == bands.surfaceBand)
                {
                    Vector3 lifted = bands.Translate(wolf.Position, sky).ToVector3Shifted();
                    LookAt((lifted + shooter.DrawPos) * 0.5f);
                }
                return wolf.Dead || wolf.Downed || !wolf.Spawned;
            }, 16f);
            yield return For(2f);
            if (shooter.Spawned && shooter.drafter != null) shooter.drafter.Drafted = false;`, `            Pawn target = PawnGenerator.GeneratePawn(kind, null);
            wolf = target;
            GenSpawn.Spawn(target, wolfCell, map);
            target.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Manhunter, forced: true);
            gunner.drafter.Drafted = true;
            gunner.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.AttackStatic, target), JobTag.Misc);
            yield return Until(() =>
            {
                if (target.Spawned && bands.BandOf(target.Position) == bands.surfaceBand)
                {
                    Vector3 lifted = bands.Translate(target.Position, sky).ToVector3Shifted();
                    LookAt((lifted + gunner.DrawPos) * 0.5f);
                }
                return target.Dead || target.Downed || !target.Spawned;
            }, 16f);
            yield return For(2f);
            RemoveWolf();
            if (gunner.Spawned && gunner.drafter != null) gunner.drafter.Drafted = false;`);
fs.writeFileSync(p, s);
console.log("ok");
