using System;
using System.Linq;
using System.Reflection;
using Verse;
public static class CircinusEval
{
    public static string Run()
    {
        Type modT = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("AsAboveSoBelow.ABMod")).First(t => t != null);
        object settings = modT.GetProperty("Settings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        FieldInfo mode = settings.GetType().GetField("roofEdgeMode");
        mode.SetValue(settings, Enum.Parse(mode.FieldType, "Full"));
        Find.CurrentMap.mapDrawer.RegenerateEverythingNow();
        return "ok";
    }
}