using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow;

internal static class ABOrbitalDebrisBands
{
    internal static MapDrawLayer_OrbitalDebris VisibleLayer(Map map)
    {
        var drawer = map?.mapDrawer;
        return drawer?.GlobalLayers != null
            && drawer.GetGlobalLayer<MapDrawLayer_OrbitalDebris>() is { Visible: true } layer ? layer : null;
    }

    private static CellRect GenerationBounds(Map map, int contractedBy)
    {
        var bands = ABBands.CompOf(map);
        return bands is { Banded: true }
            ? bands.RectOfBand(bands.surfaceBand).ContractedBy(contractedBy)
            : map.BoundsRect(contractedBy);
    }

    private static IntVec3 SurfaceCenter(Map map)
    {
        var bands = ABBands.CompOf(map);
        return bands is { Banded: true } ? bands.RectOfBand(bands.surfaceBand).CenterCell : map.Center;
    }

    private static IntVec3 ViewCenter(Map map)
    {
        var bands = ABBands.CompOf(map);
        return bands is { Banded: true } ? bands.RectOfBand(ABBandView.RenderBand(map)).CenterCell : map.Center;
    }

    private static readonly AccessTools.FieldRef<MapDrawLayer, Map> LayerMap =
        AccessTools.FieldRefAccess<MapDrawLayer, Map>("map");

    private static Matrix4x4 TranslateToView(Vector3 parallax, MapDrawLayer layer)
    {
        var map = LayerMap(layer);
        var bands = ABBands.CompOf(map);
        if (bands is { Banded: true })
        {
            parallax.z += (ABBandView.RenderBand(map) - bands.surfaceBand) * bands.Slot;
        }
        return Matrix4x4.Translate(parallax);
    }

    [HarmonyPatch(typeof(MapDrawLayer_OrbitalDebris), nameof(MapDrawLayer_OrbitalDebris.Regenerate))]
    private static class RegeneratePatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            instructions.MethodReplacer(
                AccessTools.Method(typeof(GenGrid), nameof(GenGrid.BoundsRect), new[] { typeof(Map), typeof(int) }),
                AccessTools.Method(typeof(ABOrbitalDebrisBands), nameof(GenerationBounds)));
    }

    [HarmonyPatch(typeof(MapDrawLayer_OrbitalDebris), "TryGetGroupCenter")]
    private static class PlacementPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            instructions.MethodReplacer(
                AccessTools.PropertyGetter(typeof(Map), nameof(Map.Center)),
                AccessTools.Method(typeof(ABOrbitalDebrisBands), nameof(SurfaceCenter)));
    }

    [HarmonyPatch(typeof(MapDrawLayer_OrbitalDebris), nameof(MapDrawLayer_OrbitalDebris.DrawLayer))]
    private static class DrawPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var translate = AccessTools.Method(typeof(Matrix4x4), nameof(Matrix4x4.Translate), new[] { typeof(Vector3) });
            var toView = AccessTools.Method(typeof(ABOrbitalDebrisBands), nameof(TranslateToView));
            var withViewCenter = instructions.MethodReplacer(
                AccessTools.PropertyGetter(typeof(Map), nameof(Map.Center)),
                AccessTools.Method(typeof(ABOrbitalDebrisBands), nameof(ViewCenter)));
            foreach (var instruction in withViewCenter)
            {
                if (instruction.Calls(translate))
                {
                    // Vanilla measures the camera offset from the viewed center. Move the surface mesh with it.
                    yield return new CodeInstruction(OpCodes.Ldarg_0)
                        .MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
                    instruction.operand = toView;
                }
                yield return instruction;
            }
        }
    }
}
