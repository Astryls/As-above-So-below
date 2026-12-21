using System; using System.Linq; using Verse; using RimWorld;
public static class CircinusEval {
  public static string Run() {
    var map = Find.CurrentMap; string s = "";
    foreach (var pos in new[]{ new IntVec3(56,0,596), new IntVec3(56,0,404), new IntVec3(70,0,604) }) {
      var car = map.listerThings.AllThings.First(t => t.def.defName == "AB2_Elevator" && t.Position == pos);
      s += pos + ": ";
      foreach (var c in car.OccupiedRect().ExpandedBy(1)) s += c.GetTerrain(map).defName.Replace("AB_","") + (c.Standable(map) ? "+" : "-") + " ";
      s += "\n";
    }
    return s;
  }
}