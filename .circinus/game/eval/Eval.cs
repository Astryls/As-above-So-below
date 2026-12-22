using System;
using System.Linq;
using System.Reflection;
using Verse;
using RimWorld;

public static class CircinusEval
{
    static Type T(string name) { return AppDomain.CurrentDomain.GetAssemblies().Select(a => { try { return a.GetType(name); } catch { return null; } }).FirstOrDefault(t => t != null); }
    public static string Run()
    {
        Map map = Find.CurrentMap;
        object settings = T("AsAboveSoBelow.ABMod").GetProperty("Settings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).GetValue(null);
        FieldInfo mode = settings.GetType().GetField("roofEdgeMode");
        mode.SetValue(settings, Enum.Parse(mode.FieldType, "Half"));
        map.mapDrawer.RegenerateEverythingNow();
        Find.CameraDriver.JumpToCurrentMapLoc(new IntVec3(128, 0, 367 + 252));
        Find.CameraDriver.SetRootSize(10f);
        return "mode=" + mode.GetValue(settings);
    }
}