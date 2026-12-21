// Circinus Dev Suite: the game kit (KERN-0.182). Compiled by the suite on
// the operator's machine against the running game's own assemblies, loaded
// by the Circinus Bridge's game channel and called on the main thread, one
// static method a request: string Method(string arg).
//
// WHY A KIT AND NOT CODE IN THE BRIDGE. The bridge must start in every test
// run, and C# for it can only be compiled on the operator's machine. Any
// mistake here (a member renamed in a new game version, say) is a compile
// error the agent reads and works around with its own `eval`, not a bridge
// that does not start. The kit is rebuilt when it or the game changes.
//
// WHY THE ARGUMENT IS A QUERY STRING. One string argument keeps the
// bridge's entry point to one shape for the kit and the agent's own code;
// key=value pairs joined by & with the values escaped as a URL's are
// (Uri.UnescapeDataString) need no JSON library on either engine.
//
// Every method answers plain text for the agent to read. Nothing here
// throws on purpose for a bad argument: it answers why, starting "Refused:".
// A throw that does come is the bridge's to report, with its stack.
//
// The dev menu (DebugList, DebugRun) is the game's own: the tree the Debug
// actions window shows (Dialog_Debug.rootNode), entered as a click would
// enter it. A tool that wants a click on the map is clicked at the cell the
// agent names, through the bridge's cell override; one that wants a pawn is
// handed the pawn. A list of options a menu entry opens is picked from by
// label, as the agent names them in order.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using LudeonTK;
using RimWorld;
using Verse;

namespace CircinusGameKit
{
    public static class Kit
    {
        private const int DefaultLimit = 40;

        // ── arguments ────────────────────────────────────────────────────

        private static Dictionary<string, string> Args(string arg)
        {
            var d = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(arg)) return d;
            foreach (var pair in arg.Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                string k = eq < 0 ? pair : pair.Substring(0, eq);
                string v = eq < 0 ? "" : pair.Substring(eq + 1);
                d[Uri.UnescapeDataString(k)] = Uri.UnescapeDataString(v);
            }
            return d;
        }

        private static string Get(Dictionary<string, string> a, string key)
        {
            string v;
            return a.TryGetValue(key, out v) && v.Length > 0 ? v : null;
        }

        private static int Int(Dictionary<string, string> a, string key, int fallback)
        {
            int n;
            string v = Get(a, key);
            return v != null && int.TryParse(v, out n) ? n : fallback;
        }

        private static string[] Lines(Dictionary<string, string> a, string key)
        {
            string v = Get(a, key);
            if (v == null) return new string[0];
            return v.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        }

        // ── the game, the map and things ─────────────────────────────────

        private static string NotPlaying()
        {
            if (Current.ProgramState != ProgramState.Playing) return "Refused: no game is being played (the game is at " + Current.ProgramState + ").";
            if (Find.CurrentMap == null) return "Refused: no map is open.";
            return null;
        }

        private static string Cell(IntVec3 c) => "(" + c.x + ", " + c.z + ")";

        private static Thing ThingById(Map map, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            int i = id.Length;
            while (i > 0 && char.IsDigit(id[i - 1])) i--;
            int number;
            if (i == id.Length || !int.TryParse(id.Substring(i), out number)) return null;
            foreach (var t in map.listerThings.AllThings)
                if (t.thingIDNumber == number) return t;
            foreach (var p in map.mapPawns.AllPawnsSpawned)
            {
                if (p.thingIDNumber == number) return p;
                if (p.apparel != null) foreach (var ap in p.apparel.WornApparel) if (ap.thingIDNumber == number) return ap;
                if (p.equipment != null) foreach (var eq in p.equipment.AllEquipmentListForReading) if (eq.thingIDNumber == number) return eq;
            }
            return null;
        }

        private static Pawn PawnById(Map map, string id) => ThingById(map, id) as Pawn;

