using System;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// The beam graphics for the floors a cross-floor CE laser crosses before its last one.
    /// CE's SpawnBeam still draws the last floor's segment, with its delayed explosion. These are
    /// the same graphic (def, width, colour, lifetime, fade and decorations) with no explosion,
    /// one per floor, spawned on that floor.
    /// </summary>
    internal static class ABCEBeamSegments
    {
        internal const float MinLength = 0.01f;

        private static Type graphicType;
        private static AccessTools.FieldRef<object, ThingDef> beamGraphic;
        private static AccessTools.FieldRef<object, ThingDef> projDef;
        private static AccessTools.FieldRef<object, Thing> launcher;
        private static AccessTools.FieldRef<object, Thing> equipment;
        private static Action<Thing, Thing, Thing, Vector3, Vector3> setup;
        private static bool ready, resolved;

        internal static bool Resolve(Type projectile, Type laserDef)
        {
            // Harmony runs Prepare more than once.
            if (resolved)
                return ready;
            resolved = true;
            try
            {
                graphicType = AccessTools.TypeByName("CombatExtended.Lasers.LaserBeamGraphicCE");
                if (graphicType == null || laserDef == null || projectile == null)
                    return false;
                var setupMethod = AccessTools.Method(graphicType, "Setup",
                    new[] { typeof(Thing), typeof(Thing), typeof(Vector3), typeof(Vector3) });
                if (setupMethod == null || AccessTools.Field(graphicType, "projDef") == null
                    || AccessTools.Field(laserDef, "beamGraphic")?.FieldType != typeof(ThingDef)
                    || AccessTools.Field(projectile, "launcher")?.FieldType != typeof(Thing)
                    || AccessTools.Field(projectile, "equipment")?.FieldType != typeof(Thing))
                    return false;
                beamGraphic = AccessTools.FieldRefAccess<ThingDef>(laserDef, "beamGraphic");
                projDef = AccessTools.FieldRefAccess<ThingDef>(graphicType, "projDef");
                launcher = AccessTools.FieldRefAccess<Thing>(projectile, "launcher");
                equipment = AccessTools.FieldRefAccess<Thing>(projectile, "equipment");
                setup = Caller(setupMethod);
                ready = true;
            }
            catch (Exception e)
            {
                Log.Warning(ABLog.Tag + " CE laser beam graphics changed; cross-floor lasers draw only their last floor: " + e.Message);
            }
            return ready;
        }

        /// <summary>A call to the graphic's Setup that takes it as a Thing.</summary>
        private static Action<Thing, Thing, Thing, Vector3, Vector3> Caller(MethodInfo method)
        {
            var dm = new DynamicMethod("ABCEBeamSegments_Setup", typeof(void),
                new[] { typeof(Thing), typeof(Thing), typeof(Thing), typeof(Vector3), typeof(Vector3) },
                typeof(ABCEBeamSegments).Module, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, method.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Callvirt, method);
            il.Emit(OpCodes.Ret);
            return (Action<Thing, Thing, Thing, Vector3, Vector3>)dm.CreateDelegate(typeof(Action<Thing, Thing, Thing, Vector3, Vector3>));
        }

        /// <summary>Spawns one inert beam graphic from <paramref name="a"/> to <paramref name="b"/>
        /// (map coordinates on floor <paramref name="band"/>), anchored inside that floor.</summary>
        internal static void Draw(Thing beam, Map map, ABBandMap bands, int band, Vector3 a, Vector3 b)
        {
            if (!ready || map == null)
                return;
            try
            {
                ThingDef def = beamGraphic(beam.def);
                if (def == null || !graphicType.IsAssignableFrom(def.thingClass))
                    return;
                Thing graphic = ThingMaker.MakeThing(def);
                projDef(graphic) = beam.def;
                setup(graphic, launcher(beam), equipment(beam), a, b);
                IntVec3 mid = ((a + b) * 0.5f).ToIntVec3();
                CellRect rect = bands.RectOfBand(band);
                GenSpawn.Spawn(graphic, new IntVec3(Mathf.Clamp(mid.x, rect.minX, rect.maxX), 0,
                    Mathf.Clamp(mid.z, rect.minZ, rect.maxZ)), map);
            }
            catch (Exception e)
            {
                // The shot goes on without this floor's graphic.
                Log.ErrorOnce(ABLog.Tag + " could not draw a cross-floor CE laser segment: " + e, 0x2D8CBE);
            }
        }
    }
}
