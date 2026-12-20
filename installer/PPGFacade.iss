#define MyAppName "PPGFacade"
#define MyAppVersion "0.1.0-beta.2"
#define MyAppPublisher "PPGFacade"
#define MyAppExeName "PPGModCompiler.exe"

[Setup]
AppId={{C98C68E1-0993-4FB5-AA88-77F6358BAA28}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={code:GetGameFolder}\ppgModCompiler
DisableDirPage=no
DisableProgramGroupPage=yes
DisableWelcomePage=no
DisableReadyPage=no
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
OutputDir=..\dist\installer
OutputBaseFilename=PPGFacade-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=classic
WizardImageFile=assets\wizard.bmp
WizardImageStretch=no
ShowLanguageDialog=no
LanguageDetectionMethod=none
CloseApplications=yes
RestartApplications=no
UninstallDisplayName={#MyAppName} {#MyAppVersion}
UninstallDisplayIcon={app}\{#MyAppExeName}
Uninstallable=yes
CreateUninstallRegKey=yes
VersionInfoVersion=0.1.0.2
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} Setup
VersionInfoCompany={#MyAppPublisher}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\dist\ppgModCompiler\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; DestName: "README.md"; Flags: ignoreversion
Source: "..\dist\ppgModCompiler\runtime\version.dll"; DestDir: "{code:GetGameFolder}"; Flags: ignoreversion; Check: CanReplaceProxy
Source: "..\dist\ppgModCompiler\runtime\version_orig.dll"; DestDir: "{code:GetGameFolder}"; Flags: onlyifdoesntexist ignoreversion

[InstallDelete]
Type: filesandordirs; Name: "{app}\worker"
Type: filesandordirs; Name: "{app}\logs"
Type: filesandordirs; Name: "{app}\work"
Type: filesandordirs; Name: "{app}\runtime"
Type: filesandordirs; Name: "{app}\cache"
Type: filesandordirs; Name: "{app}\devkit"

[Run]
Filename: "{code:GetGameFolder}\People Playground.exe"; WorkingDir: "{code:GetGameFolder}"; Description: "Launch People Playground"; Flags: postinstall nowait skipifsilent

[Code]
var
  GameFolder: string;

function GetGameFolder(Param: String): String;
begin
  Result := GameFolder;
end;

function IsOurProxy(const Path: String): Boolean;
var
  Data: AnsiString;
begin
  Result := False;
  if not FileExists(Path) then exit;
  try
    if not LoadStringFromFile(Path, Data) then exit;
    Result := (Pos('PPGFacade.NativeProxy.v1', Data) > 0) or
      ((Pos('PPGNativeBootstrap.dll', Data) > 0) and (Pos('Doorstop.Entrypoint.Start', Data) > 0));
  except
    Result := False;
  end;
end;

function CanReplaceProxy(): Boolean;
begin
  Result := (not FileExists(GameFolder + '\version.dll')) or IsOurProxy(GameFolder + '\version.dll');
end;

function InitializeSetup(): Boolean;
var
  SteamPath: string;
  Candidate: string;
  GameOverride: string;
begin
  GameFolder := '';

  GameOverride := ExpandConstant('{param:GAMEFOLDER|}');
  if GameOverride <> '' then
  begin
    if FileExists(AddBackslash(GameOverride) + 'People Playground.exe') then
      GameFolder := GameOverride;
  end;

  if (GameOverride = '') and RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', SteamPath) then
  begin
    StringChangeEx(SteamPath, '/', '\', True);
    Candidate := AddBackslash(SteamPath) + 'steamapps\common\People Playground';
    if FileExists(Candidate + '\People Playground.exe') then
      GameFolder := Candidate;
  end;

  if (GameFolder = '') and (GameOverride = '') then
  begin
    Candidate := ExpandConstant('{pf32}\Steam\steamapps\common\People Playground');
    if FileExists(Candidate + '\People Playground.exe') then
      GameFolder := Candidate;
  end;

  if GameFolder = '' then
  begin
    MsgBox('People Playground was not found in the default Steam library.' + #13#10 +
      'Locate the game folder containing People Playground.exe, then run Setup from there or install Steam first.',
      mbError, MB_OK);
    Result := False;
    exit;
  end;

  if FileExists(GameFolder + '\version.dll') and not IsOurProxy(GameFolder + '\version.dll') then
  begin
    MsgBox('The game folder already contains a version.dll that was not installed by PPGFacade:' + #13#10 +
      GameFolder + '\version.dll' + #13#10#13#10 +
      'It was not modified. Remove or restore that file before installing PPGFacade.',
      mbError, MB_OK);
    Result := False;
    exit;
  end;

  Result := True;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  GamePath: string;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    GamePath := ExtractFileDir(WizardForm.DirEdit.Text);
    if not FileExists(GamePath + '\People Playground.exe') then
    begin
      MsgBox('Choose a destination directly inside the People Playground folder (for example ...\People Playground\ppgModCompiler).',
        mbError, MB_OK);
      Result := False;
    end;
  end;
end;
