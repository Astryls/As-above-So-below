using System;
using HarmonyLib;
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
                + " | last: " + lastRedirect;
        }

        /// <summary>Cheap first test for the spawn funnel: one static null check when VGE1
        /// is not loaded, one type test when it is.</summary>
        internal static bool IsLandingStructure(Thing t)
        {
            Type type = LandingType;
            return type != null && t != null && type.IsInstanceOfType(t);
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
}
