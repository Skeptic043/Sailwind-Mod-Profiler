# Sailwind Mod Profiler

Find out which mods cost frame time in your game. Press a key, play normally for two minutes, and read what each mod cost and what caused each stutter.

## Install

### Mod managers

Install Sailwind Mod Profiler through [Sailwind Mod Synchronizer](https://github.com/foxyv/SailwindModSynchronizer/releases/latest), then launch Sailwind through it. You can also choose **Downloads → Import mod file…** in Mod Synchronizer and select the profiler ZIP.

### Manual installation

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) in your Sailwind game folder, following its installation instructions.
2. Download and extract the [Sailwind Mod Profiler ZIP](https://github.com/Skeptic043/Sailwind-Mod-Profiler/releases/latest). Copy its `BepInEx/plugins/SailwindModProfiler` folder into `BepInEx/plugins` in your Sailwind folder.
3. Launch Sailwind normally.

## How it works

The profiler does nothing until you press `F3`. It then installs its timing hooks, which slows the game down for a moment, and starts recording once they are in place. A line in the top-left corner always shows what it is doing. Play the way you normally do, ideally where your game feels slow, until it stops by itself after two minutes or you press `F3` again. Press `F3` while it prepares to cancel.

The results window opens when the capture finishes, and `Insert` shows or hides it again. `This run` shows the results of the last capture, and `Show details` adds the full tables of mods and methods for mod authors. `Compare` has two views: `Overview` lists your recent runs with what changed between them, and `Side by side` puts up to four runs you choose next to each other. Click a line to mark it, which helps you follow a row across a wide table. `Copy` puts the text on your clipboard and `Open folder` shows the saved reports.

## Reading the results

`Frame` is the average frame time and frame rate, split into `game` (scripts, physics and animation) and `render` (drawing the frame and everything after). `Range` is the average frame time in each quarter of the run, from lowest to highest, and shows how much the run varied by itself. A difference between two runs smaller than that range can come from what was on screen rather than from any mod, so `Compare` marks it as `within range`.

`Mod code` is the time spent running each mod's code, in milliseconds per frame and as a share of the frame. Mods under 0.1 ms per frame are counted together. Objects a mod adds to the world, such as ships, sails or furniture, are not included, and work a mod causes inside the game's methods counts as game time. `Profiler hooks` is what measuring cost the run. Before reporting a mod's cost to its author, compare `Frames` runs with and without it in the same place, as described below.

A stutter is a frame that took more than twice as long (the `StutterMultiplier` setting) as the frames just before and after it, so a stretch of lower frame rate is not counted as stutters. The table lists the ten longest. `Usual` is the frame time around it, and `Most of it` names the mod whose code was more than half of the extra time, or `garbage collection` or `game or rendering` when no mod was. `Frames` runs do not time mods, so they show `-` there unless a garbage collection ran.

In `Compare`, frame times marked `*` come from a run with profiler hooks, which slow every frame a little, so they are not compared with `Frames` runs.

## What each Detail setting records

The `Detail` setting decides what a run measures, and runs with different settings answer different questions.

- `Boundary`, the default, times the code each mod runs when the game calls into it and names the mods and the stutters they caused. The timing hooks add their own cost, which the report states, so its frame times run a little slower than normal play.
- `Deep` times every method inside the mods you list in `Mods`, to find the exact call that is slow. It takes longer to prepare and adds more cost than `Boundary`, so use it on one or two mods at a time.
- `Frames` records only frame times, game-phase times and stutters, with no hooks and no added cost. It does not name any mod. It is for measuring a mod's whole cost: record a run with the mod and a run without it in the same place, then compare the two.

`Boundary` and `Deep` only count code that runs inside a mod. Objects a mod adds to the world, such as ships, sails or furniture, cost time in the game's simulation and rendering instead, and so does work a mod does inside the game's methods. Only a `Frames` comparison shows that cost. Compare runs that use the same setting, because the hooks in `Boundary` and `Deep` runs slow every frame a little.

To check one mod's whole cost, stand in the same place doing the same thing and record four `Frames` runs, alternating: one with the mod, two without it, then one with it again. Alternating evens out slow drift such as the time of day or weather changing. Treat a difference marked `within range` as no difference.

## Configuration

Settings are in `BepInEx/config/com.skeptic043.sailwind.modprofiler.cfg` after the first launch, or in game with the BepInEx 5 version of [BepInEx Configuration Manager](https://github.com/BepInEx/BepInEx.ConfigurationManager).

| Setting | Default | Options |
| --- | --- | --- |
| `ToggleKey` | `F3` | Starts or stops a capture. |
| `ResultsKey` | `Insert` | Shows or hides the results window. |
| `CaptureSeconds` | `120` | Stops a capture after this many seconds. `0` stops only with `ToggleKey`. |
| `Detail` | `Boundary` | `Boundary` times every place the game calls into a mod. `Deep` times every method in the selected mods, to find the exact expensive call, and takes longer to prepare. `Frames` records frame times only, with no hooks, for comparing runs with and without a mod. |
| `Mods` | empty | Comma-separated mod names or GUIDs to profile. Empty profiles every mod. |
| `StutterMultiplier` | `2` | A frame longer than this many times the frames just before and after it counts as a stutter, so a stretch of lower frame rate is not counted as stutters. Applies to the next capture. |
| `CaptureStartup` | `false` | Starts a capture as soon as the profiler loads, to include mod loading. |
| `ReportThresholdMs` | `0.1` | Mods with more recorded time than this, in milliseconds per frame, are listed by name. |
| `ShowResultsWindow` | `true` | Opens the results window when a capture finishes. |
| `WriteReportFile` | `true` | Saves each report as a text file in `BepInEx/SailwindModProfiler/Profiles`. |
| `CompareRuns` | `5` | How many recent runs the `Overview` in `Compare` shows. |

## Compatibility

The profiler works alongside any mod list and needs no changes in the mods it measures. It times main-thread work, so a mod that does its work inside the game's methods shows up as game time.

## AI Use

AI was used to write all of the code in this project. The original concept, design direction, testing, debugging, and release decisions are my own. If you prefer not to use mods developed with AI assistance, I understand and respect that choice.

## Links

[Report an issue](https://github.com/Skeptic043/Sailwind-Mod-Profiler/issues) · [Source code](https://github.com/Skeptic043/Sailwind-Mod-Profiler) · [Release notes](https://github.com/Skeptic043/Sailwind-Mod-Profiler/blob/main/CHANGELOG.md) · [Build instructions](https://github.com/Skeptic043/Sailwind-Mod-Profiler/blob/main/BUILDING.md) · [License](https://github.com/Skeptic043/Sailwind-Mod-Profiler/blob/main/LICENSE) · [Support on Ko-fi](https://ko-fi.com/skeptic043) · skeptic043
