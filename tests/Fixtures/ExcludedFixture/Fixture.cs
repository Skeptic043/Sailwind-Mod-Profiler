using System.Collections;
using System.Runtime.CompilerServices;
using BepInEx;

[BepInPlugin("com.skeptic043.sailwind.dinghiesfixes", "Excluded Fixture", "1.0.0")]
public sealed class ExcludedFixtureMarker { }

public static class ExcludedTarget
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run() { }

    public static IEnumerator Routine()
    {
        Run();
        yield return null;
    }
}
