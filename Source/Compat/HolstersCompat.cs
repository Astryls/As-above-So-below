using System;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow;

/// <summary>
/// Holsters draws weapons itself, from the pawn's real position and rotation, so they miss the pose a pawn is drawn
/// with on stairs, ladders and elevators. This gives the weapons the same pose.
/// </summary>
internal static class HolstersCompat
{
    // The Workshop copy gets the suffix when a local copy is installed too.
    internal static bool Active => ModsConfig.IsActive("IwoRosiak.Holsters") || ModsConfig.IsActive("IwoRosiak.Holsters_steam");

    // Progression: Verticality's Holsters patch, disabled in Install.
    private const string VerticalityPatchId = "ferny.progressionverticality.aasb2holsterfix";

    // Set for each pawn before its weapons are drawn. Holsters draws on the main thread only.
    private static bool posed;
    private static int facing;
    private static Matrix4x4 pose;

    /// <summary>Run after all static constructors: Verticality patches in one, and their order is not fixed.</summary>
    internal static void Install()
    {
        try
        {
            // TEMPORARY: disable Progression: Verticality's Holsters patch. It is broken: it uses ABBelowDynamicDraw, which
            // this mod has removed, so every holstered weapon draw throws and the weapon is not drawn (#331). The patches
            // below replace it. Once Verticality removes its patch, remove this check and VerticalityPatchId too.
            if (Harmony.HasAnyPatches(VerticalityPatchId))
                HarmonyBoot.Harmony.UnpatchAll(VerticalityPatchId);

            var drawWeapons = AccessTools.Method("RimWorldHolsters.Core.WeaponDrawing.WeaponDrawingManager:DrawWeaponsFor");
            var handler = AccessTools.Constructor(AccessTools.TypeByName("RimWorldHolsters.Core.WeaponDrawingHandler"),
                new[] { typeof(Pawn), typeof(Vector3), typeof(Rot4) });
            var drawMatrix = AccessTools.Method("RimWorldHolsters.Core.IR_DisplayWeapon:AssembleDrawMatrix");
            if (drawWeapons == null || handler == null || drawMatrix == null)
            {
                Log.Warning(ABLog.Tag + " Holsters has changed; holstered weapons will not follow pawns on stairs and ladders.");
                return;
            }

            HarmonyBoot.Harmony.Patch(drawWeapons, prefix: new HarmonyMethod(typeof(HolstersCompat), nameof(ReadPose)));
            HarmonyBoot.Harmony.Patch(handler, prefix: new HarmonyMethod(typeof(HolstersCompat), nameof(UsePoseFacing)));
            HarmonyBoot.Harmony.Patch(drawMatrix, postfix: new HarmonyMethod(typeof(HolstersCompat), nameof(ApplyPose)));
        }
        catch (Exception e)
        {
            Log.Warning(ABLog.Tag + " Could not patch Holsters; holstered weapons will not follow pawns on stairs and ladders. " + e);
        }
    }

    private static void ReadPose(Pawn pawn)
    {
        posed = ABStairAnim.TryGetPose(pawn, out var clip);
        if (!posed)
            return;

        facing = clip.facing;
        // Holsters places weapons around SilhouettePos, which is still last frame's: on arrival, that is the other floor.
        // Take them from there to where the body is now, with the transform Patch_PawnRenderer_ABStairPose gives it.
        Vector3 from = pawn.Drawer.renderer.SilhouettePos;
        Vector3 to = pawn.DrawPos;
        to.y = from.y;
        pose = Matrix4x4.Translate(to)
            * Matrix4x4.TRS(new Vector3(clip.offX, 0f, clip.offZ), Quaternion.Euler(0f, clip.rot, 0f), new Vector3(clip.sx, 1f, clip.sz))
            * Matrix4x4.Translate(-from);
    }

    private static void UsePoseFacing(ref Rot4 pawnRotation)
    {
        if (posed && facing != ABStairAnim.FaceNone)
            pawnRotation = new Rot4(facing);
    }

    private static void ApplyPose(ref Matrix4x4 __result)
    {
        if (posed)
            __result = pose * __result;
    }
}
