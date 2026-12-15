#define MyAppName "Парижская коммуна — Агент"
#define MyAppVersion "0.9.1"
#define MyAppExeName "ParisCommune.DesktopAgent.exe"

[Setup]
AppId={{C981D8C2-91C4-4E77-86AE-AD65C650A4B2}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=ParisCommune
DefaultDirName={autopf}\ParisCommune\DesktopAgent
UsePreviousAppDir=yes
Uninstallable=yes
DefaultGroupName=Парижская коммуна
DisableProgramGroupPage=yes
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
OutputDir=..\artifacts\installers
OutputBaseFilename=ParisCommune-Agent-Setup-x64
SetupIconFile=..\src\ParisCommune.DesktopAgent\Assets\ParisCommune.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные параметры:"; Flags: unchecked
Name: "autostart"; Description: "Запускать агент при входе в Windows"; GroupDescription: "Дополнительные параметры:"; Flags: unchecked

[Files]
Source: "..\artifacts\DesktopAgent-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Парижская коммуна\Агент управляемого ПК"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\Парижская коммуна — Агент"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ParisCommuneDesktopAgent"; ValueData: """{app}\{#MyAppExeName}"""; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить агент"; Flags: postinstall nowait skipifsilent
