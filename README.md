# Sailwind Mod Profiler

Sailwind Mod Profiler records timing data for my publicly released original Sailwind mods without requiring any changes or profiler dependencies in those mods. It ignores other mods for selection purposes, although their work can still be part of the frame time surrounding a measured callback.

This is currently a local test build. Its instrumentation and Mod Synchronizer package import have offline coverage, and versions 0.1.1 to 0.1.3 completed installed Sailwind captures. Version 0.1.4 adds Custom Paintings and a lower per-sample limit, which still need an installed capture.

## Install

Requires Sailwind with BepInEx 5.

1. Select the ModPack you use to launch Sailwind in Sailwind Mod Synchronizer.
2. Choose **Downloads → Import mod file…** and select the profiler ZIP.
3. Launch Sailwind with **Play**.

## Using the profiler

The default configuration starts capturing when the profiler loads and stops after 120 seconds. Press `F10` to stop early or start another capture. Reports are written as JSON Lines files under `BepInEx/SailwindModProfiler/Profiles` in the active Mod Synchronizer instance.

The profiler measures ordinary methods throughout each selected mod assembly, including:

- Unity lifecycle callbacks such as `Awake`, `Update`, `FixedUpdate` and `OnGUI`
- Harmony prefixes, postfixes and finalizers, including callbacks registered at runtime
- coroutine and iterator `MoveNext` methods

This is targeted diagnostic coverage, not complete CPU attribution. Another mod or the game can still do work inside a measured call. The report includes the exact methods that were instrumented and ends with ranked hotspot lists by total time and longest individual call.

Main-thread time is the frame cost and is what the per-frame records, the summary totals and the main hotspot lists show. Calls on audio and worker threads are reported separately under `background` and `background_by_total`. Those figures are wall time, so a decoder loop that runs for the whole capture reports its full lifetime there.

A method called more than 20,000 times per second, such as a per-sample audio helper, costs more to time than to run. The profiler removes its hooks during the capture, logs that it did so, and lists it under `unhooked` in the summary. Its time stays included in the methods that call it.

The current target list contains Alarm Clock, Custom Paintings, Drop Safety, Sailwind Fast Forward, New Beginnings, Sailwind Radio, Sailwind Receipt Alert, Ship Shuffle, Shipyard Refund and Shipyard Pause. Unreleased projects and modified or maintained versions of somebody else's mods are intentionally excluded.

## Configuration

After the first launch, close the game and edit `BepInEx/config/com.skeptic043.sailwind.modprofiler.cfg` in the same installation or profile.

| Setting | Default | Effect |
| --- | --- | --- |
| `ArmOnStartup` | `true` | Installs instrumentation when the profiler loads. A change requires a restart. When false, `F10` cannot start a capture during that run. |
| `CaptureStartup` | `true` | Starts collecting measurements as soon as instrumentation is ready. |
| `CaptureSeconds` | `120` | Stops a capture after this many seconds. Set `0` to stop only with `F10`. |
| `ToggleKey` | `F10` | Starts or stops a capture after the game reaches the normal plugin stage. |

Method-level profiling adds substantially more hooks than boundary-only timing and can perturb the result. Every report identifies this coverage explicitly, so use measured totals to rank candidates and confirm an optimization with a narrower follow-up measurement when the difference is small.

## Compatibility and limitations

The profiler is intentionally limited to the explicit public-release target list. Adding another public original mod requires one catalog entry in the profiler, not a dependency or source change in that mod.

The profiler instruments personal mod assemblies that are already loaded and watches for the rest as they load. It cannot measure startup work that finished before the profiler itself loaded, but it refreshes existing Harmony callbacks so their later calls are included.

Timing uses `Stopwatch` because Sailwind's player build does not expose Unity's development-build profiler recorders. Nested callbacks are included in individual method timings. Each mod's total avoids double-counting calls nested within that same mod, while `owned_ms` avoids double-counting across all monitored mods. Background-thread calls appear only in the summary's `background` section, never in per-frame or main-thread totals.

The current offline tests use BepInEx 5.4.23.5 and its bundled HarmonyX. They also import the finished ZIP with the current Sailwind Mod Synchronizer package code and verify that every packaged runtime file survives. Installed startup, hotkey handling, file output, gameplay overhead and results from each real mod still need in-game acceptance.

## AI Use

AI was used to write all of the code in this project. The original concept, design direction, testing, debugging, and release decisions are my own. If you prefer not to use mods developed with AI assistance, I understand and respect that choice.
