using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// COMBAT EXTENDED, CROSS-LEVEL: firing through openings under CE's ballistics, plus the
    /// HIGH-GROUND MODEL the user specified - shooters above their target get suppression
    /// resistance and tighter aim; pawns below fire from above get suppressed harder.
    ///
    /// ⚠ WHY THE VANILLA BRIDGE DOES NOTHING UNDER CE. CE replaces the whole layer: verbs
    /// derive from Verb_LaunchProjectileCE with their OWN shot-line method
    /// (TryFindCEShootLineFromTo - virtual, never calls Verb.TryFindShootLineFromTo), their
    /// own accuracy model (ShiftVecReport, not ShotReport), and their own projectile
    /// (ProjectileCE : ThingWithComps - NOT Verse.Projectile - flying a simulated ballistic
    /// arc with real collision checks along its 2D path). Every §41 patch keys on the vanilla
    /// types, so under CE cross-level combat was simply inert: raw distance made every
    /// cross-band pair "out of range" and nobody ever fired.
    ///
    /// ⚠⚠ AND CE'S PROJECTILE MUST NEVER FLY THE RAW PATH. A vanilla projectile is a visual
    /// that impacts at a precomputed destination; a CE round COLLIDES with what it crosses.
    /// Launched raw across bands it would fly a Slot of gutter and foreign terrain,
    /// suppressing and hitting things on levels the shot never touched in fiction. So the
    /// same three-step shape as §41, at CE's seams:
    ///   1. LEGALITY at TryFindCEShootLineFromTo (permit via ABShaft, DENY the rest - the
    ///      §41c rule; CE's own code would otherwise decide on raw range),
    ///   2. AIM SPACE localized (ShiftVecReportFor's shotDist + ShiftTarget's aim vector -
    ///      CE's bearing and ballistic angle both come from these), with the target's
    ///      COVER read on the target's level from where the round enters it (seam 2c),
    ///   3. ORIGIN remapped into the target's band at ProjectileCE.Launch (and RayCast for
    ///      instant weapons), out of the solved opening, so the round flies band-locally
    ///      where the target actually is - collisions, suppression and impact all land on
    ///      the right level. The relay draws it through ceiling holes like any other round
    ///      (it is registered as a Thing; the relay was retyped for exactly this).
    ///
    /// ⚠ EVERY PATCH HERE IS REFLECTION-ONLY AND SHAPE-VALIDATED. No CE type appears in any
    /// signature (project law; also what lets this compile and load without CE installed).
    /// Each Prepare() checks the member exists AND its parameter shape matches before
    /// patching; a future CE rename degrades that one seam to vanilla behaviour and the
    /// combat report says which seam is missing, instead of a red error at startup.
    ///
    /// ⚠ THE HIGH-GROUND NUMBERS (user's spec, constants for now):
    ///   * Suppression is ONE SIGNED RULE: amount x1.5 when the shooter is ABOVE the victim,
    ///     x0.5 when BELOW. That yields both halves of the spec at once - upper pawns resist
    ///     fire from below, lower pawns crumble under plunging fire.
    ///   * Accuracy: shooting DOWN tightens sway and spread to 80%. No bonus shooting up.
    /// </summary>
    public static class ABCECompat
    {
        public const float SuppressionFromAboveMult = 1.5f;

        public const float SuppressionFromBelowMult = 0.5f;

        public const float HighGroundSwayMult = 0.8f;

        public const float HighGroundSpreadMult = 0.8f;

        private static bool resolved;

        private static Type tVerbCE;

        private static Type tProjectileCE;

        private static Type tShiftVecReport;

        internal static FieldInfo fCover;

        internal static FieldInfo fSmoke;

        internal static FieldInfo fSway;

        internal static FieldInfo fSpread;

        internal static FieldInfo fLauncher;

        internal static FieldInfo fShotDist;

        internal static FieldInfo fIntendedTarget;

        internal static FieldInfo fIntendedTargetHeight;

        internal static FieldInfo fMinCollision;

        internal static FieldInfo fIgnoreRoof;

        internal static FieldInfo fShotAngle;

        internal static FieldInfo fShotRotation;

        internal static FieldInfo fShotHeight;

        internal static FieldInfo fShotSpeed;

        internal static PropertyInfo pGravityPerWidth;

        internal static FieldInfo fArmingDelay;

        private static Type tProjectilePropsCE;

        internal static bool suppressionSeamFound;

        /// <summary>Set by the cover-walk transpiler when it found the caster reads it
        /// substitutes. False means seam 2a falls back to stripping cross-level cover.</summary>
        internal static bool coverSeamArmed;

        /// <summary>Set by the instant-shot height transpiler.</summary>
        internal static bool heightSeamArmed;

        /// <summary>Set when seam 3's Prepare finds the 3-argument Launch and every field it
        /// writes.</summary>
        internal static bool launchSeamFound;

        // Observe-only counters for `AB2: combat report`.
        public static int ceShotsSolved;

        public static int ceShotsDenied;

        public static int ceOriginsRemapped;

        public static int ceSuppressionScaled;

        public static int ceHighGroundShots;

        public static int ceTurretOrdersLocalized;

        public static int ceFireArcsLocalized;

        /// <summary>Shots whose solution came from a lean-out cell, either end (pawns only,
        /// like the vanilla counter).</summary>
        public static int ceLeanSolves;

        /// <summary>Reads of the caster's position that the cover walk and the instant-shot
        /// height adjustment took from the round's entry cell on the target's level.</summary>
        public static int ceCoverEyeReads;

        /// <summary>Rounds that came out of the solved opening (the rest used the column rule:
        /// mortars, or a launch with no solution to hand).</summary>
        public static int ceOpeningEmergences;

        /// <summary>Cross-level launches with no parked solution: the round was put on the
        /// target's level at the shooter's column. Non-zero is worth reading the log for.</summary>
        public static int ceLaunchUnsolved;

        public static int ceRayCastsRemapped;

        public static int ceFusesAdjusted;

        /// <summary>Rounds fired DOWN that entered the target's level at the hole in its
        /// ceiling (CE's wall height) instead of at the shooter's gun height.</summary>
        public static int ceCeilingEntries;

        /// <summary>Of those, the ones whose hole was so nearly over the aim point that the
        /// entry was pulled back along the shooter's bearing to keep a real descent.</summary>
        public static int ceCeilingPullbacks;

        public static void ResetCounters()
        {
            ceShotsSolved = 0;
            ceShotsDenied = 0;
            ceOriginsRemapped = 0;
            ceSuppressionScaled = 0;
            ceHighGroundShots = 0;
            ceTurretOrdersLocalized = 0;
            ceFireArcsLocalized = 0;
            ceLeanSolves = 0;
            ceCoverEyeReads = 0;
            ceOpeningEmergences = 0;
            ceLaunchUnsolved = 0;
            ceRayCastsRemapped = 0;
            ceFusesAdjusted = 0;
            ceCeilingEntries = 0;
            ceCeilingPullbacks = 0;
        }

        public static string CounterReport()
        {
            if (!Active)
            {
                return "CE: not loaded";
            }
            return "CE: solved=" + ceShotsSolved + " denied=" + ceShotsDenied
                + " originsRemapped=" + ceOriginsRemapped
                + " suppressionScaled=" + ceSuppressionScaled
                + " highGroundShots=" + ceHighGroundShots
                + " turretOrders=" + ceTurretOrdersLocalized
                + " fireArcs=" + ceFireArcsLocalized
                + " leanSolves=" + ceLeanSolves
                + " coverEyeReads=" + ceCoverEyeReads
                + " openingEmergences=" + ceOpeningEmergences
                + " unsolvedLaunches=" + ceLaunchUnsolved
                + " rayCasts=" + ceRayCastsRemapped
                + " fusesAdjusted=" + ceFusesAdjusted
                + " ceilingEntries=" + ceCeilingEntries
                + " ceilingPullbacks=" + ceCeilingPullbacks
                + (suppressionSeamFound ? "" : " | ⚠ suppression seam MISSING (CE renamed it)")
                + (coverSeamArmed ? "" : " | ⚠ cover walk NOT ARMED (cross-level cover stripped instead)")
                + (heightSeamArmed ? "" : " | ⚠ instant-shot height seam NOT ARMED")
                + (tProjectilePropsCE == null || pGravityPerWidth != null ? ""
                    : " | ⚠ GravityPerWidth NOT FOUND (every remapped round treated as straight)")
                + (mBoundsFor != null ? ""
                    : boundsThrew
                        ? " | ⚠ GetBoundsFor switched off after throwing (ceiling entries ignore the target's box)"
                        : " | ⚠ GetBoundsFor NOT FOUND (ceiling entries ignore the target's box)")
                + (launchSeamFound ? "" : " | ⚠ launch seam MISSING (rounds fly on the shooter's level)");
        }

        public static bool Active
        {
            get
            {
                Resolve();
                return tVerbCE != null;
            }
        }

        internal static Type VerbCE { get { Resolve(); return tVerbCE; } }

        internal static Type ProjectileCE { get { Resolve(); return tProjectileCE; } }

        internal static Type TurretCE { get { Resolve(); return tTurretCE; } }

        internal static Type FireArcCE { get { Resolve(); return tFireArcCE; } }

        private static Type tTurretCE;

        private static Type tFireArcCE;

        private static void Resolve()
        {
            if (resolved)
            {
                return;
            }
            resolved = true;
            tVerbCE = AccessTools.TypeByName("CombatExtended.Verb_LaunchProjectileCE");
            tProjectileCE = AccessTools.TypeByName("CombatExtended.ProjectileCE");
            tShiftVecReport = AccessTools.TypeByName("CombatExtended.ShiftVecReport");
            tTurretCE = AccessTools.TypeByName("CombatExtended.Building_TurretGunCE");
            tFireArcCE = AccessTools.TypeByName("CombatExtended.CompFireArc");
            tProjectilePropsCE = AccessTools.TypeByName("CombatExtended.ProjectilePropertiesCE");
            Type tCEUtility = AccessTools.TypeByName("CombatExtended.CE_Utility");
            if (tCEUtility != null)
            {
                mBoundsFor = AccessTools.Method(tCEUtility, "GetBoundsFor",
                    new[] { typeof(Thing) });
                if (mBoundsFor != null && (!mBoundsFor.IsStatic
                    || mBoundsFor.ReturnType != typeof(Bounds)))
                {
                    mBoundsFor = null;
                }
            }
            if (tShiftVecReport != null)
            {
                fCover = AccessTools.Field(tShiftVecReport, "cover");
                fSmoke = AccessTools.Field(tShiftVecReport, "smokeDensity");
                fSway = AccessTools.Field(tShiftVecReport, "swayDegrees");
                fSpread = AccessTools.Field(tShiftVecReport, "spreadDegrees");
                fShotDist = Typed(AccessTools.Field(tShiftVecReport, "shotDist"), typeof(float));
            }
            if (tProjectileCE != null)
            {
                fLauncher = AccessTools.Field(tProjectileCE, "launcher");
                fIntendedTarget = Typed(AccessTools.Field(tProjectileCE, "intendedTarget"),
                    typeof(LocalTargetInfo));
                fIntendedTargetHeight = Typed(AccessTools.Field(tProjectileCE,
                    "intendedTargetHeight"), typeof(float));
                fMinCollision = Typed(AccessTools.Field(tProjectileCE, "minCollisionDistance"),
                    typeof(float));
                fIgnoreRoof = Typed(AccessTools.Field(tProjectileCE, "ignoreRoof"), typeof(bool));
                fShotAngle = Typed(AccessTools.Field(tProjectileCE, "shotAngle"), typeof(float));
                fShotRotation = Typed(AccessTools.Field(tProjectileCE, "shotRotation"),
                    typeof(float));
                fShotHeight = Typed(AccessTools.Field(tProjectileCE, "shotHeight"), typeof(float));
                fShotSpeed = Typed(AccessTools.Field(tProjectileCE, "shotSpeed"), typeof(float));
                fRoundGravity = Typed(AccessTools.Field(tProjectileCE, "GravityPerWidth"),
                    typeof(float));
            }
            if (tProjectilePropsCE != null)
            {
                fArmingDelay = Typed(AccessTools.Field(tProjectilePropsCE, "armingDelay"),
                    typeof(int));
                pGravityPerWidth = AccessTools.Property(tProjectilePropsCE, "GravityPerWidth");
                if (pGravityPerWidth != null && pGravityPerWidth.PropertyType != typeof(float))
                {
                    pGravityPerWidth = null;
                }
            }
        }

        /// <summary>A field of the expected type, or null: a CE retype degrades the one
        /// seam that reads it instead of throwing an InvalidCast per shot.</summary>
        private static FieldInfo Typed(FieldInfo f, Type expected)
        {
            return f != null && f.FieldType == expected ? f : null;
        }

        /// <summary>Signed suppression scale for a victim at <paramref name="victimBand"/>
        /// taking fire whose true shooter stands at <paramref name="shooterBand"/>.</summary>
        internal static float SuppressionScale(int shooterBand, int victimBand)
        {
            if (shooterBand > victimBand)
            {
                return SuppressionFromAboveMult;
            }
            if (shooterBand < victimBand)
            {
                return SuppressionFromBelowMult;
            }
            return 1f;
        }

        // =================================================================================
        // BAND-LOCAL CELL ARITHMETIC, for the two seams below
        // =================================================================================

        /// <summary>The map of the turret whose forced-target order is being validated right
        /// now, parked by <see cref="Patch_CE_TurretOrderAttack_ABBandLocalRange"/> so
        /// <see cref="BandLocalDelta"/> - which sees two cells and nothing else - can answer.
        /// Null outside that bracket, which makes the substituted subtraction vanilla's.</summary>
        private static Map orderScopeMap;

        private static int orderDepth;

        internal static void PushOrderScope(Map map)
        {
            if (orderDepth++ > 0)
            {
                return;
            }
            orderScopeMap = ABBands.Banded(map) ? map : null;
        }

        internal static void PopOrderScope()
        {
            if (orderDepth == 0)
            {
                return;
            }
            if (--orderDepth == 0)
            {
                orderScopeMap = null;
            }
        }

        /// <summary>
        /// Drop-in for <c>IntVec3.op_Subtraction</c> inside a turret's forced-target range
        /// test: the offset from <paramref name="b"/> to <paramref name="a"/> measured INSIDE
        /// one band, so `LengthHorizontal` on the result is the distance the shell actually
        /// has to cover. Vanilla's subtraction outside the bracket, on a flat map, and for any
        /// pair already on one band.
        ///
        /// Public because a transpiler's replacement has to be callable from the rewritten
        /// method; nothing in this assembly should call it directly.
        /// </summary>
        public static IntVec3 BandLocalDelta(IntVec3 a, IntVec3 b)
        {
            Map map = orderScopeMap;
            if (map == null)
            {
                return a - b;
            }
            try
            {
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return a - b;
                }
                int bandB = bands.BandOf(b);
                if (bands.BandOf(a) == bandB)
                {
                    return a - b;
                }
                ceTurretOrdersLocalized++;
                return bands.Translate(a, bandB) - b;
            }
            catch (Exception e)
            {
                orderScopeMap = null;
                ABGuard.Disable(ABGuard.Combat, e, "CE turret band-local range");
                return a - b;
            }
        }

        /// <summary>Rewrite every <c>IntVec3 - IntVec3</c> in one CE method to the band-local
        /// offset. Only the call operand changes, so labels, exception blocks and any other
        /// mod's transpiler output survive. The count is checked because a transpiler that
        /// matches nothing looks exactly like one that worked.</summary>
        internal static List<CodeInstruction> RewriteCellSubtraction(
            IEnumerable<CodeInstruction> input, string where, int expected)
        {
            MethodInfo sub = AccessTools.Method(typeof(IntVec3), "op_Subtraction",
                new[] { typeof(IntVec3), typeof(IntVec3) });
            MethodInfo local = AccessTools.Method(typeof(ABCECompat), nameof(BandLocalDelta));
            List<CodeInstruction> code = new List<CodeInstruction>(input);
            if (sub == null || local == null)
            {
                return code;
            }
            int swapped = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Call
                    && (code[i].operand as MethodInfo) == sub)
                {
                    code[i].operand = local;
                    swapped++;
                }
            }
            if (swapped == 0)
            {
                Log.WarningOnce(ABLog.Tag + " Combat Extended bridge found no cell subtraction"
                    + " to correct in " + where + "; cross-level turret orders may be refused"
                    + " as out of range.", 0x2B10D0);
            }
            else
            {
                ABLog.Dev("CE bridge rewrote " + swapped + " of " + expected
                    + " expected cell subtractions in " + where + ".");
            }
            return code;
        }

        // =================================================================================
        // THE COVER EYE (seam 2c): where CE's cover walk and height adjustment stand
        // =================================================================================

        /// <summary>
        /// CE finds the target's cover by walking the line from the target to
        /// <c>caster.Position</c> and keeping the tallest partial-fill thing on the half nearest
        /// the target. Across levels that line runs through the gutter and every band between,
        /// so the old seam threw the answer away and cross-level targets had no cover at all
        /// (card #849 on the vanilla side). The round actually flies on the TARGET's level from
        /// the cell it enters that level at (the opening's mouth, or the shooter's column for a
        /// shell), so that cell is where the walk must start. The two transpilers below swap
        /// CE's caster position reads for <see cref="CoverEye"/>, which answers with that cell
        /// while a scope is open for that caster and with the real position otherwise.
        /// </summary>
        private static Thing eyeCaster;

        private static IntVec3 eyeCell;

        /// <summary>The shooter's own column on the target's level. AdjustShotHeight measures
        /// its distance from here, not from the entry cell: the launch angle it corrects was
        /// solved at the shooter's band-local distance, and seam 3b then moves the whole shot
        /// to the opening in one step (review 70). Measuring from the opening here as well
        /// would count that move twice and aim a laser into the cover it was raised to
        /// clear.</summary>
        private static IntVec3 eyeColumn;

        /// <summary>Everything a seam 2a or 2c prefix hands its postfix and finalizer: the
        /// scope it replaced (restored by the finalizer, so nesting is exact), the band
        /// relation (+1 shooter above, -1 below, 0 same level or not ours) and whether this
        /// scope armed an eye.</summary>
        public struct EyeScope
        {
            public Thing prevCaster;

            public IntVec3 prevCell;

            public IntVec3 prevColumn;

            public int relation;

            public bool armed;
        }

        internal static EyeScope OpenEye(Verb verb, LocalTargetInfo target)
        {
            EyeScope scope = new EyeScope
            {
                prevCaster = eyeCaster, prevCell = eyeCell, prevColumn = eyeColumn
            };
            // ⚠ CLEARED FIRST. A same-level call nested inside a cross-level scope for the
            // same caster must read the real position, not the enclosing call's eye.
            eyeCaster = null;
            try
            {
                Thing caster = verb?.caster;
                if (caster == null || !caster.Spawned || !target.IsValid || !ABCombatV2.Enabled)
                {
                    return scope;
                }
                Map map = caster.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded || !target.Cell.InBounds(map))
                {
                    return scope;
                }
                int casterBand = bands.BandOf(caster.Position);
                int targetBand = bands.BandOf(target.Cell);
                if (casterBand == targetBand)
                {
                    return scope;
                }
                scope.relation = casterBand > targetBand ? 1 : -1;
                if (!coverSeamArmed && !heightSeamArmed)
                {
                    return scope;
                }
                // Same key as the shoot-line seam's solve for this cast, so a cache hit.
                if (!ABCombatV2.TrySolve(verb, caster.Position, target,
                        out ABShotSolution sol, out IntVec3 source, out IntVec3 _))
                {
                    return scope;
                }
                IntVec3 entry = sol.overhead || !sol.opening.IsValid
                    ? bands.Translate(source, targetBand)
                    : bands.Translate(sol.opening, targetBand);
                if (!entry.InBounds(map))
                {
                    return scope;
                }
                IntVec3 column = bands.Translate(caster.Position, targetBand);
                eyeCaster = caster;
                eyeCell = entry;
                eyeColumn = column.InBounds(map) ? column : entry;
                scope.armed = true;
            }
            catch (Exception e)
            {
                eyeCaster = null;
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-level cover eye");
            }
            return scope;
        }

        internal static void CloseEye(EyeScope scope)
        {
            eyeCaster = scope.prevCaster;
            eyeCell = scope.prevCell;
            eyeColumn = scope.prevColumn;
        }

        /// <summary>Drop-in for <c>Thing.get_Position</c> inside CE's cover walk and height
        /// adjustment. Public because transpiled code calls it. A null thing throws exactly as
        /// the property it replaces would.</summary>
        public static IntVec3 CoverEye(Thing t)
        {
            if (eyeCaster != null && t == eyeCaster)
            {
                ceCoverEyeReads++;
                return eyeCell;
            }
            return t.Position;
        }

        /// <summary>Drop-in for <c>Thing.get_Position</c> inside AdjustShotHeight: the
        /// shooter's column on the target's level (see eyeColumn).</summary>
        public static IntVec3 HeightEye(Thing t)
        {
            if (eyeCaster != null && t == eyeCaster)
            {
                ceCoverEyeReads++;
                return eyeColumn;
            }
            return t.Position;
        }

        /// <summary>Rewrite every <c>Thing.Position</c> read in one CE method to the named
        /// eye. Returns how many it swapped; zero, or fewer than expected, warns once under
        /// the caller's own key.</summary>
        internal static List<CodeInstruction> RewritePositionReads(
            IEnumerable<CodeInstruction> input, string where, int expected, string eyeName,
            int warnKey, out int swapped)
        {
            MethodInfo getter = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Position));
            MethodInfo eye = AccessTools.Method(typeof(ABCECompat), eyeName);
            List<CodeInstruction> code = new List<CodeInstruction>(input);
            swapped = 0;
            if (getter == null || eye == null)
            {
                return code;
            }
            for (int i = 0; i < code.Count; i++)
            {
                if ((code[i].opcode == OpCodes.Callvirt || code[i].opcode == OpCodes.Call)
                    && (code[i].operand as MethodInfo) == getter)
                {
                    code[i].opcode = OpCodes.Call;
                    code[i].operand = eye;
                    swapped++;
                }
            }
            if (swapped != expected)
            {
                Log.WarningOnce(ABLog.Tag + " Combat Extended bridge redirected " + swapped
                    + " of " + expected + " position reads in " + where + (swapped == 0
                        ? "; cover across levels falls back to none."
                        : "; CE's method changed shape, so check cover across levels."),
                    warnKey);
            }
            else
            {
                ABLog.Dev("CE bridge redirected " + swapped + " of " + expected
                    + " expected position reads in " + where + ".");
            }
            return code;
        }

        // =================================================================================
        // THE LAUNCH REMAP (seams 3 and 3b): where the round starts on the target's level
        // =================================================================================

        /// <summary>CE's flight direction for a rotation in degrees, exactly as
        /// <c>BaseTrajectoryWorker.GetInitialVelocity</c> builds it (x, z as x, y).</summary>
        internal static Vector2 FlightDir(float rotationDeg)
        {
            float r = (rotationDeg + 90f) * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(r), Mathf.Sin(r));
        }

        /// <summary>Inverse of <see cref="FlightDir"/>: CE's own ShotRotation formula.</summary>
        internal static float RotationOf(Vector2 d)
        {
            return (-90f + Mathf.Rad2Deg * Mathf.Atan2(d.y, d.x)) % 360f;
        }

        /// <summary>CE's direct-fire launch angle (BaseTrajectoryWorker.TryFindShotAngle, low
        /// branch). Used only as a DIFFERENCE between two distances, so the sway, recoil and
        /// range-estimate error already folded into the real angle ride along untouched.</summary>
        internal static bool TryBallisticAngle(bool instant, float gravityPerWidth, float speed,
            float dist, float dh, out float angle)
        {
            angle = 0f;
            if (dist < 0.01f)
            {
                return false;
            }
            if (instant)
            {
                angle = Mathf.Atan2(dh, dist);
                return true;
            }
            if (gravityPerWidth <= 0f || speed <= 0f)
            {
                return false;
            }
            float v2 = speed * speed;
            float disc = v2 * v2 - gravityPerWidth * (gravityPerWidth * dist * dist + 2f * dh * v2);
            if (disc < 0f || float.IsNaN(disc))
            {
                return false;
            }
            angle = Mathf.Atan((v2 - Mathf.Sqrt(disc)) / (gravityPerWidth * dist));
            return !float.IsNaN(angle);
        }

        /// <summary>CE's own GetMinCollisionDistance, on a distance we can trust.</summary>
        internal static float MinCollisionFor(float targetDistance)
        {
            return targetDistance <= 7.5f
                ? Mathf.Min(1.5f, targetDistance * 0.75f)
                : targetDistance * 0.2f;
        }

        public struct Remap
        {
            public bool viaOpening;

            public bool solved;

            /// <summary>Origin to the aim point, before the remap (shooter's level).</summary>
            public float oldDist;

            /// <summary>New origin to the same aim point, on the target's level.</summary>
            public float newDist;

            public int bandFrom;

            public int bandTo;

            public ABShotSolution sol;

            /// <summary>The round is coming DOWN through an opening and now enters the
            /// target's level at the hole in its ceiling.</summary>
            public bool fromCeiling;

            /// <summary>The entry point was pulled back (along the shooter's bearing, then the
            /// flight line) because the hole was (almost) directly over the aim point or over
            /// the target's box.</summary>
            public bool pulledBack;

            public float oldHeight;

            public float newHeight;

            /// <summary>CE's vertical miss at the target, moved onto the ground along the
            /// round's flight line (positive: the round would have passed over, so it lands
            /// beyond).</summary>
            public float alongBearing;

            /// <summary>Ceiling entries only: entry to the target's own position, the
            /// distance CE's minimum-collision rule is measured on.</summary>
            public float runToTarget;
        }

        /// <summary>Cap on <see cref="Remap.alongBearing"/> per cell of run (at least one), so a
        /// capped shot crosses the target at the same fraction of the drop whatever the run;
        /// raised further when needed to clear a tall target's box. A vertical miss big enough
        /// to reach it is a wild shot anyway.</summary>
        internal const float MaxCeilingMiss = 6f;

        /// <summary>CE_Utility.GetBoundsFor(Thing): the collision box CE tests rounds against.
        /// Held as a MethodInfo so no CE type appears in a signature.</summary>
        internal static MethodInfo mBoundsFor;

        /// <summary>Set when GetBoundsFor was found but threw, so the report can tell a
        /// runtime failure from a CE rename.</summary>
        internal static bool boundsThrew;

        /// <summary>ProjectileCE.GravityPerWidth, the per-round field the flight reads.</summary>
        internal static FieldInfo fRoundGravity;

        internal static bool TryTargetBounds(LocalTargetInfo t, Map map, out Bounds box)
        {
            box = default(Bounds);
            if (mBoundsFor == null || !t.HasThing || t.Thing == null || !t.Thing.Spawned
                || t.Thing.Map != map)
            {
                return false;
            }
            try
            {
                box = (Bounds)mBoundsFor.Invoke(null, new object[] { t.Thing });
            }
            catch (Exception e)
            {
                // Stand the lookup down for the session: the ceiling entry still works on
                // the 1:1 mapping and the MinCeilingRun floor, just without the box.
                mBoundsFor = null;
                boundsThrew = true;
                ABLog.Dev("CE bridge: GetBoundsFor threw ("
                    + (e.InnerException ?? e).GetType().Name
                    + "), ceiling entries continue without the target's collision box.");
                return false;
            }
            return box.size.sqrMagnitude > 0f;
        }

        /// <summary>Height of a CE round at horizontal distance <paramref name="x"/> from
        /// where it was launched: the parabola <see cref="TryBallisticAngle"/> inverts, or a
        /// straight line for an instant or weightless round.</summary>
        internal static float HeightAt(bool straight, float g, float speed, float h0,
            float angle, float x)
        {
            float y = h0 + x * Mathf.Tan(angle);
            if (!straight)
            {
                float vc = speed * Mathf.Cos(angle);
                if (vc > 0.001f)
                {
                    y -= g * x * x / (2f * vc * vc);
                }
            }
            return y;
        }

        /// <summary>CE's wall height (<c>CollisionVertical.WallCollisionHeight</c>), which is
        /// also where CE puts a roof: the height of the hole a round comes down through.
        /// A literal, because CollisionVertical is a CE type and nothing here may name one.</summary>
        internal const float CeilingHeight = 2f;

        /// <summary>The shortest horizontal run a round coming down through a hole is allowed
        /// before its aim point. Below this the descent is near vertical, and at zero the
        /// round would start inside whoever it was aimed at.</summary>
        internal const float MinCeilingRun = 0.5f;

        /// <summary>
        /// Move a CE round that is about to fly on the shooter's level onto the target's.
        ///
        /// ⚠ THE DISCRIMINATOR IS THE PROJECTILE'S OWN intendedTarget, NOT THE ORIGIN ALONE.
        /// Verb_LaunchProjectileCE.TryCastShot sets it before it launches. Fragments, CIWS
        /// interceptors and other launches that do not come from a verb leave it invalid and
        /// are CE's business; the old origin-band-only test would have moved a grenade's
        /// fragments to another level whenever someone on that band fired across levels in
        /// the same tick.
        ///
        /// ⚠⚠ THE ROUND COMES OUT OF THE OPENING, AS IT DOES ON THE VANILLA SIDE. It used to
        /// start at the shooter's column translated onto the target's level. For a turret on a
        /// rooftop that column is inside the building below it: a tall CE turret shoots from
        /// above roof height, so its round met the building's roof on the first tick and
        /// never reached anyone (#702, "CE turret will shoot up a level but not down"). Pawns
        /// shoot below roof height, which is why their downward fire worked. Emerging at the
        /// mouth needs the rotation re-aimed at the same point and the launch angle corrected
        /// for the new distance, or the round flies parallel to the aim line and lands at the
        /// wrong range.
        ///
        /// ⚠⚠ A ROUND FIRED DOWN ENTERS AT THE CEILING, NOT AT GUN HEIGHT (run #70). The fast
        /// path puts the opening directly over the lower participant, which for a downward
        /// shot is the TARGET. Emerging there at the shooter's gun height started the round
        /// inside the target's collision box, and CE's <c>TryCollideWith</c> returns true on
        /// <c>bounds.Contains(LastPos)</c> before it looks at the ray: every such shot hit,
        /// whatever the shooter's skill or the gun's spread (Cochran's six rounds at aim dist
        /// 0.0-0.3). A round that comes down through a hole enters the level at the hole's
        /// height, so it starts at <see cref="CeilingHeight"/> and descends onto the aim
        /// point CE already chose, spread included: a hit needs that point on the target, and
        /// a miss lands in the ground just past it. When the hole is (almost) over the aim
        /// point the entry is pulled back along the shooter's bearing to
        /// <see cref="MinCeilingRun"/>, so the descent is steep but not vertical. Upward shots
        /// are untouched: their opening is over the SHOOTER, and the round still has the whole
        /// aim distance to fly.
        /// </summary>
        internal static bool TryRemap(Thing proj, Map map, ABBandMap bands, ref Vector2 origin,
            ref float shotAngle, ref float shotRotation, ref float shotHeight, float shotSpeed,
            bool instant, out Remap r)
        {
            r = default(Remap);
            if (fIntendedTarget == null)
            {
                return false;
            }
            IntVec3 originCell = new IntVec3(Mathf.FloorToInt(origin.x), 0,
                Mathf.FloorToInt(origin.y));
            if (!originCell.InBounds(map))
            {
                return false;
            }
            LocalTargetInfo intended = (LocalTargetInfo)fIntendedTarget.GetValue(proj);
            if (!intended.IsValid || !intended.Cell.InBounds(map))
            {
                return false; // not a verb's shot
            }
            int bandFrom = bands.BandOf(originCell);
            int bandTo = bands.BandOf(intended.Cell);
            if (bandFrom == bandTo || bands.InGutter(intended.Cell))
            {
                return false;
            }
            r.bandFrom = bandFrom;
            r.bandTo = bandTo;
            float shift = (bandTo - bandFrom) * bands.Slot;
            r.solved = ABCombatRelay.TryPeekSolutionFor(bandFrom, out ABShotSolution sol)
                && sol.targetBand == bandTo;
            r.sol = r.solved ? sol : default(ABShotSolution);
            // The target as the shooter sees it: on the shooter's level, same bearing.
            Vector3 tc = intended.HasThing && intended.Thing.Spawned && intended.Thing.Map == map
                ? intended.Thing.TrueCenter()
                : intended.Cell.ToVector3Shifted();
            Vector2 targetHere = new Vector2(tc.x, tc.z - shift);
            r.oldDist = Mathf.Max(0.5f, (targetHere - origin).magnitude);
            // The point the round is actually aimed at, sway and spread included.
            Vector2 aimThere = origin + FlightDir(shotRotation) * r.oldDist + new Vector2(0f, shift);
            r.viaOpening = r.solved && !sol.overhead && sol.opening.IsValid;
            Vector2 newOrigin;
            if (r.viaOpening)
            {
                IntVec3 emerge = bands.Translate(sol.opening, bandTo);
                newOrigin = new Vector2(emerge.x + 0.5f, emerge.z + 0.5f);
            }
            else
            {
                // A shell (the map-coordinate rule), or no parked solution: the shooter's
                // column, which is also what the vanilla side falls back to.
                newOrigin = new Vector2(origin.x, origin.y + shift);
            }
            r.oldHeight = shotHeight;
            r.newHeight = shotHeight;
            // The round's own GravityPerWidth is what its flight uses; both Launch paths set
            // it before the 3-argument overload runs. RayCast sets it inside its own body, so
            // there the field is still 0 and the props are read instead (and instant shots
            // fly straight regardless).
            float g = fRoundGravity != null ? (float)fRoundGravity.GetValue(proj) : 0f;
            if (g <= 0f && pGravityPerWidth != null && proj.def?.projectile != null
                && tProjectilePropsCE != null
                && tProjectilePropsCE.IsInstanceOfType(proj.def.projectile))
            {
                g = (float)pGravityPerWidth.GetValue(proj.def.projectile, null);
            }
            // A weightless round flies a straight line, and the straight-line angle is exact
            // for it; without this the ballistic formula refuses g = 0 and the round kept an
            // uncorrected angle (review 72, note 3).
            bool straight = instant || g <= 0f;
            float targetHeight = fIntendedTargetHeight != null
                ? (float)fIntendedTargetHeight.GetValue(proj)
                : 0f;
            float ceilingAngle = 0f;
            if (r.viaOpening && bandTo < bandFrom)
            {
                r.fromCeiling = TryCeilingEntry(intended, map, straight, g, shotSpeed,
                    shotAngle, FlightDir(shotRotation), targetHeight, ref r, ref aimThere,
                    ref newOrigin, out ceilingAngle);
            }
            r.newDist = (aimThere - newOrigin).magnitude;
            if (r.viaOpening && r.newDist > 0.05f)
            {
                shotRotation = RotationOf(aimThere - newOrigin);
                float dhBefore = targetHeight - r.oldHeight;
                if (r.fromCeiling)
                {
                    // The miss is in the aim point now, so the angle is the exact one that
                    // reaches it from the ceiling, with nothing added.
                    shotAngle = ceilingAngle;
                }
                else if (TryBallisticAngle(straight, g, shotSpeed, r.oldDist, dhBefore,
                        out float before)
                    && TryBallisticAngle(straight, g, shotSpeed, r.newDist, dhBefore,
                        out float after))
                {
                    shotAngle += after - before;
                }
            }
            if (r.fromCeiling)
            {
                shotHeight = r.newHeight;
                ceCeilingEntries++;
                if (r.pulledBack)
                {
                    ceCeilingPullbacks++;
                }
            }
            origin = newOrigin;
            return true;
        }

        /// <summary>
        /// The ceiling entry for a round fired DOWN through an opening: where it enters the
        /// target's level, where it is now aimed, and the angle that gets it there. Either
        /// commits all of it (true) or touches nothing (false), so a round that cannot take
        /// the ceiling entry keeps the ordinary gun-height remap intact rather than half of
        /// each.
        ///
        /// CE's over/under lives only in the launch angle: sway, vertical spread and the
        /// range-estimate error. From gun height that angle carries the round over or under
        /// the target; from the ceiling on a steep descent the same angle barely moves where
        /// it lands, so shots from above would hit on the lateral spread alone (review 72).
        /// The vertical miss at the target's distance is therefore moved into the aim point,
        /// along the bearing: a shot that would have cleared the head lands behind the target,
        /// one that would have gone under lands between the hole and the target.
        ///
        /// The scale reproduces CE's own hit window. CE hits when its ray meets the target's
        /// box; at level, a vertical miss e hits when target height + e is inside the box's
        /// height. A line descending from the entry (run R before the target, drop D above the
        /// aim height) and aimed a cells beyond the target's centre is lowest inside the box
        /// at the FAR face and highest at the NEAR face (half-depth hw along the flight). So a
        /// high miss (e >= 0) is placed to pass the far face at height + e,
        /// a = (R*e + D*hw)/(D - e), and a low miss to pass the near face at height + e,
        /// a = (R*e - D*hw)/(D - e) (review 75): the round misses high or low exactly where
        /// CE's level shot would have. Three earlier scalings got this wrong in turn: w/h
        /// (build 73) and w/h + R/D (build 74) assumed a line sliding parallel to itself, and
        /// the centre-line pivot (build 75) ignored that CE tests the whole box, not its
        /// centre, so a steep descent still hit high shots up to e = 0.83 against CE's 0.5.
        ///
        /// The miss is placed along the round's own flight (entry to aim), not the shooter's
        /// bearing: with lateral spread, a lead, or an opening not on the bearing line the two
        /// differ, and the formula's geometry only holds on the flight line.
        ///
        /// The entry is pulled back BEFORE the miss is placed, so R is the real run and the
        /// aim point stays ahead of the entry: a low shot lands short, never behind the hole
        /// on the shooter's side. It enters at the ceiling, or a quarter cell above the aim
        /// height when a tall target is aimed at near or above the ceiling (CE clamps a roofed
        /// aim height to 2), so the drop the formula uses is the drop the round flies.
        /// </summary>
        private static bool TryCeilingEntry(LocalTargetInfo intended, Map map, bool straight,
            float g, float shotSpeed, float angleIn, Vector2 dir, float targetHeight,
            ref Remap r, ref Vector2 aimThere, ref Vector2 newOrigin, out float angle)
        {
            angle = 0f;
            Vector2 aim = aimThere;
            Vector2 entry = newOrigin;
            bool pulled = false;
            float entryHeight = Mathf.Max(CeilingHeight, targetHeight + 0.25f);
            float drop = entryHeight - targetHeight;
            if ((aim - entry).magnitude < MinCeilingRun)
            {
                entry = aim - dir * MinCeilingRun;
                pulled = true;
            }
            Vector2 flight = (aim - entry).normalized;
            // A target taller than the ceiling or wider than a cell (a thrumbo, a big mech, a
            // flyer) can still hold the entry point inside its collision box, and CE counts a
            // round that STARTS inside a box as a hit (review 72).
            bool haveBox = TryTargetBounds(intended, map, out Bounds box);
            if (haveBox)
            {
                Bounds grown = box;
                grown.Expand(0.1f);
                for (int i = 0; i < 40
                    && grown.Contains(new Vector3(entry.x, entryHeight, entry.y)); i++)
                {
                    entry -= flight * 0.25f;
                    pulled = true;
                }
            }
            float hw = haveBox
                ? Mathf.Abs(flight.x) * box.extents.x + Mathf.Abs(flight.y) * box.extents.z
                : 0f;
            // The loop above only fires when the entry height is inside the box. A target
            // shorter than the ceiling but wider than the run (a 2x2 turret, a large pawn)
            // leaves the entry over its footprint, the near face BEHIND the entry, and every
            // low miss descending through the top face as a hit (review 76). Step the entry
            // off the footprint along the flight.
            if (haveBox && (aim - entry).magnitude < hw + 0.1f)
            {
                entry = aim - flight * (hw + 0.1f);
                pulled = true;
            }
            float run = (aim - entry).magnitude;
            float over = HeightAt(straight, g, shotSpeed, r.oldHeight, angleIn, r.oldDist)
                - targetHeight;
            // Scaled with the run so a capped shot always crosses the target at the same
            // fraction of the drop (6/7 of it at most), whatever the run.
            float cap = MaxCeilingMiss * Mathf.Max(1f, run);
            if (haveBox)
            {
                // A capped shot must still clear the box top at the far face, or a shot CE
                // missed high becomes a hit on a tall target aimed at a low point.
                float eTop = box.max.y - targetHeight;
                if (eTop > 0f && eTop < drop * 0.95f)
                {
                    cap = Mathf.Max(cap, (run * eTop + drop * hw) / (drop - eTop) + 0.25f);
                }
            }
            float along;
            if (over >= drop * 0.95f)
            {
                along = cap; // would have passed above the entry height itself
            }
            else if (over >= 0f)
            {
                along = (run * over + drop * hw) / (drop - over);
            }
            else
            {
                along = (run * over - drop * hw) / (drop - over);
            }
            along = Mathf.Clamp(along, -(run - 0.1f), cap);
            if (float.IsNaN(along) || float.IsInfinity(along))
            {
                return false; // a NaN angle or height from upstream: keep the plain remap
            }
            aim += flight * along;
            // In practice this cannot fail: the descent is short and downhill, well inside
            // any CE round's range. A non-positive launch speed on a non-instant round is
            // the only way, and then the ordinary remap is the better answer.
            if (!TryBallisticAngle(straight, g, shotSpeed, (aim - entry).magnitude,
                    -drop, out angle))
            {
                return false;
            }
            aimThere = aim;
            newOrigin = entry;
            r.newHeight = entryHeight;
            r.alongBearing = along;
            r.pulledBack = pulled;
            r.runToTarget = run;
            return true;
        }

        private static readonly Dictionary<Type, FieldInfo> fuseFields =
            new Dictionary<Type, FieldInfo>();

        /// <summary>A bursting round's fuse was set from the distance the shooter aimed at;
        /// the round now starts nearer to or further from that point, so the fuse moves by
        /// the same amount of flight.</summary>
        internal static void AdjustFuse(Thing proj, Remap r, float shotSpeed, float angleBefore,
            float angleAfter)
        {
            Type t = proj.GetType();
            if (!fuseFields.TryGetValue(t, out FieldInfo f))
            {
                f = Typed(AccessTools.Field(t, "ticksToBurst"), typeof(int));
                fuseFields[t] = f;
            }
            if (f == null)
            {
                return;
            }
            int ticks = (int)f.GetValue(proj);
            // Horizontal cells per tick before and after the remap. They differ once a round
            // fired down enters at the ceiling: its descent is steep, so it covers the short
            // run left to the aim point slowly, and the fuse has to be counted in THAT flight.
            float perTickBefore = shotSpeed / 60f * Mathf.Cos(angleBefore);
            float perTickAfter = shotSpeed / 60f * Mathf.Cos(angleAfter);
            if (ticks <= 0 || perTickBefore < 0.001f)
            {
                return;
            }
            float flightAfter = perTickAfter < 0.001f ? 0f : r.newDist / perTickAfter;
            // CE's own floor: a bursting round never bursts before its arming delay.
            int floor = 1;
            if (fArmingDelay != null && proj.def?.projectile != null
                && fArmingDelay.DeclaringType.IsInstanceOfType(proj.def.projectile))
            {
                floor = Mathf.Max(1, (int)fArmingDelay.GetValue(proj.def.projectile));
            }
            int adjusted = Mathf.Max(floor,
                ticks + Mathf.RoundToInt(flightAfter - r.oldDist / perTickBefore));
            if (adjusted != ticks)
            {
                f.SetValue(proj, adjusted);
                ceFusesAdjusted++;
            }
        }
    }

    /// <summary>
    /// SEAM 1: shot legality. Same permit/deny logic as the vanilla bridge, at CE's own
    /// chokepoint. CE's CanHitTargetFrom (player targeting + AI) and TryCastShot both call
    /// this, so one prefix gates everything - and the DENY branch matters just as much as
    /// under vanilla, because CE's fallthrough also decides on raw distance (§41c).
    ///
    /// LEANING (card #849, CE half): the 7-argument solve tries vanilla's lean-out cells at
    /// both ends, so a pawn upstairs beside a wall can step out and fire down, as it can on
    /// the vanilla side. CE's own body does the same thing for same-level shots with its
    /// own lean enumeration. The line's Source is the cell the shot was found from, which is
    /// where TryCastShot spawns the round, exactly as CE's own lean branch returns it.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_ShootLine_ABCrossBand
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.VerbCE;
            if (t == null)
            {
                return null;
            }
            // The 4-arg overload (root, targ, out line, out targetPos) is the real body;
            // the 3-arg one forwards to it.
            foreach (MethodInfo m in t.GetMethods(AccessTools.all))
            {
                if (m.Name == "TryFindCEShootLineFromTo" && m.GetParameters().Length == 4)
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static bool Prefix(Verb __instance, IntVec3 root, LocalTargetInfo targ,
            ref ShootLine resultingLine, ref Vector3 targetPos, ref bool __result)
        {
            try
            {
                if (!ABBands.Banded(__instance?.caster?.Map))
                {
                    return true;
                }
                if (ABCombatV2.TrySolve(__instance, root, targ, out ABShotSolution sol,
                        out IntVec3 source, out IntVec3 dest))
                {
                    // targetPos stays the target's REAL centre: TryCastShot feeds it to the
                    // aim pipeline, and the two patches below localize it there. The line's
                    // Source is the spawn cell, exactly like vanilla.
                    targetPos = targ.HasThing
                        ? targ.Thing.TrueCenter()
                        : targ.Cell.ToVector3Shifted();
                    resultingLine = new ShootLine(source, dest);
                    ABCombatRelay.RecordSolution(__instance.caster, targ.Cell, sol);
                    ABCECompat.ceShotsSolved++;
                    if ((source != root && __instance.caster is Pawn)
                        || (dest != targ.Cell && targ.Thing is Pawn))
                    {
                        ABCECompat.ceLeanSolves++;
                    }
                    // ⚠ GATED AT THE CALLER (§66b): this runs on CE's targeting and aiming
                    // paths, and the concatenation would run even with the log off.
                    if (ABV2Debug.LogCombat)
                    {
                        ABV2Debug.Combat("CE shootline OK " + __instance.caster.LabelShortCap
                            + " " + root + " -> " + targ.Cell + " from " + source
                            + (sol.overhead ? " (overhead)" : " via " + sol.opening));
                    }
                    __result = true;
                    return false;
                }
                if (ABCombatV2.OwnsPair(__instance, root, targ))
                {
                    resultingLine = new ShootLine(root, targ.Cell);
                    targetPos = targ.Cell.ToVector3Shifted();
                    __result = false;
                    ABCECompat.ceShotsDenied++;
                    return false;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band shoot line");
            }
            return true;
        }
    }

    /// <summary>
    /// SEAM 2a: the accuracy report. CE computes shotDist from the raw cell (a Slot across
    /// bands - every accuracy factor then reads a 128-cell shot) and walks cover and smoke
    /// along the line from the target to the caster.
    ///
    /// ⚠ THE TARGET GOES IN REAL, NOT LOCALIZED. This seam used to replace the target with
    /// a bare cell on the shooter's level and then strip the cover and smoke that walk found,
    /// because on the shooter's level those were furniture the shot never crosses. That also
    /// threw away the target's real cover, its lean offset and the lead on a moving target
    /// (card #849, CE half). Now the real target goes in; the prefix opens a cover eye (seam
    /// 2c) so CE's own walk runs on the target's level from where the round enters it, and
    /// the postfix only corrects shotDist to the band-local horizontal and applies the
    /// HIGH-GROUND bonus. Lighting and weather already read the real target cell, which is
    /// the right level for both.
    ///
    /// If the cover transpiler did not arm, the old answer stands: no cover across levels.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_ShiftVecReport_ABCrossBand
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.VerbCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in t.GetMethods(AccessTools.all))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "ShiftVecReportFor" && p.Length == 2
                    && p[0].ParameterType == typeof(LocalTargetInfo)
                    && p[1].ParameterType == typeof(IntVec3))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null && ABCECompat.fCover != null
                && ABCECompat.fSmoke != null && ABCECompat.fSway != null
                && ABCECompat.fSpread != null && ABCECompat.fShotDist != null;
        }

        private static void Prefix(Verb __instance, LocalTargetInfo __0,
            out ABCECompat.EyeScope __state)
        {
            __state = ABCECompat.OpenEye(__instance, __0);
        }

        private static void Postfix(Verb __instance, IntVec3 __1, object __result,
            ABCECompat.EyeScope __state)
        {
            if (__state.relation == 0 || __result == null)
            {
                return;
            }
            try
            {
                Thing caster = __instance.caster;
                ABBandMap bands = ABBands.CompOf(caster.Map);
                int casterBand = bands.BandOf(caster.Position);
                // Accuracy on the band-local horizontal, as the vanilla side measures it
                // (Patch_ShotReport_ABBandLocalDistance): the range estimate, the distance
                // shift and the lighting range multiplier all read this one number.
                ABCECompat.fShotDist.SetValue(__result,
                    (bands.Translate(__1, casterBand) - caster.Position).LengthHorizontal);
                if (!__state.armed || !ABCECompat.coverSeamArmed)
                {
                    // No eye, so CE walked the raw line through the stack: whatever it found
                    // is on some other level. The old model: no cover, no smoke.
                    ABCECompat.fCover.SetValue(__result, null);
                    ABCECompat.fSmoke.SetValue(__result, 0f);
                }
                if (__state.relation > 0)
                {
                    // High ground: braced, aiming down a hole - 20% tighter sway and spread.
                    ABCECompat.fSway.SetValue(__result,
                        (float)ABCECompat.fSway.GetValue(__result) * ABCECompat.HighGroundSwayMult);
                    ABCECompat.fSpread.SetValue(__result,
                        (float)ABCECompat.fSpread.GetValue(__result) * ABCECompat.HighGroundSpreadMult);
                    ABCECompat.ceHighGroundShots++;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band report repair");
            }
        }

        private static void Finalizer(ABCECompat.EyeScope __state)
        {
            ABCECompat.CloseEye(__state);
        }
    }

    /// <summary>
    /// SEAM 2c: CE's cover walk, on the target's level. See ABCECompat.CoverEye. CE reads
    /// <c>caster.Position</c> twice in <c>GetHighestCoverAndSmokeForTarget</c>: once as the far
    /// end of the line it walks from the target, once to skip cells beside the shooter. Both
    /// become the round's entry cell on the target's level while seam 2a's scope is open,
    /// so the tallest partial cover on the target's half of the line, the smoke on it and the
    /// roof test are all CE's own rules on the ground the round actually crosses. Outside a
    /// scope, and for every same-level shot, the reads are the real position.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_CoverWalk_ABTargetLevel
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.VerbCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "GetHighestCoverAndSmokeForTarget" && p.Length == 4
                    && p[0].ParameterType == typeof(LocalTargetInfo))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> code = ABCECompat.RewritePositionReads(instructions,
                "Verb_LaunchProjectileCE.GetHighestCoverAndSmokeForTarget", 2,
                nameof(ABCECompat.CoverEye), 0x2B10D2, out int swapped);
            ABCECompat.coverSeamArmed = swapped > 0;
            return code;
        }
    }

    /// <summary>
    /// SEAM 2c, instant weapons: <c>AdjustShotHeight</c> raises a laser's line over the
    /// target's cover, from the tallest cover (the walk above) and the distance
    /// <c>target.Thing.Position</c> to <c>caster.Position</c>. Across levels that distance
    /// was a whole Slot and the correction came out as zero. With the eye open it is the
    /// band-local distance from the shooter's column (HeightEye), the same distance the
    /// launch angle was solved at; seam 3b then moves the finished shot to the opening in
    /// one step. The nested cover walk still starts at the opening (CoverEye). The target's
    /// own read passes through: both eyes answer only for the caster.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_AdjustShotHeight_ABTargetLevel
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.VerbCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "AdjustShotHeight" && p.Length == 3
                    && p[0].ParameterType == typeof(Thing)
                    && p[1].ParameterType == typeof(LocalTargetInfo))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static void Prefix(Verb __instance, LocalTargetInfo __1,
            out ABCECompat.EyeScope __state)
        {
            __state = ABCECompat.OpenEye(__instance, __1);
        }

        private static void Finalizer(ABCECompat.EyeScope __state)
        {
            ABCECompat.CloseEye(__state);
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> code = ABCECompat.RewritePositionReads(instructions,
                "Verb_LaunchProjectileCE.AdjustShotHeight", 2,
                nameof(ABCECompat.HeightEye), 0x2B10D3, out int swapped);
            ABCECompat.heightSeamArmed = swapped > 0;
            return code;
        }
    }

    /// <summary>
    /// SEAM 2b: the aim vector. ShiftTarget receives the target's REAL centre and derives
    /// bearing, ballistic angle and lead from `v - sourceLoc` - across bands that vector is
    /// dominated by ±Slot, so the pawn would aim due north at a 60-degree lob. Localizing v
    /// into the caster's band makes every derived quantity band-local. Self-contained (no
    /// latch): the band comparison IS the trigger.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_ShiftTarget_ABCrossBand
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.VerbCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in t.GetMethods(AccessTools.all))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "ShiftTarget" && p.Length == 5
                    && p[1].ParameterType == typeof(Vector3))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static void Prefix(Verb __instance, ref Vector3 __1)
        {
            try
            {
                Thing caster = __instance?.caster;
                if (caster == null || !caster.Spawned || !ABCombatV2.Enabled)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(caster.Map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                int casterBand = bands.BandOf(caster.Position);
                int vBand = bands.BandOf(__1.ToIntVec3());
                if (vBand == casterBand)
                {
                    return;
                }
                __1 = new Vector3(__1.x, __1.y,
                    __1.z + (casterBand - vBand) * bands.Slot);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band aim vector");
            }
        }
    }

    /// <summary>
    /// SEAM 3: the origin remap. A round that belongs to a cross-level shot starts on the
    /// TARGET's level, where the opening's mouth is, and flies band-locally where the target
    /// lives - collisions, suppression and impact all on the correct level. Also registers
    /// with the relay, which draws it through ceiling holes like any round. The work is
    /// ABCECompat.TryRemap; its banner has the two rules (intendedTarget decides, and the
    /// round comes out of the opening).
    ///
    /// ⚠ PATCHED ON THE 3-ARGUMENT Launch, NOT THE 8-ARGUMENT ONE, AND THAT WAS #702.
    /// This seam used to prefix <c>Launch(Thing, Vector2, float, float, float, float, Thing,
    /// float)</c>. <c>ProjectileCE_Bursting</c> (flak, time-fused HE, airburst) OVERRIDES that
    /// overload and does not call base: it sets its fuse and calls the 3-argument
    /// <c>Launch(Thing, Vector2, Thing)</c> directly. So every bursting round skipped the
    /// remap and flew on the shooter's own level at a target translated onto it: the 90mm
    /// flak turret in run #12 put its shells down beside itself. Every launch, the plain
    /// ProjectileCE and the bursting override alike, ends in the 3-argument overload, and by
    /// then shotAngle, shotRotation, shotHeight and shotSpeed are fields it reads to build
    /// the velocity, so the prefix corrects them there. The run #12 log line that read as an
    /// "inverted" solution was a second shooter on band 1 firing up, correctly.
    ///
    /// Also corrected here, because TryCastShot sets them from the raw cross-level distance
    /// before it launches: <c>minCollisionDistance</c> (20% of a whole Slot, about 38 cells,
    /// so every wall and sandbag near the start of the flight was ignored) and, for a round
    /// that comes out of an opening, <c>ignoreRoof</c> (it entered this level through the
    /// hole, so it is under the roof by construction) and a bursting round's fuse.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_ProjectileLaunch_ABCrossBand
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.ProjectileCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "Launch" && p.Length == 3
                    && p[0].ParameterType == typeof(Thing)
                    && p[1].ParameterType == typeof(Vector2)
                    && p[2].ParameterType == typeof(Thing))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            ABCECompat.launchSeamFound = TargetMethod() != null
                && ABCECompat.fIntendedTarget != null && ABCECompat.fShotAngle != null
                && ABCECompat.fShotRotation != null && ABCECompat.fShotHeight != null
                && ABCECompat.fShotSpeed != null && ABCECompat.fMinCollision != null;
            return ABCECompat.launchSeamFound;
        }

        private static void Prefix(Thing __instance, Thing __0, ref Vector2 __1)
        {
            try
            {
                Thing launcher = __0;
                if (__instance == null || launcher == null || !launcher.Spawned
                    || !ABCombatV2.Enabled)
                {
                    return;
                }
                Map map = launcher.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                // ⚠ THE VECTOR2'S y IS THE MAP'S z. CE flattens to 2D ground coordinates
                // plus a separate metric height; the band axis lives in .y here.
                Vector2 before = __1;
                float angle = (float)ABCECompat.fShotAngle.GetValue(__instance);
                float rotation = (float)ABCECompat.fShotRotation.GetValue(__instance);
                float height = (float)ABCECompat.fShotHeight.GetValue(__instance);
                float speed = (float)ABCECompat.fShotSpeed.GetValue(__instance);
                float angleBefore = angle;
                if (!ABCECompat.TryRemap(__instance, map, bands, ref __1, ref angle,
                        ref rotation, ref height, speed, false, out ABCECompat.Remap r))
                {
                    return; // same level, or not a verb's shot: CE as written
                }
                ABCECompat.fShotAngle.SetValue(__instance, angle);
                ABCECompat.fShotRotation.SetValue(__instance, rotation);
                // The 3-argument Launch reads shotHeight for DistanceTraveled, the flight
                // time and the starting position, so a ceiling entry set here is the one
                // the round flies from.
                ABCECompat.fShotHeight.SetValue(__instance, height);
                // CE measures this on the distance to the TARGET; a ceiling entry's newDist
                // runs to the moved aim point instead, up to the miss cap past it.
                ABCECompat.fMinCollision.SetValue(__instance,
                    ABCECompat.MinCollisionFor(r.fromCeiling ? r.runToTarget : r.newDist));
                if (r.viaOpening)
                {
                    ABCECompat.fIgnoreRoof?.SetValue(__instance, true);
                    ABCECompat.AdjustFuse(__instance, r, speed, angleBefore, angle);
                    ABCECompat.ceOpeningEmergences++;
                }
                if (!r.solved)
                {
                    ABCECompat.ceLaunchUnsolved++;
                }
                ABCECompat.ceOriginsRemapped++;
                ABCombatRelay.Register(__instance, launcher, r.bandFrom, r.bandTo, r.sol);
                if (ABV2Debug.LogCombat)
                {
                    ABV2Debug.Combat("CE projectile " + __instance.def.defName + " origin "
                        + before + " (band " + r.bandFrom + ") -> " + __1 + " (band "
                        + r.bandTo + ") " + (r.viaOpening
                            ? "out of opening " + r.sol.opening
                            : r.solved ? "shooter's column (shell)"
                                : "shooter's column: NO PARKED SOLUTION")
                        + ", aim dist " + r.oldDist.ToString("0.0") + " -> "
                        + r.newDist.ToString("0.0")
                        + (r.fromCeiling
                            ? ", enters at the ceiling (height " + r.oldHeight.ToString("0.00")
                                + " -> " + r.newHeight.ToString("0.00") + ", angle "
                                + (angleBefore * Mathf.Rad2Deg).ToString("0.0") + " -> "
                                + (angle * Mathf.Rad2Deg).ToString("0.0") + " deg, vertical miss "
                                + r.alongBearing.ToString("+0.00;-0.00;0.00")
                                + " along the flight"
                                + (r.pulledBack ? ", entry pulled back" : "")
                                + ")"
                            : ""));
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band projectile origin");
            }
        }
    }

    /// <summary>
    /// SEAM 3b: INSTANT WEAPONS. A projectile whose props say <c>isInstant</c> (lasers and
    /// the like) is never launched: TryCastShot calls <c>ProjectileCE.RayCast</c>, which
    /// walks a ray from the origin it is given and resolves the hit on the spot. Seam 3 never
    /// saw these, so every cross-level laser shot was a ray along the shooter's own level
    /// toward a point translated onto it. Same remap, instant ballistics (a straight line).
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_ProjectileRayCast_ABCrossBand
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.ProjectileCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "RayCast" && p.Length >= 6
                    && p[0].ParameterType == typeof(Thing)
                    && p[2].ParameterType == typeof(Vector2)
                    && p[3].ParameterType == typeof(float)
                    && p[4].ParameterType == typeof(float)
                    && p[5].ParameterType == typeof(float))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null && ABCECompat.fIntendedTarget != null;
        }

        /// <summary>RayCast(launcher, verbProps, origin, shotAngle, shotRotation (degrees,
        /// converted inside), shotHeight, ...).</summary>
        private static void Prefix(Thing __instance, Thing __0, ref Vector2 __2,
            ref float __3, ref float __4, ref float __5)
        {
            try
            {
                Thing launcher = __0;
                if (__instance == null || launcher == null || !launcher.Spawned
                    || !ABCombatV2.Enabled)
                {
                    return;
                }
                Map map = launcher.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                Vector2 before = __2;
                // __5 is shotHeight, by ref: an instant shot fired down starts its ray at
                // the ceiling like any other round (see TryRemap).
                if (!ABCECompat.TryRemap(__instance, map, bands, ref __2, ref __3, ref __4,
                        ref __5, 0f, true, out ABCECompat.Remap r))
                {
                    return;
                }
                if (r.viaOpening)
                {
                    ABCECompat.fIgnoreRoof?.SetValue(__instance, true);
                    ABCECompat.ceOpeningEmergences++;
                }
                if (!r.solved)
                {
                    ABCECompat.ceLaunchUnsolved++;
                }
                ABCECompat.ceRayCastsRemapped++;
                if (ABV2Debug.LogCombat)
                {
                    ABV2Debug.Combat("CE ray " + __instance.def.defName + " origin " + before
                        + " (band " + r.bandFrom + ") -> " + __2 + " (band " + r.bandTo + ") "
                        + (r.viaOpening ? "out of opening " + r.sol.opening
                            : "shooter's column"));
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band instant shot");
            }
        }
    }

    /// <summary>
    /// SEAM 4: SUPPRESSION - the half of the high-ground model the user led with.
    ///
    /// CE applies flyover and impact suppression from the projectile, and by the time
    /// CompSuppressable.AddSuppression runs, the origin it receives is OUR REMAPPED cell -
    /// same band as the victim, band delta zero, a naive hook would never fire (our own
    /// remap would have neutralized it). The projectile's `launcher` still stands on the
    /// TRUE band, so the scale reads the launcher.
    ///
    /// Patched at ApplySuppression on the projectile (shape-validated: Pawn first, float
    /// multiplier second) so the multiplier scales BEFORE Suppressability stats - if CE
    /// renames it, Prepare() skips and the combat report flags the missing seam.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_ApplySuppression_ABHighGround
    {
        private static MethodBase target;

        private static MethodBase TargetMethod()
        {
            if (target != null)
            {
                return target;
            }
            Type t = ABCECompat.ProjectileCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "ApplySuppression" && p.Length >= 1
                    && p[0].ParameterType == typeof(Pawn)
                    && (p.Length == 1 || p[1].ParameterType == typeof(float)))
                {
                    ABCECompat.suppressionSeamFound = p.Length >= 2;
                    target = ABCECompat.suppressionSeamFound ? m : null;
                    return target;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static void Prefix(Thing __instance, Pawn __0, ref float __1)
        {
            try
            {
                if (__0 == null || !__0.Spawned || !ABCombatV2.Enabled)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(__0.Map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                Thing launcher = ABCECompat.fLauncher != null
                    ? ABCECompat.fLauncher.GetValue(__instance) as Thing
                    : null;
                if (launcher == null || !launcher.Spawned || launcher.Map != __0.Map)
                {
                    return;
                }
                int shooterBand = bands.BandOf(launcher.Position);
                int victimBand = bands.BandOf(__0.Position);
                float scale = ABCECompat.SuppressionScale(shooterBand, victimBand);
                if (scale != 1f)
                {
                    __1 *= scale;
                    ABCECompat.ceSuppressionScaled++;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE high-ground suppression");
            }
        }
    }

    /// <summary>
    /// SEAM 5: THE PLAYER'S FORCED TARGET ON A CE TURRET - the "out of range" a player sees
    /// when they order a machine gun or a mortar to fire at another level.
    ///
    /// ⚠ OUR VANILLA TURRET PATCH CANNOT REACH THIS ONE. <c>Building_TurretGunCE</c> derives
    /// from <c>Building_Turret</c>, NOT from <c>Building_TurretGun</c>, and declares its own
    /// <c>OrderAttack</c> - so §41's <c>Patch_BuildingTurretGun_ABBandLocalForcedTarget</c>,
    /// which binds a declared member of <c>Building_TurretGun</c>, never fires for a single
    /// turret on a CE install. CE's override repeats vanilla's two literal subtractions,
    ///
    ///     (targ.Cell - Position).LengthHorizontal &lt; verbProps.minRange   -&gt; "below minimum"
    ///     (targ.Cell - Position).LengthHorizontal &gt; verbProps.range       -&gt; "beyond maximum"
    ///
    /// which across bands is wrong in both directions at once: a target one level down and
    /// five cells over measures a whole Slot and clears a mortar's minimum range, while two
    /// bands apart on a tall stack exceeds even a mortar's 500 and is refused outright. The
    /// refusal is what players report, because the shot a colonist standing next to the
    /// turret can make by hand is refused when the turret is asked to make it.
    ///
    /// TWO HALVES, BECAUSE A WRONG NUMBER AND A MISSING OPENING ARE DIFFERENT ANSWERS:
    ///   * A pair we own that the solver REFUSES (no opening between the two levels, or past
    ///     the real range) is rejected here with vanilla's own message, naming which limit
    ///     failed. Letting CE's body accept it instead would park a forced target the verb
    ///     then declines to fire - a turret that sits and does nothing, which reads as broken
    ///     rather than as an order that was not accepted.
    ///   * A pair we own that the solver ACCEPTS runs CE's own body, unchanged, with the two
    ///     subtractions rewritten to band-local offsets. Everything else CE does there - the
    ///     world-map target reset, the fire-arc check, forcedTarget, the burst kickoff, the
    ///     hold-fire message - is CE's, verbatim, and stays CE's through any future edit to it.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_TurretOrderAttack_ABBandLocalRange
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.TurretCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "OrderAttack" && p.Length == 1
                    && p[0].ParameterType == typeof(LocalTargetInfo))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        /// <summary>Typed on <c>Building_Turret</c>, a vanilla type: CE's turret is one, and no
        /// CE type may appear in a signature in this assembly.</summary>
        private static bool Prefix(Building_Turret __instance, LocalTargetInfo targ)
        {
            // Pushed unconditionally so the finalizer's pop is always balanced; on a flat map
            // the scope resolves to null and the rewritten subtraction is vanilla's.
            ABCECompat.PushOrderScope(__instance != null ? __instance.Map : null);
            try
            {
                if (!targ.IsValid || __instance == null || !__instance.Spawned)
                {
                    return true;
                }
                Verb verb = __instance.AttackVerb;
                ABBandMap bands = ABBands.CompOf(__instance.Map);
                // ⚠ ONE LINE COVERING EVERY OUTCOME, INCLUDING "NOT OURS". Without it the
                // three ways this prefix can decline - never bound, same band, solver
                // refused - are indistinguishable from a log, and they need completely
                // different fixes. Build 0024 shipped without it and cost a whole test run.
                //
                // ⚠ EVALUATED ONCE. Run #12 logged `owns=True` and then NEITHER the accept
                // nor the refuse line, which is a path this method does not have. The first
                // suspect was this predicate being asked twice and answering differently;
                // reading OwnsPair showed it is pure, so that was wrong - but a predicate
                // reported in one breath and branched on in another is indefensible anyway,
                // and leaving it would keep it on the suspect list for free.
                bool owns = verb != null
                    && ABCombatV2.OwnsPair(verb, __instance.Position, targ);
                if (ABLog.DevEnabled)
                {
                    ABV2Debug.Combat("CE turret order: " + __instance.LabelShortCap
                        + " at " + __instance.Position
                        + " (band " + (bands != null ? bands.BandOf(__instance.Position) : -1)
                        + ") -> " + targ.Cell
                        + " (band " + (bands != null ? bands.BandOf(targ.Cell) : -1) + ")"
                        + " | verb=" + (verb == null ? "NULL" : verb.GetType().Name)
                        + " range=" + (verb == null ? "?" : verb.verbProps.range.ToString("0.0"))
                        + " min=" + (verb == null ? "?" : verb.verbProps.minRange.ToString("0.0"))
                        + " | owns=" + owns);
                }
                if (!owns)
                {
                    return true; // same band, or not ours: CE is correct as written
                }
                bool solved = ABCombatV2.TrySolve(verb, __instance.Position, targ,
                    out ABShotSolution sol);
                ABV2Debug.Combat("CE turret order: solver returned " + solved
                    + " for " + __instance.LabelShortCap + " -> " + targ.Cell);
                if (solved)
                {
                    ABV2Debug.Combat("CE turret " + __instance.LabelShortCap + " forced target "
                        + targ.Cell + " accepted, dist " + sol.distance.ToString("0.0")
                        + (sol.overhead ? " (overhead)" : " via opening " + sol.opening));
                    return true;
                }
                // Refused. Say which limit failed, in the game's own words.
                float horizontal = (bands.Translate(targ.Cell,
                    bands.BandOf(__instance.Position)) - __instance.Position).LengthHorizontal;
                bool tooClose = horizontal < verb.verbProps.EffectiveMinRange(targ, __instance);
                ABV2Debug.Combat("CE turret " + __instance.LabelShortCap + " forced target "
                    + targ.Cell + " REFUSED: band-local dist " + horizontal.ToString("0.0")
                    + (tooClose ? " is inside minimum range" : "")
                    + ", solver found no shot (no opening between the levels, or past range)");
                Messages.Message(
                    (tooClose ? "MessageTargetBelowMinimumRange" : "MessageTargetBeyondMaximumRange")
                        .Translate(),
                    __instance, MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            catch (Exception e)
            {
                // ⚠ UNCONDITIONAL, AND NOT ONLY VIA THE GUARD. ABGuard.Disable logs at
                // Log.Error the FIRST time a switch trips and is silent on every later throw,
                // so a subsystem already shut down swallows everything after it - which is
                // exactly the shape of "a decision went missing" that run #12 could not
                // explain. One line here costs nothing and closes that blind spot.
                Log.WarningOnce(ABLog.Tag + " CE turret forced-target prefix threw: "
                    + e.GetType().Name + ": " + e.Message, 0x2B10D1);
                ABGuard.Disable(ABGuard.Combat, e, "CE turret cross-band forced target");
            }
            return true;
        }

        private static void Finalizer()
        {
            ABCECompat.PopOrderScope();
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            // Exactly two: the minimum-range test and the maximum-range test. Nothing else in
            // CE's body subtracts one cell from another.
            return ABCECompat.RewriteCellSubtraction(instructions,
                "Building_TurretGunCE.OrderAttack", 2);
        }
    }

    /// <summary>
    /// SEAM 6: CE'S ARC OF FIRE. <c>CompFireArc.WithinFireArc</c> is the one predicate that
    /// decides whether a turret with a restricted arc may engage a target, and it is
    ///
    ///     Vector3.SignedAngle(forward.RotatedBy(parent.Rotation.AsAngle),
    ///                         (tgt.CenterVector3 - parent.DrawPos).Yto0(), Vector3.up)
    ///
    /// - a bearing taken from the raw difference of two map positions. Across bands that
    /// difference is dominated by ±Slot on z, so every target on another level reads as due
    /// north or due south whatever its real bearing, and a turret with anything less than a
    /// full circle refuses nearly all of them. It gates three separate things: the player's
    /// forced target (<c>OrderAttack</c> resets the target outright), the automatic scan
    /// (<c>IsValidTarget</c>), and the per-tick check that drops a target which has left the
    /// arc - so the visible symptom is a turret that will not accept, will not acquire, and
    /// drops what it had.
    ///
    /// Localising the target cell into the turret's own band makes the bearing the one the
    /// player sees on screen, which is the bearing the arc was drawn against. The thing is
    /// replaced by its cell, so a multi-cell target loses its true centre - the same
    /// documented trade the accuracy seam makes, and well under a degree at any range an arc
    /// is meaningful at.
    ///
    /// Typed on <c>ThingComp</c> (vanilla) rather than the comp's own class, for the
    /// no-foreign-types rule; <c>parent</c> is a public field on it.
    /// </summary>
    [HarmonyPatch]
    public static class Patch_CE_FireArc_ABBandLocalBearing
    {
        private static MethodBase TargetMethod()
        {
            Type t = ABCECompat.FireArcCE;
            if (t == null)
            {
                return null;
            }
            foreach (MethodInfo m in AccessTools.GetDeclaredMethods(t))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "WithinFireArc" && p.Length == 1
                    && p[0].ParameterType == typeof(LocalTargetInfo))
                {
                    return m;
                }
            }
            return null;
        }

        private static bool Prepare()
        {
            return TargetMethod() != null;
        }

        private static void Prefix(ThingComp __instance, ref LocalTargetInfo __0)
        {
            try
            {
                if (!__0.IsValid || !ABCombatV2.Enabled)
                {
                    return;
                }
                Thing parent = __instance != null ? __instance.parent : null;
                if (parent == null || !parent.Spawned)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(parent.Map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                int myBand = bands.BandOf(parent.Position);
                if (bands.BandOf(__0.Cell) == myBand)
                {
                    return;
                }
                __0 = new LocalTargetInfo(bands.Translate(__0.Cell, myBand));
                ABCECompat.ceFireArcsLocalized++;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band fire arc");
            }
        }
    }
}
