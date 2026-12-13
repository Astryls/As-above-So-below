using HarmonyLib;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    [HarmonyPatch(typeof(PawnRenderer), "GetDrawParms")]
    internal static class Patch_PawnRenderer_ABStairPose
    {
        private static void Postfix(ref PawnDrawParms __result)
        {
            if (__result.Portrait || __result.Cache || !ABStairAnim.TryGetPose(__result.pawn, out var pose))
                return;

            if (pose.facing != ABStairAnim.FaceNone)
                __result.facing = new Rot4(pose.facing);

            __result.matrix *= Matrix4x4.TRS(new Vector3(pose.offX, 0f, pose.offZ),
                Quaternion.Euler(0f, pose.rot, 0f), new Vector3(pose.sx, 1f, pose.sz));
        }
    }

    [HarmonyPatch(typeof(PawnRenderer), "ParallelGetPreRenderResults")]
    internal static class Patch_PawnRenderer_ABStairAtlas
    {
        // The far-zoom atlas quad does not use PawnDrawParms.matrix.
        private static void Prefix(Pawn ___pawn, ref bool disableCache)
        {
            if (ABStairAnim.TryGetPose(___pawn, out _))
            {
                disableCache = true;
            }
        }
    }
}
