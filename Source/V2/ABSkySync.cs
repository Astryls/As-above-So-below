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
        /// a generated ledge is indistinguishable from a derived one by terrain.</summary>
        private static bool IsDerived(TerrainDef t, bool orbitalGravshipColumn)
        {
            return t != null
                && (t == ABDefOf.AB_OpenAir
                    || ABBands.IsRooftop(t)
                    || t == ABDefOf.AB_WallTop
                    || orbitalGravshipColumn && t == TerrainDefOf.Space);
        }

        private static bool OrbitalGravshipColumn(ABBandMap bands, IntVec3 cell, int band) =>
            band >= bands.surfaceBand
            && bands.orbitalGravshipSupports?.Contains(bands.Translate(cell, bands.surfaceBand)) == true;

        private static bool VoidTerrain(TerrainDef terrain) =>
            terrain == ABDefOf.AB_OpenAir || terrain == TerrainDefOf.Space;

        /// <summary>
        /// The layer THIS SYSTEM owns at a sky cell, seen THROUGH anything the player laid
        /// on top of it.
        ///
        /// ⚠ THIS ONE LINE IS THE WHOLE OF THE "ROOFTOP FLOOR CANNOT BE REMOVED" BUG. A
        /// RimWorld cell has three terrain layers (foundation / under / top);
        /// `TerrainGrid.TerrainAt` returns the TOP one. Lay a wooden floor on a rooftop and
        /// the top layer becomes the wooden floor while AB_RoofSurface slides down into the
        /// under grid. The old code tested the top layer against IsDerived, decided the cell
        /// was "a player-laid floor, not ours to rewrite", and returned - PERMANENTLY. From
        /// that moment the column was frozen: removing every roof tile on the level below
        /// changed nothing up here, and the floor could not be removed either, because Remove
        /// Floor only ever reverts to the under layer (AB_RoofSurface), which is a natural
        /// terrain with no top layer to strip. The player was left with a rooftop floating
        /// over a room with no roof and no way to delete it.
        ///
        /// The underlying support remains derived when the player lays a floor on it.
        /// </summary>
        internal static TerrainDef DerivedLayerAt(TerrainGrid grid, IntVec3 c)
        {
            return grid.UnderTerrainAt(c) ?? grid.TerrainAt(c);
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
        /// </summary>
        private static void WriteDerived(Map map, IntVec3 target, TerrainDef want)
        {
            TerrainGrid grid = map.terrainGrid;
            if (grid.UnderTerrainAt(target) != null)
            {
                if (!VoidTerrain(want))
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
        /// A roof or edifice protects the cell, including a stair footprint.
        /// SyncAbove still permits a walkable rooftop to change kind under a structure.</summary>
        private static bool CarriesOwnStructure(Map map, IntVec3 target)
        {
            return map.roofGrid.RoofAt(target) != null || target.GetEdifice(map) != null;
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
            TerrainDef current = DerivedLayerAt(grid, target);
            bool shipColumn = OrbitalGravshipColumn(bands, below, band);
            if (!IsDerived(current, shipColumn))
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
                if (!ABBands.IsRooftop(current) || target.GetEdifice(map) is Building_ABStairs2)
                {
                    return;
                }
                want = Resolve(map, below, current, shipColumn);
                if (ABBands.IsRooftop(want) && want != current)
                {
                    WriteDerived(map, target, want);
                }
                return;
            }
            want = Resolve(map, below, current, shipColumn);
            if (want == null || want == current)
            {
                return;
            }
            if (VoidTerrain(want) && RooftopOccupant(map, target) != null)
            {
                // Ground is never dissolved out from under a standing pawn or building
                // (§45). This holds the platform for THIS PASS only - a later roof or
                // edifice event on the column re-derives once the cell is clear, so it
                // defers the trim rather than refusing it forever.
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

        private static bool HeavyBridge(TerrainDef foundation) => foundation.bridge && !foundation.IsSubstructure
            && HasAffordance(foundation, TerrainAffordanceDefOf.Heavy);

        internal static bool CanCarryOrbitalDeck(TerrainDef foundation) =>
            foundation == null || foundation.IsSubstructure || HeavyBridge(foundation);

        // Roof and wall tops use the ground below a floor, independently of link placement.
        internal static bool ProjectsUpperLevel(Map map, IntVec3 below)
        {
            if (!ABOrbitRules.InVacuum(map))
                return true;
            if (!below.InBounds(map))
                return false;

            TerrainGrid grid = map.terrainGrid;
            TerrainDef foundation = grid.FoundationAt(below);
            var bands = ABBands.CompOf(map);
            if (bands is { Banded: true, orbitalGravshipSupports: { Count: > 0 } supports })
            {
                int band = bands.BandOf(below);
                var surface = bands.Translate(below, bands.surfaceBand);
                if (supports.Contains(surface))
                {
                    if (band == bands.surfaceBand && foundation?.IsSubstructure == true)
                        return true;
                    if (band > bands.surfaceBand && (foundation == null || foundation.IsSubstructure))
                    {
                        var baseTerrain = grid.BaseTerrainAt(below);
                        var lower = bands.Translate(below, band - 1);
                        if ((baseTerrain == ABDefOf.AB_RoofSurface && map.roofGrid.RoofAt(lower) == RoofDefOf.RoofConstructed
                            || baseTerrain == ABDefOf.AB_WallTop && !lower.Roofed(map) && lower.GetEdifice(map)?.def.holdsRoof == true)
                            && ProjectsUpperLevel(map, lower))
                            return true;
                    }
                }
            }
            if (foundation != null)
                return HeavyBridge(foundation);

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

        /// <param name="current">The derived layer now at the target, so a thin rock rooftop
        /// already there keeps its rock.</param>
        private static TerrainDef Resolve(Map map, IntVec3 below, TerrainDef current, bool orbitalGravshipColumn)
        {
            TerrainDef empty = orbitalGravshipColumn ? TerrainDefOf.Space : ABDefOf.AB_OpenAir;
            RoofDef roofDef = map.roofGrid.RoofAt(below);
            if (IsRooftopRoof(roofDef))
            {
                if (!ProjectsUpperLevel(map, below))
                {
                    return empty;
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

            return UnroofedTerrain(map, below) == ABDefOf.AB_WallTop ? ABDefOf.AB_WallTop : empty;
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
            TerrainDef current = DerivedLayerAt(map.terrainGrid, target);
            sb.Append(" targetTerrain=").Append(current != null ? current.defName : "null");
            if (floorOnTop != null)
            {
                sb.Append(" (player floor on top: ").Append(floorOnTop.defName).Append(")");
            }
            bool shipColumn = OrbitalGravshipColumn(bands, below, band);
            if (!IsDerived(current, shipColumn))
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
                TerrainDef swap = Resolve(map, below, current, shipColumn);
                sb.Append(" want=").Append(swap != null ? swap.defName : "null");
                if (!ABBands.IsRooftop(swap) || swap == current)
                {
                    return sb.Append(" -> STOP: rooftop under a structure only follows a change of rooftop kind")
                        .ToString();
                }
                return sb.Append(" -> WOULD WRITE ").Append(swap.defName)
                    .Append(" (rooftop under a structure follows the roof below)").ToString();
            }
            TerrainDef want = Resolve(map, below, current, shipColumn);
            sb.Append(" want=").Append(want != null ? want.defName : "null");
            if (want == null || want == current)
            {
                return sb.Append(" -> no change needed (already correct)").ToString();
            }
            if (VoidTerrain(want) && RooftopOccupant(map, target) != null)
            {
                return sb.Append(" -> STOP: a pawn or building stands on the target"
                    + " (deferred, not refused - trim again once it moves)").ToString();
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

    [HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.RemoveFoundation))]
    internal static class ABOrbitalGravshipFoundationRemoved
    {
        private static void Postfix(Map ___map, IntVec3 c)
        {
            var supports = ABBands.CompOf(___map)?.orbitalGravshipSupports;
            if (supports?.Contains(c) == true)
            {
                ABSkySync.SyncAbove(___map, c);
                supports.Remove(c);
            }
        }
    }

    [HarmonyPatch(typeof(TerrainGrid), nameof(TerrainGrid.RemoveGravshipTerrainUnsafe))]
    internal static class ABOrbitalGravshipFootprintRemoved
    {
        private static void Postfix(Map ___map, IntVec3 cell)
        {
            if (ABGravshipDeckTransfer.Departing == null)
                ABBands.CompOf(___map)?.orbitalGravshipSupports?.Remove(cell);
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
