#define MyAppName "PPS - Personal PDF Studio"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "PPS - Personal PDF Studio"
#define MyAppExeName "PPS.App.exe"
#define TermsVersion "1.0"

[Setup]
AppId={{7F8B8C46-10C4-4B56-9B8A-4F3E6C2D0A91}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\PPS
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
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
VersionInfoDescription=Offline PDF Reader and Editor
VersionInfoProductName={#MyAppName}

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "..\artifacts\PPS-win-x64\*"; DestDir: "{app}"; Excludes: "PPS_Terms_and_Conditions.txt"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "assets\PPS_Terms_and_Conditions.txt"; DestDir: "{app}"; DestName: "PPS_Terms_and_Conditions.txt"; Flags: ignoreversion

[Registry]
; Register PPS as an available PDF handler for the current Windows user.
; Windows 10/11 still requires the user to choose PPS as the default PDF app.
Root: HKCU; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: none; ValueName: "PPS.PDF"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\PPS.PDF"; ValueType: string; ValueName: ""; ValueData: "PDF Document"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PPS.PDF\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\PPS.App.exe,0"; Flags: uninsdeletekey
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
function InitializeSetup(): Boolean;
begin
  // Inno Setup skips interactive wizard pages during silent installs.
  // Refuse silent mode so the licence cannot be bypassed.
  if WizardSilent then
  begin
    Result := False;
    Exit;
  end;

  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ConfigDir: string;
  AcceptanceFile: string;
  AcceptedAt: string;
  JsonText: string;
begin
  // The native LicenseFile page reaches ssPostInstall only after the user
  // explicitly selects "I accept the agreement" and completes installation.
  if CurStep = ssPostInstall then
  begin
    ConfigDir := ExpandConstant('{localappdata}\PPS\Personal PDF Studio');

    if ForceDirectories(ConfigDir) then
    begin
      AcceptanceFile := AddBackslash(ConfigDir) + 'terms-acceptance.json';
      AcceptedAt := GetDateTimeString('yyyy-mm-dd"T"hh:nn:ss', '-', ':');

      JsonText :=
        '{' + #13#10 +
        '  "acceptedTermsVersion": "' + TermsVersion + '",' + #13#10 +
        '  "acceptedAt": "' + AcceptedAt + '"' + #13#10 +
        '}' + #13#10;

      SaveStringToFile(AcceptanceFile, JsonText, False);
    end;
  end;
end;
