using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// VANILLA GRAVSHIP EXPANDED (chapters 1 and 2): ENEMY SHIPS LAND ON THE LEVEL, NOT ON
    /// THE STACK.
    ///
    /// THE PICKERS. VGE2 chooses where an enemy gravship or gravjumper comes down with raw
    /// arithmetic over the whole map, not through any finder this mod redirects:
    ///   * <c>ScenPart_TheGravship.FindEdgeSpawnSpot</c> (the boarding party in the
    ///     orbital-start scenario) draws 300 random cells over the full <c>Size.z</c> and
    ///     keeps the one nearest ANY map edge - on a stack that is the top of the sky
    ///     level or the floor of the basement almost every time;
    ///   * <c>WorldComponent_GravshipCombat.FindBestGravjumperLandingSpot</c> draws
    ///     <c>CellRect.RandomCell</c> over the full map shrunk by ten and scores the
    ///     footprint. Open ground outscores open air on a surface colony, but in orbit
    ///     Space and open air score identically, so the band is a coin toss.
    /// Both spawn a <c>LandingStructureBase</c> (VGE1) at the chosen cell and restore the
    /// ship around it when it impacts.
    ///
    /// WHY NOTHING ELSE CAUGHT IT. The landing structure is a ThingDef of category
    /// Ethereal whose class is a plain <c>Thing</c>: not a Building, so
    /// <c>Patch_GenSpawn_ABNoAirSpawn</c> ignores it; not a Skyfaller, so ABLandingPolicy
    /// and the skyfaller relay never see it. On impact it lays the ship's substructure
    /// BEFORE it spawns the ship's buildings, so by the time the air guard looks, nothing
    /// is floating and the whole ship sits, quite legally, on the wrong level. The report
    /// showed two hostile labels hanging in the curtain above the orbital level: the
    /// boarding party, one band up.
    ///
    /// THE FIX IS AT THE SPAWN, NOT AT THE PICKER. Both pickers already treat open space
    /// uniformly, so the same (x, in-band z) on the surface band is as valid a spot as the
    /// one they chose; translating the landing structure as it spawns covers every VGE
    /// arrival that uses one, including any picker added later. The in-band row is also
    /// kept clear of the seams: <c>FindEdgeSpawnSpot</c> hugs the map edge BY DESIGN, and
    /// a ship restored astride a gutter would write substructure into the seam rows and
    /// join two levels' regions through it. The margin is a fifth of the band height,
    /// which clears any ship VGE2 ships (its largest footprints are under 50 cells) on the
    /// smallest band this mod allows.
    ///
    /// The lord anchor those ships hand their crew (<c>LordJob_DefendBase(map.Center)</c>,
    /// the stack centre) is corrected separately and generically in
    /// <see cref="Patch_LordMaker_ABDefendBaseAnchor"/>.
    ///
    /// ⚠ NOT ONE FOREIGN TYPE IN ANY SIGNATURE. The landing type resolves by name once and
    /// stays null when VGE1 is absent, and the whole path costs one null check per spawn.
    /// </summary>
    public static class VanillaGravshipCompat
    {
        private static Type landingType;

        private static bool resolved;

        internal static int landingsRedirected;

        internal static string lastRedirect = "none yet";

        private static Type LandingType
        {
            get
            {
                if (!resolved)
                {
                    resolved = true;
                    landingType = AccessTools.TypeByName("VanillaGravshipExpanded.LandingStructureBase");
                }
                return landingType;
            }
        }

        public static string CounterReport()
        {
            if (LandingType == null)
            {
                return "    VanillaGravship: (not installed)";
            }
            return "    VanillaGravship: landingsRedirected=" + landingsRedirected
                + " artilleryEdgesClamped=" + artilleryClamped
                + " | last: " + lastRedirect;
        }

        /// <summary>Cheap first test for the spawn funnel: one static null check when VGE1
        /// is not loaded, one type test when it is.</summary>
        internal static bool IsLandingStructure(Thing t)
        {
            Type type = LandingType;
            return type != null && t != null && type.IsInstanceOfType(t);
        }

        // ---- world artillery -------------------------------------------------------
        //
        // VGE1's cross-tile artillery enters and leaves a map at its EDGE, found by walking
        // from the target cell along the heading to the other tile until the walk leaves
        // the map (ArtilleryUtility.FindSpawnCell, incoming) or by picking the map-edge
        // cell whose bearing from the turret best matches that heading
        // (CompWorldArtillery.FindEdgeCell, outgoing), after which Projectile_Artillery
        // hands the shell to the world the moment it is out of bounds or on the map edge.
        // On a stack "the map edge" north or south is the edge of another LEVEL: an
        // incoming shell aimed from the north spawned at the top of the sky band and fell
        // through two seams to reach the colony, and an outgoing shell fired north climbed
        // through every level above before it was allowed to leave. Each patch below
        // re-bases the same rule onto the shell's own band: walk to the band's edge, pick
        // from the band's edge cells, and hand over to the world at the band's edge.

        internal static Type artilleryUtility;

        internal static Type compWorldArtillery;

        internal static Type projectileArtillery;

        internal static MethodInfo getAngle;             // ArtilleryUtility.GetAngle(PlanetTile, PlanetTile)

        internal static FieldInfo projectileTargetTile;   // Projectile_Artillery.targetTile

        internal static MethodInfo spawnWorldProjectile;  // Projectile_Artillery.SpawnWorldProjectile()

        private static bool artilleryResolved;

        internal static int artilleryClamped;

        internal static bool ResolveArtillery()
        {
            if (artilleryResolved)
            {
                return getAngle != null;
            }
            artilleryResolved = true;
            artilleryUtility = AccessTools.TypeByName("VanillaGravshipExpanded.ArtilleryUtility");
            compWorldArtillery = AccessTools.TypeByName("VanillaGravshipExpanded.CompWorldArtillery");
            projectileArtillery = AccessTools.TypeByName("VanillaGravshipExpanded.Projectile_Artillery");
            if (artilleryUtility == null || compWorldArtillery == null || projectileArtillery == null)
            {
                return false;
            }
            getAngle = AccessTools.Method(artilleryUtility, "GetAngle",
                new[] { typeof(PlanetTile), typeof(PlanetTile) });
            projectileTargetTile = AccessTools.Field(projectileArtillery, "targetTile");
            spawnWorldProjectile = AccessTools.Method(projectileArtillery, "SpawnWorldProjectile");
            if (getAngle == null || projectileTargetTile == null || spawnWorldProjectile == null)
            {
                Log.Warning(ABLog.Tag + " Vanilla Gravship Expanded is present but its artillery"
                    + " internals did not resolve; cross-tile shells keep vanilla's stack-wide edges.");
                getAngle = null;
                return false;
            }
            return true;
        }

        /// <summary>The band rect a cell sits in, or false on an ordinary map.</summary>
        internal static bool TryBandOf(Map map, IntVec3 c, out ABBandMap bands, out CellRect band)
        {
            band = default(CellRect);
            bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !c.InBounds(map))
            {
                return false;
            }
            band = bands.RectOfBand(bands.BandOf(c));
            return true;
        }

        /// <summary>Move a landing structure onto the surface band, clear of both seams.
        /// Returns true when <paramref name="loc"/> was changed.</summary>
        internal static bool TryRedirectLanding(Thing newThing, ref IntVec3 loc, Map map,
            ABBandMap bands)
        {
            if (map == null || bands == null || !bands.Banded || !loc.InBounds(map))
            {
                return false;
            }
            int slot = bands.Slot;
            int h = bands.bandHeight;
            int margin = Mathf.Max(ABBandSafety.SeamMarginFor(h), h / 5);
            if (2 * margin >= h)
            {
                margin = Mathf.Max(0, (h - 1) / 2);
            }
            int within = Mathf.Clamp(loc.z % slot, margin, h - 1 - margin);
            IntVec3 moved = new IntVec3(loc.x, loc.y, bands.surfaceBand * slot + within);
            if (moved == loc || !moved.InBounds(map))
            {
                return false;
            }
            landingsRedirected++;
            lastRedirect = newThing.def.defName + " " + loc + " -> " + moved;
            ABLog.Dev("VGE landing structure redirected to the surface band: " + lastRedirect
                + " (band " + bands.BandOf(loc) + " -> " + bands.surfaceBand + ").");
            loc = moved;
            return true;
        }
    }

    /// <summary>Incoming cross-tile shells spawn at THIS level's edge. Re-walks vanilla's
    /// own line - from the target cell along the heading to the firing tile - but stops
    /// at the band's edge instead of the stack's.</summary>
    [HarmonyPatch]
    public static class Patch_VGE_ArtillerySpawnCell_ABBand
    {
        private static bool Prepare()
        {
            return VanillaGravshipCompat.ResolveArtillery();
        }

        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(VanillaGravshipCompat.artilleryUtility, "FindSpawnCell",
                new[] { typeof(Map), typeof(PlanetTile), typeof(PlanetTile), typeof(IntVec3) });
        }

        private static void Postfix(Map map, PlanetTile targetTile, PlanetTile startTile,
            IntVec3 targetCell, ref IntVec3 __result)
        {
            try
            {
                if (!VanillaGravshipCompat.TryBandOf(map, targetCell, out _, out CellRect band)
                    || band.Contains(__result) && band.IsOnEdge(__result))
                {
                    return; // ordinary map, or the walk already ended on this band's edge
                }
                float angle = (float)VanillaGravshipCompat.getAngle.Invoke(null,
                    new object[] { targetTile, startTile });
                Vector3 step = Vector3Utility.FromAngleFlat(angle - 90f);
                Vector3 pos = targetCell.ToVector3();
                IntVec3 result = targetCell;
                for (int guard = 0; guard < 4096; guard++)
                {
                    pos += step;
                    IntVec3 next = pos.ToIntVec3();
                    if (!band.Contains(next))
                    {
                        break;
                    }
                    result = next;
                }
                if (result != __result)
                {
                    VanillaGravshipCompat.artilleryClamped++;
                    __result = result;
                }
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " VGE artillery spawn-cell clamp threw: " + e.Message,
                    0x2B10D1);
            }
        }
    }

    /// <summary>Outgoing cross-tile shells aim at THIS level's edge: the same best-bearing
    /// pick vanilla makes, over the band's edge cells instead of the stack's, and one step
    /// beyond it exactly as vanilla steps beyond the map edge.</summary>
    [HarmonyPatch]
    public static class Patch_VGE_ArtilleryEdgeCell_ABBand
    {
        private static bool Prepare()
        {
            return VanillaGravshipCompat.ResolveArtillery();
        }

        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(VanillaGravshipCompat.compWorldArtillery, "FindEdgeCell",
                new[] { typeof(Map), typeof(GlobalTargetInfo) });
        }

        private static void Postfix(ThingComp __instance, Map map, GlobalTargetInfo worldTarget,
            ref LocalTargetInfo __result)
        {
            try
            {
                Thing parent = __instance?.parent;
                if (parent == null || map == null
                    || !VanillaGravshipCompat.TryBandOf(map, parent.Position, out _, out CellRect band))
                {
                    return;
                }
                float angle = (float)VanillaGravshipCompat.getAngle.Invoke(null,
                    new object[] { map.Tile, worldTarget.Tile });
                Vector3 from = parent.TrueCenter();
                IntVec3 best = IntVec3.Invalid;
                float bestDiff = float.MaxValue;
                foreach (IntVec3 c in band.EdgeCells)
                {
                    float diff = Mathf.Abs(angle - (c.ToVector3() - from).AngleFlat());
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        best = c;
                    }
                }
                if (!best.IsValid)
                {
                    return;
                }
                Vector3 dir = (best.ToVector3() - from).normalized;
                IntVec3 beyond = new IntVec3(best.x + (int)Math.Round(dir.x), best.y,
                    best.z + (int)Math.Round(dir.z));
                VanillaGravshipCompat.artilleryClamped++;
                __result = new LocalTargetInfo(beyond);
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " VGE artillery edge-cell clamp threw: " + e.Message,
                    0x2B10D2);
            }
        }
    }

    /// <summary>A shell bound for another tile leaves this map at its LEVEL's edge. Vanilla
    /// only hands over when the shell is out of bounds or on the map edge, which on a stack
    /// is reachable only by flying through every level above; this hands over at the
    /// band's own edge and skips the original for that tick.</summary>
    [HarmonyPatch]
    public static class Patch_VGE_ArtilleryTick_ABBandExit
    {
        private static bool Prepare()
        {
            return VanillaGravshipCompat.ResolveArtillery();
        }

        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(VanillaGravshipCompat.projectileArtillery, "TickInterval",
                new[] { typeof(int) });
        }

        private static bool Prefix(Projectile __instance)
        {
            try
            {
                Map map = __instance?.Map;
                if (map == null || !__instance.Spawned)
                {
                    return true;
                }
                object tileObj = VanillaGravshipCompat.projectileTargetTile.GetValue(__instance);
                if (!(tileObj is PlanetTile targetTile) || !targetTile.Valid || targetTile == map.Tile)
                {
                    return true; // a local shell, or no world leg at all
                }
                IntVec3 at = __instance.ExactPosition.ToIntVec3();
                if (!VanillaGravshipCompat.TryBandOf(map, __instance.Position, out _, out CellRect band))
                {
                    return true;
                }
                if (band.Contains(at) && !band.IsOnEdge(at))
                {
                    return true; // still inside the level; vanilla's own tick applies
                }
                VanillaGravshipCompat.spawnWorldProjectile.Invoke(__instance, null);
                __instance.Destroy(DestroyMode.Vanish);
                return false;
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " VGE artillery band-exit prefix threw: " + e.Message,
                    0x2B10D3);
                return true;
            }
        }
    }
}
