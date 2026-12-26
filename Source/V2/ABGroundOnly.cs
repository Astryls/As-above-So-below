using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Anima trees and other special trees grow on the ground floor only. Map generation and
    /// IncidentWorker_AnimaTreeSpawn both ask this method for a cell.</summary>
    [HarmonyPatch(typeof(GenStep_SpecialTrees), nameof(GenStep_SpecialTrees.CanSpawnAt))]
    public static class Patch_GenStep_SpecialTrees_ABGroundOnly
    {
        private static void Postfix(IntVec3 c, Map map, ref bool __result)
        {
            if (!__result || map == null)
            {
                return;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    // Banded is false until the floors are built, so use the planned layout.
                    if (!ABBandedGeneration.TryPendingSurfaceRect(map, out CellRect pending, out _))
                    {
                        return;
                    }
                    if (!pending.Contains(c))
                    {
                        __result = false;
                    }
                    return;
                }
                if (bands.BandOf(c) != bands.surfaceBand)
                {
                    __result = false;
                }
            }
            catch
            {
                // Leave vanilla's verdict standing rather than losing the tree entirely.
            }
        }
    }
}
