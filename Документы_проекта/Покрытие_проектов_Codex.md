# Что Codex может подготовить в ЛОПАТЕ

**0.11.4-beta · 22.12.2026.** Проверенный [агент](../Инструменты/CodexPlugin/confirmed.json) предоставляет 14 инструментов и 21 тип проекта. Девять типов сохраняются в файл, двенадцать дают запись в библиотеке, включая пресет мастерской звука. В каталоге 345 тегов, ведущих к 52 разным целям. Несколько тегов могут открывать один раздел.

## Как подготовить правку видео

1. На странице «Начало работы» откройте «Подключить агента». Убедитесь с помощью `lopata_info`, что подключена нужная сборка. Если в `project_scenarios` нет `video_repair`, проверьте версию плагина и повторно подключите его.
2. Запросите `project_instructions` для `video_repair`. В `project_create` передайте название `title` и описание одной правки `prompt`. Например, «Сделай куртку синей, сохрани цвет мяча и рук». Предусмотрены также `method` (`model`, `detail` или `surface`), `lite`, `controlNet`, `expression` и `seed`. Сохранение мимики требует `detail`.
3. Откройте возвращённый файл `.lopataVRP` через **Создание → Видео → ИИ-редактирование видео → Продолжить существующий**. Импортируйте ролик, выберите отрезок, разметьте цель и при необходимости защитите соседние детали. Вариант создаётся в ЛОПАТЕ. Передать файл через поле `source` нельзя.

