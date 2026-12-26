using System;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// JUMPING BETWEEN LEVELS - jump packs, and every ability that flies a pawn to a cell.
    ///
    /// This rides entirely on ABShaft, and that is the point: a jump through a hole in the
    /// floor is the same geometry question as a shot through it. Is there an opening, is it in
    /// range, is there line of sight to it. So there is no second solver here, only three
    /// small repairs where the jump path measures things for itself instead of asking a verb.
    ///
    /// ⚠ AND THE PLAYER-FACING HALF OF THIS FEATURE IS NOT IN THIS FILE. Being able to point
    /// at an open-air cell and have it mean "the floor I can see through it" is
    /// Patch_GenUI_ABTargetsAtSeeThrough's cell substitution. By the time anything here runs,
    /// the target is already a real standable cell on another band - which is why
    /// JumpUtility.ValidJumpTarget needs no patch at all. It refuses open air (Impassable),
    /// and it is right to: nothing may LAND in the void. The air cell was never the
    /// destination, it was the aperture.
    ///
    /// ⚠ WALKING INTO AIR STILL DOES NOTHING, DELIBERATELY. Open air is Impassable, so vanilla
    /// already refuses to path into it, and there is no fall system to catch a pawn that
    /// stepped off a ledge. A jump is a decision; a fall would be a consequence, and the mod
    /// does not model consequences yet.
    /// </summary>
    public static class ABBandLeap
    {
        public static int crossBandJumps;

        public static void ResetCounters()
        {
            crossBandJumps = 0;
        }

        public static string CounterReport()
        {
            return "leaps: crossBand=" + crossBandJumps;
        }
    }

    /// <summary>
    /// REPAIR 1: the range and sight test.
    ///
    /// <c>Verb_Jump.CanHitTargetFrom</c> does not chain to <c>Verb.CanHitTargetFrom</c> - it
    /// forwards to <c>JumpUtility.CanHitTargetFrom</c>, which is two raw lines:
    /// <c>pawn.Position.DistanceToSquared(cell)</c> against range, then a flat
    /// <c>GenSight.LineOfSight</c>. Neither knows what a band is, so the shoot-line patch that
    /// covers every other ranged verb never sees a jump at all. That is why jump packs stayed
    /// single-level while shooting worked.
    ///
    /// ⚠ THIS IS THE SAME LESSON AS §37's MECH COMMAND RANGE, in a different subsystem: a
    /// helper that reimplements a range check rather than delegating to the verb is invisible
    /// to a patch on the verb. When a feature works for shooting and not for its sibling,
    /// look for a private distance test, not for a missing flag.
    /// </summary>
    [HarmonyPatch(typeof(JumpUtility), nameof(JumpUtility.CanHitTargetFrom))]
    public static class Patch_JumpUtility_ABCrossBandRange
    {
        private static bool Prefix(Pawn pawn, IntVec3 root, LocalTargetInfo targ, float range,
            ref bool __result)
        {
            try
            {
                if (pawn == null || !pawn.Spawned || !ABCombatV2.Enabled || !targ.IsValid)
                {
                    return true;
                }
                ABBandMap bands = ABBands.CompOf(pawn.Map);
                if (bands == null || !bands.Banded)
                {
                    return true;
                }
                if (bands.BandOf(root) == bands.BandOf(targ.Cell))
                {
                    return true; // one level: vanilla's maths is correct and cheaper
                }
                __result = ABShaft.HasDirectLine(pawn.Map, root, targ.Cell, range);
                return false;
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Combat, e, "V2 cross-band jump range");
            }
            return true;
        }
    }

    /// <summary>
    /// Flight time between floors. Vanilla measures the leap in raw map cells, where floors
    /// lie a whole Slot apart. MakeFlyer despawns the pawn, so the distance is taken before it.
    /// </summary>
    [HarmonyPatch(typeof(PawnFlyer), nameof(PawnFlyer.MakeFlyer))]
    public static class Patch_PawnFlyer_ABFlightDistance
    {
        private static readonly AccessTools.FieldRef<PawnFlyer, float> FlightDistanceRef =
            AccessTools.FieldRefAccess<PawnFlyer, float>("flightDistance");

        private static void Prefix(Pawn pawn, IntVec3 destCell, out float __state)
        {
            __state = 0f;
            Map map = pawn.Spawned ? pawn.Map : null;
            ABBandMap bands = map != null ? ABBands.CompOf(map) : null;
            if (bands != null && bands.Banded && destCell.InBounds(map)
                && bands.BandOf(pawn.Position) != bands.BandOf(destCell))
            {
                __state = ABShaft.CrossBandDistance(bands, pawn.Position, destCell);
            }
        }

        private static void Postfix(float __state, PawnFlyer __result)
        {
            if (__state > 0f && __result != null)
            {
                FlightDistanceRef(__result) = __state;
                ABBandLeap.crossBandJumps++;
            }
        }
    }

    /// <summary>
    /// A leap between floors stays on its starting floor until its line crosses the opening,
    /// then carries on from the same spot on the next one. The flyer keeps its real start and
    /// destination; while it works out its position, both are moved to the floor it is on now.
    /// </summary>
    [HarmonyPatch(typeof(PawnFlyer), "RecomputePosition")]
    public static class Patch_PawnFlyer_ABFlyAcrossFloors
    {
        private static void Prefix(PawnFlyer __instance, ref Vector3 ___startVec, ref IntVec3 ___destCell,
            int ___ticksFlying, int ___ticksFlightTime, int ___positionLastComputedTick,
            out (Vector3 start, IntVec3 dest)? __state)
        {
            __state = null;
            if (___positionLastComputedTick == ___ticksFlying || !__instance.Spawned)
            {
                return;
            }
            ABBandMap bands = ABBands.CompOf(__instance.Map);
            if (bands == null || !bands.Banded)
            {
                return;
            }
            int from = bands.BandOf(___startVec.ToIntVec3());
            int to = bands.BandOf(___destCell);
            if (from == to)
            {
                return;
            }
            __state = (___startVec, ___destCell);
            float progress = __instance.def.pawnFlyer.Worker.AdjustedProgress((float)___ticksFlying / ___ticksFlightTime);
            // The line crosses floor k of n at (2k + 1) / 2n of the way, as in ABShaft.
            int levels = Mathf.Abs(to - from);
            int crossed = Mathf.Clamp(Mathf.FloorToInt(progress * levels + 0.5f), 0, levels);
            int band = to > from ? from + crossed : from - crossed;
            ___startVec.z += (band - from) * bands.Slot;
            ___destCell.z += (band - to) * bands.Slot;
        }

        private static void Finalizer(ref Vector3 ___startVec, ref IntVec3 ___destCell,
            (Vector3 start, IntVec3 dest)? __state)
        {
            if (__state != null)
            {
                (___startVec, ___destCell) = __state.Value;
            }
        }
    }

    /// <summary>
    /// On landing the game reports where the leap started, and the Devourer turns to face away
    /// from there. Give it the same spot on the landing floor, so the direction is right.
    /// </summary>
    [HarmonyPatch(typeof(PawnFlyer), "RespawnPawn")]
    public static class Patch_PawnFlyer_ABLandingOrigin
    {
        private static void Prefix(PawnFlyer __instance, ref Vector3 ___startVec, IntVec3 ___destCell)
        {
            ABBandMap bands = __instance.Spawned ? ABBands.CompOf(__instance.Map) : null;
            if (bands != null && bands.Banded)
            {
                ___startVec.z += (bands.BandOf(___destCell) - bands.BandOf(___startVec.ToIntVec3())) * bands.Slot;
            }
        }
    }

    /// <summary>
    /// REPAIR 3: A PAWN IN FLIGHT IS VISIBLE FROM THE LEVEL ABOVE, like every other thing the
    /// column shows. Reported as "the leaping pawn is not visible across layers like drop pods
    /// and everything else should be", and it was §82.6's parked residue coming due.
    ///
    /// <c>PawnFlyer</c> ignores the position its draw is given:
    ///
    ///     public override void DynamicDrawPhaseAt(DrawPhase phase, Vector3 drawLoc, ...)
    ///     {
    ///         RecomputePosition();
    ///         FlyingPawn.DynamicDrawPhaseAt(phase, effectivePos);   // &lt;-- not drawLoc
    ///         base.DynamicDrawPhaseAt(phase, drawLoc, flip);
    ///     }
    ///
    /// so an offset has to be applied to the position it computes. Hence a postfix on the private recompute, moving `effectivePos` (the pawn and its
    /// carried thing) and `groundPos` (the shadow) into the viewed band.
    ///
    /// ⚠⚠ AND IT MUST ONLY FIRE WHEN THE BODY ACTUALLY RECOMPUTED. `RecomputePosition` opens
    /// with `if (positionLastComputedTick != ticksFlying)` and is called from BOTH `DrawPos`
    /// and `DynamicDrawPhaseAt`, several times a frame. A postfix that added the offset every
    /// call would add it to an already-offset field and the flyer would climb off the top of
    /// the map within a second. The prefix records whether the recompute was going to happen;
    /// only then does the postfix touch anything.
    ///
    /// ⚠ `base.Position` IS ASSIGNED INSIDE THE BODY, FROM THE UNLIFTED `groundPos`, BEFORE
    /// THIS RUNS - which is exactly right and must stay that way. The flyer's real cell is
    /// what our own below-pass gate, the fog test and the landing all read; only the DRAW is a
    /// fiction (rule 28: a fiction installed for one subsystem is read as fact by every other).
    ///
    /// A flyer above the viewed floor is drawn too, when its own column shows that floor: that
    /// is the opening it is crossing. Over solid ground it is hidden, as by any ceiling.
    /// </summary>
    [HarmonyPatch(typeof(PawnFlyer), "RecomputePosition")]
    public static class Patch_PawnFlyer_ABLiftInTransit
    {
        private static readonly AccessTools.FieldRef<PawnFlyer, Vector3> EffectivePosRef =
            AccessTools.FieldRefAccess<PawnFlyer, Vector3>("effectivePos");

        private static readonly AccessTools.FieldRef<PawnFlyer, Vector3> GroundPosRef =
            AccessTools.FieldRefAccess<PawnFlyer, Vector3>("groundPos");

        private static readonly AccessTools.FieldRef<PawnFlyer, int> LastComputedRef =
            AccessTools.FieldRefAccess<PawnFlyer, int>("positionLastComputedTick");

        private static readonly AccessTools.FieldRef<PawnFlyer, int> TicksFlyingRef =
            AccessTools.FieldRefAccess<PawnFlyer, int>("ticksFlying");

        private static bool Prepare()
        {
            return AccessTools.Method(typeof(PawnFlyer), "RecomputePosition") != null
                && AccessTools.Field(typeof(PawnFlyer), "effectivePos") != null
                && AccessTools.Field(typeof(PawnFlyer), "groundPos") != null
                && AccessTools.Field(typeof(PawnFlyer), "positionLastComputedTick") != null
                && AccessTools.Field(typeof(PawnFlyer), "ticksFlying") != null;
        }

        private static void Prefix(PawnFlyer __instance, ref bool __state)
        {
            __state = LastComputedRef(__instance) != TicksFlyingRef(__instance);
        }

        private static void Postfix(PawnFlyer __instance, bool __state)
        {
            try
            {
                if (!__state || !__instance.Spawned || !ABGuard.On(ABGuard.Rendering))
                {
                    return;
                }
                Map map = __instance.Map;
                ABBandMap bands = ABBands.CompOf(map);
                if (bands == null || !bands.Banded)
                {
                    return;
                }
                if (!TryTransitOffset(map, bands, ABBandView.CurrentBand(map),
                        __instance.Position, out float dz))
                {
                    return;
                }
                Vector3 offset = new Vector3(0f, 0f, dz);
                EffectivePosRef(__instance) += offset;
                GroundPosRef(__instance) += offset;
            }
            catch (Exception e)
            {
                Log.WarningOnce(ABLog.Tag + " V2: flyer transit lift threw: " + e.Message,
                    762195937);
            }
        }

        /// <summary>
        /// How far to move the DRAW so a flyer on another band appears on the one being
        /// viewed, or false when it should not be drawn at all.
        ///
        /// Both directions go through a see-through test and neither invents visibility:
        /// BELOW uses the shared lift (the column the player is looking down), ABOVE asks the
        /// flyer's own column what it shows and accepts only the view band - which is the same
        /// opening, read from the other end.
        /// </summary>
        private static bool TryTransitOffset(Map map, ABBandMap bands, int viewBand, IntVec3 pos,
            out float dz)
        {
            dz = 0f;
            int band = bands.BandOf(pos);
            if (band == viewBand)
            {
                return false; // vanilla draws it exactly where it is
            }
            if (band < viewBand)
            {
                if (!ABRangeOverlay.TryLiftCell(map, bands, viewBand, pos, out IntVec3 lifted))
                {
                    return false;
                }
                dz = lifted.z - pos.z;
                return true;
            }
            if (!ABBands.TryResolveVisibleFrom(map, bands, pos, requireUnfogged: true,
                    out IntVec3 shown, out int drop))
            {
                return false; // solid ground under it: there is a ceiling in the way
            }
            if (bands.BandOf(shown) != viewBand)
            {
                return false; // the column bottoms out on some other level, not this one
            }
            dz = -drop;
            return true;
        }
    }
}
