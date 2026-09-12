using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace AsAboveSoBelow
{
    /// <summary>
    /// §75.g PROBE. Why a carrier is visible when every static reading says it cannot be.
    ///
    /// The field report (run #346, DBH + Rimefeller + VNutrientE) is carrier art drawn at
    /// the cell below a column and the cell above it, in NORMAL view, on the level the
    /// player is standing on. Four facts contradict that and they cannot all hold at once:
    ///   1. `ShouldPrint` refuses every carrier unconditionally since §75.e.
    ///   2. The prefix carrying that verdict sits on `SectionLayer_ThingsGeneral`
    ///      .TakePrintFrom, which the 1.6 assembly really does declare, plus the
    ///      Dubs-family layers, whose names really are in the shipped assemblies.
    ///   3. Every host's pipe def is `MapMeshOnly` in its 1.6 defs, so a section layer is
    ///      the ONLY route its art can take to the screen.
    ///   4. Nothing in the column or riser code draws a carrier graphic by hand.
    /// One of the four is false in the RUNNING GAME, and reading cannot say which - so ask
    /// the game. Rule 37: name the enforcement point before naming the symptom.
    ///
    /// ⚠ THE PATCH CENSUS IS THE POINT. Everything else here is context. A patch that
    /// failed to bind at runtime looks exactly like a patch that bound and declined to fire,
    /// and only `Harmony.GetPatchInfo` can tell those apart. If a layer is missing from the
    /// census, fact 2 is the false one; if every layer is present and the thing still draws,
    /// fact 3 is (the def's drawer is not what its XML implied, for instance because the
    /// clone inherited from a template that is not the pipe).
    /// </summary>
    public static partial class ABDevTools
    {
        [DebugAction("As above", "AB2: carrier probe", actionType = DebugActionType.ToolMap,
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2CarrierProbe()
        {
            Map map = Find.CurrentMap;
            if (map == null)
            {
                return;
            }
            IntVec3 c = UI.MouseCell();
            if (!c.InBounds(map))
            {
                Messages.Message("AB2: probe cell is out of bounds.",
                    MessageTypeDefOf.RejectInput, false);
                return;
            }

            StringBuilder sb = new StringBuilder();
            sb.Append(ABLog.Tag).AppendLine(" V2 CARRIER PROBE");
            ABBandMap bands = ABBands.CompOf(map);
            sb.Append("CLICKED ").Append(c);
            if (bands != null && bands.Banded)
            {
                sb.Append("  band=").Append(bands.BandOf(c))
                    .Append("  viewBand=").Append(ABBandView.CurrentBand(map));
            }
            sb.AppendLine();

            sb.Append("  carrier def registry: ")
                .Append(ABColumnNetworks.CarrierDefCount).AppendLine(" def(s)");

            List<Thing> things = map.thingGrid.ThingsListAt(c);
            if (things == null || things.Count == 0)
            {
                sb.AppendLine("  NO THINGS AT THIS CELL (the art is not a thing here: look at"
                    + " a neighbouring cell's linked graphic, or a non-thing draw).");
            }
            else
            {
                sb.Append("  ").Append(things.Count).AppendLine(" thing(s):");
                for (int i = 0; i < things.Count; i++)
                {
                    Thing t = things[i];
                    if (t?.def == null)
                    {
                        continue;
                    }
                    bool isCarrier = ABColumnNetworks.IsCarrier(t.def);
                    bool hasExt = t.def.GetModExtension<ABCarrierExt>() != null;
                    bool wouldPrint =
                        Patch_SectionLayer_ABHideCarrierUnderColumn.ShouldPrint(t);
                    sb.Append("    ").Append(t.def.defName)
                        .Append("  class=").Append(t.def.thingClass?.Name ?? "null")
                        .Append("  drawer=").Append(t.def.drawerType)
                        .Append("  altitude=").Append(t.def.altitudeLayer)
                        .AppendLine();
                    sb.Append("      IsCarrier=").Append(isCarrier)
                        .Append("  hasCarrierExt=").Append(hasExt)
                        .Append("  ShouldPrint=").Append(wouldPrint)
                        .Append(wouldPrint && (isCarrier || hasExt)
                            ? "   <-- ⚠ CONTRADICTION" : "")
                        .AppendLine();
                    // A carrier that is NOT MapMeshOnly is drawn by the dynamic drawer every
                    // frame and never consults a section layer at all - which would make the
                    // print suppression irrelevant no matter how correctly it is installed.
                    if ((isCarrier || hasExt) && t.def.drawerType != DrawerType.MapMeshOnly)
                    {
                        sb.AppendLine("      ⚠ DYNAMIC DRAW: drawerType is not MapMeshOnly,"
                            + " so this thing bypasses TakePrintFrom entirely.");
                    }
                }
            }

            sb.Append("  FOREIGN PIPE PRINT BINDING (§75.h):\n")
                .Append(ABForeignPipeLayerHide.Census);

            sb.AppendLine("  PATCH CENSUS - every patched print method and whether the"
                + " prefix is OURS:");
            int seen = 0;
            foreach (MethodBase m in Harmony.GetAllPatchedMethods())
            {
                // §75.h: PrintForGrid is the Dubs family's print entry point; watching only
                // TakePrintFrom is what let the missing binding read as "installed".
                if (m == null || (m.Name != "TakePrintFrom" && m.Name != "PrintForGrid"))
                {
                    continue;
                }
                seen++;
                bool ours = false;
                Patches info = Harmony.GetPatchInfo(m);
                if (info?.Prefixes != null)
                {
                    foreach (Patch p in info.Prefixes)
                    {
                        if (p.owner == HarmonyBoot.Harmony.Id)
                        {
                            ours = true;
                        }
                    }
                }
                sb.Append("    ").Append(m.DeclaringType?.FullName ?? "?")
                    .Append("  ourPrefix=").Append(ours).AppendLine();
            }
            if (seen == 0)
            {
                sb.AppendLine("    NONE. No print method anywhere is patched - the hide is"
                    + " not installed at all in this session.");
            }

            Log.Warning(sb.ToString());
            Messages.Message("AB2: carrier probe written to log.",
                MessageTypeDefOf.TaskCompletion, false);
        }

        /// <summary>
        /// §190/§222 SELF-TEST: do our generated carrier defs hold legal, unique short hashes?
        ///
        /// ⚠⚠ THIS ASSERTS THE PROPERTY, IT DOES NOT WAIT FOR THE SYMPTOM. The bug it
        /// guards is probabilistic from the outside: a squatted short hash only produces
        /// "Hash collision between X and Y" once some OTHER def happens to be assigned the
        /// same number, which is why it surfaced only when Alpha Biomes shipped an update
        /// that added ThingDefs. Watching a log for the red line therefore proves nothing on
        /// a run where nobody rolled the collision - "no error appeared" is not a pass.
        ///
        /// So this reproduces `MapFileCompressor.ThingsToSpawnAfterLoad` exactly - walk
        /// DefDatabase&lt;ThingDef&gt;.AllDefs in order, first def to claim a hash keeps it,
        /// anything after that is a collision - and reports the answer directly. A PASS here
        /// means that method literally cannot log about us on this modlist.
        ///
        /// ⚠ A VACUOUS PASS IS A FAILURE. If no carrier was ever generated there is nothing
        /// to collide and every check below would pass for the worst possible reason, so
        /// "zero carriers" is itself a FAIL rather than a silent all-clear (§14).
        ///
        /// ⚠ IT ALSO REPORTS COLLISIONS THAT ARE NOT OURS. Those are the ones worth pasting
        /// into someone else's bug tracker, and separating "ours" from "theirs" is exactly
        /// the judgement a player cannot make from the vanilla error text.
        /// </summary>
        // ⚠⚠ `allowedGameStates` IS AN AND, NOT AN OR. This read
        // `Entry | PlayingOnMap` for one build and the action was invisible in EVERY state,
        // including the one it names. `DebugActionAttribute.IsAllowedInCurrentGameState`
        // evaluates one clause per bit and ANDs them together:
        //
        //     num  = (states & Entry)   == 0 || ProgramState == Entry;
        //     flag = (states & Playing) == 0 || ProgramState == Playing;
        //     return num & flag & ...;
        //
        // so naming two program states demands the game be in both at once. A bit you set
        // is a REQUIREMENT, not an alternative. Wanting this at the main menu as well means
        // a SECOND action with Entry alone, never one attribute listing both.
        [DebugAction("As above", "AB2: self-test carrier hashes",
            allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void V2SelfTestCarrierHashes()
        {
            StringBuilder sb = new StringBuilder();
            int pass = 0;
            int fail = 0;

            // Vanilla's own algorithm, verbatim: first claimant of a hash keeps it.
            Dictionary<ushort, ThingDef> byHash = new Dictionary<ushort, ThingDef>();
            List<string> oursColliding = new List<string>();
            List<string> theirsColliding = new List<string>();
            foreach (ThingDef d in DefDatabase<ThingDef>.AllDefs)
            {
                if (byHash.TryGetValue(d.shortHash, out ThingDef other))
                {
                    string line = d.defName + "  <->  " + other.defName
                        + "   (both short hash " + d.shortHash + ")";
                    if (ABColumnNetworks.IsCarrier(d) || ABColumnNetworks.IsCarrier(other))
                    {
                        oursColliding.Add(line);
                    }
                    else
                    {
                        theirsColliding.Add(line);
                    }
                }
                else
                {
                    byHash.Add(d.shortHash, d);
                }
            }

            // CHECK 1 - anything to test at all.
            int carriers = ABColumnNetworks.CarrierDefCount;
            if (carriers > 0)
            {
                pass++;
                sb.AppendLine("PASS  " + carriers + " carrier def(s) generated.");
            }
            else
            {
                fail++;
                sb.AppendLine("FAIL  no carrier defs were generated, so checks 2 and 3 below"
                    + " would pass vacuously. Either no utility network was detected on this"
                    + " modlist, or Scan() has not run yet - open a map with a column on it.");
            }

            // CHECK 2 - a legal hash. Zero is reserved and is what a cleared field keeps if
            // nothing ever assigns one.
            int zeroed = 0;
            foreach (ThingDef cd in ABColumnNetworks.AllCarrierDefs)
            {
                if (cd.shortHash == 0)
                {
                    zeroed++;
                    sb.AppendLine("        " + cd.defName + " has short hash 0");
                }
            }
            if (zeroed == 0)
            {
                pass++;
                sb.AppendLine("PASS  every carrier holds a non-zero short hash.");
            }
            else
            {
                fail++;
                sb.AppendLine("FAIL  " + zeroed + " carrier(s) still hold short hash 0 -"
                    + " GiveCarrierShortHash did not run for them.");
            }

            // CHECK 3 - the actual property. No carrier may share a hash with ANY ThingDef.
            if (oursColliding.Count == 0)
            {
                pass++;
                sb.AppendLine("PASS  no carrier shares a short hash with any other ThingDef."
                    + " MapFileCompressor cannot report us on this modlist.");
            }
            else
            {
                fail++;
                sb.AppendLine("FAIL  " + oursColliding.Count
                    + " collision(s) involve a carrier:");
                for (int i = 0; i < oursColliding.Count; i++)
                {
                    sb.AppendLine("        " + oursColliding[i]);
                }
            }

            // CONTEXT, not a check. Other mods' collisions are real and get reported to us
            // by players who cannot tell whose they are.
            sb.AppendLine();
            sb.AppendLine("  collisions NOT involving this mod: " + theirsColliding.Count
                + (theirsColliding.Count > 0
                    ? "  (these are between other mods; not ours to fix, but worth passing on)"
                    : string.Empty));
            for (int i = 0; i < theirsColliding.Count && i < 25; i++)
            {
                sb.AppendLine("        " + theirsColliding[i]);
            }
            if (theirsColliding.Count > 25)
            {
                sb.AppendLine("        ... and " + (theirsColliding.Count - 25) + " more.");
            }

            sb.AppendLine();
            sb.AppendLine("  carrier hashes, for the record:");
            foreach (ThingDef cd in ABColumnNetworks.AllCarrierDefs)
            {
                sb.AppendLine("        " + cd.shortHash.ToString().PadLeft(5) + "  " + cd.defName);
            }

            Report("carrier short hashes", sb, pass, fail);
        }
    }
}