        private static bool TryCell(Dictionary<string, string> a, Map map, out IntVec3 cell, out string why)
        {
            why = null;
            cell = IntVec3.Invalid;
            string at = Get(a, "near");
            if (at != null)
            {
                var t = ThingById(map, at);
                if (t == null) { why = "Refused: no thing " + at + " on this map."; return false; }
                cell = t.PositionHeld;
                return true;
            }
            string x = Get(a, "x"), z = Get(a, "z");
            if (x == null || z == null) return false;
            int xi, zi;
            if (!int.TryParse(x, out xi) || !int.TryParse(z, out zi)) { why = "Refused: x and z are whole numbers."; return false; }
            cell = new IntVec3(xi, 0, zi);
            if (!cell.InBounds(map)) { why = "Refused: " + Cell(cell) + " is off the map, which is " + map.Size.x + " by " + map.Size.z + "."; return false; }
            return true;
        }

        private static string Describe(Thing t)
        {
            var sb = new StringBuilder();
            sb.Append(t.ThingID).Append("  ").Append(t.def.defName);
            sb.Append("  \"").Append(t.LabelCap).Append('"');
            if (t.Spawned) sb.Append(" at ").Append(Cell(t.Position));
            if (t.stackCount > 1) sb.Append(" x").Append(t.stackCount);
            if (t.Stuff != null) sb.Append(" of ").Append(t.Stuff.defName);
            if (t.Faction != null) sb.Append(" [").Append(t.Faction.Name).Append(']');
            return sb.ToString();
        }

        private static string PawnLine(Pawn p)
        {
            var sb = new StringBuilder();
            sb.Append(p.ThingID).Append("  ").Append(p.LabelShort);
            sb.Append(" (").Append(p.kindDef != null ? p.kindDef.defName : p.def.defName).Append(')');
            if (p.Spawned) sb.Append(" at ").Append(Cell(p.Position));
            if (p.Dead) sb.Append(", dead");
            else if (p.Downed) sb.Append(", downed");
            if (p.Drafted) sb.Append(", drafted");
            var job = p.CurJob;
            if (job != null) sb.Append(", ").Append(job.def.defName);
            if (p.needs != null && p.needs.mood != null) sb.Append(", mood ").Append(Pct(p.needs.mood.CurLevelPercentage));
            if (p.health != null && p.health.summaryHealth != null) sb.Append(", health ").Append(Pct(p.health.summaryHealth.SummaryHealthPercent));
            return sb.ToString();
        }

        private static string Pct(float f) => Math.Round(f * 100f) + "%";

        // ── reading ──────────────────────────────────────────────────────