Для H3 доступны восемь сочетаний подготовки основной и облегчённой модели с ControlNet и поддержкой мимики. Подготовка компонентов требует подтверждения в приложении. [Как работать с результатом](РУКОВОДСТВО.md#ии-редактирование-видео) · [Проверка поставки](Проверка_ИИ-редактирования_видео_2026-12-21.md#проверка-опубликованного-патча)

## Как читать таблицы

`lopata_info` сообщает возможности подключённой сборки. `project_scenarios` перечисляет доступные для записи проекты. Перед созданием Codex запрашивает `project_instructions` и получает инструкцию, поля `dataSchema`, путь в интерфейсе `openIn`, теги `mechanics` и варианты подготовки `modelOperations`. Тег показывает назначение пункта меню. Право записать конкретную настройку определяется схемой проекта и проверками при сохранении.

Для 20 типов в сборке 0.10.126-dev от 20.12.2026 на стенде UPDATE_STAND выполнена цепочка `project_scenarios → project_instructions → project_create`. Сверены идентификатор, название, источник `external_agent`, путь в интерфейсе и сохранённые данные. Для каждого типа дважды проверен отказ — с неизвестным полем и с числом вместо строки названия. Запись через обработчик агента и чтение штатными средствами проверяют формат данных. Открытие всех окон вручную в установленном Codex эта проверка не подтверждает.

## Проекты и результаты чтения

В колонке «Что доступно» перечислены группы параметров. В колонке «Что проверено» указаны фактические проверки сохранённых значений. Для нового типа `video_repair` отдельно проверены создание файла, повторное открытие и отказ при передаче пути к исходнику.

| Тип, результат и путь в русском интерфейсе | Что доступно для подготовки | Что проверено после сохранения |
|---|---|---|
| `video_generation` · `.lopataAIVid`<br>Создание › Видео › Видеомастерская › Открыть… | Замысел, перевод, форма повествования, развитие, планы референсов, персонажи, сцены и кадры, H3 и Deno. | Русский замысел, английский перевод и `imagery`. Отдельно проверены H3 и параметры Deno. |
| `literary` · Библиотека<br>Создание › Литература › Литературная работа › Выбрать проект | Замысел, жанр, автор и язык. Название служит именем папки. | Через индекс найдена папка проекта. Прочитаны название, замысел, жанр и автор. |
| `music` · Библиотека<br>Создание › Аудио › Музыкальный сценарий › Управление проектами | Текст, артист, комментарий, музыкальная модель, длительность, выбор персонажей, параметры Flash и гибридного режима. | Текст, артист и длительность 60 секунд. Ограничения моделей сверены в схеме отдельно. |
| `song_clip` · Библиотека<br>Создание › Видео › Песня → клип › Проекты… | Пожелания, текст и синхронизация, персонажи, [новая режиссура](РУКОВОДСТВО.md#новая-режиссура) и карточки персонажей, сценарист, вариант генерации, параметры pi-H3, Deno и ULTRA, заставка. Аудио добавляет пользователь. | Проверены сохранение обычного проекта, автоматической режиссуры и режима с выбранным сценаристом. Проверены также LRC, заставка, профили ULTRA, липсинк и ускорение. |
| `shorts` · Библиотека<br>Создание › Видео › Шортсы › Проекты… | Описание или режим «Из песни», секунды, затухание, параметры Deno, персонажи. Выбор аудио и отрывка в программе. | Описание, 12 секунд. Дополнительно проверены поле длительности в окне и сохранение затухания при выборе режима песни без текста. |
| `visual_scenario` · Библиотека<br>Создание › Изображения › Пошаговый визуальный сценарий › Проекты… | Готовый запрос и выбранные изображения персонажей. | Текст в поле запроса и в списке строк ручного режима. |
| `game_sounds` · Библиотека<br>Создание › Аудио › Игровые звуки › Проекты | Описание звука и зацикливание. | Описание и признак повтора. |
| `sound_workshop` · Именованный пресет<br>Обработка / утилиты › Работа со звуком › Мастерская звука › Мои голоса | Цепочка эффектов, значения, скорость, ноты, ритм, отключение и закрепление. Запись, микшер и кривые затухания остаются в программе. | Пресет с изменением высоты на 1,005 полутона. Отдельно проверены ритм, ноты, порядок, отключение и защита существующего имени. |
| `throwing_games` · Библиотека, `.LOPATAGUN`<br>Создание › Создание игр › Создание лопатомёта › Продолжить начатый проект | Снаряд, метатель, круглая мишень, детали, громкость и эпоха музыки, рецепты звуков. Для библиотеки результатом служит идентификатор проекта. | Сила броска 30 кгс и громкость 35 %. Запуск игры и экспорт не выполнялись. |
| `speech_assets` · Библиотека<br>Обработка / утилиты › Работа со звуком › Создание ассетов › Проекты | Реплики в порядке ввода. Озвучивание запускается отдельно. | Прочитаны две строки в исходном порядке. |
| `onec` · Библиотека<br>Создание › Vibe Coding › 1С › Проекты › Открыть проект | Формулировка задачи и код как прикреплённый материал. | Задача и идентификатор активного материала в списке открытых файлов. Код не исполнялся. |
| `character_knowledge` · Библиотека<br>Обработка / утилиты › Базы знаний › Подготовка знаний для rag / LoRA › База | Пары «вход — ответ» с типами из справочника базы. | База открыта по идентификатору, исходная пара совпала. |
| `neuro_constructor` · Библиотека<br>Эксперименты › Тесты › Нейроконструктор › Про › Открыть проект | Пара или тройка, число циклов и попыток. | Тройка, два цикла, три попытки. |
| `office_editor` · `.LOPATAdoxAI`<br>Обработка / утилиты › Работа с текстом › Редактор › Открыть… | Простой текст в редактируемом документе. | Проверены манифест и текст документа на текстовом листе книги. |
| `vector_editor` · `.lopataSVG`<br>Обработка / утилиты › Изображения › SVG-просмотрщик и редактор › Открыть файлы | Самодостаточное статическое изображение SVG. | SVG первого листа сравнен с исходным текстом. |
| `image_layers` · `.lopataIMGp`<br>Анализ › Изображения › Разбор изображения на слои › Открыть… | Исходное изображение PNG, JPEG или WebP в `imageBase64`. | Исходный PNG извлечён из проекта и сравнён по байтам. |
| `animated_assets` · `.lopatazipP`<br>Создание › Изображения › Мастерская анимированных ассетов › Проекты › Открыть проект | Описание, необязательный образ или персонаж, реакции, длительность, движение и позы. | Описание, имя и длительность реакции 3 секунды. |
| `video_editor` · `.lopataVideo`<br>Обработка / утилиты › Работа с видео › Видеоредактор › Открыть проект | Размер, частота кадров, интервалы диктора, заготовки для частиц, переходов и прозрачного видео. | Проект загружен, проверены текст и границы реплики от 1 до 3 секунд. |
| `video_repair` · `.lopataVRP`<br>Создание › Видео › ИИ-редактирование видео › Продолжить существующий | Название, описание одной правки, метод, облегчённая модель, ControlNet, мимика и начальное число | [Чтение проекта и слоя до и после сохранения](../Исходники/AIHub.Tests/ExternalAgentProjectCoverageTests.cs). Импорт и разметка остаются за пользователем. |
| `video_upscale` · `.lopataUpscale`<br>Обработка / утилиты › Работа с видео › Апскейл видео › Открыть проект… | Размер, режим ручного масштабирования, Deno или Kandinsky. В ручном режиме можно задать алгоритм. | Название и размер первого шага 1280 × 720. Отдельно проверены Deno и отказ при недопустимом размере. |
| `video_converter` · `.lopata-converter.json`<br>Обработка / утилиты › Работа с видео › Конвертер видео › Дополнительные параметры › Открыть подготовленную очередь… | Разрешённые пути и параметры очереди конвертации. Удаление оригиналов недоступно. | Тем же форматом чтения, что в окне конвертера, проверены AVC, MKV, уменьшение на 25 % и отсутствие запущенного задания. |

## Что исправлено

- **Шортсы.** Список показывает сохранённые 12 или 75 секунд между стандартными вариантами. Проверен и предел 179 секунд без повтора пункта. Доступно затухание `fadeEnding`. Для `fromSong=true` запрос можно опустить, для описания он обязателен. Бережная синхронизация губ в режиме песни задаётся самой программой.
- **Схемы.** Уточнены ограничения названий, состава нейросети, типов знаний, реплик, параметров игры, движения и длительности анимации, размеров видео, времени диктора и параметров конвертера. Сохранена совместимость конвертера с допустимыми числовыми кодами старых клиентов. Ошибочные размеры апскейла отклоняются до выделения рабочего каталога.
- **Лопатомёт.** Варианты подготовки поступают из штатного списка программы. Для двух моделей Qwen Image, SAM, JoyType, рельефа и музыки проверено состояние пустого хранилища без скачивания. Отдельно проверен конфликт двух разных действий. При занятой очереди второй запрос получает `busy`, первый остаётся проверкой. Генерация, удаление моделей и экспорт игры не входят в эти действия.

## Механики в разделах с проектами

У 21 раздела с проектами 218 тегов. Для каждого тега в средней колонке можно сохранить хотя бы часть соответствующих настроек из первой таблицы. Правая колонка показывает возможности без отдельного поля проекта. Часть из них выполняется автоматически, часть доступна в окне или через другой инструмент. Например, `workshop_mix` включает огибающую громкости слоя, а пресет содержит только цепочку эффектов.

| Цель | Есть связанные параметры черновика | Вне полей черновика |
|---|---|---|
| `video_generation` · 16 | `video_generation`, `video_reference_descriptions`, `video_concept`, `video_development`, `video_reference_prompts`, `video_storyboard`, `video_generator_plan`, `video_generation_deno`, `video_generation_deno_turbo` | `video_generation_auto_continue`, `video_failure_report`, `video_concept_ai`, `video_world`, `video_assistant_warmup`, `video_preparation_export`, `video_h3_preparation` |
| `literary` · 11 | `idea` | `advisor`, `writer`, `retelling`, `rag`, `jelly`, `anchors`, `route`, `import`, `export`, `calibration` |
| `music` · 50 | `music_projects`, `music_preparation`, `music_duration`, `music_metadata`, `music_models`, `music_expert`, `music_flash`, `music_hybrid`, `music_flash_preview`, `music_studio`, `music_diffrhythm`, `music_heartmula`, `music_performers`, `music_wishes` | `music_ace_ideas`, `music_ace_retake`, `music_score_plans`, `music_score_editor`, `music_score_sections`, `music_midi`, `music_melody`, `music_poetry`, `music_poetry_sessions`, `music_poetry_assembly`, `music_generation`, `music_resing`, `music_poetry_reasoning`, `music_lyrics_sync`, `music_poetry_search`, `music_formats`, `music_stems`, `music_audio_cover`, `music_audio_references`, `music_audio_processing`, `music_cover`, `music_history`, `music_examples`, `music_presets`, `music_tuning`, `music_flash_sound`, `music_model_switch`, `music_model_remove`, `music_bf16`, `music_text_tools`, `music_rhyme`, `music_rhyme_creative`, `music_player`, `music_status`, `music_lyrics_library`, `music_lora` |
| `song_clip` · 23 | `song_clip`, `song_clip_direction`, `pi_h3_dwd`, `song_clip_deno`, `song_clip_ultra`, `song_clip_deno_turbo`, `song_clip_lip_sync`, `song_clip_intro`, `song_clip_scene_turbo`, `song_clip_screenwriter`, `deno_quality`, `deno_motion`, `deno_dense_finish`, `deno_light_detail`, `deno_background` | `song_clip_ultra_time`, `song_clip_screenwriter_markdown`, `song_clip_scene_timing`, `song_clip_scene_merge`, `song_clip_live_preview`, `song_clip_generation_settings`, `video_external_song`, `song_clip_kandinsky_export` |
| `shorts` · 5 | `shorts`, `shorts_deno`, `shorts_deno_turbo` | `shorts_song_lip_sync`, `shorts_live_preview` |
| `visual_scenario` · 3 | `visual_scenario`, `visual_scenario_references` | `visual_sensenova_solo` |
| `game_sounds` · 4 | `game_sounds`, `game_sound_projects` | `game_sound_layers`, `game_sound_export` |
| `sound_workshop` · 6 | `sound_workshop`, `workshop_notes`, `workshop_character`, `workshop_rhythm`, `workshop_repair` | `workshop_mix` |
| `throwing_games` · 32 | `throwing_games`, `throwing_games_projectile`, `throwing_games_launcher`, `throwing_games_round_target`, `throwing_games_parts`, `throwing_games_audio` | `throwing_games_world_setup`, `throwing_games_world_expansion`, `throwing_games_perspective`, `throwing_games_refine`, `throwing_games_terrain`, `throwing_games_collision`, `throwing_games_side_plane_suggestion`, `throwing_games_side_assembly`, `throwing_games_side_repair`, `throwing_games_side_placement`, `throwing_games_side_floor_edges`, `throwing_games_object_zones`, `throwing_games_cannon`, `throwing_games_integrated_stand`, `throwing_games_camera`, `throwing_games_start_screen`, `throwing_games_export`, `throwing_games_play`, `throwing_games_example`, `throwing_games_calibration`, `throwing_games_calibration_gravity`, `throwing_games_calibration_shot`, `throwing_games_directed_shot`, `throwing_games_target_shot`, `throwing_games_expansion_wishes`, `throwing_games_layout_history` |
| `speech_assets` · 1 | `speech_assets` | — |
| `onec` · 3 | `onec_assistance`, `onec_projects` | `onec_checks` |
| `character_knowledge` · 2 | `character_knowledge` | `character_behavior_rules` |
| `neuro_constructor` · 2 | `neuro_constructor` | `neuro_auto_build` |
| `office_editor` · 14 | `office_editor`, `office_editor_project` | `office_editor_capture`, `office_project_sheets`, `office_project_journals`, `office_workbook_formulas`, `office_book_editing`, `office_slide_editing`, `office_paragraph_translation`, `office_special_characters`, `office_symbol_suggestions`, `office_editor_web_search`, `office_selection_actions`, `office_document_summary` |
| `vector_editor` · 4 | `svg_editor`, `svg_project` | `svg_viewer`, `svg_plasticity` |
| `image_layers` · 7 | `image_layers` | `image_layer_contours`, `image_layer_history`, `image_layer_text`, `image_layer_lasso`, `image_layer_review`, `image_layer_background` |
| `animated_assets` · 5 | `animated_assets`, `animation_story`, `animation_pack` | `animation_quick`, `animation_auto_pack` |
| `video_editor` · 17 | `video_editor`, `video_narration`, `video_project_archive`, `video_effekseer`, `video_gl_transitions`, `video_motion_smoothing`, `video_wan_alpha` | `video_subtitles`, `video_svg`, `video_linked_selection`, `video_audio_stretch`, `video_waveform`, `video_expanded_preview`, `video_background_music`, `video_narrator_models`, `video_timeline_tools`, `video_overlays` |
| `video_repair` · 5 | `video_repair`, `video_repair_surface` | `video_repair_track`, `video_repair_variants`, `video_repair_layers` |
| `video_upscale` · 5 | `video_upscale`, `video_upscale_chain`, `video_upscale_deno`, `video_upscale_kandinsky` | `video_upscale_preview` |
| `video_converter` · 3 | `video_converter`, `video_compression`, `video_resolution` | — |

## Остальные цели каталога

Для 31 цели со 127 тегами `project_create` не предлагает отдельный формат. В Codex они видны через `lopata_info.mechanics`. Материалы по ссылкам обслуживают команды `media_link_inspect`, `media_link_status`, `media_link_start` и `media_link_control`. Тег `codex_plugin_update` ведёт в окно подключения. Он не разрешает агенту менять плагины клиента.

| Раздел программы и цель | Теги без отдельного типа записи |
|---|---|
| Конструктор персонажей · `character_library` | `character_library` |
| Коллажи · `collage` | `collage`, `collage_character_card` |
| Обработка / утилиты · `processing_utilities` | `component_audit`, `local_storage`, `pc_inspector`, `header_resources`, `audio_convert`, `audio_shell`, `background_pause`, `emergency_stop`, `voice_notifications`, `scenario_favorites` |
| NabyScape — LOPATA Edition (Остров) · `nabyscape_island` | `island_model_tasks`, `island_core_chat`, `island_player_voice` |
| Визуальный конструктор с Gemma · `visual_constructor` | `visual_constructor`, `wpf_project`, `build_exe`, `constructor_forms`, `constructor_transitions`, `constructor_actions`, `constructor_gemma`, `constructor_research`, `constructor_preview_scale` |
| Живая аркада · `living_arcade` | `living_arcade`, `living_arcade_levels`, `living_arcade_saves`, `living_arcade_audio`, `living_arcade_art`, `living_arcade_scenery`, `living_arcade_perspective`, `living_arcade_mechanics`, `living_arcade_gamedojo` |
| Подключить агента · `external_agents` | `external_agents`, `codex_plugin_update`, `external_agent_activity` |
| Голосовой ввод · `voice_input` | `voice_input` |
| Создание · `creation` | `engine_sets` |
| Редактор · `office_reader` | `office_reader`, `office_reader_ai`, `office_reader_speech`, `office_reader_translation` |
| Текст в книгу · `text_to_book` | `text_to_book`, `book_merge`, `book_shell`, `book_view`, `book_editor`, `book_smart`, `book_logs` |
| Скачать по ссылке · `material_links` | `material_links`, `material_links_audio`, `material_links_subtitles` |
| Если накипело · `let_it_out` | `let_it_out`, `let_it_out_memory`, `let_it_out_tree`, `let_it_out_speech`, `let_it_out_attachments`, `let_it_out_audio`, `let_it_out_recall`, `let_it_out_export` |
| Создание простого клипа · `music_video` | `lyric_video`, `matrix_rain`, `video_rain_text` |
| Живой простой диктор · `photo_narrator` | `photo_narrator` |
| Обучение музыкальной LoRA · `music_lora_training` | `music_lora_training` |
| Анализ изображений · `image_analysis` | `image_description`, `batch_description`, `speech` |
| Песочница · `uncertainty` | `research`, `tools`, `executor` |
| Литература · `creation_literature` | `literature` |
| Изображения · `analysis_images` | `images` |
| Эксперименты · `experiments` | `experiments` |
| Расчет месячных расходов. · `finance` | `finance`, `budget`, `expenses`, `income`, `external_coverage`, `financial_behavior`, `savings_discussion` |
| Захват экрана · `screen_capture` | `screenshot`, `screen_capture`, `gif_capture`, `video_capture` |
| Генерация векторной графики · `vector_generation` | `vector_graphics`, `svg_generation` |
| Простая генерация · `image_generation` | `image_generation`, `image_variation`, `minimax_h3_image`, `image_generation_warmup`, `generation_model_remove`, `generation_history`, `image_autosave`, `generation_model_switch`, `prompt_spelling`, `prompt_assistant`, `image_reference`, `image_metadata` |
| Профессиональный генератор · `professional_image` | `professional_image`, `professional_image_edit`, `professional_image_locks`, `professional_image_variants`, `professional_image_models`, `professional_image_selection`, `professional_image_canvas_mouse`, `professional_image_expand`, `professional_image_tasks`, `professional_image_objects`, `professional_image_layers`, `professional_image_tools`, `professional_image_palette`, `professional_image_text` |
| Изображения · `utilities_images` | `image_resize` |
| Обработка изображений · `image_utility` | `image_upscale`, `image_convert`, `image_batch`, `image_shell`, `image_upscale_kandinsky` |
| Публикатор разработчика GitHub → ВК · `github_vk_publisher` | `github_releases`, `vk_publishing`, `publishing_queue` |
| Подготовка базы знаний · `rag_book_preparation` | `rag_books`, `rag_lexicon`, `stress_tables` |
| Метаданные файлов · `file_metadata` | `file_metadata` |

## Проверки и ограничения

В [проверке 0.11.4-beta](Релизы/Проверка_0.11.4-beta.md) для `song_clip` агент сохранил четыре черновика без запуска генерации. Флаг `newDirection` по умолчанию выключен. Каждому персонажу из базы можно передать по одной карточке в массиве `characterDirections`. Проверили сохранение одного героя с пятью ракурсами. Результат анализа картинки через поля черновика задать нельзя. Операция `filmier` подготавливает модель для замысла клипа.

Контрольная группа 20.12.2026 на изолированной сборке 0.10.126-dev завершилась успешно, **83 из 83**, без пропусков. В неё входят проверки контрактов, сохранения и чтения, открытия меню на русском и английском языках, управления подготовкой и связанные проверки шортсов. Сетевые загрузки, генерацию, обработку пользовательских материалов и проверку каждого сочетания параметров эта группа не выполняет.

- В [тестах проектов](../Исходники/AIHub.Tests/ExternalAgentProjectCoverageTests.cs) новый сценарий автоматически попадает в перечень проверок. Если для него нет тестового черновика или средства чтения, проверка завершится ошибкой.
- В [тестах требований игры](../Исходники/AIHub.Tests/ExternalAgentGameRequirementsTests.cs) перечень сравнивается с [окном подготовки](../Исходники/AIHub/Services/ThrowingGames/ThrowingGamePreparation.cs). Шесть вызовов с отключённой загрузкой прошли на пустом стенде. Проверка конфликта выполняется с управляемой задержкой вместо реального скачивания.
- [Каталог тегов](../Исходники/AIHub/Services/ScenarioNavigationCatalog.cs), [реестр проектов](../Исходники/AIHub/Services/ExternalAgents/AgentProjects.cs) и [ограничения](../Исходники/AIHub/Services/ExternalAgents/AgentProjects.Constraints.cs) задают актуальный состав. Эта таблица фиксирует проверенную версию.
- Для повторной проверки сохранения и компонентов нужен отдельный каталог сборки `--artifacts-path` и сборка тестов с `-p:DefineConstants=UPDATE_STAND`. Переменная `LOPATA_UPDATE_STAND_ROOT` должна указывать на новый пустой тестовый профиль. В обычной сборке проверка, пишущая во внутренние библиотеки, исключена.
