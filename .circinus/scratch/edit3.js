const fs = require("fs");
process.chdir("Source/V2");
function edit(p, pairs) { let s = fs.readFileSync(p, "utf8"); const crlf = s.includes("\r\n"); for (let [a, b] of pairs) { if (crlf) { a = a.replace(/\n/g, "\r\n"); b = b.replace(/\n/g, "\r\n"); } if (!s.includes(a)) throw new Error(p + ": " + a.slice(0, 60)); s = s.replace(a, b); } fs.writeFileSync(p, s); }

edit("ABShamblerCrossLevel.cs", [
[`        public static void ResetCounters()
        {`, `        /// <summary>Verdicts are keyed by pawn id with an absolute tick: an earlier save of
        /// the same colony brings back the same ids at an earlier TicksGame.</summary>
        [ABGameReset]
        public static void ResetForNewGame()
        {
            dropCache.Clear();
        }

        public static void ResetCounters()
        {`],
[`                ABWormhole.TryGetTransit(map, pawn.Position, enemyTarget.Position, null,
                    out near, out Building_Door _, enemyTarget);
            }`, `                ABWormhole.TryGetTransit(map, pawn.Position, enemyTarget.Position, null,
                    out near, out far, enemyTarget);
                if (near != null && !LetsThrough(near, far, pawn))
                {
                    // Same rule as the walkable branch: no wall is worth bashing toward a
                    // link that will refuse this pawn once it gets there.
                    return Drop(pawn, enemyTarget, now, out drop);
                }
            }`]]);

edit("ABPollutionCount.cs", [
[`                map.events.BuildingSpawned += _ => e.stale = true;
                map.events.BuildingDespawned += _ => e.stale = true;`, `                // Only an edifice whose def is never pollutable changes EverPollutable for its
                // cell; conduits, furniture and frames do not move the count.
                map.events.BuildingSpawned += b => { if (ChangesCount(b)) e.stale = true; };
                map.events.BuildingDespawned += b => { if (ChangesCount(b)) e.stale = true; };`],
[`        public static int CountFor(Map map)`, `        private static bool ChangesCount(Building b)
        {
            return b != null && b.def.IsEdifice() && !b.def.EverPollutable;
        }

        public static int CountFor(Map map)`]]);

edit("ABBelowSelectionDraw.cs", [
[`            if (ins.operand is LocalBuilder lb) return lb.LocalIndex;`, `            if (ins.operand is LocalVariableInfo lv) return lv.LocalIndex;`],
[`                    worldPos = local;
                    localized++;
                }
            }
            catch
            {
            }`, `                    worldPos = local;
                    localized++;
                }
            }
            catch (Exception e)
            {
                ABGuard.Disable(ABGuard.Rendering, e, "V2 below selection brackets");
            }`]]);

// The drag box was confirmed working (run #5/#6); drop its probe patch, keep the bracket probe.
let p = "ABDevTools.V2SelectionProbe.cs";
let s = fs.readFileSync(p, "utf8");
const a = s.indexOf("    [HarmonyPatch(typeof(DragBox)");
const b = s.indexOf("    public static partial class ABDevTools");
if (a < 0 || b < 0) throw new Error("probe split");
s = s.slice(0, a) + s.slice(b);
s = s.replace(`            sb.Append("\\n  drag box: ").Append(Patch_DragBox_ABProbe.activeCalls).Append(" active OnGUI call(s), ")
                .Append(Patch_DragBox_ABProbe.validCalls).Append(" valid; last: ").Append(Patch_DragBox_ABProbe.last);
`, "");
if (s.includes("Patch_DragBox_ABProbe")) throw new Error("drag refs left");
fs.writeFileSync(p, s);
console.log("ok");
