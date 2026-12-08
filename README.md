# VibranceAdjustor
## A C# utility to toggle NVIDIA Digital Vibrance values based on open applications

Detects if user defined application is currently running, and changes the digital vibrance of the selected display using NvAPIWrapper(). 

If the application is not detected, it sets the digital vibrance of the selected display to the user defined normal value.

Optionally it can launch another user defined application during this process. 

To change these options edit/create `userSettings.json` (`//` comments, trailing commas and any key casing are accepted; `Vibrance.Max` and `Vibrance.Normal` are required, 0 to 100). It is always read from the folder that holds `VibranceAdjustor.exe`, so the program works no matter which working directory a launcher (Stream Deck, Task Scheduler, a shortcut with no "Start in", "Run as administrator") gives it.

## Log file

Each run appends to `VibranceAdjustor.log` next to the exe: the working directory it was started from, whether the application was detected, the vibrance level set (and what the driver reports back), and whether the secondary program was started. Launchers like the Stream Deck hide the console, so check this file when a press seems to do nothing. Errors (missing or invalid `userSettings.json`, a bad monitor index) are logged as `ERROR ...` and the program exits with code 1 instead of crashing. A missing secondary program is logged and skipped; the vibrance still changes. The log rotates to `VibranceAdjustor.log.old` past 1 MB.

## Download

Grab the latest build from [Releases](https://github.com/jjfiles/VibranceAdjustor/releases). It's a single self-contained `VibranceAdjustor.exe` (no .NET install needed) plus a default `userSettings.json`. Requires Windows and an NVIDIA GPU.

## Build from source

Requires the .NET SDK 7.0 or newer (the app targets .NET 6; the tests use C# 11).

```sh
dotnet build -c Release
# or a single self-contained exe:
dotnet publish VibranceAdjustor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out
```

`userSettings.json` is copied next to the exe in `out`, not bundled into it. When updating an existing install, copy only `VibranceAdjustor.exe` so your own `userSettings.json` is not replaced by the blank template.

## Tests

The logic that does not need a GPU (settings path and loading, level clamping, monitor index, starting the secondary program, logging) lives in `AppLogic.cs` and is covered by xUnit tests:

```sh
dotnet test tests/VibranceAdjustor.Tests
```

## userSettings.json

Template
```json
{
  "Application": {
    // Process name of the application to check for
    // (".exe" is optional and stripped)
    "Name": "" 
  },
  "Vibrance": {
    // Desired value to change vibrance to when the application is running
    // Value from 0-100 (clamped to the range the driver reports)
    "Max": ,
    // Desired default value to change back to if application is not detected
    // Value from 0-100
    "Normal": 
  },
  "Secondary": {
    // Name of application to open if main application is detected
    // (".exe" is optional; skipped if it is already running)
    "Name": "",
    // Folder that holds the application (a relative folder is resolved next to
    // VibranceAdjustor.exe). If it does not exist, the start is skipped and
    // logged; the vibrance change still happens
    "Folder": "",
    // Toggle if secondary application should be launched
    // true or false
    "Enable": 
  },
  "Monitor": {
    // Index of the monitor to change values on. ranges from 0 to 1 less than the number of monitors attachted to the GPU
    // 0 is typically the primary display
    "Number": 
  }
}
```

Example
```json
{
  "Application": {
    "Name": "VALORANT"
  },
  "Vibrance": {
    "Max": 100,
    "Normal": 50
  },
  "Secondary": {
    "Name": "obs64",
    "Folder": "I:/obs-studio/bin/64bit",
    "Enable": true
  },
  "Monitor": {
    "Number": 0
  }
}
```