using System; using System.Linq; using System.Reflection; using Verse; using RimWorld;
public static class CircinusEval { public static string Run() {
 var map = Find.CurrentMap; var asm = map.components.First(c=>c.GetType().Name=="ABBandMap").GetType().Assembly;
 var v = asm.GetType("AsAboveSoBelow.ABBandView"); var cb = v.GetMethod("CurrentBand", BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic, null, new[]{typeof(Map)}, null);
 var st = asm.GetType("AsAboveSoBelow.ABStacked"); 
 string s = "currentBand "+cb.Invoke(null,new object[]{map}) + " cam "+Find.CameraDriver.MapPosition;
 foreach (var p in st.GetProperties(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)) try { s += " "+p.Name+"="+p.GetValue(null);} catch{}
 var re = asm.GetType("AsAboveSoBelow.ABRoofEdge");
 var mode = asm.GetType("AsAboveSoBelow.ABMod");
 return s; } }