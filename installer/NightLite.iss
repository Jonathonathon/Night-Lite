; Night Lite — Per-User Windows Installer (Inno Setup 6)
; Zero UAC / standard-user install, seamless in-place upgrades, settings preserved across updates.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#ifndef PublishDir
  #define PublishDir "stage\app"
#endif

#define AppName "Night Lite"
#define AppExeName "NightLite.exe"
#define AppPublisher "Night Lite Contributors"
#define AppURL "https://github.com/Jonathonathon/Night-Lite"

[Setup]
; Permanent GUID so future installer versions automatically upgrade in place
AppId={{8E6B9E4C-3F2A-4D7E-9A51-6C1F8B42D903}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
DefaultDirName={autopf}\{#AppName}
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=output
OutputBaseFilename=NightLite-Setup
SetupIconFile=..\src\NightLite.App\Assets\nightlite.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
AppMutex=NightLite_SingleInstance_Mutex
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional options:"; Flags: unchecked
Name: "startup"; Description: "Start Night Lite silently in the system tray at Windows sign-in"; GroupDescription: "Additional options:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "NightLite"; ValueData: """{app}\{#AppExeName}"" --minimized"; Tasks: startup; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExeName}"; Flags: nowait postinstall skipifnotsilent; Check: ShouldRelaunchAfterSilentUpdate

[Code]
function ShouldRelaunchAfterSilentUpdate(): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), '/RELAUNCH') = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

procedure StopRunningNightLite(AppDir: String);
var
  ExePath: String;
  ResultCode: Integer;
  Attempts: Integer;
begin
  if not CheckForMutexes('NightLite_SingleInstance_Mutex') then
    Exit;

  ExePath := AddBackslash(AppDir) + '{#AppExeName}';
  if FileExists(ExePath) then
  begin
    { Ask the running (possibly tray-minimized) instance to restore brightness & exit cleanly }
    Exec(ExePath, '--exit', '', SW_HIDE, ewNoWait, ResultCode);
    Attempts := 0;
    while CheckForMutexes('NightLite_SingleInstance_Mutex') and (Attempts < 30) do
    begin
      Sleep(100);
      Attempts := Attempts + 1;
    end;
  end;

  { Fallback if an older/portable instance without --exit is still holding the mutex }
  if CheckForMutexes('NightLite_SingleInstance_Mutex') then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExeName} /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(400);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningNightLite(ExpandConstant('{app}'));
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningNightLite(ExpandConstant('{app}'));
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { Always clean up startup registration even if enabled later from inside Night Lite }
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NightLite');
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\NightLite');
    if (not UninstallSilent) and DirExists(DataDir) then
    begin
      if MsgBox(
        'Do you also want to delete your saved Night Lite schedules, presets, and original Windows Night Light backup?' + #13#10 + #13#10 +
        'Folder: ' + DataDir,
        mbConfirmation,
        MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(DataDir, True, True, True);
      end;
    end;
  end;
end;
