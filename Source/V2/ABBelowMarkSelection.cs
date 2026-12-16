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
            }, zone => zone.Cells);
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(ThingSelectionUtility.MultiSelectablePlansInScreenRectDistinct))]
        private static void Plans(Rect rect, ColorDef match, ref IEnumerable<Plan> __result)
        {
            __result = WithBelow(__result, rect, (map, cell) =>
            {
                Plan plan = map.planManager.PlanAt(cell);
                return plan != null && (match == null || plan.Color == match) ? plan : null;
            }, plan => plan.Cells);
        }

        private static IEnumerable<T> WithBelow<T>(IEnumerable<T> original, Rect rect,
            Func<Map, IntVec3, T> candidateAt, Func<T, List<IntVec3>> cells) where T : class
        {
            Map map = Find.CurrentMap;
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !ABGuard.On(ABGuard.Rendering))
            {
                foreach (T mark in original) yield return mark;
                yield break;
            }

            int view = ABBandView.CurrentBand(map);
            CellRect bounds = bands.RectOfBand(view);
            CellRect box = ABScreenRect.GetMapRect(rect);
            bool overhang = box.minZ < bounds.minZ || box.maxZ > bounds.maxZ;
            box = box.ClipInsideRect(bounds);
            var seen = new HashSet<T>();
            foreach (T mark in original)
            {
                // A wide camera can put another band's real cells behind the curtain.
                if (overhang && !cells(mark).Exists(c => box.Contains(c))) continue;
                seen.Add(mark);
                yield return mark;
            }

            if (view <= 0 || !Patch_ThingSelectionUtility_ABBelow.Enabled) yield break;
            foreach (IntVec3 above in box)
            {
                if (ABBands.CoveredAt(map, above) ||
                    !ABBands.TryResolveVisibleFrom(map, bands, above, true, out var below, out _))
                    continue;

                T mark = candidateAt(map, below);
                if (mark != null && seen.Add(mark)) yield return mark;
            }
        }
    }
}
