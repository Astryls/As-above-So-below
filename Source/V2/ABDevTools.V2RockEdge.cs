using System.Text;
using LudeonTK;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// "What is drawing this square?" for a rock edge, answered for clicked cells.
    ///
    /// WHY THIS EXISTS. Run #10 and run #3 both came back with square cell-shaped patches at
    /// sky-level rock edges, and a screenshot cannot tell apart the five things that paint a
    /// cell there: the rock's own linked sprite (which tile of the atlas, i.e. which
    /// neighbours it links to), the mountain cap's field and atlas print on open mass cells,
    /// the rock root fill's ground and shade quads, the lighting overlay's roof flag, and
    /// fog. The below layer report cannot help either: it is a plain action, so it reports
    /// the cell under the debug WINDOW, not the square. This is a map tool: click the squares
    /// themselves, as many as needed, and each click logs one block.
    /// </summary>
    public static partial class ABDevTools
    {
        [DebugAction("As above", "AB2: rock edge probe", actionType = DebugActionType.ToolMap,
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2RockEdgeProbe()
        {
            Map map = Find.CurrentMap;
            if (map == null)
            {
                return;
            }
            IntVec3 c = UI.MouseCell();
            if (!c.InBounds(map))
            {
                return;
            }
            StringBuilder sb = new StringBuilder();
            sb.Append(ABLog.Tag).AppendLine(" V2 rock edge probe");
            ABBandMap bands = ABBands.CompOf(map);
            bool banded = bands != null && bands.Banded;
            TerrainDef cap = ABDefOf.AB_MountainTop;
            TerrainGrid grid = map.terrainGrid;

            sb.Append("CELL ").Append(c);
            if (banded)
            {
                sb.Append("  band=").Append(bands.BandOf(c))
                    .Append(" level=").Append(bands.LevelOf(c))
                    .Append(bands.InGutter(c) ? " IN GUTTER" : string.Empty);
            }
            sb.AppendLine();
            sb.Append("  terrain=").Append(grid.TerrainAt(c)?.defName ?? "null")
                .Append(" roof=").Append(map.roofGrid.RoofAt(c)?.defName ?? "none")
                .Append(" fogged=").Append(map.fogGrid.IsFogged(c))
                .Append(" showsBelow=").Append(ABBands.ShowsBelow(grid.TerrainAt(c)))
                .AppendLine();

            Building b = c.GetEdifice(map);
            if (b != null)
            {
                sb.Append("  edifice=").Append(b.def.defName)
                    .Append(" mineable=").Append(b.def.mineable)
                    .Append(" graphic=").Append(b.Graphic?.GetType().Name ?? "null");
                if (b.Graphic is Graphic_Linked linked)
                {
                    int mask = 0;
                    if (linked.ShouldLinkWith(c + IntVec3.North, b)) mask |= 1;
                    if (linked.ShouldLinkWith(c + IntVec3.East, b)) mask |= 2;
                    if (linked.ShouldLinkWith(c + IntVec3.South, b)) mask |= 4;
                    if (linked.ShouldLinkWith(c + IntVec3.West, b)) mask |= 8;
                    sb.Append(" spriteLinks=").Append(MaskText(mask));
                }
                sb.AppendLine();
            }
            else
            {
                sb.AppendLine("  edifice=none");
            }

            // Mountain cap: what it would print on this cell.
            bool mass = SectionLayer_ABMountainCap.IsMassCell(map, grid, cap, c);
            if (b != null && (b.def.mineable || (b.def.building != null && b.def.building.isNaturalRock)))
            {
                sb.AppendLine("  cap: wall cell, prints nothing (native sprite)");
            }
            else if (!mass)
            {
                sb.AppendLine("  cap: not a mass cell");
            }
            else if (!banded || bands.BandOf(c) <= bands.surfaceBand || map.fogGrid.IsFogged(c))
            {
                sb.AppendLine("  cap: not drawn here (surface/basement band, or fogged)");
            }
            else
            {
                int capMask = 0;
                if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.North)) capMask |= 1;
                if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.East)) capMask |= 2;
                if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.South)) capMask |= 4;
                if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.West)) capMask |= 8;
                bool tiled = SectionLayer_ABMountainCap.LedgeRockTile
                    && SectionLayer_ABMountainCap.LedgeInteriorTileFor(map, bands, c) != null;
                if (SectionLayer_ABMountainCap.LedgeRockTile)
                {
                    sb.Append("  cap: open mass cell, option 3: ")
                        .Append(tiled ? "atlas tile " + MaskText(capMask) + " (no field)"
                            : "rock has no atlas (variant mode): field kept")
                        .AppendLine();
                }
                else
                {
                    sb.Append("  cap: open mass cell, field + ")
                        .Append(capMask == 15 ? "NO atlas tile (mask 15, field alone)" : "atlas tile " + MaskText(capMask))
                        .AppendLine();
                }
                if (banded && bands.LevelOf(c) > 0 && tiled)
                {
                    bool lp = SectionLayer_ABRockRootFill.TryPickLedgeGround(map, bands, grid, cap, c,
                        out TerrainDef lg, out IntVec3 lCell, out bool fromDrop);
                    sb.Append("  rootFill ledge: ground=")
                        .Append(lp ? lg.defName + " from " + lCell + (fromDrop ? " (drop tone)" : "") : "none (no unlinked neighbour, or nothing drawable)")
                        .AppendLine();
                }
            }

            // Rock root fill: both halves.
            if (b != null && b.def.mineable && banded)
            {
                bool edge = SectionLayer_ABRockRootFill.IsExposedEdge(map, bands, true,
                    map.edificeGrid.InnerArray, map.cellIndices, map.roofGrid, c);
                sb.Append("  rootFill: exposedEdge=").Append(edge);
                if (edge && bands.LevelOf(c) > 0 && grid.TerrainAt(c) == cap)
                {
                    bool picked = SectionLayer_ABRockRootFill.TryPickGround(map, bands, grid, b, c,
                        out TerrainDef g, out IntVec3 gCell, out UnityEngine.Material gTile, out bool gFromDrop);
                    sb.Append(" ground=").Append(!picked ? "NONE (no usable neighbour)"
                        : gTile != null ? "ledge rock tile " + gTile.name + " from " + gCell
                        : g.defName + (gCell.IsValid ? " from " + gCell : " (rock's own rough stone)") + (gFromDrop ? " (drop tone)" : ""));
                }
                else
                {
                    sb.Append(" ground=not applicable");
                }
                sb.Append(" litAsOpenEdge=").Append(SectionLayer_ABRockRootFill.LitAsOpenEdge(map, bands,
                    map.cellIndices.CellToIndex(c)));
                sb.AppendLine();
            }

            // 3x3 neighbourhood, north row first: W wall, L ledge (cap terrain, no wall),
            // A see-through air, G other ground; lower-case = fogged, * = roofed.
            sb.AppendLine("  3x3 (N up; W wall, L ledge, A air, G ground; lower=fogged, *=roofed):");
            for (int dz = 1; dz >= -1; dz--)
            {
                sb.Append("    ");
                for (int dx = -1; dx <= 1; dx++)
                {
                    IntVec3 n = c + new IntVec3(dx, 0, dz);
                    sb.Append(CellCode(map, grid, cap, n)).Append(' ');
                }
                sb.AppendLine();
            }
            // See-below column: what the open cell shows, level by level, with both link
            // rules. The cap's rule (Linked) decides in-band and silhouette tiles; the mass
            // rule (MassLinked) decides the representation drawn beyond the cap's reach.
            if (banded && ABBands.ShowsBelow(grid.TerrainAt(c)))
            {
                sb.AppendLine("  see-below column:");
                IntVec3 cur = c;
                for (int k = 1; k <= 3; k++)
                {
                    cur = cur + new IntVec3(0, 0, -bands.Slot);
                    if (!cur.InBounds(map) || bands.InGutter(cur))
                    {
                        break;
                    }
                    TerrainDef t = grid.TerrainAt(cur);
                    Building e = cur.GetEdifice(map);
                    sb.Append("    -").Append(k).Append(' ').Append(cur)
                        .Append(" level=").Append(bands.LevelOf(cur))
                        .Append(" terrain=").Append(t?.defName ?? "null")
                        .Append(" edifice=").Append(e?.def.defName ?? "none")
                        .Append(" fogged=").Append(map.fogGrid.IsFogged(cur))
                        .Append(" mass=").Append(SectionLayer_ABMountainCap.IsMassCell(map, grid, cap, cur))
                        .Append(" capMask=").Append(MaskText(CapMask(map, grid, cap, cur)))
                        .Append(" massMask=").Append(MaskText(SectionLayer_ABMountainCap.MassMaskForProbe(map, cur)))
                        .AppendLine();
                    if (!ABBands.ShowsBelow(t))
                    {
                        break;
                    }
                }
            }
            sb.Append("  flags: ledgeRockTile=").Append(SectionLayer_ABMountainCap.LedgeRockTile)
                .Append(" cornerFillers=").Append(SectionLayer_ABMountainCap.CornerFillersEnabled)
                .Append(" stoneBorder=").Append(SectionLayer_ABMountainCap.StoneBorderRule)
                .Append(" southStretch=").Append(SectionLayer_ABMountainCap.SouthFillerStretch)
                .Append(" massFieldFade=").Append(SectionLayer_ABMountainCap.MassFieldFadeEnabled)
                .Append(" rockRootFill=").Append(SectionLayer_ABRockRootFill.Enabled)
                .AppendLine();
            Log.Warning(sb.ToString());
            Messages.Message("AB2: rock edge probe logged " + c, MessageTypeDefOf.TaskCompletion, false);
        }

        private static int CapMask(Map map, TerrainGrid grid, TerrainDef cap, IntVec3 c)
        {
            int m = 0;
            if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.North)) m |= 1;
            if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.East)) m |= 2;
            if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.South)) m |= 4;
            if (SectionLayer_ABMountainCap.Linked(map, grid, cap, c + IntVec3.West)) m |= 8;
            return m;
        }

        private static string MaskText(int mask)
        {
            return mask + " (" + ((mask & 1) != 0 ? "N" : "") + ((mask & 2) != 0 ? "E" : "")
                + ((mask & 4) != 0 ? "S" : "") + ((mask & 8) != 0 ? "W" : "") + ")";
        }

        private static string CellCode(Map map, TerrainGrid grid, TerrainDef cap, IntVec3 n)
        {
            if (!n.InBounds(map))
            {
                return "## ";
            }
            Building e = n.GetEdifice(map);
            TerrainDef t = grid.TerrainAt(n);
            string code = e != null && e.def.mineable ? "W"
                : t == cap ? "L"
                : ABBands.ShowsBelow(t) ? "A"
                : "G";
            if (map.fogGrid.IsFogged(n))
            {
                code = code.ToLowerInvariant();
            }
            return code + (map.roofGrid.Roofed(n) ? "*" : " ");
        }
    }
}
