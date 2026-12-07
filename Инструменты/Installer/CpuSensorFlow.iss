var
  CpuSensorSetupHash: String;

function OpenCpuSetupForReading(Path: String; Access, Share: LongWord; Security: LongWord;
  Creation, Flags: LongWord; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseCpuSetupHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function CpuSensorAvailable(): Boolean;
begin
  Result := (not WizardSilent) and (Length(CpuSensorSetupHash) = 64);
end;

procedure InstallSelectedCpuSensor();
var
  Path, Language: String;
  Handle: THandle;
  Code: Integer;
  Installed: Boolean;
begin
  if not CpuSensorAvailable() or not WizardIsTaskSelected('cpusensor') then Exit;
  Path := ExpandConstant('{app}\Setup\LOPATA.CpuSensor.Setup.exe');
  Language := ActiveLanguage();
  Installed := False;
  { Keep the verified file open with writes and deletion denied through the elevation request. }
  Handle := OpenCpuSetupForReading(Path, $80000000, 1, 0, 3, 0, 0);
  if Handle <> THandle(-1) then begin
    try
      if CompareText(GetSHA256OfFile(Path), CpuSensorSetupHash) = 0 then
        Installed := ShellExec('', Path, '/LANG=' + Language + ' /NORESTART /RESTARTEXITCODE=3010', '',
          SW_SHOWNORMAL, ewWaitUntilTerminated, Code) and ((Code = 0) or (Code = 3010));
    finally
      CloseCpuSetupHandle(Handle);
    end;
  end;
  if not Installed then MsgBox(CustomMessage('CpuSensorSkipped'), mbInformation, MB_OK)
  else if Code = 3010 then MsgBox(CustomMessage('CpuSensorRestart'), mbInformation, MB_OK);
end;
