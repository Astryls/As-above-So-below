using UnityEngine;
using Verse;

namespace AsAboveSoBelow
{
    public class ABMod : Mod
    {
        public static ABSettings Settings { get; private set; }

        /// <summary>The mod's content pack, exposed so dev tools can resolve
        /// RootDir for writing self-test reports back into the mod folder.</summary>
        public static ModContentPack ModContent { get; private set; }

        public ABMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<ABSettings>();
            ModContent = content;
            // Before defs load (HarmonyBoot runs only after startup): the planned-landing defs for each landing
            // size are generated alongside vanilla's implied defs.
            ABPlannedLandingDefs.Register();
            ABRockTopsBoot.Register();
        }

        public override string SettingsCategory() => "As above, So below";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Settings.DoWindowContents(inRect);
        }

        public override void WriteSettings()
        {
            base.WriteSettings();
            ABStacked.Invalidate();
            // Roof edges, rooftop colour, outlines and crowns are cached in the sections.
            if (Current.ProgramState == ProgramState.Playing && Find.Maps != null)
            {
                foreach (Map map in Find.Maps)
                {
                    // Buildings: walls on upper floors link to roof edges only while edges are on.
                    map.mapDrawer?.WholeMapChanged((ulong)ABDefOf.AB_StackedRoofEdge | (ulong)ABDefOf.AB_StackedCrown
                        | (ulong)RimWorld.MapMeshFlagDefOf.Buildings);
                }
            }
        }
    }

    public static class ABLog
    {
        public const string Tag = "[As above, So below]";

        /// <summary>Ask BEFORE building an expensive diagnostic string. C# evaluates
        /// arguments first, so `Dev("..." + Census(map))` pays for the census on every
        /// player's machine even when nothing is logged - the §56.9 lesson, made reusable.
        /// </summary>
        public static bool DevEnabled => ABMod.Settings != null && ABMod.Settings.verboseLogging;

        public static void Dev(string msg)
        {
            if (ABMod.Settings != null && ABMod.Settings.verboseLogging)
            {
                Log.Message(Tag + " " + msg);
            }
        }
    }
}
