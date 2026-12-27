using System.Collections;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Rwtf;
using Verse;

// Vanilla Expanded abilities aimed off an edge at the next cell down. Needs Vanilla Psycasts
// Expanded. Build with Tests/CrossLevelFireShow.cs, Tests/CrossLevelFire.cs and
// Tests/CrossLevelFire3.cs (the three-level fixture).
public sealed class VefEdgeSightScenario : Rwtf.Scenario
{
    private static readonly IntVec3 Step = new IntVec3(0, 0, ThreeLevel.Slot);
    private static readonly IntVec3 Tile = new IntVec3(50, 0, 12) + Step;
    private Pawn pawn;
    private bool done;

    public override string Id => "aasb.vef-edge-sight";
    public override string Intent => "A Vanilla Expanded ability aimed off an edge works in every direction, unless it fires a projectile";
    public override string ProgressionMode => "native-frames-v1";
    public override string EvidenceLevel => "direct-api";
    public override string[] SupportedGameVersions => new[] { "1.7" };
    public override string[] RequiredPackages => new[] { "astryl.AsAboveSoBelow2", "VanillaExpanded.VPsycastsE" };
    public override string[] RequiredDefs => new string[0];
    public override FixtureProvider Fixture => new ThreeLevelFixture();

    private static ITargetingSource Give(Pawn pawn, string name)
    {
        var comp = pawn.AllComps.First(x => x.GetType().FullName == "VEF.Abilities.CompAbilities");
        var defType = AccessTools.TypeByName("VEF.Abilities.AbilityDef");
        var def = (Def)GenDefDatabase.GetDef(defType, name);
        AccessTools.Method(comp.GetType(), "GiveAbility", new[] { defType }).Invoke(comp, new object[] { def });
        return ((IEnumerable)AccessTools.Property(comp.GetType(), "LearnedAbilities").GetValue(comp)).Cast<object>()
            .Where(x => AccessTools.Field(x.GetType(), "def").GetValue(x) == def).Cast<ITargetingSource>().Single();
    }

    public override void Setup(Context c)
    {
        ThreeLevel.Layout(c);
        c.Map.terrainGrid.SetTerrain(Tile, c.Def<TerrainDef>("AB_RoofSurface"));
        pawn = CrossLevelFireShow.SpawnClean(c, "caster", Tile);
        c.RemoveRejectedPawnRelations();
    }

    public override bool AdvanceNative(Context c)
    {
        if (done) return true;
        CrossLevelFireShow.CloseDialogs(always: true);
        var map = c.Map;
        pawn.drafter.Drafted = true;
        var smoke = Give(pawn, "VPE_Smokepop");
        var beam = Give(pawn, "VPE_FireBeam");
        var flame = Give(pawn, "VPE_Flameball");
        foreach (var d in GenAdj.CardinalDirections)
        {
            var next = Tile + d - Step;
            c.Check("smokepop reaches the next cell down toward " + d, smoke.CanHitTarget(next));
            c.Check("fire beam, which strikes the spot directly, reaches it too toward " + d, beam.CanHitTarget(next));
            bool shot = AsAboveSoBelow.ABShaft.TrySolve(map, Tile, next, 100f, 0f, false, out _);
            c.Check("flameball follows the line its shot flies toward " + d, flame.CanHitTarget(next) == shot && shot == (d.x + d.z > 0), new { shot });
        }
        // Control: from the middle of a solid floor nothing below is in sight.
        var inside = new IntVec3(105, 0, 12) + Step;
        pawn.Position = inside;
        pawn.Notify_Teleported();
        c.Check("neither sees through a solid floor", !smoke.CanHitTarget(inside + IntVec3.South - Step) && !flame.CanHitTarget(inside + IntVec3.South - Step));
        done = true;
        return true;
    }

    public override void Assert(Context c) => c.Check("ran", done);
}
