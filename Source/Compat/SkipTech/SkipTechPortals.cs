using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow;

internal static class SkipTechPortals
{
    internal const string PackageId = "migcorp.skiptech";
    private const string PatchId = "astryl.asabovesobelow.skiptech";
    private static SkipTechBinding api;
    private static ConditionalWeakTable<MapComponent, Network> networks;

    internal static void Install()
    {
        var harmony = new Harmony(PatchId);
        var originalHarmony = new Harmony(PackageId);
        var removed = new List<(MethodInfo original, Patch patch, bool prefix)>();
        try
        {
            var package = LoadedModManager.RunningModsListForReading.Single(mod => mod.PackageId == PackageId);
            Assembly assembly = package.assemblies.loadedAssemblies.Single(candidate =>
                candidate.GetType("MigCorp.Skiptech.Bootstrap") != null);
            var binding = new SkipTechBinding(assembly);

            // The long-event callback runs after both startup patch passes. Verify every
            // hook before changing any of them, including its Harmony owner and kind.
            var competing = new[]
            {
                FindHook("GenerateNewPathRequest", "GenerateNewPathRequest_Postfix", false),
                FindHook("TryEnterNextPathCell", "TryEnterNextPathCell_Prefix", true),
                FindHook("TryEnterNextPathCell", "TryEnterNextPathCell_Postfix", false),
                FindHook("SetupMoveIntoNextCell", "SetupMoveIntoNextCell_Postfix", false)
            };

            ABRegisteredPortals.Enable();
            PatchNetwork("RegisterSkipdoor", nameof(DoorRegistered), binding.Door);
            PatchNetwork("UnregisterSkipdoor", nameof(DoorUnregistered), binding.Door);
            PatchNetwork("MapRemoved", nameof(MapRemoved));
            foreach (var hook in competing)
            {
                originalHarmony.Unpatch(hook.original, hook.patch.PatchMethod);
                removed.Add(hook);
            }

            networks = new();
            api = binding;
            Log.Message(ABLog.Tag + " SkipTech automatic routing uses native portals.");

            (MethodInfo original, Patch patch, bool prefix) FindHook(string target, string name, bool prefix)
            {
                var original = AccessTools.Method(typeof(Pawn_PathFollower), target)
                    ?? throw new MissingMethodException(typeof(Pawn_PathFollower).FullName, target);
                var expected = AccessTools.DeclaredMethod(binding.PatherPatches, name)
                    ?? throw new MissingMethodException(binding.PatherPatches.FullName, name);
                var info = Harmony.GetPatchInfo(original) ?? throw new InvalidOperationException("Missing patches on " + target);
                var patch = (prefix ? info.Prefixes : info.Postfixes).Single(candidate =>
                    candidate.owner == PackageId && candidate.PatchMethod == expected);
                return (original, patch, prefix);
            }

            void PatchNetwork(string target, string hook, params Type[] args)
            {
                MethodInfo method = AccessTools.DeclaredMethod(binding.Network, target, args)
                    ?? throw new MissingMethodException(binding.Network.FullName, target);
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(SkipTechPortals), hook));
            }
        }
        catch (Exception exception)
        {
            harmony.UnpatchAll(PatchId);
            foreach (var item in removed)
            {
                var method = new HarmonyMethod(item.patch.PatchMethod, item.patch.priority, item.patch.before, item.patch.after);
                originalHarmony.Patch(item.original, prefix: item.prefix ? method : null, postfix: item.prefix ? null : method);
            }
            Log.Warning(ABLog.Tag + " SkipTech native portal binding unavailable. " + exception);
        }
    }

    private static void DoorRegistered(MapComponent __instance, ThingComp __0)
    {
        Map map = __instance.map;
        if (__0.parent.Map != map || !__0.parent.Position.InBounds(map) || ABBands.InGutter(map, __0.parent.Position))
            return;
        networks.GetValue(__instance, component => new Network(component)).Add(__0);
    }

    private static void DoorUnregistered(MapComponent __instance, ThingComp __0)
    {
        if (networks.TryGetValue(__instance, out Network network))
            network.Remove(__0);
    }

    private static void MapRemoved(MapComponent __instance)
    {
        if (!networks.TryGetValue(__instance, out Network network))
            return;
        foreach (Door door in network.Doors.Values)
            door.DisposeLinks();
        networks.Remove(__instance);
    }

    private sealed class Network
    {
        private readonly MapComponent component;
        internal readonly Dictionary<ThingComp, Door> Doors = new();

        internal Network(MapComponent component) => this.component = component;

        internal void Add(ThingComp comp)
        {
            if (Doors.ContainsKey(comp))
                return;

            var door = new Door(comp);
            foreach (Door peer in Doors.Values)
            {
                if (peer.Cell == door.Cell)
                    continue;
                var outbound = Connect(door, peer);
                var inbound = Connect(peer, door);
                door.Outgoing.Add(peer, outbound);
                peer.Outgoing.Add(door, inbound);
            }
            Doors.Add(comp, door);
        }

        internal void Remove(ThingComp comp)
        {
            if (!Doors.Remove(comp, out Door door))
                return;

            foreach (Door peer in door.Outgoing.Keys)
            {
                peer.Outgoing[door].Dispose();
                peer.Outgoing.Remove(door);
            }
            door.DisposeLinks();
        }

        private ABRegisteredPortals.Portal Connect(Door from, Door to) =>
            ABRegisteredPortals.RegisterTravel(component.map, from.Cell, to.Cell,
                (pawn, costs) => Cost(pawn, from, to, costs),
                pawn =>
                {
                    api.ArrivedEntry(from.Comp, pawn);
                    api.ArrivedExit(to.Comp, pawn);
                },
                pawn => Remaining(pawn, from, to), from.Comp.parent, pawn => Landed(pawn, from, to), api.WorthItFactor);

        private int Cost(Pawn pawn, Door from, Door to, Dictionary<object, int> costs)
        {
            if (costs == null || !costs.TryGetValue(this, out int skip))
            {
                skip = api.AutomaticDisabled() > 0 || !api.FilterPawn(component, pawn)
                    ? -1 : Math.Max(0, UnityEngine.Mathf.CeilToInt(api.SkipCost()));
                if (costs != null)
                    costs.Add(this, skip);
            }
            if (skip < 0)
                return -1;

            int entry = from.Entry.Cost(pawn, costs);
            if (entry < 0)
                return -1;
            int exit = to.Exit.Cost(pawn, costs);
            return exit < 0 ? -1 : skip + Math.Max(entry, exit);
        }

        private static int Remaining(Pawn pawn, Door from, Door to)
        {
            api.EntryReady(from.Comp, pawn, out int entry);
            api.ExitReady(to.Comp, pawn, out int exit);
            return Math.Max(entry, exit);
        }

        // Mirror SkipNetSeam completion, leaving the native follower's remaining path in place.
        private void Landed(Pawn pawn, Door from, Door to)
        {
            if (pawn.roping?.IsRopingOthers == true)
            {
                List<Pawn> ropees = pawn.roping.Ropees;
                for (int i = 0; i < ropees.Count; i++)
                {
                    Pawn ropee = ropees[i];
                    if (ropee == null || !ropee.Spawned || ropee.Map != component.map)
                        continue;
                    ropee.Position = to.Cell;
                    ropee.Notify_Teleported(false, true);
                    api.LandedEntry(from.Comp, ropee);
                    api.LandedExit(to.Comp, ropee);
                }
            }

            pawn.Drawer.tweener.Notify_Teleported();
            if (api.EffectsDisabled() <= 0)
            {
                api.PlaySkip(from.Cell, component.map, false, true);
                api.PlaySkip(to.Cell, component.map, false, true);
            }
            api.LandedEntry(from.Comp, pawn);
            api.LandedExit(to.Comp, pawn);
        }
    }

    private sealed class Door
    {
        internal readonly ThingComp Comp;
        internal readonly IntVec3 Cell;
        internal readonly Mouth Entry, Exit;
        internal readonly Dictionary<Door, ABRegisteredPortals.Portal> Outgoing = new();

        internal Door(ThingComp comp)
        {
            Comp = comp;
            Cell = comp.parent.Position;
            Entry = new Mouth(this, true);
            Exit = new Mouth(this, false);
        }

        internal void DisposeLinks()
        {
            foreach (var link in Outgoing.Values)
                link.Dispose();
            Outgoing.Clear();
        }
    }

    private sealed class Mouth
    {
        private readonly Door door;
        private readonly bool entry;

        internal Mouth(Door door, bool entry)
        {
            this.door = door;
            this.entry = entry;
        }

        internal int Cost(Pawn pawn, Dictionary<object, int> costs)
        {
            if (costs != null && costs.TryGetValue(this, out int cost))
                return cost;

            ThingComp comp = door.Comp;
            cost = -1;
            if (comp.parent.Map == pawn.Map && comp.parent.Position == door.Cell && door.Cell.WalkableBy(pawn.Map, pawn)
                && (entry ? api.CanEnter(comp, pawn) : api.CanExit(comp, pawn)))
            {
                if (entry)
                    api.EntryReady(comp, pawn, out cost);
                else
                    api.ExitReady(comp, pawn, out cost);
                cost = api.ChargeEstimate(comp, pawn, entry, cost);
            }
            if (costs != null)
                costs.Add(this, cost);
            return cost;
        }
    }
}
