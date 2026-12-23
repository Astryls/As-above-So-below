const fs = require("fs");
const p = "Source/Debug/ShowcaseScenes.cs";
let s = fs.readFileSync(p, "utf8");
function rep(a, b) { if (!s.includes(a)) throw new Error(a.slice(0, 70)); s = s.replace(a, b); }

rep(`        private static Pawn? shooter;
`, `        private static Pawn? shooter;

        private static IntVec3 shooterHome = IntVec3.Invalid;

        private static ThingWithComps? shooterOwnWeapon;
`);
rep(`            wolf = null;
            shooter = null;
        }`, `            wolf = null;
            shooter = null;
            shooterHome = IntVec3.Invalid;
            shooterOwnWeapon = null;
        }`);
rep(`            if (map == null || Current.Game == null || !Find.Maps.Contains(map))
            {
                return;
            }
            RemoveWolf();
            if (shooter != null && shooter.Spawned && shooter.drafter != null)
            {
                shooter.drafter.Drafted = false;
            }`, `            if (map == null || Current.Game == null || !Find.Maps.Contains(map))
            {
                wolf = null;
                shooter = null;
                shooterOwnWeapon = null;
                return;
            }
            RemoveWolf();
            RestoreShooter(map);`);
rep(`        /// <summary>The kit leaves spawned pawns to the scene that made them.</summary>`, `        /// <summary>Back to the ground cell they were taken from (the rooftop is an island in open sky),
        /// undrafted, with their own weapon in hand again. The kit has already destroyed the stand-in
        /// rifle by the time OnStop runs.</summary>
        private static void RestoreShooter(Map map)
        {
            Pawn? p = shooter;
            shooter = null;
            if (p == null || !p.Spawned || p.Map != map)
            {
                return;
            }
            if (p.drafter != null) p.drafter.Drafted = false;
            ABBandMap? bands = ABBands.CompOf(map);
            if (shooterHome.IsValid && bands != null && bands.BandOf(p.Position) != bands.BandOf(shooterHome)
                && shooterHome.Standable(map))
            {
                p.Position = shooterHome;
                p.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            }
            shooterHome = IntVec3.Invalid;
            ThingWithComps? own = shooterOwnWeapon;
            shooterOwnWeapon = null;
            if (own != null && p.equipment != null && p.equipment.Primary == null
                && p.inventory.innerContainer.Contains(own))
            {
                p.inventory.innerContainer.Remove(own);
                p.equipment.AddEquipment(own);
            }
        }

        /// <summary>The kit leaves spawned pawns to the scene that made them.</summary>`);
rep(`            Pawn? gunner = SurfaceColonist(map, bands, p => p.equipment?.Primary?.def.IsRangedWeapon == true)
                ?? SurfaceColonist(map, bands);`, `            // A pacifist would take the attack order and silently drop it.
            Pawn? gunner = SurfaceColonist(map, bands, p => !p.WorkTagIsDisabled(WorkTags.Violent)
                    && p.equipment?.Primary?.def.IsRangedWeapon == true)
                ?? SurfaceColonist(map, bands, p => !p.WorkTagIsDisabled(WorkTags.Violent));`);
rep(`                    .Where(c => Clear(map, c) && !r.Contains(c)).DefaultIfEmpty(IntVec3.Invalid).First();`,
    `                    .Where(c => Clear(map, c) && !r.Contains(c) && bands.BandOf(c) == bands.surfaceBand)
                    .DefaultIfEmpty(IntVec3.Invalid).First();`);
rep(`                ThingWithComps? own = gunner.equipment.Primary;
                if (own != null)
                {
                    gunner.equipment.TryTransferEquipmentToContainer(own, gunner.inventory.innerContainer);
                }`, `                ThingWithComps? own = gunner.equipment.Primary;
                if (own != null)
                {
                    if (!gunner.equipment.TryTransferEquipmentToContainer(own, gunner.inventory.innerContainer))
                    {
                        Skip("could not stow the colonist's own weapon");
                        yield break;
                    }
                    shooterOwnWeapon = own;
                }`);
rep(`            gunner.Position = perch;`, `            shooterHome = gunner.Position;
            gunner.Position = perch;`);
// Rooftop: frame the room that was actually built.
rep(`            if (room == null) { Skip("the room could not be built"); yield break; }
            yield return For(1.5f);
            View(map, sky, bands.Translate(centre, sky), 20f);`, `            if (room == null) { Skip("the room could not be built"); yield break; }
            yield return For(1.5f);
            View(map, sky, bands.Translate(room.Value.CenterCell, sky), 20f);`);
// Combat end: put the shooter back like OnStop would.
rep(`            yield return For(2f);
            RemoveWolf();
            if (gunner.Spawned && gunner.drafter != null) gunner.drafter.Drafted = false;`, `            yield return For(2f);
            RemoveWolf();`);
fs.writeFileSync(p, s);
console.log("ok");
