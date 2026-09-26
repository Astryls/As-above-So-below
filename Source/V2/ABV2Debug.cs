using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// V2 render bisect switches.
    ///
    /// The below-shadow geometry is provably present (finalized SunShadowFade submesh, 220
    /// verts, render queue 3175 - above terrain at ~2340 and plants at 2900) and still does
    /// not draw. Emission, ordering and bounds are therefore all ruled out, which leaves
    /// something else in the see-below stack occluding it.
    ///
    /// These let the pieces be switched off independently at runtime so one launch
    /// identifies the occluder instead of another round of theorising.
    /// </summary>
    public static class ABV2Debug
    {
        public static bool DrawBelowTerrain = true;

        public static bool DrawBelowThings = true;

        public static bool DrawBelowAirMask = true;

        public static bool DrawBelowLighting = true;

        /// <summary>The below-band WATER DEPTH pass (SectionLayer_ABBelowWatergen). Off makes
        /// water seen from an upper level vanish again, which is the confirmation that the
        /// depth pass - not masking or translation - is what was missing.</summary>
        public static bool DrawBelowWater = true;

        // NOTE: BandWaterGlobals lived here - a toggle for republishing the water shader's
        // _MapSize as one Slot instead of the whole stack. It was DISPROVED in one launch
        // (banding the global is what makes water run north-south; vanilla's value is
        // correct) and both the toggle and the patch behind it are gone. The A/B toggle is
        // the reason that cost one launch instead of a release - build the discriminator
        // INTO a change whose mechanism you cannot read.

        /// <summary>
        /// Traces every step of a cross-band transit. Noisy and per-move; the stairs order is
        /// the one flow where seeing each step beats reasoning about it.
        ///
        /// ⚠ ON BY DEFAULT IN DEBUG BUILDS - BUT THAT IS *NOT* WHAT KEEPS IT OFF PLAYERS'
        /// LOGS. See TracingAllowed below before you trust this default. Three consecutive
        /// stairs runs once produced no evidence at all because this defaulted to false and
        /// nobody toggled it, which is why the Debug default is worth keeping.
        /// </summary>
        public static bool LogTransit =
#if DEBUG
            true;
#else
            false;
#endif

        /// <summary>
        /// ⚠ THE GATE THAT ACTUALLY KEEPS THE TRACES OFF PLAYERS' LOGS. Read this before
        /// adding a third trace channel, and gate that one on it too.
        ///
        /// THE BUILD CONFIGURATION DOES NOT SURVIVE THE TRIP TO THE WORKSHOP. `build_mod`
        /// runs `dotnet build` with no -c, which defaults to Debug and defines DEBUG. The
        /// publish step COPIES Assemblies/*.dll into the upload; it does not rebuild in
        /// Release. The Debug binary IS the shipped binary.
        ///
        /// The banner that used to sit on LogTransit asserted the opposite - "the publish
        /// builds Release, so a shipped build cannot possibly spam a player's log". That was
        /// false, it was load-bearing, and it was never checked against the artifact. It was
        /// caught by decompiling the DLL actually sitting in the publish directory and
        /// finding `LogTransit = true` in it: every stairs, ladder and elevator transit was
        /// emitting a Log.Warning on ~5.5k players' machines - and ResetMessageCount() below
        /// was defeating vanilla's own spam limiter on the way past, so it never even
        /// self-throttled. Traversal is the whole point of this mod, so it was continuous.
        ///
        /// Gating on Prefs.DevMode at the CALL SITE fixes it independently of how the
        /// assembly was built, which is the property that matters: a future session that
        /// builds, publishes or refactors differently cannot silently undo it. The #if DEBUG
        /// default above is kept purely so a test launch still traces itself with no dev
        /// action to remember - run_test_cycle turns dev mode on, so it does.
        /// </summary>
        /// <summary>
        /// ⚠ INTERNAL, NOT PRIVATE, BECAUSE THE WATCHDOG IS THE THIRD CHANNEL THIS BANNER
        /// WARNED ABOUT. `ABStuckWatchdog.Report` called `Log.Warning` directly instead of
        /// routing through this class, so the gate never applied to it and every wedged pawn
        /// wrote a full diagnostic line to players' logs.
        ///
        /// ⚠ AND `Prefs.DevMode` IS NOT THE GATE. IT NEVER WAS. This property used dev mode,
        /// which is the same mistake GeologicalLandformsCompat.DiagEnabled documents having
        /// made and reverted: DEV MODE IS ORDINARY PLAY FOR A LARGE SLICE OF PLAYERS, so
        /// gating on it still ships per-event narration to them. A field report of transit
        /// spam arrived from a player log that contained TRANSIT lines precisely because that
        /// player ran dev mode. Every other diagnostic in this mod is behind the
        /// `verboseLogging` setting (Diagnostics tab, default off) and these three channels
        /// were the only holdouts; they now match.
        ///
        /// ⚠ THE COST IS THE §56k TRAP AND IT IS ACCEPTED DELIBERATELY. Run #39 was wasted
        /// investigating with the identifying lines behind a setting nobody had turned on. The
        /// lesson is preserved as a HABIT - turn verbose logging on BEFORE investigating a
        /// traversal bug - rather than as shipped log spam. A test launch is no longer
        /// self-tracing; tick the box in mod settings first.
        ///
        /// ⚠ WHAT IS DELIBERATELY NOT GATED: anything that only speaks when something is
        /// genuinely broken. The watchdog's one-shot "a pawn wedged and was freed" breadcrumb
        /// and every ErrorOnce/WarningOnce in the traversal code stay unconditional - that is
        /// the "assert always, narrate on request" half of §57i, and it is what makes a player
        /// bug report usable at all.
        /// </summary>
        internal static bool TracingAllowed
        {
            get { return ABMod.Settings != null && ABMod.Settings.verboseLogging; }
        }

        public static void Transit(string msg)
        {
            if (LogTransit && TracingAllowed)
            {
                // ⚠ A DIAGNOSTIC THAT CAN SILENCE ITSELF IS A TRAP. Vanilla stops logging
                // outright at 1000 messages ("Reached max messages limit"), and one live
                // firefight with tracing on hits that wall mid-experiment - runs #404 and
                // #405 both did, and everything after the wall was silently unrecorded.
                // Resetting the counter while an opt-in trace is running keeps the budget
                // from ever tripping; the cost is unbounded log growth, which is exactly
                // what someone who turned on per-shot tracing asked for.
                Log.ResetMessageCount();
                Log.Warning(ABLog.Tag + " TRANSIT: " + msg);
            }
        }

        /// <summary>Traces cross-band shots. Same reason as transit logging: reasoning about
        /// which patch did or did not fire has repeatedly lost to just measuring it.</summary>
        public static bool LogCombat;

        public static void Combat(string msg)
        {
            if (LogCombat && TracingAllowed)
            {
                Log.ResetMessageCount(); // same reasoning as Transit - see the banner there
                Log.Warning(ABLog.Tag + " COMBAT: " + msg);
            }
        }

        public static string StateSummary()
        {
            // massFieldFade lives on the cap layer rather than here, but it is a RENDERING
            // toggle a tester can leave flipped mid-session, and an UNSTAMPED toggle is
            // exactly how a later reading gets poisoned - the reason the bisect flags are
            // stamped at all.
            return "terrain=" + DrawBelowTerrain
                + " things=" + DrawBelowThings
                + " airMask=" + DrawBelowAirMask
                + " lighting=" + DrawBelowLighting
                + " belowWater=" + DrawBelowWater
                + " massFieldFade=" + SectionLayer_ABMountainCap.MassFieldFadeEnabled
                + " massDepthCut=" + SectionLayer_ABMountainCap.MassDepthCutEnabled
                + " rockRootFill=" + SectionLayer_ABRockRootFill.Enabled
                + " ledgeRockTile=" + SectionLayer_ABMountainCap.LedgeRockTile
                + " cornerFillers=" + SectionLayer_ABMountainCap.CornerFillersEnabled
                + " stoneBorder=" + SectionLayer_ABMountainCap.StoneBorderRule
                + " southStretch=" + SectionLayer_ABMountainCap.SouthFillerStretch
                + " shadowFix=" + SectionLayer_ABRockRootFill.ShadowFixActive;
        }
    }
}
