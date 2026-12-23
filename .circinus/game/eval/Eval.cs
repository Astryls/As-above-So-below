using System; using System.Linq; using RimWorld; using Verse;
public static class CircinusEval {
  public static string Run() {
    var p = Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(x => x.ThingID == "Human107898")
      ?? Find.CurrentMap.mapPawns.AllPawns.FirstOrDefault(x => x.ThingID == "Human107898");
    return p == null ? "pawn gone (not on map, not a world pawn)" : $"spawned={p.Spawned} worldPawn={Find.WorldPawns.Contains(p)} pos={(p.Spawned ? p.Position.ToString() : "-")} dead={p.Dead}";
  }
}