#ifndef AppVersion
  #error AppVersion must be provided by Build-Installer.ps1
#endif
#ifndef PublishDirectory
  #error PublishDirectory must be provided by Build-Installer.ps1
#endif
#ifndef InstallerOutputDirectory
  #error InstallerOutputDirectory must be provided by Build-Installer.ps1
#endif

[Setup]
AppId={{67EB1E2F-AD11-48CC-B53B-A716AB7313E8}
AppName=青笺 · Everleaf
AppVersion={#AppVersion}
AppPublisher=Everleaf
AppVerName=青笺 · Everleaf {#AppVersion}
DefaultDirName={localappdata}\Programs\Everleaf
DefaultGroupName=青笺
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir={#InstallerOutputDirectory}
OutputBaseFilename=Everleaf-{#AppVersion}-win-x64-Setup
SetupIconFile=..\src\Everleaf\Assets\Brand\everleaf.ico
UninstallDisplayIcon={app}\Everleaf.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
Uninstallable=yes
UsePreviousAppDir=yes

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PublishDirectory}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\青笺"; Filename: "{app}\Everleaf.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\青笺"; Filename: "{app}\Everleaf.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Everleaf.exe"; Description: "{cm:LaunchProgram,青笺}"; Flags: nowait postinstall skipifsilent
