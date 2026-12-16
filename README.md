# Sailwind Mod Profiler

Sailwind Mod Profiler records whole-frame times and shows how much time it measured in instrumented BepInEx mod code. Profiled mods need no changes and no dependency on the profiler.

This is currently a local test build. Its instrumentation and Mod Synchronizer package import have offline coverage. Game-side sail attribution still needs an installed capture.

## Install

Requires Sailwind with BepInEx 5.

1. Select the ModPack you use to launch Sailwind in Sailwind Mod Synchronizer.
2. Choose **Downloads → Import mod file…** and select the profiler ZIP.
3. Launch Sailwind with **Play**.

## Using the profiler

The profiler does nothing until you press `F10`. It then prepares by installing its timing hooks, and starts recording once they are all in place. Nothing is recorded while it prepares, and the game runs slowly during that time because most of each frame goes to installing hooks. A line in the top-left corner always shows what the profiler is doing: preparing with the hooks left, recording with the elapsed time, or removing hooks afterwards. Press `F10` while it prepares to cancel. Press `F10` again to stop the recording, or let it stop by itself after 120 seconds. The hooks are then removed the same way, and a new capture can start once that finishes. You can leave the profiler installed alongside any mod list.

Each capture writes two files under `BepInEx/SailwindModProfiler/Profiles` in the active Mod Synchronizer instance:

- `profile-<time>.txt` is a readable ranking: frame-time and game-phase averages and percentiles, each mod's cost and calls per frame and its worst frame, the 10 slowest frames with the mods and methods inside them, and the most expensive methods
- `profile-<time>.jsonl` holds the same figures as JSON, plus every loaded mod with its version and the exact list of hooked methods

The game phase is the main thread's physics, script and animation work in each frame, up to the end of `LateUpdate`. `OnGUI`, render callbacks, rendering and waiting for the graphics card come after it, so it shows CPU-side cost even when the frame rate is limited by the graphics card, but leaves out the cost of on-screen IMGUI menus and overlays.

`Frames` detail records frame and game-phase times with no timing hooks at all, so the measurement is the same whatever mods are loaded. Use it to compare runs of the same scene with a mod on and off: the difference is that mod's whole cost, including work the hooks cannot see.

The default `Boundary` detail times the places where the game calls into a mod: Unity callbacks such as `Update`, `FixedUpdate` and `OnGUI`, coroutine steps, and Harmony prefixes, postfixes and finalizers, including ones registered while the capture runs. That covers a mod's main-thread work at a few hooks per mod. `Deep` detail times every method in the selected mods, or in all of them when `Mods` is empty, to find the exact expensive call. It takes longer to prepare.

The mod ranking and slowest-frame details show time spent in instrumented main-thread calls. Mods with no timed calls or no installed hooks get a coverage entry. Calls on audio and worker threads are listed separately as wall time, so a decoder loop that runs for the whole capture reports its full lifetime there.

Manual Boundary captures also show fitted and active mod sails when the profiler can verify their prefab registration. Supported examples include the Gaff Pack and the loose-footed spritsails, staysails and flying sail from More Sailwind Sails. The game-side timings cover the sail update and physics callbacks and exclude work already counted in instrumented mod calls. Shared cloth simulation and rendering stay in the whole-frame figures.

The profiler counts every call to an instrumented method. While a method runs more than 20,000 times a second it times a random share of its calls, about 500 a second, and estimates the rest from them. The mod ranking and method lists include those estimates, and the report shows how many calls were timed. Slow frames show time as recorded.

Each capture begins by measuring what a timing hook costs on that computer. The hooks' share of each timed call, including hooks on calls nested inside it, is removed from mod and method times, and the report states how much time the hooks added per frame in all. The measurement is taken in a tight loop, so it is a lower bound. Frame and game-phase times still include that overhead, so compare them only between captures with the same hooks, or use `Frames` detail.

## Configuration

Edit `BepInEx/config/com.skeptic043.sailwind.modprofiler.cfg` in the same installation or profile. `Detail` and `Mods` apply to the next capture.

| Setting | Default | Effect |
| --- | --- | --- |
| `ToggleKey` | `F10` | Starts or stops a capture. |
| `CaptureSeconds` | `120` | Stops a capture after this many seconds. Set `0` to stop only with the toggle key. |
| `Detail` | `Boundary` | `Boundary` times mod entry points. `Deep` times every method in the selected mods. `Frames` records frame and game-phase times only, with no hooks. |
| `Mods` | empty | Comma-separated plugin GUIDs or names to profile. Empty profiles every loaded mod. |
| `CaptureStartup` | `false` | Starts a capture when the profiler loads, to include mod loading. Its hooks, including those for mods that load after the profiler, go in all at once during loading, which lengthens it. |

## Compatibility and limitations

This is targeted diagnostic coverage, not complete CPU attribution. A mod can do work inside the game's own methods, such as a transpiler or a replaced method body, and that time is counted as game time. Another mod or the game can also do work inside a measured call.

`Deep` detail on every mod means thousands of hooks, so preparing and removing them takes noticeably longer than `Boundary`. To keep that down, `Deep` skips tiny methods such as property accessors, whose time is counted in the method that calls them. Naming a few mods in `Mods` makes a `Deep` capture start much sooner. The first frame of each capture is left out of the frame figures.

Timing uses `Stopwatch` because Sailwind's player build does not expose Unity's development-build profiler recorders. Each mod's total avoids double-counting calls nested within that same mod. The measured mod total avoids double-counting across all mods.

The current offline tests use BepInEx 5.4.23.5 and its bundled HarmonyX. They also import the finished ZIP with the current Sailwind Mod Synchronizer package code and verify that every packaged runtime file survives. Installed startup, hotkey handling, file output, gameplay overhead and results from real mods still need in-game acceptance.

## AI Use

AI was used to write all of the code in this project. The original concept, design direction, testing, debugging, and release decisions are my own. If you prefer not to use mods developed with AI assistance, I understand and respect that choice.
