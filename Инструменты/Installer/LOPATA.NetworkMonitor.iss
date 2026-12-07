#if !defined(ServicePayload) || !defined(OutputDir) || !defined(NumericVersion)
#error ServicePayload, OutputDir and NumericVersion are required.
#endif

#define MonitorName "LOPATA.NetworkMonitor"
#define MonitorKey "SYSTEM\CurrentControlSet\Services\" + MonitorName
#define MonitorRoot "{commonpf64}\LOPATA Network Monitor"

[Setup]
AppId={{FC4D0059-68E4-4BEB-B850-4D05CB972F83}
AppName=LOPATA Network Monitor
AppVersion={#NumericVersion}
AppPublisher=LOPATA
DefaultDirName={#MonitorRoot}
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=LOPATA.NetworkMonitor.Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.MonitorConfirm=Служба Windows измеряет сетевой обмен ЛОПАТЫ и «Острова». Она передаёт программе только значения счётчиков. Установить службу?
english.MonitorConfirm=The Windows service measures LOPATA and Island network traffic and shares only the counters with the app. Install the service?
russian.MonitorFailed=Не удалось запустить или остановить службу сетевого монитора ЛОПАТЫ.
english.MonitorFailed=The LOPATA network monitor service could not be started or stopped.
russian.MonitorConflict=Имя или папка сетевого монитора уже используются.
english.MonitorConflict=The network monitor service name or directory is already in use.

[Files]
Source: "{#ServicePayload}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Code]
const
  ScmConnect = 1;
  QueryStatus = 4;
  ServiceStopped = 1;
  ServiceRunning = 4;
  ServiceNotFound = 1060;

type
  TServiceStatus = record
    ServiceType, State, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint: LongWord;
  end;

var
  PreviouslyInstalled: Boolean;
  Installed: Boolean;

function OpenSCManager(Machine, Database: LongWord; Access: LongWord): THandle;
  external 'OpenSCManagerW@advapi32.dll stdcall';
function OpenService(Manager: THandle; Name: String; Access: LongWord): THandle;
  external 'OpenServiceW@advapi32.dll stdcall';
function CloseServiceHandle(Handle: THandle): Boolean;
  external 'CloseServiceHandle@advapi32.dll stdcall';
function QueryServiceStatus(Service: THandle; var Status: TServiceStatus): Boolean;
  external 'QueryServiceStatus@advapi32.dll stdcall';

function OwnService(): Boolean;
var
  ImagePath: String;
begin
  Result := RegQueryStringValue(HKLM64, '{#MonitorKey}', 'ImagePath', ImagePath) and
    (CompareText(RemoveQuotes(ImagePath), ExpandConstant('{#MonitorRoot}\LOPATA.NetworkMonitor.exe')) = 0);
end;

function WaitForState(Expected: LongWord): Boolean;
var
  Manager, Service: THandle;
  Status: TServiceStatus;
  Attempt: Integer;
begin
  Result := False;
  Manager := OpenSCManager(0, 0, ScmConnect);
  if Manager = 0 then Exit;
  try
    Service := OpenService(Manager, '{#MonitorName}', QueryStatus);
    if Service = 0 then begin
      Result := (Expected = ServiceStopped) and (DLLGetLastError = ServiceNotFound);
      Exit;
    end;
    try
      for Attempt := 1 to 80 do begin
        if not QueryServiceStatus(Service, Status) then Exit;
        if Status.State = Expected then begin Result := True; Exit; end;
        Sleep(125);
      end;
    finally
      CloseServiceHandle(Service);
    end;
  finally
    CloseServiceHandle(Manager);
  end;
end;

function ServiceCommand(Arguments: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\sc.exe'), Arguments, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
end;

function InitializeSetup(): Boolean;
begin
  if WizardSilent then
    Result := ExpandConstant('{param:NETWORKMONITORCONSENT|0}') = '1'
  else
    Result := MsgBox(CustomMessage('MonitorConfirm'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  PreviouslyInstalled := OwnService();
  if (CompareText(ExpandConstant('{app}'), ExpandConstant('{#MonitorRoot}')) <> 0) or
    (RegKeyExists(HKLM64, '{#MonitorKey}') and not PreviouslyInstalled) then begin
    Result := CustomMessage('MonitorConflict'); Exit;
  end;
  if PreviouslyInstalled then begin
    ServiceCommand('stop {#MonitorName}');
    if not WaitForState(ServiceStopped) then Result := CustomMessage('MonitorFailed');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep <> ssPostInstall then Exit;
  if not PreviouslyInstalled then begin
    Code := ServiceCommand('create {#MonitorName} binPath= "\"' +
      ExpandConstant('{app}\LOPATA.NetworkMonitor.exe') + '\"" start= auto DisplayName= "LOPATA Network Monitor"');
    if Code <> 0 then RaiseException(CustomMessage('MonitorFailed'));
  end;
  Code := ServiceCommand('start {#MonitorName}');
  Installed := (Code = 0) and WaitForState(ServiceRunning);
  if not Installed then begin
    if not PreviouslyInstalled and OwnService() then ServiceCommand('delete {#MonitorName}');
    RaiseException(CustomMessage('MonitorFailed'));
  end;
end;

procedure DeinitializeSetup();
begin
  if PreviouslyInstalled and not Installed and OwnService() then ServiceCommand('start {#MonitorName}');
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  if OwnService() then begin
    ServiceCommand('stop {#MonitorName}');
    Result := WaitForState(ServiceStopped) and (ServiceCommand('delete {#MonitorName}') = 0);
    if not Result then MsgBox(CustomMessage('MonitorFailed'), mbError, MB_OK);
  end;
end;
