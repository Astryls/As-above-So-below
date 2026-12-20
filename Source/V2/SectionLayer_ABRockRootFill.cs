using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// What shows under a rough rock sprite's rounded corners, on every level.
    ///
    /// Vanilla rock art (Rock_Atlas via Graphic_LinkedCornerFiller) does not fill its cell:
    /// wherever the rock does not link to a neighbour, the tile is transparent past a wavy
    /// outline and the ground the rock stands in shows through. Two separate faults came
    /// out of that, reported together as "the rock edges aren't fixed on higher levels":
    ///
    /// 1. SURFACE (and any unroofed wall anywhere): the sun shadow is rooted at the CELL
    ///    outline, not at the sprite, so a lit strip of ground survives between the rock
    ///    and its own shadow. Shadow Fix (Antisodium.shadowfix) answers it by multiplying the
    ///    cell under the sprite by the sun-shadow colour. The SHADE half of this layer is
    ///    that idea, written here from the description rather than copied, with the same
    ///    unroofed-only rule. Sky walls are thick-roofed by ABSkyBandGen, so neither Shadow
    ///    Fix nor this half reaches them; their dark corners were the LIGHTING overlay's roof
    ///    flag, answered by LitAsOpenEdge (run #10), not by a shade.
    ///
    /// 2. SKY LEVELS: a sky wall stands on AB_MountainTop, a deliberately near-black
    ///    terrain, so every rounded corner at the mass's edge showed BLACK - a hard dark
    ///    outline with square notches (run #6 screenshot). The GROUND half of this layer
    ///    paints, under each edge wall only, what the open cell beside it shows: for an
    ///    open-air neighbour, the terrain of the level that neighbour looks down on, taken
    ///    from the column directly under the wall at that same depth; for plateau ground,
    ///    that ground; for a bare ledge, the rock's own rough stone (the ledge field the cap
    ///    layer draws beside it). This is option A of .circinus/mockups/rock-edge-fill.html:
    ///    the corners open onto the drop, exactly as vanilla rock opens onto its ground.
    ///    Where the open neighbour is a LEDGE and the cap tiles ledges with rock (option 3,
    ///    SectionLayer_ABMountainCap.LedgeRockTile), the fill is that ledge's fully linked
    ///    atlas tile instead of rough stone, so the wall's corner continues the ledge.
    ///
    /// 3. LEDGES under option 3: the cap's rock tile on an open mass cell is transparent past
    ///    its outline too, and AB_MountainTop showed through black at every rounded rim
    ///    corner: the square shadows in the operator's level +2 review. The LEDGE half paints
    ///    the level below there (TryPickLedgeGround) at the cap's drop-fan tone, so the drop
    ///    shadow continues unbroken from the outline.
    ///
    /// Ordering is by render QUEUE, not altitude (the see-below lesson): ground sits one
    /// step above AB_MountainTop's own terrain queue, so it covers the black and nothing
    /// else, and stays below the cutout family so the rock sprite draws over it. The shade
    /// sits on the last queue before cutout: after every terrain and our ground, so it
    /// multiplies them, and before the sprite, so it never darkens the rock itself. Interior walls (every
    /// neighbour is rock) and fogged walls emit nothing - their corners are covered by the
    /// vanilla corner fillers or by fog.
    ///
    /// Shadow Fix loaded alongside: its rule and ours are the same (unroofed casters only),
    /// so the shade half stands down ENTIRELY; two multiplies on one cell would darken it
    /// twice. Never shade roofed casters: builds 0037-0040 did, and that was run #10.
    ///
    /// Failure posture: cosmetic, so a throw disables THIS layer for the session with one
    /// error line. It never trips ABGuard.Rendering, which would take the whole see-below
    /// stack down over a corner fill. ⚠ Two static helpers here run under OTHER layers'
    /// guards: LitAsOpenEdge inside SectionLayer_ABBelowLighting.Regenerate, whose catch DOES
    /// trip ABGuard.Rendering, so keep it throw-free; and the cap calls none of this, but
    /// SectionLayer_ABMountainCap.AddInteriorTileWithFillers is called from here, under this
    /// layer's catch.
    /// </summary>
    [StaticConstructorOnStartup]
    public class SectionLayer_ABRockRootFill : SectionLayer
    {
        private const string ShadowFixId = "Antisodium.shadowfix";

        private static bool broken;

        private static int shadowFixState; // 0 unknown, 1 absent, 2 active

        private static int groundQueue = -1;

        private static Material shadeMat;

        private static readonly Dictionary<Material, Material> groundClones =
            new Dictionary<Material, Material>();

        /// <summary>Cardinals first, then diagonals: an edge almost always has an orthogonal
        /// open neighbour, and taking it keeps the fill the ground the rock actually abuts
        /// rather than something around a corner. Same order as the see-below backdrop.</summary>
        private static readonly IntVec3[] Search =
        {
            IntVec3.South, IntVec3.East, IntVec3.North, IntVec3.West,
            IntVec3.South + IntVec3.East, IntVec3.North + IntVec3.East,
            IntVec3.South + IntVec3.West, IntVec3.North + IntVec3.West
        };

        private LayerSubMesh shadeSub;

        private Color32 lastShade;

        private bool shadeDirty;

        /// <summary>Dev instrument (debug action "AB2: toggle rock root fill"): off hides
        /// both halves without a rebuild, for an A/B against a running game.</summary>
        internal static bool Enabled = true;

        public SectionLayer_ABRockRootFill(Section section) : base(section)
        {
            // AB_BelowThings: the ground half samples terrain on a band BELOW, whose changes
            // reach this section only through the mirrored signal. Roofs: the shade half's
            // eligibility is a roof test. FogOfWar: fogged walls emit nothing, so unfogging
            // must rebuild.
            relevantChangeTypes = (ulong)MapMeshFlagDefOf.Buildings
                | (ulong)MapMeshFlagDefOf.Terrain
                | (ulong)MapMeshFlagDefOf.Roofs
                | (ulong)MapMeshFlagDefOf.FogOfWar
                | (ulong)ABDefOf.AB_BelowThings;
        }

        // Enabled is NOT part of Visible: vanilla skips rebuilding any layer whose Visible is
        // false, so a toggle folded in here left the layer stale (or never built) by the time
        // it was switched back on. Rebuilds keep running while it is off; only drawing stops.
        public override bool Visible => !broken && ABGuard.On(ABGuard.Rendering);

        internal static bool ShadowFixActive
        {
            get
            {
                if (shadowFixState == 0)
                {
                    shadowFixState = ModsConfig.IsActive(ShadowFixId)
                        || ModsConfig.IsActive(ShadowFixId + "_steam") ? 2 : 1;
                }
                return shadowFixState == 2;
            }
        }

        private static bool ShadowsOn(Map map)
        {
            return DebugViewSettings.drawShadows
                && map != null
                && map.info != null && !map.info.disableSunShadows
                && map.Biome?.disableShadows != true;
        }

        private static int GroundQueue
        {
            get
            {
                if (groundQueue < 0)
                {
                    // One step above the black it exists to cover. Terrain queues are
                    // 2000 + renderPrecedence, so a rough stone (190s) or soil sampled from
                    // below would otherwise sort UNDER AB_MountainTop (231) and vanish.
                    Material mt = ABDefOf.AB_MountainTop?.graphic?.MatSingle;
                    int q = mt != null && mt.renderQueue >= 500 ? mt.renderQueue : 2231;
                    groundQueue = Mathf.Min(q + 1, CutoutQueue - 2);
                }
                return groundQueue;
            }
        }

        private static int CutoutQueue => ShaderDatabase.Cutout != null && ShaderDatabase.Cutout.renderQueue >= 500
            ? ShaderDatabase.Cutout.renderQueue
            : 2450;

        /// <summary>The last queue before the cutout family: after every terrain (whose
        /// queues run 2000 + renderPrecedence, so a high-precedence floor would otherwise
        /// paint over the multiply), before every sprite. Deliberately NOT EdgeShadow's own
        /// queue, which this mod's cap layer records as ABOVE cutout: there, a full-cell
        /// multiply would darken the rock sprite itself rather than the ground under it.</summary>
        private static int ShadeQueue => Mathf.Max(GroundQueue + 1, CutoutQueue - 1);

        private static Material ShadeMat
        {
            get
            {
                if (shadeMat == null && MatBases.EdgeShadow != null)
                {
                    // EdgeShadow multiplies by vertex colour (vanilla edge shadows are 195
                    // grey on 255 white), so a vertex colour of the sun-shadow tone darkens
                    // whatever is under it to exactly the shadow's root shade.
                    shadeMat = new Material(MatBases.EdgeShadow)
                    {
                        name = "AB_RockRootShade",
                        renderQueue = ShadeQueue
                    };
                }
                return shadeMat;
            }
        }

        private static Material GroundClone(Material source)
        {
            if (source == null)
            {
                return null;
            }
            if (groundClones.TryGetValue(source, out Material clone))
            {
                return clone;
            }
            // No size cap: the key set is bounded by terrain x colour x pollution, and
            // clearing would orphan clones still held by live submeshes.
            clone = new Material(source) { renderQueue = GroundQueue };
            groundClones[source] = clone;
            return clone;
        }

        private static readonly Dictionary<Material, Material> tileClones =
            new Dictionary<Material, Material>();

        /// <summary>An atlas sub-material re-queued to the ground queue, so it sits under the
        /// wall sprite like every other root fill. Keyed on the pool's sub-material, which
        /// MaterialAtlasPool already caches per atlas and link mask.</summary>
        private static Material TileClone(Material source)
        {
            if (source == null)
            {
                return null;
            }
            if (tileClones.TryGetValue(source, out Material clone))
            {
                return clone;
            }
            clone = new Material(source) { renderQueue = GroundQueue };
            tileClones[source] = clone;
            return clone;
        }

        private static Color32 CurrentShade()
        {
            Color32 c = MatBases.SunShadow.color;
            c.a = byte.MaxValue;
            return c;
        }

        public override void Regenerate()
        {
            ClearSubMeshes(MeshParts.All);
            shadeSub = null;
            shadeDirty = true;
            if (broken || !ABGuard.On(ABGuard.Rendering))
            {
                return;
            }
            Map map = section.map;
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                bool banded = bands != null && bands.Banded;
                bool shadowsPossible = !map.info.disableSunShadows && map.Biome?.disableShadows != true;
                bool shadowFix = ShadowFixActive;
                Building[] edifices = map.edificeGrid.InnerArray;
                CellIndices indices = map.cellIndices;
                RoofGrid roofs = map.roofGrid;
                FogGrid fog = map.fogGrid;
                TerrainGrid terrain = map.terrainGrid;
                TerrainDef mountainTop = ABDefOf.AB_MountainTop;
                float groundAlt = AltitudeLayer.TerrainScatter.AltitudeFor();
                float shadeAlt = AltitudeLayer.Shadows.AltitudeFor();
                Color32 shade = CurrentShade();
                bool any = false;

                CellRect rect = new CellRect(section.botLeft.x, section.botLeft.z, 17, 17);
                rect.ClipInsideMap(map);
                for (int x = rect.minX; x <= rect.maxX; x++)
                {
                    for (int z = rect.minZ; z <= rect.maxZ; z++)
                    {
                        IntVec3 c = new IntVec3(x, 0, z);
                        Building b = edifices[indices.CellToIndex(c)];
                        if (fog.IsFogged(c))
                        {
                            continue;
                        }
                        if (banded && bands.InGutter(c))
                        {
                            continue;
                        }
                        bool rockEdifice = b != null && (b.def.mineable
                            || (b.def.building != null && b.def.building.isNaturalRock));

                        // LEDGE: an open mass cell under the cap's rock tile (option 3).
                        if (!rockEdifice && banded
                            && SectionLayer_ABMountainCap.LedgeRockTile
                            && bands.LevelOf(c) > 0
                            && IsOpenLedge(terrain.TerrainAt(c), mountainTop)
                            && TryPickLedgeGround(map, bands, terrain, mountainTop, c,
                                out TerrainDef lDef, out IntVec3 lCell, out bool fromDrop)
                            // Last, so the rock lookup runs only on cells that need a fill:
                            // variant-mode rock keeps the cap's field, which covers this.
                            && SectionLayer_ABMountainCap.LedgeInteriorTileFor(map, bands, c) != null)
                        {
                            Material src = terrain.GetMaterial(lDef,
                                lCell.IsValid && lCell.IsPolluted(map) && lDef.graphicPolluted != BaseContent.BadGraphic,
                                lCell.IsValid ? terrain.ColorAt(lCell) : null);
                            Material mat = GroundClone(src);
                            if (mat != null)
                            {
                                AddQuad(GetSubMesh(mat), c, groundAlt, fromDrop ? DropTone : White);
                                any = true;
                            }
                        }

                        if (b == null)
                        {
                            continue;
                        }
                        bool rock = b.def.mineable;
                        bool roofed = roofs.Roofed(c);

                        // GROUND: sky levels only, and only the black it exists to cover.
                        if (rock && banded && bands.LevelOf(c) > 0
                            && terrain.TerrainAt(c) == mountainTop
                            && IsExposedEdge(map, bands, banded, edifices, indices, roofs, c)
                            && TryPickGround(map, bands, terrain, b, c, out TerrainDef gDef,
                                out IntVec3 gCell, out Material gTile, out bool gFromDrop))
                        {
                            if (gTile != null)
                            {
                                Material tm = TileClone(gTile);
                                if (tm != null)
                                {
                                    SectionLayer_ABMountainCap.AddInteriorTileWithFillers(
                                        GetSubMesh(tm), map, c, groundAlt, White);
                                    any = true;
                                }
                            }
                            else
                            {
                                Material src = terrain.GetMaterial(gDef,
                                    gCell.IsValid && gCell.IsPolluted(map) && gDef.graphicPolluted != BaseContent.BadGraphic,
                                    gCell.IsValid ? terrain.ColorAt(gCell) : null);
                                Material mat = GroundClone(src);
                                if (mat != null)
                                {
                                    // The cap's drop fan starts at DropTone beside rock walls
                                    // too, so drop ground under a wall matches it.
                                    AddQuad(GetSubMesh(mat), c, groundAlt, gFromDrop ? DropTone : White);
                                    any = true;
                                }
                            }
                        }

                        // SHADE: Shadow Fix's rule, and ONLY Shadow Fix's rule: an unroofed caster.
                        // ⚠ Build 0037-0040 also shaded ROOFED rock at an exposed edge, which on
                        // a sky level is every edge wall (ABSkyBandGen roofs them all thick). A
                        // full-cell multiply is right only where the rock's own shadow actually
                        // covers its footprint; on the sunlit side it printed a hard dark square
                        // through every transparent corner - the "border seams under the rock
                        // atlas" of run #10. Built even while shadows are toggled off;
                        // the submesh is disabled at draw time, so the toggle needs no rebake.
                        // Full-fillage casters only (rock, walls): a low caster such as a
                        // sandbag does not fill its cell and throws a short shadow, so a
                        // full-tone square under it would be a new artefact, not a fix.
                        // Doors are Full too (fillPercent 1) but an OPEN door shows the
                        // floor, which would read as a dark square in the doorway.
                        if (!shadowsPossible || !(b.def.staticSunShadowHeight > 0f)
                            || b.def.Fillage != FillCategory.Full || b.def.IsDoor)
                        {
                            continue;
                        }
                        bool shadowFixCovers = shadowFix && !roofed;
                        if (shadowFixCovers || roofed)
                        {
                            continue;
                        }
                        Material sm = ShadeMat;
                        if (sm == null)
                        {
                            continue;
                        }
                        if (shadeSub == null)
                        {
                            shadeSub = GetSubMesh(sm);
                        }
                        AddQuad(shadeSub, c, shadeAlt, shade);
                        any = true;
                    }
                }
                if (any)
                {
                    FinalizeMesh(MeshParts.All);
                    lastShade = shade;
                    shadeDirty = false;
                }
            }
            catch (Exception e)
            {
                broken = true;
                ClearSubMeshes(MeshParts.All);
                shadeSub = null;
                Log.Error(ABLog.Tag + " Rock root fill failed and is off for this session"
                    + " (rock corners fall back to vanilla). Details: " + e);
            }
        }

        public override void DrawLayer()
        {
            if (!Enabled || !Visible)
            {
                return;
            }
            if (shadeSub != null && shadeSub.finalized)
            {
                shadeSub.disabled = !ShadowsOn(section.map);
                if (!shadeSub.disabled)
                {
                    UpdateShade();
                }
            }
            base.DrawLayer();
        }

        /// <summary>The sun-shadow colour moves with the time of day (SkyManager writes it
        /// every frame), so the baked vertex colours follow it here - only when it actually
        /// changed, which is a few times an in-game hour rather than every frame.</summary>
        private void UpdateShade()
        {
            List<Color32> colors = shadeSub.colors;
            if (colors == null || colors.Count == 0)
            {
                return;
            }
            Color32 now = CurrentShade();
            if (!shadeDirty && now.r == lastShade.r && now.g == lastShade.g && now.b == lastShade.b)
            {
                return;
            }
            shadeDirty = false;
            lastShade = now;
            for (int i = 0; i < colors.Count; i++)
            {
                colors[i] = now;
            }
            shadeSub.mesh.SetColors(colors);
        }

        /// <summary>
        /// True when this rock touches (8-way) a cell that is not rock and has open sky over
        /// it: the cells whose rounded corners can actually be seen against sunlit ground.
        /// A tunnel wall under a mountain roof is not an edge (no sun reaches it), and deep
        /// interior rock has only rock around it, so vanilla's corner fillers already cover
        /// every corner there.
        /// </summary>
        internal static bool IsExposedEdge(Map map, ABBandMap bands, bool banded, Building[] edifices,
            CellIndices indices, RoofGrid roofs, IntVec3 c)
        {
            int band = banded ? bands.BandOf(c) : 0;
            for (int i = 0; i < Search.Length; i++)
            {
                IntVec3 n = c + Search[i];
                if (!n.InBounds(map))
                {
                    continue; // vanilla links rock to the map edge
                }
                if (banded && (bands.InGutter(n) || bands.BandOf(n) != band))
                {
                    continue; // the seam is not ground
                }
                Building nb = edifices[indices.CellToIndex(n)];
                if (nb != null && nb.def.mineable)
                {
                    continue;
                }
                if (!roofs.Roofed(n))
                {
                    return true;
                }
            }
            return false;
        }

        private static readonly Color32 White = new Color32(255, 255, 255, 255);

        /// <summary>The mountain cap's drop-off fan starts at this tone (its EdgeShadowed) on
        /// the air side of the rim. Ground drawn under a rim tile's transparent edge at the
        /// same tone makes the shadow run on unbroken from the black outline, instead of
        /// starting at the square cell line with a lit sliver or a dark notch inside it.</summary>
        private static Color32 DropTone => SectionLayer_ABMountainCap.EdgeShadowed;

        /// <summary>Open mass ground the cap tiles with rock: bare mountain top, or the floor a
        /// mined sky wall leaves behind. The cap's own IsMassCell rule minus the edifice half,
        /// which the caller has already excluded.</summary>
        private static bool IsOpenLedge(TerrainDef t, TerrainDef mountainTop)
        {
            return t != null && (t == mountainTop || ABMinedRockLookup.TryGetMinedRockDef(t, out _));
        }

        /// <summary>
        /// The LEDGE half (option 3 of .circinus/mockups/ledge-rim.html, built with
        /// SectionLayer_ABMountainCap.LedgeRockTile). The cap now tiles every open mass cell
        /// with the rock atlas and draws no field under it, so the tile's transparent edge and
        /// rounded corners show whatever the terrain layer drew: AB_MountainTop, near black.
        /// That is the dark square behind every rounded rim corner, the same fault the wall
        /// half fixes for standing rock.
        ///
        /// Only the neighbours the tile does NOT link to are candidates, because only those
        /// sides are transparent: mass and plateau ground link (the cap's Linked rule), so a
        /// rim is filled from the drop it faces and never from the plateau behind it. A
        /// see-through neighbour gives the ground its own view shows, flagged fromDrop so the
        /// caller draws it at the drop fan's tone. Any other unlinked neighbour (a laid floor,
        /// a rooftop) gives its own terrain at full tone.
        /// </summary>
        internal static bool TryPickLedgeGround(Map map, ABBandMap bands, TerrainGrid terrain,
            TerrainDef mountainTop, IntVec3 c, out TerrainDef def, out IntVec3 sample, out bool fromDrop)
        {
            def = null;
            sample = IntVec3.Invalid;
            fromDrop = false;
            int band = bands.BandOf(c);
            for (int i = 0; i < Search.Length; i++)
            {
                IntVec3 n = c + Search[i];
                if (!n.InBounds(map) || bands.InGutter(n) || bands.BandOf(n) != band)
                {
                    continue;
                }
                if (SectionLayer_ABMountainCap.Linked(map, terrain, mountainTop, n))
                {
                    continue;
                }
                TerrainDef tn = terrain.TerrainAt(n);
                if (tn == null)
                {
                    continue;
                }
                if (ABBands.ShowsBelow(tn))
                {
                    if (TryGroundSeenThrough(map, bands, terrain, mountainTop, c, n, null,
                        out def, out sample))
                    {
                        fromDrop = true;
                        return true;
                    }
                    continue;
                }
                // Water never: 1.6 water is screen-space and prints nothing here (ABWaterV2).
                if (tn.dontRender || tn.IsWater)
                {
                    continue;
                }
                def = tn;
                sample = n;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Option A: what the open cell beside this wall shows, applied under the wall.
        /// First non-rock neighbour in Search order decides:
        ///  - see-through (open air, wall top): the level that neighbour looks down on, read
        ///    from the column directly UNDER THE WALL at the same depth, so the ground runs
        ///    on under the corner as it would on that level. A sky mass there substitutes
        ///    this rock's own rough stone; a see-through cell there (cannot normally happen,
        ///    but a mined column could) falls back to the neighbour's own resolved ground.
        ///  - bare ledge (AB_MountainTop or a mined floor, no rock): with option 3 on, the
        ///    cap's fully linked rock tile for that ledge, returned in <paramref name="tile"/>
        ///    (def is then null); otherwise the rock's rough stone, which is what the
        ///    mountain-cap field paints there.
        ///  - anything else (plateau, floors, rooftops): that cell's own terrain.
        /// World-position-sampled terrain shaders make each of these continue seamlessly
        /// from the neighbour, since both are drawn at this level's coordinates.
        /// </summary>
        internal static bool TryPickGround(Map map, ABBandMap bands, TerrainGrid terrain, Building b,
            IntVec3 c, out TerrainDef def, out IntVec3 sample, out Material tile, out bool fromDrop)
        {
            def = null;
            sample = IntVec3.Invalid;
            tile = null;
            fromDrop = false;
            TerrainDef mountainTop = ABDefOf.AB_MountainTop;
            TerrainDef rough = b.def.building?.naturalTerrain;
            int band = bands.BandOf(c);
            for (int i = 0; i < Search.Length; i++)
            {
                IntVec3 n = c + Search[i];
                if (!n.InBounds(map) || bands.InGutter(n) || bands.BandOf(n) != band)
                {
                    continue;
                }
                Building nb = n.GetEdifice(map);
                if (nb != null && nb.def.mineable)
                {
                    continue;
                }
                TerrainDef tn = terrain.TerrainAt(n);
                if (tn == null)
                {
                    continue;
                }
                if (ABBands.ShowsBelow(tn))
                {
                    if (TryGroundSeenThrough(map, bands, terrain, mountainTop, c, n, rough,
                        out def, out sample))
                    {
                        fromDrop = true;
                        return true;
                    }
                    continue;
                }
                // A ledge under option 3 shows the cap's rock tile, so that is what continues
                // under the wall's corner; rough stone here would be a notch of the old field.
                if (IsOpenLedge(tn, mountainTop))
                {
                    Material t = SectionLayer_ABMountainCap.LedgeInteriorTileFor(map, bands, n);
                    if (t != null)
                    {
                        tile = t;
                        sample = n;
                        return true;
                    }
                }
                if (tn == mountainTop)
                {
                    if (rough == null)
                    {
                        continue;
                    }
                    def = rough;
                    sample = IntVec3.Invalid;
                    return true;
                }
                // Water never: 1.6 water is screen-space and prints nothing here (ABWaterV2).
                if (tn.dontRender || tn.IsWater)
                {
                    continue;
                }
                def = tn;
                sample = n;
                return true;
            }
            return false;
        }

        /// <summary>The ground a see-through neighbour <paramref name="n"/> of cell
        /// <paramref name="c"/> shows, for drawing under <paramref name="c"/>. Shared by the
        /// wall and ledge halves. <paramref name="rough"/> is the substitute for a mountain
        /// top found in the column under <paramref name="c"/>; null skips that case.</summary>
        private static bool TryGroundSeenThrough(Map map, ABBandMap bands, TerrainGrid terrain,
            TerrainDef mountainTop, IntVec3 c, IntVec3 n, TerrainDef rough,
            out TerrainDef def, out IntVec3 sample)
        {
            def = null;
            sample = IntVec3.Invalid;
            // Unfogged only: this layer draws no fog fan, so painting ground the
            // neighbour's own view shows as fog would both mismatch it and leak
            // unexplored terrain (the TryResolveVisibleFrom contract).
            if (!ABBands.TryResolveVisibleFrom(map, bands, n, true, out IntVec3 nBelow, out int drop))
            {
                return false;
            }
            // ⚠ THE NEIGHBOUR'S OWN VISIBLE GROUND FIRST, NOT THE COLUMN UNDER THE WALL.
            // A sky cell is mass only where the cell one Slot down carries a natural
            // roof, so the column under a sky wall is almost always MOUNTAIN on the
            // level below - rough stone, or more AB_MountainTop. Sampling it first
            // (build 0036 as written) painted stone-coloured square notches beside
            // the soil the open cell shows: option B's look, not option A's. The
            // column under the wall is kept only as the fallback for a neighbour
            // whose own ground is undrawable.
            TerrainDef tb = terrain.TerrainAt(nBelow);
            // Never water: 1.6 water is screen-space and prints nothing where the depth
            // pass never wrote (ABWaterV2), so it would leave the black this exists to hide.
            if (tb != null && !tb.dontRender && !tb.IsWater && tb != mountainTop)
            {
                def = tb;
                sample = nBelow;
                return true;
            }
            IntVec3 q = new IntVec3(c.x, 0, c.z - drop);
            if (!q.InBounds(map) || bands.InGutter(q) || map.fogGrid.IsFogged(q))
            {
                return false;
            }
            TerrainDef tq = terrain.TerrainAt(q);
            if (tq == mountainTop && rough != null)
            {
                def = rough;
                sample = IntVec3.Invalid;
                return true;
            }
            if (tq != null && !tq.dontRender && !tq.IsWater && tq != mountainTop)
            {
                def = tq;
                sample = q;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Lighting's question, answered for SectionLayer_ABBelowLighting: should this cell's
        /// thick roof be IGNORED when the overlay flags roofed corners?
        ///
        /// Vanilla's overlay lifts the alpha of every vertex touching a thick roof to 100,
        /// which dims it as indoors. On the surface that never reaches a mountain's edge,
        /// because GenStep_RocksFromGrid leaves the outer rock unroofed (the roof thresholds
        /// sit inside the mass). ABSkyBandGen roofs EVERY sky wall thick, edges included, so
        /// each edge wall and the half of every open neighbour that shares its corners were
        /// dimmed: soft dark squares under every rock corner, over the ground fill this layer
        /// paints and over the see-below view beside it (run #10). Answering true here makes a
        /// sky level's edge rock light exactly as the surface's does, and changes nothing that
        /// is simulated: the roof is still there for collapse, mining and temperature.
        ///
        /// Sky levels only, mineable rock only, and only at an exposed edge (an 8-neighbour
        /// on the same band that is neither rock nor roofed). Interior rock keeps its roof
        /// flag, so a sky mass still darkens toward its middle as a surface mountain does.
        /// </summary>
        internal static bool LitAsOpenEdge(Map map, ABBandMap bands, int idx)
        {
            // Not gated on `broken`: this reads grids only, and tying it to the fill's
            // failure would bring the dim corners back section by section.
            if (!Enabled || bands == null || !bands.Banded)
            {
                return false;
            }
            Building[] edifices = map.edificeGrid.InnerArray;
            Building b = edifices[idx];
            if (b == null || !b.def.mineable)
            {
                return false;
            }
            CellIndices indices = map.cellIndices;
            IntVec3 c = indices.IndexToCell(idx);
            if (bands.InGutter(c) || bands.LevelOf(c) <= 0)
            {
                return false;
            }
            return IsExposedEdge(map, bands, true, edifices, indices, map.roofGrid, c);
        }

        private static void AddQuad(LayerSubMesh sub, IntVec3 c, float y, Color32 color)
        {
            if (sub == null)
            {
                return;
            }
            int n = sub.verts.Count;
            sub.verts.Add(new Vector3(c.x, y, c.z));
            sub.verts.Add(new Vector3(c.x, y, c.z + 1));
            sub.verts.Add(new Vector3(c.x + 1, y, c.z + 1));
            sub.verts.Add(new Vector3(c.x + 1, y, c.z));
            sub.colors.Add(color);
            sub.colors.Add(color);
            sub.colors.Add(color);
            sub.colors.Add(color);
            sub.tris.Add(n);
            sub.tris.Add(n + 1);
            sub.tris.Add(n + 2);
            sub.tris.Add(n);
            sub.tris.Add(n + 2);
            sub.tris.Add(n + 3);
        }
    }
}
