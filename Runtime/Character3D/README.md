# Комплектный Blender для Windows x64

Для сборки нужна неизменённая официальная поставка [Blender 4.5.18 LTS](https://download.blender.org/release/Blender4.5/blender-4.5.18-windows-x64.zip). Подготовка выполняется один раз на машине разработчика из корня проекта.

- С локальным файлом выполнить `pwsh -File Инструменты/Character3D/prepare-blender.ps1 -Archive <путь_к_ZIP>`.
- Для загрузки с сайта Blender выполнить `pwsh -File Инструменты/Character3D/prepare-blender.ps1 -Download`.

Скрипт сверяет SHA-256 с [контрольными суммами разработчика](https://download.blender.org/release/Blender4.5/blender-4.5.18.sha256) и кладёт архив в эту папку. Git исключает сам архив. Повторный запуск проверяет уже подготовленный файл. Обычная сборка и открытие редактора ничего не скачивают. При отсутствии архива отладочная сборка сохраняет просмотр и правки. Публикация через MSBuild требует точного совпадения контрольной суммы.

В комплект входят файл `Character3DRuntime/blender-4.5.18-windows-x64.zip` и исходный сценарий `Character3DRuntime/render.py`. Папка license внутри ZIP содержит оригинальные лицензии и уведомления. Основная программа исполняет встроенную в сборку копию сценария. Рабочая копия Blender распаковывается локально при первом рендере в собственный каталог компонентов. Программа не использует системную установку или личный профиль Blender.

## Исходники и выпуск файлового патча

Рядом со ссылкой на патч или установщик, который поставляет Blender, разместить прямые ссылки на [официальный исходный код Blender 4.5.18 LTS](https://download.blender.org/source/blender-4.5.18.tar.xz) и на открытый файл [blender-4.5.18-sources.txt](blender-4.5.18-sources.txt) **из того же выпуска**. Приложить сам перечень к выпуску, чтобы его можно было прочесть без установки. В описании указать путь к [исходному сценарию ЛОПАТЫ](../../Исходники/AIHub/Services/Character3D/Blender/render.py) в комплекте — `Character3DRuntime/render.py`. При замене версии Blender обновить перечень.

Перечень содержит адреса и контрольные суммы всех позиций из [загрузчика Blender](https://raw.githubusercontent.com/blender/blender/v4.5.18/build_files/build_environment/cmake/download.cmake) и [манифеста версий](https://raw.githubusercontent.com/blender/blender/v4.5.18/build_files/build_environment/cmake/versions.cmake), дополнительных исходных пакетов Python и средств сборки для Windows. Из 113 архивов 9 отсутствуют в [ветке Blender 4.5](https://projects.blender.org/api/v1/repos/blender/lib-source/contents?ref=blender-v4.5-release). В п. 3.1 даны проверенные ссылки разработчиков на нужные версии. Сценарии сборки и исправления для библиотек входят в исходный архив Blender. [Готовые библиотеки Windows x64](https://projects.blender.org/api/v1/repos/blender/blender/contents/lib/windows_x64?ref=v4.5.18) привязаны к тегу выпуска.

Перед публикацией повторно проверить доступность файлов по внешним ссылкам, [лицензии в комплекте](../../Исходники/AIHub/Licenses/texts/character3d-blender-4.5.18.md) и фактическое наличие ZIP и сценария в обновлении. Поддерживать бесплатный доступ к [соответствующим исходникам](https://www.gnu.org/licenses/gpl-3.0.html#section1) по [GPLv3 §6(d)](https://www.gnu.org/licenses/gpl-3.0.html#section6). Если поставщик убрал файл, восстановить доступ к этой же версии и обновить ссылки. [Протокол проверки 03.01.2027](../../Тесты/Acceptance_20270103/blender-source.md).
