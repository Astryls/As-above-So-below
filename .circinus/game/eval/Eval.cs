using System; using System.Linq; using Verse; using RimWorld; using Verse.AI;
public static class CircinusEval {
  public static string Run() {
    var map = Find.CurrentMap; string s = "tick " + Find.TickManager.TicksGame + "\n";
    s += string.Join(", ", map.listerThings.AllThings.Where(x => x.def.defName.StartsWith("AB")).Select(x => x.def.defName.Replace("AB2_","").Replace("AB_","") + "@" + x.Position.x + "," + x.Position.z)) + "\n";
    foreach (var z in map.zoneManager.AllZones.OfType<Zone_Stockpile>()) s += z.label + ": " + string.Join(", ", z.AllContainedThings.Where(t => t.def.category == ThingCategory.Item).Select(t => t.stackCount + " " + t.def.defName)) + "\n";
    var a = map.mapPawns.FreeColonists.First();
    s += a.LabelShort + " at " + a.Position + " reach (90,425)=" + a.CanReach(new IntVec3(90,0,425), PathEndMode.OnCell, Danger.Deadly) + " reach (78,40)=" + a.CanReach(new IntVec3(78,0,40), PathEndMode.OnCell, Danger.Deadly);
    return s;
  }
}