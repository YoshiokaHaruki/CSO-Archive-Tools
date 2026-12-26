<p align="center">
  <img src="src/Csopak.Wpf/Assets/cso-tools.ico" width="96" height="96" alt="CSO Archive Tools">
</p>

# CSO Archive Tools

[English](README.md) · **Русский**<br>
[Быстрый старт](#быстрый-старт) · [Возможности](#возможности) · [Восстановление текстур](#восстановление-текстур) · [Сборка](#сборка-из-исходников) · [Авторы](#авторы-и-лицензия)

**CSO Archive Tools** — приложение для Windows, которое позволяет просматривать архивы **Counter-Strike Online** и подготавливать ресурсы для **GoldSrc и Counter-Strike 1.6**. Можно найти файлы сразу в нескольких PAK и NAR, извлечь модель с текстурами или собрать карту с зависимостями. Программа открывает архивы только для чтения. Все преобразования выполняются над извлечёнными копиями.

**Автор и разработчик** · [Oleg Deynega (YoshiokaHaruki)](https://github.com/YoshiokaHaruki)<br>
**Платформа** · Windows x64 · C# · .NET 8 · WPF/XAML · Python для конвертации IDST v2026

## Быстрый старт

| Сборка | Что запускать | Требования |
| --- | --- | --- |
| Портативная | `CSOArchiveTools.exe` | Среда .NET встроена |
| Обычная | `CSOArchiveTools.exe` вместе с остальными файлами сборки | [.NET 8 Desktop Runtime для Windows x64](https://dotnet.microsoft.com/ru-ru/download/dotnet/8.0) |

Если вы скачали исходники, сначала [соберите приложение](#сборка-из-исходников). Обеим версиям нужна папка с правом записи.

1. Нажмите **Open folder**, чтобы проиндексировать архивы в папке, или **Open archive**, чтобы открыть конкретный PAK или NAR. Если ресурсы модели или карты находятся в разных архивах, откройте общую папку.
2. Перейдите к нужной папке или введите `lightningmelee .mdl` и нажмите **Search**. Поиск учитывает все слова, а `.mdl` задаёт точное расширение файла.
3. Откройте **Settings**, выберите параметры обработки и нажмите **Save**.
4. Извлеките выделенные файлы и папки через **Extract selected**, текущий архив или всю коллекцию. Укажите папку назначения. Программа сохраняет структуру путей и пропускает существующие файлы. Для повторной конвертации выберите пустую папку.
5. Следите за счётчиком и индикатором текущего этапа. В журнале отображаются пропущенные ресурсы, недостающие зависимости и ошибки конвертации. Активную операцию можно остановить.

Архив также можно открыть из PowerShell.

~~~powershell
.\CSOArchiveTools.exe "D:\CSO\Data\cstrike.nar"
~~~

### Когда нужен Python

Для преобразования **IDST v2026 → v10** в обеих сборках нужны [Python 3](https://www.python.org/downloads/windows/), NumPy и свежая версия Pillow с поддержкой BC7. [Скрипт конвертера](tools/mdl2026_to_v10.py) уже встроен в программу. Установите пакеты для интерпретатора, доступного через `python`, `python3` или `py`.

~~~powershell
python -m pip install --upgrade numpy Pillow
~~~

## Возможности

| Раздел | Что умеет программа |
| --- | --- |
| Архивы | Навигация по пути, поиск по всем архивам, сортировка по имени, размеру, способу хранения и дате. Для NAR отображается время записи ресурса, для PAK — время изменения архива. |
| Индексация | Отдельный кеш для PAK и NAR. При повторном индексировании PAK новые ресурсы отмечаются как `NEW`, а файлы с изменённым содержимым — как `EDITED`. |
| Модели | Преобразование поддерживаемых MDL v20/v21 и IDST v2026 в GoldSrc v10, исправление известных дефектов RGB-палитр и восстановление внешних текстур. |
| Геометрия | Разделение крупных моделей v10 на части с лимитом в 2 048 вершин и 2 048 нормалей на часть. Части отображаются вместе. При ошибке проверки сохраняется исходная копия. |
| Материалы | Назначение флага additive текстурам с префиксом `$0a` или `$0b` с сохранением остальных флагов. |
| Спрайты | Конвертация SPR v3 в v2 с общей палитрой для всех кадров, обработкой прозрачности по режиму текстуры и дополнением нечётных размеров. |
| DDS | Экспорт основного уровня в BMP, TGA или оба формата с возможностью сохранить DDS. Поддерживаются BC1–BC5 и BC7, включая BC5U. Отдельный конвертер принимает изображения до 4 096 × 4 096. |
| Карты | Сбор зависимостей BSP из разных архивов, проверка ресурсов, создание `.res` и отдельной папки для каждой карты. Для неполных паков можно выбрать сборку, запрос подтверждения или пропуск. Доступен [список исключений](https://raw.githubusercontent.com/atmega1337/BSPmanager/refs/heads/main/backlistres.txt). |
| Скайбоксы | Изменение ширины и высоты извлечённых TGA из `gfx/env/`. Типичный размер для GoldSrc — 256 × 256. |
| Интеграция с Windows | Автоматическая, светлая и тёмная темы. Добавление PAK и NAR в меню «Открыть с помощью» для текущего пользователя без смены приложения по умолчанию. |

**Ограничения конвертации.** В GoldSrc v10 каждая вершина привязана к одной кости. При переводе из v2026 конвертер выбирает кость с наибольшим весом, поэтому на сгибах возможны отличия в анимации. Число цветов индексированной текстуры также ограничено. Проверьте результат в просмотрщике или игре.

## Восстановление текстур

Включите **Settings → Restore model textures**. Кнопки **Download JSON** и **Update JSON** позволяют загрузить [каталог текстур](https://gist.github.com/YoshiokaHaruki/22b7603c90fa7b6b1a044d48722fd431). Программа сравнивает дату `generated_at` с указанной в приложении онлайн-версией. Можно также положить готовый `model-textures.json` рядом с EXE.

Включите **Automatically export required textures**, чтобы программа сама извлекала нужные ресурсы во время экспорта. Если опция выключена, появится запрос подтверждения. Отдельно включать экспорт DDS в BMP не требуется.

Пример записи внутри объекта `models` в каталоге.

~~~json
{
  "lstrike/common/models/p_lightningmelee_a.mdl": {
    "placeholder": ["#256256lightningmelee_p.bmp"],
    "texture": ["lstrike/common/models/texture/#256256lightningmelee_p.dds"]
  }
}
~~~

В преобразованной модели находится заглушка **4 × 1**. Префикс `#256256` задаёт размер исходного изображения **256 × 256**. Программа извлекает DDS, декодирует её в памяти и встраивает в модель индексы пикселей и RGB-палитру под именем `lightningmelee_p.bmp`. Восстановление из DDS доступно только для моделей из `lstrike/`. Для остальных корневых папок используются BMP.

Если текстура не восстановилась, проверьте наличие исходного архива в индексе, полное имя и размеры изображения. Значение `null` означает, что для этой заглушки в каталоге нет замены. Сам каталог содержит пути к файлам, изображения в него не входят.

### Локальные данные

Рядом с EXE сохраняются настройки `app-settings.json`, индексы `pak-index.db` и `nar-index.db`, а также необязательный каталог `model-textures.json`. При переносе обычной сборки копируйте папку целиком. Очистка временных текстур затрагивает только файлы, которые программа извлекла для восстановления.

## Сборка из исходников

Установите [Git](https://git-scm.com/downloads/win) и [.NET 8 SDK](https://dotnet.microsoft.com/ru-ru/download/dotnet/8.0) для Windows. Выполните команды в PowerShell. Нужен доступ к репозиторию и NuGet. При первой публикации пакеты загрузятся автоматически.

~~~powershell
git clone https://github.com/YoshiokaHaruki/CSO-Archive-Tools.git
cd CSO-Archive-Tools
$project = ".\src\Csopak.Wpf\Csopak.Wpf.csproj"

dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -p:DebugType=None -o .\publish\framework-dependent

dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:DebugType=None -o .\publish\portable
~~~

[Проект WPF](src/Csopak.Wpf/Csopak.Wpf.csproj) использует `net8.0-windows`. Сохраняйте структуру каталогов при сборке. Программа включает конвертер Python, данные исправления палитр и уведомления о сторонних компонентах. Значки EXE, PAK и NAR находятся в [Assets](src/Csopak.Wpf/Assets). За чтение архивов отвечают [Pak](src/Csopak.Wpf/Pak) и [Nar](src/Csopak.Wpf/Nar), за извлечение и обработку — [Services](src/Csopak.Wpf/Services).

## Авторы и лицензия

| Проект и авторы | Использование | Лицензия |
| --- | --- | --- |
| [cso-pak](https://git.sr.ht/~leite/cso-pak) · leite | Чтение PAK и код SnowCipher адаптированы для C# | GPL-3.0 |
| [NARTools / NARToolLib](https://github.com/SmilexGamer/NARTools) · Da_FileServer, 2010 · SmilexGamer | Адаптированы разбор каталога NAR, чтение старых записей и обработка моделей на основе ICE | GPL-3.0-or-later |
| [SharpZipLib 1.4.2](https://github.com/icsharpcode/SharpZipLib) · SharpZipLib contributors | Распаковка каталогов NAR, сжатых BZip2 | MIT |
| [BCnEncoder.Net 2.3.0](https://github.com/Nominom/BCnEncoder.NET) · Nominom | Декодирование блоков DDS в C# | Unlicense |
| [CommunityToolkit.HighPerformance 8.4.0](https://github.com/CommunityToolkit/dotnet) · .NET Foundation | Косвенная зависимость BCnEncoder.Net | MIT |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) · Microsoft | [Значки SVG, лицензия и уведомления](src/Csopak.Wpf/Assets/Fluent) | MIT |
| [NumPy](https://numpy.org/) · NumPy developers | Расчёты геометрии и преобразования костей в Python | BSD-3-Clause |
| [Pillow](https://python-pillow.org/) · Pillow contributors | Декодирование встроенных DDS и построение палитр | [MIT-CMU](https://github.com/python-pillow/Pillow/blob/main/LICENSE) |

**Проекты, использованные как справочные материалы**

- [Vortigaunt](https://github.com/iQuitt/Vortigaunt) от [iQuit](https://github.com/iQuitt) послужил примером для конвертации SPR v3 в v2, построения общей палитры кадров и обработки прозрачности. См. [условия лицензии проекта](https://github.com/iQuitt/Vortigaunt/blob/master/ADDITIONAL-TERMS.md).
- [BSPmanager от atmega1337](https://github.com/atmega1337/BSPmanager) послужил примером для поиска зависимостей карт, создания RES и настроек сборки паков. Обработка реализована самостоятельно на C#. Из проекта можно загрузить список исключений.
- [SmdCut от sanalzio](https://github.com/sanalzio/SmdCut) послужил примером разделения геометрии. В приложении алгоритм реализован на C# и работает напрямую с MDL.
- [Half-Life SDK от Valve](https://github.com/ValveSoftware/halflife) использован как справочник по форматам и ограничениям GoldSrc.

CSO Archive Tools распространяется на условиях [GNU General Public License v3.0](https://www.gnu.org/licenses/gpl-3.0.html). Подробности об авторстве и лицензиях приведены в [уведомлениях о сторонних компонентах](THIRD_PARTY_NOTICES.md). Права на игровые ресурсы принадлежат их правообладателям.
