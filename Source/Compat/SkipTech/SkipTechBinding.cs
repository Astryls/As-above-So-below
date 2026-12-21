using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace AsAboveSoBelow;

internal sealed class SkipTechBinding
{
    private const string Root = "MigCorp.Skiptech.";
    private const string Net = Root + "SkipNet.";
    private const string Comps = Net + "Comps.";

    internal delegate bool Access(ThingComp door, Pawn pawn);
    internal delegate bool Readiness(ThingComp door, Pawn pawn, out int ticks);
    internal delegate void Notify(ThingComp door, Pawn pawn);

    internal readonly Type Network, Door, PatherPatches;
    internal readonly Func<MapComponent, Pawn, bool> FilterPawn;
    internal readonly Access CanEnter, CanExit;
    internal readonly Readiness EntryReady, ExitReady;
    internal readonly Notify ArrivedEntry, ArrivedExit, LandedEntry, LandedExit;
    internal readonly Func<int> AutomaticDisabled, EffectsDisabled;
    internal readonly Func<float> SkipCost, WorthItFactor;
    internal readonly Action<IntVec3, Map, bool, bool> PlaySkip;

    private readonly Type delayed, powered;
    private readonly Func<ThingComp, bool> open, restrictEntry, restrictExit;
    private readonly Func<ThingComp, int> delayTicks;
    private readonly Func<ThingComp, CompPowerTrader> power;

    internal SkipTechBinding(Assembly assembly)
    {
        Type TypeFor(string name) => assembly.GetType(name, throwOnError: true);

        Network = TypeFor(Net + "MapComponent_SkipNet");
        Door = TypeFor(Comps + "CompSkipdoor");
        PatherPatches = TypeFor(Root + "Pawn_PathFollower_Patch");
        Type manager = TypeFor(Net + "SkipNetManager");
        Type seam = TypeFor(Net + "SkipNetSeam");
        Type context = TypeFor(Net + "SkipNetAccessContext");
        Type role = TypeFor(Root + "Utils.SkipdoorType");
        var entry = Expression.Constant(Enum.Parse(role, "Entry"), role);
        var exit = Expression.Constant(Enum.Parse(role, "Exit"), role);
        var accessConstructor = context.GetConstructor(new[] { typeof(Pawn), typeof(bool) })
            ?? throw new MissingMethodException(context.FullName, ".ctor(Pawn, bool)");

        FilterPawn = Bind<Func<MapComponent, Pawn, bool>>(args => Expression.Call(
            Expression.Field(Expression.Convert(args[0], Network), Field(Network, "manager")),
            Require(manager, "TryFilterSettings", typeof(Pawn)), args[1]));
        CanEnter = BindAccess("IsEnterableBy");
        CanExit = BindAccess("IsExitableBy");
        EntryReady = BindReady("IsEnterableNowBy");
        ExitReady = BindReady("IsExitableNowBy");
        ArrivedEntry = BindNotify("Notify_PawnArrived", entry);
        ArrivedExit = BindNotify("Notify_PawnArrived", exit);
        LandedEntry = BindNotify("Notify_PawnTeleported", entry);
        LandedExit = BindNotify("Notify_PawnTeleported", exit);
        AutomaticDisabled = Bind<Func<int>>(_ => Expression.Field(null, Field(manager, "DEBUG_AlwaysInstallDirectPath")));
        EffectsDisabled = Bind<Func<int>>(_ => Expression.Field(null, Field(seam, "DEBUG_TurnFXOff")));
        var settings = Expression.Field(null, Field(TypeFor(Root + "MigcorpSkiptechMod"), "Settings"));
        SkipCost = Bind<Func<float>>(_ => Expression.Field(settings, Field(settings.Type, "skipCost")));
        WorthItFactor = Bind<Func<float>>(_ => Expression.Field(settings, Field(settings.Type, "worthItFactor")));
        PlaySkip = AccessTools.MethodDelegate<Action<IntVec3, Map, bool, bool>>(
            Require(TypeFor(Root + "Utils.FxUtil"), "PlaySkip", typeof(IntVec3), typeof(Map), typeof(bool), typeof(bool)));

        delayed = TypeFor(Comps + "CompSkipdoor_Delayed");
        powered = TypeFor(Comps + "CompSkipdoor_Powered");
        Type props = TypeFor(Comps + "CompProperties_Skipdoor_Delayed");
        open = CompField<bool>(delayed, "open");
        power = CompField<CompPowerTrader>(powered, "powerTrader");
        enterDelay = BindDelay("TicksUntilEnterable");
        exitDelay = BindDelay("TicksUntilExitable");
        restrictEntry = PropsField<bool>("restrictEntry");
        restrictExit = PropsField<bool>("restrictExit");
        delayTicks = PropsField<int>("delayTicks");

        Access BindAccess(string name) => Bind<Access>(args =>
        {
            var access = Expression.Variable(context);
            return Expression.Block(new[] { access },
                Expression.Assign(access, Expression.New(accessConstructor, args[1], Expression.Constant(false))),
                Expression.Call(Expression.Convert(args[0], Door), Require(Door, name, context.MakeByRefType()), access));
        });

        Readiness BindReady(string name) => Bind<Readiness>(args =>
            Expression.Call(Expression.Convert(args[0], Door), Require(Door, name, typeof(Pawn), typeof(int).MakeByRefType()),
                args[1], args[2]));

        Notify BindNotify(string name, ConstantExpression end) => Bind<Notify>(args =>
            Expression.Call(Expression.Convert(args[0], Door), Require(Door, name, typeof(Pawn), role), args[1], end));

        Func<ThingComp, Pawn, int> BindDelay(string name) => Bind<Func<ThingComp, Pawn, int>>(args =>
            Expression.Call(Expression.Convert(args[0], delayed), Require(delayed, name, typeof(Pawn)), args[1]));

        Func<ThingComp, T> PropsField<T>(string name) => Bind<Func<ThingComp, T>>(args =>
            Expression.Field(Expression.Convert(Expression.Field(args[0], Field(typeof(ThingComp), "props")), props),
                Field(props, name)));
    }

    // SkipTech reports remaining ticks once opening starts. For routing, also price
    // an idle closed door that will start charging only when the pawn arrives.
    internal int ChargeEstimate(ThingComp door, Pawn pawn, bool entry, int waiting)
    {
        foreach (ThingComp comp in door.parent.AllComps)
        {
            if (delayed.IsInstanceOfType(comp) && !open(comp) && (entry ? restrictEntry(comp) : restrictExit(comp))
                && (!powered.IsInstanceOfType(comp) || power(comp).Off))
            {
                int remaining = entry ? enterDelay(comp, pawn) : exitDelay(comp, pawn);
                waiting = Math.Max(waiting, remaining > 0 ? remaining : delayTicks(comp));
            }
        }
        return waiting;
    }

    private readonly Func<ThingComp, Pawn, int> enterDelay, exitDelay;

    private static Func<ThingComp, T> CompField<T>(Type comp, string name) => Bind<Func<ThingComp, T>>(args =>
        Expression.Field(Expression.Convert(args[0], comp), Field(comp, name)));

    private static T Bind<T>(Func<ParameterExpression[], Expression> body) where T : Delegate
    {
        var args = typeof(T).GetMethod("Invoke").GetParameters()
            .Select(parameter => Expression.Parameter(parameter.ParameterType, parameter.Name)).ToArray();
        return Expression.Lambda<T>(body(args), args).Compile();
    }

    internal static MethodInfo Require(Type type, string name, params Type[] args) =>
        AccessTools.Method(type, name, args) ?? throw new MissingMethodException(type.FullName, name);

    private static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
}
