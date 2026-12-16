using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using HarmonyLib;

[BepInPlugin("com.skeptic043.sailwind.alarmclock", "Personal Fixture", "1.0.0")]
public sealed class PersonalFixtureMarker { }

public static class FixtureEntry
{
    public static void InstallDeclarative() => new Harmony("fixture.personal.declarative").PatchAll(Assembly.GetExecutingAssembly());

    public static void InstallDynamic()
    {
        var target = typeof(DynamicTarget).GetMethod(nameof(DynamicTarget.Run));
        var callback = typeof(DynamicCallbacks).GetMethod(nameof(DynamicCallbacks.ArbitraryHook));
        new Harmony("fixture.personal.dynamic").Patch(target, prefix: new HarmonyMethod(callback));
    }
}

public static class FixtureTarget
{
    public static int Calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run()
    {
        Calls++;
        HiddenHelper.Run();
    }
}

public static class SampleHelper
{
    public static int Calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run() => Calls++;
}

public static class TinyHelper
{
    public static int Calls;

    public static void Run() => Calls++;
}

public static class HiddenHelper
{
    public static int Calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run() => Calls++;
}

[HarmonyPatch(typeof(FixtureTarget), nameof(FixtureTarget.Run))]
public static class FixturePatch
{
    public static int Calls;
    public static void Prefix() => Calls++;
}

public static class DynamicTarget
{
    public static int Calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run() => Calls++;
}

public static class DynamicCallbacks
{
    public static int Calls;
    public static void ArbitraryHook() => Calls++;
}
