#if !defined(ServicePayload) || !defined(DriverSetup) || !defined(SensorLicense) || !defined(OutputDir) || !defined(NumericVersion)
#error CpuSensor payload, official driver, license, output and version are required.
#endif

#define SensorName "LOPATA.CpuSensor"
#define SensorKey "SYSTEM\CurrentControlSet\Services\" + SensorName
#define SensorRoot "{commonpf64}\LOPATA CPU Sensor"

[Setup]
AppId={{0897777E-76FA-4B5D-B1E4-C2B522712A44}
AppName=LOPATA CPU Sensor
AppVersion={#NumericVersion}
AppPublisher=LOPATA
DefaultDirName={#SensorRoot}
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=LOPATA.CpuSensor.Setup
LicenseFile={#SensorLicense}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.CpuDriverFailed=Не удалось установить подписанный драйвер датчика PawnIO.
english.CpuDriverFailed=The signed PawnIO sensor driver could not be installed.
russian.CpuServiceFailed=Не удалось запустить службу датчика температуры ЦП.
english.CpuServiceFailed=The CPU temperature service could not be started.
russian.CpuServiceConflict=Это имя или папка службы уже заняты. Проверьте установленный датчик ЛОПАТЫ.
english.CpuServiceConflict=This service name or directory is already in use. Check the installed LOPATA CPU sensor.

[Files]
Source: "{#ServicePayload}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#DriverSetup}"; DestName: "PawnIO_setup.exe"; Flags: dontcopy
Source: "{#SensorLicense}"; DestName: "LICENSES.txt"; DestDir: "{app}"; Flags: ignoreversion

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
  DriverNeedsRestart: Boolean;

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
  Result := RegQueryStringValue(HKLM64, '{#SensorKey}', 'ImagePath', ImagePath) and
    (CompareText(RemoveQuotes(ImagePath), ExpandConstant('{#SensorRoot}\LOPATA.CpuSensor.exe')) = 0);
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
    Service := OpenService(Manager, '{#SensorName}', QueryStatus);
    if Service = 0 then begin
      Result := (Expected = ServiceStopped) and (DLLGetLastError = ServiceNotFound);
      Exit;
    end;
    try
      for Attempt := 1 to 80 do begin
        if not QueryServiceStatus(Service, Status) then Exit;
        if Status.State = Expected then begin Result := True; Exit; end;
        if (Expected = ServiceRunning) and (Status.State = ServiceStopped) then Exit;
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
  Result := (not WizardSilent) or (ExpandConstant('{param:ACCEPTCPUSENSORLICENSES|0}') = '1');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExistingVersion, Driver: String;
  Version: Int64;
  Code: Integer;
begin
  Result := '';
  if (CompareText(ExpandConstant('{app}'), ExpandConstant('{#SensorRoot}')) <> 0) or
    (RegKeyExists(HKLM64, '{#SensorKey}') and not OwnService()) then begin
    Result := CustomMessage('CpuServiceConflict'); Exit;
  end;
  if not (RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO',
      'DisplayVersion', ExistingVersion) and StrToVersion(ExistingVersion, Version) and
      (ComparePackedVersion(Version, PackVersionComponents(2, 2, 0, 0)) >= 0)) then begin
    ExtractTemporaryFile('PawnIO_setup.exe');
    Driver := ExpandConstant('{tmp}\PawnIO_setup.exe');
    if (CompareText(GetSHA256OfFile(Driver), '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032') <> 0) or
      (not Exec(Driver, '-install -silent', '', SW_HIDE, ewWaitUntilTerminated, Code)) or
      ((Code <> 0) and (Code <> 3010)) then begin
      Result := CustomMessage('CpuDriverFailed'); Exit;
    end;
    DriverNeedsRestart := Code = 3010;
  end;
  if OwnService() then begin
    ServiceCommand('stop {#SensorName}');
    if not WaitForState(ServiceStopped) then Result := CustomMessage('CpuServiceFailed');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Action: String;
  Code: Integer;
begin
  if CurStep <> ssPostInstall then Exit;
  if OwnService() then Action := 'config' else Action := 'create';
  Code := ServiceCommand(Action + ' {#SensorName} binPath= "\"' +
    ExpandConstant('{app}\LOPATA.CpuSensor.exe') + '\"" start= auto DisplayName= "LOPATA CPU Sensor"');
  if Code <> 0 then RaiseException(CustomMessage('CpuServiceFailed'));
  if not DriverNeedsRestart then begin
    ServiceCommand('start {#SensorName}');
    if not WaitForState(ServiceRunning) then
      RaiseException(CustomMessage('CpuServiceFailed'));
  end;
end;

function NeedRestart(): Boolean;
begin
  Result := DriverNeedsRestart;
end;

function InitializeUninstall(): Boolean;
begin
  Result := True;
  if OwnService() then begin
    ServiceCommand('stop {#SensorName}');
    Result := WaitForState(ServiceStopped) and (ServiceCommand('delete {#SensorName}') = 0);
    if not Result then MsgBox(CustomMessage('CpuServiceFailed'), mbError, MB_OK);
  end;
end;
