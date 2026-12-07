var
  NetworkMonitorSetupHash: String;

function NetworkMonitorAvailable(): Boolean;
begin
  Result := (not WizardSilent) and (Length(NetworkMonitorSetupHash) = 64);
end;

procedure InstallSelectedNetworkMonitor();
var
  Path: String;
  Handle: THandle;
  Code: Integer;
  Installed: Boolean;
begin
  if not NetworkMonitorAvailable() or not WizardIsTaskSelected('networkmonitor') then Exit;
  Path := ExpandConstant('{app}\Setup\LOPATA.NetworkMonitor.Setup.exe');
  Installed := False;
  Handle := OpenCpuSetupForReading(Path, $80000000, 1, 0, 3, 0, 0);
  if Handle <> THandle(-1) then begin
    try
      if CompareText(GetSHA256OfFile(Path), NetworkMonitorSetupHash) = 0 then
        Installed := ShellExec('', Path, '/LANG=' + ActiveLanguage() +
          ' /VERYSILENT /SUPPRESSMSGBOXES /NETWORKMONITORCONSENT=1 /NORESTART', '',
          SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
    finally
      CloseCpuSetupHandle(Handle);
    end;
  end;
  if not Installed then MsgBox(CustomMessage('NetworkMonitorSkipped'), mbInformation, MB_OK);
end;
