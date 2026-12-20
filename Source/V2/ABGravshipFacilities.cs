using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow;

// Engine link distance is horizontal. Height limits belong to the field and
// connectivity checks, so a facility on an extended deck can still link.
[HarmonyPatch]
internal static class ABGravshipFacilities
{
    internal static IntVec3 Project(IntVec3 pos, IntVec3 anchor, Map map)
    {
        var bands = ABBands.CompOf(map);
        return bands?.Banded == true ? bands.Translate(pos, bands.BandOf(anchor)) : pos;
    }

    internal static bool Pair(ThingDef building, ThingDef facility) =>
        typeof(Building_GravEngine).IsAssignableFrom(building.thingClass)
        && facility.GetCompProperties<CompProperties_GravshipFacility>() != null;

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.PropertyGetter(typeof(CompGravshipFacility), nameof(CompGravshipFacility.CanBeActive));
        yield return AccessTools.Method(typeof(CompGravshipFacility), nameof(CompGravshipFacility.CompInspectStringExtra));
        yield return AccessTools.Method(typeof(PlaceWorker_InRangeOfGravEngine), nameof(PlaceWorker_InRangeOfGravEngine.AllowsPlacing));
        yield return AccessTools.Method(typeof(PlaceWorker_InRangeOfGravEngine), nameof(PlaceWorker_InRangeOfGravEngine.DrawGhost));
    }

    private static IntVec3 EnginePosition(Thing engine, IntVec3 cell) => Project(engine.Position, cell, engine.Map);

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        var position = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Position));
        var check = AccessTools.Method(typeof(IntVec3), nameof(IntVec3.InHorDistOf),
            new[] { typeof(IntVec3), typeof(float) });
        int distance = code.FindIndex(x => x.Calls(check));
        int i = distance < 0 ? -1 : code.FindLastIndex(distance, x => x.Calls(position));
        if (i < 0) throw new InvalidOperationException("Missing engine distance in " + original);
        code[i] = CodeInstruction.Call(typeof(ABGravshipFacilities), nameof(EnginePosition));
        if (original.DeclaringType == typeof(CompGravshipFacility))
            code.InsertRange(i, new[] { new CodeInstruction(OpCodes.Ldarg_0),
                CodeInstruction.LoadField(typeof(ThingComp), nameof(ThingComp.parent)), new CodeInstruction(OpCodes.Callvirt, position) });
        else
            code.Insert(i, new CodeInstruction(OpCodes.Ldarg_2));
        return code;
    }
}

// Only change the argument to TrueCenter. Adjacency, line of sight and all
// other map queries still use physical coordinates.
[HarmonyPatch(typeof(CompAffectedByFacilities), nameof(CompAffectedByFacilities.CanPotentiallyLinkTo_Static),
    typeof(ThingDef), typeof(IntVec3), typeof(Rot4), typeof(ThingDef), typeof(IntVec3), typeof(Rot4), typeof(Map))]
internal static class ABGravshipLinkDistance
{
    private static IntVec3 Position(IntVec3 pos, ThingDef facility, ThingDef building, IntVec3 anchor, Map map) =>
        ABGravshipFacilities.Pair(building, facility) ? ABGravshipFacilities.Project(pos, anchor, map) : pos;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var center = AccessTools.Method(typeof(GenThing), nameof(GenThing.TrueCenter),
            new[] { typeof(IntVec3), typeof(Rot4), typeof(IntVec2), typeof(float) });
        int i = code.FindIndex(x => x.Calls(center)) + 1;
        if (i == 0 || !code[i].IsLdarg(1)) throw new InvalidOperationException("Missing facility center");
        code.InsertRange(i + 1, new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldarg_3),
            CodeInstruction.LoadArgument(4), CodeInstruction.LoadArgument(6), CodeInstruction.Call(typeof(ABGravshipLinkDistance), nameof(Position)) });
        return code;
    }
}

[HarmonyPatch(typeof(CompAffectedByFacilities), "IsBetter")]
internal static class ABGravshipLinkComparison
{
    private static void Prefix(CompAffectedByFacilities __instance, ThingDef facilityDef, ref IntVec3 facilityPos)
    {
        var building = __instance.parent;
        if (ABGravshipFacilities.Pair(building.def, facilityDef))
            facilityPos = ABGravshipFacilities.Project(facilityPos, building.Position, building.Map);
    }

    private static IntVec3 Position(Thing other, CompAffectedByFacilities comp) =>
        ABGravshipFacilities.Pair(comp.parent.def, other.def)
            ? ABGravshipFacilities.Project(other.Position, comp.parent.Position, other.Map) : other.Position;

    internal static Vector3 Center(Thing other, IntVec3 pos) =>
        other.TrueCenter() + Vector3.forward * (pos.z - other.Position.z);

    private static Vector3 OtherCenter(Thing other, CompAffectedByFacilities comp) => Center(other, Position(other, comp));

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var center = AccessTools.Method(typeof(GenThing), nameof(GenThing.TrueCenter), new[] { typeof(Thing) });
        var position = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Position));
        foreach (var x in instructions)
        {
            if (!x.Calls(center) && !x.Calls(position)) { yield return x; continue; }
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return CodeInstruction.Call(typeof(ABGravshipLinkComparison), x.Calls(center) ? nameof(OtherCenter) : nameof(Position));
        }
    }
}

