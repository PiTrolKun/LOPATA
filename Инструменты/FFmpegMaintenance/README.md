# FFmpeg 8.1.4 в ЛОПАТЕ

Поставка использует четыре отдельных комплекта Windows x64. FFmpeg загружается из подписанного [архива выпуска 8.1.4](https://ffmpeg.org/releases/ffmpeg-8.1.4.tar.xz). Точные версии зависимостей, хеши, аргументы configure и музыкальная поправка FFmetadata находятся в `ffmpeg-8.1.4-corresponding-source.zip`, который входит в файловый выпуск.

| Каталог в установке | Каталог входных файлов для сборки ЛОПАТЫ |
| --- | --- |
| `CaptureRuntime` | `Runtime/Capture/FFmpeg-8.1.4/bundle` |
| `VideoEditorRuntime` | `Runtime/VideoEditor/ffmpeg-8.1.4-editor-1` |
| `MusicAudioRuntime` | `Runtime/MusicAudio/FFmpeg-8.1.4/bundle` |
| `VideoUpscaleRuntime` | `Runtime/VideoUpscale/ffmpeg-8.1.4-upscale-1` |
| `ffmpeg-8.1.4-corresponding-source.zip` | `Runtime/MediaSources/ffmpeg-8.1.4-corresponding-source.zip` |

Для сборки приложения восстановите эти каталоги из проверенной поставки с соответствующей версией. Подпись манифеста и SHA-256 файлов проверяет `LOPATA.UpdateTool`. Для монтажа и апскейла файлы дополнительно сверяются в приложении со встроенными списками `video-editor-runtime-files.json` и `VideoUpscale/ffmpeg-files.json`.

Для пересборки FFmpeg распакуйте архив исходников в отдельную папку, подготовьте MSYS2 UCRT64 и соберите закреплённые статические зависимости. В архиве сохранены параметры четырёх сборок, исходные архивы и документация издателей. Для музыкальной сборки сначала примените `recipes/ffmetadata-escape-814.patch` к отдельной копии FFmpeg. В `configuration/` указаны параметры configure каждого комплекта. Подставьте локальные пути к соответствующим префиксам с библиотеками, запустите configure из отдельной рабочей папки, затем `make` и `make install`.

После пересборки сверяйте интерфейсы кодеков, фильтров и форматов, файлы и хеши в комплекте, лицензии и наличие исходников. Скрипты в `CaptureRuntime`, `VideoEditorRuntime`, `MusicAudioRuntime` и `VideoUpscaleRuntime` документируют сборку библиотек и подготовку предыдущих выпусков.
