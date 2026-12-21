#ifndef PreviewAppId
  #define PreviewAppId "DackelFXP.FeaturePreview"
#endif
#ifndef PreviewShortcutFolder
  #define PreviewShortcutFolder "{group}"
#endif
#ifndef BaseVersion
  #define BaseVersion "1.3.0"
#endif
#ifndef PreviewRevision
  #define PreviewRevision "8"
#endif
#ifndef PublishDir
  #define PublishDir "..\..\artifacts\win-x64"
#endif

[Setup]
AppId={#PreviewAppId}
AppName=DackelFXP Feature Preview
AppVersion={#BaseVersion}-preview.{#PreviewRevision}
VersionInfoVersion={#BaseVersion}.{#PreviewRevision}
DefaultDirName={localappdata}\Programs\DackelFXP Feature Preview
DefaultGroupName=DackelFXP Feature Preview
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\DackelFxp.exe
SetupIconFile=..\..\src\DackelFxp.App\Assets\dackelfxp.ico
OutputDir=..\..\artifacts
OutputBaseFilename=DackelFXP-Feature-Preview-v{#PreviewRevision}-win-x64-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=auto
UsePreviousLanguage=no

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Files]
Source: "{#PublishDir}\DackelFxp.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{code:GetPreviousFeatureData}\*"; DestDir: "{app}\data"; Flags: external skipifsourcedoesntexist onlyifdoesntexist uninsneveruninstall; Check: RestoreFeatureProfile
Source: "{code:GetOlderSettingsFile}"; DestDir: "{app}\data"; DestName: "settings.json"; Flags: external skipifsourcedoesntexist onlyifdoesntexist uninsneveruninstall; Check: SeedOlderSettings

[Dirs]
; The application's portable profile takes precedence over the user's existing configuration.
Name: "{app}\data"; Flags: uninsneveruninstall; Check: UsePortableProfile

[InstallDelete]
Type: files; Name: "{#PreviewShortcutFolder}\DackelFXP Feature Preview.lnk"
Type: files; Name: "{#PreviewShortcutFolder}\DackelFXP Feature Preview v*.lnk"

[Icons]
Name: "{#PreviewShortcutFolder}\DackelFXP Feature Preview v{#PreviewRevision}"; Filename: "{app}\DackelFxp.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\DackelFxp.exe"; Description: "{cm:LaunchProgram,DackelFXP Feature Preview}"; Flags: nowait postinstall skipifsilent

[Code]
var
  PreviousFeatureInstall: String;
  OlderSettingsFile: String;
  CreatePortableProfile: Boolean;
  CopyFeatureProfile: Boolean;
  CopyOlderSettings: Boolean;

function FindPreviousInstall(AppId, DefaultFolder: String): String;
var
  Key: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + AppId + '_is1';
  if not RegQueryStringValue(HKCU64, Key, 'Inno Setup: App Path', Result) then
    if not RegQueryStringValue(HKCU32, Key, 'Inno Setup: App Path', Result) then
      Result := DefaultFolder;
end;

function HasProfile(Folder: String): Boolean;
begin
  Result := FileExists(Folder + '\settings.json') or FileExists(Folder + '\sites.json') or
    FileExists(Folder + '\key.bin') or FileExists(Folder + '\queue.json');
end;

function GetPreviousFeatureData(Param: String): String;
begin
  Result := PreviousFeatureInstall + '\data';
end;

function GetOlderSettingsFile(Param: String): String;
begin
  Result := OlderSettingsFile;
end;

function RestoreFeatureProfile(): Boolean;
begin
  Result := CopyFeatureProfile;
end;

function UsePortableProfile(): Boolean;
begin
  Result := CreatePortableProfile;
end;

function SeedOlderSettings(): Boolean;
begin
  Result := CopyOlderSettings;
end;

procedure InitializeWizard();
var
  LegacyInstall: String;
  RoamingProfile: String;
  Location: AnsiString;
  CustomProfile: String;
begin
  Log('DackelFXP setup language: ' + ActiveLanguage());
#ifdef TestLegacyFolder
  PreviousFeatureInstall := FindPreviousInstall('{#PreviewAppId}', ExpandConstant('{tmp}\no-previous-test-install'));
  LegacyInstall := '{#TestLegacyFolder}';
#else
  PreviousFeatureInstall := FindPreviousInstall('{#PreviewAppId}', ExpandConstant('{localappdata}\Programs\DackelFXP Feature Preview'));
  LegacyInstall := FindPreviousInstall('DackelFXP.SFTP.Preview', ExpandConstant('{localappdata}\Programs\DackelFXP SFTP Preview'));
#endif
  OlderSettingsFile := LegacyInstall + '\data\settings.json';
#ifndef TestLegacyFolder
  if not FileExists(OlderSettingsFile) then begin
    RoamingProfile := ExpandConstant('{userappdata}\DackelFxp');
    OlderSettingsFile := RoamingProfile + '\settings.json';
    if LoadStringFromFile(RoamingProfile + '\location.txt', Location) then begin
      CustomProfile := Trim(Utf8Decode(Location));
      if (ExtractFileDrive(CustomProfile) <> '') and FileExists(CustomProfile + '\settings.json') then
        OlderSettingsFile := CustomProfile + '\settings.json';
    end;
  end;
#endif
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Target: String;
  ExistingFeatureInstall: Boolean;
begin
  Result := '';
  Target := ExpandConstant('{app}\data');
  ExistingFeatureInstall := FileExists(PreviousFeatureInstall + '\DackelFxp.exe');
  CopyFeatureProfile := (CompareText(RemoveBackslashUnlessRoot(PreviousFeatureInstall),
    RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) <> 0) and
    not HasProfile(Target) and HasProfile(GetPreviousFeatureData(''));
  { Creating an empty data folder would override an existing custom or roaming profile. }
  CreatePortableProfile := DirExists(Target) or CopyFeatureProfile or not ExistingFeatureInstall;
  CopyOlderSettings := CreatePortableProfile and not CopyFeatureProfile and not HasProfile(Target) and FileExists(OlderSettingsFile);
end;

procedure RegisterExtraCloseApplicationsResources();
begin
  if CopyFeatureProfile then
    RegisterExtraCloseApplicationsResource(False, PreviousFeatureInstall + '\DackelFxp.exe');
end;
