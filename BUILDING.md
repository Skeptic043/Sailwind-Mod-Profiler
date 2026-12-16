# Building Sailwind Mod Profiler

The build uses read-only BepInEx 5, HarmonyX and Sailwind managed assemblies. The metadata test also uses Mono.Cecil. Pass their directories explicitly so a build never depends on an installed profile by accident.

```powershell
.\Build.ps1 -ReferenceDir '<BepInEx reference directory>' -GameManagedDir '<Sailwind_Data\Managed or equivalent reference directory>'
```

Run the offline checks and create a fresh local package with:

```powershell
.\Test.ps1 -ReferenceDir '<BepInEx reference directory>' -GameManagedDir '<Sailwind managed reference directory>'
```

The checks cover mod selection, hooks existing only during a capture, boundary and deep detail, nested timing and per-frame accounting, culture-invariant JSON, declarative and runtime Harmony callbacks registered before or after the profiler loads, assembly dependency boundaries, the extracted package layout and preservation of every runtime file through the current Mod Synchronizer importer. They do not establish that the profiler loads correctly in Sailwind or quantify its gameplay overhead.
