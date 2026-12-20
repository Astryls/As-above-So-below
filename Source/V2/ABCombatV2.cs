using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// V2 cross-level combat, verb side.
    ///
    /// This is the ONE system that does not come free from the banded design, and it is
    /// worth being clear about why. Hauling, needs, work, prisoners and trade are GRAPH
    /// problems: the wormhole RegionLink makes connectivity correct and vanilla's
    /// reachability does the rest. Combat is a GEOMETRY problem - GenSight and weapon range
    /// are computed in flat 2D cell space, and the band layout fakes vertical adjacency
    /// using DISTANCE. To vanilla, a pawn one level up is literally one Slot north, behind
    /// an impassable gutter: out of range, no line of sight.
    ///
    /// The geometry itself now lives in <see cref="ABShaft"/> - one solver, one set of
    /// rules, one cache. This file is the VERB BRIDGE: it decides which rule a given verb
    /// plays by (balcony or map coordinates), feeds the solver a verb's real range and
    /// minimum range, and then repairs the four things vanilla derives from the target's
    /// real cell: the shot line, the accuracy roll, which way the pawn faces, and where the
    /// projectile starts.
    ///
    /// ⚠ EVERY ONE OF THOSE FOUR IS THE SAME BUG WEARING A DIFFERENT HAT. A cross-band
    /// target's real cell is a whole Slot away, so anything that measures or aims at it
    /// produces a number that is off by exactly one band. There is no fifth symptom class;
    /// if a new one appears, it is a fifth consumer of the raw cell that has not been found
    /// yet. Look for a raw subtraction, not for a new mechanism.
    /// </summary>
    public static class ABCombatV2
    {
        public static bool Enabled => ABGuard.On(ABGuard.Combat);

        /// <summary>Translate a cell from its own band into <paramref name="toBand"/>,
        /// preserving the in-band position. Bands are aligned 1:1, so this is what makes
        /// "directly above" meaningful.</summary>
        public static IntVec3 ToBand(ABBandMap bands, IntVec3 c, int toBand)
        {
            return bands.Translate(c, toBand);
        }

        /// <summary>
        /// Force a cell onto <paramref name="band"/>'s playable rows.
        ///
        /// ONE copy, used by both scatter paths, because they are the same transform and
        /// §14 has the receipt for what happens otherwise (THREE COPIES OF ONE TRANSFORM, TWO
        /// RIGHT). Translate first so the in-band offset is preserved when the scatter merely
        /// crossed the seam; clamp second for a scatter big enough to overshoot the band.
        /// </summary>
        public static IntVec3 ClampIntoBand(Map map, ABBandMap bands, IntVec3 cell, int band)
        {
            IntVec3 moved = bands.Translate(cell, band);
            CellRect rect = bands.RectOfBand(band);
            moved = new IntVec3(Mathf.Clamp(moved.x, rect.minX, rect.maxX), 0,
                Mathf.Clamp(moved.z, rect.minZ, rect.maxZ));
            return moved.InBounds(map) ? moved : cell;
        }

        /// <summary>
        /// THE verb-aware entry point. Everything that wants to know whether a verb can
        /// reach across bands calls this and nothing else - the patch below, target
        /// acquisition, the player's float menu, the targeter, and the renderer.
        ///
        /// Returning the whole <see cref="ABShotSolution"/> rather than a bool is what lets
        /// the renderer draw the tracer through the right opening instead of guessing.
        /// </summary>
        public static bool TrySolve(Verb verb, IntVec3 root, LocalTargetInfo targ,
            out ABShotSolution sol, bool ignoreRange = false)
        {
            return TrySolve(verb, root, targ, out sol, out IntVec3 _, out IntVec3 _,
                ignoreRange);
        }

        /// <summary>
        /// As above, and also hands back the two cells the solution was found BETWEEN: the
        /// shooter-side cell it fires from (its own, or a lean-out cell) and the target-side
        /// cell it hits (the target's own, or one it leans out to). Those are the two ends of
        /// the ShootLine vanilla would have returned, and the shoot-line patch returns them.
        /// </summary>
        public static bool TrySolve(Verb verb, IntVec3 root, LocalTargetInfo targ,
            out ABShotSolution sol, out IntVec3 source, out IntVec3 dest,
            bool ignoreRange = false)
        {
            sol = default(ABShotSolution);
            source = root;
            dest = targ.Cell;
            if (!OwnsPair(verb, root, targ))
            {
                return false;
            }
            Thing caster = verb.caster;
            // ⚠ ignoreRange IS NOT DECORATION. Some callers ask this method purely as a line
            // of sight test ("could I hit it from over there, range aside"), and answering
            // with a range verdict makes those callers wrong in a way that only shows up as
            // pawns refusing to reposition. Range is handled by passing the solver limits it
            // cannot fail rather than by a second code path.
            float range = ignoreRange ? float.MaxValue : verb.EffectiveRange;
            float minRange = ignoreRange ? 0f : verb.verbProps.EffectiveMinRange(targ, caster);
            return SolveWithLeaning(verb, root, targ, range, minRange, out sol, out source,
                out dest);
        }

        /// <summary>Explicit limits, for target acquisition, whose caller has already folded
        /// the scan's own min/max distance into the verb's. Same enumeration, same answer
        /// as the shot the pawn will then take.</summary>
        public static bool TrySolveWithin(Verb verb, IntVec3 root, LocalTargetInfo targ,
            float range, float minRange, out ABShotSolution sol)
        {
            return TrySolveWithin(verb, root, targ, range, minRange, out sol, out IntVec3 _,
                out IntVec3 _);
        }

        /// <summary>As above, with the two ends of the line (see the 7-argument
        /// TrySolve), for callers that walk it: acquisition's smoke test.</summary>
        public static bool TrySolveWithin(Verb verb, IntVec3 root, LocalTargetInfo targ,
            float range, float minRange, out ABShotSolution sol, out IntVec3 source,
            out IntVec3 dest)
        {
            sol = default(ABShotSolution);
            source = root;
            dest = targ.Cell;
            if (!OwnsPair(verb, root, targ))
            {
                return false;
            }
            return SolveWithLeaning(verb, root, targ, range, minRange, out sol, out source,
                out dest);
        }

        [ThreadStatic]
        private static List<IntVec3> tmpSources;

        [ThreadStatic]
        private static List<IntVec3> tmpLean;

        [ThreadStatic]
        private static List<IntVec3> tmpDests;

        // Observe-only, for `AB2: combat report`: cross-band shoot lines (validations and
        // casts alike) that resolved through a lean-out cell at either end. Counted in the
        // shoot-line patch only, so probes, overlays and report re-solves do not inflate it.
        // If this stays zero through a firefight at a battlement, the enumeration is not
        // being reached.
        public static int leanSolves;

        /// <summary>
        /// VANILLA'S SHOOT-LINE ENUMERATION, CARRIED ACROSS LEVELS.
        ///
        /// <c>Verb.TryFindShootLineFromTo</c> never asks "can I see it from here" once. It asks
        /// it for every cell the shooter could fire FROM (a pawn: its own cell, then the cells
        /// <c>ShootLeanUtility.LeanShootingSourcesFromTo</c> says it can lean out to; anything
        /// else: every cell it occupies) against every cell the target can be hit AT
        /// (<c>ShootLeanUtility.CalcShootableCellsOf</c>: a pawn's own cell and the cells IT
        /// leans out to; a building's every occupied cell). Range is tested ONCE, from where
        /// the shooter actually stands, to the nearest cell of the target.
        ///
        /// ⚠⚠ THE CROSS-BAND BRIDGE USED TO ASK FROM THE ROOT ALONE, AND THAT WAS A SHIPPED
        /// BUG (card #849): "pawns upstairs can no longer lean out to fire". A pawn beside a
        /// wall end or a battlement gap at the edge of a level could not shoot through the
        /// edge, and could not be shot back either, because the one cell it stood in had no
        /// sight of the opening and nothing ever tried the cell beside it. The same bridge on a
        /// single level would have been vanilla, so the regression was purely "we replaced
        /// the method and forgot half of it".
        ///
        /// Every lean angle is taken against the OTHER party's position carried onto the
        /// asking party's level: the raw vector points a whole Slot north or south, and
        /// LeanShootingSourcesFromTo would lean every pawn toward the seam.
        ///
        /// Each (source, dest) pair is handed to <see cref="ABShaft"/> with limits it cannot
        /// fail, i.e. as a pure line-of-sight question, so range is charged once and from the
        /// root - vanilla's shape exactly. The root/own-cell pair is tried first, so the common
        /// case costs what it always did and the lean cells are only paid for on a failure.
        /// </summary>
        private static bool SolveWithLeaning(Verb verb, IntVec3 root, LocalTargetInfo targ,
            float range, float minRange, out ABShotSolution sol, out IntVec3 source,
            out IntVec3 dest)
        {
            sol = default(ABShotSolution);
            source = root;
            dest = targ.Cell;
            Thing caster = verb.caster;
            Map map = caster.Map;
            ABBandMap bands = ABBands.CompOf(map);
            if (ABShaft.IsOverheadFire(verb))
            {
                // Vanilla's requireLineOfSight=false branch: range, and nothing else. Leaning
                // is a line-of-sight idea and a shell has none.
                return ABShaft.TrySolve(map, root, targ.Cell, range, minRange, true, out sol);
            }
            if (!root.InBounds(map) || !targ.Cell.InBounds(map) || bands.InGutter(root)
                || bands.InGutter(targ.Cell))
            {
                return false;
            }
            int rootBand = bands.BandOf(root);
            int targBand = bands.BandOf(targ.Cell);

            // RANGE, ONCE, FROM THE ROOT - vanilla's OutOfRange, which measures to the
            // nearest cell of the target's footprint rather than to its Position.
            CellRect rect = targ.HasThing ? targ.Thing.OccupiedRect()
                : CellRect.SingleCell(targ.Cell);
            IntVec3 nearest = rect.ClosestCellTo(bands.Translate(root, targBand));
            float dist = ABShaft.CrossBandDistance(bands, root, nearest);
            if (dist > range || dist < minRange)
            {
                return false;
            }

            if (tmpSources == null)
            {
                tmpSources = new List<IntVec3>();
                tmpLean = new List<IntVec3>();
                tmpDests = new List<IntVec3>();
            }
            List<IntVec3> sources = tmpSources;
            sources.Clear();
            if (caster is Pawn)
            {
                sources.Add(root);
                LeanCells(root, bands.Translate(nearest, rootBand), map, tmpLean);
                for (int i = 0; i < tmpLean.Count; i++)
                {
                    IntVec3 c = tmpLean[i];
                    if (c != root && OnBand(map, bands, c, rootBand) && !sources.Contains(c))
                    {
                        sources.Add(c);
                    }
                }
            }
            else
            {
                foreach (IntVec3 c in caster.OccupiedRect())
                {
                    if (OnBand(map, bands, c, rootBand))
                    {
                        sources.Add(c);
                    }
                }
                if (sources.Count == 0)
                {
                    sources.Add(root);
                }
            }

            bool mustOpen = verb.verbProps.mustCastOnOpenGround;
            for (int s = 0; s < sources.Count; s++)
            {
                IntVec3 src = sources[s];
                FillShootableCells(map, bands, targ, bands.Translate(src, targBand), targBand,
                    tmpDests);
                for (int d = 0; d < tmpDests.Count; d++)
                {
                    IntVec3 dst = tmpDests[d];
                    // Vanilla's CanHitCellFromCellIgnoringRange guard, verbatim.
                    if (mustOpen && (!dst.Standable(map)
                            || map.thingGrid.CellContains(dst, ThingCategory.Pawn)))
                    {
                        continue;
                    }
                    if (ABShaft.TrySolve(map, src, dst, float.MaxValue, 0f, false,
                            out ABShotSolution found))
                    {
                        found.distance = dist;
                        sol = found;
                        source = src;
                        dest = dst;
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// <c>ShootLeanUtility.CalcShootableCellsOf</c> in band-local terms: where the target
        /// can be hit AT, as seen from <paramref name="shooterHere"/> (the source cell carried
        /// onto the target's level). The target's own cell goes first, so a clean shot parks
        /// the opening over the target rather than over a cell beside it.
        /// </summary>
        private static void FillShootableCells(Map map, ABBandMap bands, LocalTargetInfo targ,
            IntVec3 shooterHere, int targBand, List<IntVec3> outCells)
        {
            outCells.Clear();
            Thing t = targ.Thing;
            if (t == null)
            {
                outCells.Add(targ.Cell);
                return;
            }
            if (t is Pawn)
            {
                LeanCells(t.Position, shooterHere, map, tmpLean);
                // Vanilla lists the lean cells before the pawn's own. Which one passes first
                // changes nothing about WHETHER the pawn is hittable, only which opening is
                // parked for the render - so the own cell leads.
                int own = tmpLean.IndexOf(t.Position);
                if (own > 0)
                {
                    outCells.Add(t.Position);
                }
                for (int i = 0; i < tmpLean.Count; i++)
                {
                    IntVec3 c = tmpLean[i];
                    if ((own > 0 && i == own) || !OnBand(map, bands, c, targBand))
                    {
                        continue;
                    }
                    outCells.Add(c);
                }
                return;
            }
            outCells.Add(t.Position);
            if (t.def.size.x == 1 && t.def.size.z == 1)
            {
                return;
            }
            foreach (IntVec3 c in t.OccupiedRect())
            {
                if (c != t.Position && OnBand(map, bands, c, targBand))
                {
                    outCells.Add(c);
                }
            }
        }

        private static bool OnBand(Map map, ABBandMap bands, IntVec3 c, int band)
        {
            return c.InBounds(map) && bands.BandOf(c) == band && !bands.InGutter(c);
        }

        [ThreadStatic]
        private static List<IntVec3> tmpLeanQuadrant;

        private static readonly IntVec3[] Quadrants =
        {
            new IntVec3(5, 0, 5), new IntVec3(5, 0, -5), new IntVec3(-5, 0, -5),
            new IntVec3(-5, 0, 5)
        };

        /// <summary>
        /// <c>ShootLeanUtility.LeanShootingSourcesFromTo</c>, with one case vanilla never
        /// meets: the other party carried onto this level lands ON this cell (one stands
        /// directly above the other). Vanilla takes the bearing from <c>AngleFlat</c>, which
        /// answers 0 for a zero vector, so only the north- and east-facing leans would ever be
        /// offered - and that pair is exactly the one the solver cannot take from the root (a
        /// shared column has no opening), so a lean is the ONLY way the shot exists and it
        /// would work in two directions out of four. With no bearing, every lean is offered:
        /// the union of the four diagonal bearings, each of which opens two of vanilla's four
        /// lean triggers. Also used by the Large Pawns bridge.
        /// </summary>
        internal static void LeanCells(IntVec3 at, IntVec3 toward, Map map,
            List<IntVec3> outCells)
        {
            if (toward != at)
            {
                ShootLeanUtility.LeanShootingSourcesFromTo(at, toward, map, outCells);
                return;
            }
            outCells.Clear();
            if (tmpLeanQuadrant == null)
            {
                tmpLeanQuadrant = new List<IntVec3>();
            }
            for (int q = 0; q < Quadrants.Length; q++)
            {
                ShootLeanUtility.LeanShootingSourcesFromTo(at, at + Quadrants[q], map,
                    tmpLeanQuadrant);
                for (int i = 0; i < tmpLeanQuadrant.Count; i++)
                {
                    if (!outCells.Contains(tmpLeanQuadrant[i]))
                    {
                        outCells.Add(tmpLeanQuadrant[i]);
                    }
                }
            }
        }

        /// <summary>
        /// Is this (verb, root, target) triple a cross-band shot that THIS MOD is responsible
        /// for adjudicating? True means vanilla's answer must not be consulted at all -
        /// neither to permit nor to deny.
        ///
        /// ⚠⚠ THIS EXISTS BECAUSE "DECLINE TO HELP" IS NOT "DENY", AND THE DIFFERENCE WAS A
        /// SHIPPED BUG. §32d already records the rule for the pathing scope - EVERY EARLY
        /// RETURN IS "PERMIT" - and combat has exactly the same shape. When the solver said no
        /// the old prefix returned true and let vanilla decide, and vanilla decides on RAW
        /// distance: TryFindShootLineFromTo returns a shoot line for any verb with
        /// requireLineOfSight=false purely on range, and one Slot is comfortably inside mortar
        /// range. So a mortar could shell the basement through solid rock at 256 cells, with
        /// no opening, forever, and the log was clean because nothing threw.
        ///
        /// It cuts the other way too: two bands apart on a 254-cell layout is 512 cells, which
        /// is BEYOND mortar range, so vanilla would also have refused shots the map-coordinate
        /// rule should allow. One raw distance, two opposite errors - §1's anisotropy warning
        /// in its purest form.
        /// </summary>
        public static bool OwnsPair(Verb verb, IntVec3 root, LocalTargetInfo targ)
        {
            if (!Enabled || verb == null || verb.verbProps == null)
            {
                return false;
            }
            Thing caster = verb.caster;
            if (caster == null || !caster.Spawned)
            {
                return false;
            }
            // No reaching between levels with a knife. Also catches point-blank verbs, whose
            // shoot line vanilla resolves with CanReachImmediate - a question about walking,
            // which across bands is the router's business and not ours.
            if (verb.verbProps.IsMeleeAttack || verb.EffectiveRange <= 1.42f)
            {
                return false;
            }
            if (!targ.IsValid)
            {
                return false;
            }
            if (targ.HasThing && targ.Thing.Map != caster.Map)
            {
                return false; // genuinely another map; not our problem
            }
            ABBandMap bands = ABBands.CompOf(caster.Map);
            if (bands == null || !bands.Banded)
            {
                return false;
            }
            return bands.BandOf(root) != bands.BandOf(targ.Cell);
        }
    }

    /// <summary>
    /// Range and line of sight, at the single choke point both flow through.
    /// <c>Verb.CanHitTargetFrom</c> is four guard clauses and then a call to this, so one
    /// prefix covers targeting validation, AI target selection and the actual cast.
    ///
    /// ⚠ AND IT MUST BE A PREFIX THAT RETURNS TRUE, NOT A POSTFIX. Vanilla's body reaches
    /// <c>OutOfRange</c> before it ever considers line of sight, and one Slot is outside
    /// every weapon's range, so by postfix time the answer is already a hard false with no
    /// shoot line to repair.
    /// </summary>
    [HarmonyPatch(typeof(Verb), nameof(Verb.TryFindShootLineFromTo))]
    public static class Patch_Verb_ABCrossBandShootLine
    {
        private static bool Prefix(Verb __instance, IntVec3 root, LocalTargetInfo targ,
            ref ShootLine resultingLine, ref bool __result, bool ignoreRange)
        {
            try
            {
                if (!ABBands.Banded(__instance?.caster?.Map))
                {
                    return true;
                }
                if (ABCombatV2.TrySolve(__instance, root, targ, out ABShotSolution sol,
                        out IntVec3 source, out IntVec3 dest, ignoreRange))
                {
                    // ⚠ GATED AT THE CALLER (§66b). ABV2Debug.Combat checks the toggle, but
                    // the string CONCATENATION in its argument list runs first regardless -
                    // and this line sits on the stance recheck (every tick per aiming pawn)
                    // and the targeter (every frame). Ungated, it is pure GC garbage.
                    if (ABV2Debug.LogCombat)
                    {
                        ABV2Debug.Combat("shootline OK " + __instance.caster.LabelShortCap
                            + " " + root + " -> " + targ.Cell + " via "
                            + (sol.overhead ? "overhead fire" : "opening " + sol.opening)
                            + " dist " + sol.distance.ToString("0.0"));
                    }
                    // Park the answer for Projectile.Launch, which is handed only an origin
                    // vector and would otherwise have to solve the geometry a second time.
                    ABCombatRelay.RecordSolution(__instance.caster, targ.Cell, sol);
                    // The ends the solution was found between, as vanilla returns them: a
                    // lean-out cell as the Source, a target's lean-out cell as the Dest.
                    resultingLine = new ShootLine(source, dest);
                    // Leaning only: a turret's other cells or a building's other cells are
                    // vanilla's footprint enumeration, not a lean, and would make the counter
                    // read non-zero at a battlement for the wrong reason.
                    if ((source != root && __instance.caster is Pawn)
                        || (dest != targ.Cell && targ.Thing is Pawn))
                    {
                        ABCombatV2.leanSolves++;
                    }
                    __result = true;
                    return false;
                }
                // No solution, but the pair IS ours: DENY. See OwnsPair's banner - handing a
                // cross-band pair back to vanilla lets raw distance decide, which is both
                // more permissive and less permissive than the band rules, in different
                // places.
                if (ABCombatV2.OwnsPair(__instance, root, targ))
                {
                    // Same §66b gate as the OK branch: this one fires every recheck tick for
                    // as long as a cross-band pair stays unsolvable.
                    if (ABV2Debug.LogCombat)
                    {
                        ABV2Debug.Combat("shootline DENIED " + __instance.caster.LabelShortCap
                            + " " + root + " -> " + targ.Cell + " (no opening in range)");
                    }
                    resultingLine = new ShootLine(root, targ.Cell);
                    __result = false;
                    return false;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band shoot line");
            }
            return true;
        }
    }

    /// <summary>
    /// Where the shooter LOOKS.
    ///
    /// Facing is derived from the target's real cell, which for a cross-band target is a
    /// whole Slot away in +z or -z. The pawn therefore snaps to face straight north or
    /// south regardless of where the target actually is relative to the opening - the
    /// "shoots straight down" report. Facing the target TRANSLATED into the shooter's own
    /// band gives the true horizontal bearing, so the pawn turns toward the hole it is
    /// firing through.
    /// </summary>
    [HarmonyPatch(typeof(Pawn_RotationTracker), nameof(Pawn_RotationTracker.Face))]
    public static class Patch_RotationTracker_ABCrossBandFacing
    {
        /// <summary>Patches Face(Vector3), NOT FaceTarget.
        ///
        /// FaceTarget was the wrong hook: while a pawn is AIMING, UpdateRotation reads
        /// stance_Busy.focusTarg directly and calls Face(thing.DrawPos) - FaceTarget is
        /// never involved. That is why the body still snapped due south when shooting across
        /// bands. Face is the common bottleneck for every rotation path, so localizing here
        /// covers aiming, jobs and drafted orders alike.</summary>
        private static readonly AccessTools.FieldRef<Pawn_RotationTracker, Pawn> PawnRef =
            AccessTools.FieldRefAccess<Pawn_RotationTracker, Pawn>("pawn");

        private static void Prefix(Pawn_RotationTracker __instance, ref Vector3 p)
        {
            try
            {
                Pawn pawn = PawnRef(__instance);
                if (pawn == null || !pawn.Spawned)
                {
                    return;
                }
                if (ABCombatGeometry.TryLocalize(pawn, p, out Vector3 local))
                {
                    p = local;
                }
            }
            catch
            {
                // Facing is cosmetic; never let it break the rotation tracker.
            }
        }
    }

    /// <summary>Cell-based facing takes the same treatment: UpdateRotation calls FaceCell
    /// when the focus target is a bare cell rather than a thing.</summary>
    [HarmonyPatch(typeof(Pawn_RotationTracker), nameof(Pawn_RotationTracker.FaceCell))]
    public static class Patch_RotationTracker_ABCrossBandFaceCell
    {
        private static readonly AccessTools.FieldRef<Pawn_RotationTracker, Pawn> PawnRef =
            AccessTools.FieldRefAccess<Pawn_RotationTracker, Pawn>("pawn");

        private static void Prefix(Pawn_RotationTracker __instance, ref IntVec3 c)
        {
            try
            {
                Pawn pawn = PawnRef(__instance);
                if (pawn == null || !pawn.Spawned)
                {
                    return;
                }
                if (ABCombatGeometry.TryLocalize(pawn, c, out IntVec3 local))
                {
                    c = local;
                }
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Projectile origin. Without this the bullet is launched from the shooter's real
    /// position and has to physically cross a whole band - the gutter plus every
    /// intervening level - which both looks absurd and takes seconds to arrive.
    ///
    /// Because bands are aligned 1:1, translating the ORIGIN into the target's band puts
    /// the muzzle at the equivalent spot directly above or below, and the projectile then
    /// travels the short real horizontal distance. V1 needed a whole file
    /// (CrossGapProjectiles) to hand projectiles between two Maps; here it is one vector.
    ///
    /// ⚠ THE PROJECTILE THEREFORE LIVES ENTIRELY IN THE TARGET'S BAND, which is what makes
    /// the render relay necessary rather than optional: from the SHOOTER's band there is
    /// nothing to see. See ABCombatRelay.
    /// </summary>
    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Launch), new Type[]
    {
        typeof(Thing), typeof(Vector3), typeof(LocalTargetInfo), typeof(LocalTargetInfo),
        typeof(ProjectileHitFlags), typeof(bool), typeof(Thing), typeof(ThingDef)
    })]
    public static class Patch_Projectile_ABCrossBandOrigin
    {
        private static readonly AccessTools.FieldRef<Projectile, Vector3> OriginRef =
            AccessTools.FieldRefAccess<Projectile, Vector3>("origin");

        private static readonly AccessTools.FieldRef<Projectile, Vector3> DestinationRef =
            AccessTools.FieldRefAccess<Projectile, Vector3>("destination");

        private static readonly AccessTools.FieldRef<Projectile, int> TicksToImpactRef =
            AccessTools.FieldRefAccess<Projectile, int>("ticksToImpact");

        private static void Prefix(Projectile __instance, Thing launcher, ref Vector3 origin,
            LocalTargetInfo usedTarget, out string __state)
        {
            __state = "vanilla";
            try
            {
                if (launcher == null || !launcher.Spawned || !usedTarget.IsValid)
                {
                    return;
                }
                Map map = launcher.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !ABCombatV2.Enabled)
                {
                    return;
                }
                IntVec3 originCell = origin.ToIntVec3();
                int bandFrom = bands.BandOf(originCell);
                int bandTo = bands.BandOf(usedTarget.Cell);
                if (bandFrom == bandTo)
                {
                    __state = "same-band";
                    return;
                }
                Vector3 before = origin;
                // ⚠ THE ROUND COMES OUT OF THE OPENING, NOT OUT OF THE SHOOTER'S COLUMN.
                // Under the old shaft rule those were the same cell by definition, so
                // translating the shooter's own column was right by accident. Under the
                // balcony rule the chosen opening can be metres away, and the shooter's
                // column in the target's band is frequently solid rock or a wall - so the
                // muzzle flash appeared inside a wall and the round set off from there.
                ABCombatRelay.TryTakeSolution(usedTarget.Cell, bandFrom, bandTo,
                    out ABShotSolution sol);
                // ⚠⚠ y IS ZEROED, NOT PRESERVED, AND THE ZERO IS A MEASURED FIX (§41l).
                // StartingTicksToImpact divides the FULL 3D magnitude of (origin -
                // destination) by the def speed, and a caster's DrawPos.y is ~8.45 (its
                // altitude layer) while the destination's y is 0. Vanilla same-band shots
                // are 15-25 cells horizontal, so that vertical dead weight adds ~5% flight
                // time - invisible. Our opening-emergence shots fly only the DRIFT
                // horizontally (0.3-3 cells), so the 8.45 DOMINATED: run #404 measured a
                // charge rifle crossing 0.9 horizontal cells in 13 ticks - a round visibly
                // HOVERING at the mouth, reported as "projectiles move slower". The y
                // component is dead weight everywhere else (ExactPosition Yto0()s both ends
                // and re-adds def.Altitude; ExactRotation Yto0()s too), so zeroing it makes
                // flight time equal the horizontal distance the eye actually measures.
                if (sol.valid && !sol.overhead && sol.opening.IsValid)
                {
                    IntVec3 emerge = bands.Translate(sol.opening, bandTo);
                    origin = new Vector3(emerge.x + 0.5f, 0f, emerge.z + 0.5f);
                    __state = "opening " + sol.opening;
                }
                else
                {
                    float within = origin.z - bandFrom * bands.Slot;
                    origin = new Vector3(origin.x, 0f, bandTo * bands.Slot + within);
                    __state = "fallback(no parked solution; shooter's column)";
                }
                // Hand the round to the relay, which owns every cross-band projectile's draw.
                ABCombatRelay.Register(__instance, launcher, bandFrom, bandTo, sol);
                ABV2Debug.Combat("projectile origin " + before + " (band " + bandFrom + ") -> "
                    + origin + " (band " + bandTo + ") target " + usedTarget.Cell);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band projectile origin");
            }
        }

        /// <summary>
        /// THE SPANNING-FLIGHT DETECTOR. A projectile whose origin and destination sit in
        /// different bands is flying through the gutter and every level between - the exact
        /// thing this whole file exists to prevent, and the visible form of "fires straight
        /// down instead of at the target". By the time Launch returns, both private fields
        /// are final, so ANY mechanism that produces a spanning flight - a path we missed, a
        /// mod calling Launch directly, a future vanilla change - names itself here with the
        /// branch the prefix took, instead of costing another run of theorising. §10's rule:
        /// a diagnostic must print the intermediate values, not the verdict.
        /// </summary>
        private static void Postfix(Projectile __instance, string __state)
        {
            try
            {
                if (__instance == null || !__instance.Spawned)
                {
                    return;
                }
                Map map = __instance.Map;
                ABBandMap bands = map != null ? ABBands.CompOf(map) : null;
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                Vector3 o = OriginRef(__instance);
                Vector3 d = DestinationRef(__instance);
                int bandO = bands.BandOf(o.ToIntVec3());
                int bandD = bands.BandOf(d.ToIntVec3());
                // THE KINEMATICS PROBE, for "cross-band projectiles look slower". The flight
                // arithmetic is provably band-local and speed-preserving ON PAPER (Launch
                // computes ticksToImpact AFTER the origin remap, from the remapped pair), so
                // if rounds are genuinely slow in play, some branch is escaping the paper.
                // One line per cross-band launch, gated on the combat log toggle: the
                // measured tiles/tick against the def's own speed convicts or acquits in a
                // single reading. §10: print the intermediate values, not the verdict.
                if (ABV2Debug.LogCombat && __state != null && __state != "vanilla"
                    && __state != "same-band")
                {
                    // ⚠ HORIZONTAL distance, not 3D magnitude. The first version printed the
                    // 3D value and thereby HID the very bug it was built to find: the dead
                    // vertical component inflated dist and tti in the same proportion, so the
                    // ratio looked ~fine while the round crossed 0.9 cells in 13 ticks. The
                    // eye measures horizontal speed; the probe must too.
                    float dist = (o - d).Yto0().magnitude;
                    int tti = TicksToImpactRef(__instance);
                    float actual = tti > 0 ? dist / tti : dist;
                    ABV2Debug.Combat("kinematics " + __instance.def.defName
                        + " horiz " + dist.ToString("0.0") + " tti " + tti
                        + " => " + actual.ToString("0.000") + " tiles/tick vs def "
                        + __instance.def.projectile.SpeedTilesPerTick.ToString("0.000")
                        + " | " + __state);
                }
                if (bandO == bandD)
                {
                    return;
                }
                Log.WarningOnce(ABLog.Tag + " SPANNING PROJECTILE: " + __instance.def.defName
                    + " origin " + o + " (band " + bandO + ") -> destination " + d + " (band "
                    + bandD + "), originPath=" + (__state ?? "unknown")
                    + ". A projectile should never fly between bands; report this line.",
                    __instance.def.shortHash ^ 0x2AB41);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// A MISS MUST STAY ON ITS OWN LEVEL.
    ///
    /// <c>Verb_LaunchProjectile.TryCastShot</c> resolves a failed accuracy roll by calling
    /// <c>ShootLine.ChangeDestToMissWild</c>, which scatters the destination around the
    /// intended cell. On a banded map the scatter is applied to a cell that may be within a
    /// few rows of the band edge, so a wild miss can walk off the top of the level and land
    /// in the GUTTER - the impassable seam that by construction contains nothing and belongs
    /// to no level. The shell then detonates in a strip of dead air the player cannot see.
    ///
    /// Clamping the scattered destination back into the band it started in is the smaller
    /// half of the fix. Recorded band in a prefix rather than recomputed in the postfix
    /// because by then the original destination is gone.
    ///
    /// ⚠⚠ THE BIGGER HALF IS THE SOURCE TRANSLATION IN THE PREFIX, AND IT IS THE ANSWER TO
    /// "projectiles fire straight down/into the ground, especially on rapid-fire weapons".
    /// Vanilla's body does three things with the line: a scatter around Dest, a
    /// CellCanSeeCell(source, dest) check, and - when that fails - a walk along Points()
    /// FROM THE SOURCE that reassigns `dest = item` every step until the first Filled cell.
    /// Our cross-band shoot line spans bands, so:
    ///   * CellCanSeeCell always fails (the sight line crosses the gutter), so the walk
    ///     ALWAYS runs for a cross-band wild miss, and
    ///   * the walk marches through the SHOOTER'S OWN BAND first, so on any map with
    ///     terrain (a Mountainous tile above all) it parks the miss at the first rock or
    ///     wall a few cells from the shooter - which the launch then resolves at the
    ///     shooter's own column. Every wild pellet of a burst appeared to fire into the
    ///     ground at the shooter's feet; rapid-fire weapons wild-miss constantly, which is
    ///     exactly the reported shape.
    /// Translating the SOURCE into the destination's band makes all three steps band-local:
    /// the scatter's Dot rejection regains its intent (it was degenerate against a ±Slot
    /// vector), CellCanSeeCell answers within the target's band, and the blocker walk runs
    /// from the shooter's COLUMN toward the wild point through the terrain the pellet
    /// actually flies over. The Source is never read again after this method - TryCastShot
    /// spawned the projectile from it before the wild branch - so the mutation is contained.
    /// </summary>
    [HarmonyPatch(typeof(ShootLine), nameof(ShootLine.ChangeDestToMissWild))]
    public static class Patch_ShootLine_ABMissStaysInBand
    {
        /// <summary>Prefix-to-postfix carry. <see cref="band"/> is the destination's band
        /// (-1 = not banded, do nothing); <see cref="cross"/> records whether the shoot
        /// line SPANNED bands on entry - the discriminator for the §66c rebind, so a
        /// same-band wild miss can never re-key a concurrent cross-band shooter's parked
        /// solution.</summary>
        public struct MissState
        {
            public int band;

            public bool cross;
        }

        private static void Prefix(ref ShootLine __instance, Map map, out MissState __state)
        {
            __state.band = -1;
            __state.cross = false;
            try
            {
                if (map == null)
                {
                    return; // debug-tool callers pass null, and vanilla then has no blocker walk for us to correct
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands != null && bands.Banded)
                {
                    __state.band = bands.BandOf(__instance.Dest);
                    IntVec3 src = __instance.Source;
                    if (bands.BandOf(src) != __state.band)
                    {
                        __state.cross = true;
                        __instance = new ShootLine(bands.Translate(src, __state.band),
                            __instance.Dest);
                    }
                }
            }
            catch
            {
            }
        }

        private static void Postfix(ref ShootLine __instance, Map map, MissState __state)
        {
            try
            {
                if (__state.band < 0)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                IntVec3 dest = __instance.Dest;
                if (bands.BandOf(dest) != __state.band || bands.InGutter(dest))
                {
                    __instance = new ShootLine(__instance.Source,
                        ABCombatV2.ClampIntoBand(map, bands, dest, __state.band));
                }
                // §66c: the launch will be handed THIS dest, not the intended target cell
                // the solution was parked under. Re-key the pending record to the final
                // wild cell - AFTER the clamp, so the key is the cell Launch will actually
                // present. Cross-band lines only; the relay re-checks tick + band itself.
                if (__state.cross)
                {
                    ABCombatRelay.RebindPendingDest(__state.band, __instance.Dest);
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 wild-miss band clamp");
            }
        }
    }

    /// <summary>
    /// THE SECOND SCATTER PATH, and it is a different method from the first.
    ///
    /// A wild miss (accuracy roll failed) goes through ShootLine.ChangeDestToMissWild; a
    /// FORCED miss - the inherent inaccuracy of a mortar or a rocket - goes through
    /// Verb_LaunchProjectile.GetForcedMissTarget, which offsets currentTarget.Cell by a
    /// RadialPattern entry. Mortar forced-miss radii reach ten cells or more, so a shell aimed
    /// near the top of a band scatters straight over the seam and detonates in the gutter:
    /// impassable dead air that belongs to no level and that the player cannot see.
    ///
    /// ⚠ TWO METHODS, ONE RULE, ONE HELPER. Patching only the wild-miss path (which is what
    /// "a miss" means to a reader) would have left mortars - the weapon class this window is
    /// about - scattering into the seam, and the two paths do not share a line of code.
    /// COUNT THE EMITTERS.
    ///
    /// ⚠ A KNOWN, BOUNDED DEVIATION LIVES NEXT DOOR AND IS DELIBERATELY NOT FIXED.
    /// TryCastShot sizes the forced miss with
    /// <c>VerbUtility.CalculateAdjustedForcedMiss(radius, currentTarget.Cell - caster.Position)</c>,
    /// a RAW offset that measures a Slot across bands - §1's anisotropy trap again. It is left
    /// alone because the function only ever REDUCES the radius, and only below 7 cells: every
    /// mortar has a 29-cell minimum range, which the map-coordinate rule now enforces
    /// horizontally, so no accepted mortar shot can ever be in the reduced band and the patch
    /// would be a no-op. It would bite only a close cross-band shot from a non-overhead
    /// forced-miss weapon (a doomsday rocket through a hole), which scatters slightly wider
    /// than it should. Fixing it needs a latch keyed on nothing reliable, which is a worse
    /// trade than a documented rounding error. Recorded so the next window does not rediscover
    /// it as a bug.
    /// </summary>
    [HarmonyPatch(typeof(Verb_LaunchProjectile), "GetForcedMissTarget")]
    public static class Patch_VerbLaunchProjectile_ABForcedMissStaysInBand
    {
        private static bool Prepare()
        {
            return AccessTools.Method(typeof(Verb_LaunchProjectile), "GetForcedMissTarget")
                != null;
        }

        private static void Postfix(Verb_LaunchProjectile __instance, ref IntVec3 __result)
        {
            try
            {
                Thing caster = __instance?.caster;
                if (caster == null || !caster.Spawned || !__instance.CurrentTarget.IsValid)
                {
                    return;
                }
                Map map = caster.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !ABCombatV2.Enabled)
                {
                    return;
                }
                // The band the shell was AIMED at, which is the one it must land in - not the
                // caster's, because the whole point of the map-coordinate rule is that a
                // mortar can shell another level.
                int band = bands.BandOf(__instance.CurrentTarget.Cell);
                if (bands.BandOf(__result) == band && !bands.InGutter(__result))
                {
                    return;
                }
                IntVec3 before = __result;
                __result = ABCombatV2.ClampIntoBand(map, bands, __result, band);
                ABV2Debug.Combat("forced-miss target " + before + " left band " + band
                    + ", clamped to " + __result);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 forced-miss band clamp");
            }
        }
    }
}
