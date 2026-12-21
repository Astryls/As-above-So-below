using Verse;
public static class CircinusEval
{
    public static string Run()
    {
        Find.CameraDriver.JumpToCurrentMapLoc(new IntVec3(123, 0, 362 + 252));
        Find.CameraDriver.SetRootSize(5f);
        return "ok";
    }
}