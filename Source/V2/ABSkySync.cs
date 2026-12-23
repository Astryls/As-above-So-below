using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Roof and edifice changes update derived terrain one band above. Roofs take
    /// priority over unroofed supports. Generated mountain terrain stays independent.
    /// Load replays the requested cells once the saved buildings have respawned.
    /// </summary>
    public static class ABSkySync
    {
        // Skip per-cell sync during structure relocation and the bottom-up band carve.
        internal static bool Suspended;

        /// <summary>Terrains this system may OVERWRITE. Anything else in a sky cell was put
        /// there by the generator or the player and is left strictly alone.
        ///
        /// AB_MountainTop is deliberately absent even though Resolve can still return it:
        /// a generated ledge is indistinguishable from a derived one by terrain.
        ///
        /// Space counts on a floor above the surface of a vacuum map (<paramref name="vacuumSky"/>):
        /// those floors generate as Space, and without it no roof in orbit ever raised a rooftop,
        /// so the floor above looked into every roofed room (decision D37). The surface floor's
        /// own Space is the orbit itself and is never ours.</summary>
        private static bool IsDerived(TerrainDef t, bool vacuumSky)
        {
            return t != null
                && (t == ABDefOf.AB_OpenAir
                    || ABBands.IsRooftop(t)
                    || t == ABDefOf.AB_WallTop
                    || (vacuumSky && t == TerrainDefOf.Space));
        }

        private static bool VacuumSky(Map map, ABBandMap bands, int band)
        {
            return band > bands.surfaceBand && ABOrbitRules.InVacuum(map);
        }

        /// <summary>Open air on a vacuum map's floor above is Space, as it generated: a removed
        /// roof gives the cell back to the orbit, and a building's 3x3 sync over bare Space
        /// does not leave a patch of AB_OpenAir in it.</summary>
        private static TerrainDef OpenAirIn(TerrainDef want, bool vacuumSky)
        {
            // A wall top too: only a built roof raises ground there (BuiltSupport), and a wall
            // top left by a lifted roof over a link stair would stand its far end on
            // impassable ground.
            return vacuumSky && (want == ABDefOf.AB_OpenAir || want == ABDefOf.AB_WallTop) ? TerrainDefOf.Space : want;
        }

        private static bool IsOpenAir(TerrainDef t)
        {
            return t == ABDefOf.AB_OpenAir || t == TerrainDefOf.Space;
        }

        /// <summary>What holds this cell up: its foundation, else the ground under any finish.</summary>
        internal static TerrainDef DerivedLayerAt(TerrainGrid grid, IntVec3 c)
        {
            return grid.FoundationAt(c) ?? grid.UnderTerrainAt(c) ?? grid.TerrainAt(c);
        }

        /// <summary>The layer sync rewrites. Under a foundation that is the hidden terrain, which vanilla
        /// reads to decide whether the foundation can be removed and shows once it is.</summary>
        private static TerrainDef SyncedLayerAt(TerrainGrid grid, IntVec3 c)
        {
            return grid.FoundationAt(c) != null ? grid.BaseTerrainAt(c) : DerivedLayerAt(grid, c);
        }

        /// <summary>
        /// Write the derived terrain, preserving or clearing a player floor as appropriate.
        ///
        /// TWO CASES, AND THE DIFFERENCE MATTERS TO THE PLAYER'S STOCKPILE:
        ///  - the surface still exists, only its KIND changed (rooftop becomes wall top, say):
        ///    the floor is still standing on something, so swap the layer underneath it and
        ///    leave their work alone;
        ///  - the surface is DISSOLVING to open air: a floor cannot hang in the void, so it
        ///    goes too. `RemoveTopLayer` with leavings is used rather than letting SetTerrain
        ///    silently wipe it, because vanilla's own Remove Floor refunds materials and a
        ///    floor that vanishes because a roof was deconstructed two levels down should not
        ///    be a worse deal than one the player removed by hand.
        ///
        /// ⚠ ORDER IS LOAD-BEARING. `SetTerrain` with a non-layerable terrain nulls the under
        /// grid outright, so calling it FIRST would destroy the floor with no leavings and no
        /// trace. Strip, then write.
        ///
        /// A foundation holds up itself and its finish, so there only the layer beneath changes.
        /// </summary>
        private static void WriteDerived(Map map, IntVec3 target, TerrainDef want)
        {
            TerrainGrid grid = map.terrainGrid;
            bool foundation = grid.FoundationAt(target) != null;
            if (foundation)
            {
                map.mapDrawer.MapMeshDirty(target, MapMeshFlagDefOf.Terrain, regenAdjacentCells: true, regenAdjacentSections: false);
                if (grid.UnderTerrainAt(target) == null)
                {
                    // SetTerrain would clear the filth and snow lying on the foundation.
                    grid.topGrid[map.cellIndices.CellToIndex(target)] = want;
                    ABGravshipMembership.Dirty(map, target);
                    map.events.Notify_TerrainChanged(target);
                    return;
                }
            }
            if (grid.UnderTerrainAt(target) != null)
            {
                if (foundation || !IsOpenAir(want))
                {
                    grid.SetUnderTerrain(target, want);
                    return;
                }
                grid.RemoveTopLayer(target, doLeavings: true);
            }
            grid.SetTerrain(target, want);
        }

        /// <summary>True when the sky cell carries structure of its OWN, so re-deriving it
        /// from the level below would pull the ground out from under something.
        ///
        /// A roof or edifice protects the cell, including a stair footprint. An edifice on a
        /// foundation stands on that instead.
        /// SyncAbove still permits a walkable rooftop to change kind under a structure.</summary>
        private static bool CarriesOwnStructure(Map map, IntVec3 target)
        {
            return map.roofGrid.RoofAt(target) != null
                || (target.GetEdifice(map) != null && map.terrainGrid.FoundationAt(target) == null);
        }

        // ⚠ THE PROTECTED LANDING APRON IS GONE. THIRD AND FINAL SHRINK, AND THE REASON
        // IS THAT EVERY VERSION OF IT PRODUCED THE SAME FIELD REPORT.
        //
        // History, because the direction of travel is the argument: the whole carved apron
        // (two cells wide) was permanent -> "landings cannot be removed".
        // §45 made landings ROOF-BACKED (CarveLanding lays real RoofConstructed on the origin
        // apron and the platform above is DERIVED from it) and shrank protection to a ring of
        // 1 -> "the roof retains an unremovable 4x4 landing near the top of the stairs",
        // which is exactly a 2x2 stair footprint grown by that ring of 1. The residual core
        // was invisible, undocumented in game, and immune to the one tool the player had.
        //
        // There is no protected ring any more. The link's OWN footprint still keeps its
        // platform, for free and by a rule that already existed: Building_ABStairs2 is a
        // Building_Door and therefore an edifice, so CarriesOwnStructure returns true on
        // every cell it stands in and SyncAbove returns long before it could dissolve
        // anything. Everything outside that footprint is now ordinary roof-backed rooftop:
        // vanilla's remove-roof area on the level below is the trim tool, and it trims all
        // the way in.
        //
        // ⚠ YES, A PLAYER CAN NOW STRAND A PAWN ON A STAIRCASE by removing every roof around
        // it. That is deliberate. Crossing arrives on the footprint mouth even if no
        // neighbour is usable; the pawn simply has
        // nowhere to step. Walling yourself in is a thing RimWorld lets you do, and a
        // predictable rule the player can see and undo beats an invisible one that quietly
        // refuses. SyncAbove still refuses to dissolve ground out from under a pawn or
        // building that is standing on it right now, which is the case that actually matters.

        /// <summary>
        /// The map whose saved things are being respawned right now (Map.FinalizeLoading),
        /// and the cells whose sync was asked for meanwhile.
        ///
        /// ⚠ WHY LOAD MUST WAIT (issue #21, "stacked wall stands on open air after reload").
        /// FinalizeLoading respawns buildings one at a time. Registering a wall requests
        /// sync for its footprint and neighbours (SyncRectFor). So the first wall of a run to
        /// come back re-derives the cells above its NEIGHBOURS while their walls are still
        /// unspawned: each resolves to AB_OpenAir and is written, stripping any floor laid
        /// there. When the neighbour's own wall registers a moment later the cell above is
        /// already protected - a wall stacked on it has respawned too, so CarriesOwnStructure
        /// refuses - and the stacked wall is left standing on open air for good. Which cells
        /// lose depends on spawn order, so it looked random from save to save.
        ///
        /// Deferring keeps exactly the same set of cells and the same rules; it only moves
        /// the work to Map.FinalizeInit, which runs after everything has respawned, so every
        /// resolve sees the finished map. Deduplicated by cell index, which also makes the
        /// load cheaper than the per-building 3x3 storms it replaces.
        /// </summary>
        private static Map deferringMap;

        private static readonly HashSet<int> deferredCells = new HashSet<int>();

        internal static void BeginDeferring(Map map)
        {
            deferringMap = map;
            deferredCells.Clear();
        }

        /// <summary>Replay every sync requested while <paramref name="map"/> was loading.
        /// Safe to call more than once; only the first call after BeginDeferring does work.</summary>
        internal static void FlushDeferred(Map map)
        {
            if (map == null || deferringMap != map)
            {
                return;
            }
            deferringMap = null;
            if (deferredCells.Count == 0)
            {
                return;
            }
            int[] cells = new int[deferredCells.Count];
            deferredCells.CopyTo(cells);
            deferredCells.Clear();
            Array.Sort(cells);
            for (int i = 0; i < cells.Length; i++)
            {
                SyncAbove(map, map.cellIndices.IndexToCell(cells[i]));
            }
        }

        // Keep dressing separate from the load queue. During the carve even a
        // transient replacement must wait until the last dressing scope has closed.
        private static Action<Map, IntVec3> recordDressingChange;

        internal static void DressWithDeferredSync(Map map, ABBandMap bands)
        {
            var cells = new SortedSet<int>();
            void Record(Map source, IntVec3 cell)
            {
                if (source != map || !cell.InBounds(map) || !ABGuard.On(ABGuard.RoofSync))
                {
                    return;
                }
                int band = bands.BandOf(cell);
                if (band > bands.surfaceBand && bands.BandExists(band + 1) && !bands.InGutter(cell))
                {
                    cells.Add(map.cellIndices.CellToIndex(cell));
                }
            }

            var previous = recordDressingChange;
            try
            {
                recordDressingChange = Record;
                ABBandDressing.Dress(map, bands);
            }
            finally
            {
                recordDressingChange = previous;
                // Keep the carve suspended even during replay. Only the recorded
                // indices may bypass suspension, and an active load still owns its queue.
                try
                {
                    foreach (int index in cells)
                    {
                        SyncOrDefer(map, map.cellIndices.IndexToCell(index));
                    }
                }
                catch (Exception e)
                {
                    ABGuard.Disable(ABGuard.RoofSync, e, "V2 sky sync after band dressing");
                }
            }
        }

        /// <summary>Recompute the cell directly above <paramref name="below"/>.</summary>
        public static void SyncAbove(Map map, IntVec3 below)
        {
            if (Suspended)
            {
                recordDressingChange?.Invoke(map, below);
                return;
            }
            SyncOrDefer(map, below);
        }

        private static void SyncOrDefer(Map map, IntVec3 below)
        {
            if (map == null || !ABGuard.On(ABGuard.RoofSync))
            {
                return;
            }
            if (map == deferringMap)
            {
                if (below.InBounds(map))
                {
                    deferredCells.Add(map.cellIndices.CellToIndex(below));
                }
                return;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return;
            }
            int band = bands.BandOf(below);
            int above = band + 1;
            if (!bands.BandExists(above) || bands.InGutter(below))
            {
                return;
            }
            IntVec3 target = bands.Translate(below, above);
            if (!target.InBounds(map) || bands.InGutter(target))
            {
                return;
            }

            TerrainGrid grid = map.terrainGrid;
            TerrainDef current = SyncedLayerAt(grid, target);
            bool vacuumSky = VacuumSky(map, bands, above);
            if (!IsDerived(current, vacuumSky) || (current == TerrainDefOf.Space && !BuiltSupport(map, below)))
            {
                return; // generated summit, or a floor laid on ground that is not ours
            }
            TerrainDef want;
            if (CarriesOwnStructure(map, target))
            {
                // The band's own mass, a built structure, or a link footprint keeps its ground.
                // One exception: a rooftop under a structure follows the roof below when that
                // roof changes kind (a collapsed thin rock roof rebuilt as a constructed roof),
                // since both kinds are walkable ground. Not on a link footprint.
                if (!ABBands.IsRooftop(current))
                {
                    return;
                }
                want = Resolve(map, below, current);
                if (want == current)
                {
                    return;
                }
                if (ABBands.IsRooftop(want) && !(target.GetEdifice(map) is Building_ABStairs2))
                {
                    WriteDerived(map, target, want);
                }
                else if (map.roofGrid.RoofAt(target) == null)
                {
                    // Not under its own ceiling: that room keeps its floor (#371).
                    ABPlannedLandings.Of(map)?.RetrySync(target);
                }
                return;
            }
            want = OpenAirIn(Resolve(map, below, current), vacuumSky);
            if (want == null || want == current)
            {
                return;
            }
            if (IsOpenAir(want) && grid.FoundationAt(target) == null && RooftopOccupant(map, target) != null)
            {
                // Ground is never dissolved out from under a standing pawn or building
                // (§45). It goes once the cell is empty.
                ABPlannedLandings.Of(map)?.RetrySync(target);
                return;
            }
            WriteDerived(map, target, want);
        }

        /// <summary>Anything standing on the sky cell that dissolving to open air would
        /// betray: pawns (they would be left on an impassable void) and buildings that are
        /// not edifices (conduits, furniture - edifices were already caught by
        /// CarriesOwnStructure). Items do not block: a stack on open air is odd but
        /// haulable, and blocking on items would let one forgotten chunk pin a platform
        /// forever. Runs only on the solid -> open-air transition, never on the common
        /// load path.</summary>
        internal static Thing RooftopOccupant(Map map, IntVec3 target)
        {
            System.Collections.Generic.List<Thing> things =
                map.thingGrid.ThingsListAtFast(target);
            for (int i = 0; i < things.Count; i++)
            {
                ThingCategory cat = things[i].def.category;
                if (cat == ThingCategory.Pawn || cat == ThingCategory.Building)
                {
                    return things[i];
                }
            }
            return null;
        }

        // Roof and wall tops use the ground below a floor, independently of link placement.
        internal static bool ProjectsUpperLevel(Map map, IntVec3 below)
        {
            if (!ABOrbitRules.InVacuum(map))
                return true;
            if (!below.InBounds(map))
                return false;

            TerrainGrid grid = map.terrainGrid;
            TerrainDef foundation = grid.FoundationAt(below);
            if (foundation != null)
                return foundation.bridge && !foundation.IsSubstructure && HasAffordance(foundation, TerrainAffordanceDefOf.Heavy);

            return ProjectsRoofInVacuum(grid.BaseTerrainAt(below));
        }

        private static bool ProjectsRoofInVacuum(TerrainDef terrain)
        {
            if (terrain == null || terrain.exposesToVacuum || terrain.isFoundation || terrain.IsSubstructure)
                return false;

            if (terrain == TerrainDefOf.Vacstone_Rough || terrain == TerrainDefOf.Vacstone_RoughHewn
                || terrain == TerrainDefOf.Vacstone_Rough.smoothedTerrain)
                return true;

            if (terrain.natural && !terrain.canEverTerraform && !terrain.layerable
                && HasAffordance(terrain, TerrainAffordanceDefOf.Walkable) && HasAffordance(terrain, TerrainAffordanceDefOf.Heavy))
                return true;

            return terrain.defName != null && terrain.defName.IndexOf("Platform", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasAffordance(TerrainDef terrain, TerrainAffordanceDef affordance)
        {
            return affordance != null && terrain.affordances?.Contains(affordance) == true;
        }

        internal static bool IsRooftopRoof(RoofDef roof)
        {
            return roof != null && (!roof.isNatural || roof == RoofDefOf.RoofRockThin);
        }

        /// <summary>
        /// Whether a rooftop roof of the floor below raises walkable ground above it. A built
        /// roof always does, whatever stands under it, in orbit as on the ground (decisions
        /// D37, D38): a gravship carries the rooftop over its own substructure away with it
        /// (ABGravshipTransport re-derives the cells above its roofs), and leaves the rest.
        /// Thin rock keeps the ground rule (ProjectsUpperLevel).
        /// </summary>
        internal static bool RaisesRooftop(Map map, IntVec3 below, RoofDef roof)
        {
            return !roof.isNatural || ProjectsUpperLevel(map, below);
        }

        /// <summary>
        /// The floor below holds a built roof, the one thing that raises ground over a vacuum
        /// map's Space. Natural rock does not: asteroid floors shrink floor by floor
        /// (ABAsteroidLayers) and their rings of Space stay open. Nor does an unroofed roof
        /// holder: every link stair holds roofs (DoorBase), and a wall top written over a
        /// new stair took its orbital landing (Building_ABStairs2 lays AB_OrbitalLanding only
        /// on Space) and left the stair standing on impassable ground.
        /// </summary>
        private static bool BuiltSupport(Map map, IntVec3 below)
        {
            RoofDef roof = map.roofGrid.RoofAt(below);
            return roof != null && !roof.isNatural;
        }

        /// <param name="current">The derived layer now at the target, so a thin rock rooftop
        /// already there keeps its rock.</param>
        private static TerrainDef Resolve(Map map, IntVec3 below, TerrainDef current)
        {
            RoofDef roofDef = map.roofGrid.RoofAt(below);
            if (IsRooftopRoof(roofDef))
            {
                if (!RaisesRooftop(map, below, roofDef))
                {
                    return ABDefOf.AB_OpenAir;
                }
                if (roofDef != RoofDefOf.RoofRockThin)
                {
                    return ABDefOf.AB_RoofSurface;
                }
                // The rock is chosen once, when the rooftop is written. Mining or building in
                // the column below fires this sync too and must not change it.
                if (ABRockTops.IsThinRockRooftop(current))
                {
                    return current;
                }
                return ABBands.RooftopFor(roofDef, LiveRock(map, below));
            }

            if (roofDef != null)
            {
                if (ProjectsUpperLevel(map, below) && ABSkyBandGen.PregenRoofOver(map, below))
                {
                    return ABDefOf.AB_RoofSurface;
                }

                return ABRockTops.MountainTopOf(LiveRock(map, below));
            }

            return UnroofedTerrain(map, below);
        }

        // Only roof holders support a stacked wall (#21). Impassability alone would
        // also admit buildings such as nutrient paste dispensers.
        internal static TerrainDef UnroofedTerrain(Map map, IntVec3 below)
        {
            return below.GetEdificeSafe(map)?.def?.holdsRoof == true && ProjectsUpperLevel(map, below)
                ? ABDefOf.AB_WallTop
                : ABDefOf.AB_OpenAir;
        }

        /// <summary>The rock of a top written in play: the rock in the column below, else the
        /// map's default rock.</summary>
        private static ThingDef LiveRock(Map map, IntVec3 below)
        {
            return ABRockTops.RockBelow(map, below) ?? ABRockTops.DefaultRock(map);
        }

        /// <summary>
        /// Raise the rooftops of a vacuum map's roofs, floor by floor from the surface up. Its
        /// floors above generate as Space and sync runs only on a change, so the roofs the
        /// generator placed, and those in a save from before decision D37, have none. Cells
        /// already right are left as they are, so this costs one pass over the roof grid.
        /// </summary>
        internal static void SyncVacuumRoofs(Map map)
        {
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !ABOrbitRules.InVacuum(map) || !ABGuard.On(ABGuard.RoofSync))
            {
                return;
            }
            for (int band = bands.surfaceBand; bands.BandExists(band + 1); band++)
            {
                foreach (IntVec3 c in bands.RectOfBand(band))
                {
                    // A rooftop with no roof under it any more, too: a pawn standing on it when
                    // its ship left put the trim off, and nothing else comes back to that column.
                    IntVec3 above = bands.Translate(c, band + 1);
                    if (BuiltSupport(map, c)
                        || (above.InBounds(map) && ABBands.IsRooftop(DerivedLayerAt(map.terrainGrid, above))))
                    {
                        SyncAbove(map, c);
                    }
                }
            }
        }

        /// <summary>Every cell a multi-cell building covers.</summary>
        public static void SyncAbove(Map map, CellRect rect)
        {
            foreach (IntVec3 c in rect)
            {
                SyncAbove(map, c);
            }
        }

        /// <summary>
        /// Probe support: replays SyncAbove's gates over <paramref name="below"/> WITHOUT
        /// acting, and names the one that decided the outcome.
        ///
        /// When a report says "the floor above did not change", this names the gate that
        /// stopped it. Mirrors SyncAbove; a gate added there must be added here.
        /// </summary>
        internal static string DebugSyncInfo(Map map, IntVec3 below)
        {
            StringBuilder sb = new StringBuilder();
            if (map == null)
            {
                return "no map";
            }
            sb.Append("guard=").Append(ABGuard.On(ABGuard.RoofSync) ? "on" : "OFF")
                .Append(" suspended=").Append(Suspended);
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded)
            {
                return sb.Append(" -> NOT BANDED (sync never runs)").ToString();
            }
            int band = bands.BandOf(below);
            int above = band + 1;
            sb.Append(" band=").Append(band).Append(" -> ").Append(above);
            if (!bands.BandExists(above))
            {
                return sb.Append(" -> STOP: no band above").ToString();
            }
            if (bands.InGutter(below))
            {
                return sb.Append(" -> STOP: source cell is in the gutter").ToString();
            }
            IntVec3 target = bands.Translate(below, above);
            sb.Append(" target=").Append(target);
            if (!target.InBounds(map) || bands.InGutter(target))
            {
                return sb.Append(" -> STOP: target out of bounds or in gutter").ToString();
            }
            TerrainDef top = map.terrainGrid.TerrainAt(target);
            TerrainDef floorOnTop = map.terrainGrid.UnderTerrainAt(target) != null ? top : null;
            TerrainDef current = SyncedLayerAt(map.terrainGrid, target);
            sb.Append(" targetTerrain=").Append(current != null ? current.defName : "null");
            if (floorOnTop != null)
            {
                sb.Append(" (player floor on top: ").Append(floorOnTop.defName).Append(")");
            }
            if (current == TerrainDefOf.Space && VacuumSky(map, bands, above) && !BuiltSupport(map, below))
            {
                return sb.Append(" -> STOP: Space over nothing built (natural rock keeps its Space)").ToString();
            }
            if (!IsDerived(current, VacuumSky(map, bands, above)))
            {
                return sb.Append(" -> STOP: target terrain is NOT ours to rewrite"
                    + " (generated summit, or a floor laid on ground that is not ours)")
                    .ToString();
            }
            if (CarriesOwnStructure(map, target))
            {
                sb.Append(" (carries its own structure: roof=")
                    .Append(map.roofGrid.RoofAt(target)?.defName ?? "none")
                    .Append(" edifice=")
                    .Append(target.GetEdifice(map)?.def?.defName ?? "none").Append(")");
                if (!ABBands.IsRooftop(current) || target.GetEdifice(map) is Building_ABStairs2)
                {
                    return sb.Append(" -> STOP: target carries its own structure").ToString();
                }
                TerrainDef swap = Resolve(map, below, current);
                sb.Append(" want=").Append(swap != null ? swap.defName : "null");
                if (!ABBands.IsRooftop(swap) || swap == current)
                {
                    return sb.Append(" -> STOP: rooftop under a structure only follows a change of rooftop kind")
                        .ToString();
                }
                return sb.Append(" -> WOULD WRITE ").Append(swap.defName)
                    .Append(" (rooftop under a structure follows the roof below)").ToString();
            }
            TerrainDef want = OpenAirIn(Resolve(map, below, current), VacuumSky(map, bands, above));
            sb.Append(" want=").Append(want != null ? want.defName : "null");
            if (want == null || want == current)
            {
                return sb.Append(" -> no change needed (already correct)").ToString();
            }
            if (IsOpenAir(want) && map.terrainGrid.FoundationAt(target) == null && RooftopOccupant(map, target) != null)
            {
                return sb.Append(" -> STOP: a pawn or building stands on the target"
                    + " (retried until it has gone)").ToString();
            }
            return sb.Append(" -> WOULD WRITE ").Append(want.defName).ToString();
        }

        internal static CellRect SyncRectFor(Building ed)
        {
            CellRect result = ed.OccupiedRect();
            // Dressing records only the cells whose edifice actually changed.
            if (Suspended || ed.def == null || ed.def.mineable || (ed.def.building != null && ed.def.building.isNaturalRock))
            {
                return result;
            }

            return result.ExpandedBy(1);
        }

    }

    /// <summary>Roofs: built, removed, or collapsed. SetRoof is the single writer for the
    /// roof grid, so one hook covers player roof-building, deconstruction, mining out a
    /// mountain and roof collapse alike.</summary>
    [HarmonyPatch(typeof(RoofGrid), nameof(RoofGrid.SetRoof))]
    public static class Patch_RoofGrid_ABSyncAbove
    {
        private static readonly AccessTools.FieldRef<RoofGrid, Map> MapRef =
            AccessTools.FieldRefAccess<RoofGrid, Map>("map");

        private static void Postfix(RoofGrid __instance, IntVec3 c)
        {
            try
            {
                ABSkySync.SyncAbove(MapRef(__instance), c);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "V2 sky roof sync");
            }
        }
    }

    /// <summary>Recheck the footprint after registration, including when respawning on load.</summary>
    [HarmonyPatch(typeof(EdificeGrid), nameof(EdificeGrid.Register))]
    public static class Patch_EdificeGrid_ABRegister
    {
        private static readonly AccessTools.FieldRef<EdificeGrid, Map> MapRef =
            AccessTools.FieldRefAccess<EdificeGrid, Map>("map");

        private static void Postfix(EdificeGrid __instance, Building ed)
        {
            try
            {
                if (ed != null)
                {
                    ABSkySync.SyncAbove(MapRef(__instance), ABSkySync.SyncRectFor(ed));
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "V2 sky edifice sync");
            }
        }
    }

    /// <summary>Defers sky sync while a loaded map respawns its things; see
    /// ABSkySync.deferringMap. The finalizer flushes even if loading threw, so a failed
    /// load can never leave sync switched off for the rest of the session.</summary>
    [HarmonyPatch(typeof(Map), nameof(Map.FinalizeLoading))]
    public static class Patch_Map_ABDeferSkySyncDuringLoad
    {
        private static void Prefix(Map __instance)
        {
            ABSkySync.BeginDeferring(__instance);
        }

        private static void Finalizer(Map __instance)
        {
            try
            {
                ABSkySync.FlushDeferred(__instance);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "V2 sky sync load flush");
            }
        }
    }

    /// <summary>FinalizeLoading calls FinalizeInit once every saved thing is back on the
    /// map, and before regions, power nets or PostMapInit read the terrain: the right
    /// moment to replay the deferred sky sync.</summary>
    [HarmonyPatch(typeof(Map), nameof(Map.FinalizeInit))]
    public static class Patch_Map_ABFlushSkySyncAfterLoad
    {
        private static void Prefix(Map __instance)
        {
            try
            {
                ABSkySync.FlushDeferred(__instance);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "V2 sky sync load flush");
                return;
            }
            try
            {
                ABSkySync.SyncVacuumRoofs(__instance);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "V2 vacuum rooftops on map init");
            }
        }
    }

    // Run after the grid has cleared the old footprint so a removed support is gone.
    [HarmonyPatch(typeof(EdificeGrid), nameof(EdificeGrid.DeRegister))]
    public static class Patch_EdificeGrid_ABDeRegister
    {
        private static readonly AccessTools.FieldRef<EdificeGrid, Map> MapRef =
            AccessTools.FieldRefAccess<EdificeGrid, Map>("map");

        private static void Postfix(EdificeGrid __instance, Building ed)
        {
            try
            {
                if (ed != null)
                {
                    ABSkySync.SyncAbove(MapRef(__instance), ABSkySync.SyncRectFor(ed));
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "V2 sky edifice sync");
            }
        }
    }

    /// <summary>
    /// KEEP THE DERIVED LAYER ALIVE UNDER A FLOOR LAID ON A WALL TOP.
    ///
    /// The companion to ABSkySync.DerivedLayerAt, and it exists because vanilla's layering
    /// rule has one branch that loses information. `TerrainGrid.SetTerrain` demotes the old
    /// top layer into the under grid when a layerable floor is laid over it - but ONLY if
    /// the old top layer was passable. If it was impassable it writes
    /// `generatorDef.defaultUnderGridTerrain ?? Sand` instead, on the reasonable vanilla
    /// assumption that you are bridging over water or a chasm and there is nothing worth
    /// remembering underneath.
    ///
    /// ⚠ AB_WallTop IS IMPASSABLE AND STILL AFFORDS CONSTRUCTION, which is exactly the
    /// combination vanilla never has to consider. New orders on a bare wall top are refused
    /// at placement (Patch_GenConstruct_ABWallTopPlacement), but an order or frame placed on
    /// a real roof can still be finished after that roof is removed over its wall. Finish a
    /// floor there and the wall top silently became Sand in the under grid; the derive pipeline
    /// then read Sand, concluded the cell was not its business, and froze that column for
    /// good - the same permanent-freeze failure as the rooftop case, arriving by a different
    /// route. Restoring the layer afterwards is the whole fix.
    ///
    /// AB_OpenAir is impassable too and is deliberately NOT restored: a floor over open air
    /// is the thing this mod refuses to have, and letting the sand-bridge behaviour stand
    /// there means the cell keeps looking like the mistake it is instead of pretending to be
    /// a legitimate surface.
    ///
    /// Cost is one `layerable` bool test on the overwhelming majority of calls, which is what
    /// keeps this off the generation carve's hot path - the carve writes natural terrains,
    /// and natural terrains are not layerable.
    /// </summary>
    [HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.SetTerrain))]
    public static class Patch_TerrainGrid_ABKeepWallTopUnder
    {
        [ThreadStatic]
        private static TerrainDef displaced;

        private static void Prefix(TerrainGrid __instance, IntVec3 c, TerrainDef newTerr)
        {
            displaced = null;
            try
            {
                if (newTerr == null || !newTerr.layerable || ABDefOf.AB_WallTop == null)
                {
                    return;
                }
                if (__instance.UnderTerrainAt(c) == null
                    && __instance.TerrainAt(c) == ABDefOf.AB_WallTop)
                {
                    displaced = ABDefOf.AB_WallTop;
                }
            }
            catch
            {
                displaced = null;
            }
        }

        private static void Postfix(TerrainGrid __instance, IntVec3 c)
        {
            TerrainDef lost = displaced;
            displaced = null;
            if (lost == null)
            {
                return;
            }
            try
            {
                // Only correct the case vanilla actually clobbered; if it managed to keep
                // something sensible, leave it be.
                if (__instance.UnderTerrainAt(c) != lost)
                {
                    __instance.SetUnderTerrain(c, lost);
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.RoofSync, e, "V2 wall-top under-layer preserve");
            }
        }
    }
}
