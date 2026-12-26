; ClipStudio - Inno Setup installer script (English)
; Build steps:
;   1. Publish the app (from the repository root):  dotnet publish client\src\ClipStudio.App\ClipStudio.App.csproj -c Release -r win-x64 --self-contained true ^
;        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false ^
;        -p:DebugType=none -o client\dist\ClipStudio
;   2. Compile this script with Inno Setup 6+:  iscc client\installer\ClipStudio.iss
; The installer installs the program into the program folder. Optional tasks can download and install FFmpeg
; (extracted into {app}\ffmpeg\bin, where ClipStudio finds it automatically) and the Microsoft Visual C++
; 2015-2022 Redistributable (x64) if it is missing. The data folder (clips, library.db, cache, logs, config)
; is chosen on first start in the setup assistant and is never touched by the uninstaller.

#define AppName "ClipStudio"
#define AppVersion "2.3.3"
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
VersionInfoVersion=2.3.3.0
VersionInfoProductName={#AppName}
VersionInfoDescription=ClipStudio setup
VersionInfoCompany={#AppPublisher}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: checkedonce
Name: "ffmpeg"; Description: "Install FFmpeg (recommended) - needed for video capture, thumbnails, export and Medal import"; GroupDescription: "Additional components:"; Flags: checkedonce
Name: "vcpp"; Description: "Install Microsoft Visual C++ 2015-2022 Redistributable (x64) if missing"; GroupDescription: "Additional components:"; Flags: checkedonce

[Files]
Source: "..\dist\ClipStudio\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName} (the setup assistant opens on first start)"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\ffmpeg"

[Code]
var
  FFmpegInstallFailed: Boolean;
  VCRedistInstallFailed: Boolean;

// The uninstaller intentionally does not delete anything outside {app}.
// User data (clips, library.db, settings, logs) lives in the data folder chosen in the setup assistant.
// The small pointer file %LOCALAPPDATA%\ClipStudio\location.txt is kept so a reinstall finds the library again.
function InitializeUninstall(): Boolean;
begin
  Result := True;
end;

function RunPowerShellFile(const ScriptFile, Arguments: String): Integer;
var
  ResultCode: Integer;
  Params: String;
begin
  Params := '-NoProfile -ExecutionPolicy Bypass -File "' + ScriptFile + '"';
  if Arguments <> '' then
    Params := Params + ' ' + Arguments;
  if not Exec('powershell.exe', Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    Result := -1;
    Exit;
  end;
  Result := ResultCode;
end;

function IsVCRedistInstalled(): Boolean;
var
  Installed: DWORD;
begin
  Result := RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) and (Installed = 1);
end;

function InstallFFmpeg(): Boolean;
var
  Script, ScriptFile, BinDir: String;
begin
  Result := True;
  BinDir := ExpandConstant('{app}\ffmpeg\bin');
  if FileExists(AddBackslash(BinDir) + 'ffmpeg.exe') and FileExists(AddBackslash(BinDir) + 'ffprobe.exe') then
    Exit; // already installed (upgrade / reinstall)
  WizardForm.StatusLabel.Caption := 'Installing FFmpeg (downloading the latest essentials build from gyan.dev)...';
  ScriptFile := ExpandConstant('{tmp}\clipstudio-install-ffmpeg.ps1');
  Script :=
    '$ErrorActionPreference = "Stop"' + #13#10 +
    '$ProgressPreference = "SilentlyContinue"' + #13#10 +
    '[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12' + #13#10 +
    '$target = $args[0]' + #13#10 +
    '$zip = Join-Path $env:TEMP "clipstudio-ffmpeg.zip"' + #13#10 +
    '$ext = Join-Path $env:TEMP "clipstudio-ffmpeg-extract"' + #13#10 +
    'if (Test-Path $ext) { Remove-Item $ext -Recurse -Force }' + #13#10 +
    'Invoke-WebRequest -Uri "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip" -OutFile $zip -UseBasicParsing' + #13#10 +
    'Expand-Archive -Path $zip -DestinationPath $ext -Force' + #13#10 +
    '$ffmpeg = Get-ChildItem -Path $ext -Recurse -Filter "ffmpeg.exe" | Select-Object -First 1' + #13#10 +
    'if (-not $ffmpeg) { throw "ffmpeg.exe not found in archive" }' + #13#10 +
    '$binDir = Split-Path $ffmpeg.FullName -Parent' + #13#10 +
    '$probe = Join-Path $binDir "ffprobe.exe"' + #13#10 +
    'if (-not (Test-Path $probe)) { throw "ffprobe.exe not found in archive" }' + #13#10 +
    'New-Item -ItemType Directory -Force -Path $target | Out-Null' + #13#10 +
    'Copy-Item $ffmpeg.FullName (Join-Path $target "ffmpeg.exe") -Force' + #13#10 +
    'Copy-Item $probe (Join-Path $target "ffprobe.exe") -Force' + #13#10 +
    '$lic = Join-Path (Split-Path $binDir -Parent) "LICENSE"' + #13#10 +
    'if (Test-Path $lic) { Copy-Item $lic (Join-Path $target "FFMPEG-LICENSE.txt") -Force }' + #13#10 +
    'Remove-Item $ext -Recurse -Force -ErrorAction SilentlyContinue' + #13#10 +
    'Remove-Item $zip -Force -ErrorAction SilentlyContinue' + #13#10;
  if not SaveStringToFile(ScriptFile, Script, False) then
  begin
    Result := False;
    Exit;
  end;
  if RunPowerShellFile(ScriptFile, '"' + BinDir + '"') <> 0 then
    Result := False;
  if Result and (not FileExists(AddBackslash(BinDir) + 'ffmpeg.exe')) then
    Result := False;
  DeleteFile(ScriptFile);
end;

function InstallVCRedist(): Boolean;
var
  Script, ScriptFile: String;
  Code: Integer;
begin
  Result := True;
  if IsVCRedistInstalled() then Exit;
  WizardForm.StatusLabel.Caption := 'Installing Microsoft Visual C++ Redistributable (x64)...';
  ScriptFile := ExpandConstant('{tmp}\clipstudio-install-vcredist.ps1');
  Script :=
    '$ErrorActionPreference = "Stop"' + #13#10 +
    '$ProgressPreference = "SilentlyContinue"' + #13#10 +
    '[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12' + #13#10 +
    '$exe = Join-Path $env:TEMP "clipstudio-vcredist_x64.exe"' + #13#10 +
    'Invoke-WebRequest -Uri "https://aka.ms/vs/17/release/vc_redist.x64.exe" -OutFile $exe -UseBasicParsing' + #13#10 +
    '$p = Start-Process -FilePath $exe -ArgumentList "/install","/quiet","/norestart" -Wait -PassThru' + #13#10 +
    'Remove-Item $exe -Force -ErrorAction SilentlyContinue' + #13#10 +
    'if ($p.ExitCode -eq 3010) { exit 3010 }' + #13#10 +
    'if ($p.ExitCode -eq 1638) { exit 0 }' + #13#10 +
    'exit $p.ExitCode' + #13#10;
  if not SaveStringToFile(ScriptFile, Script, False) then
  begin
    Result := False;
    Exit;
  end;
  Code := RunPowerShellFile(ScriptFile, '');
  DeleteFile(ScriptFile);
  if Code = 3010 then
    Result := True // success, reboot recommended
  else if Code <> 0 then
    Result := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if WizardIsTaskSelected('vcpp') then
  begin
    if not InstallVCRedist() then
      VCRedistInstallFailed := True;
  end;
  if WizardIsTaskSelected('ffmpeg') then
  begin
    if not InstallFFmpeg() then
      FFmpegInstallFailed := True;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if FFmpegInstallFailed then
      SuppressibleMsgBox('FFmpeg could not be installed automatically (for example because there is no internet connection).' + #13#10#13#10 +
        'ClipStudio still starts, but video capture, thumbnails, export and Medal import need FFmpeg. You can install it later with "winget install Gyan.FFmpeg" or from https://www.gyan.dev/ffmpeg/builds/ and then restart ClipStudio.',
        mbInformation, MB_OK, IDOK);
    if VCRedistInstallFailed then
      SuppressibleMsgBox('The Microsoft Visual C++ Redistributable could not be installed automatically. ClipStudio may still work if it is already installed on your system.',
        mbInformation, MB_OK, IDOK);
  end;
end;
