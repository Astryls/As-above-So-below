using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow;

// The pilot console calls CheckConfirmSettle after its tile validator succeeds.
// Vanilla either invokes settleAction immediately or gives it to a confirmation.
[HarmonyPatch(typeof(SettlementProximityGoodwillUtility), nameof(SettlementProximityGoodwillUtility.CheckConfirmSettle))]
internal sealed class ABGravshipFloors
{
    private readonly LaunchInfo trip;
    private readonly PlanetTile tile;
    private readonly int parentId;
    private readonly Action launch;
    private readonly Action back;

    private ABGravshipFloors(LaunchInfo trip, PlanetTile tile, MapParent parent, Action launch, Action back)
    {
        this.trip = trip;
        this.tile = tile;
        parentId = parent?.ID ?? -1;
        this.launch = launch;
        this.back = back;
    }

    private static void Prefix(PlanetTile tile, ref Action settleAction, Action cancelAction, Building_GravEngine gravEngine)
    {
        if (!ABV2.Enabled || ABMod.Settings == null || gravEngine?.launchInfo == null || cancelAction == null
            || !tile.Valid || Current.Game.FindMap(tile) != null)
            return;

        MapParent parent = Find.WorldObjects.MapParentAt(tile);
        if (parent?.HasMap == true)
            return;
        if (tile.Layer.IsRootSurface)
        {
            if (parent != null || tile.LayerDef.DefaultWorldObject != tile.LayerDef.SettlementWorldObjectDef)
                return;
        }
        else if (tile.LayerDef != PlanetLayerDefOf.Orbit || !SupportsOrbit(parent))
            return;

        settleAction = new ABGravshipFloors(gravEngine.launchInfo, tile, parent, settleAction, cancelAction).Prompt;
    }

    private static bool SupportsOrbit(MapParent parent)
    {
        // OrbitalItemStash also uses BasicAsteroidMapParent.
        return parent == null && PlanetLayerDefOf.Orbit.DefaultWorldObject.defName == "Space"
            || parent is ResourceAsteroidMapParent && parent.def.defName == "AsteroidMiningSite"
            || parent is BasicAsteroidMapParent && parent.def.defName == "AsteroidBasic"
            || parent is Site site && site.def == WorldObjectDefOf.ClaimableSpaceSite
                && site.MainSitePartDef?.defName == "Opportunity_AbandonedPlatform";
    }

