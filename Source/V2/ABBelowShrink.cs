using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Makes the depth falloff stick on LIVE PAWNS drawn by the see-below pass, and applies
    /// the §73 transit clip pose (tread steps, ladder pulls, freight-lift ride).
    ///
    /// Everything else below the viewing band is printed into the map mesh, so
    /// SectionLayer_ABBelowV2 can shrink it by editing the vertices it just emitted. Pawns
    /// are not in that mesh - they are redrawn every frame - and DynamicDrawPhaseAt takes a
    /// POSITION and nothing else, so there is no per-call size to pass in.
    ///
    /// PawnRenderer does funnel every piece of a pawn (body, head, apparel, carried thing,
    /// held weapon) through one transform: PawnDrawParms.matrix. Right-multiplying a TRS
    /// there moves the whole pawn about its own draw root in one place, which is why this
    /// is two tiny patches rather than a per-piece hunt. Ported from V1, where it was found
    /// the hard way.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderer), "GetDrawParms")]
    public static class Patch_PawnRenderer_ABBelowShrink
    {
        private static void Postfix(ref PawnDrawParms __result)
        {
            try
            {
                // ⚠ OFF-MAP RENDERS ARE NOT THE MAP. BAIL BEFORE EITHER CHANNEL.
                //
                // GetDrawParms is not reached only from the map draw. PawnRenderer.RenderCache
                // builds parms for the pawn-cache CAMERA, which renders into a RenderTexture
                // through its own orthographic projection, and it has two callers:
                //
                //   PortraitsCache.RenderPortrait   -> Cache | Portrait  (colonist bar, the
                //                                      social/assign tabs, and every mod that
                //                                      shows a pawn portrait - LTO Colony
                //                                      Groups is the one that reported this)
                //   PawnRenderer (atlas frame bake) -> Cache             (the blit atlas that
                //                                      Patch_GenDraw_ABBlitScale then scales)
                //
                // Both channels below are MAP-SPACE effects and neither has any meaning in
                // that texture, so both were wrong there in a way that outlived the frame:
                //
                //   THE TRANSIT CLIP. Its guard is pawn STATE ("is this pawn on a ladder
                //   right now"), not draw state, so unlike the depth shrink it was live
                //   during a portrait render. A portrait taken while a colonist was mid-climb
                //   baked the clip's offset, squash and rotation - and the facing override -
                //   into the cached texture. PortraitsCache then serves that texture until
                //   something dirties it, so a one-second animation became a permanently
                //   displaced portrait. Two transits in a row caught a deeper phase of the
                //   sink and pushed the pawn clean out of the frame, which is exactly the
                //   "offsets it more each level until the character isn't visible" report.
                //
                //   THE DEPTH SHRINK. Latent rather than reported, and a double-scale: a
                //   first-touch atlas bake inside the see-below pass runs while
                //   BelowDrawScale is armed, so the shrink baked into the atlas frame and
                //   then Patch_GenDraw_ABBlitScale scaled the blit of it again -> s².
                //
                // Vanilla draws this exact line for the same reason - OverrideMaterialIfNeeded
                // skips the damage flash and the invisibility shader on `Cache || Portrait`.
                // Testing both (rather than Cache alone, which portraits do also set) keeps
                // this correct for anything that builds portrait parms by hand.
                if (__result.Portrait || __result.Cache)
                {
                    return;
                }
                // ⚠ TWO EFFECTS, ONE MATRIX, ONE PATCH. The depth cue (how far below the
                // viewed band this pawn is) and the transit clip (is it crossing a level
                // right now) are both a transform about the pawn's own draw root, and they
                // must MULTIPLY. Adding a second [HarmonyPatch] on GetDrawParms to carry
                // the second one would appear to work and would silently depend on patch
                // order forever after.
                //
                // ⚠ AND THEIR GUARDS ARE NOT THE SAME. BelowDrawScale is armed only inside
                // the see-below pass, so an early return on it would mean a pawn taking the
                // stairs on the band you are LOOKING AT never animated at all - which is
                // the common case.
                float s = ABBelowDynamicDraw.BelowDrawScale;
                if (s <= 0f)
                {
                    return; // falloff disabled
                }
                bool hasPose = ABStairAnim.TryGetPose(__result.pawn,
                    out ABStairAnim.ClipPose pose);
                if (!hasPose)
                {
                    if (s > 0.999f)
                    {
                        return; // nothing to do: the overwhelmingly common path
                    }
                    __result.matrix *= Matrix4x4.TRS(Vector3.zero, Quaternion.identity,
                        new Vector3(s, 1f, s));
                    return;
                }
                // The clip HALF specifically reached a matrix this frame - the depth
                // shrink alone must not count, or the counter reads healthy on any map
                // with a see-below pass. Interlocked inside: worker threads (§61/§14).
                ABStairAnim.NoteAnimApplied();
                // ⚠ THE SECOND CHANNEL, AND IT SAT UNUSED FOR TWO WINDOWS (§77a, rule 41).
                // PawnDrawParms.facing is a plain writable Rot4 on the struct we already
                // have by ref. Overriding it here rather than touching pawn.Rotation means
                // nothing that reads Rotation for GAMEPLAY - shooting, interaction spots,
                // Pawn_RotationTracker - sees the override, and it reverts by itself the
                // instant the clip stops applying. PawnDrawParms.ShouldRecache already
                // compares facing, so the render cache invalidates correctly on its own.
                if (pose.facing != ABStairAnim.FaceNone)
                {
                    __result.facing = new Rot4(pose.facing);
                }
                // Right-multiplied: the transform happens in the pawn's LOCAL space, so it
                // moves and scales about its own draw position and stays on its cell. A
                // left multiply would transform the world position too and slide every
                // below pawn towards the map origin.
                __result.matrix *= Matrix4x4.TRS(
                    new Vector3(pose.offX, 0f, pose.offZ),
                    Quaternion.Euler(0f, pose.rot, 0f),
                    new Vector3(pose.sx * s, 1f, pose.sz * s));
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: pawn pose/shrink failed: " + e.Message,
                    762195891);
            }
        }
    }

    /// <summary>
    /// ⚠ THE PART THAT LOOKED LIKE THE SHRINK "RANDOMLY STOPS WORKING".
    ///
    /// Beyond ZoomRootSize 18 a humanlike pawn renders from a cached atlas blit:
    /// ParallelGetPreRenderResults sets `useCached` and the draw positions a premade mesh
    /// directly at bodyPos, never reading PawnDrawParms.matrix at all. So the transform
    /// above silently evaporated at exactly the zoom levels a player uses to look down a
    /// column - colonists two levels down shrank while zoomed in and snapped back to full
    /// size when zoomed out, which reads as a flicker bug rather than a missing patch.
    ///
    /// ⚠ THE BLANKET FIX WAS REPLACED, DO NOT PUT IT BACK. This prefix used to force
    /// `disableCache` for EVERY below pawn, which is the most expensive render path in the
    /// game applied to the pawns this mod already draws the most awkwardly (three phases,
    /// serially, on the main thread). Patch_GenDraw_ABBlitScale now scales the blit itself,
    /// so the cache and the depth cue finally coexist, and ABBelowRenderCache decides per
    /// pawn - vetoing only the cases the blit genuinely cannot express (gear, transit
    /// clips, unaffordable first-touch bakes) and only when it would actually be visible.
    /// It arms SuppressCache for exactly those.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderer), "ParallelGetPreRenderResults")]
    public static class Patch_PawnRenderer_ABBelowDisableCache
    {
        private static void Prefix(PawnRenderer __instance, ref bool disableCache)
        {
            if (ABBelowRenderCache.SuppressCache)
            {
                disableCache = true;
                return;
            }
            // ⚠ THE TRANSIT CLIPS FALL INTO THE SAME TRAP AND FOR THE SAME REASON. A pawn
            // animating on the band you are looking at is NOT in the see-below pass, so the
            // check above misses it - and past ZoomRootSize 18 the cached atlas blit ignores
            // PawnDrawParms.matrix outright, so the clip (and the hide-at-landing dot, which
            // is nothing but a matrix scale) would evaporate at exactly the zoom a player
            // uses to watch someone take the stairs.
            try
            {
                if (ABStairAnim.IsAnimating(PawnRef(__instance)))
                {
                    disableCache = true;
                    ABStairAnim.NoteCacheVeto();
                }
            }
            catch
            {
                // Never break rendering over a cosmetic effect.
            }
        }

        private static readonly AccessTools.FieldRef<PawnRenderer, Pawn> PawnRef =
            AccessTools.FieldRefAccess<PawnRenderer, Pawn>("pawn");
    }
}
