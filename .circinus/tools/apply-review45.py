import sys

def edit(p, pairs):
    s = open(p, encoding='utf-8').read()
    for old, new in pairs:
        if s.count(old) != 1:
            sys.exit('not unique/missing in %s: %r' % (p, old[:80]))
        s = s.replace(old, new)
    open(p, 'w', encoding='utf-8').write(s)

cap = 'Source/V2/SectionLayer_ABMountainCap.cs'
edit(cap, [
("""            if (mask == 15 && fieldDrawn)
            {""",
"""            if (mask == 15 && fieldDrawn && !LedgeRockTile)
            {"""),
("""                ? MaterialAtlasPool.SubMaterialFromAtlas(baseMat, (LinkDirections)15)
                : null;
        }
""",
"""                ? MaterialAtlasPool.SubMaterialFromAtlas(baseMat, (LinkDirections)15)
                : null;
        }

        /// <summary>A fully linked tile over one whole cell, WITH its four corner fillers:
        /// every atlas tile has its corners rounded away (see EmitMassRepresentationAt), so a
        /// bare mask-15 quad leaves a transparent notch at each corner. For
        /// SectionLayer_ABRockRootFill, whose wall-half fill sits exactly under a wall
        /// sprite's rounded corners, where those notches would land. <paramref name="sub"/>
        /// must carry a material from <see cref="LedgeInteriorTileFor"/> (or a clone).</summary>
        internal static void AddInteriorTileWithFillers(LayerSubMesh sub, Map map, IntVec3 c, float y,
            Color32 color)
        {
            if (sub == null || map == null)
            {
                return;
            }
            AddQuad(sub, c.x, c.z, c.x + 1, c.z + 1, y, color, color);
            AddCornerFiller(sub, map, c, -1, -1, y, color);
            AddCornerFiller(sub, map, c, -1, 1, y, color);
            AddCornerFiller(sub, map, c, 1, 1, y, color);
            AddCornerFiller(sub, map, c, 1, -1, y, color);
        }
"""),
("private static readonly Color32 EdgeShadowed = new Color32(195, 195, 195, byte.MaxValue);",
 "internal static readonly Color32 EdgeShadowed = new Color32(195, 195, 195, byte.MaxValue);"),
])

rf = 'Source/V2/SectionLayer_ABRockRootFill.cs'
s = open(rf, encoding='utf-8').read()
start = s.index("        /// <summary>UV-carrying quad for an atlas sub-material")
end = s.index("        private static void AddQuad(LayerSubMesh sub, IntVec3 c, float y, Color32 color)")
s = s[:start] + s[end:]
open(rf, 'w', encoding='utf-8').write(s)
edit(rf, [
("""        private static readonly Color32 DropTone = new Color32(195, 195, 195, 255);""",
 """        private static Color32 DropTone => SectionLayer_ABMountainCap.EdgeShadowed;"""),
("""                            && TryPickLedgeGround(map, bands, terrain, mountainTop, c,
                                out TerrainDef lDef, out IntVec3 lCell, out bool fromDrop))""",
"""                            && TryPickLedgeGround(map, bands, terrain, mountainTop, c,
                                out TerrainDef lDef, out IntVec3 lCell, out bool fromDrop)
                            // Last, so the rock lookup runs only on cells that need a fill:
                            // variant-mode rock keeps the cap's field, which covers this.
                            && SectionLayer_ABMountainCap.LedgeInteriorTileFor(map, bands, c) != null)"""),
("""                                out IntVec3 gCell, out Material gTile))""",
 """                                out IntVec3 gCell, out Material gTile, out bool gFromDrop))"""),
("""                                    AddUvQuad(GetSubMesh(tm), c, groundAlt, White);""",
 """                                    SectionLayer_ABMountainCap.AddInteriorTileWithFillers(
                                        GetSubMesh(tm), map, c, groundAlt, White);"""),
("""                                    AddQuad(GetSubMesh(mat), c, groundAlt, White);""",
 """                                    // The cap's drop fan starts at DropTone beside rock walls
                                    // too, so drop ground under a wall matches it.
                                    AddQuad(GetSubMesh(mat), c, groundAlt, gFromDrop ? DropTone : White);"""),
("""            IntVec3 c, out TerrainDef def, out IntVec3 sample, out Material tile)
        {
            def = null;
            sample = IntVec3.Invalid;
            tile = null;""",
"""            IntVec3 c, out TerrainDef def, out IntVec3 sample, out Material tile, out bool fromDrop)
        {
            def = null;
            sample = IntVec3.Invalid;
            tile = null;
            fromDrop = false;"""),
("""                    if (TryGroundSeenThrough(map, bands, terrain, mountainTop, c, n, rough,
                        out def, out sample))
                    {
                        return true;
                    }""",
"""                    if (TryGroundSeenThrough(map, bands, terrain, mountainTop, c, n, rough,
                        out def, out sample))
                    {
                        fromDrop = true;
                        return true;
                    }"""),
("""            if (tb != null && !tb.dontRender && tb != mountainTop)""",
 """            // Never water: 1.6 water is screen-space and prints nothing where the depth
            // pass never wrote (ABWaterV2), so it would leave the black this exists to hide.
            if (tb != null && !tb.dontRender && !tb.IsWater && tb != mountainTop)"""),
("""            if (tq != null && !tq.dontRender && tq != mountainTop)""",
 """            if (tq != null && !tq.dontRender && !tq.IsWater && tq != mountainTop)"""),
])

probe = 'Source/V2/ABDevTools.V2RockEdge.cs'
edit(probe, [
("""out TerrainDef g, out IntVec3 gCell, out UnityEngine.Material gTile);""",
 """out TerrainDef g, out IntVec3 gCell, out UnityEngine.Material gTile, out bool gFromDrop);"""),
("""                        : g.defName + " from " + gCell);""",
 """                        : g.defName + " from " + gCell + (gFromDrop ? " (drop tone)" : ""));"""),
("""                sb.AppendLine("  cap: not a mass cell");
            }""",
"""                sb.AppendLine("  cap: not a mass cell");
            }
            else if (!banded || bands.BandOf(c) <= bands.surfaceBand || map.fogGrid.IsFogged(c))
            {
                sb.AppendLine("  cap: not drawn here (surface/basement band, or fogged)");
            }"""),
("""                    sb.Append("  cap: open mass cell, option 3: atlas tile ").Append(MaskText(capMask))
                        .Append(" (no field; variant-mode rock keeps it)").AppendLine();""",
"""                    bool tiled = SectionLayer_ABMountainCap.LedgeInteriorTileFor(map, bands, c) != null;
                    sb.Append("  cap: open mass cell, option 3: ")
                        .Append(tiled ? "atlas tile " + MaskText(capMask) + " (no field)"
                            : "rock has no atlas (variant mode): field kept")
                        .AppendLine();"""),
])

dev = 'Source/V2/ABDevTools.V2.cs'
edit(dev, [
('''"AB2: rock root fill " + (SectionLayer_ABRockRootFill.Enabled ? "ON" : "OFF (pre-fix corners)"),''',
'''"AB2: rock root fill " + (SectionLayer_ABRockRootFill.Enabled ? "ON"
                    : SectionLayer_ABMountainCap.LedgeRockTile ? "OFF (nothing under rock corners: worse than pre-fix while ledge rock tile is on)"
                    : "OFF (pre-fix corners)"),'''),
])
print('ok')
