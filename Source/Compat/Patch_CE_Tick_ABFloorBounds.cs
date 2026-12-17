using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow;

[HarmonyPatch]
internal static class Patch_CE_Tick_ABFloorBounds
{
    private static MethodBase TargetMethod()
    {
        Type projectile = ABCECompat.ProjectileCE;
        return projectile == null ? null : AccessTools.DeclaredMethod(projectile, "Tick", Type.EmptyTypes);
    }

    private static bool Prepare() => TargetMethod() != null;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        List<CodeInstruction> code = instructions.ToList();
        Type projectile = original.DeclaringType;
        MethodInfo bounds = AccessTools.Method(typeof(GenGrid), nameof(GenGrid.InBounds), new[] { typeof(Vector3), typeof(Map) });
        MethodInfo move = AccessTools.DeclaredMethod(projectile, "MoveForward", Type.EmptyTypes);
        MethodInfo setPosition = AccessTools.DeclaredPropertySetter(projectile, "ExactPosition");
        FieldInfo worldTarget = AccessTools.DeclaredField(projectile, "globalTargetInfo");
        int check = code.FindIndex(i => i.Calls(bounds));
        int advance = move == null ? -1 : code.FindIndex(i => i.Calls(move));
        int commit = setPosition == null ? -1 : code.FindIndex(i => i.Calls(setPosition));
        if (advance < 0 || check <= advance || commit <= check
            || code.FindLastIndex(i => i.Calls(bounds)) != check
            || worldTarget?.FieldType != typeof(GlobalTargetInfo) || worldTarget.IsStatic)
        {
            Log.Warning(ABLog.Tag + " CE projectile floor bounds could not locate the movement bounds check.");
            return code;
        }

        CodeInstruction originalCheck = code[check];
        code[check] = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(originalCheck).MoveBlocksFrom(originalCheck);
        code.InsertRange(check + 1, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldflda, worldTarget),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Patch_CE_Tick_ABFloorBounds), nameof(InBounds)))
        });
        return code;
    }

    private static bool InBounds(Vector3 next, Map map, Thing projectile, ref GlobalTargetInfo worldTarget)
    {
        // CE discards the entire exiting step before collision checks, as it does at the physical edge.
        if (!next.InBounds(map))
        {
            return false;
        }
        if (!ABCombatV2.Enabled || ABBands.CompOfWithoutMemoUpdate(map) is not { Banded: true } bands)
        {
            return true;
        }

        // AASB's vertical crossings update Position before CE takes its next horizontal step.
        int row = projectile.Position.z;
        int slot = bands.Slot;
        int start = row / slot * slot;
        int end = start + bands.bandHeight;
        return (row < end && next.z >= start && next.z < end) || worldTarget.IsValid;
    }
}
