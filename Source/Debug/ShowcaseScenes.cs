// ShowcaseScenes.cs: this mod's scenes for ShowcaseKit.cs. Same namespace as the kit, same partial class.
//
// Order is the Workshop pitch: the stack exists, you can see down through it, pawns walk between
// levels, there is rock to dig below, a roof becomes a floor above, and fights cross levels.
// Every scene places real buildings and fires real jobs; the mod's own code does the rest.
// Record in a throwaway colony (the quicktest map is ideal). The stairs and the room are LEFT
// STANDING when the take ends: vanishing them would drop the roofs they hold (the landing apron,
// the room's roof) and, through the sky sync, strand whoever is upstairs on one floating tile.
#nullable enable
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    public static partial class Showcase
    {
        private const string Category = "As above, So below II";

        private const string Tag = "AsAboveSoBelowII";

        private static readonly List<Scene> Scenes = new List<Scene>
        {
            new Scene("levels", "One map, many levels: the sky above, the ground, the rock below", Levels),
            new Scene("seebelow", "From a sky level you look down on the colony as it lives", SeeBelow),
            new Scene("stairs", "Build stairs and pawns walk between levels on their own", Stairs),
            new Scene("underground", "Dig down: the level below is solid rock and ore", Underground),
            new Scene("rooftop", "Roof a room and its rooftop becomes ground on the level above", Rooftop),
            new Scene("combat", "Fight across levels: shoot down through the openings", Combat),
        };

        private static Map? takeMap;

        private static int savedViewBand = -1;

        private static CellRect? room;

        private static Pawn? wolf;

        private static Pawn? shooter;

        private static IntVec3 shooterHome = IntVec3.Invalid;

        private static ThingWithComps? shooterOwnWeapon;

        static partial void OnBegin()
        {
            // With verbose logging on, DeepProfiler dumps a trace for every camera move; the message cap is hit
            // within seconds and the begin/end lines the recorder cuts clips on are never written (take 1).
            // The kit saved the value before calling this and restores it on every exit. The field, not the
            // setter: the setter re-applies the resolution, which flashes an old frame into the capture.
            if (PrefsDataField?.GetValue(null) is PrefsData prefs) prefs.logVerbose = false;
            Log.ResetMessageCount();
            takeMap = Home;
            ABBandMap? bands = takeMap == null ? null : ABBands.CompOf(takeMap);
            savedViewBand = bands != null && bands.Banded ? ABBandView.CurrentBand(takeMap!) : -1;
            room = null;
            wolf = null;
            shooter = null;
            shooterHome = IntVec3.Invalid;
            shooterOwnWeapon = null;
        }

        // Also runs when the game is unloaded mid-take: touch nothing unless the take's map is still live.
        static partial void OnStop()
        {
            Map? map = takeMap;
            takeMap = null;
            if (map == null || Current.Game == null || !Find.Maps.Contains(map))
            {
                wolf = null;
                shooter = null;
                shooterOwnWeapon = null;
                return;
            }
            RemoveWolf();
            RestoreShooter(map);
            if (savedViewBand >= 0)
            {
                ABBandView.SetBand(map, savedViewBand);
            }
        }

        /// <summary>Back to the ground cell they were taken from (the rooftop is an island in open sky),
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
            ABBandMap? bands = ABBands.CompOf(map);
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
                else
                {
                    Log.Warning("[" + Tag + " showcase] no ground cell near " + shooterHome + " to bring " + p.LabelShort + " back to; left on the rooftop.");
                }
            }
            shooterHome = IntVec3.Invalid;
            if (p.drafter != null) p.drafter.Drafted = false;
            ThingWithComps? own = shooterOwnWeapon;
            shooterOwnWeapon = null;
            if (own != null && p.equipment != null && p.equipment.Primary == null
                && p.inventory.innerContainer.Contains(own))
            {
                p.inventory.innerContainer.Remove(own);
                p.equipment.AddEquipment(own);
            }
        }

        /// <summary>Not a pacifist (the attack order is taken and silently dropped) and not wearing a
        /// shield that refuses ranged verbs.</summary>
        private static bool CanShoot(Pawn p) =>
            !p.WorkTagIsDisabled(WorkTags.Violent)
            && (p.apparel == null || !p.apparel.WornApparel.Any(a => a.TryGetComp<CompShield>()?.Props.blocksRangedWeapons == true));

        /// <summary>The kit leaves spawned pawns to the scene that made them.</summary>
        private static void RemoveWolf()
        {
            if (wolf == null) return;
            if (wolf.Spawned) wolf.Destroy(DestroyMode.Vanish);
            else if (wolf.Corpse != null && wolf.Corpse.Spawned) wolf.Corpse.Destroy(DestroyMode.Vanish);
            wolf = null;
        }

        private static Map? Home => Find.Maps.FirstOrDefault(m => m.IsPlayerHome);

        /// <summary>The home map, banded, or a skip with the reason.</summary>
        private static bool TryStack(out Map map, out ABBandMap bands)
        {
            map = Home!;
            bands = map == null ? null! : ABBands.CompOf(map);
            if (map == null || bands == null || !bands.Banded)
            {
                Skip(map == null ? "no home map" : "the home map has only one level");
                return false;
            }
            ShowMap(map);
            return true;
        }

        /// <summary>Switch the viewed level first: the camera is clamped to the viewed level, so framing a
        /// cell on another one would be pulled back.</summary>
        private static bool View(Map map, int band, IntVec3 cell, float size)
        {
            if (!ABBandView.SetBand(map, band, preserveXZ: false)) return false;
            FrameMap(cell, size);
            return true;
        }

        private static Pawn? SurfaceColonist(Map map, ABBandMap bands, System.Func<Pawn, bool>? pred = null) =>
            map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Downed && !p.Drafted && bands.BandOf(p.Position) == bands.surfaceBand && (pred == null || pred(p)))
                .OrderBy(p => p.thingIDNumber)
                .FirstOrDefault();

        /// <summary>A cut, not a glide, when the followed pawn changes level: a glide would cross the gutter.</summary>
        private static void KeepLevelWith(Map map, ABBandMap bands, Pawn pawn)
        {
            if (!pawn.Spawned)
            {
                return;
            }
            int band = bands.BandOf(pawn.Position);
            if (band >= 0 && band != ABBandView.CurrentBand(map))
            {
                ABBandView.SetBand(map, band, preserveXZ: false);
                SnapMap(pawn.DrawPos);
            }
        }

        private static bool Clear(Map map, IntVec3 c) =>
            c.InBounds(map) && c.Standable(map) && c.GetEdifice(map) == null && c.GetFirstPawn(map) == null
            && c.GetFirstItem(map) == null;

        private static bool OpenAbove(Map map, ABBandMap bands, IntVec3 c, int levelsUp = 1)
        {
            IntVec3 up = bands.Translate(c, bands.BandOf(c) + levelsUp);
            return up.InBounds(map) && !bands.InGutter(up) && map.terrainGrid.TerrainAt(up) == ABDefOf.AB_OpenAir;
        }

        /// <summary>Inside the surface band with a margin from the gutter rows.</summary>
        private static bool WellInside(ABBandMap bands, CellRect r, int margin)
        {
            CellRect band = bands.RectOfBand(bands.surfaceBand).ContractedBy(margin);
            return band.Contains(new IntVec3(r.minX, 0, r.minZ)) && band.Contains(new IntVec3(r.maxX, 0, r.maxZ));
        }

        /// <summary>A clear w x h spot near a cell; with openMargin above 0, open sky over it and that many
        /// cells around it on the level above.</summary>
        private static IntVec3? FindSpot(Map map, ABBandMap bands, IntVec3 near, int w, int h, int minDist, int openMargin)
        {
            foreach (IntVec3 c in GenRadial.RadialCellsAround(near, 30f, true))
            {
                if (c.DistanceTo(near) < minDist)
                {
                    continue;
                }
                CellRect r = new CellRect(c.x, c.z, w, h);
                if (!WellInside(bands, r.ExpandedBy(openMargin + 2), 2) || !r.Cells.All(x => Clear(map, x)))
                {
                    continue;
                }
                if (openMargin <= 0 || r.ExpandedBy(openMargin).Cells.All(x => x.InBounds(map) && OpenAbove(map, bands, x)))
                {
                    return c;
                }
            }
            return null;
        }

        private static List<Thing> PlaceLink(Map map, string defName, IntVec3 cell)
        {
            var made = new List<Thing>();
            ThingDef? def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                return made;
            }
            Thing t = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            // Owned before it spawns: the far end is made inside SpawnSetup and takes this faction.
            t.SetFactionDirect(Faction.OfPlayer);
            Thing placed = GenSpawn.Spawn(t, cell, map, Rot4.North, WipeMode.Vanish);
            made.Add(placed);
            if (placed is Building_ABStairs2 link)
            {
                made.AddRange(link.Counterparts);
            }
            return made;
        }

        /// <summary>The standable cell of a link's landing farthest from the link: where a pawn steps off to.</summary>
        private static IntVec3? LandingSpot(Map map, Thing far)
        {
            CellRect foot = far.OccupiedRect();
            return foot.ExpandedBy(ABWormholePather.LandingRadius).Cells
                .Where(c => !foot.Contains(c) && Clear(map, c))
                .OrderByDescending(c => c.DistanceToSquared(foot.CenterCell))
                .Cast<IntVec3?>()
                .FirstOrDefault();
        }

        private static IEnumerable<Wait?> Levels()
        {
            if (!TryStack(out Map map, out ABBandMap bands)) yield break;
            IntVec3 anchor;
            Pawn? lead = SurfaceColonist(map, bands);
            if (lead != null) anchor = lead.Position;
            else if (!ABBandView.TryColonyAnchor(map, out anchor)) anchor = bands.RectOfBand(bands.surfaceBand).CenterCell;
            Speed(TimeSpeed.Normal);
            View(map, bands.surfaceBand, anchor, 44f);
            ZoomMap(52f, 3f);
            yield return For(3f);
            for (int b = bands.surfaceBand + 1; b < bands.bandCount; b++)
            {
                View(map, b, bands.Translate(anchor, b), 52f);
                yield return For(3f);
            }
            for (int b = bands.surfaceBand - 1; b >= 0; b--)
            {
                if (!bands.IsOpen(b)) continue;
                View(map, b, bands.Translate(anchor, b), 52f);
                yield return For(3f);
            }
            View(map, bands.surfaceBand, anchor, 52f);
            yield return For(1.5f);
        }

        private static IEnumerable<Wait?> SeeBelow()
        {
            if (!TryStack(out Map map, out ABBandMap bands)) yield break;
            int sky = bands.surfaceBand + 1;
            if (!bands.BandExists(sky)) { Skip("no level above the surface"); yield break; }
            Pawn? lead = SurfaceColonist(map, bands, p =>
                ABBands.TryResolveVisibleBelow(map, bands, bands.Translate(p.Position, sky), out IntVec3 seen, out _)
                && seen == p.Position);
            if (lead == null) { Skip("no colonist under open sky"); yield break; }
            View(map, sky, bands.Translate(lead.Position, sky), 30f);
            SelectThing(lead);
            ZoomMap(20f, 9f);
            Speed(TimeSpeed.Normal);
            Pawn watched = lead;
            yield return Until(() =>
            {
                if (watched.Spawned && bands.BandOf(watched.Position) == bands.surfaceBand)
                {
                    LookAt(bands.Translate(watched.Position, sky).ToVector3Shifted());
                }
                return false;
            }, 11f);
        }

        private static IEnumerable<Wait?> Stairs()
        {
            if (!TryStack(out Map map, out ABBandMap bands)) yield break;
            int sky = bands.surfaceBand + 1;
            if (!bands.BandExists(sky)) { Skip("no level above the surface"); yield break; }
            Pawn? walker = SurfaceColonist(map, bands);
            if (walker == null) { Skip("no free colonist on the surface"); yield break; }
            IntVec3? spot = FindSpot(map, bands, walker.Position, 1, 2, 5, ABWormholePather.LandingRadius);
            if (spot == null) { Skip("no clear spot for stairs near the colonist"); yield break; }
            View(map, bands.surfaceBand, walker.Position, 22f);
            Speed(TimeSpeed.Normal);
            yield return For(1f);
            List<Thing> link = PlaceLink(map, "AB2_StairsUp", spot.Value);
            Thing? far = link.Skip(1).FirstOrDefault();
            if (far == null) { Skip("the stairs found no level to land on"); yield break; }
            IntVec3? dest = LandingSpot(map, far);
            if (dest == null) { Skip("no standable cell on the landing"); yield break; }
            yield return For(1.5f);
            walker.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, dest.Value), JobTag.Misc);
            SelectThing(walker);
            Follow(walker);
            Speed(TimeSpeed.Fast);
            float arrivedAt = -1f;
            yield return Until(() =>
            {
                KeepLevelWith(map, bands, walker);
                if (arrivedAt < 0f && walker.Spawned && walker.Position == dest.Value) arrivedAt = Now;
                return arrivedAt >= 0f && Now > arrivedAt + 2.5f;
            }, 25f);
        }

        private static IEnumerable<Wait?> Underground()
        {
            if (!TryStack(out Map map, out ABBandMap bands)) yield break;
            int below = bands.surfaceBand - 1;
            if (!bands.BandExists(below)) { Skip("this colony has no level below"); yield break; }
            Pawn? lead = SurfaceColonist(map, bands);
            IntVec3 near = lead?.Position ?? bands.RectOfBand(bands.surfaceBand).CenterCell;
            IntVec3? spot = FindSpot(map, bands, near, 1, 2, 8, 0);
            if (spot == null) { Skip("no clear spot for stairs down"); yield break; }
            View(map, bands.surfaceBand, spot.Value, 22f);
            Speed(TimeSpeed.Normal);
            yield return For(1f);
            List<Thing> link = PlaceLink(map, "AB2_StairsDown", spot.Value);
            Thing? far = link.Skip(1).FirstOrDefault();
            if (far == null) { Skip("the stairs found no level to land on"); yield break; }
            yield return For(2f);
            if (!View(map, below, far.Position, 18f)) { Skip("the level below did not open"); yield break; }
            ZoomMap(34f, 9f);
            yield return For(10f);
        }

        /// <summary>A 7x7 walled, roofed room on the surface with open sky around it, built once per take
        /// and shared by the rooftop and combat scenes. Null when there is no room for it.</summary>
        private static IEnumerable<Wait?> BuildRoom(Map map, ABBandMap bands, IntVec3 near, float stepSeconds,
            IntVec3? framed = null)
        {
            IntVec3? corner = framed.HasValue && new CellRect(framed.Value.x, framed.Value.z, 7, 7).Cells.All(c => Clear(map, c))
                ? framed
                : FindSpot(map, bands, near, 7, 7, 6, 3);
            if (corner == null) yield break;
            CellRect r = new CellRect(corner.Value.x, corner.Value.z, 7, 7);
            ThingDef wallStuff = GenStuff.DefaultStuffFor(ThingDefOf.Wall);
            IntVec3 doorCell = new IntVec3(r.CenterCell.x, 0, r.minZ);
            List<IntVec3> edge = r.EdgeCells.OrderBy(c => c.z).ThenBy(c => c.x).ToList();
            for (int i = 0; i < edge.Count; i++)
            {
                IntVec3 c = edge[i];
                bool isDoor = c == doorCell;
                ThingDef def = isDoor ? ThingDefOf.Door : ThingDefOf.Wall;
                Thing t = ThingMaker.MakeThing(def, isDoor ? GenStuff.DefaultStuffFor(def) : wallStuff);
                t.SetFactionDirect(Faction.OfPlayer);
                GenSpawn.Spawn(t, c, map, WipeMode.Vanish);
                if (stepSeconds > 0f && i % 6 == 5) yield return For(stepSeconds);
            }
            foreach (IntVec3 c in r)
            {
                map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
            }
            room = r;
        }

        private static IEnumerable<Wait?> Rooftop()
        {
            if (!TryStack(out Map map, out ABBandMap bands)) yield break;
            int sky = bands.surfaceBand + 1;
            if (!bands.BandExists(sky)) { Skip("no level above the surface"); yield break; }
            Pawn? lead = SurfaceColonist(map, bands);
            IntVec3 near = lead?.Position ?? bands.RectOfBand(bands.surfaceBand).CenterCell;
            IntVec3? corner = FindSpot(map, bands, near, 7, 7, 6, 3);
            if (corner == null) { Skip("no clear 7x7 spot under open sky"); yield break; }
            IntVec3 centre = new CellRect(corner.Value.x, corner.Value.z, 7, 7).CenterCell;
            View(map, bands.surfaceBand, centre, 20f);
            Speed(TimeSpeed.Normal);
            yield return For(1f);
            foreach (Wait? w in BuildRoom(map, bands, near, 0.35f, corner)) yield return w;
            if (room == null) { Skip("the room could not be built"); yield break; }
            yield return For(1.5f);
            View(map, sky, bands.Translate(room.Value.CenterCell, sky), 20f);
            ZoomMap(16f, 6f);
            yield return For(6f);
        }

        private static IEnumerable<Wait?> Combat()
        {
            if (!TryStack(out Map map, out ABBandMap bands)) yield break;
            int sky = bands.surfaceBand + 1;
            if (!bands.BandExists(sky)) { Skip("no level above the surface"); yield break; }
            // A pacifist would take the attack order and silently drop it.
            Pawn? gunner = SurfaceColonist(map, bands, p => CanShoot(p) && p.equipment?.Primary?.def.IsRangedWeapon == true)
                ?? SurfaceColonist(map, bands, CanShoot);
            if (gunner == null) { Skip("no free colonist on the surface"); yield break; }
            shooter = gunner;
            if (room == null)
            {
                foreach (Wait? _ in BuildRoom(map, bands, gunner.Position, 0f)) { }
            }
            if (room == null) { Skip("no room to stand on"); yield break; }
            CellRect r = room.Value;
            IntVec3 perch = bands.Translate(new IntVec3(r.CenterCell.x, 0, r.minZ + 1), sky);
            if (!perch.Standable(map)) { Skip("the rooftop is not standable yet"); yield break; }
            IntVec3 wolfCell = new IntVec3(r.CenterCell.x, 0, r.minZ - 6);
            if (!Clear(map, wolfCell) || !OpenAbove(map, bands, wolfCell))
            {
                wolfCell = GenRadial.RadialCellsAround(wolfCell, 4f, true)
                    .Where(c => Clear(map, c) && !r.Contains(c) && bands.BandOf(c) == bands.surfaceBand
                        && OpenAbove(map, bands, c))
                    .DefaultIfEmpty(IntVec3.Invalid).First();
            }
            PawnKindDef? kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Wolf_Timber");
            if (kind == null || !wolfCell.IsValid) { Skip("no timber wolf or no cell for it"); yield break; }

            if (gunner.equipment.Primary?.def.IsRangedWeapon != true)
            {
                ThingDef? rifle = DefDatabase<ThingDef>.GetNamedSilentFail("Gun_BoltActionRifle");
                if (rifle == null) { Skip("no rifle def"); yield break; }
                ThingWithComps? own = gunner.equipment.Primary;
                if (own != null)
                {
                    if (!gunner.equipment.TryTransferEquipmentToContainer(own, gunner.inventory.innerContainer))
                    {
                        Skip("could not stow the colonist's own weapon");
                        yield break;
                    }
                    shooterOwnWeapon = own;
                }
                gunner.equipment.AddEquipment((ThingWithComps)Made(ThingMaker.MakeThing(rifle)));
            }
            shooterHome = gunner.Position;
            gunner.Position = perch;
            gunner.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            View(map, sky, perch + new IntVec3(0, 0, -3), 20f);
            SelectThing(gunner);
            Speed(TimeSpeed.Normal);
            yield return For(1.5f);

            Pawn target = PawnGenerator.GeneratePawn(kind, null);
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
        }
    }
}
