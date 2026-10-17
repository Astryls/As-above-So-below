using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Reported on 1.7: from a sky level, a thing selected on the level below gets no
    /// selection brackets, and the click-and-drag rectangle does not draw. Selection itself
    /// works. This records what each draw path saw so one run says which half is failing:
    /// the bracket prefix (did it run, did it lift the position into the viewed band) and
    /// the drag box (was it active and valid, which rect, which GUI colour).
    /// </summary>
    [HarmonyPatch(typeof(DragBox), nameof(DragBox.DragBoxOnGUI))]
    public static class Patch_DragBox_ABProbe
    {
        internal static int activeCalls;

        internal static int validCalls;

        internal static string last = "never active";

        private static void Prefix(DragBox __instance)
        {
            if (!__instance.active)
            {
                return;
            }
            activeCalls++;
            bool valid = __instance.IsValid;
            if (valid)
            {
                validCalls++;
            }
            last = "frame " + Time.frameCount + " event " + Event.current?.type + ", valid=" + valid
                + ", start " + __instance.start + ", raw mouse " + ABMouseDescend.RawMouseMapPosition()
                + ", descended mouse " + UI.MouseMapPosition() + ", screen rect " + __instance.ScreenRect
                + ", GUI.color " + GUI.color + ", GUI.enabled " + GUI.enabled
                + ", ui start " + __instance.start.MapToUIPosition() + ", ui mouse " + UI.MousePositionOnUIInverted;
        }
    }

    public static partial class ABDevTools
    {
        [DebugAction("As above", "AB2: selection draw probe",
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2SelectionDrawProbe()
        {
            Map map = Find.CurrentMap;
            StringBuilder sb = new StringBuilder();
            sb.Append(ABLog.Tag).Append(" SELECTION DRAW PROBE (view band ").Append(ABBandView.CurrentBand(map))
                .Append(", view rect ").Append(Find.CameraDriver.CurrentViewRect)
                .Append(", camera ").Append(Find.Camera.transform.position).Append(")");

            MethodBase target = Patch_SelectionBrackets_ABBelow.Target;
            Patches info = target == null ? null : Harmony.GetPatchInfo(target);
            sb.Append("\n  bracket target: ").Append(target == null ? "NOT FOUND" : target.ToString())
                .Append(", generic def ").Append(target != null && ((MethodInfo)target).IsGenericMethod)
                .Append(", prefixes: ").Append(info == null ? "NONE" : info.Prefixes.Count + " (" + string.Join(", ", info.Owners) + ")");
            sb.Append("\n  bracket prefix: ").Append(Patch_SelectionBrackets_ABBelow.calls).Append(" call(s), ")
                .Append(Patch_SelectionBrackets_ABBelow.localized).Append(" lifted; last ")
                .Append(Patch_SelectionBrackets_ABBelow.lastIn).Append(" -> ").Append(Patch_SelectionBrackets_ABBelow.lastOut);

            Vector3[] locs = new Vector3[4];
            var times = new Dictionary<object, float>();
            int before = Patch_SelectionBrackets_ABBelow.calls;
            foreach (object o in Find.Selector.SelectedObjects)
            {
                if (!(o is Thing t) || !t.Spawned)
                {
                    sb.Append("\n  selected ").Append(o).Append(": not a spawned thing");
                    continue;
                }
                bool lifts = ABBelowSelectionDraw.TryLocalize(map, t.DrawPos, out Vector3 local);
                SelectionDrawerUtility.CalculateSelectionBracketPositionsWorld(locs, (object)t, t.DrawPos,
                    t.RotatedSize.ToVector2(), times, Vector2.one, 1f, 1f);
                sb.Append("\n  selected ").Append(t.LabelShort).Append(" at ").Append(t.Position)
                    .Append(" band ").Append(ABBands.CompOf(map)?.BandOf(t.Position))
                    .Append(", DrawPos ").Append(t.DrawPos).Append(", TryLocalize ").Append(lifts ? "-> " + local : "no")
                    .Append(", bracket[0] ").Append(locs[0])
                    .Append(Find.CameraDriver.CurrentViewRect.Contains(locs[0].ToIntVec3()) ? " (in view)" : " (OUT OF VIEW)");
            }
            sb.Append("\n  direct calls just now reached the prefix: ")
                .Append(Patch_SelectionBrackets_ABBelow.calls > before ? "yes" : "NO");
            sb.Append("\n  drag box: ").Append(Patch_DragBox_ABProbe.activeCalls).Append(" active OnGUI call(s), ")
                .Append(Patch_DragBox_ABProbe.validCalls).Append(" valid; last: ").Append(Patch_DragBox_ABProbe.last);
            sb.Append("\n  ").Append(ABMouseDescend.CounterReport());
            Log.Warning(sb.ToString());
            Messages.Message("AB2: selection draw probe written to log.", MessageTypeDefOf.TaskCompletion, false);
        }
    }
}
