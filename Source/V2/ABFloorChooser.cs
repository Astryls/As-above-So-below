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
    internal const float ExtraWindowHeight = 124f;

    private const float VanillaContentHeight = 500f - 2f * Window.StandardMargin;
    private const float FloorsTop = VanillaContentHeight - 45f;
    private const float CloseClearance = 45f;
    // Three vanilla listing columns, with 17 pixels between columns.
    private const float MinContentWidth = 3f * 200f + 2f * 17f;
    private const float ScrollbarWidth = 20f;
    private const float ColumnGap = 24f;
    private const float ControlsWidth = 92f;
    private const float RowHeight = 24f;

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
        var (above, storedBelow) = ABFloorPlan.Normalize(settings.upperLevels, settings.lowerLevels, allowMore);
        int below = orbit ? 0 : storedBelow;
        int limit = ABFloorPlan.Limit(allowMore);
        float width = inRect.width;
        float columnWidth = (width - ColumnGap) / 2f;
        float rightColumn = columnWidth + ColumnGap;
        float y = FloorsTop;

        Widgets.DrawLineHorizontal(0f, y, width);
        GameFont font = Text.Font;
        Text.Font = GameFont.Medium;
        DrawLabel(0f, y + 6f, width, "AB_FloorsHeading".Translate());
        Text.Font = GameFont.Small;
        y += 38f;

        float countsHeight = CountsHeight(columnWidth);
        above = DrawCount(0f, y, columnWidth, countsHeight, "AB_LevelsAbove".Translate(),
            above, limit - 1 - below);
        below = DrawCount(rightColumn, y, columnWidth, countsHeight, "AB_LevelsBelow".Translate(),
            below, orbit ? 0 : limit - 1 - above);
        if (orbit)
        {
            TooltipHandler.TipRegion(new Rect(rightColumn, y, columnWidth, countsHeight),
                "AB_LevelsBelowOrbit".Translate());
        }
        y += countsHeight + 4f;

        int total = above + below + 1;
        // Turning the cap back on keeps above-surface floors first, then reduces basements.
        string checkbox = "AB_FloorsAllowMore".Translate(ABFloorPlan.StandardLimit);
        float summaryHeight = SummaryHeight(columnWidth);
        Widgets.CheckboxLabeled(new Rect(rightColumn, y, columnWidth, summaryHeight), checkbox, ref allowMore,
            placeCheckboxNearText: true);
        if (allowMore != settings.allowMoreFloors || above != settings.upperLevels
            || (!orbit && below != settings.lowerLevels))
        {
            (settings.upperLevels, settings.lowerLevels) = ABFloorPlan.Normalize(
                above, orbit ? storedBelow : below, allowMore);
            settings.allowMoreFloors = allowMore;
            total = settings.upperLevels + (orbit ? 0 : settings.lowerLevels) + 1;
            settings.Write();
            MapPreviewCompat.RefreshFloorPlan();
        }

        DrawLabel(0f, y, columnWidth, TotalLabel(total, allowMore));
        if (allowMore)
        {
            Color original = GUI.color;
            GUI.color = new Color(1f, 0.78f, 0.47f);
            DrawLabel(0f, y + summaryHeight + 2f, width, "AB_FloorsPerformanceWarning".Translate());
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

    private static float ContentHeight(float width)
    {
        GameFont font = Text.Font;
        Text.Font = GameFont.Small;
        float height = FloorsTop + 38f + CountsHeight((width - ColumnGap) / 2f) + 4f
            + SummaryHeight((width - ColumnGap) / 2f)
            + 2f + Text.CalcHeight("AB_FloorsPerformanceWarning".Translate(), width);
        Text.Font = font;
        return height;
    }

    private static float CountsHeight(float columnWidth)
    {
        float labelWidth = columnWidth - ControlsWidth;
        float above = Text.CalcHeight("AB_LevelsAbove".Translate(), labelWidth);
        float below = Text.CalcHeight("AB_LevelsBelow".Translate(), labelWidth);
        return Mathf.Max(RowHeight, Mathf.Max(above, below));
    }

    private static string TotalLabel(int total, bool allowMore) => total == 1
        ? "AB_FloorsSurfaceOnly".Translate()
        : "AB_FloorsTotal".Translate(total, ABFloorPlan.Limit(allowMore));

    private static float SummaryHeight(float width) => Mathf.Max(RowHeight,
        Text.CalcHeight(TotalLabel(1, false), width),
        Text.CalcHeight(TotalLabel(ABFloorPlan.TechnicalLimit, true), width),
        Text.CalcHeight("AB_FloorsAllowMore".Translate(ABFloorPlan.StandardLimit), width - 28f));

    private static void DrawLabel(float x, float y, float width, string label)
    {
        Widgets.Label(new Rect(x, y, width, Text.CalcHeight(label, width)), label);
    }

    private static bool StepButton(float x, float y, string label, bool enabled)
    {
        Color original = GUI.color;
        if (!enabled)
            GUI.color = original * new Color(1f, 1f, 1f, 0.4f);
        bool pressed = Widgets.ButtonText(new Rect(x, y, RowHeight, RowHeight), label,
            doMouseoverSound: enabled, active: enabled);
        GUI.color = original;
        return pressed;
    }

    private static int DrawCount(float x, float y, float width, float height, string label, int count, int max)
    {
        Widgets.Label(new Rect(x, y, width - ControlsWidth, height), label);
        x += width - ControlsWidth;
        if (StepButton(x, y, "−", count > 0))
            count--;
        if (StepButton(x + ControlsWidth - RowHeight, y, "+", count < max))
            count++;

        TextAnchor anchor = Text.Anchor;
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(new Rect(x + RowHeight, y, ControlsWidth - 2f * RowHeight, RowHeight), count.ToString());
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
