using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow;

internal static class SkipTechPortals
{
    internal const string PackageId = "migcorp.skiptech";
    private const string PatchId = "astryl.asabovesobelow.skiptech";
    private static SkipTechBinding api;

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
        var network = ABRegisteredPortals.NetworkFor(map) as Network;
        if (network == null)
        {
            network = new Network(__instance);
            ABRegisteredPortals.AddNetwork(map, network);
        }
        network.Add(__0);
    }

    private static void DoorUnregistered(MapComponent __instance, ThingComp __0) =>
        (ABRegisteredPortals.NetworkFor(__instance.map) as Network)?.Remove(__0);

    private static void MapRemoved(MapComponent __instance) =>
        (ABRegisteredPortals.NetworkFor(__instance.map) as Network)?.Clear();

    private sealed class Network : ABRegisteredPortals.TravelNetwork
    {
        private readonly MapComponent component;
        private readonly Dictionary<ThingComp, Door> doors = new();
        private Door[] sites;
        private ABNativePortals.TravelTopology topology;
        private bool topologyCurrent;

        internal Network(MapComponent component) => this.component = component;

        internal void Add(ThingComp comp)
        {
            if (doors.ContainsKey(comp))
                return;
            doors.Add(comp, new Door(comp));
            sites = null;
            topologyCurrent = false;
        }

        internal void Remove(ThingComp comp)
        {
            if (!doors.Remove(comp, out Door door))
                return;
            door.Active = false;
            sites = null;
            topologyCurrent = false;
            if (doors.Count == 0)
            {
                topology = null;
                ABRegisteredPortals.RemoveNetwork(component.map);
            }
        }

        internal void Clear()
        {
            foreach (Door door in doors.Values)
                door.Active = false;
            doors.Clear();
            sites = null;
            topology = null;
            topologyCurrent = false;
            ABRegisteredPortals.RemoveNetwork(component.map);
        }

        private Door[] Sites => sites ??= doors.Values.ToArray();

        private ABNativePortals.TravelTopology Topology()
        {
            if (topologyCurrent)
                return topology;

            Door[] current = Sites;

            // Copy surviving IDs. A respawn gets a fresh Door and cannot claim an older path's tag.
            var ids = new int[current.Length][];
            var indices = new Dictionary<int, List<int>>();
            for (int i = 0; i < current.Length; i++)
            {
                Door from = current[i];
                var row = ids[i] = new int[current.Length];
                for (int j = 0; j < current.Length; j++)
                {
                    Door to = current[j];
                    if (from.Cell != to.Cell)
                        row[j] = from.Index >= 0 && to.Index >= 0
                            ? topology.Ids[from.Index][to.Index] : ABRegisteredPortals.NewId();
                }

                int cell = component.map.cellIndices.CellToIndex(from.Cell);
                if (!indices.TryGetValue(cell, out var entries))
                    indices.Add(cell, entries = new());
                entries.Add(i);
            }
            for (int i = 0; i < current.Length; i++)
                current[i].Index = i;
            topologyCurrent = true;
            return topology = new ABNativePortals.TravelTopology(ids, indices);
        }

        internal override ABRegisteredPortals.TravelQuery Query(Pawn pawn, bool detour, ABRegisteredPortals.Portal avoided)
        {
            if (doors.Count < 2 || !pawn.Spawned || pawn.Map != component.map || !Allows(pawn))
                return null;

            int skipCost = SkipCost();
            int maxWait = int.MaxValue - skipCost;
            Door[] current = Sites;
            List<ABRegisteredPortals.Mouth> entries = null, exits = null;
            for (int i = 0; i < current.Length; i++)
            {
                Door door = current[i];
                int wait = MouthCost(door, pawn, true);
                if (wait >= 0 && wait <= maxWait)
                    (entries ??= new()).Add(new(door.Cell, i, wait));
            }
            if (entries == null)
                return null;

            for (int i = 0; i < current.Length; i++)
            {
                Door door = current[i];
                if ((avoided != null && door.Cell == avoided.Exit)
                    || (detour && ABWormholePather.BlockingPawnAt(pawn, door.Cell) != null))
                    continue;
                int wait = MouthCost(door, pawn, false);
                if (wait >= 0 && wait <= maxWait)
                    (exits ??= new()).Add(new(door.Cell, i, wait));
            }
            if (exits == null)
                return null;
            IntVec3 firstCell = entries[0].Cell;
            if (entries.TrueForAll(entry => entry.Cell == firstCell)
                && exits.TrueForAll(exit => exit.Cell == firstCell))
                return null;

            return new ABRegisteredPortals.TravelQuery(entries, exits, skipCost);
        }

        internal override ABNativePortals.TravelEdges Prepare(Pawn pawn, ABRegisteredPortals.Portal avoided)
        {
            var query = Query(pawn, avoided != null, avoided);
            return query == null ? null : new(Topology(), query, component.map.cellIndices, api.WorthItFactor());
        }

        internal override ABRegisteredPortals.Portal Resolve(int id, IntVec3 entry, IntVec3 exit)
        {
            if (topology == null)
                return null;

            var current = Topology();
            var indices = component.map.cellIndices;
            if (!current.EntryIndices.TryGetValue(indices.CellToIndex(entry), out var fromSites)
                || !current.EntryIndices.TryGetValue(indices.CellToIndex(exit), out var toSites))
                return null;
            foreach (int i in fromSites)
                foreach (int j in toSites)
                    if (current.Ids[i][j] == id)
                        return TravelPortal(Sites[i], Sites[j], id);
            return null;
        }

        private ABRegisteredPortals.Portal TravelPortal(Door from, Door to, int id) =>
            new(component.map, id, from.Cell, to.Cell, pawn => Cost(pawn, from, to), pawn => Landed(pawn, from, to),
                pawn =>
                {
                    api.ArrivedEntry(from.Comp, pawn);
                    api.ArrivedExit(to.Comp, pawn);
                },
                pawn => Remaining(pawn, from, to), from.Comp.parent);

        private bool Allows(Pawn pawn) => api.AutomaticDisabled() <= 0 && api.FilterPawn(component, pawn);

        private static int SkipCost() => Math.Max(0, UnityEngine.Mathf.CeilToInt(api.SkipCost()));

        private int Cost(Pawn pawn, Door from, Door to)
        {
            if (!from.Active || !to.Active || !Allows(pawn))
                return -1;

            int entry = MouthCost(from, pawn, true);
            if (entry < 0)
                return -1;
            int exit = MouthCost(to, pawn, false);
            return exit < 0 ? -1 : SkipCost() + Math.Max(entry, exit);
        }

        private static int MouthCost(Door door, Pawn pawn, bool entry)
        {
            ThingComp comp = door.Comp;
            if (comp.parent.Map != pawn.Map || comp.parent.Position != door.Cell || !door.Cell.WalkableBy(pawn.Map, pawn)
                || !(entry ? api.CanEnter(comp, pawn) : api.CanExit(comp, pawn)))
                return -1;

            int cost;
            if (entry)
                api.EntryReady(comp, pawn, out cost);
            else
                api.ExitReady(comp, pawn, out cost);
            return api.ChargeEstimate(comp, pawn, entry, cost);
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
        internal bool Active = true;
        internal int Index = -1;

        internal Door(ThingComp comp)
        {
            Comp = comp;
            Cell = comp.parent.Position;
        }
    }
}
