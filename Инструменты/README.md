# Инструменты — LOPATA

В этой папке находятся средства проверки, подготовки компонентов, сборки и публикации. Для установки готовой программы используйте [сетевой установщик](https://github.com/PiTrolKun/LOPATA/releases/download/installer/LOPATA_Setup.exe). Для работы с исходниками начните с [инструкции в корне](../README.md) и [версии SDK](../global.json).

## Что выбрать

| Задача | Инструмент |
|---|---|
| Проверить новые ссылки относительно Git | [check-doc-links.py](check-doc-links.py). Проверяет относительные пути, якоря сверяются отдельно |
| Проверить сборку агента и каталог плагина | [Проверка поставки](CodexPlugin/README.md) и [проверка открытого соединения](TestAgentSession/README.md) |
| Проверить набор движков и лицензии | [EngineSets](EngineSets/README.md) |
| Подготовить файловый патч | [build-release-packages.ps1](build-release-packages.ps1) и [порядок выпуска](../Документы_проекта/ОБНОВЛЕНИЯ.md) |
| Проверить пакет перед публикацией | [publish-file-update.ps1](publish-file-update.ps1) без `-Publish`. Публикация выполняется отдельно |
| Освободить место на проверенных стендах | [Очистка стендов](StandCleanup/README.md). Сначала сохраните результаты вне временных папок и проверьте список |
| Найти поставку для обработки файлов | [Книги](BookConverter/README.md), [метаданные](MetadataRuntime/README.md), [захват](CaptureRuntime/README.md), [монтаж](VideoEditorRuntime/README.md), [апскейл](VideoUpscaleRuntime/README.md), [FFmpeg](FFmpegMaintenance/README.md) |
| Найти музыкальные зависимости | [Аудио](MusicAudioRuntime/README.md), [Studio](MusicStudio/README.md), [разделение дорожек](MusicStems/README.md), [ноты](MusicScore/README.md), [LoRA](MusicLora/README.md), [DiffRhythm](MusicDiffRhythm/README.md), [HeartMuLa](MusicHeartMuLa/README.md) |

Сюда не нужно класть пользовательские результаты, модели или backends.

Если инструмент становится зависимостью проекта, его нужно зафиксировать в `Документы_проекта/REESTR.md`.

## Доступные инструменты

### `check-cyrillic-integrity.ps1`

Проверяет текстовые файлы проекта на:

- невалидный UTF-8;
- символ замены `U+FFFD`;
- типичные следы поломанной кириллицы после неправильной перекодировки.

Запуск из корня проекта:

```powershell
pwsh -NoProfile -File .\Инструменты\check-cyrillic-integrity.ps1
```

По умолчанию папка `Backups` не проверяется, чтобы старые копии не мешали текущему результату.

### `build-mini-installer.ps1`

Команда `Собрать_установщик_LOPATA.cmd` из корня запускает через PowerShell 7 сборку сетевого установщика. Нужен компилятор Inno Setup 6. Результат по умолчанию — `Тесты/Установщики/mini/LOPATA_Setup.exe`. Сборка не публикует его на GitHub.

### `build-installer.ps1`

Полная автономная поставка выпускается по отдельной команде либо при переходе поколения. Для обычной производственной сборки скрипт требует `-PreviousManifestPath` и одно из оснований `-ExplicitFullInstaller` или `-GenerationRelease`. Переход на 0.11.0-beta прошёл через файловый патч. [Различия поставок](../Документы_проекта/ОБНОВЛЕНИЯ.md).

## Подготовка отдельных голосовых сред

Эти команды адресованы разработчику. Проверяйте состав текущего сценария и применимость инструкции к своей версии до запуска. Сетевые действия и объём загрузки зависят от выбранного скрипта.

### `setup-espeak-ng-runtime.ps1`

Скачивает официальный MSI eSpeak NG `1.52.0`, проверяет закреплённый SHA-256 и административно распаковывает переносимый runtime без установки системного голоса.

```powershell
pwsh -NoProfile -File .\Инструменты\setup-espeak-ng-runtime.ps1
```

Runtime сохраняется в `Runtime/Voice/eSpeakNG/1.52.0` и копируется в build/publish через проект AIHub, если он подготовлен.

### `setup-rhvoice.ps1`

Скачивает с официальных GitHub releases, проверяет SHA-256 и тихо устанавливает четыре SAPI-профиля:

- `Aleksandr` — русский голос ядра;
- `Slt` — английский голос ядра;
- `Elena` — русский голос исполнителя «Режима неопределённости»;
- `Bdl` — английский голос исполнителя «Режима неопределённости».

```powershell
pwsh -NoProfile -File .\Инструменты\setup-rhvoice.ps1
```

RHVoice является необязательной альтернативой. По умолчанию ядро AI HUB продолжает использовать eSpeak NG. Четыре профиля зарезервированы для указанных ролей; инструменты других сценариев не используют их без прямой просьбы пользователя.

### `setup-qwen-omni-runtime.ps1`

Создаёт отдельную Python 3.12-среду для полного Qwen2.5-Omni Heavy runtime в
`Runtime/Python/qwen3-omni/.venv`, устанавливает согласованные CUDA PyTorch
`2.11.0+cu130`, Torchvision `0.26.0+cu130`, Torchaudio `2.11.0+cu130` и
закреплённые версии библиотек Omni, затем проверяет CUDA и официальные
Omni-классы. Скрипт рассчитан на совместимые Windows/NVIDIA-компьютеры, а не
на конкретную RTX 4090.

```powershell
pwsh -NoProfile -File .\Инструменты\setup-qwen-omni-runtime.ps1
```

При необходимости другой согласованной сборки PyTorch передать официальный
index и три версии через `-TorchIndexUrl`, `-TorchVersion`,
`-TorchVisionVersion` и `-TorchAudioVersion`. Скрипт скачивает крупные
runtime-пакеты и поэтому запускается только отдельно перед реальным Heavy-тестом;
веса модели он не скачивает.

Нормальный текстовый путь Heavy использует официальный Thinker-only. Worker
автоматически выбирает `flash_attention_2`, если совместимый внешний пакет
`flash-attn` уже установлен; в штатной native Windows-среде без него применяется
PyTorch SDPA с доступным CUDA flash backend. Setup-скрипт намеренно не пытается
собирать `flash-attn` без отдельного совместимого Windows toolchain. Для речи
worker временно переключается на полный Omni после явной команды пользователя.
