; ClipStudio – Inno Setup installer script (English)
; Build steps:
;   1. Publish the app (from the repository root):  dotnet publish client\src\ClipStudio.App\ClipStudio.App.csproj -c Release -r win-x64 --self-contained true ^
;        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false ^
;        -p:DebugType=none -o client\dist\ClipStudio
;   2. Compile this script with Inno Setup 6+:  iscc client\installer\ClipStudio.iss
; The installer only installs the program into the program folder. The data folder (clips, library.db,
; cache, logs, config) is chosen on first start in the setup assistant and is never touched by the uninstaller.

#define AppName "ClipStudio"
#define AppVersion "2.3.2"
#define AppPublisher "BenGhosti"
#define AppCopyright "Copyright (c) 2026 BenGhosti"
#define AppExeName "ClipStudio.exe"

[Setup]
AppId={{7E1F4C2A-5B8D-4C3E-9A61-2F0D8B7C9E11}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppCopyright={#AppCopyright}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
OutputDir=..\dist\installer
OutputBaseFilename=ClipStudio-Setup-{#AppVersion}
SetupIconFile=..\src\ClipStudio.App\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.19041
VersionInfoVersion=2.3.2.0
VersionInfoProductName={#AppName}
VersionInfoDescription=ClipStudio setup
VersionInfoCompany={#AppPublisher}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce

[Files]
Source: "..\dist\ClipStudio\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName} (the setup assistant opens on first start)"; Flags: nowait postinstall skipifsilent

[Code]
// The uninstaller intentionally does not delete anything outside {app}.
// User data (clips, library.db, settings, logs) lives in the data folder chosen in the setup assistant.
// The small pointer file %LOCALAPPDATA%\ClipStudio\location.txt is kept so a reinstall finds the library again.
function InitializeUninstall(): Boolean;
begin
  Result := True;
end;
