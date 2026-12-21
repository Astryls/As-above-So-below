const fs = require("fs");
const p = "Source/Debug/ShowcaseScenes.cs";
let s = fs.readFileSync(p, "utf8");
function rep(a, b) { if (!s.includes(a)) throw new Error(a.slice(0, 70)); s = s.replace(a, b); }

// Wolf cell under open sky.
rep(`            if (!Clear(map, wolfCell))
            {`, `            if (!Clear(map, wolfCell) || !OpenAbove(map, bands, wolfCell))
            {`);
rep(`                    .Where(c => Clear(map, c) && !r.Contains(c) && bands.BandOf(c) == bands.surfaceBand)`,
    `                    .Where(c => Clear(map, c) && !r.Contains(c) && bands.BandOf(c) == bands.surfaceBand
                        && OpenAbove(map, bands, c))`);
// Shield belts refuse ranged verbs.
rep(`            Pawn? gunner = SurfaceColonist(map, bands, p => !p.WorkTagIsDisabled(WorkTags.Violent)
                    && p.equipment?.Primary?.def.IsRangedWeapon == true)
                ?? SurfaceColonist(map, bands, p => !p.WorkTagIsDisabled(WorkTags.Violent));`,
    `            Pawn? gunner = SurfaceColonist(map, bands, p => CanShoot(p) && p.equipment?.Primary?.def.IsRangedWeapon == true)
                ?? SurfaceColonist(map, bands, CanShoot);`);
rep(`        /// <summary>The kit leaves spawned pawns to the scene that made them.</summary>`,
    `        /// <summary>Not a pacifist (the attack order is taken and silently dropped) and not wearing a
        /// shield that refuses ranged verbs.</summary>
        private static bool CanShoot(Pawn p) =>
            !p.WorkTagIsDisabled(WorkTags.Violent)
            && (p.apparel == null || !p.apparel.WornApparel.Any(a => a.TryGetComp<CompShield>()?.Props.blocksRangedWeapons == true));

        /// <summary>The kit leaves spawned pawns to the scene that made them.</summary>`);
// Restore: teleport first, then undraft; fall back to a nearby standable cell.
rep(`            if (p.drafter != null) p.drafter.Drafted = false;
            ABBandMap? bands = ABBands.CompOf(map);
            if (shooterHome.IsValid && bands != null && bands.BandOf(p.Position) != bands.BandOf(shooterHome)
                && shooterHome.Standable(map))
            {
                p.Position = shooterHome;
                p.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            }
            shooterHome = IntVec3.Invalid;`, `            ABBandMap? bands = ABBands.CompOf(map);
            if (shooterHome.IsValid && bands != null && bands.BandOf(p.Position) != bands.BandOf(shooterHome))
            {
                int homeBand = bands.BandOf(shooterHome);
                IntVec3 land = shooterHome;
                if (land.Standable(map)
                    || CellFinder.TryFindRandomCellNear(shooterHome, map, 6,
                        c => c.Standable(map) && bands.BandOf(c) == homeBand, out land))
                {
                    p.Position = land;
                    p.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
                }
            }
            shooterHome = IntVec3.Invalid;
            if (p.drafter != null) p.drafter.Drafted = false;`);
// BuildRoom builds at the corner the scene framed when given one.
rep(`        private static IEnumerable<Wait?> BuildRoom(Map map, ABBandMap bands, IntVec3 near, float stepSeconds)
        {
            IntVec3? corner = FindSpot(map, bands, near, 7, 7, 6, 3);`, `        private static IEnumerable<Wait?> BuildRoom(Map map, ABBandMap bands, IntVec3 near, float stepSeconds,
            IntVec3? framed = null)
        {
            IntVec3? corner = framed.HasValue && new CellRect(framed.Value.x, framed.Value.z, 7, 7).Cells.All(c => Clear(map, c))
                ? framed
                : FindSpot(map, bands, near, 7, 7, 6, 3);`);
rep(`            foreach (Wait? w in BuildRoom(map, bands, near, 0.35f)) yield return w;`,
    `            foreach (Wait? w in BuildRoom(map, bands, near, 0.35f, corner)) yield return w;`);
fs.writeFileSync(p, s);
console.log("ok");
