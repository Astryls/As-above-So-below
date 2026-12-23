import sys

def edit(p, pairs):
    s = open(p, encoding='utf-8').read()
    for old, new, count in pairs:
        if s.count(old) != count:
            sys.exit('expected %d in %s, found %d: %r' % (count, p, s.count(old), old[:90]))
        s = s.replace(old, new)
    open(p, 'w', encoding='utf-8').write(s)

cap = 'Source/V2/SectionLayer_ABMountainCap.cs'
edit(cap, [
# note 6: EmitMassRepresentationAt draws fogged STANDING rock, not ledges: revert.
("""            if (mask == 15 && fieldDrawn && !LedgeRockTile)
            {""",
"""            if (mask == 15 && fieldDrawn)
            {""", 1),
# should 2/5: fillers kept inside the cell (no north shift)
("""            AddQuad(sub, c.x, c.z, c.x + 1, c.z + 1, y, color, color);
            AddCornerFiller(sub, map, c, -1, -1, y, color);
            AddCornerFiller(sub, map, c, -1, 1, y, color);
            AddCornerFiller(sub, map, c, 1, 1, y, color);
            AddCornerFiller(sub, map, c, 1, -1, y, color);
        }""",
"""            AddQuad(sub, c.x, c.z, c.x + 1, c.z + 1, y, color, color);
            // NOT AddCornerFiller: vanilla's filler is shifted FillerNorthShift north and
            // only ever printed where that corner links to rock, so its overshoot lands on
            // rock. These four are printed unconditionally under a wall whose north side may
            // be open air or plateau, so they stay inside the cell.
            for (int dx = -1; dx <= 1; dx += 2)
            {
                for (int dz = -1; dz <= 1; dz += 2)
                {
                    float cx = c.x + 0.5f + dx * FillerCornerOffset;
                    float cz = c.z + 0.5f + dz * FillerCornerOffset;
                    AddCornerQuad(sub, cx - 0.25f, cz - 0.25f, cx + 0.25f, cz + 0.25f,
                        y + FillerAltBias, color);
                }
            }
        }""", 1),
# should 1: keep the field where the ledge fill cannot answer
("""                    // The unified field underlay: the rock's own rough terrain,
                    // world-position sampled, on every open mass cell.
                    if (!tileAll)
                    {""",
"""                    // The unified field underlay: the rock's own rough terrain,
                    // world-position sampled, on every open mass cell. Under option 3 it
                    // stays only as a FALLBACK where the tile has a transparent side or notch
                    // (any unlinked neighbour) and the root fill's ledge half has nothing to
                    // put there (water below, a fogged or mountain column, fill toggled off):
                    // a muddied corner beats a black one.
                    bool fieldNeeded = !tileAll;
                    if (tileAll && !(n0 && e0 && s0 && w0 && nw0 && ne0 && sw0 && se0))
                    {
                        fieldNeeded = !SectionLayer_ABRockRootFill.Enabled
                            || !SectionLayer_ABRockRootFill.TryPickLedgeGround(map, bands, grid, cap, c,
                                out TerrainDef _, out IntVec3 _, out bool _);
                    }
                    if (fieldNeeded)
                    {""", 1),
])

rf = 'Source/V2/SectionLayer_ABRockRootFill.cs'
edit(rf, [
("""                if (tn.dontRender)
                {
                    continue;
                }""",
"""                // Water never: 1.6 water is screen-space and prints nothing here (ABWaterV2).
                if (tn.dontRender || tn.IsWater)
                {
                    continue;
                }""", 2),
])

probe = 'Source/V2/ABDevTools.V2RockEdge.cs'
edit(probe, [
("""                if (SectionLayer_ABMountainCap.LedgeRockTile)
                {
                    bool tiled = SectionLayer_ABMountainCap.LedgeInteriorTileFor(map, bands, c) != null;""",
"""                bool tiled = SectionLayer_ABMountainCap.LedgeRockTile
                    && SectionLayer_ABMountainCap.LedgeInteriorTileFor(map, bands, c) != null;
                if (SectionLayer_ABMountainCap.LedgeRockTile)
                {""", 1),
("""                if (banded && bands.LevelOf(c) > 0 && SectionLayer_ABMountainCap.LedgeRockTile)""",
"""                if (banded && bands.LevelOf(c) > 0 && tiled)""", 1),
])
print('ok')
