using Verse;
using System;
using System.Reflection;
public static class CircinusEval
{
    public static string Run()
    {
        object s = null;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) { var t = a.GetType("AsAboveSoBelow.ABMod"); if (t != null) { s = t.GetField("Settings", BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null) ?? t.GetProperty("Settings", BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null); } }
        var st = s.GetType();
        return "mode=" + st.GetField("roofEdgeMode").GetValue(s) + " tint=" + st.GetField("rooftopTint").GetValue(s) + " outline=" + st.GetField("edgeOutline").GetValue(s) + " camera " + Find.CameraDriver.MapPosition + " size " + Find.CameraDriver.ZoomRootSize;
    }
}