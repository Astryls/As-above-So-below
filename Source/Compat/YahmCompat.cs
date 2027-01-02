using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>Joins Yet Another HVAC Mod's ducts and refrigerant lines across floors. YAHM asks each
    /// piece of a line what it touches when it rebuilds that line, so a carrier also answers with its
    /// partners. The networks themselves are adapter defs in AB2_Columns.xml.</summary>
    [HarmonyPatch]
    public static class Patch_YAHM_ABRiserLink
    {
        private static Type pipeComp;             // CompHvacPipe
        private static MethodInfo rejoin;         // CompHvacLine.Rejoin()
        private static MethodInfo nodeOf;         // CompHvacPipe.Node
        private static MethodInfo collectJoined;  // LineNode.CollectJoined(LineGrid, List<LineNode>)
        private static MethodInfo owner;          // LineNode.Owner

        private static bool Prepare()
        {
            Type node = AccessTools.TypeByName("YAHM.LineNode");
            if (node == null)
            {
                return false;
            }
            pipeComp = AccessTools.TypeByName("YAHM.CompHvacPipe");
            rejoin = AccessTools.Method(pipeComp, "Rejoin");
            nodeOf = AccessTools.PropertyGetter(pipeComp, "Node");
            collectJoined = AccessTools.Method(node, "CollectJoined");
            owner = AccessTools.PropertyGetter(node, "Owner");
            if (rejoin == null || nodeOf == null || collectJoined == null || owner == null)
            {
                Log.Warning(ABLog.Tag + " YAHM is present but its line internals did not resolve; "
                    + "cross-level ducts and refrigerant lines are disabled.");
                return false;
            }
            return true;
        }

        private static MethodBase TargetMethod()
        {
            return collectJoined;
        }

        private static void Postfix(object __instance, IList __1)
        {
            Thing carrier = owner.Invoke(__instance, null) as Thing;
            if (!ABColumnNetworks.IsCarrier(carrier?.def))
            {
                return;
            }
            try
            {
                List<Thing> partners = new List<Thing>(2);
                ABColumnLink.AppendPartners(carrier, partners);
                foreach (Thing partner in partners)
                {
                    __1.Add(nodeOf.Invoke(PipeOf(partner), null));
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Utilities, e, "YAHM line merge", carrier);
            }
        }

        /// <summary>YAHM only rebuilds a line when a piece of it changes, so tell it each carrier's
        /// joins did.</summary>
        internal static void NotifyCarriersChanged(List<Thing> carriers)
        {
            if (rejoin == null)
            {
                return;
            }
            foreach (Thing carrier in carriers)
            {
                // Every host's carriers come through here.
                if (PipeOf(carrier) is ThingComp pipe)
                {
                    rejoin.Invoke(pipe, null);
                }
            }
        }

        private static ThingComp PipeOf(Thing carrier)
        {
            return ((ThingWithComps)carrier).AllComps.Find(pipeComp.IsInstanceOfType);
        }
    }
}
