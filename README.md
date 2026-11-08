# Sailwind Mod Profiler

Sailwind Mod Profiler records timing data for my publicly released original Sailwind mods without requiring any changes or profiler dependencies in those mods. It ignores other mods for selection purposes, although their work can still be part of the frame time surrounding a measured callback.

This is currently a local test build. Its instrumentation and Mod Synchronizer package import have offline coverage, but it has not yet completed an installed Sailwind capture.

## Install

Requires Sailwind with BepInEx 5.

1. Select the ModPack you use to launch Sailwind in Sailwind Mod Synchronizer.
2. Choose **Downloads → Import mod file…** and select the profiler ZIP.
3. Launch Sailwind with **Play**.

## Using the profiler

The default configuration starts capturing when the profiler loads and stops after 120 seconds. Press `F10` to stop early or start another capture. Reports are written as JSON Lines files under `BepInEx/SailwindModProfiler/Profiles` in the active Mod Synchronizer instance.

Default boundary profiling measures:

- Unity lifecycle callbacks such as `Awake`, `Update`, `FixedUpdate` and `OnGUI`
- Harmony prefixes, postfixes and finalizers, including callbacks registered at runtime
- coroutine and iterator `MoveNext` methods

This is targeted diagnostic coverage, not complete CPU attribution. A mod can spend time in an unmeasured entry point, and another mod or the game can do work inside a measured call. The report includes the exact callbacks that were instrumented so those limits remain visible.

The current target list contains Alarm Clock, Drop Safety, Sailwind Fast Forward, New Beginnings, Sailwind Radio, Sailwind Receipt Alert, Ship Shuffle, Shipyard Refund and Shipyard Pause. Unreleased projects and modified or maintained versions of somebody else's mods are intentionally excluded.

## Configuration

After the first launch, close the game and edit `BepInEx/config/com.skeptic043.sailwind.modprofiler.cfg` in the same installation or profile.

| Setting | Default | Effect |
| --- | --- | --- |
| `ArmOnStartup` | `true` | Installs instrumentation when the profiler loads. A change requires a restart. When false, `F10` cannot start a capture during that run. |
| `CaptureStartup` | `true` | Starts collecting measurements as soon as instrumentation is ready. |
| `CaptureSeconds` | `120` | Stops a capture after this many seconds. Set `0` to stop only with `F10`. |
| `ToggleKey` | `F10` | Starts or stops a capture after the game reaches the normal plugin stage. |
| `DeepProfileGuid` | blank | Instruments eligible methods throughout one allowlisted plugin assembly. Enter its exact GUID and restart. |

Deep profiling adds substantially more hooks and can perturb the result more than boundary profiling. Use it only after a boundary capture identifies one mod that needs a closer look.

## Compatibility and limitations

The profiler is intentionally limited to the explicit public-release target list. Adding another public original mod requires one catalog entry in the profiler, not a dependency or source change in that mod.

The profiler instruments personal mod assemblies that are already loaded and watches for the rest as they load. It cannot measure startup work that finished before the profiler itself loaded, but it refreshes existing Harmony callbacks so their later calls are included.

Timing uses `Stopwatch` because Sailwind's player build does not expose Unity's development-build profiler recorders. Nested callbacks are included in individual method timings. Each mod's total avoids double-counting calls nested within that same mod, while `owned_ms` avoids double-counting across all monitored mods. Background-thread calls appear in the session summary but not in per-frame totals.

The current offline tests use BepInEx 5.4.23.5 and its bundled HarmonyX. They also import the finished ZIP with the current Sailwind Mod Synchronizer package code and verify that every packaged runtime file survives. Installed startup, hotkey handling, file output, gameplay overhead and results from each real mod still need in-game acceptance.

## AI Use

AI was used to write all of the code in this project. The original concept, design direction, testing, debugging, and release decisions are my own. If you prefer not to use mods developed with AI assistance, I understand and respect that choice.
