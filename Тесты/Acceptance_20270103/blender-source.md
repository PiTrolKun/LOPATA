# Blender 4.5.18 LTS для Windows x64 · проверка исходников 03.01.2027

Для страницы выпуска подготовлен [открытый перечень файлов](../../Runtime/Character3D/blender-4.5.18-sources.txt). У всех 113 позиций загрузчика Blender найдены доступные архивы нужных версий. В официальной ветке 4.5 отсутствовали девять из них. Их скачали у поставщиков и проверили по контрольным суммам Blender. В перечне также есть исходники десяти пакетов Python из ZIP и пять вспомогательных средств сборки для Windows.

## Что приложить к файловому патчу

1. Разместить файл `blender-4.5.18-sources.txt` среди открытых файлов **того же выпуска**. Рядом с загрузкой патча дать прямые ссылки на [исходники Blender 4.5.18](https://download.blender.org/source/blender-4.5.18.tar.xz) и на приложенный перечень. Указать, что в каталоге `Character3DRuntime` поставляются неизменённый ZIP с лицензиями и исходный сценарий `render.py`. При распространении установщика с тем же Blender приложить те же ссылки.
2. Перед раздачей проверить ссылки без входа в аккаунт и присутствие нужных файлов в самом патче. Если адрес перестал работать, предоставить идентичные исходники с другого доступного сервера и исправить перечень. При сетевой поставке [§6(d) GPLv3](https://www.gnu.org/licenses/gpl-3.0.html#section6) допускает отдельный сервер при равнозначной возможности скачать [соответствующие исходники](https://www.gnu.org/licenses/gpl-3.0.html#section1). Ответственность за доступность сохраняется у распространителя.

Проверка касается источников и конфигурации поставки. Сборку, исполнение Blender, публикацию и проверку уже опубликованного патча в этом протоколе не выполняли.

## Сверка версии

| Что проверили | Результат |
| --- | --- |
| [ZIP](https://download.blender.org/release/Blender4.5/blender-4.5.18-windows-x64.zip) и [официальный SHA-256](https://download.blender.org/release/Blender4.5/blender-4.5.18.sha256) | 398 359 975 байт. SHA-256 локального файла совпадает с опубликованным и с проверкой в MSBuild. `a30713554b8fe83e92114d7792a75cbc5204333b6edd886852c82195572a6c34` |
| [Исходники Blender](https://download.blender.org/source/blender-4.5.18.tar.xz) | 85 119 660 байт. Скачаны полностью. Локальный SHA-256 `856f2895daf1a26777131e7de2885af90d817b376dd2adae1b55d507785fb745`. [Опубликованный MD5](https://download.blender.org/source/blender-4.5.18.tar.xz.md5sum) совпал с `44d15b8645a04456eb10c01bbc0e8585`. |
| [Тег v4.5.18](https://projects.blender.org/api/v1/repos/blender/blender/tags/v4.5.18) | Коммит `4b433dc91dcc616aab70a5845d622a687f7b95fb`. Внутри `blender.exe` найдена строка `4b433dc91dcc`. В исходниках `BKE_blender_version.h` указаны 405, patch 18, release, LTS. В DLL пакета найдены строки Python 3.11.15, FFmpeg 7.1.4 и OpenImageIO 3.0.19.1. |
| [Готовые библиотеки Windows x64](https://projects.blender.org/api/v1/repos/blender/blender/contents/lib/windows_x64?ref=v4.5.18) | Тег указывает на `lib-windows_x64.git` в ревизии [a42b02729a0cd508a52e2d9af5ecd6a7cbdf5e2e](https://projects.blender.org/api/v1/repos/blender/lib-windows_x64/contents?ref=a42b02729a0cd508a52e2d9af5ecd6a7cbdf5e2e). В `lib/` исходного tar.xz есть только `.clang-format`. Сборочные сценарии и исходники зависимостей доступны отдельно от готовых библиотек. |
| [Лицензии](../../Исходники/AIHub/Licenses/texts/character3d-blender-4.5.18.md) | `license/license.md` из ZIP, локальная копия и [публикация Blender](https://raw.githubusercontent.com/blender/blender/v4.5.18/release/license/license.md) совпали с файлом в tar.xz после приведения переводов строк. Сверили также `license/licenses.json` в ZIP и tar.xz. |
| [Сценарий](../../Исходники/AIHub/Services/Character3D/Blender/render.py) | GPL-3.0-or-later, SHA-256 текущего исходника `f2c2e878e31bebbc1287ed6252daf9465c851f4b1873cdbfcb5cb3eb3be5bb6b`. [Правила MSBuild](../../Исходники/AIHub/Services/Character3D/Blender/Character3D.Blender.targets) используют тот же файл при встраивании сценария и копировании в `Character3DRuntime`. |

## Как проверяли зависимости

Архив содержит `source`, `intern`, `extern`, `scripts`, `make.bat`, `CMakeLists.txt`, сценарии для Windows в `build_files/build_environment` и 65 файлов `*.diff` в `patches`. [download.cmake](https://raw.githubusercontent.com/blender/blender/v4.5.18/build_files/build_environment/cmake/download.cmake) и [versions.cmake](https://raw.githubusercontent.com/blender/blender/v4.5.18/build_files/build_environment/cmake/versions.cmake) совпали побайтово с файлами из tar.xz. Для всех вызовов `download_source` подставили переменные из манифеста и сверили имена, ссылки и контрольные суммы с готовым перечнем.

| Группа | Объём и проверка |
| --- | --- |
| [Официальная ветка 4.5](https://projects.blender.org/api/v1/repos/blender/lib-source/contents?ref=blender-v4.5-release) | На момент проверки ревизия `15315f480287ffb8b7de857cadb590680874b5dc`. Из 113 точных имён 104 присутствуют и отвечают HTTP 200 по маршруту `media/branch` с непустым файлом. Для 41 позиции с SHA-256 значение ETag совпало с манифестом. Это проверка метаданных сервера. |
| Пропуски ветки 4.5 | HTTP 404 по девяти нужным именам. Проверены полные архивы от поставщиков для libpng 1.6.58, OpenEXR 3.3.11, OpenImageIO 3.0.19.1, TIFF 4.7.1, Python 3.11.15, OpenJPEG 2.5.4, FFmpeg 7.1.4, libxml2 2.13.9, OpenSSL 3.1.8. Все суммы совпали с манифестом. Адреса приведены в §3.1 перечня. |
| GPL и LGPL по полям манифеста | Кроме FFmpeg, скачали и проверили OpenAL, LAME, FLAC, x264, x265, FFTW, iconv, libsndfile, XZ, GMP, Potrace и FriBidi. Все 13 позиций с этими обозначениями лицензий совпали по контрольным суммам. |
| Python | Из `*.dist-info/METADATA` в ZIP установлены точные версии десяти дополнительных пакетов. Для каждого получены адрес и SHA-256 исходного дистрибутива из PyPI. Все десять ссылок отвечают HTTP 200, совпали размеры. Версии Cython, NumPy и zstandard из `*.egg-info` уже входят в основные 113 позиций. |
| Вспомогательные средства сборки Windows | На все пять адресов из `setup_msys2.cmake` получен HTTP 200. Эти пакеты содержат также готовые инструменты. В перечне отдельно дана ссылка на исходники WinFlexBison. |

Итого полностью скачан и проверен 21 из 113 архивов зависимостей и средств сборки Blender. Для оставшихся 92 проверены имена и доступность по HTTP. Манифест охватывает несколько платформ. Проверка не доказывает побайтовую воспроизводимость официального ZIP и не является независимым юридическим заключением. Технические файлы проверки на момент составления находились в `_tmp/Acceptance_20270103/blender-src-check`. Для распространения они не нужны.
