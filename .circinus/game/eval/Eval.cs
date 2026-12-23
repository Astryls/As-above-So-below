using System; using Verse; using UnityEngine;
public static class CircinusEval { public static string Run() { var cd=Find.CameraDriver; return cd.MapPosition+" "+cd.CurrentViewRect; } }