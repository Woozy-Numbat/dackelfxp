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
AppName=DaxelFXP Feature Preview
AppVersion={#BaseVersion}-preview.{#PreviewRevision}
VersionInfoVersion={#BaseVersion}.{#PreviewRevision}
DefaultDirName={localappdata}\Programs\DaxelFXP Feature Preview
DefaultGroupName=DaxelFXP Feature Preview
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\DaxelFXP.exe
SetupIconFile=..\..\src\DackelFxp.App\Assets\dackelfxp.ico
OutputDir=..\..\artifacts
OutputBaseFilename=DaxelFXP-Feature-Preview-v{#PreviewRevision}-win-x64-Setup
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
Source: "{#PublishDir}\DaxelFXP.exe"; DestDir: "{app}"; Flags: ignoreversion
; Copy a profile from this computer at install time. It is never compiled into the installer.
Source: "{code:GetProfileSource}\*"; DestDir: "{app}\data"; Flags: external skipifsourcedoesntexist onlyifdoesntexist uninsneveruninstall recursesubdirs; Check: RestoreProfile

[InstallDelete]
Type: files; Name: "{#PreviewShortcutFolder}\DackelFXP Feature Preview.lnk"
Type: files; Name: "{#PreviewShortcutFolder}\DackelFXP Feature Preview v*.lnk"
Type: files; Name: "{#PreviewShortcutFolder}\DaxelFXP Feature Preview v*.lnk"

[Icons]
Name: "{#PreviewShortcutFolder}\DaxelFXP Feature Preview v{#PreviewRevision}"; Filename: "{app}\DaxelFXP.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\DaxelFXP.exe"; Description: "{cm:LaunchProgram,DaxelFXP Feature Preview}"; Flags: nowait postinstall skipifsilent

[Code]
var
  PreviousFeatureInstall: String;
  LegacyInstall: String;
  RoamingProfile: String;
  ProfileSource: String;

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

function GetProfileSource(Param: String): String;
begin
  Result := ProfileSource;
  if Result = '' then
    Result := ExpandConstant('{tmp}\no-profile');
end;

function RestoreProfile(): Boolean;
begin
  Result := ProfileSource <> '';
end;

function SameFolder(First, Second: String): Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(First), RemoveBackslashUnlessRoot(Second)) = 0;
end;

function HasRoamingProfile(): Boolean;
var
  Location: AnsiString;
begin
  Result := HasProfile(RoamingProfile);
  if not Result and LoadStringFromFile(RoamingProfile + '\location.txt', Location) then
    Result := ExtractFileDrive(Trim(Utf8Decode(Location))) <> '';
end;

procedure InitializeWizard();
begin
  Log('DaxelFXP setup language: ' + ActiveLanguage());
#ifdef TestLegacyFolder
  PreviousFeatureInstall := FindPreviousInstall('{#PreviewAppId}', ExpandConstant('{tmp}\no-previous-test-install'));
  LegacyInstall := '{#TestLegacyFolder}';
#else
  PreviousFeatureInstall := FindPreviousInstall('{#PreviewAppId}', ExpandConstant('{localappdata}\Programs\DackelFXP Feature Preview'));
  LegacyInstall := FindPreviousInstall('DackelFXP.SFTP.Preview', ExpandConstant('{localappdata}\Programs\DackelFXP SFTP Preview'));
#endif
#ifdef TestRoamingFolder
  RoamingProfile := '{#TestRoamingFolder}';
#else
  RoamingProfile := ExpandConstant('{userappdata}\DackelFxp');
#endif
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Target: String;
  PreviousData: String;
  LegacyData: String;
begin
  Result := '';
  Target := ExpandConstant('{app}\data');
  PreviousData := PreviousFeatureInstall + '\data';
  LegacyData := LegacyInstall + '\data';
  ProfileSource := '';
  if DirExists(Target) then
    exit;
  if not SameFolder(PreviousData, Target) and HasProfile(PreviousData) then
    ProfileSource := PreviousData
  else if not HasRoamingProfile() and HasProfile(LegacyData) then
    ProfileSource := LegacyData;
end;

procedure RegisterExtraCloseApplicationsResources();
begin
  if FileExists(PreviousFeatureInstall + '\DackelFxp.exe') then
    RegisterExtraCloseApplicationsResource(False, PreviousFeatureInstall + '\DackelFxp.exe');
  if FileExists(PreviousFeatureInstall + '\DaxelFXP.exe') then
    RegisterExtraCloseApplicationsResource(False, PreviousFeatureInstall + '\DaxelFXP.exe');
  if SameFolder(ProfileSource, LegacyInstall + '\data') and FileExists(LegacyInstall + '\DackelFxp.exe') then
    RegisterExtraCloseApplicationsResource(False, LegacyInstall + '\DackelFxp.exe');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and SameFolder(PreviousFeatureInstall, ExpandConstant('{app}')) then
    DeleteFile(ExpandConstant('{app}\DackelFxp.exe'));
end;
