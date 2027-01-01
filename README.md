# MpID Studio

A native WinUI 3 audio workspace for Windows 11.

## Features
- Fluent WinUI 3 navigation, CommandBars, cards, native Mica backdrop and Windows title bar.
- English and German interface. Automatic language selection follows Windows when it is German; all other Windows languages fall back to English.
- Local audio library and metadata editor for title, artist, album, album artist, genre, year, track/disc numbers and embedded cover art.
- Audio playback, a visual waveform preview and start/end selection for exporting trimmed clips.
- Project files (`.mpidproj`) save reusable lists of source files.
- Built-in FFmpeg converter for MP3, WAV, FLAC, AAC/M4A, OGG, OPUS and WMA.
- Settings for language, theme and FFmpeg path. The installer includes an LGPL FFmpeg build, so conversion works immediately after installation.

## Audio quality
MpID offers lossless output modes (WAV/FLAC/ALAC where supported). Lossless output preserves the decoded source audio, but it cannot restore information already discarded by a lossy source. Lossy encoders use configurable quality presets.

## Build
Requires Visual Studio 2022, .NET 8 SDK and Windows App SDK 2.7.2.

```powershell
dotnet restore MpID.sln -p:Platform=x64
dotnet publish MpID/MpID.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -o publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer/setup.iss
```

The installer is written to `artifacts/MpID-Studio-Setup.exe`.

FFmpeg is provided as an LGPL shared build. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for attribution and source information.