    private void Prompt() => Find.WindowStack.Add(new DestinationDialog(this, null));

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var factory = AccessTools.Method(typeof(Dialog_MessageBox), nameof(Dialog_MessageBox.CreateConfirmation),
            new[] { typeof(TaggedString), typeof(Action), typeof(Action), typeof(bool), typeof(string), typeof(WindowLayer) });
        return new CodeMatcher(instructions)
            .MatchStartForward(new CodeMatch(i => i.Calls(factory)))
            .ThrowIfInvalid("Missing settlement confirmation")
            .Advance(1)
            .Insert(CodeInstruction.Call(typeof(ABGravshipFloors), nameof(WithFloors)))
            .InstructionEnumeration();
    }

    private static Dialog_MessageBox WithFloors(Dialog_MessageBox warning) =>
        warning.buttonAAction?.Target is ABGravshipFloors request ? new DestinationDialog(request, warning) : warning;

    private sealed class DestinationDialog : Dialog_MessageBox
    {
        private bool allowMore;
        private int above;
        private int below;
        private readonly bool hasWarning;

        public DestinationDialog(ABGravshipFloors request, Dialog_MessageBox warning)
            : base(warning?.text ?? "", "Confirm".Translate(), null, "GoBack".Translate(), request.back,
                cancelAction: request.back)
        {
            hasWarning = warning != null;
            var settings = ABMod.Settings;
            allowMore = settings.allowMoreFloors;
            (above, below) = ABFloorPlan.Normalize(settings.upperLevels, settings.lowerLevels, allowMore);
            buttonAAction = acceptAction = () => request.Confirm(above, below);
        }

        private float ControlsHeight => ABFloorChooser.ControlsHeight(ABFloorChooser.FloorWidth, allowMore, false) + 52f;

        public override Vector2 InitialSize => new(
            hasWarning ? base.InitialSize.x : ABFloorChooser.FloorWidth + 2 * StandardMargin,
            Mathf.Min(UI.screenHeight - 16f, ControlsHeight + (hasWarning ? base.InitialSize.y : 2 * StandardMargin + ButtonHeight + 6f)));

        public override void DoWindowContents(Rect inRect)
        {
            float width = ABFloorChooser.FloorWidth;
            float height = ControlsHeight;
            Widgets.BeginGroup(new Rect((inRect.width - width) / 2, 0, width, height));
            ABFloorChooser.DrawControls(0, width, ref above, ref below, ref allowMore, configureLimit: false);
            if (Widgets.ButtonText(new Rect(0, height - 48, width, 42), "AB_SurfaceOnly".Translate()))
                above = below = 0;
            Widgets.EndGroup();

            // Keep vanilla's scrollable warning, buttons and keyboard handling.
            inRect.yMin += height;
            Widgets.BeginGroup(inRect);
            base.DoWindowContents(inRect.AtZero());
            Widgets.EndGroup();
        }
    }

    private void Confirm(int above, int below)
    {
        Choices.Remove(trip);
        Choices.Add(trip, new Choice
        {
            tile = tile, above = above, below = below,
            parentId = this.parentId
        });
        try
        {
            launch();
        }
        catch
        {
            Choices.Remove(trip);
            throw;
        }
    }

    // Odyssey creates a fresh LaunchInfo per launch and deep-saves it with the engine.
    private static readonly ConditionalWeakTable<LaunchInfo, Choice> Choices = new();

    private sealed class Choice : IExposable
    {
        public PlanetTile tile;
        public int parentId = -1;
        public int above;
        public int below;

        public void ExposeData()
        {
            Scribe_Values.Look(ref tile, "tile", PlanetTile.Invalid);
            Scribe_Values.Look(ref parentId, "parentId", -1);
            Scribe_Values.Look(ref above, "above");
            Scribe_Values.Look(ref below, "below");
        }
    }

    [HarmonyPatch(typeof(LaunchInfo), nameof(LaunchInfo.ExposeData))]
    private static class SaveChoice
    {
        private static void Postfix(LaunchInfo __instance)
        {
            if (!Choices.TryGetValue(__instance, out Choice choice) && Scribe.mode != LoadSaveMode.LoadingVars)
                return;
            Scribe_Deep.Look(ref choice, "aasbDestinationFloors");
            if (Scribe.mode == LoadSaveMode.LoadingVars && choice != null)
                Choices.Add(__instance, choice);
        }
    }

    [ThreadStatic] private static Choice arriving;

    [HarmonyPatch]
    private static class Arrival
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.ArriveNewMap));
            yield return AccessTools.Method(typeof(GravshipUtility), nameof(GravshipUtility.ArriveExistingMap));
        }

        private static void Prefix(Gravship gravship, out Choice __state)
        {
            __state = arriving;
            arriving = null;
            var trip = gravship.Engine.launchInfo;
            if (trip != null && Choices.TryGetValue(trip, out Choice choice))
            {
                Choices.Remove(trip);
                if (choice.tile == gravship.destinationTile && Current.Game.FindMap(choice.tile) == null)
                    arriving = choice;
            }
        }

        private static void Finalizer(Choice __state) => arriving = __state;
    }

    internal static ABBandPlan TakeLayout(MapParent parent, IntVec3 size)
    {
        if (arriving is not { } choice || choice.tile != parent.Tile || Find.WorldObjects.MapParentAt(parent.Tile) != parent)
            return null;
        arriving = null;
        if (parent.Tile.LayerDef == PlanetLayerDefOf.Orbit)
        {
            if (choice.parentId < 0)
            {
                if (parent.def != PlanetLayerDefOf.Orbit.DefaultWorldObject)
                    return null;
            }
            else if (parent.ID != choice.parentId || !SupportsOrbit(parent))
                return null;
        }
        return new ABBandPlan(size.x, size.z, choice.above + choice.below + 1, choice.below);
    }
}

// Manual placement has a one-cell inset even in orbit. Automatic reservation
// uses landingBlockers too, but deliberately has no such inset.
[HarmonyPatch(typeof(Designator_MoveGravship), "IsValidCell")]
internal static class ABGravshipSurfaceEdge
{
    private static void Postfix(IntVec3 cell, Map map, ref AcceptanceReport __result)
    {
        if (!__result.Accepted || ABBands.CompOf(map) is not { Banded: true } bands
            || !ABOrbitRules.IsSpaceTile(map.Tile))
            return;

        CellRect surface = bands.RectOfBand(bands.surfaceBand);
        if (cell.z == surface.minZ || cell.z == surface.maxZ)
            __result = "GravshipInNoBuildArea".Translate();
    }
}
