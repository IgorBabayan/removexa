; Inno Setup script for Removexa.
; Built by .github/workflows/release.yml, which passes:
;   /DAppVersion=x.y.z  /DSourceDir=<folder with the programs>  /DOutputDir=<output folder>
; The folder holds what "dotnet publish -r win-x64" wrote for src\Removexa.App and src\Removexa.Helper.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\programs"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist"
#endif

#define AppName "Removexa"
#define AppExeName "removexa.exe"
#define AppPublisher "Igor Babayan"
#define AppUrl "https://github.com/IgorBabayan/removexa"

[Setup]
; Never change this GUID: Windows and App Launcher recognise the installed application by it.
AppId={{7C1E0B5B-5A0E-4E0B-9C57-2D0A6E4C8F31}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\..\LICENSE
SetupIconFile=..\..\assets\removexa.ico
UninstallDisplayIcon={app}\{#AppExeName}
OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-{#AppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Always for all users. The helper runs with administrator rights, so it has to lie where other programs cannot
; replace it; Removexa refuses to start it from anywhere else.
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\removexa.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\removexa-helper.exe"; DestDir: "{app}"; Flags: ignoreversion
; The libraries that the application loads from its own folder: drawing, text shaping, OpenGL ES and SQLite.
Source: "{#SourceDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
; As the normal user: the application itself must not run with administrator rights.
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

; {app}\Quarantine holds backups of system files that were cleaned up. The uninstaller leaves it alone on purpose.
