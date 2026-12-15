#define MyAppName "Парижская коммуна — Агент Windows Server 2008 R2"
#define MyAppVersion "1.0.0"
#define MyAppExeName "ParisCommune.ServerAgent.exe"

[Setup]
AppId={{3F62A7E1-AD48-4F61-8F44-8DAF6BC3C2A1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=ParisCommune
DefaultDirName={autopf}\ParisCommune\ServerAgent
UsePreviousAppDir=yes
Uninstallable=yes
DefaultGroupName=Парижская коммуна
DisableProgramGroupPage=yes
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
OutputDir=..\artifacts\installers
OutputBaseFilename=ParisCommune-Server-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "..\artifacts\ServerAgent-net48-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Парижская коммуна\Агент Windows Server 2008 R2"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\Парижская коммуна — Серверный агент"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить серверный агент"; Flags: postinstall nowait skipifsilent