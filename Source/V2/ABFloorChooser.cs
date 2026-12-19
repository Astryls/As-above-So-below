using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow;

[HarmonyPatch(typeof(Dialog_AdvancedGameConfig), nameof(Dialog_AdvancedGameConfig.DoWindowContents))]
internal static class ABFloorChooser
{
    internal const float ExtraWindowHeight = 220f;

    private const float VanillaContentHeight = 500f - 2f * Window.StandardMargin;
    private const float FloorsTop = VanillaContentHeight - 45f;
    private const float CloseClearance = 45f;
    // Three vanilla listing columns, with 17 pixels between columns.
    private const float MinContentWidth = 3f * 200f + 2f * 17f;
    private const float ScrollbarWidth = 20f;
    private const float HeadingHeight = 38f;
    private const float ButtonSize = 30f;
    private const float ControlsWidth = 134f;
    // Start the steppers at the second vanilla listing column.
    internal const float FloorWidth = 200f + 17f + ControlsWidth;
    private const float RowHeight = 38f;

    private static readonly ConditionalWeakTable<Dialog_AdvancedGameConfig, ScrollPosition> Scroll = new();

    private sealed class ScrollPosition
    {
        public Vector2 position;
    }

    private static void Prefix(Dialog_AdvancedGameConfig __instance, ref Rect inRect, out bool __state)
    {
        __state = false;
        if (!ABV2.Enabled || ABMod.Settings == null)
            return;

        // Leave the close button outside the scroll view. Give vanilla its original listing
        // height even when the screen is too short to show both sections at once.
        Rect viewport = inRect;
        viewport.height -= CloseClearance;
        float width = Mathf.Max(MinContentWidth, viewport.width);
        float height = ContentHeight(width);
        if (height > viewport.height || width > viewport.width)
        {
            width = Mathf.Max(MinContentWidth, viewport.width - ScrollbarWidth);
            height = ContentHeight(width);
            if (width > viewport.width - ScrollbarWidth)
                height += ScrollbarWidth;

            var scroll = Scroll.GetOrCreateValue(__instance);
            Widgets.BeginScrollView(viewport, ref scroll.position, new Rect(0f, 0f, width, height));
            __state = true;
        }
        inRect = new Rect(0f, 0f, width, VanillaContentHeight);
    }

    private static void Postfix(Rect inRect)
    {
        if (!ABV2.Enabled || ABMod.Settings is not ABSettings settings)
            return;

        bool orbit = ABOrbitRules.OrbitStartExpected();
        bool allowMore = settings.allowMoreFloors;
        var (above, below) = ABFloorPlan.Normalize(settings.upperLevels, orbit ? 0 : settings.lowerLevels, allowMore);
        var initial = (above, below, allowMore);
        Widgets.DrawLineHorizontal(0f, FloorsTop, inRect.width);
        DrawControls(FloorsTop, inRect.width, ref above, ref below, ref allowMore, orbit, configureLimit: true);
        if ((above, below, allowMore) != initial)
        {
            settings.upperLevels = above;
            if (!orbit)
                settings.lowerLevels = below;
            settings.allowMoreFloors = allowMore;
            settings.Write();
            MapPreviewCompat.RefreshFloorPlan();
        }
    }

    internal static float ControlsHeight(float width, bool allowMore, bool configureLimit)
    {
        GameFont font = Text.Font;
        Text.Font = GameFont.Small;
        float height = HeadingHeight + (configureLimit ? 4f : 3f) * FloorRowHeight();
        if (allowMore)
            height += 2f + Text.CalcHeight("AB_FloorsPerformanceWarning".Translate(), width);
        Text.Font = font;
        return height;
    }

