; Twindro installer - Inno Setup 6 (6.3 or newer recommended, see ArchitecturesAllowed).
;
; Build from the command line (all /D values are optional):
;   ISCC.exe /DAppVersion=1.0.0 "/DSourceDir=<absolute build output>" "/DOutputDir=<absolute dist dir>" Twindro.iss
; Or just run installer\make-installer.ps1, which does the build and the compile.
;
; Relative paths below are resolved against the folder that contains this .iss file.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\src\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "Twindro"
#define AppExe  "Twindro.exe"

[Setup]
; AppId identifies this application to Windows (uninstall entry) and to later installers
; that must upgrade it in place. NEVER CHANGE THIS GUID. The leading "{{" is Inno's escape
; for a single literal "{".
AppId={{8C8FD850-AB22-4FE9-B107-007D7B008532}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Ahmed Essam Elhabiby
VersionInfoCompany=Ahmed Essam Elhabiby
UninstallDisplayName=Twindro
UninstallDisplayIcon={app}\{#AppExe}

; Per-user install: no administrator rights, no UAC prompt.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Twindro
DefaultGroupName=Twindro
DisableProgramGroupPage=yes
; "auto": the folder page is only shown on a first install; upgrades reuse the previous folder.
DisableDirPage=auto

; 64-bit Windows 10 1809 (build 17763) or newer only.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

; The built-in updater looks for a release asset whose name ends in .exe and contains "Setup".
OutputDir={#OutputDir}
OutputBaseFilename=Twindro-Setup-{#AppVersion}
SetupIconFile=..\src\Assets\app.ico
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes

; Upgrade-over-running-app handling. No AppMutex is used; see [Code] for the short wait.
; CloseApplications uses the Windows Restart Manager to close any process that still holds
; one of the files being replaced (Twindro.exe, and adb.exe if the bundled adb server is up).
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"

[Tasks]
; Unchecked by default. The caption and group text come from Inno's built-in messages, which
; already exist in both English and Arabic, so no [CustomMessages] are needed.
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: recursesubdirs createallsubdirs ignoreversion

[InstallDelete]
; Remove the previous version's files first so files dropped in a newer release do not linger.
; Only done when {app} already contains Twindro.exe, so a user who picks an unrelated folder
; on a first install can never have that folder emptied.
; User settings live in %APPDATA%\Twindro\state.json, outside {app}, and are never touched.
Type: filesandordirs; Name: "{app}\*"; Check: IsExistingInstall

[Icons]
Name: "{autoprograms}\Twindro"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\Twindro"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; 1) Interactive install: the usual "Launch Twindro" checkbox on the last page.
;    skipifsilent means it never runs in /SILENT or /VERYSILENT mode.
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,Twindro}"; Flags: postinstall nowait skipifsilent
; 2) Silent / very silent install (for example started by an updater with /SILENT or
;    /VERYSILENT): a "postinstall" entry is skipped there, so this second entry has no
;    postinstall flag and instead runs only when Check: WizardSilent is true. This is what
;    relaunches the app after an unattended update.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: WizardSilent

[UninstallDelete]
; Remove files the app created inside the install folder (logs, caches) so the folder goes away.
; The user's settings in %APPDATA%\Twindro are deliberately NOT listed here: they are left in
; place on uninstall so a later reinstall keeps the user's configuration.
Type: filesandordirs; Name: "{app}"

[Code]
function IsExistingInstall: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\{#AppExe}'));
end;

// True while any process named Twindro.exe is running (matched by image name, not by path).
function IsTwindroRunning: Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{cmd}'),
    '/C tasklist /FI "IMAGENAME eq {#AppExe}" /NH | findstr /I /C:"{#AppExe}"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

// The built-in updater starts this installer and then closes the app, so the old Twindro.exe
// may still be shutting down. Wait up to about 10 seconds for it to exit; whatever is still
// running after that is handled by CloseApplications=yes.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Waited: Integer;
begin
  Result := '';
  Waited := 0;
  while (Waited < 10000) and IsTwindroRunning do
  begin
    Sleep(500);
    Waited := Waited + 500;
  end;
end;
