#ifndef MyAppVersion
  #define MyAppVersion "0.9.0-beta.11"
#endif

#ifndef MyAppFileVersion
  #define MyAppFileVersion "0.9.0"
#endif

#ifndef MySourceDir
  #define MySourceDir "..\artifacts\publish\KL-Corrector-win-x64"
#endif

#ifndef MyOutputDir
  #define MyOutputDir "..\artifacts\installer"
#endif

#define MyAppName "KL Corrector"
#define MyAppExeName "KL-Corrector.exe"
#define MyAppShowSettingsArgument "--show-settings"
#define LegacyExeName "LanguageSwitcher.exe"
#define MyAppUninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{5BF952C9-9D54-45AB-8A7B-5ED7103907C2}_is1"

[Setup]
AppId={{5BF952C9-9D54-45AB-8A7B-5ED7103907C2}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#MyOutputDir}
OutputBaseFilename=KL-Corrector-{#MyAppVersion}-win-x64-setup
SetupIconFile=..\LanguageSwitcher\Assets\KL-Corrector.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
CloseApplicationsFilter={#MyAppExeName}
RestartApplications=no
VersionInfoVersion={#MyAppFileVersion}
VersionInfoTextVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppFileVersion}
VersionInfoDescription=Установщик тестовой версии KL Corrector

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать значок на рабочем столе"; GroupDescription: "Дополнительные значки:"; Flags: unchecked

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "{#MyAppShowSettingsArgument}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Parameters: "{#MyAppShowSettingsArgument}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
const
  AutomaticUpdateGate = 'Local\KL-Corrector.AutomaticUpdate';
  AutomaticUpdateReady = 'Local\KL-Corrector.AutomaticUpdate.Ready';
  ApplicationInstanceMutex = 'Local\LanguageSwitcher.v09.Mutex';
  SynchronizeAccess = $00100000;
  MutexNotFound = 2; { ERROR_FILE_NOT_FOUND }
  MutexAlreadyExists = 183; { ERROR_ALREADY_EXISTS }
  ProcessNotFound = 87; { ERROR_INVALID_PARAMETER for a nonzero, absent PID }
  ProcessExited = 0; { WAIT_OBJECT_0 }
  ProcessExitTimeoutMs = 30000;

var
  AutoStartWasEnabled: Boolean;
  AutomaticUpdate: Boolean;
  AutomaticUpdateDirectory: String;
  InstallationStarted: Boolean;

function OpenUpdateProcess(Access: Cardinal; InheritHandle: LongBool; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall setuponly';
function WaitForUpdateProcess(ProcessHandle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall setuponly';
function CloseUpdateHandle(Handle: THandle): LongBool;
  external 'CloseHandle@kernel32.dll stdcall setuponly';
function OpenUpdateMutex(Access: Cardinal; InheritHandle: LongBool; Name: String): THandle;
  external 'OpenMutexW@kernel32.dll stdcall setuponly';
function CreateUpdateMutex(Attributes: THandle; InitialOwner: LongBool; Name: String): THandle;
  external 'CreateMutexW@kernel32.dll stdcall setuponly';

function BeginAutomaticUpdateHandoff(): Boolean;
var
  GateHandle, ReadyHandle: THandle;
begin
  Result := False;
  if not CheckForMutexes(AutomaticUpdateGate) then
    Exit;

  { Open the existing object; do not create a substitute if the app already left. }
  GateHandle := OpenUpdateMutex(SynchronizeAccess, False, AutomaticUpdateGate);
  if GateHandle = 0 then
    Exit;

  ReadyHandle := CreateUpdateMutex(0, False, AutomaticUpdateReady);
  if (ReadyHandle <> 0) and (DLLGetLastError() <> MutexAlreadyExists) then
  begin
    { Windows keeps both named mutexes alive until this setup process exits. }
    Result := True;
    Exit;
  end;

  if ReadyHandle <> 0 then
    CloseUpdateHandle(ReadyHandle);
  CloseUpdateHandle(GateHandle);
end;

function HasSetupSwitch(const Switch: String): Boolean;
var
  Index: Integer;
begin
  Result := True;
  for Index := 1 to ParamCount do
    if CompareText(ParamStr(Index), Switch) = 0 then
      Exit;
  Result := False;
end;

function InitializeSetup(): Boolean;
var
  UpdateMode: String;
begin
  UpdateMode := ExpandConstant('{param:KLCUPDATE|}');
  AutomaticUpdate := UpdateMode = '1';
  if (UpdateMode <> '') or HasSetupSwitch('/KLCUPDATE') or HasSetupSwitch('/KLCUPDATE=') then
    if not (AutomaticUpdate and WizardSilent and not IsAdminInstallMode and
      HasSetupSwitch('/VERYSILENT') and HasSetupSwitch('/SUPPRESSMSGBOXES') and
      HasSetupSwitch('/NORESTART') and HasSetupSwitch('/NOCLOSEAPPLICATIONS') and
      HasSetupSwitch('/NORESTARTAPPLICATIONS') and
      not HasSetupSwitch('/CLOSEAPPLICATIONS') and
      not HasSetupSwitch('/FORCECLOSEAPPLICATIONS') and
      not HasSetupSwitch('/RESTARTAPPLICATIONS')) then
    begin
      Log('Rejected unattended update: invalid or unsafe setup arguments.');
      Result := False;
      Exit;
    end;

  if AutomaticUpdate then
    if not BeginAutomaticUpdateHandoff() then
    begin
      Log('Rejected unattended update: application handoff is unavailable.');
      Result := False;
      Exit;
    end;

  AutoStartWasEnabled := RegValueExists(
    HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Run',
    '{#MyAppName}');
  Result := True;
end;

function RegisteredAutoUpdateDirectory(const Directory: String): Boolean;
var
  InstallPath: String;
begin
  Result := (Directory <> '') and
    RegQueryStringValue(HKCU, '{#MyAppUninstallKey}', 'Inno Setup: App Path', InstallPath) and
    (InstallPath <> '') and (CompareText(AddBackslash(InstallPath), AddBackslash(Directory)) = 0) and
    FileExists(AddBackslash(Directory) + '{#MyAppExeName}');
end;

function WaitForPreviousAppExit(): Boolean;
var
  PidText: String;
  Pid: Integer;
  ProcessHandle: THandle;
begin
  Result := False;
  PidText := ExpandConstant('{param:KLCOLDPID|}');
  Pid := StrToIntDef(PidText, 0);
  if (Pid <= 0) or (IntToStr(Pid) <> PidText) then
    Exit;

  ProcessHandle := OpenUpdateProcess(SynchronizeAccess, False, Pid);
  if ProcessHandle = 0 then
  begin
    Result := DLLGetLastError() = ProcessNotFound;
    Exit;
  end;

  try
    Result := WaitForUpdateProcess(ProcessHandle, ProcessExitTimeoutMs) = ProcessExited;
  finally
    CloseUpdateHandle(ProcessHandle);
  end;
end;

function IsApplicationInstanceAbsent(): Boolean;
var
  InstanceHandle: THandle;
begin
  InstanceHandle := OpenUpdateMutex(SynchronizeAccess, False, ApplicationInstanceMutex);
  if InstanceHandle = 0 then
    Result := DLLGetLastError() = MutexNotFound
  else
  begin
    CloseUpdateHandle(InstanceHandle);
    Result := False;
  end;
end;

procedure RestartAfterAutomaticUpdate();
var
  ResultCode: Integer;
begin
  if not RegisteredAutoUpdateDirectory(AutomaticUpdateDirectory) then
    Exit;

  if not ExecAsOriginalUser(AddBackslash(AutomaticUpdateDirectory) + '{#MyAppExeName}',
    '--skip-automatic-update', AutomaticUpdateDirectory, SW_SHOWNORMAL, ewNoWait, ResultCode) then
    Log('Could not restart KL Corrector: ' + SysErrorMessage(ResultCode));
end;

function LegacyInstallFilesExist(const Directory: String): Boolean;
begin
  Result := FileExists(AddBackslash(Directory) + '{#LegacyExeName}') and
    FileExists(AddBackslash(Directory) + 'unins000.exe') and
    FileExists(AddBackslash(Directory) + 'unins000.dat');
end;

function LegacyShortcutExists(const ShortcutPath: String): Boolean;
var
  Shell, Shortcut: Variant;
  Target: String;
begin
  Result := False;
  if not FileExists(ShortcutPath) then
    Exit;

  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(ShortcutPath);
    Target := Shortcut.TargetPath;
    Result := (CompareText(ExtractFileName(Target), '{#LegacyExeName}') = 0) and
      LegacyInstallFilesExist(ExtractFileDir(Target));
  except
    Log('Could not inspect a Start menu shortcut for the legacy installation.');
  end;
end;

function LegacyInstallRegistered(const Root: Integer): Boolean;
var
  InstallPath: String;
begin
  Result := False;
  if RegQueryStringValue(Root,
    '{#MyAppUninstallKey}',
    'Inno Setup: App Path', InstallPath) and (InstallPath <> '') then
    Result := FileExists(AddBackslash(InstallPath) + '{#LegacyExeName}');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Directory: String;
begin
  Result := '';
  if AutomaticUpdate then
  begin
    Directory := ExpandConstant('{app}');
    if not RegisteredAutoUpdateDirectory(Directory) then
    begin
      Result := 'Не удалось подтвердить текущую установку KL Corrector.';
      Log(Result);
      Exit;
    end;
    AutomaticUpdateDirectory := Directory;
    if not WaitForPreviousAppExit() or not RegisteredAutoUpdateDirectory(Directory) then
    begin
      Result := 'Не удалось подтвердить текущую установку KL Corrector или завершение её процесса.';
      Log(Result);
      Exit;
    end;
    if not IsApplicationInstanceAbsent() then
    begin
      Result := 'Не удалось подтвердить отсутствие другого запущенного экземпляра KL Corrector.';
      Log(Result);
      Exit;
    end;
  end;

  if LegacyInstallFilesExist(ExpandConstant('{localappdata}\Programs\LanguageSwitcher')) or
     LegacyInstallRegistered(HKCU) or LegacyInstallRegistered(HKLM32) or LegacyInstallRegistered(HKLM64) or
     LegacyShortcutExists(ExpandConstant('{autoprograms}\{#MyAppName}.lnk')) or
     LegacyShortcutExists(ExpandConstant('{autoprograms}\Language Switcher.lnk')) then
    Result := 'Обнаружена прежняя установка. Сначала удалите её штатным способом, ' +
      'затем снова запустите установщик KL Corrector. Настройки программы хранятся отдельно.'
  else if FileExists(ExpandConstant('{app}\{#LegacyExeName}')) then
    Result := 'В выбранной папке есть LanguageSwitcher.exe. Выберите другую папку, ' +
      'чтобы не смешивать файлы разных версий.';
end;

procedure RemoveLegacyStartMenuShortcut();
var
  OldPath, NewPath, AppPath, OldTarget, NewTarget, OldArgs, NewArgs: String;
  Shell, OldShortcut, NewShortcut: Variant;
begin
  OldPath := ExpandConstant('{autoprograms}\Language Switcher.lnk');
  NewPath := ExpandConstant('{autoprograms}\{#MyAppName}.lnk');
  AppPath := ExpandConstant('{app}\{#MyAppExeName}');
  if not (FileExists(OldPath) and FileExists(NewPath) and FileExists(AppPath)) then
    Exit;

  try
    Shell := CreateOleObject('WScript.Shell');
    OldShortcut := Shell.CreateShortcut(OldPath);
    NewShortcut := Shell.CreateShortcut(NewPath);
    OldTarget := OldShortcut.TargetPath;
    NewTarget := NewShortcut.TargetPath;
    OldArgs := OldShortcut.Arguments;
    NewArgs := NewShortcut.Arguments;
    if (CompareText(OldTarget, AppPath) = 0) and (CompareText(NewTarget, AppPath) = 0) and
       (OldArgs = '') and (NewArgs = '{#MyAppShowSettingsArgument}') then
      if not DeleteFile(OldPath) then
        Log('The legacy Start menu shortcut could not be removed.');
  except
    Log('Could not verify the legacy Start menu shortcut; leaving it unchanged.');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    InstallationStarted := True;
  if (CurStep = ssPostInstall) and AutoStartWasEnabled then
    RegWriteStringValue(
      HKCU,
      'Software\Microsoft\Windows\CurrentVersion\Run',
      '{#MyAppName}',
      '"' + ExpandConstant('{app}\{#MyAppExeName}') + '" --autostart');
  if CurStep = ssDone then
  begin
    RemoveLegacyStartMenuShortcut();
    if AutomaticUpdate then
      RestartAfterAutomaticUpdate();
  end;
end;

procedure DeinitializeSetup();
begin
  { Restart the old copy only if setup never began changing files. }
  if AutomaticUpdate and not InstallationStarted then
    RestartAfterAutomaticUpdate();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RegDeleteValue(
      HKCU,
      'Software\Microsoft\Windows\CurrentVersion\Run',
      '{#MyAppName}');
end;