// Relinking orders candidates before vanilla applies maxSimultaneous. Give
// the distance and final z selectors the same coordinates as IsBetter.
[HarmonyPatch(typeof(CompAffectedByFacilities), nameof(CompAffectedByFacilities.PotentialThingsToLinkTo), MethodType.Enumerator)]
internal static class ABGravshipLinkOrder
{
    private static Func<Thing, float> Distance(Func<Thing, float> original, ThingDef building, IntVec3 anchor, Rot4 rot)
    {
        if (!typeof(Building_GravEngine).IsAssignableFrom(building.thingClass)) return original;
        var center = GenThing.TrueCenter(anchor, rot, building.size, building.Altitude);
        return t => ABGravshipFacilities.Pair(building, t.def)
            ? Vector3.Distance(center, ABGravshipLinkComparison.Center(t, ABGravshipFacilities.Project(t.Position, anchor, t.Map)))
            : original(t);
    }

    private static Func<Thing, int> Z(Func<Thing, int> original, ThingDef building, IntVec3 anchor)
    {
        if (!typeof(Building_GravEngine).IsAssignableFrom(building.thingClass)) return original;
        return t => ABGravshipFacilities.Pair(building, t.def)
            ? ABGravshipFacilities.Project(t.Position, anchor, t.Map).z : original(t);
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var code = instructions.ToList();
        var order = code.Where(x => x.operand is MethodInfo m && m.DeclaringType == typeof(Enumerable)
            && m.Name is "OrderBy" or "ThenBy").ToList();
        if (order.Count != 3) throw new InvalidOperationException("Missing facility sort keys");
        foreach (var key in new[] { order[0], order[2] })
        {
            var args = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(key),
                CodeInstruction.LoadField(original.DeclaringType, "myDef"), new CodeInstruction(OpCodes.Ldarg_0),
                CodeInstruction.LoadField(original.DeclaringType, "myPos") };
            if (key == order[0])
            {
                args.Add(new CodeInstruction(OpCodes.Ldarg_0));
                args.Add(CodeInstruction.LoadField(original.DeclaringType, "myRot"));
            }
            args.Add(CodeInstruction.Call(typeof(ABGravshipLinkOrder), key == order[0] ? nameof(Distance) : nameof(Z)));
            code.InsertRange(code.IndexOf(key), args);
        }
        return code;
    }
}

// Keep the native red/green ghost and inactive link colours. Only their
// endpoints need translating, including the line to a displaced facility.
[HarmonyPatch]
internal static class ABGravshipLinkLines
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(CompFacility), typeof(CompAffectedByFacilities) })
        {
            yield return AccessTools.Method(type, nameof(CompFacility.PostDrawExtraSelectionOverlays));
            yield return AccessTools.Method(type, nameof(CompFacility.DrawLinesToPotentialThingsToLinkTo));
        }
        yield return AccessTools.Method(typeof(CompAffectedByFacilities), nameof(CompAffectedByFacilities.DrawRedLineToPotentiallySupplantedFacility));
        yield return AccessTools.Method(typeof(PlaceWorker_InRangeOfGravEngine), nameof(PlaceWorker_InRangeOfGravEngine.DrawGhost));
    }

    private static Vector3 Endpoint(Thing thing, ThingDef other) =>
        ABGravshipFacilities.Pair(thing.def, other) || ABGravshipFacilities.Pair(other, thing.def)
            ? ABUIGeometry.LiftToView(thing.Map, thing.TrueCenter()) : thing.TrueCenter();

    private static Vector3 SelectedLink(Thing selected, Thing linked, out Vector3 end)
    {
        end = Endpoint(linked, selected.def);
        return Endpoint(selected, linked.def);
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original, ILGenerator generator)
    {
        bool selection = original.Name == nameof(CompFacility.PostDrawExtraSelectionOverlays);
        var end = selection ? generator.DeclareLocal(typeof(Vector3)) : null;
        bool pending = false;
        var center = AccessTools.Method(typeof(GenThing), nameof(GenThing.TrueCenter), new[] { typeof(Thing) });
        bool displaced = original.Name == nameof(CompAffectedByFacilities.DrawRedLineToPotentiallySupplantedFacility);
        foreach (var x in instructions)
        {
            if (!x.Calls(center)) { yield return x; continue; }
            if (selection)
            {
                // Keep the first Thing on the stack until we know both ends of the link.
                pending = !pending;
                if (pending) yield return new CodeInstruction(OpCodes.Nop).MoveLabelsFrom(x);
                else
                {
                    yield return new CodeInstruction(OpCodes.Ldloca, end).MoveLabelsFrom(x);
                    yield return CodeInstruction.Call(typeof(ABGravshipLinkLines), nameof(SelectedLink));
                    yield return new CodeInstruction(OpCodes.Ldloc, end);
                }
                continue;
            }
            if (original.IsStatic) yield return new CodeInstruction(OpCodes.Ldarg_0);
            else if (displaced || original.DeclaringType == typeof(PlaceWorker_InRangeOfGravEngine))
            {
                displaced = false;
                yield return new CodeInstruction(OpCodes.Ldarg_1);
            }
            else
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return CodeInstruction.LoadField(typeof(ThingComp), nameof(ThingComp.parent));
                yield return CodeInstruction.LoadField(typeof(Thing), nameof(Thing.def));
            }
            yield return CodeInstruction.Call(typeof(ABGravshipLinkLines), nameof(Endpoint));
        }
    }
}
