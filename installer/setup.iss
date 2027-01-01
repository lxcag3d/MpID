#define MyAppName "MpID Studio"
#define MyAppVersion "2.0.7"
#define MyAppPublisher "MpID"
#define MyAppExeName "MpID.exe"

[Setup]
AppId={{B1E3B13A-2E90-4D12-93B4-8E0C65C8A12D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\MpID
DefaultGroupName=MpID Studio
OutputDir=..\artifacts
OutputBaseFilename=MpID-Studio-Setup
SetupIconFile=..\MpID\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=admin

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "Desktop-Verknüpfung erstellen"; GroupDescription: "Zusätzliche Symbole:"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\MpID"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\MpID"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "MpID starten"; Flags: nowait postinstall skipifsilent
