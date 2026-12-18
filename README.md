# Sailwind Mod Profiler

Find out which mods cost frame time in your game. Press `F3`, play normally for two minutes, and see what each mod's code cost and what caused stutters.

## Install

### Mod managers

Install Sailwind Mod Profiler through [Sailwind Mod Synchronizer](https://github.com/foxyv/SailwindModSynchronizer/releases/latest), r2modman or Thunderstore Mod Manager, then launch Sailwind through your manager. Dependencies are installed automatically.

### Manual installation

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) in your Sailwind game folder, following its installation instructions.
2. Download and extract the [Sailwind Mod Profiler ZIP](https://github.com/Skeptic043/Sailwind-Mod-Profiler/releases/latest). Copy its `BepInEx/plugins/SailwindModProfiler` folder into `BepInEx/plugins` in your Sailwind folder.
3. Launch Sailwind normally.

## How it works

Nothing is hooked while idle. Press `F3` to install timing hooks and record for two minutes (or press `F3` again to stop early, or to cancel while preparing). A status line in the top-left corner shows what the profiler is doing.

When a capture finishes, the results window opens automatically (`Insert` shows or hides it). `This run` shows a stacked frame-breakdown bar, a frame-time and stutter timeline strip, and the summary tables. Hover any bar slice to see what it covers, or click a mod in the bar or legend to inspect its methods and filter `Show details` to that mod. `Compare` shows scaled breakdown bars across runs in both `Overview` (recent runs and a bulleted change list) and `Side by side` (up to four chosen runs). `Copy` puts the shown text on your clipboard, `-` / `+` adjusts the window scale, and `Open folder` opens the saved reports.

## Reading the results

`Frame` splits average frame time into `game` (physics, scripts and animation) and `render` (drawing, UI and GPU or VSync wait). `Range` is the spread between the run's four quarters: a difference between two runs smaller than that range is marked `within range`. `Scene` is a one-shot count of active cloth, awake rigidbodies, lights and playing audio taken when the run ends.

`Mod code` shows each mod's own code above `ReportThresholdMs` (smaller mods are grouped as `Other mods`), and `Profiler hooks` shows the profiler's own timing overhead while recording (none of it runs during normal play). Stutters are frames longer than `StutterMultiplier` times the frames right before and after them, marked on the timeline and listed in the table with what took most of the extra time.

The `Detail` setting controls what a capture records:

- `Boundary` (default) hooks mod entry points to show each mod's code cost and stutter culprits.
- `Frames` uses no timing hooks and adds no overhead. It does not name mods, but comparing `Frames` runs in the same spot with a mod on and off is the only way to measure a mod's full cost, including world objects like ships, sails or furniture that run inside game and render time.
- `Deep` hooks every method inside the mods listed in `Mods` to pinpoint a slow internal call (best used on one or two mods at a time).

Frame times marked `*` in `Compare` come from hooked runs (`Boundary` or `Deep`), so compare frame times only between runs that used the same `Detail` setting.

## Configuration

Settings are in `BepInEx/config/com.skeptic043.sailwind.modprofiler.cfg` after the first launch, or in game with [BepInEx Configuration Manager](https://github.com/BepInEx/BepInEx.ConfigurationManager).

| Setting | Default | Options |
| --- | --- | --- |
| `ToggleKey` | `F3` | Starts or stops a capture. |
| `ResultsKey` | `Insert` | Shows or hides the results window. |
| `CaptureSeconds` | `120` | Stops a capture after this many seconds. `0` stops only with `ToggleKey`. |
| `Detail` | `Boundary` | `Boundary` times mod entry points, `Deep` times every method in `Mods`, and `Frames` records frame times only with no hooks. |
| `Mods` | empty | Comma-separated mod names or GUIDs to profile. Empty profiles every mod in `Boundary` (required for `Deep`). |
| `StutterMultiplier` | `2` | A frame longer than this many times the frames just before and after it counts as a stutter. Applies to the next capture. |
| `CaptureStartup` | `false` | Starts a capture as soon as the profiler loads, to include mod loading. |
| `ReportThresholdMs` | `0.1` | Mods above this in milliseconds per frame are listed by name. |
| `ShowResultsWindow` | `true` | Opens the results window when a capture finishes. |
| `WriteReportFile` | `true` | Saves `.txt` and `.jsonl` reports in `BepInEx/SailwindModProfiler/Profiles`. |
| `CompareRuns` | `5` | How many recent runs `Compare` → `Overview` shows. |
| `UiScale` | `1.0` | Text and chart scale for the results window (`0.75` to `1.75`). |

## Compatibility

Works alongside any mod list without changes in other mods. It times main-thread work, so work a mod triggers inside the game's own methods counts as game time.

## AI Use

AI was used to write all of the code in this project. The original concept, design direction, testing, debugging, and release decisions are my own. If you prefer not to use mods developed with AI assistance, I understand and respect that choice.

## Links

[Report an issue](https://github.com/Skeptic043/Sailwind-Mod-Profiler/issues) · [Source code](https://github.com/Skeptic043/Sailwind-Mod-Profiler) · [Release notes](https://github.com/Skeptic043/Sailwind-Mod-Profiler/blob/main/CHANGELOG.md) · [Build instructions](https://github.com/Skeptic043/Sailwind-Mod-Profiler/blob/main/BUILDING.md) · [License](https://github.com/Skeptic043/Sailwind-Mod-Profiler/blob/main/LICENSE) · [Support on Ko-fi](https://ko-fi.com/skeptic043) · skeptic043
