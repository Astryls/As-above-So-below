using System;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// ORBIT: NO BASEMENT, AND ONLY A PLATFORM CARRIES AN UPPER LEVEL.
    ///
    /// HOW AN ORBITAL MAP GETS BANDED AT ALL (read from vanilla and VGE, Sep 2026). Only a
    /// scenario start: <c>ScenPart_ForcedMap</c> puts the starting tile on the Orbit layer,
    /// <c>Game.InitNewGame</c> generates with the player's <c>SpaceSettlement</c> (a
    /// <c>Settlement</c>) as parent, and <c>ShouldBand</c> says yes. VGE2's "The Gravship"
    /// scenario is that case. A gravship LANDING on empty orbit is never banded:
    /// <c>GravshipUtility.ArriveNewMap</c> builds a <c>Space</c> map parent
    /// (<c>SpaceMapParent</c>, not a Settlement) and settles only after generation, and
    /// VGE1's keep-this-map dialog settles in place without regenerating.
    ///
    /// THE TWO RULES, both the operator's call:
    ///
    ///  1. NO BASEMENT IN SPACE. The level plan is per colony and the settings hold the
    ///     default; on a space tile the lower count reads as zero at generation, so the
    ///     stack is the surface plus the chosen upper levels and nothing is ever mined
    ///     beneath a platform. <see cref="IsSpaceTile"/> is the single test;
    ///     <c>ABMapSizeLimit.LowerLevelsFor</c> and friends apply it. The setup screen's
    ///     locked readout is a MIRROR of that test, and it answers a different question
    ///     ("where will this colony start") on a screen drawn before any tile exists -
    ///     see <see cref="OrbitStartExpected"/> for how that went wrong in 1.5.0.
    ///
    ///  2. ONLY ORBITAL PLATFORM TERRAIN CARRIES AN UPPER LEVEL. On an ordinary map a
    ///     constructed roof projects a walkable rooftop into the band above, and an
    ///     unroofed wall projects a buildable wall top. In vacuum that projection is
    ///     granted only where the ground beneath is permanent platform terrain (Odyssey's
    ///     <c>OrbitalPlatform</c> and <c>MechanoidPlatform</c>, both from
    ///     <c>PlatformBase</c>, and modded platforms of the same shape). Gravship
    ///     substructure projects NOTHING: a ship leaves, anything built above it could not
    ///     come along (it is not on substructure), and the platform would otherwise stay
    ///     hovering over open air after takeoff. Empty space projects nothing either. The
    ///     same test gates the links: a stair or ladder going up in orbit must stand on
    ///     platform ground, refused at placement and backstopped at spawn, so the sky
    ///     level can only ever be reached from a platform.
    ///
    /// The platform test is written from PROPERTIES rather than def names, so a modded
    /// platform that copies <c>PlatformBase</c> qualifies without a list: natural,
    /// non-terraformable, non-layerable ground that affords Walkable and Heavy. A defName
    /// containing "Platform" is accepted as well for mods that set the flags differently.
    /// Substructure (the tag vanilla's own <c>TerrainDef.IsSubstructure</c> reads) and any
    /// foundation are refused before the shape test runs, so a floor laid on a gravship
    /// deck can never pass on the strength of the floor.
    /// </summary>
    internal static class ABOrbitRules
    {
        /// <summary>A tile on a space planet layer (Odyssey's Orbit). False without
        /// Odyssey, for an invalid tile, or if the layer cannot be resolved - a world that
        /// is still being built has no layers to ask.</summary>
        internal static bool IsSpaceTile(PlanetTile tile)
        {
            if (!ModsConfig.OdysseyActive || !tile.Valid)
            {
                return false;
            }
            try
            {
                PlanetLayerDef def = tile.LayerDef;
                return def != null && def.isSpace;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>The map is in vacuum: Odyssey's Space/Orbit biome and any modded
        /// biome that declares itself so.</summary>
        internal static bool InVacuum(Map map)
        {
            if (!ModsConfig.OdysseyActive || map == null)
            {
                return false;
            }
            try
            {
                BiomeDef biome = map.Biome;
                return biome != null && biome.inVacuum;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Does the cell below project a rooftop or wall top into the band above?
        /// Always on an ordinary map; in vacuum only over platform ground.</summary>
        internal static bool ProjectsUpperLevel(Map map, IntVec3 below)
        {
            return !InVacuum(map) || PlatformGround(map, below);
        }

        /// <summary>May a link standing on this footprint rise to the level above? Same
        /// rule as the projection: in vacuum every cell of the footprint must be platform
        /// ground, or the far end would stand on open air with nowhere to step.</summary>
        internal static bool LinkMayRise(Map map, CellRect footprint)
        {
            if (!InVacuum(map))
            {
                return true;
            }
            foreach (IntVec3 c in footprint)
            {
                if (!c.InBounds(map) || !PlatformGround(map, c))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Is the ground at this cell permanent platform terrain? Foundations
        /// (substructure and its modded kin) are refused outright, and the laid floor is
        /// looked THROUGH: a steel tile on an orbital platform is still a platform, a steel
        /// tile on a gravship deck is still a deck.</summary>
        internal static bool PlatformGround(Map map, IntVec3 c)
        {
            if (map == null || !c.InBounds(map))
            {
                return false;
            }
            TerrainGrid grid = map.terrainGrid;
            if (grid.FoundationAt(c) != null)
            {
                return false;
            }
            return IsPlatformDef(grid.TerrainAt(c)) || IsPlatformDef(grid.UnderTerrainAt(c));
        }

        internal static bool IsPlatformDef(TerrainDef t)
        {
            if (t == null || t.exposesToVacuum || t.isFoundation || t.IsSubstructure)
            {
                return false;
            }
            if (t.natural && !t.canEverTerraform && !t.layerable
                && HasAffordance(t, TerrainAffordanceDefOf.Walkable)
                && HasAffordance(t, TerrainAffordanceDefOf.Heavy))
            {
                return true;
            }
            return t.defName != null
                && t.defName.IndexOf("Platform", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasAffordance(TerrainDef t, TerrainAffordanceDef a)
        {
            return a != null && t.affordances != null && t.affordances.Contains(a);
        }

        /// <summary>
        /// Is the colony being configured going to start on a space tile? This is the map
        /// size screen's mirror of rule 1, not the gate - generation reads the real tile
        /// through <see cref="IsSpaceTile"/> either way.
        ///
        /// ⚠ A SCENARIO THAT MENTIONS THE ORBIT LAYER IS NOT AN ORBITAL START. 1.5.0
        /// shipped a second test here that matched any <c>ScenPart_PlanetLayer</c> whose
        /// layer was a space layer, and that part does not say where the colony starts: it
        /// DECLARES A LAYER THE WORLD WILL HAVE. Core's <c>ScenarioBase</c> - the parent of
        /// Crashlanded, Rich Explorer, Lost Tribe, Naked Brutality and every modded
        /// scenario built on it - carries a hidden one for Orbit whenever Odyssey is
        /// active, so the test was true for every colony on the planet and the below
        /// spinner was locked out for everybody ("it seems to think all colonies are
        /// orbital colonies", two installs, same day). <c>ScenPart_PlanetLayerFixed</c>
        /// derives from it, so the pattern caught the fixed variant too.
        ///
        /// What actually decides it, in order:
        ///
        ///  1. THE CHOSEN TILE, when there is one. Authoritative; nothing else can
        ///     out-vote a tile the player has clicked.
        ///
        ///  2. <c>ScenPart_ForcedMap</c>, which is the only scen part that PICKS a tile:
        ///     its <c>PostWorldGenerate</c> puts the start on the closest tile of
        ///     <c>layerDef</c>. Odyssey's Gravship scenario is that case.
        ///
        /// The fallback earns its keep because the advanced-config dialog is opened from
        /// <c>Page_CreateWorldParams</c>, BEFORE the world exists - so at the moment this
        /// screen is drawn the starting tile is normally still invalid and step 1 cannot
        /// answer. That is also why the bad test was never caught by testing an orbital
        /// start: it said "orbit" on a screen where the true answer is usually "not yet
        /// known", and "not yet known" has to mean no lock.
        /// </summary>
        internal static bool OrbitStartExpected()
        {
            try
            {
                GameInitData init = Find.GameInitData;
                if (init != null && init.startingTile.Valid)
                {
                    return IsSpaceTile(init.startingTile);
                }
                Scenario scen = Find.Scenario;
                if (scen == null)
                {
                    return false;
                }
                foreach (ScenPart part in scen.AllParts)
                {
                    if (part is ScenPart_ForcedMap forced && forced.layerDef != null
                        && forced.layerDef.isSpace)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // A half-built GameInitData during page transitions is not worth a log line.
            }
            return false;
        }
    }
}