    internal static void DrawControls(float y, float width, ref int above, ref int below,
        ref bool allowMore, bool orbit, bool configureLimit)
    {
        int limit = ABFloorPlan.Limit(allowMore);
        GameFont font = Text.Font;
        Text.Font = GameFont.Medium;
        DrawLabel(0f, y + 6f, FloorWidth, "AB_FloorsHeading".Translate());
        Text.Font = GameFont.Small;
        y += HeadingHeight;

        TextAnchor anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleLeft;
        float row = FloorRowHeight();
        above = DrawCount(y, FloorWidth, row, "AB_LevelsAbove".Translate(), above, limit - 1 - below);
        y += row;
        below = DrawCount(y, FloorWidth, row, "AB_LevelsBelow".Translate(), below, orbit ? 0 : limit - 1 - above);
        if (orbit)
            TooltipHandler.TipRegion(new Rect(0f, y, FloorWidth, row), "AB_LevelsBelowOrbit".Translate());

        y += row;

        if (configureLimit)
        {
            // Center the vanilla 24px checkbox under the count.
            float center = FloorWidth - ControlsWidth / 2f;
            Widgets.CheckboxLabeled(new Rect(0f, y + row, center + 12f, row),
                "AB_FloorsAllowMore".Translate(ABFloorPlan.StandardLimit), ref allowMore);
            (above, below) = ABFloorPlan.Normalize(above, below, allowMore);
        }

        int total = above + below + 1;
        Widgets.Label(new Rect(0f, y, FloorWidth - ControlsWidth, row),
            (total == 1 ? "AB_FloorsSurfaceOnly" : "AB_FloorsTotal").Translate());
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(new Rect(FloorWidth - ControlsWidth, y, ControlsWidth, row),
            total == 1 ? "1" : $"{total} / {ABFloorPlan.Limit(allowMore)}");
        Text.Anchor = anchor;
        if (allowMore)
        {
            Color original = GUI.color;
            GUI.color = new Color(1f, 0.78f, 0.47f);
            DrawLabel(0f, y + (configureLimit ? 2f : 1f) * row + 2f, width, "AB_FloorsPerformanceWarning".Translate());
            GUI.color = original;
        }

        Text.Font = font;
    }

    private static Exception Finalizer(Exception __exception, bool __state)
    {
        if (__state)
            Widgets.EndScrollView();

        return __exception;
    }

    private static float ContentHeight(float width) =>
        FloorsTop + ControlsHeight(width, allowMore: true, configureLimit: true);

    private static float FloorRowHeight()
    {
        const float labelWidth = FloorWidth - ControlsWidth;
        return Mathf.Max(RowHeight,
            Text.CalcHeight("AB_LevelsAbove".Translate(), labelWidth),
            Text.CalcHeight("AB_LevelsBelow".Translate(), labelWidth),
            Text.CalcHeight("AB_FloorsTotal".Translate(), labelWidth),
            Text.CalcHeight("AB_FloorsSurfaceOnly".Translate(), labelWidth),
            Text.CalcHeight("AB_FloorsAllowMore".Translate(ABFloorPlan.StandardLimit), labelWidth));
    }

    private static void DrawLabel(float x, float y, float width, string label)
    {
        Widgets.Label(new Rect(x, y, width, Text.CalcHeight(label, width)), label);
    }

    private static bool StepButton(float x, float y, string label, bool enabled)
    {
        Color original = GUI.color;
        if (!enabled)
            GUI.color = original * new Color(1f, 1f, 1f, 0.4f);
        bool pressed = Widgets.ButtonText(new Rect(x, y, ButtonSize, ButtonSize), label,
            doMouseoverSound: enabled, active: enabled);
        GUI.color = original;
        return pressed;
    }

    private static int DrawCount(float y, float width, float height, string label, int count, int max)
    {
        float x = width - ControlsWidth;
        Widgets.Label(new Rect(0f, y, x, height), label);
        y += (height - ButtonSize) / 2f;
        if (StepButton(x, y, "−", count > 0))
            count--;
        if (StepButton(x + ControlsWidth - ButtonSize, y, "+", count < max))
            count++;

        TextAnchor anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(new Rect(x + ButtonSize, y, ControlsWidth - 2f * ButtonSize, ButtonSize), count.ToString());
        Text.Anchor = anchor;
        return count;
    }
}

[HarmonyPatch(typeof(Dialog_AdvancedGameConfig), nameof(Dialog_AdvancedGameConfig.InitialSize), MethodType.Getter)]
internal static class ABFloorChooserWindowSize
{
    private static void Postfix(ref Vector2 __result)
    {
        if (ABV2.Enabled && ABMod.Settings != null)
        {
            __result.x = Mathf.Min(__result.x, UI.screenWidth);
            __result.y = Mathf.Min(__result.y + ABFloorChooser.ExtraWindowHeight, UI.screenHeight);
        }
    }
}
