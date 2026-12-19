#define MyAppName "PPS - Personal PDF Studio"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "Advocate Manarshi Kumar Roy"
#define MyAppExeName "PPS.App.exe"
#define TermsVersion "1.0" ; Keep aligned with the EULA and TermsAcceptanceService.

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
UninstallDisplayIcon={app}\PPS.App.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
LicenseFile=assets\PPS_Terms_and_Conditions.txt
CloseApplications=yes
ChangesAssociations=yes
RestartApplications=no
VersionInfoVersion=0.1.0.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=PPS - Personal PDF Studio
VersionInfoProductName={#MyAppName}
VersionInfoCopyright=Copyright (C) 2026 Advocate Manarshi Kumar Roy

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "..\artifacts\PPS-win-x64\*"; DestDir: "{app}"; Excludes: "PPS_Terms_and_Conditions.txt"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "assets\PPS_Terms_and_Conditions.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\PPS.App\Assets\pps_pdf_file_icon.ico"; DestDir: "{app}"; Flags: ignoreversion

[Registry]
; Register the branded app name/icon and a PDF ProgID for the current user.
; Windows 10/11 still requires the user to choose PPS as the default PDF app.
Root: HKCU; Subkey: "Software\Classes\Applications\PPS.App.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\Applications\PPS.App.exe\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\PPS.App.exe,0"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Applications\PPS.App.exe\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\PPS.App.exe"" ""%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: none; ValueName: "PPS.PDF"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\PPS.PDF"; ValueType: string; ValueName: ""; ValueData: "PDF Document"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PPS.PDF\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\pps_pdf_file_icon.ico,0"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PPS.PDF\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\PPS.App.exe"" ""%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Applications\PPS.App.exe\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\PPS.PDF\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Offline PDF reader and editor"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PPS.PDF\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PPS.PDF\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "PPS.PDF"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: "Software\Classes\PPS.PDF\Capabilities"; Flags: uninsdeletevalue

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

function InitializeSetup(): Boolean;
begin
  if WizardSilent then
  begin
    MsgBox(
      'PPS requires an interactive review and acceptance of the Terms & Conditions. Silent installation is disabled.',
      mbError,
      MB_OK);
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
