[CustomMessages]
russian.CpuSensorTask=Подключить автоматическое измерение температуры ЦП
english.CpuSensorTask=Set up automatic CPU temperature readings
russian.CpuSensorSkipped=ЛОПАТА установлена. Датчик температуры ЦП можно подключить повторным запуском установки.
english.CpuSensorSkipped=LOPATA is installed. Run setup again to connect the CPU temperature sensor.
russian.CpuSensorRestart=Датчик температуры ЦП подключится после перезапуска Windows.
english.CpuSensorRestart=CPU temperature readings will be available after restarting Windows.

[Tasks]
Name: "cpusensor"; Description: "{cm:CpuSensorTask}"; Flags: unchecked; Check: CpuSensorAvailable
