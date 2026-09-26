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
    /// V2 combat GEOMETRY.
    ///
    /// ABCombatV2 answers "may this shot happen"; this file answers "where is the target,
    /// for the purposes of maths and rendering". They are separate because everything here
    /// shares one failure mode: vanilla measures from the target's REAL cell, which for a
    /// cross-band target is a full Slot (256 cells) away. That single fact produced every
    /// symptom at once - the pawn aiming due south, the gun sprite pointing at the floor,
    /// and shots that connect on paper but always miss because accuracy is computed over
    /// 256 cells.
    ///
    /// The fix is uniform: translate the target into the shooter's own band before any
    /// distance or angle is taken. Bands are aligned 1:1, so the translated position is the
    /// honest horizontal bearing and separation.
    /// </summary>
    public static class ABCombatGeometry
    {
        /// <summary>Target position as the shooter should perceive it: same band, true
        /// horizontal offset. Returns false when no translation applies.</summary>
        public static bool TryLocalize(Thing shooter, IntVec3 targetCell, out IntVec3 localized)
        {
            localized = targetCell;
            if (shooter == null || !shooter.Spawned || !ABCombatV2.Enabled)
            {
                return false;
            }
            ABBandMap bands = ABBands.CompOf(shooter.Map);
            if (bands == null || !bands.Banded)
            {
                return false;
            }
            int bandShooter = bands.BandOf(shooter.Position);
            if (bands.BandOf(targetCell) == bandShooter)
            {
                return false;
            }
            localized = bands.Translate(targetCell, bandShooter);
            return true;
        }

        /// <summary>Vector3 form, for render maths.</summary>
        public static bool TryLocalize(Thing shooter, Vector3 worldPos, out Vector3 localized)
        {
            localized = worldPos;
            if (shooter == null || !shooter.Spawned || !ABCombatV2.Enabled)
            {
                return false;
            }
            ABBandMap bands = ABBands.CompOf(shooter.Map);
            if (bands == null || !bands.Banded)
            {
                return false;
            }
            int bandShooter = bands.BandOf(shooter.Position);
            int bandTarget = bands.BandOf(worldPos.ToIntVec3());
            if (bandTarget == bandShooter)
            {
                return false;
            }
            localized = new Vector3(worldPos.x, worldPos.y,
                worldPos.z + (bandShooter - bandTarget) * bands.Slot);
            return true;
        }
    }

    /// <summary>
    /// ACCURACY, WITH THE REAL TARGET.
    ///
    /// Vanilla's <c>HitReportFor</c> opens with <c>distance = (cell - caster.Position)
    /// .LengthHorizontal</c>, which across bands is a whole Slot: every cross-band shot was
    /// resolved as if fired 128-256 cells away, far past any weapon's falloff. That one
    /// subtraction is the only raw-geometry read in the method that this patch has to own;
    /// it is rewritten to the band-local offset (the target carried onto the shooter's level),
    /// so the accuracy distance is exactly the one both pawns would have on a single floor.
    ///
    /// ⚠⚠ THE PREVIOUS VERSION REWROTE THE TARGET INSTEAD, AND THAT COST FIVE THINGS.
    /// It replaced the target with a bare cell on the shooter's band, which fixed the distance
    /// and poisoned everything else HitReportFor derives from the target: the covers (a ghost
    /// column's furniture), target size, posture, Ideology's lit/dark offsets (a cell is never
    /// "outdoors and dark") and the roof half of the weather test (the ghost cell's roof, not
    /// the target's). A postfix put size and posture back and EMPTIED THE COVERS, so every
    /// cross-band shot ignored cover outright (card #849) and darkness silently never applied.
    /// Rewriting only the distance leaves the target real, so all five come out of vanilla's
    /// own code - and cover now comes out RIGHT, because CoverUtility itself is band-aware
    /// (ABCombatCover).
    ///
    /// The distance swap needs the map, which a two-cell subtraction does not carry: the
    /// prefix parks it and the finalizer restores whatever was parked before (a report built
    /// inside another report's call stack gets its own scope back intact).
    ///
    /// SMOKE is the one input the swap cannot fix. Vanilla walks the ShootLine's cells for
    /// blind smoke, and a cross-band line runs through the gutter and every level between.
    /// The postfix re-walks the two segments the round actually flies - shooter to the
    /// opening on the shooter's level, opening to target on the target's - and writes the
    /// factor vanilla would have written for that path.
    /// </summary>
    [HarmonyPatch(typeof(ShotReport), nameof(ShotReport.HitReportFor))]
    public static class Patch_ShotReport_ABBandLocalDistance
    {
        /// <summary>By-ref access to the private smoke factor: no boxing, no reflection per
        /// report (the tooltip builds one every frame). Null if a future build renames the
        /// field; the smoke re-walk then stands down and the distance swap is unaffected.</summary>
        private static readonly AccessTools.StructFieldRef<ShotReport, float> GasRef = MakeGasRef();

        private static AccessTools.StructFieldRef<ShotReport, float> MakeGasRef()
        {
            FieldInfo f = AccessTools.Field(typeof(ShotReport), "factorFromCoveringGas");
            return f == null ? null : AccessTools.StructFieldRefAccess<ShotReport, float>(f);
        }

        [ThreadStatic]
        private static Map scopeMap;

        /// <summary>False when the transpiler found no distance subtraction; the prefix then
        /// stands down and accuracy across levels reads the raw Slot (logged once).</summary>
        private static bool armed;

        // Observe-only, for `AB2: combat report`.
        public static int localizedReports;

        public static int smokeRewalks;

        public static string CounterReport()
        {
            return "shotReport: localized=" + localizedReports + " smokeRewalks=" + smokeRewalks
                + (armed ? "" : " [distance swap NOT ARMED]");
        }

        public static void ResetCounters()
        {
            localizedReports = 0;
            smokeRewalks = 0;
        }

        /// <summary>
        /// Drop-in for the first <c>IntVec3.op_Subtraction</c> in HitReportFor. Returns the
        /// offset from <paramref name="b"/> (the caster) to <paramref name="a"/> (the target)
        /// measured inside the caster's band; vanilla's subtraction outside the scope, on a
        /// flat map, and for any pair on one band.
        ///
        /// Public because the rewritten vanilla method has to call it.
        /// </summary>
        public static IntVec3 ShotDelta(IntVec3 a, IntVec3 b)
        {
            Map map = scopeMap;
            if (map == null)
            {
                return a - b;
            }
            ABBandMap bands = ABBands.CompOf(map);
            if (bands == null || !bands.Banded || !a.InBounds(map) || !b.InBounds(map))
            {
                return a - b;
            }
            int bandB = bands.BandOf(b);
            if (bands.BandOf(a) == bandB || bands.InGutter(a) || bands.InGutter(b))
            {
                return a - b;
            }
            localizedReports++;
            return bands.Translate(a, bandB) - b;
        }

        private static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo sub = AccessTools.Method(typeof(IntVec3), "op_Subtraction",
                new[] { typeof(IntVec3), typeof(IntVec3) });
            MethodInfo ours = AccessTools.Method(typeof(Patch_ShotReport_ABBandLocalDistance),
                nameof(ShotDelta));
            List<CodeInstruction> code = new List<CodeInstruction>(instructions);
            // Reset per pass: Harmony re-runs every transpiler on this method each time any
            // mod adds a patch to it, and the flag has to describe the CURRENT body.
            armed = false;
            // ⚠ THE FIRST SUBTRACTION ONLY. It is the distance line, the method's opening
            // statement. Anything further down that a future version adds is not ours to
            // re-measure without reading it first.
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].opcode == OpCodes.Call && (code[i].operand as MethodInfo) == sub)
                {
                    code[i].operand = ours;
                    armed = true;
                    break;
                }
            }
            if (!armed)
            {
                Log.WarningOnce(ABLog.Tag + " shot report: no distance subtraction found in"
                    + " ShotReport.HitReportFor; accuracy across levels will read the whole"
                    + " stack as range, and smoke along a cross-level shot is not re-walked.",
                    0x2B10F8);
            }
            return code;
        }

        private static void Prefix(Thing caster, out Map __state)
        {
            __state = scopeMap;
            scopeMap = null;
            try
            {
                if (armed && caster != null && caster.Spawned && ABCombatV2.Enabled
                    && ABBands.Banded(caster.Map))
                {
                    scopeMap = caster.Map;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 shot report scope");
            }
        }

        private static void Postfix(Thing caster, Verb verb, LocalTargetInfo target,
            ref ShotReport __result)
        {
            try
            {
                Map map = scopeMap;
                if (map == null || verb == null || !target.IsValid || GasRef == null)
                {
                    return;
                }
                // Vanilla counts smoke only when TryFindShootLineFromTo(caster.Position,
                // target) found a line, range included, and writes an Invalid line when it
                // did not. Out of range therefore means factor 1, as on one floor.
                if (!__result.ShootLine.Source.IsValid)
                {
                    return;
                }
                ABBandMap bands = ABBands.CompOf(map);
                IntVec3 root = caster.Position;
                if (bands == null || bands.BandOf(root) == bands.BandOf(target.Cell))
                {
                    return;
                }
                // Vanilla's own exemption: a unique weapon that ignores accuracy maluses never
                // loses accuracy to smoke, so its factor is already the right 1.
                if (verb.EquipmentSource != null
                    && verb.EquipmentSource.TryGetComp(out CompUniqueWeapon unique)
                    && unique.IgnoreAccuracyMaluses)
                {
                    return;
                }
                // The shot the report describes - vanilla walks the line it got from
                // TryFindShootLineFromTo(caster.Position, target), which is this, with the
                // same range limits (the gate above already says vanilla found it in range).
                // Same limits means the same shaft cache key, so this is a hit for mortars as
                // well as direct fire (asking with ignoreRange missed and thrashed the slot
                // for overhead verbs; review 66).
                if (!ABCombatV2.TrySolve(verb, root, target, out ABShotSolution sol,
                        out IntVec3 source, out IntVec3 dest))
                {
                    return; // no line: vanilla left the factor at 1, which is right
                }
                bool smoke = SolvedLineHasSmoke(map, bands, sol, source, dest);
                smokeRewalks++;
                GasRef(ref __result) = smoke ? 0.7f : 1f;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 shot report smoke walk");
            }
        }

        private static void Finalizer(Map __state)
        {
            scopeMap = __state;
        }

        /// <summary>
        /// Blind smoke anywhere along a solved cross-level shot: source to the opening on the
        /// shooter's level, then the opening to dest on the target's. A shell has no opening;
        /// the smoke that matters is on the target's level, along the bearing it comes in on.
        /// One walk for the hit roll (above) and for acquisition's line-of-sight test
        /// (ABCombatAcquisition calls it here), so the two can never disagree about a smokescreen.
        /// </summary>
        internal static bool SolvedLineHasSmoke(Map map, ABBandMap bands, ABShotSolution sol,
            IntVec3 source, IntVec3 dest)
        {
            int bandFrom = bands.BandOf(source);
            int bandTo = bands.BandOf(dest);
            if (sol.overhead || !sol.opening.IsValid)
            {
                return LineHasSmoke(map, bands.Translate(source, bandTo), dest);
            }
            return LineHasSmoke(map, source, bands.Translate(sol.opening, bandFrom))
                || LineHasSmoke(map, bands.Translate(sol.opening, bandTo), dest);
        }

        /// <summary>Vanilla's test, on one band-local segment: any blind smoke on the
        /// ShootLine's points, both ends included. A one-cell segment (a shooter standing on
        /// the opening's own column) is that one cell, exactly as vanilla counts smoke on the
        /// shooter's own cell.</summary>
        private static bool LineHasSmoke(Map map, IntVec3 from, IntVec3 to)
        {
            foreach (IntVec3 c in new ShootLine(from, to).Points())
            {
                if (c.InBounds(map) && c.AnyGas(map, GasType.BlindSmoke))
                {
                    return true;
                }
            }
            return false;
        }
    }

    // ⚠ TOMBSTONE - `Patch_ShotReport_ABCrossBandDistance` LIVED HERE until the cover pass
    // (card #849). It localized the TARGET into the shooter's band and emptied the covers;
    // see the banner above for what that cost. Do not reinstate a target rewrite: every
    // factor HitReportFor reads off the target is right when the target is real.

    /// <summary>
    /// THE GUN SPRITE. PawnRenderUtility takes the aim angle straight from
    /// stance_Busy.focusTarg's draw position, which for a cross-band target sits a whole
    /// band away - so the weapon renders pointing straight down the map regardless of where
    /// the shaft actually is. Pawn_RotationTracker was patched separately (that is which way
    /// the BODY faces); this is the weapon.
    /// </summary>
    [HarmonyPatch(typeof(PawnRenderUtility), nameof(PawnRenderUtility.DrawEquipmentAndApparelExtras))]
    public static class Patch_PawnRenderUtility_ABAimAngle
    {
        private static Stance_Busy patched;

        private static LocalTargetInfo saved;

        /// <summary>Put the stance back. Idempotent, and safe to call when the swap never
        /// happened: writing the saved value over itself is a no-op.</summary>
        private static void Restore()
        {
            if (patched != null)
            {
                patched.focusTarg = saved;
                patched = null;
            }
        }

        private static void Prefix(Pawn pawn)
        {
            // Restore, do NOT just null the field. The old code opened with `patched = null`,
            // which DISCARDS a pending restore rather than deferring it - so if the previous
            // pawn's draw never got its restore, its focusTarg stayed permanently rewritten.
            Restore();
            try
            {
                Stance_Busy stance = pawn?.stances?.curStance as Stance_Busy;
                if (stance == null || !stance.focusTarg.IsValid)
                {
                    return;
                }
                if (!ABCombatGeometry.TryLocalize(pawn, stance.focusTarg.Cell, out IntVec3 local))
                {
                    return;
                }
                // Swap for the duration of the draw only, and restore in the postfix - the
                // stance is live game state, not render state.
                patched = stance;
                saved = stance.focusTarg;
                stance.focusTarg = new LocalTargetInfo(local);
            }
            catch
            {
                Restore();
            }
        }

        /// <summary>
        /// ⚠ A FINALIZER, NOT A POSTFIX, AND THE DIFFERENCE IS NOT COSMETIC.
        ///
        /// Harmony does not run postfixes when the original method THROWS - it runs
        /// finalizers. This prefix mutates <c>stance.focusTarg</c>, which is LIVE COMBAT
        /// STATE and not render state, so a single exception anywhere inside
        /// DrawEquipmentAndApparelExtras (a bad graphic, another mod's postfix, a null
        /// apparel) used to leave that pawn permanently aiming at a band-translated cell -
        /// silently, with no error attributable to us, and surviving until the stance ended.
        ///
        /// The general rule this is an instance of: if a patch takes a lock on game state in
        /// a prefix, the release belongs in a finalizer. A postfix is a happy-path hook.
        /// </summary>
        private static void Finalizer()
        {
            Restore();
        }
    }

    /// <summary>
    /// THE AIM PIE - the fifth consumer of the raw target cell, arriving exactly as
    /// ABCombatV2's banner predicted ("there is no fifth symptom class; if a new one
    /// appears, it is a fifth consumer of the raw cell that has not been found yet").
    ///
    /// Stance_Warmup.StanceDraw hands GenDraw.DrawAimPie the live focusTarg, and the pie's
    /// facing comes from target.Thing.DrawPos - the cross-band target's REAL position, a
    /// whole Slot away. So the gun sprite (localized by the focusTarg swap above) points at
    /// the target as rendered while the warmup pie points through the stack, due north or
    /// south: "the aiming time indicator doesn't follow the weapon".
    ///
    /// Localizing the target cell makes vanilla take its cell branch
    /// ((cell - shooter.Position).AngleFlat), the honest on-screen bearing. Dropping
    /// DrawPos for Cell costs sub-cell precision, bounded by one cell and invisible in a
    /// pie arc. Runs every frame while a warming pawn is selected: two band reads and a
    /// translate, nothing allocated.
    /// </summary>
    [HarmonyPatch(typeof(GenDraw), nameof(GenDraw.DrawAimPie))]
    public static class Patch_GenDraw_ABCrossBandAimPie
    {
        private static void Prefix(Thing shooter, ref LocalTargetInfo target)
        {
            try
            {
                if (shooter == null || !target.IsValid)
                {
                    return;
                }
                if (ABCombatGeometry.TryLocalize(shooter, target.Cell, out IntVec3 local))
                {
                    target = new LocalTargetInfo(local);
                }
            }
            catch
            {
                // The pie is cosmetic; never let it break the draw loop.
            }
        }
    }
}
