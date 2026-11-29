#ifndef MyAppVersion
  #define MyAppVersion "0.9.0-beta.2"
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
#define LegacyExeName "LanguageSwitcher.exe"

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
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
var
  AutoStartWasEnabled: Boolean;

function InitializeSetup(): Boolean;
begin
  AutoStartWasEnabled := RegValueExists(
    HKCU,
    'Software\Microsoft\Windows\CurrentVersion\Run',
    '{#MyAppName}');
  Result := True;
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
    'Software\Microsoft\Windows\CurrentVersion\Uninstall\{5BF952C9-9D54-45AB-8A7B-5ED7103907C2}_is1',
    'Inno Setup: App Path', InstallPath) and (InstallPath <> '') then
    Result := FileExists(AddBackslash(InstallPath) + '{#LegacyExeName}');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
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
       (OldArgs = '') and (NewArgs = '') then
      if not DeleteFile(OldPath) then
        Log('The legacy Start menu shortcut could not be removed.');
  except
    Log('Could not verify the legacy Start menu shortcut; leaving it unchanged.');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and AutoStartWasEnabled then
    RegWriteStringValue(
      HKCU,
      'Software\Microsoft\Windows\CurrentVersion\Run',
      '{#MyAppName}',
      '"' + ExpandConstant('{app}\{#MyAppExeName}') + '"');
  if CurStep = ssDone then
    RemoveLegacyStartMenuShortcut();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RegDeleteValue(
      HKCU,
      'Software\Microsoft\Windows\CurrentVersion\Run',
      '{#MyAppName}');
end;
