; OpenBoard Windows installer (Inno Setup 6.3+).
; Build with windows/installer/build.ps1:
;   ./windows/installer/build.ps1 -Version 0.3.0 -Arch x64 -Source dist/OpenBoard-windows-x64

#if Ver < EncodeVer(6,3,0)
  #error "Inno Setup 6.3 or later is required."
#endif

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#ifndef Arch
  #define Arch "x64"
#endif

#ifndef SourceDir
  #error "SourceDir is required (pass /DSourceDir=<published app folder>)."
#endif

#ifndef OutputDir
  #define OutputDir SourcePath + "..\..\dist"
#endif

[Setup]
; Do not change AppId — upgrades rely on it, and x64 and ARM64 share it.
AppId={{8F3C2A6E-5B1D-4C7A-9E2F-6D4B3A1C0E57}
AppName=OpenBoard
AppVersion={#AppVersion}
AppPublisher=OpenBoard
AppPublisherURL=https://github.com/igorsyrbu/openboard
AppSupportURL=https://github.com/igorsyrbu/openboard/issues
AppUpdatesURL=https://github.com/igorsyrbu/openboard/releases
DefaultDirName={autopf}\OpenBoard
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=OpenBoard-{#AppVersion}-windows-{#Arch}-setup
SetupIconFile={#SourcePath}..\src\OpenBoard.App\Assets\OpenBoard.ico
UninstallDisplayIcon={app}\OpenBoard.exe
UninstallDisplayName=OpenBoard
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ChangesEnvironment=yes
CloseApplications=yes
ShowLanguageDialog=auto

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[CustomMessages]
AddToPath=Add the openboard command to PATH (for terminals and AI agents)

[Tasks]
Name: "addtopath"; Description: "{cm:AddToPath}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\OpenBoard"; Filename: "{app}\OpenBoard.exe"
Name: "{autodesktop}\OpenBoard"; Filename: "{app}\OpenBoard.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OpenBoard.exe"; Description: "{cm:LaunchProgram,OpenBoard}"; Flags: nowait postinstall skipifsilent

[Code]
function SameDir(A, B: string): Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(Trim(A)), RemoveBackslashUnlessRoot(Trim(B))) = 0;
end;

procedure AddToPath(Dir: string);
var
  Paths, Remaining, Entry: string;
  P: Integer;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Paths) then
    Paths := '';

  Remaining := Paths;
  while Remaining <> '' do
  begin
    P := Pos(';', Remaining);
    if P > 0 then
    begin
      Entry := Copy(Remaining, 1, P - 1);
      Remaining := Copy(Remaining, P + 1, MaxInt);
    end
    else
    begin
      Entry := Remaining;
      Remaining := '';
    end;
    if (Entry <> '') and SameDir(Entry, Dir) then
      Exit;
  end;

  if Paths = '' then
    Paths := Dir
  else if Copy(Paths, Length(Paths), 1) = ';' then
    Paths := Paths + Dir
  else
    Paths := Paths + ';' + Dir;

  if not RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Paths) then
    Log('Failed to update HKCU\Environment\Path');
end;

procedure RemoveFromPath(Dir: string);
var
  Paths, Remaining, Entry, Updated: string;
  P: Integer;
  Removed: Boolean;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Paths) then
    Exit;

  Remaining := Paths;
  Updated := '';
  Removed := False;
  while Remaining <> '' do
  begin
    P := Pos(';', Remaining);
    if P > 0 then
    begin
      Entry := Copy(Remaining, 1, P - 1);
      Remaining := Copy(Remaining, P + 1, MaxInt);
    end
    else
    begin
      Entry := Remaining;
      Remaining := '';
    end;

    if (Entry = '') then
      Continue;
    if SameDir(Entry, Dir) then
    begin
      Removed := True;
      Continue;
    end;

    if Updated = '' then
      Updated := Entry
    else
      Updated := Updated + ';' + Entry;
  end;

  if Removed then
  begin
    if not RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Updated) then
      Log('Failed to update HKCU\Environment\Path');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    AddToPath(ExpandConstant('{app}\bin'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RemoveFromPath(ExpandConstant('{app}\bin'));
end;
