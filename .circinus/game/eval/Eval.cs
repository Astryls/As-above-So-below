using System; using System.Linq; using Verse; using RimWorld;
public static class CircinusEval { public static string Run() {
 var map = Find.CurrentMap; var c = new IntVec3(122,0,370); var up = new IntVec3(122,0,622);
 string s = "before "+up.GetTerrain(map).defName;
 map.roofGrid.SetRoof(c, null); s += " removed "+up.GetTerrain(map).defName;
 map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed); s += " rebuilt "+up.GetTerrain(map).defName;
 var nat = DefDatabase<RoofDef>.GetNamed("RoofRockThin"); var c2 = new IntVec3(110,0,380);
 s += " | thin rock over "+c2.GetTerrain(map).defName+": "; map.roofGrid.SetRoof(c2, nat); s += new IntVec3(110,0,632).GetTerrain(map).defName; map.roofGrid.SetRoof(c2, null);
 return s; } }