        public static string State(string arg)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Program state: " + Current.ProgramState);
            sb.AppendLine("Dev mode: " + (Prefs.DevMode ? "on" : "off") + ", god mode: " + (DebugSettings.godMode ? "on" : "off"));
            if (Find.WindowStack != null && Find.WindowStack.Count > 0)
                sb.AppendLine("Windows open: " + string.Join(", ", Find.WindowStack.Windows.Select(w => w.GetType().Name).ToArray()));
            string no = NotPlaying();
            if (no != null) { sb.AppendLine(no.Replace("Refused: ", "")); return sb.ToString(); }
            var map = Find.CurrentMap;
            var tm = Find.TickManager;
            sb.AppendLine("Map " + map.uniqueID + ", " + map.Size.x + " by " + map.Size.z + ", tick " + tm.TicksGame + ", speed " + tm.CurTimeSpeed + (tm.Paused ? " (paused)" : ""));
            var colonists = map.mapPawns.FreeColonistsSpawned;
            sb.AppendLine("Colonists (" + colonists.Count + "):");
            foreach (var p in colonists) sb.AppendLine("  " + PawnLine(p));
            var others = map.mapPawns.AllPawnsSpawned.Where(p => !colonists.Contains(p)).ToList();
            if (others.Count > 0)
            {
                sb.AppendLine("Other pawns (" + others.Count + ", first 15):");
                foreach (var p in others.Take(15)) sb.AppendLine("  " + PawnLine(p));
            }
            var sel = Find.Selector.SelectedObjects;
            if (sel.Count > 0)
            {
                sb.AppendLine("Selected:");
                foreach (var o in sel) sb.AppendLine("  " + (o is Thing ? Describe((Thing)o) : o.ToString()));
            }
            return sb.ToString();
        }

        public static string FindThings(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            string q = (Get(a, "q") ?? "").ToLowerInvariant();
            string kind = (Get(a, "kind") ?? "any").ToLowerInvariant();
            int limit = Math.Max(1, Math.Min(200, Int(a, "limit", DefaultLimit)));
            IEnumerable<Thing> all = map.listerThings.AllThings;
            if (kind == "pawn") all = map.mapPawns.AllPawnsSpawned.Cast<Thing>();
            else if (kind == "item") all = all.Where(t => t.def.category == ThingCategory.Item);
            else if (kind == "building") all = all.Where(t => t.def.category == ThingCategory.Building);
            else if (kind == "plant") all = all.Where(t => t.def.category == ThingCategory.Plant);
            if (q.Length > 0) all = all.Where(t => t.def.defName.ToLowerInvariant().Contains(q) || t.LabelCap.ToString().ToLowerInvariant().Contains(q));
            var list = all.ToList();
            var sb = new StringBuilder();
            sb.AppendLine(list.Count + " found" + (list.Count > limit ? ", the first " + limit + ":" : ":"));
            foreach (var t in list.Take(limit)) sb.AppendLine("  " + (t is Pawn ? PawnLine((Pawn)t) : Describe(t)));
            return sb.ToString();
        }

        public static string Inspect(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            string id = Get(a, "id");
            var t = ThingById(map, id);
            if (t == null) return "Refused: no thing " + id + " on this map. Find it first (find).";
            var sb = new StringBuilder();
            sb.AppendLine(Describe(t));
            sb.AppendLine("Def from: " + (t.def.modContentPack != null ? t.def.modContentPack.Name : "unknown"));
            if (t.def.useHitPoints) sb.AppendLine("Hit points: " + t.HitPoints + " of " + t.MaxHitPoints);
            var p = t as Pawn;
            if (p == null) return sb.ToString();
            sb.AppendLine(PawnLine(p));
            sb.AppendLine("Gender " + p.gender + (p.ageTracker != null ? ", age " + p.ageTracker.AgeBiologicalYears : "")
                + (p.story != null && p.story.bodyType != null ? ", body type " + p.story.bodyType.defName : ""));
            if (p.story != null && p.story.traits != null && p.story.traits.allTraits.Count > 0)
                sb.AppendLine("Traits: " + string.Join(", ", p.story.traits.allTraits.Select(x => x.LabelCap.ToString()).ToArray()));
            if (p.apparel != null)
            {
                sb.AppendLine("Wearing (" + p.apparel.WornApparel.Count + "):");
                foreach (var ap in p.apparel.WornApparel) sb.AppendLine("  " + Describe(ap));
            }
            if (p.equipment != null && p.equipment.AllEquipmentListForReading.Count > 0)
            {
                sb.AppendLine("Equipment:");
                foreach (var eq in p.equipment.AllEquipmentListForReading) sb.AppendLine("  " + Describe(eq));
            }
            if (p.health != null && p.health.hediffSet.hediffs.Count > 0)
            {
                sb.AppendLine("Health:");
                foreach (var h in p.health.hediffSet.hediffs.Take(30))
                    sb.AppendLine("  " + h.LabelCap + (h.Part != null ? " (" + h.Part.Label + ")" : ""));
            }
            if (p.skills != null)
                sb.AppendLine("Skills: " + string.Join(", ", p.skills.skills.Select(s => s.def.defName + " " + s.Level).ToArray()));
            return sb.ToString();
        }

        public static string Defs(string arg)
        {
            var a = Args(arg);
            string typeName = Get(a, "type") ?? "ThingDef";
            string q = (Get(a, "q") ?? "").ToLowerInvariant();
            int limit = Math.Max(1, Math.Min(300, Int(a, "limit", 60)));
            var type = GenTypes.GetTypeInAnyAssembly(typeName) ?? GenTypes.GetTypeInAnyAssembly("RimWorld." + typeName) ?? GenTypes.GetTypeInAnyAssembly("Verse." + typeName);
            if (type == null || !typeof(Def).IsAssignableFrom(type)) return "Refused: no def type " + typeName + ".";
            var defs = GenDefDatabase.GetAllDefsInDatabaseForDef(type)
                .Where(d => q.Length == 0 || d.defName.ToLowerInvariant().Contains(q) || (d.label ?? "").ToLowerInvariant().Contains(q))
                .ToList();
            var sb = new StringBuilder();
            sb.AppendLine(defs.Count + " " + type.Name + (defs.Count == 1 ? "" : "s") + (defs.Count > limit ? ", the first " + limit + ":" : ":"));
            foreach (var d in defs.Take(limit))
            {
                sb.Append("  ").Append(d.defName);
                if (!string.IsNullOrEmpty(d.label)) sb.Append("  \"").Append(d.label).Append('"');
                var td = d as ThingDef;
                if (td != null) sb.Append("  ").Append(td.category).Append(td.MadeFromStuff ? ", made from stuff" : "");
                sb.Append("  [").Append(d.modContentPack != null ? d.modContentPack.Name : "?").Append(']');
                sb.AppendLine();
            }
            return sb.ToString();
        }

        // ── acting ───────────────────────────────────────────────────────

        private static ThingDef StuffFor(ThingDef def, Dictionary<string, string> a, out string why)
        {
            why = null;
            if (!def.MadeFromStuff) return null;
            string name = Get(a, "stuff");
            if (name == null) return GenStuff.DefaultStuffFor(def);
            var stuff = DefDatabase<ThingDef>.GetNamedSilentFail(name);
            if (stuff == null || !stuff.IsStuff) { why = "Refused: " + name + " is not a stuff."; return null; }
            return stuff;
        }

        public static string Spawn(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            IntVec3 cell;
            string why;
            if (!TryCell(a, map, out cell, out why))
            {
                if (why != null) return why;
                var first = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                cell = first != null ? first.Position : map.Center;
            }
            int count = Math.Max(1, Math.Min(500, Int(a, "count", 1)));
            string kindName = Get(a, "pawnKind");
            if (kindName != null)
            {
                var kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(kindName);
                if (kind == null) return "Refused: no PawnKindDef " + kindName + ". Look with defs type PawnKindDef.";
                string factionName = Get(a, "faction") ?? "none";
                Faction faction = null;
                if (factionName == "player") faction = Faction.OfPlayer;
                else if (factionName != "none")
                {
                    faction = Find.FactionManager.AllFactions.FirstOrDefault(f => f.def.defName == factionName);
                    if (faction == null) return "Refused: no faction of def " + factionName + " in this game.";
                }
                var made = new List<string>();
                for (int i = 0; i < Math.Min(count, 20); i++)
                {
                    var pawn = PawnGenerator.GeneratePawn(kind, faction);
                    GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(cell, map, 4), map);
                    made.Add(PawnLine(pawn));
                }
                return "Spawned:\n  " + string.Join("\n  ", made.ToArray());
            }
            string defName = Get(a, "def");
            if (defName == null) return "Refused: name the def (or pawnKind for a pawn).";
            var def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def == null) return "Refused: no ThingDef " + defName + ". Look with defs.";
            if (def.category == ThingCategory.Pawn) return "Refused: " + defName + " is a pawn's def: spawn a pawn by its pawnKind.";
            var stuff = StuffFor(def, a, out why);
            if (why != null) return why;
            var placed = new List<string>();
            if (def.category == ThingCategory.Building)
            {
                var b = ThingMaker.MakeThing(def, stuff);
                if (def.CanHaveFaction) b.SetFaction(Faction.OfPlayer);
                var spawned = GenSpawn.Spawn(b, cell, map, Rot4.North);
                return "Spawned " + Describe(spawned) + ".";
            }
            int left = count;
            while (left > 0)
            {
                var t = ThingMaker.MakeThing(def, stuff);
                t.stackCount = Math.Min(left, Math.Max(1, def.stackLimit));
                left -= t.stackCount;
                Thing result;
                if (!GenPlace.TryPlaceThing(t, cell, map, ThingPlaceMode.Near, out result)) return "Refused: no room near " + Cell(cell) + ". Placed so far: " + string.Join("; ", placed.ToArray());
                placed.Add(Describe(result));
            }
            return "Spawned:\n  " + string.Join("\n  ", placed.ToArray());
        }

        public static string Wear(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            var p = PawnById(map, Get(a, "pawn"));
            if (p == null || p.apparel == null) return "Refused: no pawn " + Get(a, "pawn") + " that wears apparel on this map.";
            if (Get(a, "strip") == "true")
            {
                int n = p.apparel.WornApparel.Count;
                p.apparel.DestroyAll();
                return "Took off and destroyed " + n + " pieces of apparel from " + p.LabelShort + ".";
            }
            string defName = Get(a, "def");
            var def = defName != null ? DefDatabase<ThingDef>.GetNamedSilentFail(defName) : null;
            if (def == null || !def.IsApparel) return "Refused: " + (defName ?? "(none)") + " is not an apparel ThingDef. Look with defs q:<name>.";
            string why;
            var stuff = StuffFor(def, a, out why);
            if (why != null) return why;
            var ap = (Apparel)ThingMaker.MakeThing(def, stuff);
            p.apparel.Wear(ap, true, false);
            return p.LabelShort + " now wears:\n  " + string.Join("\n  ", p.apparel.WornApparel.Select(x => Describe(x)).ToArray());
        }

        public static string Equip(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            var p = PawnById(map, Get(a, "pawn"));
            if (p == null || p.equipment == null) return "Refused: no pawn " + Get(a, "pawn") + " that holds equipment on this map.";
            string defName = Get(a, "def");
            var def = defName != null ? DefDatabase<ThingDef>.GetNamedSilentFail(defName) : null;
            if (def == null || !def.IsWeapon) return "Refused: " + (defName ?? "(none)") + " is not a weapon ThingDef.";
            string why;
            var stuff = StuffFor(def, a, out why);
            if (why != null) return why;
            var eq = (ThingWithComps)ThingMaker.MakeThing(def, stuff);
            if (p.equipment.Primary != null) p.equipment.DestroyEquipment(p.equipment.Primary);
            p.equipment.AddEquipment(eq);
            return p.LabelShort + " now holds " + Describe(eq) + ".";
        }

        public static string Time(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var tm = Find.TickManager;
            string speed = Get(a, "speed");
            if (speed != null)
            {
                switch (speed.ToLowerInvariant())
                {
                    case "paused": tm.CurTimeSpeed = TimeSpeed.Paused; break;
                    case "normal": tm.CurTimeSpeed = TimeSpeed.Normal; break;
                    case "fast": tm.CurTimeSpeed = TimeSpeed.Fast; break;
                    case "superfast": tm.CurTimeSpeed = TimeSpeed.Superfast; break;
                    case "ultrafast": tm.CurTimeSpeed = TimeSpeed.Ultrafast; break;
                    default: return "Refused: speed is paused, normal, fast, superfast or ultrafast.";
                }
            }
            int ticks = Math.Max(0, Math.Min(2500, Int(a, "ticks", 0)));
            int before = tm.TicksGame;
            for (int i = 0; i < ticks; i++) tm.DoSingleTick();
            return "Tick " + tm.TicksGame + (ticks > 0 ? " (advanced " + (tm.TicksGame - before) + ")" : "") + ", speed " + tm.CurTimeSpeed + ".";
        }

        public static string Camera(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            IntVec3 cell;
            string why;
            string id = Get(a, "id");
            if (id != null)
            {
                var t = ThingById(map, id);
                if (t == null) return "Refused: no thing " + id + " on this map.";
                cell = t.PositionHeld;
            }
            else if (!TryCell(a, map, out cell, out why)) return why ?? "Refused: give id, or x and z.";
            CameraJumper.TryJump(cell, map);
            return "The camera is over " + Cell(cell) + ".";
        }

        public static string Select(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            Find.Selector.ClearSelection();
            var picked = new List<string>();
            foreach (var id in Lines(a, "ids"))
            {
                var t = ThingById(map, id);
                if (t == null || !t.Spawned) return "Refused: no thing " + id + " on this map that can be selected.";
                Find.Selector.Select(t, false, true);
                picked.Add(Describe(t));
            }
            return picked.Count == 0 ? "Selection cleared." : "Selected:\n  " + string.Join("\n  ", picked.ToArray());
        }

        public static string Dev(string arg)
        {
            var a = Args(arg);
            string dev = Get(a, "devMode"), god = Get(a, "godMode");
            if (dev != null) Prefs.DevMode = dev == "true";
            if (god != null) DebugSettings.godMode = god == "true";
            return "Dev mode " + (Prefs.DevMode ? "on" : "off") + ", god mode " + (DebugSettings.godMode ? "on" : "off") + ".";
        }

        // ── the dev menu ─────────────────────────────────────────────────

        private static DebugActionNode Root()
        {
            Dialog_Debug.TrySetupNodeGraph();
            return Dialog_Debug.rootNode;
        }

        private static DebugActionNode Child(DebugActionNode node, string label, out string why)
        {
            why = null;
            node.TrySetupChildren();
            var kids = node.children;
            var hit = kids.FirstOrDefault(c => c.label == label)
                ?? kids.FirstOrDefault(c => string.Equals(c.label, label, StringComparison.OrdinalIgnoreCase))
                ?? kids.FirstOrDefault(c => string.Equals(c.label.TrimEnd('.'), label.TrimEnd('.'), StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
            var some = kids.Where(c => c.label.IndexOf(label, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (some.Count == 1) return some[0];
            why = "Refused: \"" + label + "\" is not an entry of " + (node.label ?? "the dev menu") + (some.Count > 1 ? "; it matches " + string.Join(", ", some.Take(12).Select(c => "\"" + c.label + "\"").ToArray()) : "") + ". List it to see its entries.";
            return null;
        }

        private static DebugActionNode Walk(string[] path, out string why)
        {
            why = null;
            var node = Root();
            foreach (var seg in path)
            {
                node = Child(node, seg, out why);
                if (node == null) return null;
            }
            node.TrySetupChildren();
            return node;
        }

        private static string Kind(DebugActionNode n)
        {
            if (n.children.Count > 0 || n.childGetter != null) return "menu";
            switch (n.actionType)
            {
                case DebugActionType.ToolMap: return "tool: click a cell";
                case DebugActionType.ToolMapForPawns: return "tool: click a pawn";
                case DebugActionType.ToolWorld: return "tool: world";
                default: return "action";
            }
        }

        public static string DebugList(string arg)
        {
            var a = Args(arg);
            string why;
            var node = Walk(Lines(a, "path"), out why);
            if (node == null) return why;
            string q = (Get(a, "q") ?? "").ToLowerInvariant();
            var kids = node.children.Where(c => c.VisibleNow && (q.Length == 0 || c.label.ToLowerInvariant().Contains(q))).ToList();
            int limit = Math.Max(1, Math.Min(400, Int(a, "limit", 150)));
            var sb = new StringBuilder();
            sb.AppendLine((node.parent == null ? "The dev menu's tabs" : node.label) + ": " + kids.Count + " entries" + (kids.Count > limit ? ", the first " + limit : "") + ".");
            string cat = null;
            foreach (var c in kids.Take(limit))
            {
                if (c.category != cat && c.category != null) { sb.AppendLine("[" + c.category + "]"); cat = c.category; }
                sb.AppendLine("  " + c.label + "  (" + Kind(c) + ")");
            }
            return sb.ToString();
        }

        private static readonly FieldInfo OptionsField = typeof(Dialog_DebugOptionListLister).GetField("options", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo ClickField = typeof(DebugTool).GetField("clickAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static Type ChannelType()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType("ModMixer.Bridge.GameChannel", false);
                if (t != null) return t;
            }
            return null;
        }

        private static void SetCell(bool on, IntVec3 cell)
        {
            var t = ChannelType();
            if (t == null) return;
            t.GetField("CellOverride").SetValue(null, cell);
            t.GetField("CellOverrideOn").SetValue(null, on);
        }

        private static Dialog_DebugOptionListLister TopLister()
        {
            var ws = Find.WindowStack;
            for (int i = ws.Count - 1; i >= 0; i--)
            {
                var l = ws[i] as Dialog_DebugOptionListLister;
                if (l != null) return l;
            }
            return null;
        }

        // A tool the dev menu left armed, clicked at the cell, then put down.
        private static string ClickTool(bool haveCell, IntVec3 cell, List<string> log)
        {
            var tool = DebugTools.curTool;
            if (tool == null) return null;
            DebugTools.curTool = null;
            if (!haveCell) return "Refused: that entry is a tool that is clicked on the map: give x and z (or near).";
            var click = ClickField != null ? ClickField.GetValue(tool) as Action : null;
            if (click == null) return "Refused: the tool could not be read (this game's DebugTool has no clickAction).";
            SetCell(true, cell);
            try { click(); } finally { SetCell(false, cell); }
            log.Add("clicked " + Cell(cell));
            return null;
        }

        public static string DebugRun(string arg)
        {
            var a = Args(arg);
            string why;
            var node = Walk(Lines(a, "path"), out why);
            if (node == null) return why;
            if (node.children.Count > 0) return "Refused: \"" + node.label + "\" is a menu. List it and run one of its entries.";
            var map = Find.CurrentMap;
            IntVec3 cell = IntVec3.Invalid;
            bool haveCell = map != null && TryCell(a, map, out cell, out why);
            if (why != null) return why;
            var log = new List<string>();
            int windowsBefore = Find.WindowStack.Count;

            if (node.actionType == DebugActionType.ToolMapForPawns && node.pawnAction != null)
            {
                // Handed the pawn, not clicked: the same call the tool makes for each pawn under the mouse.
                string pid = Get(a, "pawn");
                var pawn = map != null ? PawnById(map, pid) : null;
                if (pawn == null) return "Refused: \"" + node.label + "\" is done to a pawn: give pawn (its id).";
                node.pawnAction(pawn);
                log.Add("done to " + pawn.LabelShort);
            }
            else
            {
                node.Enter(null);
                log.Add("ran " + node.label);
                string toolWhy = ClickTool(haveCell, cell, log);
                if (toolWhy != null) return toolWhy;
            }

            foreach (var pick in Lines(a, "pick"))
            {
                var lister = TopLister();
                if (lister == null) return string.Join("; ", log.ToArray()) + ". Refused: nothing is asking for a choice, so \"" + pick + "\" was not picked.";
                var options = OptionsField != null ? OptionsField.GetValue(lister) as List<DebugMenuOption> : null;
                if (options == null) return "Refused: the options could not be read.";
                var hit = options.Where(o => o.label == pick).ToList();
                if (hit.Count == 0) hit = options.Where(o => string.Equals(o.label, pick, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hit.Count == 0) hit = options.Where(o => o.label.IndexOf(pick, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (hit.Count != 1)
                {
                    var names = options.Select(o => o.label).Take(60).ToArray();
                    return string.Join("; ", log.ToArray()) + ". Refused: \"" + pick + "\" " + (hit.Count == 0 ? "is not one of the choices" : "matches " + hit.Count + " choices") + ". The choices (" + options.Count + "): " + string.Join(" | ", names);
                }
                lister.Close(false);
                var opt = hit[0];
                if (opt.mode == DebugMenuOptionMode.Tool)
                {
                    if (!haveCell) return string.Join("; ", log.ToArray()) + ". Refused: \"" + opt.label + "\" is clicked on the map: give x and z (or near).";
                    SetCell(true, cell);
                    try { opt.method(); } finally { SetCell(false, cell); }
                    log.Add("picked " + opt.label + " at " + Cell(cell));
                }
                else
                {
                    opt.method();
                    log.Add("picked " + opt.label);
                }
                string after = ClickTool(haveCell, cell, log);
                if (after != null) return after;
            }

            var left = TopLister();
            var text = new StringBuilder();
            text.Append("Done: ").Append(string.Join("; ", log.ToArray())).Append('.');
            if (left != null)
            {
                var options = OptionsField != null ? OptionsField.GetValue(left) as List<DebugMenuOption> : null;
                left.Close(false);
                text.Append("\nIt then asked for a choice, which was closed unanswered. Run it again with pick, one of (");
                text.Append(options != null ? options.Count : 0).Append("): ");
                if (options != null) text.Append(string.Join(" | ", options.Select(o => o.label).Take(80).ToArray()));
            }
            else if (Find.WindowStack.Count > windowsBefore)
            {
                text.Append("\nWindows open now: ").Append(string.Join(", ", Find.WindowStack.Windows.Select(w => w.GetType().Name).ToArray()));
            }
            return text.ToString();
        }
    }
}
