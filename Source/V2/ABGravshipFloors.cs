using System;
using System.Collections.Generic;
using System.Linq;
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
    private readonly Building_GravEngine engine;
    private readonly LaunchInfo trip;
    private readonly int minimumAbove;
    private readonly int minimumBelow;
    private readonly PlanetTile tile;
    private readonly int parentId;
    private readonly Action launch;
    private readonly Action back;

    private ABGravshipFloors(Building_GravEngine engine, PlanetTile tile, MapParent parent, Action launch, Action back,
        int minimumAbove, int minimumBelow)
    {
        this.engine = engine;
        trip = engine.launchInfo;
        this.tile = tile;
        parentId = parent?.ID ?? -1;
        this.launch = launch;
        this.back = back;
        this.minimumAbove = minimumAbove;
        this.minimumBelow = minimumBelow;
    }

    private static bool Prefix(PlanetTile tile, ref Action settleAction, Action cancelAction, Building_GravEngine gravEngine)
    {
        if (!ABV2.Enabled || ABMod.Settings == null || gravEngine?.launchInfo == null || cancelAction == null || !tile.Valid)
            return true;

        if (DestinationProblem(gravEngine, tile, out var layout) is { } reason)
        {
            Reject(reason, cancelAction);
            return false;
        }

        MapParent parent = Find.WorldObjects.MapParentAt(tile);
        Action launch = settleAction;
        if (Current.Game.FindMap(tile) != null || parent?.HasMap == true)
        {
            if (layout != null)
                settleAction = new ExistingDestination(gravEngine, tile, launch, cancelAction).Prompt;
            else
                settleAction = () =>
                {
                    if (DestinationProblem(gravEngine, tile, out var current) is { } problem)
                        Reject(problem, cancelAction);
                    else if (current != null)
                        Reject("AB_GravshipDecksDestinationChanged".Translate(), cancelAction);
                    else
                        launch();
                };
            return true;
        }

        if (!NewDestination(tile, parent))
            return true;

        settleAction = new ABGravshipFloors(gravEngine, tile, parent, launch, cancelAction,
            Above(layout), Below(layout)).Prompt;
        return true;
    }

    private sealed class ExistingDestination(Building_GravEngine engine, PlanetTile tile, Action launch, Action back)
    {
        private readonly LaunchInfo trip = engine.launchInfo;

        private string Check(out Map map, out ABGravshipDeckLayout layout)
        {
            map = Current.Game.FindMap(tile) ?? Find.WorldObjects.MapParentAt(tile)?.Map;
            if (map == null || engine.launchInfo != trip)
            {
                layout = null;
                return "AB_GravshipDecksDestinationChanged".Translate();
            }
            return DestinationProblem(engine, tile, out layout)
                ?? (layout == null ? "AB_GravshipDecksDestinationChanged".Translate() : FuelProblem(engine, tile));
        }

        internal void Prompt()
        {
            if (Check(out Map map, out var layout) is { } reason)
                Reject(reason, back);
            else
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    "ConfirmLand".Translate() + "\n\n" + CapacityText(map, layout), Confirm, back));
        }

        internal Dialog_MessageBox Extend(Dialog_MessageBox warning)
        {
            var map = Current.Game.FindMap(tile) ?? Find.WorldObjects.MapParentAt(tile)?.Map;
            if (map != null && ABGravshipDeckLayout.Inspect(engine, out var layout) == null && layout != null)
                warning.text += "\n\n" + CapacityText(map, layout);
            warning.buttonAAction = warning.acceptAction = Confirm;
            return warning;
        }

        private static TaggedString CapacityText(Map map, ABGravshipDeckLayout layout)
        {
            var (above, below) = ABGravshipDeckTransfer.AvailableFloors(map);
            return "AB_GravshipDecksCapacity".Translate(Above(layout), Below(layout), above, below);
        }

        private void Confirm()
        {
            if (Check(out _, out _) is { } reason)
                Reject(reason, back);
            else
                launch();
        }
    }

    private static bool NewGround(PlanetTile tile, MapParent parent) =>
        tile.Layer.IsRootSurface && parent == null && tile.LayerDef.DefaultWorldObject == tile.LayerDef.SettlementWorldObjectDef;

    private static bool NewDestination(PlanetTile tile, MapParent parent) =>
        NewGround(tile, parent) || tile.LayerDef == PlanetLayerDefOf.Orbit && SupportsNewOrbit(parent);

    internal static bool SupportsDecks(Map map) => map.Tile.Layer.IsRootSurface
        || map.Tile.LayerDef == PlanetLayerDefOf.Orbit && ABOrbitRules.OrbitalLanding(map)
            && (SupportsNewOrbit(map.Parent) || map.Parent.def == PlanetLayerDefOf.Orbit.DefaultWorldObject
                || map.Parent.def == PlanetLayerDefOf.Orbit.SettlementWorldObjectDef && map.Parent.Faction == Faction.OfPlayer
                || map.generatorDef == MapGeneratorDefOf.OrbitalRelay);

    private static int Above(ABGravshipDeckLayout layout) => layout?.Decks.Keys.Max() ?? 0;
    private static int Below(ABGravshipDeckLayout layout) => Math.Max(0, -(layout?.Decks.Keys.Min() ?? 0));

    private static string DestinationProblem(Building_GravEngine engine, PlanetTile tile, out ABGravshipDeckLayout layout)
    {
        layout = null;
        if (!engine.Spawned)
            return "AB_GravshipDecksDestinationChanged".Translate();
        var reason = ABGravshipDeckLayout.Inspect(engine, out layout);
        if (reason != null || layout == null)
            return reason;
        if (ABOrbitRules.IsSpaceTile(tile) && layout.OrbitalFootingProblem() is { } footing)
            return footing;
        var parent = Find.WorldObjects.MapParentAt(tile);
        var map = Current.Game.FindMap(tile) ?? parent?.Map;
        if (map != null)
            return SupportsDecks(map) ? ABGravshipDeckTransfer.CheckCapacity(Above(layout), Below(layout), map)
                : "AB_GravshipDecksDestinationUnsupported".Translate();
        if (!NewDestination(tile, parent))
            return "AB_GravshipDecksDestinationUnsupported".Translate();

        return NewMapCapacityProblem(Above(layout), Below(layout));
    }

    private static string NewMapCapacityProblem(int above, int below)
    {
        int required = above + below + 1;
        int limit = ABFloorPlan.Limit(ABMod.Settings?.allowMoreFloors == true);
        if (required <= limit)
            return null;
        return required <= ABFloorPlan.TechnicalLimit
            ? "AB_GravshipDecksOptIn".Translate(above, required, limit)
            : "AB_GravshipDecksNewCapacity".Translate(above, required, limit);
    }

    private static string FuelProblem(Building_GravEngine engine, PlanetTile tile)
    {
        if (DebugSettings.ignoreGravshipRange)
            return null;
        if (!GravshipUtility.TryGetPathFuelCost(engine.Map.Tile, tile, out var cost, out var distance,
            fuelFactor: engine.FuelUseageFactor))
            return "CannotLaunchDestination".Translate();
        if (cost > engine.TotalFuel)
            return "CannotLaunchNotEnoughFuel".Translate();
        return distance > Mathf.FloorToInt(engine.MaxLaunchDistance / tile.LayerDef.rangeDistanceFactor)
            ? "TransportPodDestinationBeyondMaximumRange".Translate() : null;
    }

    private static void Reject(string reason, Action back)
    {
        Messages.Message(reason, MessageTypeDefOf.RejectInput, historical: false);
        back();
    }

    private static bool SupportsNewOrbit(MapParent parent)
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

    private static Dialog_MessageBox WithFloors(Dialog_MessageBox warning) => warning.buttonAAction?.Target switch
    {
        ABGravshipFloors request => new DestinationDialog(request, warning),
        ExistingDestination existing => existing.Extend(warning),
        _ => warning
    };

    private sealed class DestinationDialog : Dialog_MessageBox
    {
        private bool allowMore;
        private int above;
        private int below;
        private readonly bool hasWarning;
        private readonly ABGravshipFloors request;

        public DestinationDialog(ABGravshipFloors request, Dialog_MessageBox warning)
            : base(warning?.text ?? "", "Confirm".Translate(), null, "GoBack".Translate(), request.back,
                cancelAction: request.back)
        {
            this.request = request;
            hasWarning = warning != null;
            var settings = ABMod.Settings;
            allowMore = settings.allowMoreFloors;
            (above, below) = Normalize(settings.upperLevels, settings.lowerLevels);
            buttonAAction = acceptAction = () => request.Confirm(above, below);
        }

        private bool NeedsDecks => request.minimumAbove > 0 || request.minimumBelow > 0;

        private (int, int) Normalize(int upper, int lower)
        {
            int limit = ABFloorPlan.Limit(allowMore) - 1;
            upper = Math.Clamp(upper, request.minimumAbove, limit - request.minimumBelow);
            return (upper, Math.Clamp(lower, request.minimumBelow, limit - upper));
        }

        private float ControlsHeight => ABFloorChooser.ControlsHeight(ABFloorChooser.FloorWidth, allowMore,
            configureLimit: false, showPerformanceWarning: NeedsDecks) + 52f;

        public override Vector2 InitialSize => new(
            hasWarning ? base.InitialSize.x : ABFloorChooser.FloorWidth + 2 * StandardMargin,
            Mathf.Min(UI.screenHeight - 16f, ControlsHeight + (hasWarning ? base.InitialSize.y : 2 * StandardMargin + ButtonHeight + 6f)));

        public override void DoWindowContents(Rect inRect)
        {
            float width = ABFloorChooser.FloorWidth;
            float height = ControlsHeight;
            Widgets.BeginGroup(new Rect((inRect.width - width) / 2, 0, width, height));
            ABFloorChooser.DrawControls(0, width, ref above, ref below, ref allowMore, configureLimit: false,
                minimumAbove: request.minimumAbove, minimumBelow: request.minimumBelow, showPerformanceWarning: NeedsDecks);
            var bottom = new Rect(0, height - 48, width, 42);
            if (NeedsDecks)
                Widgets.Label(bottom, "AB_GravshipDecksMinimum".Translate(request.minimumAbove, request.minimumBelow));
            else if (Widgets.ButtonText(bottom, "AB_SurfaceOnly".Translate()))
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
        string problem = DestinationProblem(engine, tile, out var layout);
        if (problem == null && layout == null && (minimumAbove > 0 || minimumBelow > 0))
            problem = "AB_GravshipDecksDestinationChanged".Translate();
        if (problem == null && layout != null)
        {
            var counts = ABFloorPlan.Normalize(above, below, ABMod.Settings.allowMoreFloors);
            var parent = Find.WorldObjects.MapParentAt(tile);
            if (engine.launchInfo != trip || Current.Game.FindMap(tile) != null || parent?.HasMap == true
                || (parent?.ID ?? -1) != parentId
                || above < Above(layout) || below < Below(layout) || counts != (above, below))
                problem = "AB_GravshipDecksDestinationChanged".Translate();
            else
                problem = FuelProblem(engine, tile);
        }
        if (problem != null)
        {
            Reject(problem, back);
            return;
        }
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

    [HarmonyPatch(typeof(WorldComponent_GravshipController), "AbortLanding")]
    private static class AbortLanding
    {
        private static bool Prefix()
        {
            if (Find.CurrentGravship is not { } ship || ABGravshipDeckTransfer.Payload(ship) is not { } deck
                || NewMapCapacityProblem(deck.Above, deck.Below) is not { } reason)
                return true;

            Messages.Message(reason, MessageTypeDefOf.RejectInput, historical: false);
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var query = AccessTools.Method(typeof(FastTileFinder), nameof(FastTileFinder.Query));
            return new CodeMatcher(instructions)
                .MatchStartForward(new CodeMatch(i => i.Calls(query)))
                .ThrowIfInvalid("Missing abort landing tile query")
                .Advance(1)
                .Insert(CodeInstruction.Call(typeof(AbortLanding), nameof(SafeAbortTiles)))
                .InstructionEnumeration();
        }

        private static IEnumerable<PlanetTile> SafeAbortTiles(IEnumerable<PlanetTile> tiles)
        {
            if (Find.CurrentGravship is not { } ship || ABGravshipDeckTransfer.Payload(ship) == null)
                return tiles;
            return tiles.Where(tile => !Find.WorldObjects.AnyWorldObjectAt(tile) && NewDestination(tile, null));
        }
    }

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

            // An aborted landing on an unvisited tile still needs room for the payload.
            if (arriving == null && ABGravshipDeckTransfer.Payload(gravship) is { } deck
                && gravship.destinationTile.Valid && NewDestination(gravship.destinationTile,
                    Find.WorldObjects.MapParentAt(gravship.destinationTile)))
                arriving = new Choice { tile = gravship.destinationTile, above = deck.Above, below = deck.Below };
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
            else if (parent.ID != choice.parentId || !SupportsNewOrbit(parent))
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
