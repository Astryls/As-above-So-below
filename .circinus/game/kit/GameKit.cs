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
// ORDERS, WORK, INCIDENTS AND EVENTS (0.191, KERN-0.191). Order gives
// pawns the orders a player gives drafted colonists (draft, move, attack,
// stop), by the same jobs the game's own right click makes, so a pawn does
// what a player's would. Work sets the work tab's priorities. Incident
// fires an incident as the storyteller would, forced, with the points,
// faction, strategy and arrival named. Events reads what has happened since
// a cursor: the Recorder, a Unity component that looks at the colony four
// times a real second, keeps the log, so nothing is missed between calls;
// it can pause the game the moment an event of a named kind arrives, so an
// agent that is still thinking does not lose the colony meanwhile. It is a
// MonoBehaviour as the bridge's own per frame host is, which Waylith's
// Unity layer runs as Unity does; it keeps time with a Stopwatch.
// Rejected for the log: Harmony patches on the game's own events (the kit
// has no Harmony reference, and a patch from an assembly rebuilt per game
// version outlives it), and a map component (it would be saved into the
// test's save and fail to load once the kit was rebuilt).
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
using Verse.AI;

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
            EnsureRecorder();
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

        // ── orders (0.191) ───────────────────────────────────────────────

        private static List<Pawn> PawnsOf(Dictionary<string, string> a, Map map, out string why)
        {
            why = null;
            var ids = Lines(a, "pawns");
            if (ids.Length == 0 && Get(a, "pawn") != null) ids = new[] { Get(a, "pawn") };
            if (ids.Length == 0) { why = "Refused: name the pawns (their ids)."; return null; }
            var list = new List<Pawn>();
            foreach (var id in ids)
            {
                var p = PawnById(map, id);
                if (p == null || !p.Spawned) { why = "Refused: no pawn " + id + " on this map."; return null; }
                list.Add(p);
            }
            return list;
        }

        private static bool Draftable(Pawn p) => p.drafter != null && !p.Dead && !p.Downed;

        public static string Order(string arg)
        {
            EnsureRecorder();
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            string why;
            var pawns = PawnsOf(a, map, out why);
            if (pawns == null) return why;
            string what = (Get(a, "do") ?? "").ToLowerInvariant();
            var lines = new List<string>();
            switch (what)
            {
                case "draft":
                case "undraft":
                    foreach (var p in pawns)
                    {
                        if (!Draftable(p) || p.Faction != Faction.OfPlayer) { lines.Add(p.LabelShort + ": cannot be drafted (not a colonist who can stand)"); continue; }
                        p.drafter.Drafted = what == "draft";
                        lines.Add(p.LabelShort + (p.Drafted ? " drafted" : " undrafted"));
                    }
                    break;
                case "fire_at_will":
                case "hold_fire":
                    foreach (var p in pawns)
                    {
                        if (p.drafter == null) { lines.Add(p.LabelShort + ": not a colonist"); continue; }
                        p.drafter.FireAtWill = what == "fire_at_will";
                        lines.Add(p.LabelShort + (p.drafter.FireAtWill ? " fires at will" : " holds fire"));
                    }
                    break;
                case "move":
                {
                    IntVec3 cell;
                    if (!TryCell(a, map, out cell, out why)) return why ?? "Refused: move needs x and z (or near).";
                    var taken = new HashSet<IntVec3>();
                    foreach (var p in pawns)
                    {
                        if (!Draftable(p)) { lines.Add(p.LabelShort + ": cannot move (downed or dead)"); continue; }
                        if (p.drafter != null && p.Faction == Faction.OfPlayer && !p.Drafted) p.drafter.Drafted = true;
                        var dest = RCellFinder.BestOrderedGotoDestNear(cell, p, c => !taken.Contains(c));
                        if (!dest.IsValid) { lines.Add(p.LabelShort + ": no cell it can reach near " + Cell(cell)); continue; }
                        taken.Add(dest);
                        var job = JobMaker.MakeJob(JobDefOf.Goto, dest);
                        job.playerForced = true;
                        bool took = p.jobs.TryTakeOrderedJob(job, JobTag.DraftedOrder, false);
                        lines.Add(p.LabelShort + (took ? " goes to " + Cell(dest) : " refused the order"));
                    }
                    break;
                }
                case "attack":
                {
                    var target = ThingById(map, Get(a, "target"));
                    if (target == null || !target.Spawned) return "Refused: attack needs target, the id of a thing on this map.";
                    foreach (var p in pawns)
                    {
                        if (!Draftable(p)) { lines.Add(p.LabelShort + ": cannot attack (downed or dead)"); continue; }
                        if (p.drafter != null && p.Faction == Faction.OfPlayer && !p.Drafted) p.drafter.Drafted = true;
                        bool ranged = p.equipment != null && p.equipment.Primary != null && p.equipment.Primary.def.IsRangedWeapon && Get(a, "melee") != "true";
                        var job = JobMaker.MakeJob(ranged ? JobDefOf.AttackStatic : JobDefOf.AttackMelee, target);
                        job.playerForced = true;
                        bool took = p.jobs.TryTakeOrderedJob(job, JobTag.DraftedOrder, false);
                        lines.Add(p.LabelShort + (took ? (ranged ? " shoots at " : " goes for ") + target.LabelShort : " refused the order"));
                    }
                    break;
                }
                case "stop":
                    foreach (var p in pawns)
                    {
                        if (p.jobs == null) continue;
                        p.jobs.EndCurrentJob(JobCondition.InterruptForced, true);
                        lines.Add(p.LabelShort + " stopped");
                    }
                    break;
                default:
                    return "Refused: do is draft, undraft, move, attack, stop, fire_at_will or hold_fire.";
            }
            return string.Join("\n", lines.ToArray()) + "\nTick " + Find.TickManager.TicksGame + ", speed " + Find.TickManager.CurTimeSpeed + ".";
        }

        // ── work (0.191) ─────────────────────────────────────────────────

        public static string Work(string arg)
        {
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            string why;
            var pawns = PawnsOf(a, map, out why);
            if (pawns == null) return why;
            string typeName = Get(a, "workType");
            var sb = new StringBuilder();
            if (typeName != null)
            {
                var def = DefDatabase<WorkTypeDef>.GetNamedSilentFail(typeName)
                    ?? DefDatabase<WorkTypeDef>.AllDefsListForReading.FirstOrDefault(d => string.Equals(d.labelShort, typeName, StringComparison.OrdinalIgnoreCase));
                if (def == null) return "Refused: no work type " + typeName + ". Its defNames: " + string.Join(", ", DefDatabase<WorkTypeDef>.AllDefsListForReading.Select(d => d.defName).ToArray());
                int priority = Int(a, "priority", -1);
                if (priority < 0 || priority > 4) return "Refused: priority is 0 (off) to 4; 1 is first.";
                if (priority > 1 && !Find.PlaySettings.useWorkPriorities)
                {
                    Find.PlaySettings.useWorkPriorities = true;
                    sb.AppendLine("Manual priorities were off; they are on now.");
                }
                foreach (var p in pawns)
                {
                    if (p.workSettings == null || !p.workSettings.EverWork) { sb.AppendLine(p.LabelShort + ": does no work"); continue; }
                    if (priority > 0 && p.WorkTypeIsDisabled(def)) { sb.AppendLine(p.LabelShort + ": cannot do " + def.labelShort); continue; }
                    p.workSettings.SetPriority(def, priority);
                    sb.AppendLine(p.LabelShort + ": " + def.labelShort + " " + (priority == 0 ? "off" : priority.ToString()));
                }
                return sb.ToString();
            }
            sb.AppendLine("Manual priorities " + (Find.PlaySettings.useWorkPriorities ? "on" : "off") + ".");
            foreach (var p in pawns)
            {
                if (p.workSettings == null || !p.workSettings.EverWork) { sb.AppendLine(p.LabelShort + ": does no work"); continue; }
                var parts = DefDatabase<WorkTypeDef>.AllDefsListForReading.OrderByDescending(d => d.naturalPriority)
                    .Select(d => d.defName + " " + (p.WorkTypeIsDisabled(d) ? "-" : p.workSettings.GetPriority(d).ToString()))
                    .ToArray();
                sb.AppendLine(p.LabelShort + ": " + string.Join(", ", parts));
            }
            return sb.ToString();
        }

        // ── incidents (0.191) ────────────────────────────────────────────

        public static string Incident(string arg)
        {
            EnsureRecorder();
            string no = NotPlaying();
            if (no != null) return no;
            var a = Args(arg);
            var map = Find.CurrentMap;
            string name = Get(a, "def");
            var def = name != null ? DefDatabase<IncidentDef>.GetNamedSilentFail(name) : null;
            if (def == null) return "Refused: no IncidentDef " + (name ?? "(none)") + ". Look with defs type IncidentDef (RaidEnemy, ManhunterPack, Infestation...).";
            var parms = StorytellerUtility.DefaultParmsNow(def.category, map);
            parms.forced = true;
            parms.target = map;
            string pts = Get(a, "points");
            float points;
            if (pts != null && float.TryParse(pts, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out points)) parms.points = Math.Max(35f, Math.Min(20000f, points));
            string fac = Get(a, "faction");
            if (fac != null)
            {
                var fdef = DefDatabase<FactionDef>.GetNamedSilentFail(fac);
                var faction = fdef != null ? Find.FactionManager.FirstFactionOfDef(fdef) : null;
                if (faction == null) return "Refused: no faction of def " + fac + " in this game. Look with defs type FactionDef.";
                parms.faction = faction;
            }
            string strat = Get(a, "strategy");
            if (strat != null)
            {
                parms.raidStrategy = DefDatabase<RaidStrategyDef>.GetNamedSilentFail(strat);
                if (parms.raidStrategy == null) return "Refused: no RaidStrategyDef " + strat + " (ImmediateAttack, ImmediateAttackSmart, StageThenAttack, Siege...).";
            }
            string arrival = Get(a, "arrival");
            if (arrival != null)
            {
                parms.raidArrivalMode = DefDatabase<PawnsArrivalModeDef>.GetNamedSilentFail(arrival);
                if (parms.raidArrivalMode == null) return "Refused: no PawnsArrivalModeDef " + arrival + " (EdgeWalkIn, EdgeDrop, CenterDrop...).";
            }
            bool could = def.Worker.CanFireNow(parms);
            bool fired = def.Worker.TryExecute(parms);
            var sb = new StringBuilder();
            sb.Append(fired ? "Fired " : "Did not fire ").Append(def.defName).Append(" with ").Append(Math.Round(parms.points)).Append(" points");
            if (parms.faction != null) sb.Append(", ").Append(parms.faction.Name);
            if (parms.raidStrategy != null) sb.Append(", ").Append(parms.raidStrategy.defName);
            if (parms.raidArrivalMode != null) sb.Append(", ").Append(parms.raidArrivalMode.defName);
            sb.Append('.');
            if (!fired) sb.Append(could ? " The incident's worker found no way to do it here (no faction, no room, no target)." : " It cannot happen here now (its worker says so; a raid needs a hostile faction).");
            return sb.ToString();
        }

        // ── events (0.191) ───────────────────────────────────────────────

        internal const string RecorderName = "CircinusKitRecorder";

        private static void EnsureRecorder()
        {
            if (Recorder.Live != null) return;
            // A kit built before this one (another assembly, so another
            // Recorder type) may have left a recorder running: the newest
            // names itself in the app domain, which every kit shares, and an
            // older one that sees another name there stops looking. Nothing
            // is destroyed: only what the bridge itself uses of Unity's API
            // (a GameObject, DontDestroyOnLoad, AddComponent) is relied on,
            // since Waylith's Unity layer is known to have that much.
            var go = new UnityEngine.GameObject(RecorderName);
            UnityEngine.Object.DontDestroyOnLoad(go);
            Recorder.Live = go.AddComponent<Recorder>();
            AppDomain.CurrentDomain.SetData(RecorderName, Recorder.Live.Id);
        }

        public static string Events(string arg)
        {
            EnsureRecorder();
            var a = Args(arg);
            var r = Recorder.Live;
            r.Look();
            var pause = Lines(a, "pauseOn");
            if (pause.Length > 0) r.PauseOn = new HashSet<string>(pause.Select(k => k.ToLowerInvariant()));
            if (Get(a, "pauseOff") == "true") r.PauseOn = null;
            long since = 0;
            long.TryParse(Get(a, "since") ?? "0", out since);
            var kinds = Lines(a, "kinds").Select(k => k.ToLowerInvariant()).ToArray();
            var sb = new StringBuilder();
            sb.Append("recorder ").Append(r.Id).Append(" next ").Append(r.Next).Append(" tick ").Append(Current.ProgramState == ProgramState.Playing ? Find.TickManager.TicksGame : 0);
            sb.Append(" speed ").Append(Current.ProgramState == ProgramState.Playing ? Find.TickManager.CurTimeSpeed.ToString() : "-");
            if (r.Paused != null) { sb.Append(" paused-for ").Append(r.Paused); r.Paused = null; }
            sb.AppendLine();
            foreach (var e in r.Log)
            {
                if (e.Seq < since) continue;
                if (kinds.Length > 0 && !kinds.Contains(e.Kind)) continue;
                sb.Append(e.Seq).Append(' ').Append(e.Tick).Append(' ').Append(e.Kind).Append(": ").AppendLine(e.Text);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// The colony's events (0.191): looks four times a real second and logs
    /// what changed, numbered, the last 500 kept. Kinds: threat (a red
    /// letter), letter (any other), hostiles (more hostile pawns standing
    /// on the map than before), calm (none left standing), downed, recovered, died, mental, hurt
    /// (a colonist lost a tenth of their health or more since the last
    /// look), fire.
    /// </summary>
    public sealed class Recorder : UnityEngine.MonoBehaviour
    {
        public static Recorder Live;

        public struct Event
        {
            public long Seq;
            public int Tick;
            public string Kind;
            public string Text;
        }

        public readonly string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public readonly List<Event> Log = new List<Event>();
        public long Next = 1;
        public HashSet<string> PauseOn;
        public string Paused;

        private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        private long lastLook = -1000;
        private int errors;
        private bool retired;
        private Map map;
        private readonly HashSet<int> letters = new HashSet<int>();
        private readonly Dictionary<Pawn, string> state = new Dictionary<Pawn, string>();
        private readonly Dictionary<Pawn, float> health = new Dictionary<Pawn, float>();
        private int hostiles;
        private int fires;
        private bool primed;

        private void OnDestroy()
        {
            if (Live == this) Live = null;
        }

        private void Update()
        {
            if (errors > 20 || retired) return;
            if (!(AppDomain.CurrentDomain.GetData(Kit.RecorderName) as string == Id)) { retired = true; return; }
            long now = clock.ElapsedMilliseconds;
            if (now - lastLook < 250) return;
            lastLook = now;
            try { Look(); }
            catch (Exception ex)
            {
                errors++;
                if (errors == 1) Verse.Log.Warning("[Circinus] the event recorder failed to look: " + ex.Message);
            }
        }

        private void Add(string kind, string text)
        {
            var e = new Event { Seq = Next++, Tick = Find.TickManager != null ? Find.TickManager.TicksGame : 0, Kind = kind, Text = text };
            Log.Add(e);
            if (Log.Count > 500) Log.RemoveRange(0, Log.Count - 500);
            if (PauseOn != null && (PauseOn.Contains(kind) || PauseOn.Contains("any")) && Find.TickManager != null && Find.TickManager.CurTimeSpeed != TimeSpeed.Paused)
            {
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                Paused = kind;
                PauseOn = null;
            }
        }

        public void Look()
        {
            if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
            var m = Find.CurrentMap;
            if (m != map)
            {
                // A new map (or the first look): what is there now is the start, not news.
                map = m;
                primed = false;
                state.Clear();
                health.Clear();
            }
            foreach (var l in Find.LetterStack.LettersListForReading)
            {
                if (letters.Contains(l.ID)) continue;
                letters.Add(l.ID);
                if (!primed) continue;
                bool threat = l.def == LetterDefOf.ThreatBig || l.def == LetterDefOf.ThreatSmall;
                Add(threat ? "threat" : "letter", "\"" + l.Label.ToString() + "\" (" + l.def.defName + ")");
            }
            var colonists = m.mapPawns.FreeColonistsSpawned.ToList();
            foreach (var p in colonists)
            {
                string now = p.Dead ? "dead" : p.Downed ? "downed" : p.InMentalState ? "mental:" + p.MentalStateDef.defName : "up";
                string was;
                if (state.TryGetValue(p, out was) && primed && was != now)
                {
                    if (now == "downed") Add("downed", p.ThingID + " " + p.LabelShort + " is down at " + Cell(p.Position));
                    else if (now.StartsWith("mental:")) Add("mental", p.ThingID + " " + p.LabelShort + ": " + p.MentalStateDef.label);
                    else if (now == "up" && was == "downed") Add("recovered", p.ThingID + " " + p.LabelShort + " is up");
                }
                state[p] = now;
                float h = p.health != null && p.health.summaryHealth != null ? p.health.summaryHealth.SummaryHealthPercent : 1f;
                float before;
                if (health.TryGetValue(p, out before) && primed && before - h >= 0.1f)
                    Add("hurt", p.ThingID + " " + p.LabelShort + " health " + Math.Round(h * 100f) + "% (was " + Math.Round(before * 100f) + "%)");
                if (!health.ContainsKey(p) || before - h >= 0.1f || h > before) health[p] = h;
            }
            foreach (var p in state.Keys.Where(p => !colonists.Contains(p)).ToList())
            {
                if (p.Dead && state[p] != "dead") Add("died", p.ThingID + " " + p.LabelShort + " died");
                state.Remove(p);
                health.Remove(p);
            }
            int h2 = m.mapPawns.AllPawnsSpawned.Count(p => !p.Downed && !p.Dead && p.HostileTo(Faction.OfPlayer));
            if (primed && h2 > hostiles) Add("hostiles", (h2 - hostiles) + " more hostile pawns on the map (" + h2 + " now)");
            if (primed && h2 == 0 && hostiles > 0) Add("calm", "no hostile pawns left standing");
            hostiles = h2;
            int f2 = m.listerThings.ThingsOfDef(ThingDefOf.Fire).Count;
            if (primed && f2 > 0 && fires == 0) Add("fire", f2 + " fires on the map");
            fires = f2;
            primed = true;
        }

        private static string Cell(IntVec3 c) => "(" + c.x + ", " + c.z + ")";
    }
}
