using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using HarmonyLib;

[BepInPlugin("com.skeptic043.sailwind.dropsafety", "Late Fixture", "1.0.0")]
public sealed class LateFixtureMarker { }

public static class LateFixtureEntry
{
    public static void InstallDynamic()
    {
        MethodInfo target = typeof(LateTarget).GetMethod(nameof(LateTarget.Run));
        MethodInfo callback = typeof(LateCallbacks).GetMethod(nameof(LateCallbacks.AfterLoad));
        new Harmony("fixture.personal.late").Patch(target, prefix: new HarmonyMethod(callback));
    }
}

public static class LateTarget
{
    public static int Calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run() => Calls++;
}

public static class LateCallbacks
{
    public static int Calls;
    public static void AfterLoad() => Calls++;
}
