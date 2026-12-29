#define AppName "Artas"
#ifndef AppVersion
  #error AppVersion must be passed by publish.ps1
#endif
#ifndef SourceRoot
  #define SourceRoot "..\..\artifacts\Artas-Qt\Artas"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\installer"
#endif

[Setup]
AppId={{6D5B61E5-6E13-493B-9D10-A172D2A44101}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Artas
DefaultDirName={%USERPROFILE}\Artas
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
UsePreviousTasks=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=ArtasSetup-{#AppVersion}-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\Artas.exe
Uninstallable=not IsTestInstall
CreateUninstallRegKey=not IsTestInstall
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "startup"; Description: "Запускать Artas при входе в Windows"; GroupDescription: "Запуск"; Flags: unchecked
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Ярлыки"; Flags: unchecked

[Files]
Source: "{#SourceRoot}\*"; Excludes: "\data\*,\.artas-test-*\*,\.artas-import-*\*,\engine\models\*,\models\*,*.gguf,*.log,artas_config.json"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[INI]
Filename: "{app}\Artas.install.ini"; Section: "Setup"; Key: "Version"; String: "{#AppVersion}"; Flags: uninsdeleteentry uninsdeletesectionifempty

[Icons]
Name: "{autoprograms}\Artas"; Filename: "{app}\Artas.exe"; WorkingDir: "{app}"; Check: not IsTestInstall
Name: "{autodesktop}\Artas"; Filename: "{app}\Artas.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Check: not IsTestInstall

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Artas"; ValueData: """{app}\Artas.exe"" --autostart"; Flags: uninsdeletevalue; Tasks: startup; Check: not IsTestInstall
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Artas"; Flags: deletevalue; Tasks: not startup; Check: not IsTestInstall

[Run]
Filename: "{app}\Artas.exe"; WorkingDir: "{app}"; Description: "Запустить Artas"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Artas.exe"; WorkingDir: "{app}"; Flags: nowait skipifnotsilent; Check: RestartRequested

[Code]
function IsTestInstall: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:ARTASTEST|0}') = '1');
end;

function RestartRequested: Boolean;
begin
  Result := ExpandConstant('{param:ARTASRESTART|0}') = '1';
end;

function OpenProcess(Access: Cardinal; Inherit: Boolean; Pid: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Process: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function InitializeSetup: Boolean;
var
  Pid: Integer;
  Process: THandle;
begin
  Result := True;
  Pid := StrToIntDef(ExpandConstant('{param:ARTASWAIT|0}'), 0);
  if Pid <= 0 then Exit;
  Process := OpenProcess($00100000, False, Pid);
  if Process = 0 then Exit;
  try
    Result := WaitForSingleObject(Process, 60000) = 0;
  finally
    CloseHandle(Process);
  end;
end;
