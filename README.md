# MpID Studio

A native WinUI 3 audio workspace for Windows.

## Features
- Fluent WinUI 3 NavigationView, CommandBar, cards, system Mica backdrop and native Windows title bar.
- English and German interface. Automatic language selection follows Windows when German is selected; otherwise English is used.
- Local audio library with support for common formats supported by TagLibSharp and Windows audio components.
- Metadata editor for title, artist, album, album artist, genre, year, track/disc numbers and embedded cover art.
- Audio playback and a visual waveform preview.
- Project files (`.mpidproj`) save a reusable list of source files.
- FFmpeg-based conversion to MP3, WAV, FLAC, AAC/M4A, OGG, OPUS and WMA when FFmpeg is installed or its executable path is configured.
- Settings for language, theme and FFmpeg path.

## Audio quality
MpID offers lossless output modes (WAV/FLAC/ALAC where supported). A lossless target cannot restore audio information already discarded by a lossy source. Lossy encoders use configurable quality presets. FFmpeg is an external dependency and is not redistributed by this project.

## Build
Requires Visual Studio 2022, .NET 8 SDK and Windows App SDK 2.0.1.

```powershell
dotnet restore MpID.sln -p:Platform=x64
dotnet publish MpID/MpID.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -o publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer/setup.iss
```

The installer is written to `artifacts/MpID-Setup.exe`.
