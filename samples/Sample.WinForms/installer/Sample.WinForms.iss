; UpdateKit WinForms sample, per-user Inno Setup 6.
;   ISCC.exe /DAppVersion=1.0.0 /DSourceDir=<publish folder> /DOutputDir=<folder> installer\Sample.WinForms.iss
; AppId must match SampleHost.AppId. Never change it.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\bin\Release\net10.0-windows\win-x64\publish"
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "UpdateKit Sample"
#define AppExe "Sample.WinForms.exe"
#define AppIdGuid "6D2A9B70-1C48-4F35-A8E2-5B7C0D9E4A16"

[Setup]
AppId={{{#AppIdGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Andy Rostad
AppPublisherURL=https://github.com/arostad
AppSupportURL=https://github.com/arostad/UpdateKit
AppUpdatesURL=https://github.com/arostad/UpdateKit/releases
AppCopyright=Copyright (c) 2027 Andy Rostad. MIT License.
VersionInfoCompany=Andy Rostad
VersionInfoDescription=UpdateKit Sample Setup
VersionInfoProductName={#AppName}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
UninstallDisplayName={#AppName}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
DefaultDirName={localappdata}\Programs\UpdateKitSampleWinForms
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
AppMutex=UpdateKitSampleWinForms.Running
CloseApplications=yes
RestartApplications=no
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=UpdateKitSampleWinForms-Installer

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
; Checked by default. dontinheritcheck: settings.json wins over a remembered task list.
Name: "updatecheck"; Description: "Check for updates at launch (recommended)"; GroupDescription: "Updates:"; Flags: dontinheritcheck

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
var
  UpdateCheckSeeded: Boolean;

function SettingsFile: String;
begin
  Result := ExpandConstant('{localappdata}\UpdateKitSampleWinForms\settings.json');
end;

function IsSpaceChar(C: Char): Boolean;
begin
  Result := (C = ' ') or (C = #9) or (C = #13) or (C = #10);
end;

function LaunchCheckValuePos(const Text: AnsiString; var Len: Integer; var Value: Boolean): Integer;
var
  P, I: Integer;
  Key: String;
begin
  Result := 0;
  Len := 0;
  Key := '"CheckForUpdatesAtLaunch"';
  P := Pos(Key, Text);
  if P = 0 then
    Exit;
  I := P + Length(Key);
  while (I <= Length(Text)) and IsSpaceChar(Text[I]) do
    I := I + 1;
  if (I > Length(Text)) or (Text[I] <> ':') then
    Exit;
  I := I + 1;
  while (I <= Length(Text)) and IsSpaceChar(Text[I]) do
    I := I + 1;
  if Lowercase(Copy(Text, I, 4)) = 'true' then
  begin
    Result := I; Len := 4; Value := True;
  end
  else if Lowercase(Copy(Text, I, 5)) = 'false' then
  begin
    Result := I; Len := 5; Value := False;
  end;
end;

function ReadSavedLaunchCheck(var Value: Boolean): Boolean;
var
  Text: AnsiString;
  Len: Integer;
begin
  Result := False;
  if not FileExists(SettingsFile) then
    Exit;
  if not LoadStringFromFile(SettingsFile, Text) then
    Exit;
  Result := LaunchCheckValuePos(Text, Len, Value) > 0;
end;

function BoolText(Value: Boolean): String;
begin
  if Value then Result := 'true' else Result := 'false';
end;

procedure WriteLaunchCheck(Value: Boolean);
var
  Text, OutText: AnsiString;
  Len, P, CloseBrace: Integer;
  Old: Boolean;
begin
  try
    ForceDirectories(ExpandConstant('{localappdata}\UpdateKitSampleWinForms'));
    if not FileExists(SettingsFile) then
    begin
      OutText := '{' + #13#10 + '  "CheckForUpdatesAtLaunch": ' + BoolText(Value) + #13#10 + '}' + #13#10;
    end
    else
    begin
      if not LoadStringFromFile(SettingsFile, Text) then
        Exit;
      P := LaunchCheckValuePos(Text, Len, Old);
      if P > 0 then
      begin
        if Old = Value then
          Exit;
        OutText := Copy(Text, 1, P - 1) + BoolText(Value) + Copy(Text, P + Len, Length(Text));
      end
      else
      begin
        CloseBrace := Length(Text);
        while (CloseBrace > 0) and (Text[CloseBrace] <> '}') do
          CloseBrace := CloseBrace - 1;
        if CloseBrace = 0 then
          Exit;
        P := CloseBrace - 1;
        while (P > 0) and IsSpaceChar(Text[P]) do
          P := P - 1;
        if (P > 1) and (Text[P] <> '{') and (Text[P] <> ',') then
          OutText := Copy(Text, 1, P) + ',' + #13#10 + '  "CheckForUpdatesAtLaunch": ' + BoolText(Value) + #13#10 + Copy(Text, P + 1, Length(Text))
        else
          OutText := Copy(Text, 1, P) + #13#10 + '  "CheckForUpdatesAtLaunch": ' + BoolText(Value) + #13#10 + Copy(Text, P + 1, Length(Text));
      end;
    end;
    SaveStringToFile(SettingsFile, OutText, False);
  except
    Log('Could not save the update-check choice.');
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Saved: Boolean;
begin
  if (CurPageID = wpSelectTasks) and (not UpdateCheckSeeded) then
  begin
    UpdateCheckSeeded := True;
    if ReadSavedLaunchCheck(Saved) then
    begin
      if Saved then WizardSelectTasks('updatecheck')
      else WizardSelectTasks('!updatecheck');
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Saved: Boolean;
begin
  if CurStep <> ssPostInstall then
    Exit;
  if WizardSilent and ReadSavedLaunchCheck(Saved) then
  begin
    Log('Silent install: keeping the saved update-check choice.');
    Exit;
  end;
  WriteLaunchCheck(WizardIsTaskSelected('updatecheck'));
end;
