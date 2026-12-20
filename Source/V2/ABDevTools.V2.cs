using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>V2 dev tools: inspect the band layout, force bands open, and place
    /// stairwells without waiting for a construction job.</summary>
    public static partial class ABDevTools
    {
        [DebugAction("As above", "AB2: band info", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2BandInfo()
        {
            Map map = Find.CurrentMap;
            if (map == null)
            {
                return;
            }
            ABBandMap b = ABBands.CompOf(map);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("map size: " + map.Size);
            if (b == null || !b.Banded)
            {
                sb.AppendLine("NOT BANDED (ordinary vanilla map).");
                sb.AppendLine("V2 enabled: " + ABV2.Enabled + " - banding applies to newly generated player colony maps.");
            }
            else
            {
                sb.AppendLine("bandCount=" + b.bandCount + " bandHeight=" + b.bandHeight
                    + " gutter=" + b.GutterRows + " slot=" + b.Slot
                    + " (aligned to " + ABBandMap.SlotAlignment + ")"
                    + " surfaceBand=" + b.surfaceBand);
                for (int i = 0; i < b.bandCount; i++)
                {
                    sb.AppendLine("  band " + i + " (level " + (i - b.surfaceBand) + ") rect=" + b.RectOfBand(i)
                        + " open=" + b.IsOpen(i));
                }
                sb.AppendLine("current view band: " + ABBandView.CurrentBand(map)
                    + " (level " + ABBandView.CurrentLevel(map) + ")");
                sb.Append(ABWormhole.DebugDump(map));
            }
            Log.Warning(ABLog.Tag + " V2 band info:\n" + sb);
            Messages.Message("AB2: band info written to log.", MessageTypeDefOf.TaskCompletion, false);
        }

        /// <summary>Per-pawn verdict from ONE below-pawn draw pass: drawn, or skipped and
        /// why. Run it from the band ABOVE the pawn you cannot see - if the pawn is listed
        /// DRAW then the masking is fine and the problem is draw order or altitude; if it is
        /// listed SKIP the reason names the filter that rejected it.</summary>
        [DebugAction("As above", "AB2: below pawn report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2BelowPawnReport()
        {
            ABBelowDynamicDraw.ReportNextPass = true;
            Messages.Message("AB2: below pawn report armed for the next frame - see log.",
                MessageTypeDefOf.TaskCompletion, false);
        }

        /// <summary>Point-in-time view of every in-flight transit. Use when pawns or animals
        /// look stuck at a stairwell: an ageing record whose distToNear is not shrinking is a
        /// stuck pawn, a young record with a large distance is one still walking.</summary>
        [DebugAction("As above", "AB2: transit health", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2TransitHealth()
        {
            Map map = Find.CurrentMap;
            if (map == null)
            {
                return;
            }
            Log.Warning(ABLog.Tag + " V2 transit health:\n" + ABWormholePather.HealthReport(map));
            Messages.Message("AB2: transit health written to log.", MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("As above", "AB2: toggle transit logging", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleTransitLog()
        {
            ABV2Debug.LogTransit = !ABV2Debug.LogTransit;
            Messages.Message("AB2: transit logging " + (ABV2Debug.LogTransit ? "ON" : "OFF") + ".",
                MessageTypeDefOf.TaskCompletion, false);
            Log.Warning(ABLog.Tag + " transit logging " + (ABV2Debug.LogTransit ? "ON" : "OFF"));
        }

        [DebugAction("As above", "AB2: toggle combat logging", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleCombatLog()
        {
            ABV2Debug.LogCombat = !ABV2Debug.LogCombat;
            Messages.Message("AB2: combat logging " + (ABV2Debug.LogCombat ? "ON" : "OFF") + ".",
                MessageTypeDefOf.TaskCompletion, false);
            Log.Warning(ABLog.Tag + " combat logging " + (ABV2Debug.LogCombat ? "ON" : "OFF"));
        }

        /// <summary>A/B for the retracting rock field. OFF = the historical full-cell opaque
        /// quad, which squares off the mass silhouette past its own black outline once per
        /// level; ON = the fill eroded to the tile's own link rule so it hides under the art.
        /// Flips all three emitters at once (cap in-band, cross-level, below-terrain base) -
        /// they are one look and splitting the switch would invite half-fixing it.</summary>
        [DebugAction("As above", "AB2: toggle mass field fade", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleMassFieldFade()
        {
            SectionLayer_ABMountainCap.MassFieldFadeEnabled =
                !SectionLayer_ABMountainCap.MassFieldFadeEnabled;
            Messages.Message(
                "AB2: mass field fade "
                    + (SectionLayer_ABMountainCap.MassFieldFadeEnabled ? "ON (retracts under the outline)" : "OFF (full-cell square)"),
                MessageTypeDefOf.TaskCompletion, false);
            V2ApplyBisect();
        }

        /// <summary>A/B for the corner fillers the cap prints in-band and the see-below
        /// silhouette and mass representation print. NOT the four in-cell fillers
        /// SectionLayer_ABRockRootFill lays under a wall's corners: those stay, or every wall
        /// corner would open onto black. While fillers are off the cap keeps its rough-stone
        /// field under tiled ledges, so the A/B shows only the tiles' own corner rounding. Run #6 showed small dark ticks with a pale
        /// strip at rim-tile corners in the see-below view; a filler is one of two candidates
        /// (the other is the eroded base quad under the rim), and this splits them.</summary>
        [DebugAction("As above", "AB2: toggle cap corner fillers", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleCapCornerFillers()
        {
            SectionLayer_ABMountainCap.CornerFillersEnabled = !SectionLayer_ABMountainCap.CornerFillersEnabled;
            Messages.Message(
                "AB2: cap corner fillers " + (SectionLayer_ABMountainCap.CornerFillersEnabled ? "ON" : "OFF"),
                MessageTypeDefOf.TaskCompletion, false);
            V2ApplyBisect();
        }

        /// <summary>A/B for the build 0052 stone border rule (SectionLayer_ABMountainCap.StoneBorderRule).
        /// OFF restores build 0051's fades: every mass cell beside meadow ground takes one.</summary>
        [DebugAction("As above", "AB2: toggle stone border rule", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleStoneBorderRule()
        {
            SectionLayer_ABMountainCap.StoneBorderRule = !SectionLayer_ABMountainCap.StoneBorderRule;
            Messages.Message(
                "AB2: stone border rule " + (SectionLayer_ABMountainCap.StoneBorderRule ? "ON (build 0053)" : "OFF (build 0051 fades)"),
                MessageTypeDefOf.TaskCompletion, false);
            V2ApplyBisect();
        }

        /// <summary>A/B for the build 0052 south filler stretch (SectionLayer_ABMountainCap.SouthFillerStretch).
        /// OFF is vanilla's filler geometry.</summary>
        [DebugAction("As above", "AB2: toggle south filler stretch", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleSouthFillerStretch()
        {
            SectionLayer_ABMountainCap.SouthFillerStretch = !SectionLayer_ABMountainCap.SouthFillerStretch;
            Messages.Message(
                "AB2: south filler stretch " + (SectionLayer_ABMountainCap.SouthFillerStretch ? "ON (build 0053)" : "OFF (vanilla)"),
                MessageTypeDefOf.TaskCompletion, false);
            V2ApplyBisect();
        }

        /// <summary>A/B for option 3 (SectionLayer_ABMountainCap.LedgeRockTile): ON tiles every
        /// sky ledge cell with the rock atlas and fills the rim tiles' transparent corners with
        /// the drop; OFF restores the rough-stone field with edge tiles only on the rim, which
        /// is the cell-grid seam pattern of run #4. Rebakes the whole map (the cap, the root
        /// fill and the see-below silhouettes all read it).</summary>
        [DebugAction("As above", "AB2: toggle ledge rock tile", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleLedgeRockTile()
        {
            SectionLayer_ABMountainCap.LedgeRockTile = !SectionLayer_ABMountainCap.LedgeRockTile;
            Messages.Message(
                "AB2: ledge rock tile " + (SectionLayer_ABMountainCap.LedgeRockTile ? "ON (option 3)" : "OFF (field plus rim tiles)"),
                MessageTypeDefOf.TaskCompletion, false);
            V2ApplyBisect();
        }

        /// <summary>A/B for SectionLayer_ABRockRootFill AND its lighting exemption
        /// (LitAsOpenEdge): OFF shows the pre-fix rock corners (dim squares and black notches
        /// on sky levels, the lit strip under a sunlit rock face). The lighting half is baked
        /// into the overlay mesh, so the toggle rebakes the whole map. With Shadow Fix active
        /// the shade half is never built, so OFF changes nothing on the surface; the stamp
        /// records shadowFix= for that reason.</summary>
        [DebugAction("As above", "AB2: toggle rock root fill", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleRockRootFill()
        {
            SectionLayer_ABRockRootFill.Enabled = !SectionLayer_ABRockRootFill.Enabled;
            Messages.Message(
                "AB2: rock root fill " + (SectionLayer_ABRockRootFill.Enabled ? "ON"
                    : SectionLayer_ABMountainCap.LedgeRockTile ? "OFF (nothing under rock corners: worse than pre-fix while ledge rock tile is on)"
                    : "OFF (pre-fix corners)"),
                MessageTypeDefOf.TaskCompletion, false);
            Find.CurrentMap?.mapDrawer?.RegenerateEverythingNow();
            // Logged as well as shown, so a screenshot from an A/B session can be matched to
            // the state it was taken in (the other bisects log via V2ApplyBisect).
            Log.Warning(ABLog.Tag + " AB2 bisect: " + ABV2Debug.StateSummary());
        }

        /// <summary>A/B for the multi-level descent. OFF = one level per column (the shared
        /// descent's own answer); ON = keep descending through mass to the first solid floor.
        /// Kept separate from the field fade because they fail differently: the fade is a
        /// look, this one is a COST.</summary>
        [DebugAction("As above", "AB2: toggle mass depth cut", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleMassDepthCut()
        {
            SectionLayer_ABMountainCap.MassDepthCutEnabled =
                !SectionLayer_ABMountainCap.MassDepthCutEnabled;
            Messages.Message(
                "AB2: mass depth cut "
                    + (SectionLayer_ABMountainCap.MassDepthCutEnabled ? "ON (through to the first floor)" : "OFF (one level)"),
                MessageTypeDefOf.TaskCompletion, false);
            V2ApplyBisect();
        }

        [DebugAction("As above", "AB2: bisect - toggle below terrain", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleBelowTerrain()
        {
            ABV2Debug.DrawBelowTerrain = !ABV2Debug.DrawBelowTerrain;
            V2ApplyBisect();
        }

        [DebugAction("As above", "AB2: bisect - toggle below things", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleBelowThings()
        {
            ABV2Debug.DrawBelowThings = !ABV2Debug.DrawBelowThings;
            V2ApplyBisect();
        }

        [DebugAction("As above", "AB2: bisect - toggle below air mask", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleBelowAirMask()
        {
            ABV2Debug.DrawBelowAirMask = !ABV2Debug.DrawBelowAirMask;
            V2ApplyBisect();
        }

        [DebugAction("As above", "AB2: bisect - toggle below lighting", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleBelowLighting()
        {
            ABV2Debug.DrawBelowLighting = !ABV2Debug.DrawBelowLighting;
            V2ApplyBisect();
        }

        [DebugAction("As above", "AB2: bisect - toggle below water depth", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleBelowWater()
        {
            ABV2Debug.DrawBelowWater = !ABV2Debug.DrawBelowWater;
            V2ApplyBisect();
        }

        /// <summary>Space-map bisect: the depth-only curtain that hides the neighbouring
        /// level's straddling rows. Off = the pre-curtain behaviour on those maps.</summary>
        [DebugAction("As above", "AB2: bisect - toggle space curtain", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleSpaceCurtain()
        {
            ABBandCurtain.SpaceCurtainOff = !ABBandCurtain.SpaceCurtainOff;
            Messages.Message("AB2 bisect: space curtain " + (ABBandCurtain.SpaceCurtainOff ? "OFF" : "ON"),
                MessageTypeDefOf.TaskCompletion, false);
        }

        /// <summary>Space-map bisect: what the terrain layer's ShadowMask submesh does on a
        /// space map. Cycles rebuilt-for-void (the shipped rule) -> vanilla (untouched)
        /// -> off, and re-bakes every terrain section so the change is on screen at once.
        /// The one instrument that separates the mask from everything else drawn over the
        /// planet: if the tint over a level follows this setting, it is the mask.</summary>
        [DebugAction("As above", "AB2: bisect - cycle space shadow mask", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2CycleSpaceShadowMask()
        {
            int mode = (Patch_SectionLayer_Terrain_ABUnmaskShadows.SpaceMaskMode + 1) % 3;
            Patch_SectionLayer_Terrain_ABUnmaskShadows.SpaceMaskMode = mode;
            Find.CurrentMap?.mapDrawer?.RegenerateEverythingNow(); // every section, not just the ones in view: a partial re-bake reads as a patchwork of squares
            string label = mode == 0 ? "REBUILT for void cells" : mode == 1 ? "VANILLA (untouched)" : "OFF";
            Messages.Message("AB2 bisect: space shadow mask " + label, MessageTypeDefOf.TaskCompletion, false);
            Log.Warning(ABLog.Tag + " AB2 bisect: space shadow mask " + label);
        }

        /// <summary>Everything the water systems know, per band. Run it BEFORE theorising
        /// about water: the per-band census separates "the river never generated" from "the
        /// river generated three levels up and was carved away", and the flow/global readout
        /// separates a missing depth pass from a stretched shader UV.</summary>
        [DebugAction("As above", "AB2: water report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2WaterReport()
        {
            Log.Warning(ABLog.Tag + " V2 water report:\n" + ABWaterBand.Report(Find.CurrentMap));
            Messages.Message("AB2: water report written to log.", MessageTypeDefOf.TaskCompletion, false);
        }

        private static void V2ApplyBisect()
        {
            Map map = Find.CurrentMap;
            map?.mapDrawer?.RegenerateEverythingNow();
            Messages.Message("AB2 bisect: " + ABV2Debug.StateSummary(),
                MessageTypeDefOf.TaskCompletion, false);
            Log.Warning(ABLog.Tag + " AB2 bisect: " + ABV2Debug.StateSummary());
        }

        [DebugAction("As above", "AB2: below layer report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2BelowLayerReport()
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
            sb.AppendLine("cell " + c + " band=" + ABBands.BandOf(map, c)
                + " terrain=" + map.terrainGrid.TerrainAt(c).defName);
            sb.AppendLine("DebugViewSettings.drawShadows=" + DebugViewSettings.drawShadows);

            Section target = null;
            foreach (Section sec in AllSectionsOf(map))
            {
                if (sec.CellRect.Contains(c))
                {
                    target = sec;
                    break;
                }
            }
            if (target == null)
            {
                sb.AppendLine("no section found for that cell");
                Log.Warning(ABLog.Tag + " V2 below layer report:\n" + sb);
                return;
            }
            sb.AppendLine("section botLeft=" + target.botLeft);
            foreach (SectionLayer layer in SectionLayersOf(target))
            {
                string name = layer.GetType().Name;
                // "SectionLayer_AB", NOT "SectionLayer_ABBelow".
                //
                // The narrower prefix silently excluded SectionLayer_ABMountainCap from
                // every report this tool has ever produced - and the cap is one of the
                // layers that draws INTO the below view (§6a), so the instrument was blind
                // in exactly the place the below view is most likely to be wrong. A report
                // that omits a layer reads identically to a report proving that layer
                // emitted nothing, which is worse than no report at all: it invites the
                // conclusion that the cap is innocent.
                //
                // Found while diagnosing MO's golem formations rendering as four Better
                // Mountains rock sprites from above; the first report came back with no cap
                // line and nearly closed that hypothesis.
                bool ours = name.StartsWith("SectionLayer_AB");
                bool shadowy = name.Contains("Shadow");
                if (!ours && !shadowy)
                {
                    continue;
                }
                // The rock root fill is hidden at DRAW time by its toggle, not through
                // Visible, so Visible alone would read True for a layer drawing nothing.
                sb.AppendLine(name + "  visible=" + layer.Visible
                    + (layer is SectionLayer_ABRockRootFill ? "  enabled=" + SectionLayer_ABRockRootFill.Enabled : "")
                    + "  subMeshes=" + layer.subMeshes.Count);
                for (int i = 0; i < layer.subMeshes.Count; i++)
                {
                    LayerSubMesh sm = layer.subMeshes[i];
                    string mat = sm.material != null ? sm.material.name : "null";
                    sb.AppendLine("    [" + i + "] verts=" + sm.verts.Count
                        + " tris=" + sm.tris.Count
                        + " finalized=" + sm.finalized
                        + " disabled=" + sm.disabled
                        + " queue=" + (sm.material != null ? sm.material.renderQueue.ToString() : "?")
                        + " mat=" + mat);
                }
            }
            Log.Warning(ABLog.Tag + " V2 below layer report:\n" + sb);
            Messages.Message("AB2: below layer report written to log.",
                MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("As above", "AB2: lighting report", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2LightingReport()
        {
            Map map = Find.CurrentMap;
            if (map == null)
            {
                return;
            }
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("banded: " + ABBands.Banded(map));
            ABBandMap b = ABBands.CompOf(map);
            IntVec3 c = UI.MouseCell();
            if (!c.InBounds(map))
            {
                // The debug window has the pointer more often than not, and a report that
                // then prints only its header is a wasted launch (runs #42 and #45). With
                // no cell under the mouse, probe the viewed level itself: the first empty,
                // unroofed, see-through-or-void cell walking out from the band's centre.
                c = FindProbeCell(map, b);
                sb.AppendLine("(mouse off map; probing " + c + " on the viewed level)");
                if (!c.InBounds(map))
                {
                    Log.Warning(ABLog.Tag + " V2 lighting report:\n" + sb);
                    return;
                }
            }
            sb.AppendLine("cell " + c + " band=" + ABBands.BandOf(map, c)
                + " level=" + ABBands.LevelOf(map, c)
                + " terrain=" + map.terrainGrid.TerrainAt(c).defName
                + " roof=" + (map.roofGrid.RoofAt(c)?.defName ?? "none"));
            sb.AppendLine("  glow here: " + map.glowGrid.VisualGlowAt(c));
            if (b != null && b.Banded)
            {
                IntVec3 below = new IntVec3(c.x, 0, c.z - b.Slot);
                if (below.InBounds(map))
                {
                    sb.AppendLine("  below " + below + " terrain="
                        + map.terrainGrid.TerrainAt(below).defName
                        + " roof=" + (map.roofGrid.RoofAt(below)?.defName ?? "none")
                        + " edifice=" + (below.GetEdifice(map)?.def.defName ?? "none")
                        + " fogged=" + map.fogGrid.IsFogged(below));
                    sb.AppendLine("  glow below: " + map.glowGrid.VisualGlowAt(below));
                }
                if (ABBands.TryResolveVisibleFrom(map, b, c, false, out IntVec3 seen, out int drop))
                {
                    sb.AppendLine("  overlay source (TryResolveVisibleFrom): " + seen + " drop=" + drop
                        + " terrain=" + map.terrainGrid.TerrainAt(seen).defName
                        + " roof=" + (map.roofGrid.RoofAt(seen)?.defName ?? "none")
                        + " glow=" + map.glowGrid.VisualGlowAt(seen));
                }
                else
                {
                    sb.AppendLine("  overlay source: the cell itself (nothing visible below)");
                }
                // Roof census per band: the overlay's only alpha source for an empty cell
                // is a roof, so a roofed void would explain a dimmed level outright.
                for (int band = 0; band < b.bandCount; band++)
                {
                    int roofed = 0;
                    int vacuum = 0;
                    int air = 0;
                    foreach (IntVec3 cell in b.RectOfBand(band))
                    {
                        if (map.roofGrid.Roofed(cell)) roofed++;
                        TerrainDef t = map.terrainGrid.TerrainAt(cell);
                        if (t != null && t.exposesToVacuum) vacuum++;
                        if (ABBands.ShowsBelow(t)) air++;
                    }
                    sb.AppendLine("  band " + band + ": roofed=" + roofed + " vacuum=" + vacuum
                        + " seeThrough=" + air + " of " + b.RectOfBand(band).Area);
                }
            }
            // The decisive number: if vanilla's overlay is still Visible on a banded map,
            // below content is being darkened twice.
            int vanillaVisible = 0;
            int oursVisible = 0;
            foreach (Section sec in AllSectionsOf(map))
            {
                foreach (SectionLayer layer in SectionLayersOf(sec))
                {
                    if (layer is SectionLayer_LightingOverlay && layer.Visible)
                    {
                        vanillaVisible++;
                    }
                    else if (layer is SectionLayer_ABBelowLighting && layer.Visible)
                    {
                        oursVisible++;
                    }
                }
            }
            sb.AppendLine("vanilla lighting layers still visible: " + vanillaVisible
                + "  (MUST be 0 on a banded map)");
            sb.AppendLine("AB below-lighting layers visible: " + oursVisible);
            AppendOverlayForensics(map, c, sb);
            Log.Warning(ABLog.Tag + " V2 lighting report:\n" + sb);
            Messages.Message("AB2: lighting report written to log.", MessageTypeDefOf.TaskCompletion, false);
        }

        /// <summary>
        /// THE DIM-RECTANGLE INSTRUMENT (orbit report). Our overlay dims the void of a
        /// space level while vanilla's exterior overlay, drawn with (0,0,0,0) outside the
        /// map with the same material, does not. Everything that could differ between the
        /// two draws is printed side by side for the cell under the mouse: the five vertex
        /// colours our mesh actually holds, vanilla's own (still-baked, invisible) layer's
        /// colours for the same cell, the material's colour / shader / queue, what the
        /// exterior layer holds, the terrain layer's ShadowMask submesh for the section,
        /// and the sky. Read with "AB2: bisect - zero below lighting colours": if the
        /// dimming survives all-zero colours, the colours are not the cause.
        /// </summary>
        private static void AppendOverlayForensics(Map map, IntVec3 c, StringBuilder sb)
        {
            try
            {
                Material lo = MatBases.LightOverlay;
                sb.AppendLine("materials: LightOverlay color=" + lo.color + " shader=" + lo.shader?.name
                    + " queue=" + lo.renderQueue + " | ShadowMask shader=" + MatBases.ShadowMask.shader?.name
                    + " queue=" + MatBases.ShadowMask.renderQueue + " color=" + MatBases.ShadowMask.color
                    + " | FogOfWar color=" + MatBases.FogOfWar.color + " queue=" + MatBases.FogOfWar.renderQueue);
                sb.AppendLine("sky: glow=" + map.skyManager.CurSkyGlow + " disableSkyLighting="
                    + map.Biome?.disableSkyLighting + " backdrop=" + ABSpaceBackdrop.HasWorldBackdrop(map)
                    + " drawMapClippers=" + map.DrawMapClippers + " hour=" + GenLocalDate.HourInteger(map));
                sb.AppendLine("cell: roof=" + (map.roofGrid.RoofAt(c)?.defName ?? "none")
                    + " edifice=" + (c.GetEdifice(map)?.def.defName ?? "none")
                    + " fogged=" + map.fogGrid.IsFogged(c));
                MapDrawLayer_ExteriorLightingOverlay ext = map.mapDrawer.GetGlobalLayer<MapDrawLayer_ExteriorLightingOverlay>();
                if (ext == null)
                {
                    sb.AppendLine("exterior overlay: NOT PRESENT");
                }
                else
                {
                    sb.Append("exterior overlay: visible=" + ext.Visible + " dirty=" + ext.Dirty + " submeshes=" + ext.subMeshes.Count);
                    for (int i = 0; i < ext.subMeshes.Count; i++)
                    {
                        LayerSubMesh sm = ext.subMeshes[i];
                        Color32[] cols = sm.mesh != null ? sm.mesh.colors32 : null;
                        sb.Append(" [" + sm.material?.name + " verts=" + (sm.mesh != null ? sm.mesh.vertexCount : -1)
                            + " layer=" + sm.renderLayer + " disabled=" + sm.disabled
                            + " c0=" + (cols != null && cols.Length > 0 ? cols[0].ToString() : "-") + "]");
                    }
                    sb.AppendLine();
                }
                Section section = map.mapDrawer.SectionAt(c);
                foreach (SectionLayer layer in SectionLayersOf(section))
                {
                    if (layer is SectionLayer_ABBelowLighting ours)
                    {
                        sb.AppendLine(ours.ReportAt(c));
                    }
                    else if (layer is SectionLayer_LightingOverlay vanilla)
                    {
                        string report;
                        try
                        {
                            report = vanilla.GlowReportAt(c).Replace("\n", " ");
                        }
                        catch (Exception e)
                        {
                            report = "(GlowReportAt threw: " + e.GetType().Name + ")";
                        }
                        sb.AppendLine("  vanilla overlay (invisible, still baked): visible=" + vanilla.Visible
                            + " " + report);
                    }
                    else if (layer is SectionLayer_Terrain terrain)
                    {
                        for (int i = 0; i < terrain.subMeshes.Count; i++)
                        {
                            LayerSubMesh sm = terrain.subMeshes[i];
                            if (sm.material == MatBases.ShadowMask)
                            {
                                sb.AppendLine("  terrain ShadowMask submesh: verts=" + (sm.mesh != null ? sm.mesh.vertexCount : -1)
                                    + " disabled=" + sm.disabled + " finalized=" + sm.finalized
                                    + " mode=" + Patch_SectionLayer_Terrain_ABUnmaskShadows.SpaceMaskMode);
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                sb.AppendLine("forensics threw: " + e);
            }
        }

        /// <summary>Third arm of the dim-rectangle instrument: vanilla's own overlay drawn
        /// instead of ours (ours off, vanilla un-suppressed). If vanilla's dims the void of
        /// this map the same way, the dimming is the map's lighting and not this layer.</summary>
        [DebugAction("As above", "AB2: bisect - vanilla lighting instead of ours", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleVanillaLighting()
        {
            bool on = !Patch_LightingOverlay_ABSuppressOnBanded.LetVanillaDraw;
            Patch_LightingOverlay_ABSuppressOnBanded.LetVanillaDraw = on;
            ABV2Debug.DrawBelowLighting = !on;
            Messages.Message("AB2 bisect: " + (on ? "VANILLA lighting overlay drawing, ours off" : "ours drawing, vanilla suppressed"),
                MessageTypeDefOf.TaskCompletion, false);
            Log.Warning(ABLog.Tag + " AB2 bisect: " + (on ? "VANILLA lighting overlay drawing, ours off" : "ours drawing, vanilla suppressed"));
            Find.CurrentMap?.mapDrawer?.RegenerateEverythingNow(); // every section, not just the ones in view: a partial re-bake reads as a patchwork of squares
        }

        /// <summary>Space-map instrument: cut the lighting overlay's quads over void cells.
        /// Vanilla dims the void at night on purpose, so this is NOT the shipped rule - it
        /// exists to tell which side of the map edge a brightness step is on.</summary>
        [DebugAction("As above", "AB2: bisect - cut overlay over void", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleOverlayOverVoid()
        {
            SectionLayer_ABBelowLighting.VoidCut = !SectionLayer_ABBelowLighting.VoidCut;
            string label = SectionLayer_ABBelowLighting.VoidCut ? "CUT (void undimmed)" : "OFF (shipped rule: the void dims with the sky)";
            Messages.Message("AB2 bisect: overlay over void " + label, MessageTypeDefOf.TaskCompletion, false);
            Log.Warning(ABLog.Tag + " AB2 bisect: overlay over void " + label);
            Find.CurrentMap?.mapDrawer?.RegenerateEverythingNow(); // every section, not just the ones in view: a partial re-bake reads as a patchwork of squares
        }

        [DebugAction("As above", "AB2: bisect - zero below lighting colours", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleZeroBelowLightingColors()
        {
            SectionLayer_ABBelowLighting.ZeroColors = !SectionLayer_ABBelowLighting.ZeroColors;
            Messages.Message("AB2 bisect: below lighting colours " + (SectionLayer_ABBelowLighting.ZeroColors ? "ALL ZERO" : "normal"),
                MessageTypeDefOf.TaskCompletion, false);
            Log.Warning(ABLog.Tag + " AB2 bisect: below lighting colours " + (SectionLayer_ABBelowLighting.ZeroColors ? "ALL ZERO" : "normal"));
            Find.CurrentMap?.mapDrawer?.RegenerateEverythingNow(); // every section, not just the ones in view: a partial re-bake reads as a patchwork of squares
        }

        /// <summary>A void cell on the viewed level for the lighting report: walks outward
        /// from the band centre for a cell with no roof, no edifice and see-through or
        /// vacuum terrain. Falls back to the band centre itself.</summary>
        private static IntVec3 FindProbeCell(Map map, ABBandMap b)
        {
            CellRect band = b != null && b.Banded
                ? b.RectOfBand(ABBandView.CurrentBand(map))
                : new CellRect(0, 0, map.Size.x, map.Size.z);
            IntVec3 centre = band.CenterCell;
            // RadialPattern is sorted by distance, so the first hit is the nearest.
            foreach (IntVec3 d in GenRadial.RadialPattern)
            {
                IntVec3 c = centre + d;
                if (!band.Contains(c) || !c.InBounds(map))
                {
                    continue;
                }
                TerrainDef t = map.terrainGrid.TerrainAt(c);
                if (t != null && (t.exposesToVacuum || ABBands.ShowsBelow(t))
                    && map.roofGrid.RoofAt(c) == null && c.GetEdifice(map) == null)
                {
                    return c;
                }
            }
            return centre;
        }

        private static IEnumerable<Section> AllSectionsOf(Map map)
        {
            Section[,] arr = (Section[,])AccessTools.Field(typeof(MapDrawer), "sections").GetValue(map.mapDrawer);
            if (arr == null)
            {
                yield break;
            }
            foreach (Section s in arr)
            {
                if (s != null)
                {
                    yield return s;
                }
            }
        }

        private static List<SectionLayer> SectionLayersOf(Section sec)
        {
            return (List<SectionLayer>)AccessTools.Field(typeof(Section), "layers").GetValue(sec);
        }

        /// <summary>Opens the camera-bounds calibration readout. The window UNLOCKS the
        /// band clamp while it is open, so the camera can be pushed past the currently
        /// baked limits to find better ones; the numbers it reports get baked into
        /// ABCameraBounds.For(level).</summary>
        /// <summary>Bisect for the drafted group-move bug: three drafted pawns ordered to
        /// one cell, only one moves. Flip these ONE AT A TIME and re-test - whichever
        /// restores group movement owns the bug.</summary>
        [DebugAction("As above", "AB2: bisect - toggle click-through", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleClickThrough()
        {
            ABBelowClickThrough.Enabled = !ABBelowClickThrough.Enabled;
            Messages.Message("AB2: below click-through / select-through "
                + (ABBelowClickThrough.Enabled ? "ON" : "OFF"),
                MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("As above", "AB2: bisect - toggle below multi-select", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2ToggleBelowMultiSelect()
        {
            Patch_ThingSelectionUtility_ABBelow.Enabled = !Patch_ThingSelectionUtility_ABBelow.Enabled;
            Messages.Message("AB2: below multi-select "
                + (Patch_ThingSelectionUtility_ABBelow.Enabled ? "ON" : "OFF"),
                MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("As above", "AB2: camera calibration", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2CameraCalibration()
        {
            Find.WindowStack.Add(new Dialog_ABCameraCalibration());
        }

        [DebugAction("As above", "AB2: open all bands", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2OpenAllBands()
        {
            Map map = Find.CurrentMap;
            ABBandMap b = ABBands.CompOf(map);
            if (b == null || !b.Banded)
            {
                Messages.Message("AB2: this map is not banded.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            for (int i = 0; i < b.bandCount; i++)
            {
                b.Open(i);
                foreach (IntVec3 c in b.RectOfBand(i))
                {
                    if (c.InBounds(map))
                    {
                        map.fogGrid.Unfog(c);
                    }
                }
            }
            Messages.Message("AB2: all " + b.bandCount + " bands opened and unfogged.",
                MessageTypeDefOf.TaskCompletion, false);
        }

        [DebugAction("As above", "AB2: place stairs down here", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2PlaceStairsDown()
        {
            V2PlaceStairs("AB2_StairsDown");
        }

        [DebugAction("As above", "AB2: place stairs up here", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2PlaceStairsUp()
        {
            V2PlaceStairs("AB2_StairsUp");
        }

        private static void V2PlaceStairs(string defName)
        {
            Map map = Find.CurrentMap;
            if (map == null)
            {
                return;
            }
            IntVec3 cell = UI.MouseCell();
            if (!cell.InBounds(map))
            {
                return;
            }
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null)
            {
                Messages.Message("AB2: " + defName + " def missing.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            try
            {
                ClearCell(map, cell);
                Thing t = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
                // Owned BEFORE the spawn: the far end is created inside SpawnSetup and takes
                // this end's faction there. Setting it afterwards left the far end unowned
                // for good (a factionless door lets canOpenFactionlessDoors animals through).
                t.SetFactionDirect(Faction.OfPlayer);
                GenSpawn.Spawn(t, cell, map, WipeMode.Vanish);
                Messages.Message("AB2: placed " + def.label + " at " + cell + ".",
                    MessageTypeDefOf.TaskCompletion, false);
            }
            catch (Exception e)
            {
                Log.Error(ABLog.Tag + " V2: stairs placement failed: " + e);
            }
        }
    }
}
