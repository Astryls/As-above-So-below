using System; using System.Linq; using Verse; using RimWorld;
public static class CircinusEval { public static string Run() {
 var map = Find.CurrentMap; var p = map.mapPawns.FreeColonists.First(x=>x.ThingID=="Human348");
 return "pos "+p.Position+" job "+p.CurJobDef+" terrain "+p.Position.GetTerrain(map).defName+" moving "+p.pather.Moving; } }