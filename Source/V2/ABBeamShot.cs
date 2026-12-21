using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// The floor segments of one instant cross-floor beam, carried from its Projectile.Launch
    /// to the beam motes Beam.Launch makes, and dropped when Beam.Launch ends.
    /// </summary>
    internal static class ABBeamShot
    {
        private const float MinLength = 0.01f;
        private const int SparePool = 8;

        private static readonly Dictionary<Projectile, List<ABBeamRay.Segment>> pending =
            new Dictionary<Projectile, List<ABBeamRay.Segment>>();
        private static readonly Stack<List<ABBeamRay.Segment>> spare = new Stack<List<ABBeamRay.Segment>>();

        internal static List<ABBeamRay.Segment> Rent()
        {
            return spare.Count > 0 ? spare.Pop() : new List<ABBeamRay.Segment>(4);
        }

        internal static void Release(List<ABBeamRay.Segment> segments)
        {
            if (segments == null)
                return;
            segments.Clear();
            if (spare.Count < SparePool)
                spare.Push(segments);
        }

        /// <summary>Keeps the segments of a launch that went ahead, for its beam motes.</summary>
        internal static void Publish(Projectile beam, List<ABBeamRay.Segment> segments)
        {
            if (pending.TryGetValue(beam, out List<ABBeamRay.Segment> old) && old != segments)
                Release(old);
            pending[beam] = segments;
        }

        internal static void End(Projectile beam)
        {
            if (pending.Count != 0 && pending.Remove(beam, out List<ABBeamRay.Segment> segments))
                Release(segments);
        }

        /// <summary>
        /// One beam mote per non-empty segment, each on its own floor. The beam's start offset
        /// moves only the first segment's start, at most to its end. The last segment ends on
        /// the beam's impact cell. Returns the first mote made, or null.
        /// </summary>
        internal static MoteDualAttached Draw(Projectile beam, ThingDef moteDef)
        {
            if (!pending.TryGetValue(beam, out List<ABBeamRay.Segment> segments) || segments.Count == 0)
                return null;
            Map map = beam.Map;
            ABBandMap bands = ABBands.CompOf(map);
            float startOffset = beam.def.projectile.beamStartOffset;
            MoteDualAttached first = null;
            for (int i = 0; i < segments.Count; i++)
            {
                ABBeamRay.Segment segment = segments[i];
                Vector2 from = segment.Start;
                Vector2 to = segment.End;
                if (i == 0 && startOffset > 0f)
                {
                    float length = (to - from).magnitude;
                    if (length > 0f)
                        from += (to - from) * (Mathf.Min(startOffset, length) / length);
                }
                if ((to - from).sqrMagnitude < MinLength * MinLength)
                    continue;
                IntVec3 fromCell = ABCombatV2.ClampIntoBand(map, bands, ABShaft.FloorCellAt(from), segment.Band);
                IntVec3 toCell = i == segments.Count - 1 ? beam.Position
                    : ABCombatV2.ClampIntoBand(map, bands, ABShaft.FloorCellAt(to), segment.Band);
                MoteDualAttached mote = MoteMaker.MakeInteractionOverlay(moteDef, new TargetInfo(fromCell, map),
                    new TargetInfo(toCell, map), ABBeamRay.ToWorld(from) - fromCell.ToVector3Shifted(),
                    ABBeamRay.ToWorld(to) - toCell.ToVector3Shifted());
                first ??= mote;
            }
            return first;
        }
    }
}
