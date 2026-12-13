using System;
using System.Collections.Generic;
using System.Reflection;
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

        internal static LocalTargetInfo GameplayFocus(Stance_Busy stance)
            => patched == stance ? saved : stance.focusTarg;

        // The previous draw stays live during a nested draw. Harmony keeps this
        // value on the call stack and runs the finalizer even on an exception.
        private struct DrawState
        {
            public Stance_Busy stance;
            public Stance_Busy previous;
            public LocalTargetInfo previousFocus;
        }

        private static void Prefix(Pawn pawn, out DrawState __state)
        {
            __state = default;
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
                __state = new DrawState { stance = stance, previous = patched, previousFocus = saved };
                patched = stance;
                saved = stance.focusTarg;
                stance.focusTarg = new LocalTargetInfo(local);
            }
            catch
            {
                Restore(ref __state);
            }
        }

        private static void Restore(ref DrawState state)
        {
            if (state.stance == null)
                return;

            state.stance.focusTarg = saved;
            patched = state.previous;
            saved = state.previousFocus;
            state = default;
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
        private static void Finalizer(ref DrawState __state)
        {
            Restore(ref __state);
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
