; Inno Setup 6 script. Build with:  build.ps1   (or: ISCC.exe installer\SuitRental.iss)
#define AppName "SuitRental"
#define AppTitle "إدارة محل البدل"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define PublishDir "..\artifacts\publish"

[Setup]
AppId={{7B2C9A41-5E0D-4C6B-9D2E-3F8A1B6C4D90}
AppName={#AppTitle}
AppVersion={#AppVersion}
AppPublisher=SuitRental
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
; Per-user install needs no administrator password; the user may still choose "all users".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=SuitRental-Setup-{#AppVersion}
SetupIconFile=..\src\SuitRental.Desktop\Assets\app.ico
UninstallDisplayIcon={app}\SuitRental.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
#if FileExists(AddBackslash(CompilerPath) + "Languages\Arabic.isl")
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppTitle}"; Filename: "{app}\SuitRental.exe"
Name: "{autodesktop}\{#AppTitle}"; Filename: "{app}\SuitRental.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\SuitRental.exe"; Description: "{cm:LaunchProgram,{#AppTitle}}"; Flags: nowait postinstall skipifsilent

; The shop's database and images live in %LOCALAPPDATA%\SuitRental and are
; deliberately left in place when the program is updated or uninstalled.
