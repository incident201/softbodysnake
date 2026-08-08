# Windows player

The project is built with Unity `6000.5.6f1` and targets Windows x64.

From the Unity editor use one of these commands:

- `Soft Body Snake > Build > Windows x64 Development`
- `Soft Body Snake > Build > Windows x64 Release`

The release output is written to:

`Builds/Windows/Release/SoftBodySnake.exe`

For a command-line release build:

```powershell
& 'C:\Program Files\Unity\Hub\Editor\6000.5.6f1\Editor\Unity.exe' `
  -batchmode -quit `
  -projectPath 'C:\path\to\SoftBodySnake\unity' `
  -executeMethod SoftBodySnake.Editor.WindowsPlayerBuild.RunBatchRelease `
  -logFile 'C:\path\to\build.log'
```

The first Windows build downloads the official NVIDIA DLSS `310.7.0`
runtime, verifies its SHA-256, and caches it below `Library/SoftBodySnake`.
FSR 2 is supplied by Unity's AMD module. Dynamic Resolution and both temporal
upscalers are enabled in every HDRP quality asset.

Distribute the entire `Release` directory, not only the executable. It contains
the Unity player data, NVIDIA/AMD runtime plugins, the current DLSS DLL, and its
license notice.

In the game, open graphics settings with `Esc` or the `Настройки` button. The
menu exposes resolution, window mode, DLSS/FSR 2 selection, Quality, Balanced,
Performance and Ultra Performance presets, plus an optional FPS counter.
Resolution entries are unique by pixel size; applying one retains the display's
current refresh rate. Presentation is capped at 60 FPS with the Windows flip-model
swap chain enabled, allowing driver/display VRR to operate when supported.
