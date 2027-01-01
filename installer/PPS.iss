#define MyAppName "PPS - Personal PDF Studio"
#ifndef MyAppVersion
  #define MyAppVersion "0.1.10"
#endif
#define MyAppPublisher "Advocate Manarshi Kumar Roy"
#define MyAppExeName "PPS.exe"
#define TermsVersion "2.1" ; Keep aligned with EULA Version and TermsAcceptanceService.

[Setup]
AppId={{7F8B8C46-10C4-4B56-9B8A-4F3E6C2D0A91}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\PPS
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
OutputDir=..\artifacts\installer
OutputBaseFilename=PPS-Setup-x64
SetupIconFile=..\src\PPS.App\Assets\pps-app.ico
UninstallDisplayIcon={app}\PPS.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
LicenseFile=assets\PPS_Terms_and_Conditions.txt
CloseApplications=yes
ChangesAssociations=yes
RestartApplications=yes
VersionInfoVersion={#MyAppVersion}.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=PPS - Personal PDF Studio
VersionInfoProductName={#MyAppName}
VersionInfoCopyright=Copyright (C) 2026 Advocate Manarshi Kumar Roy

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
; Published PPS executable and supporting files. The PDF icon is installed separately
; because the application project intentionally excludes it from the publish wildcard.
Source: "..\artifacts\PPS-win-x64\*"; DestDir: "{app}"; Excludes: "PPS_Terms_and_Conditions.txt"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "assets\PPS_Terms_and_Conditions.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\PPS.App\Assets\pps_pdf_file_icon.ico"; DestDir: "{app}"; DestName: "pps_pdf_file_icon.ico"; Flags: ignoreversion

[Registry]
; ---------------------------------------------------------------------------
; Legacy registration cleanup from previous PPS.App.exe / pdf_auto_file builds.
; This removes only the obsolete registrations. It does not touch PPS.exe,
; PPS.PDF, the PDF default-app UserChoice hash or any shortcut icon.
; ---------------------------------------------------------------------------
Root: HKCU; Subkey: "Software\Classes\pdf_auto_file"; Flags: deletekey
Root: HKCU; Subkey: "Software\Classes\Applications\PPS.App.exe"; Flags: deletekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\PPS.App.exe"; Flags: deletekey
Root: HKLM; Subkey: "Software\Classes\pdf_auto_file"; Flags: deletekey
Root: HKLM; Subkey: "Software\Classes\Applications\PPS.App.exe"; Flags: deletekey
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\PPS.App.exe"; Flags: deletekey
; Remove the incorrect per-user Capabilities location created by older installers.
Root: HKCU; Subkey: "Software\Classes\PPS.PDF\Capabilities"; Flags: deletekey
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; Flags: deletevalue


; ---------------------------------------------------------------------------
; Current application registration (all users).
; PPS.exe uses the existing application icon embedded in the executable.
; ---------------------------------------------------------------------------
Root: HKLM; Subkey: "Software\Classes\Applications\PPS.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\Applications\PPS.exe\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\PPS.exe"",0"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\Applications\PPS.exe\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\PPS.exe"" ""%1"""; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\Applications\PPS.exe\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Flags: uninsdeletevalue

; ---------------------------------------------------------------------------
; PDF ProgID registered in the machine-wide Classes hive.
; Quote the executable/icon paths because Program Files contains a space.
; ---------------------------------------------------------------------------
Root: HKLM; Subkey: "Software\Classes\PPS.PDF"; ValueType: string; ValueName: ""; ValueData: "PDF Document"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\PPS.PDF\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\pps_pdf_file_icon.ico"",0"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\PPS.PDF\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\PPS.exe"" ""%1"""; Flags: uninsdeletekey

; Make PPS.PDF discoverable for .pdf files. UserChoice remains controlled by Windows.
Root: HKLM; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: none; ValueName: "PPS.PDF"; Flags: uninsdeletevalue

; ---------------------------------------------------------------------------
; Official Windows Default Apps / Capabilities registration.
; RegisteredApplications must point to Software\PPS\Capabilities,
; not to a key nested under Software\Classes.
; ---------------------------------------------------------------------------
Root: HKLM; Subkey: "Software\PPS\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\PPS\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Offline PDF Reader, Annotator and OCR Studio"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\PPS\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "PPS.PDF"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: "Software\PPS\Capabilities"; Flags: uninsdeletevalue

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; IconIndex: 0
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; IconIndex: 0; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch PPS"; Flags: nowait postinstall skipifsilent

[Code]
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;

  // Do not allow the wizard to advance from the licence page unless the
  // built-in "I accept the agreement" radio option is explicitly selected.
  if CurPageID = wpLicense then
    Result := WizardForm.LicenseAcceptedRadio.Checked;
end;

function JsonStringPropertyHasValue(const JsonContent, PropertyName: string): Boolean;
var
  PropertyPosition: Integer;
  ColonPosition: Integer;
  ClosingQuotePosition: Integer;
  Remaining: string;
begin
  Result := False;
  PropertyPosition := Pos('"' + PropertyName + '"', JsonContent);
  if PropertyPosition = 0 then
    Exit;

  Remaining := Copy(JsonContent,
    PropertyPosition + Length(PropertyName) + 2,
    Length(JsonContent));
  ColonPosition := Pos(':', Remaining);
  if ColonPosition = 0 then
    Exit;

  Remaining := Trim(Copy(Remaining, ColonPosition + 1, Length(Remaining)));
  if (Length(Remaining) < 2) or (Remaining[1] <> '"') then
    Exit;

  ClosingQuotePosition := Pos('"', Copy(Remaining, 2, Length(Remaining)));
  Result := ClosingQuotePosition > 1;
end;

function SilentUpgradeHasAcceptedTerms(): Boolean;
var
  TermsConfigPath: string;
  JsonLines: TArrayOfString;
  JsonContent: string;
  LineIndex: Integer;
begin
  Result := False;
  TermsConfigPath := ExpandConstant('{localappdata}\PPS\terms-acceptance.json');

  if not FileExists(TermsConfigPath) then
    Exit;

  // Inno Setup 7 reads text lines into TArrayOfString. Rebuild the JSON as a
  // Unicode string so the parser below works with both compact and indented JSON.
  if not LoadStringsFromFile(TermsConfigPath, JsonLines) then
    Exit;

  JsonContent := '';
  for LineIndex := 0 to GetArrayLength(JsonLines) - 1 do
    JsonContent := JsonContent + JsonLines[LineIndex] + #13#10;

  // Silent upgrades may proceed only for an existing PPS user with a recorded
  // prior EULA acceptance. The silent installer must not mark a revised EULA
  // as accepted: the upgraded PPS app checks its current Terms version and
  // displays the new agreement before opening the main window.
  Result :=
    JsonStringPropertyHasValue(JsonContent, 'acceptedTermsVersion') and
    JsonStringPropertyHasValue(JsonContent, 'acceptedAt');
end;

function InitializeSetup(): Boolean;
begin
  if WizardSilent and not SilentUpgradeHasAcceptedTerms() then
  begin
    Log('Silent update blocked: the current PPS Terms version has not been accepted by this Windows user.');
    Result := False;
    Exit;
  end;

  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  TermsConfigDirectory: string;
  TermsConfigPath: string;
  AcceptedAt: string;
  JsonContent: string;
begin
  if CurStep = ssPostInstall then
  begin
    // A silent upgrade cannot display the updated EULA. Keep the previous
    // acceptance record so PPS prompts for the current EULA version before opening its main window.
    if WizardSilent then
      Exit;

    // Setup reaches ssPostInstall only after the required LicenseFile page is accepted.
    TermsConfigDirectory := ExpandConstant('{localappdata}\PPS');

    if ForceDirectories(TermsConfigDirectory) then
    begin
      TermsConfigPath := AddBackslash(TermsConfigDirectory) + 'terms-acceptance.json';
      AcceptedAt := GetDateTimeString('yyyy-mm-dd"T"hh:nn:ss', '-', ':');
      JsonContent := '{"acceptedTermsVersion":"{#TermsVersion}","acceptedAt":"' + AcceptedAt + '"}' + #13#10;

      if not SaveStringToFile(TermsConfigPath, JsonContent, False) then
        Log('WARNING: Could not save Terms acceptance; PPS will prompt at first launch.');
    end
    else
      Log('WARNING: Could not create PPS user-data folder for Terms acceptance.');
  end;
end;
