using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// Soft compat with Adaptive Storage Framework (adaptive.storage.framework).
    ///
    /// ASF takes over how a storage building and its contents are drawn. Its
    /// <c>ThingClass.Print</c> prints the building's graphic AND every stored item the
    /// building's GraphicsDef says to show, arranged on the shelf, hidden inside a crate,
    /// re-coloured, whatever the def asks - and a prefix on
    /// <c>SectionLayer_ThingsGeneral.TakePrintFrom</c> returns false for any item whose cell's
    /// slot-group parent is one of those buildings, so the vanilla things layer never prints
    /// the item at its raw cell as well. One rule, two halves: the building owns the print,
    /// the item is skipped.
    ///
    /// THE BUG THIS EXISTS FOR. The see-below layer (<c>SectionLayer_ABBelowV2</c>) draws the
    /// level beneath by walking <c>ThingsListAtFast</c> and calling <c>thing.Print(this)</c>
    /// directly. That is the right call for everything else - it is exactly what
    /// <c>TakePrintFrom</c> does inside - but it bypasses the method ASF patched, so from a
    /// level above every stored item printed TWICE: once through the container's own
    /// <c>Print</c>, arranged as ASF intends, and once by us at its raw position, on top of
    /// or beside the container, ignoring "hide contents" entirely. Reported as items
    /// rendering outside their storage when viewed from an upper level.
    ///
    /// THE FIX mirrors their rule at our print site: <see cref="HidesFromSectionLayer"/>
    /// answers the same question their prefix asks (an item, spawned, whose cell's slot-group
    /// parent is an ASF <c>ThingClass</c>), and the below layer skips the item. The container
    /// is still printed by us, so ASF's arrangement, colours and show/hide setting all come
    /// through unchanged - we never re-implement any of it.
    ///
    /// Written structurally rather than by calling their <c>StoringAdaptiveStorage</c>
    /// extension: that method is generic over their own nullable <c>ThingClass?</c>, and the
    /// only foreign symbol this needs is the TYPE, held as a <c>System.Type</c> and tested
    /// with <c>IsInstanceOfType</c> (rule 14: no foreign type in any signature we author).
    /// Absent ASF, <c>Present</c> is false and the test is one static bool read per thing.
    /// </summary>
    internal static class AdaptiveStorageCompat
    {
        public const string PackageId = "adaptive.storage.framework";

        private const string ThingClassName = "AdaptiveStorage.ThingClass";

        private static bool resolved;

        private static Type thingClass;

        /// <summary>Set once on any throw; the below layer then prints as it did before ASF
        /// was accounted for (duplicates return) rather than throwing once per bake.</summary>
        private static bool broken;

        /// <summary>Items the below layer declined to print because ASF owns them. Observe-only.</summary>
        internal static int hiddenPrints;

        internal static bool Present
        {
            get
            {
                Resolve();
                return thingClass != null && !broken;
            }
        }

        private static void Resolve()
        {
            if (resolved)
            {
                return;
            }
            resolved = true;
            try
            {
                if (!ModsConfig.IsActive(PackageId))
                {
                    return;
                }
                thingClass = AccessTools.TypeByName(ThingClassName);
                ABLog.Dev("Adaptive Storage compat: ThingClass="
                    + (thingClass != null ? "FOUND" : "absent")
                    + " (stored items are " + (thingClass != null ? "left to their container" : "printed as vanilla")
                    + " in the see-below layer).");
            }
            catch (Exception e)
            {
                thingClass = null;
                Log.WarningOnce(ABLog.Tag + " Adaptive Storage compat resolve threw: " + e.Message, 0x2B10F3);
            }
        }

        /// <summary>
        /// Would ASF's own <c>TakePrintFrom</c> prefix refuse to print this thing? True for a
        /// spawned item standing on a cell whose slot-group parent is an ASF storage building.
        /// The building prints the item itself, so the caller must skip it.
        /// </summary>
        internal static bool HidesFromSectionLayer(Thing t, Map map)
        {
            if (!Present || t == null || map == null)
            {
                return false;
            }
            try
            {
                if (t.def == null || t.def.category != ThingCategory.Item || t is ISlotGroupParent)
                {
                    return false;
                }
                ISlotGroupParent parent = map.haulDestinationManager?.SlotGroupParentAt(t.Position);
                if (parent == null || !thingClass.IsInstanceOfType(parent))
                {
                    return false;
                }
                hiddenPrints++;
                return true;
            }
            catch (Exception e)
            {
                broken = true;
                Log.WarningOnce(ABLog.Tag + " Adaptive Storage compat threw and has stood down for"
                    + " this session; stored items may print twice when seen from a level above: "
                    + e.Message, 0x2B10F4);
                return false;
            }
        }
    }
}
