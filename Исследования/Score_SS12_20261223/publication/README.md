# Исследование сценариста и партитуры на Hugging Face

23 декабря 2026 года · [Публикация](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study) · [Зафиксированная версия](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study/tree/0bfbaad83cbbf702d29b362809f2248120e15415) · [Сверка файлов](receipt.json)

[Русский обзор](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study/blob/main/report.ru.md) · [English report](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study/blob/main/report.en.md) · [Методика и указатель](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study/blob/main/guide.md) · [Проверка данных](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study/blob/main/verify.py)

Три этапа за 21–23 декабря объединены в одном наборе. В него вошли проверка референсов с 16 отрисованными отрывками, анализ монтажной сетки на 16 записях, сравнение способов ведения состояния и контроля действий. Для отрывков опубликованы измерения и наблюдения. В дополнительном протоколе о пяти ракурсах отмечена остановка до нового парного опыта. Качество полного клипа со всеми пятью изменениями остаётся открытым вопросом.

Источники — [референсы](../../Refs_SS12_20261221/README.md), [планирование](../../Score_SS12_20261221/README.md), [пять ракурсов](../../H3_Ракурсы_20261222/protocol.md), [партитура](../README.md). Публичные материалы очищены от локальных ссылок и обозначений личных проектов. Из трёх ранних таблиц исключены тексты и строки песен. Фотографии, сценарии, запросы, медиа, служебные журналы и архивы остались на рабочем компьютере.

Опубликованы 84 файла, включая 12 CSV с 1 043 строками, 22 JSON, прототип журнала и тесты. Единицы наблюдения в таблицах различаются. Все файлы повторно получены без авторизации и сверены побайтно. В просмотрщике проверены 12 таблиц. На локальной копии прошли 24 теста, контроль 83 записей SHA-256 и сверка итогов. Для повторной проверки из корня скачанной публикации выполнить `python -B verify.py`. Достаточно Python 3.11 или новее.

В карточки [WaveCut](https://huggingface.co/LOPATA-AI-Hub/WaveCut-Qwen4-35B-A3B-UD-IQ4_XS-NInfer-all) и [PLE](https://huggingface.co/LOPATA-AI-Hub/WaveCut-Qwen4-35B-A3B-ngram-table-NInfer-all) добавлены ссылки на исследование. Изменены только README.md. Публикация самостоятельная, ТЗ остаются открытыми.

## 23.12.2026 · Тип столбца motion_bits

В [таблице readings](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study/viewer/readings/test) пять признаков движения отображаются строкой, например `11111`. Тип остальных полей сохранён. Все 342 строки сверены с неизменённым CSV, включая 69 последовательностей и 273 пропуска. [Изменение на Hugging Face](https://huggingface.co/datasets/LOPATA-AI-Hub/minimax-h3-screenwriting-study/commit/0bfbaad83cbbf702d29b362809f2248120e15415) затронуло описание набора и контрольную сумму.
