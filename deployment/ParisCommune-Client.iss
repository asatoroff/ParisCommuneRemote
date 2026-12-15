#define MyAppName "Парижская коммуна — Управляющая панель"
#define MyAppVersion "0.9.1"
#define MyAppExeName "ParisCommune.Client.exe"

[Setup]
AppId={{7BDAFBC4-DF3D-4E1D-9DB4-1B8A6A91F410}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=ParisCommune
DefaultDirName={autopf}\ParisCommune\Client
UsePreviousAppDir=yes
Uninstallable=yes
DefaultGroupName=Парижская коммуна
DisableProgramGroupPage=yes
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
OutputDir=..\artifacts\installers
OutputBaseFilename=ParisCommune-Client-Setup-x64
SetupIconFile=..\src\ParisCommune.Client\Assets\ParisCommune.ico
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
Name: "autostart"; Description: "Запускать управляющую панель при входе в Windows"; GroupDescription: "Дополнительные параметры:"; Flags: unchecked

[Files]
Source: "..\artifacts\Client-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\Client-win-x64\Updates\ParisCommune-Agent-Setup-x64.exe"; DestDir: "{app}\Updates"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Парижская коммуна\Управляющая панель"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\Парижская коммуна — Управление"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ParisCommuneClient"; ValueData: """{app}\{#MyAppExeName}"""; Tasks: autostart; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить управляющую панель"; Flags: postinstall nowait skipifsilent
