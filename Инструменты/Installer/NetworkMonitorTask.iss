[CustomMessages]
russian.NetworkMonitorTask=Подключить системный счётчик сети ЛОПАТЫ и «Острова»
english.NetworkMonitorTask=Set up Windows network monitoring for LOPATA and Island
russian.NetworkMonitorSkipped=Счётчик можно подключить из раздела «Диагностика» в настройках ЛОПАТЫ.
english.NetworkMonitorSkipped=You can set up monitoring from Diagnostics in LOPATA settings.

[Tasks]
Name: "networkmonitor"; Description: "{cm:NetworkMonitorTask}"; Flags: unchecked; Check: NetworkMonitorAvailable
