; Doc Scan Tara installer (Inno Setup 6)
; Built automatically by GitHub Actions after dotnet publish

#ifndef MyAppVersion
  #define MyAppVersion "0.2.0"
#endif

#define MyAppName "Doc Scan Tara"
#define MyAppExe "DocScanTara.exe"

[Setup]
AppId={{6A0C2E5B-7A51-4C7E-9E0A-3D1C5B2F7A10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=Doc Scan Tara
DefaultDirName={autopf}\DocScanTara
DefaultGroupName={#MyAppName}
OutputDir=Output
OutputBaseFilename=DocScanTara-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
SetupIconFile=..\src\DocScanTara\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExe}

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "Run {#MyAppName}"; Flags: nowait postinstall skipifsilent
