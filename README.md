# MpID

**MP3-Metadaten bearbeiten. Cover einbetten. Einfach.**

MpID ist eine native Windows-11-Desktop-App zum Bearbeiten von ID3-Tags und Einbetten von Coverbildern – einzeln oder stapelweise. Der Schwerpunkt liegt auf sauber gepflegten Spotify-Local-Files-Metadaten.

## Features

- Titel, Interpret und Album bearbeiten
- Mehrfachauswahl und Batch-Speicherung gemeinsamer Felder
- Dateinamen-Parser für `Interpret - Titel.mp3`, `01 - Interpret - Titel.mp3` und `01. Interpret - Titel.mp3`
- Cover aus JPG, PNG und WebP einbetten
- Center-Crop und JPEG-Ausgabe mit 500 × 500 Pixeln
- Mica-Backdrop, Drag & Drop und Fortschrittsanzeige
- Self-contained x64-Publish und klassischer Inno-Setup-Installer

## Voraussetzungen

- Windows 10 (Build 19041) oder Windows 11, x64
- Für Entwicklung: Visual Studio 2022, .NET 8 SDK und Windows App SDK
- Inno Setup 6 für den lokalen Installer-Build

## Lokal bauen

```powershell
dotnet restore MpID.sln -p:Platform=x64
dotnet publish MpID/MpID.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -o publish
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" installer/setup.iss
```

Der Installer liegt anschließend unter `artifacts/MpID-Setup.exe`.

## CI/CD

GitHub Actions baut bei Push auf `main` und manuell über `workflow_dispatch`. Ein Tag im Format `v*` erzeugt zusätzlich ein GitHub Release mit dem Installer als Asset.

## Hinweise

MpID schreibt ID3-Metadaten direkt in die ausgewählten MP3-Dateien. Vor größeren Stapeländerungen empfiehlt sich eine Sicherung der Originaldateien.
