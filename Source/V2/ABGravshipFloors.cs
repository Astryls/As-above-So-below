using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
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
    private readonly int top;
    private readonly PlanetTile tile;
    private readonly int parentId;
    private readonly Action launch;
    private readonly Action back;

    private ABGravshipFloors(LaunchInfo trip, int top, PlanetTile tile, MapParent parent, Action launch, Action back)
    {
        this.trip = trip;
        this.top = top;
        this.tile = tile;
        parentId = parent?.ID ?? -1;
        this.launch = launch;
        this.back = back;
    }

    private static int Top(Building_GravEngine engine)
    {
        var bands = ABBands.CompOf(engine.Map);
        int top = 0;
        if (bands?.Banded == true)
            foreach (var cell in engine.ValidSubstructure)
                top = Math.Max(top, bands.LevelOf(cell));
        return top;
    }

    private static bool TooShort(int top, int above, Action back)
    {
        if (top <= above) return false;
        Messages.Message("AB_GravshipMissingLevel".Translate(top), MessageTypeDefOf.RejectInput, false);
        back();
        return true;
    }

    private static bool Prefix(PlanetTile tile, ref Action settleAction, ref Action cancelAction, Building_GravEngine gravEngine)
    {
        if (!ABGravshipDeparture.Guard(gravEngine, ref settleAction, ref cancelAction)) return false;
        if (!ABV2.Enabled || ABMod.Settings == null || gravEngine?.launchInfo == null || cancelAction == null
            || !tile.Valid)
            return true;
        if (Current.Game.FindMap(tile) is { } existing)
        {
            var bands = ABBands.CompOf(existing);
            int above = bands?.Banded == true ? bands.bandCount - bands.surfaceBand - 1 : 0;
            return !TooShort(Top(gravEngine), above, cancelAction);
        }

        MapParent parent = Find.WorldObjects.MapParentAt(tile);
        if (parent?.HasMap == true)
            return true;
        int top = Top(gravEngine);
        if (!Supported(tile, parent))
            return !TooShort(top, 0, cancelAction);

        settleAction = new ABGravshipFloors(gravEngine.launchInfo, top, tile, parent, settleAction, cancelAction).Prompt;
        return true;
    }

    private static bool Supported(PlanetTile tile, MapParent parent) => tile.Layer.IsRootSurface
        ? parent == null && tile.LayerDef.DefaultWorldObject == tile.LayerDef.SettlementWorldObjectDef
        : tile.LayerDef == PlanetLayerDefOf.Orbit && SupportsOrbit(parent);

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
        private readonly int minimum;
        private readonly int limit;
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
            minimum = request.top;
            bool requiredExtra = !settings.allowMoreFloors && minimum >= ABFloorPlan.StandardLimit;
            allowMore = settings.allowMoreFloors || requiredExtra;
            limit = requiredExtra ? minimum + 1 : ABFloorPlan.Limit(allowMore);
            (above, below) = requiredExtra ? (minimum, 0)
                : ABFloorPlan.Normalize(Math.Max(settings.upperLevels, minimum), settings.lowerLevels, allowMore);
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
            ABFloorChooser.DrawControls(0, width, ref above, ref below, ref allowMore, configureLimit: false, minAbove: minimum, maxFloors: limit);
            var bottom = new Rect(0, height - 48, width, 42);
            if (minimum > 0)
                Widgets.Label(bottom, "AB_GravshipMissingLevel".Translate(minimum));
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
        if (TooShort(top, above, back)) return;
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

    // Resume the native abort at its already chosen tile. A valid start
    // value skips the random search on reentry, leaving all consequences
    // (including the negative outcome roll) until the player confirms.
    [HarmonyPatch(typeof(WorldComponent_GravshipController), "AbortLanding")]
    private static class Abort
    {
        [ThreadStatic] private static PlanetTile? confirmed;
        private static PlanetTile Initial() => confirmed ?? PlanetTile.Invalid;

        private static bool Prompt(WorldComponent_GravshipController controller, PlanetTile tile)
        {
            if (confirmed != null) return false;
            var ship = Find.CurrentGravship;
            int top = ship.Foundations.Keys.Max(c => c.y);
            if (top == 0) return false;
            var parent = Find.WorldObjects.MapParentAt(tile);
            if (parent?.HasMap == true || !Supported(tile, parent))
            {
                Messages.Message("AB_GravshipMissingLevel".Translate(top), MessageTypeDefOf.RejectInput, false);
                return true;
            }
            new ABGravshipFloors(ship.Engine.launchInfo, top, tile, parent, Resume, () => { }).Prompt();
            return true;

            void Resume()
            {
                confirmed = tile;
                try { Traverse.Create(controller).Method("AbortLanding").GetValue(); }
                finally { confirmed = null; }
            }
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = instructions.ToList();
            int seed = code.FindIndex(i => i.LoadsField(AccessTools.Field(typeof(PlanetTile), "Invalid")));
            int commit = code.FindIndex(i => i.StoresField(AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMap"))) - 2;
            int tile = code.FindIndex(i => i.StoresField(AccessTools.Field(typeof(Gravship), "destinationTile"))) - 1;
            if (seed < 0 || commit <= seed || tile <= commit || !code[tile].IsLdloc()
                || !code[commit].IsLdarg(0) || code[commit + 1].opcode != OpCodes.Ldnull)
                throw new InvalidOperationException("Missing gravship abort boundary");
            code[seed] = CodeInstruction.Call(typeof(Abort), nameof(Initial)).MoveLabelsFrom(code[seed]);
            var resume = generator.DefineLabel();
            var start = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[commit]);
            code[commit].labels.Add(resume);
            code.InsertRange(commit, new[] { start, code[tile].Clone(), CodeInstruction.Call(typeof(Abort), nameof(Prompt)),
                new CodeInstruction(OpCodes.Brfalse, resume), new CodeInstruction(OpCodes.Ret) });
            return code;
        }
    }

    // Odyssey creates a fresh LaunchInfo per launch and deep-saves it with the engine.
    private static readonly ConditionalWeakTable<LaunchInfo, Choice> Choices = new();

    internal static void Cancel(LaunchInfo trip) => Choices.Remove(trip);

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

        CellRect surface = bands.RectOfBand(ABGravshipLanding.CheckingUpper ? bands.BandOf(cell) : bands.surfaceBand);
        if (cell.z == surface.minZ || cell.z == surface.maxZ)
            __result = "GravshipInNoBuildArea".Translate();
    }
}
