using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AsAboveSoBelow
{
    /// <summary>
    /// SMARTER CONSTRUCTION: three seams, and the first one is why colonists stop building
    /// walls on every level except the surface.
    ///
    /// ── SEAM 1, THE STOP: a band is an island, and an island is not a trap ───────────────
    ///
    /// Smarter Construction exists to stop a pawn bricking itself in. Its WorkGiver postfix
    /// refuses any job on an IMPASSABLE blueprint that would seal a small region containing a
    /// blueprint, a frame, or another colonist. "Small" is the whole test: it flood-fills
    /// outward from the blueprint's cardinal neighbours over the path grid, treating the
    /// blueprint's own cells as blockers, and calls the region CLOSED when the fill finishes
    /// under `MaxRegionSize`, which is a readonly 100 with no setting behind it.
    ///
    /// On an ordinary map the surface is one enormous region. The fill hits the 100 cap almost
    /// immediately, nothing is ever flagged, and the guard only speaks up when you really are
    /// about to close a room. That is the behaviour the mod was tuned for.
    ///
    /// ⚠ ON A BANDED MAP EVERY LEVEL IS ITS OWN WALKABLE ISLAND, because the gutter between
    /// bands is impassable (ABBandMap.MinGutter = 2, widened by slot rounding). A sky level
    /// early on is one roofed room's rooftop. An underground level is the corridor you have
    /// dug so far. Both are routinely well under 100 cells. So the fill covers the ENTIRE
    /// LEVEL, comes back with 35, and the mod concludes that every wall on that level seals a
    /// region - which is true, as far as the path grid can see. `EnclosesThings` then trips on
    /// the first blueprint or frame still queued up there (walls are built in lines, so there
    /// always is one) or on any second colonist standing on the level, and the job is refused.
    /// Refused again next tick, and the tick after. Walls stop going up on that level for
    /// good, while furniture on the same level still builds, because only impassable things
    /// take this path. That mismatch is exactly why the reports read as baffling rather than
    /// as "construction is broken".
    ///
    /// THE FIX IS TO ANSWER THE MOD'S OWN QUESTION PROPERLY, not to switch it off. The
    /// question is "can the pawn still get out of here", and on this map the honest answer has
    /// to count the staircase, which the path grid cannot see because the crossing is made by
    /// the transit system rather than by the pathfinder. So: after the fill, the merged pocket
    /// set is split back into its connected components and any component containing a level
    /// link is dropped. A rooftop with stairs on it is not a trap, and a pawn that walls
    /// itself up there walks down. A rooftop with NO stairs still counts as closed, and the
    /// guard still fires - which is right, and is also mostly hypothetical, since a pawn that
    /// got up there had a way up.
    ///
    /// This is deliberately the PERMISSIVE direction. Getting it wrong costs a colonist a trip
    /// down the stairs; getting it wrong the other way costs the player every wall on four
    /// levels.
    ///
    /// ── SEAM 2: their own copy of a search we had already corrected ──────────────────────
    ///
    /// `PatchMakeFinishFramesPrioritized` transpiles `JobGiver_Work.TryIssueJobPackage` twice
    /// over: it ORs `scanner is WorkGiver_ConstructFinishFrames` into the `scanner.Prioritized`
    /// test, so construction takes the prioritized branch it otherwise would not, and then it
    /// replaces the `GenClosest.ClosestThing_Global_Reachable` call in that branch with
    /// `CustomGenClosest.ClosestThing_Global_Reachable_Custom`.
    ///
    /// We patch vanilla's `ClosestThing_Global_Reachable` to rank by the walk rather than the
    /// line (Patch_GenClosest_ABGlobalReachableBandDistance, ABNeedsParity.cs). Their copy is
    /// a different method, so that correction is simply not in the building. Their copy ranks
    /// with `(center - t.Position).LengthHorizontalSquared`, a raw line, so a frame one level
    /// up is scored a whole Slot away and loses to anything at all on the pawn's own level.
    /// Colonists finish every frame on their floor before touching another, which is the
    /// construction half of the "pawns ignore priority across levels" reports.
    ///
    /// The distance lives inside a LINQ projection, so there is no call to rewrite in the
    /// outer method. The lambda is reached the same way the Combat Extended turret seam
    /// reaches its arithmetic: rewrite `IntVec3.op_Subtraction` to a helper that returns a
    /// delta of the right MAGNITUDE (<see cref="BandDelta"/>), and let their untouched
    /// `LengthHorizontalSquared` square it. Everything else the method does - the priority
    /// tier, the ordering, the reachability walk - stays theirs, verbatim.
    ///
    /// ── SEAM 3: the stuck detector and the transit hold ──────────────────────────────────
    ///
    /// `Patch_PawnsGettingStuck` hangs a fail-condition on the construction goto toil: if the
    /// pawn's Position has not changed for 300 ticks, the job is failed. Our transit system
    /// parks a pawn on the link mouth on purpose - StopDead plus a 90-tick stagger, so the
    /// climb has something to play over - and a multi-level trip does that once per level. The
    /// margin is real but thin, and it shrinks the moment a staircase has a queue on it. A
    /// pawn crossing a level is not a stuck pawn, so while our transit owns it the detector is
    /// told so.
    ///
    /// ⚠ NO SMARTER CONSTRUCTION TYPE APPEARS IN ANY SIGNATURE (project law, and what lets
    /// this compile and load without the mod installed). Every target is resolved by
    /// reflection and shape-validated, and the transpiler counts its substitutions.
    ///
    /// Read from the shipped 1.6 assembly (Workshop 2202185773).
    /// </summary>
    internal static class SmarterConstructionCompat
    {
        /// <summary>How far from a pocket cell a link end may sit and still count as that
        /// pocket's way out. A grand staircase is 3x3 and `Position` is its centre, so a
        /// corner cell of the pocket can be ~1.5 away from the anchor the wormhole records;
        /// 2 covers every link footprint we build with room to spare. Over-inclusion here
        /// means "allow the build", which is the safe direction.</summary>
        private const int LinkProbeRadius = 2;

        private static readonly MethodInfo Subtraction =
            AccessTools.Method(typeof(IntVec3), "op_Subtraction",
                new[] { typeof(IntVec3), typeof(IntVec3) });

        private static readonly MethodInfo BandDeltaMethod =
            AccessTools.Method(typeof(SmarterConstructionCompat), nameof(BandDelta));

        private static bool resolved;

        private static MethodInfo wouldEncloseThings;

        private static MethodInfo findSafeSpots;

        private static MethodInfo closedRegion;

        private static MethodInfo closestCustom;

        private static MethodInfo isPawnStuck;

        private static readonly List<MethodBase> distanceLambdas = new List<MethodBase>();

        /// <summary>Set by any unexpected throw on either scoped path. The bridge stands down
        /// for the session rather than throwing once per construction job for the rest of the
        /// game; Smarter Construction then behaves exactly as it does without us.</summary>
        private static bool broken;

        // --- scope ------------------------------------------------------------------------
        private static Map scopeMap;

        private static Pawn scopePawn;

        private static int depth;

        private static readonly Dictionary<long, int> trips = new Dictionary<long, int>(64);

        internal static int totalPocketsFreed;

        internal static int totalRetargets;

        internal static int totalStuckSuppressed;

        private static void Resolve()
        {
            if (resolved)
            {
                return;
            }
            resolved = true;
            try
            {
                Type detector = AccessTools.TypeByName("SmarterConstruction.Core.ClosedRegionDetector");
                Type custom = AccessTools.TypeByName("SmarterConstruction.Patches.CustomGenClosest");
                Type posCache = AccessTools.TypeByName("SmarterConstruction.Core.PawnPositionCache");
                if (detector == null && custom == null && posCache == null)
                {
                    return; // absent: stay inert, log nothing (ghost-warning rule)
                }

                if (detector != null)
                {
                    foreach (MethodInfo m in AccessTools.GetDeclaredMethods(detector))
                    {
                        ParameterInfo[] p = m.GetParameters();
                        if (m.Name == "WouldEncloseThings" && p.Length == 3
                            && p[0].ParameterType == typeof(Thing)
                            && p[1].ParameterType == typeof(Pawn))
                        {
                            wouldEncloseThings = m;
                        }
                        else if (m.Name == "FindSafeConstructionSpots" && p.Length == 1
                            && p[0].ParameterType == typeof(Thing))
                        {
                            findSafeSpots = m;
                        }
                        else if (m.Name == "ClosedRegionCreatedByAddingImpassable"
                            && p.Length == 2
                            && p[1].ParameterType == typeof(HashSet<IntVec3>)
                            && m.ReturnType == typeof(HashSet<IntVec3>))
                        {
                            closedRegion = m;
                        }
                    }
                }

                if (custom != null)
                {
                    foreach (MethodInfo m in AccessTools.GetDeclaredMethods(custom))
                    {
                        ParameterInfo[] p = m.GetParameters();
                        if (m.Name == "ClosestThing_Global_Reachable_Custom" && p.Length == 9
                            && p[0].ParameterType == typeof(IntVec3)
                            && p[1].ParameterType == typeof(Map)
                            && p[4].ParameterType == typeof(TraverseParms))
                        {
                            closestCustom = m;
                            break;
                        }
                    }
                    CollectDistanceLambdas(custom, 0);
                }

                if (posCache != null)
                {
                    foreach (MethodInfo m in AccessTools.GetDeclaredMethods(posCache))
                    {
                        ParameterInfo[] p = m.GetParameters();
                        if (m.Name == "IsPawnStuck" && p.Length == 1
                            && p[0].ParameterType == typeof(Pawn)
                            && m.ReturnType == typeof(bool))
                        {
                            isPawnStuck = m;
                            break;
                        }
                    }
                }

                if (closedRegion == null || wouldEncloseThings == null)
                {
                    // The load-bearing pair. Without them the enclosure guard keeps refusing
                    // every wall on every small level, and nothing in the log says so: the
                    // job simply never appears. Name the symptom, because nobody will connect
                    // "colonists will not build upstairs" to a construction-safety mod.
                    Log.WarningOnce(ABLog.Tag + " Smarter Construction is loaded but its"
                        + " enclosure check was not found; colonists may refuse to build walls"
                        + " on any level smaller than 100 open cells.", 0x2B10E0);
                }
                ABLog.Dev("Smarter Construction bridge resolved (enclosure="
                    + (closedRegion != null && wouldEncloseThings != null ? "yes" : "NO")
                    + ", ranking=" + (closestCustom != null && distanceLambdas.Count > 0
                        ? distanceLambdas.Count + " lambda(s)" : "NO")
                    + ", stuck=" + (isPawnStuck != null ? "yes" : "NO") + ").");
            }
            catch (Exception e)
            {
                wouldEncloseThings = null;
                closedRegion = null;
                closestCustom = null;
                isPawnStuck = null;
                distanceLambdas.Clear();
                Log.WarningOnce(ABLog.Tag + " Smarter Construction bridge failed to resolve: "
                    + e.Message, 0x2B10E1);
            }
        }

        /// <summary>
        /// Find the compiler-generated projection that computes the ranking distance.
        ///
        /// The shape being matched is narrow on purpose: one parameter of type Thing, and a
        /// return type the compiler generated (the anonymous type carrying Thing /
        /// DistanceSquared / HasPriority / Priority). The sibling lambdas in the same LINQ
        /// chain - the validator predicate and the ordering key selectors - all return bool,
        /// float or int, so none of them match and none of them get a transpiler that would
        /// then warn about finding nothing.
        /// </summary>
        private static void CollectDistanceLambdas(Type type, int recursion)
        {
            if (type == null || recursion > 3)
            {
                return;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(type))
            {
                ParameterInfo[] p = m.GetParameters();
                if (p.Length != 1 || p[0].ParameterType != typeof(Thing))
                {
                    continue;
                }
                Type ret = m.ReturnType;
                if (ret == null || ret == typeof(void))
                {
                    continue;
                }
                if (ret.IsDefined(typeof(CompilerGeneratedAttribute), false)
                    || ret.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal))
                {
                    distanceLambdas.Add(m);
                }
            }
            foreach (Type nested in type.GetNestedTypes(AccessTools.all))
            {
                CollectDistanceLambdas(nested, recursion + 1);
            }
        }

        internal static MethodBase WouldEncloseThingsMethod()
        {
            Resolve();
            return wouldEncloseThings;
        }

        internal static MethodBase FindSafeSpotsMethod()
        {
            Resolve();
            return findSafeSpots;
        }

        internal static MethodBase ClosedRegionMethod()
        {
            Resolve();
            return closedRegion;
        }

        internal static MethodBase ClosestCustomMethod()
        {
            Resolve();
            return closestCustom;
        }

        internal static MethodBase IsPawnStuckMethod()
        {
            Resolve();
            return isPawnStuck;
        }

        internal static IEnumerable<MethodBase> DistanceLambdaMethods()
        {
            Resolve();
            return distanceLambdas;
        }

        internal static bool CanRewrite => Subtraction != null && BandDeltaMethod != null;

        // ---------------------------------------------------------------------------------
        // The bracket
        // ---------------------------------------------------------------------------------

        internal static void Push(Map map, Pawn pawn)
        {
            if (depth++ > 0)
            {
                return;
            }
            trips.Clear();
            scopeMap = null;
            scopePawn = null;
            if (broken || map == null || !ABBands.Banded(map) || ABWormhole.PairCount(map) == 0)
            {
                return;
            }
            scopeMap = map;
            scopePawn = pawn;
        }

        internal static void PushFor(Thing target)
        {
            Push(target != null && target.Spawned ? target.Map : null, null);
        }

        internal static void Pop()
        {
            if (depth == 0)
            {
                return;
            }
            if (--depth > 0)
            {
                return;
            }
            scopeMap = null;
            scopePawn = null;
            trips.Clear();
        }

        // ---------------------------------------------------------------------------------
        // Seam 1: a pocket with a staircase in it is not a closed region
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Split the merged pocket set back into connected components and drop every component
        /// that has a level link in it.
        ///
        /// Splitting matters: the caller unions the fills from all four sides of the blueprint,
        /// so one call can carry two genuinely different pockets - one with a way out and one
        /// without - and clearing the lot would tell the mod the wall is always safe. The
        /// components are tiny by construction (each is under MaxRegionSize, so under 100
        /// cells), which is why a second walk over them costs nothing worth measuring.
        /// </summary>
        internal static void PruneEscapablePockets(HashSet<IntVec3> pockets)
        {
            Map map = scopeMap;
            if (map == null || pockets == null || pockets.Count == 0)
            {
                return;
            }
            try
            {
                HashSet<IntVec3> remaining = new HashSet<IntVec3>(pockets);
                List<IntVec3> component = new List<IntVec3>();
                Queue<IntVec3> open = new Queue<IntVec3>();
                IntVec3[] cardinals = GenAdj.CardinalDirectionsAround;
                while (remaining.Count > 0)
                {
                    IntVec3 seed = IntVec3.Invalid;
                    foreach (IntVec3 c in remaining)
                    {
                        seed = c;
                        break;
                    }
                    remaining.Remove(seed);
                    component.Clear();
                    open.Clear();
                    open.Enqueue(seed);
                    bool escapable = false;
                    while (open.Count > 0)
                    {
                        IntVec3 c = open.Dequeue();
                        component.Add(c);
                        if (!escapable && ABWormhole.NearAnyAnchor(map, c, LinkProbeRadius))
                        {
                            escapable = true;
                        }
                        for (int i = 0; i < cardinals.Length; i++)
                        {
                            IntVec3 n = c + cardinals[i];
                            if (remaining.Remove(n))
                            {
                                open.Enqueue(n);
                            }
                        }
                    }
                    if (!escapable)
                    {
                        continue;
                    }
                    for (int i = 0; i < component.Count; i++)
                    {
                        pockets.Remove(component[i]);
                    }
                    totalPocketsFreed++;
                    ABLog.Dev("Smarter Construction: released a " + component.Count
                        + "-cell pocket with a level link in it; the wall is buildable.");
                }
            }
            catch (Exception e)
            {
                broken = true;
                scopeMap = null;
                scopePawn = null;
                Log.WarningOnce(ABLog.Tag + " Smarter Construction enclosure bridge threw and"
                    + " has stood down for this session; colonists may refuse to build walls on"
                    + " small levels again: " + e.Message, 0x2B10E2);
            }
        }

        // ---------------------------------------------------------------------------------
        // Seam 2: the ranking distance
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Drop-in for <c>IntVec3.op_Subtraction</c> inside the construction target ranking.
        ///
        /// The caller does exactly one thing with the result - asks it for
        /// `LengthHorizontalSquared` - so only the MAGNITUDE has to be right, and returning a
        /// vector laid along x whose length is the walk gives their untouched arithmetic the
        /// number it should have had. Vanilla's real delta outside a scope, on a flat map, and
        /// for any pair on one level, so the substitution is only ever a correction.
        ///
        /// ⚠ The returned vector's COMPONENTS are meaningless when it is corrected. Nothing in
        /// the rewritten method reads them; if a future Smarter Construction starts using the
        /// delta's direction, this seam has to change shape rather than be extended.
        ///
        /// Public because a transpiler's replacement target has to be callable from the
        /// rewritten method; nothing in this assembly should call it directly.
        /// </summary>
        public static IntVec3 BandDelta(IntVec3 a, IntVec3 b)
        {
            IntVec3 raw = a - b;
            Map map = scopeMap;
            if (map == null)
            {
                return raw;
            }
            long key = Key(a, b);
            if (trips.TryGetValue(key, out int cached))
            {
                return cached < 0 ? raw : new IntVec3(cached, 0, 0);
            }
            int answer = -1;
            try
            {
                if (ABBandDistance.TryCrossLevel(map, scopePawn, a, b, out float walk))
                {
                    answer = Mathf.Max(0, Mathf.RoundToInt(walk));
                }
            }
            catch (Exception e)
            {
                broken = true;
                scopeMap = null;
                scopePawn = null;
                Log.WarningOnce(ABLog.Tag + " Smarter Construction ranking bridge threw and has"
                    + " stood down for this session; construction targets will be ranked in"
                    + " straight lines again: " + e.Message, 0x2B10E3);
                return raw;
            }
            trips[key] = answer;
            if (answer < 0)
            {
                return raw;
            }
            totalRetargets++;
            return new IntVec3(answer, 0, 0);
        }

        private static long Key(IntVec3 a, IntVec3 b)
        {
            return ((long)(ushort)a.x << 48) | ((long)(ushort)a.z << 32)
                | ((long)(ushort)b.x << 16) | (ushort)b.z;
        }

        internal static List<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> input,
            string where)
        {
            List<CodeInstruction> code = new List<CodeInstruction>(input);
            int swapped = 0;
            for (int i = 0; i < code.Count; i++)
            {
                CodeInstruction ci = code[i];
                if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt)
                    && (ci.operand as MethodInfo) == Subtraction)
                {
                    ci.operand = BandDeltaMethod;
                    swapped++;
                }
            }
            if (swapped == 0)
            {
                Log.WarningOnce(ABLog.Tag + " Smarter Construction bridge found no distance"
                    + " arithmetic to correct in " + where + "; colonists may finish every"
                    + " frame on their own level before starting one on another.", 0x2B10E4);
            }
            else
            {
                ABLog.Dev("Smarter Construction bridge rewrote " + swapped
                    + " distance call(s) in " + where + ".");
            }
            return code;
        }

        // ---------------------------------------------------------------------------------
        // Seam 3: the stuck detector
        // ---------------------------------------------------------------------------------

        /// <summary>True while our own transit system is deliberately holding this pawn still.
        /// Used to answer the construction stuck-detector, which measures "has not moved" and
        /// on this map would occasionally read a staircase clip as a wedged pawn.</summary>
        internal static bool HeldByTransit(Pawn pawn)
        {
            try
            {
                return ABWormholePather.HasPending(pawn);
            }
            catch
            {
                // A diagnostic must never be the thing that throws.
                return false;
            }
        }
    }

    /// <summary>
    /// Parks the map for the enclosure check. The pocket postfix below needs a map and neither
    /// of its own parameters carries one, so the bracket is opened here, at the one public
    /// entry point that does.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_SmarterConstruction_ABEncloseScope
    {
        private static MethodBase TargetMethod()
        {
            return SmarterConstructionCompat.WouldEncloseThingsMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null
                && SmarterConstructionCompat.ClosedRegionMethod() != null;
        }

        private static void Prefix(Thing __0)
        {
            SmarterConstructionCompat.PushFor(__0);
        }

        private static void Finalizer()
        {
            SmarterConstructionCompat.Pop();
        }
    }

    /// <summary>
    /// The same bracket for the other public entry into the enclosure fill: the "walk to a
    /// safe spot before you place the last block" search. Without it that search would still
    /// treat a whole level as a sealed pocket and steer the pawn oddly, even once the refusal
    /// above is fixed.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_SmarterConstruction_ABSafeSpotScope
    {
        private static MethodBase TargetMethod()
        {
            return SmarterConstructionCompat.FindSafeSpotsMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null
                && SmarterConstructionCompat.ClosedRegionMethod() != null;
        }

        private static void Prefix(Thing __0)
        {
            SmarterConstructionCompat.PushFor(__0);
        }

        private static void Finalizer()
        {
            SmarterConstructionCompat.Pop();
        }
    }

    /// <summary>
    /// SEAM 1. Drops the pockets that have a way out of them, so a level with a staircase on
    /// it stops reading as a sealed box and walls can be built there.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_SmarterConstruction_ABPocketHasExit
    {
        private static MethodBase TargetMethod()
        {
            return SmarterConstructionCompat.ClosedRegionMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null
                && SmarterConstructionCompat.WouldEncloseThingsMethod() != null;
        }

        /// <summary>The first parameter is one of Smarter Construction's own interfaces and is
        /// deliberately not named here; the result and the parked map are all this needs.</summary>
        private static void Postfix(HashSet<IntVec3> __result)
        {
            SmarterConstructionCompat.PruneEscapablePockets(__result);
        }
    }

    /// <summary>
    /// SEAM 2, the bracket: opens a measurement scope around the construction target search so
    /// the projection below has a map and a pawn to measure with.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_SmarterConstruction_ABRankingScope
    {
        private static MethodBase TargetMethod()
        {
            return SmarterConstructionCompat.ClosestCustomMethod();
        }

        private static bool Prepare()
        {
            if (TargetMethod() == null || !SmarterConstructionCompat.CanRewrite)
            {
                return false;
            }
            foreach (MethodBase unused in SmarterConstructionCompat.DistanceLambdaMethods())
            {
                return true; // at least one projection to correct, so the scope is worth opening
            }
            return false;
        }

        /// <summary>`__1` is the map and `__4` the traverse parms, whose `pawn` is the searcher.
        /// Positional injection because the target is a third-party method whose parameter
        /// names are not part of any promise it makes.</summary>
        private static void Prefix(Map __1, TraverseParms __4)
        {
            SmarterConstructionCompat.Push(__1, __4.pawn);
        }

        private static void Finalizer()
        {
            SmarterConstructionCompat.Pop();
        }
    }

    /// <summary>
    /// SEAM 2, the substitution: corrects the ranking distance inside the LINQ projection, so
    /// a frame one level up is scored by the walk to it rather than by the whole Slot between
    /// the two levels.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_SmarterConstruction_ABRankingDistance
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            return SmarterConstructionCompat.DistanceLambdaMethods();
        }

        private static bool Prepare()
        {
            if (!SmarterConstructionCompat.CanRewrite
                || SmarterConstructionCompat.ClosestCustomMethod() == null)
            {
                return false;
            }
            foreach (MethodBase unused in SmarterConstructionCompat.DistanceLambdaMethods())
            {
                return true;
            }
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            return SmarterConstructionCompat.Rewrite(instructions,
                "ClosestThing_Global_Reachable_Custom projection ("
                + (__originalMethod != null ? __originalMethod.Name : "?") + ")");
        }
    }

    /// <summary>
    /// SEAM 3. A pawn our transit system is holding on a link mouth has not moved for a
    /// reason, and failing its construction job for it turns a staircase into a dropped job.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_SmarterConstruction_ABStuckDuringTransit
    {
        private static MethodBase TargetMethod()
        {
            return SmarterConstructionCompat.IsPawnStuckMethod();
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static void Postfix(Pawn __0, ref bool __result)
        {
            if (!__result || !SmarterConstructionCompat.HeldByTransit(__0))
            {
                return;
            }
            __result = false;
            SmarterConstructionCompat.totalStuckSuppressed++;
            ABLog.Dev("Smarter Construction: suppressed a stuck verdict for "
                + (__0 != null ? __0.LabelShortCap : "?") + ", who is mid-transit.");
        }
    }
}
