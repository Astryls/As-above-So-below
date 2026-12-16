using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    // Vanilla scans zones and plans separately, after drag selection has tried things.
    [HarmonyPatch(typeof(ThingSelectionUtility))]
    internal static class Patch_ThingSelectionUtility_ABMarksBelow
    {
        [HarmonyPostfix]
        [HarmonyPatch(nameof(ThingSelectionUtility.MultiSelectableZonesInScreenRectDistinct))]
        private static void Zones(Rect rect, Zone matchType, ref IEnumerable<Zone> __result)
        {
            __result = WithBelow(__result, rect, (map, cell) =>
            {
                Zone zone = map.zoneManager.ZoneAt(cell);
                return zone != null && zone.IsMultiselectable
                    && (matchType == null || zone.GetType() == matchType.GetType()) ? zone : null;
            });
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(ThingSelectionUtility.MultiSelectablePlansInScreenRectDistinct))]
        private static void Plans(Rect rect, ColorDef match, ref IEnumerable<Plan> __result)
        {
            __result = WithBelow(__result, rect, (map, cell) =>
            {
                Plan plan = map.planManager.PlanAt(cell);
                return plan != null && (match == null || plan.Color == match) ? plan : null;
            });
        }

        private static IEnumerable<T> WithBelow<T>(IEnumerable<T> original, Rect rect,
            Func<Map, IntVec3, T> candidateAt) where T : class
        {
            Map map = Find.CurrentMap;
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !ABGuard.On(ABGuard.Rendering))
            {
                foreach (T mark in original) yield return mark;
                yield break;
            }

            int view = ABBandView.CurrentBand(map);
            CellRect box = ABScreenRect.GetMapRect(rect).ClipInsideRect(bands.RectOfBand(view));
            if (box.minX > box.maxX || box.minZ > box.maxZ) yield break;

            // Vanilla keeps the last plan. Interleave floors in the rectangle's cell order.
            var current = new HashSet<T>(original);
            var seen = new HashSet<T>();
            bool descend = view > 0 && Patch_ThingSelectionUtility_ABBelow.Enabled;
            foreach (IntVec3 above in box)
            {
                if (current.Count > 0)
                {
                    T upper = candidateAt(map, above);
                    if (upper != null && current.Remove(upper) && seen.Add(upper)) yield return upper;
                }
                if (!descend || ABBands.CoveredAt(map, above) ||
                    !ABBands.TryResolveVisibleFrom(map, bands, above, true, out var below, out _))
                    continue;

                T lower = candidateAt(map, below);
                if (lower != null && seen.Add(lower)) yield return lower;
            }
        }
    }
}
