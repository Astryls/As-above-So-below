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
    ///   2. AIM SPACE localized (ShiftVecReportFor's distance cell + ShiftTarget's aim
    ///      vector - CE's bearing and ballistic angle both come from these),
    ///   3. ORIGIN remapped into the target's band at ProjectileCE.Launch, so the round
    ///      flies band-locally where the target actually is - collisions, suppression and
    ///      impact all land on the right level. The relay draws it through ceiling holes
    ///      like any other round (it is registered as a Thing; the relay was retyped for
    ///      exactly this).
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

        internal static bool suppressionSeamFound;

        // Observe-only counters for `AB2: combat report`.
        public static int ceShotsSolved;

        public static int ceShotsDenied;

        public static int ceOriginsRemapped;

        public static int ceSuppressionScaled;

        public static int ceHighGroundShots;

        public static int ceTurretOrdersLocalized;

        public static int ceFireArcsLocalized;

        public static void ResetCounters()
        {
            ceShotsSolved = 0;
            ceShotsDenied = 0;
            ceOriginsRemapped = 0;
            ceSuppressionScaled = 0;
            ceHighGroundShots = 0;
            ceTurretOrdersLocalized = 0;
            ceFireArcsLocalized = 0;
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
                + (suppressionSeamFound ? "" : " | ⚠ suppression seam MISSING (CE renamed it)");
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
            if (tShiftVecReport != null)
            {
                fCover = AccessTools.Field(tShiftVecReport, "cover");
                fSmoke = AccessTools.Field(tShiftVecReport, "smokeDensity");
                fSway = AccessTools.Field(tShiftVecReport, "swayDegrees");
                fSpread = AccessTools.Field(tShiftVecReport, "spreadDegrees");
            }
            if (tProjectileCE != null)
            {
                fLauncher = AccessTools.Field(tProjectileCE, "launcher");
            }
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
    }

    /// <summary>
    /// SEAM 1: shot legality. Same permit/deny logic as the vanilla bridge, at CE's own
    /// chokepoint. CE's CanHitTargetFrom (player targeting + AI) and TryCastShot both call
    /// this, so one prefix gates everything - and the DENY branch matters just as much as
    /// under vanilla, because CE's fallthrough also decides on raw distance (§41c).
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
                if (ABCombatV2.TrySolve(__instance, root, targ, out ABShotSolution sol))
                {
                    // targetPos stays the target's REAL centre: TryCastShot feeds it to the
                    // aim pipeline, and the two patches below localize it there. The line's
                    // Source is the spawn cell, exactly like vanilla.
                    targetPos = targ.HasThing
                        ? targ.Thing.TrueCenter()
                        : targ.Cell.ToVector3Shifted();
                    resultingLine = new ShootLine(root, targ.Cell);
                    ABCombatRelay.RecordSolution(__instance.caster, targ.Cell, sol);
                    ABCECompat.ceShotsSolved++;
                    ABV2Debug.Combat("CE shootline OK " + __instance.caster.LabelShortCap
                        + " " + root + " -> " + targ.Cell
                        + (sol.overhead ? " (overhead)" : " via " + sol.opening));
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
    /// bands - every accuracy factor then reads a 128-cell shot) and walks cover/smoke along
    /// the raw line through the gutter. Localize the cell going in; going out, strip the
    /// fabricated cover and smoke (§41k's lesson verbatim: the localized walk samples the
    /// SHOOTER's band, and those covers are not decoration - CE aims around them) and apply
    /// the HIGH-GROUND accuracy bonus when the shooter stands above the target.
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
                && ABCECompat.fSpread != null;
        }

        private static void Prefix(Verb __instance, ref LocalTargetInfo target,
            ref IntVec3 targetCell, out int __state)
        {
            // __state: 0 = not ours; +1 = shooter above target; -1 = below; 2 = level but
            // cross-band (cannot happen, kept for the compiler's peace of mind).
            __state = 0;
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
                int targetBand = bands.BandOf(targetCell);
                if (casterBand == targetBand)
                {
                    return;
                }
                __state = casterBand > targetBand ? 1 : -1;
                IntVec3 local = bands.Translate(targetCell, casterBand);
                targetCell = local;
                // The report reads the target's THING for lean offsets; a localized CELL
                // keeps the distance honest and drops the lean nuance - documented trade,
                // same as §41k made for posture before its repair. CE's report is a CLASS,
                // so the postfix repairs directly instead of box/unbox.
                target = new LocalTargetInfo(local);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band shift report");
            }
        }

        private static void Postfix(object __result, int __state)
        {
            if (__state == 0 || __result == null)
            {
                return;
            }
            try
            {
                // No fabricated cover or smoke from the shooter's own band: across levels
                // the OPENING is the cover model (§41a's drift cone), and CE would otherwise
                // aim around furniture the shot never crosses.
                ABCECompat.fCover.SetValue(__result, null);
                ABCECompat.fSmoke.SetValue(__result, 0f);
                if (__state > 0)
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
    /// SEAM 3: the origin remap. The parked solution from seam 1 carries the band pair;
    /// when this launch belongs to it (same tick, origin on the solved root band), the 2D
    /// origin moves into the TARGET's band and the round flies band-locally where the
    /// target lives - collisions, suppression and impact all on the correct level. Also
    /// registers with the relay, which draws it through ceiling holes like any round.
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
            foreach (MethodInfo m in t.GetMethods(AccessTools.all))
            {
                ParameterInfo[] p = m.GetParameters();
                if (m.Name == "Launch" && p.Length == 8
                    && p[1].ParameterType == typeof(Vector2))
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

        private static void Prefix(Thing __instance, Thing launcher, ref Vector2 origin)
        {
            try
            {
                if (launcher == null || !launcher.Spawned || !ABCombatV2.Enabled)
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
                IntVec3 originCell = new IntVec3(Mathf.FloorToInt(origin.x), 0,
                    Mathf.FloorToInt(origin.y));
                if (!originCell.InBounds(map))
                {
                    return;
                }
                int bandFrom = bands.BandOf(originCell);
                if (!ABCombatRelay.TryPeekSolutionFor(bandFrom, out ABShotSolution sol))
                {
                    return; // not a cross-band cast this tick: vanilla-CE behaviour
                }
                origin = new Vector2(origin.x,
                    origin.y + (sol.targetBand - sol.rootBand) * bands.Slot);
                ABCECompat.ceOriginsRemapped++;
                ABCombatRelay.Register(__instance, launcher, sol.rootBand, sol.targetBand, sol);
                ABV2Debug.Combat("CE projectile origin remapped band " + sol.rootBand + " -> "
                    + sol.targetBand + " at " + origin);
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "CE cross-band projectile origin");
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
