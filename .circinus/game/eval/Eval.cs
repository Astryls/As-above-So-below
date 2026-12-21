using System; using System.Linq; using System.Reflection; using Verse;
public static class CircinusEval {
  public static string Run() {
    var map = Find.CurrentMap;
    var asm = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "AsAboveSoBelow");
    var view = asm.GetType("AsAboveSoBelow.ABBandView");
    object ok = view.GetMethod("SetBand", BindingFlags.Public|BindingFlags.Static).Invoke(null, new object[]{map, 2, true});
    Find.CameraDriver.JumpToCurrentMapLoc(new IntVec3(92,0,420));
    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
    return "SetBand=" + ok;
  }
}