using System;
using SailwindModProfiler.Runtime;

namespace SailwindModProfiler
{
    // Uses the same main-thread clock as plugin timing. A native callback inside a timed
    // plugin or another native callback is already covered by its caller's scope.
    internal sealed class SailWorkClock
    {
        private bool timing;
        private long started;
        private long modTicks;

        internal bool Enter(ProfilerAccumulator profiler, long now)
        {
            if (timing || !profiler.CanTimeAdditionalGameWork) return false;
            started = now;
            modTicks = profiler.MainThreadTimedTicks;
            timing = true;
            return true;
        }

        internal long Exit(ProfilerAccumulator profiler, long now)
        {
            timing = false;
            return Math.Max(0, now - started - (profiler.MainThreadTimedTicks - modTicks));
        }
    }
}
