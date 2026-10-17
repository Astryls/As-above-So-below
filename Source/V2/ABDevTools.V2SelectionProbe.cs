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
    /// the bracket lift (did it run, did it lift the position into the viewed band) and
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
            if (!__instance.active || !Prefs.DevMode)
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
        private static int probeSeenCalls;

        [DebugAction("As above", "AB2: selection draw probe",
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2SelectionDrawProbe()
        {
            Map map = Find.CurrentMap;
            StringBuilder sb = new StringBuilder();
            sb.Append(ABLog.Tag).Append(" SELECTION DRAW PROBE (view band ").Append(ABBandView.CurrentBand(map))
                .Append(", view rect ").Append(Find.CameraDriver.CurrentViewRect)
                .Append(", camera ").Append(Find.Camera.transform.position).Append(")");

            sb.Append("\n  bracket transpiler: ").Append(Patch_SelectionBrackets_ABBelow.rewritten)
                .Append(" call(s) rewritten in SelectionDrawer.DrawSelectionBracketFor, pivot reads lifted: ").Append(Patch_SelectionBrackets_ABBelow.pivotsLifted);
            sb.Append("\n  bracket lift (draw path): ").Append(Patch_SelectionBrackets_ABBelow.calls).Append(" call(s), ")
                .Append(Patch_SelectionBrackets_ABBelow.localized).Append(" lifted; last ")
                .Append(Patch_SelectionBrackets_ABBelow.lastIn).Append(" -> ").Append(Patch_SelectionBrackets_ABBelow.lastOut);

            Vector3[] locs = new Vector3[4];
            var times = new Dictionary<object, float>();
            int drawCalls = Patch_SelectionBrackets_ABBelow.calls;
            int drawLifts = Patch_SelectionBrackets_ABBelow.localized;
            Vector3 drawIn = Patch_SelectionBrackets_ABBelow.lastIn;
            Vector3 drawOut = Patch_SelectionBrackets_ABBelow.lastOut;
            int sinceLast = drawCalls - probeSeenCalls;
            probeSeenCalls = drawCalls;
            foreach (object o in Find.Selector.SelectedObjects)
            {
                if (!(o is Thing t) || !t.Spawned)
                {
                    sb.Append("\n  selected ").Append(o).Append(": not a spawned thing");
                    continue;
                }
                bool lifts = ABBelowSelectionDraw.TryLocalize(map, t.DrawPos, out Vector3 local);
                Patch_SelectionBrackets_ABBelow.Calc(locs, t, t.DrawPos,
                    t.RotatedSize.ToVector2(), times, Vector2.one, 1f, 1f);
                sb.Append("\n  selected ").Append(t.LabelShort).Append(" at ").Append(t.Position)
                    .Append(" band ").Append(ABBands.CompOf(map)?.BandOf(t.Position))
                    .Append(", DrawPos ").Append(t.DrawPos).Append(", TryLocalize ").Append(lifts ? "-> " + local : "no")
                    .Append(", bracket[0] ").Append(locs[0])
                    .Append(Find.CameraDriver.CurrentViewRect.Contains(locs[0].ToIntVec3()) ? " (in view)" : " (OUT OF VIEW)");
            }
            // The probe's own Calc calls above are not the draw path's: put its readout back.
            Patch_SelectionBrackets_ABBelow.calls = drawCalls;
            Patch_SelectionBrackets_ABBelow.localized = drawLifts;
            Patch_SelectionBrackets_ABBelow.lastIn = drawIn;
            Patch_SelectionBrackets_ABBelow.lastOut = drawOut;
            sb.Append("\n  the bracket drawer reached the lift ").Append(sinceLast)
                .Append(" time(s) since the previous probe").Append(sinceLast == 0 ? " (NEVER: brackets are not being lifted)" : "");
            sb.Append("\n  drag box: ").Append(Patch_DragBox_ABProbe.activeCalls).Append(" active OnGUI call(s), ")
                .Append(Patch_DragBox_ABProbe.validCalls).Append(" valid; last: ").Append(Patch_DragBox_ABProbe.last);
            sb.Append("\n  ").Append(ABMouseDescend.CounterReport());
            Log.Warning(sb.ToString());
            Messages.Message("AB2: selection draw probe written to log.", MessageTypeDefOf.TaskCompletion, false);
        }
    }
}
