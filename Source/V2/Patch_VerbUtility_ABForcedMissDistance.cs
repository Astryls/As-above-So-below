using HarmonyLib;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow;

[HarmonyPatch(typeof(VerbUtility), nameof(VerbUtility.CalculateAdjustedForcedMiss))]
internal static class Patch_VerbUtility_ABForcedMissDistance
{
    [HarmonyPriority(Priority.Last)]
    private static void Prefix(ref IntVec3 vector)
    {
        if (!ABCombatV2.Enabled || ABCombatV2.CurrentCastingVerb is not Verb_LaunchProjectile verb
            || ABCECompat.VerbCE?.IsInstanceOfType(verb) == true)
        {
            return;
        }

        Thing caster = verb.caster;
        LocalTargetInfo target = verb.CurrentTarget;
        if (caster == null || !caster.Spawned || !target.IsValid || (target.HasThing && target.Thing.Map != caster.Map)
            || vector != target.Cell - caster.Position)
        {
            return;
        }

        Map map = caster.Map;
        ABBandMap bands = ABBands.CompOf(map);
        if (!ABShaft.IsCrossBandPair(map, bands, caster.Position, target.Cell))
        {
            return;
        }

        float distance = ABShaft.CrossBandDistance(bands, caster.Position, target.Cell);
        // Vanilla only reads the horizontal length and uses whole-cell cutoffs at 3, 5 and 7.
        vector = new IntVec3(Mathf.FloorToInt(distance), 0, 0);
    }
}
