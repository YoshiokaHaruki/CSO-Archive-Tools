<p align="center">
  <img src="src/Csopak.Wpf/Assets/cso-tools.ico" width="96" height="96" alt="CSO Archive Tools">
</p>

# CSO Archive Tools

**English** · [Русская версия](#русская-версия)<br>
[Quick start](#quick-start) · [Features](#features) · [Texture restoration](#texture-restoration) · [Build](#build-from-source) · [Credits](#credits-and-license)

CSO Archive Tools is a Windows desktop application for browsing **Counter-Strike Online** archives and preparing extracted resources for **GoldSrc and Counter-Strike 1.6**. Search across PAK and NAR files, export a single model with its textures, or collect a map and its dependencies. The application reads archives without modifying them. Conversion works on extracted copies.

**Author and maintainer** · [Oleg Deynega (YoshiokaHaruki)](https://github.com/YoshiokaHaruki)<br>
**Platform** · Windows x64 · C# · .NET 8 · WPF/XAML · Python for IDST v2026 conversion

## Quick start

| Build | What to run | Requirements |
| --- | --- | --- |
| Portable | `CSOArchiveTools.exe` | Includes the .NET runtime |
| Framework-dependent | `CSOArchiveTools.exe` in the complete output folder | [.NET 8 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) |

If you have the source code, [build the application](#build-from-source) first. Use a writable folder for either build.

1. Choose **Open folder** to index an archive collection, or **Open archive** to focus on one PAK or NAR. Opening the collection helps the app find dependencies in other archives.
2. Browse folders or enter `lightningmelee .mdl` and click **Search**. All terms must match. A term such as `.mdl` matches the exact extension.
3. In **Settings**, choose the conversions and resource options you need. Click **Save**.
4. Choose **Extract selected**, the current archive, or all archives. Select an output folder. Extraction preserves relative paths and skips existing files. Use a fresh folder when repeating a conversion.
5. Follow the stage counter and progress bar. Review the operation log for skipped resources, missing dependencies and conversion errors. You can cancel an active operation.

You can also open an archive from PowerShell.

~~~powershell
.\CSOArchiveTools.exe "D:\CSO\Data\cstrike.nar"
~~~

### Optional Python setup

Only **IDST v2026 → v10** conversion requires [Python 3](https://www.python.org/downloads/windows/), NumPy and a recent Pillow with BC7 support. This applies to both builds. The [converter script](tools/mdl2026_to_v10.py) is embedded in the application. Install its packages in the interpreter reachable through `python`, `python3` or `py`.

~~~powershell
python -m pip install --upgrade numpy Pillow
~~~

## Features

| Area | What you can do |
| --- | --- |
| Archive browser | Navigate with breadcrumbs, search across archives and sort by path, size, storage or modification time. NAR entries have individual timestamps. PAK entries show the archive timestamp. |
| Indexing | Reuse separate PAK and NAR caches. On subsequent PAK scans, content fingerprints identify new and edited resources as `NEW` and `EDITED`. |
| Models | Convert supported MDL v20/v21 and IDST v2026 files to GoldSrc v10. Apply known RGB palette repairs and restore external textures. |
| Geometry | Split oversized v10 geometry into parts with up to 2,048 vertices and 2,048 normals each. The parts render together. Validation failure leaves the original copy intact. |
| Materials | Assign additive rendering to texture names beginning with `$0a` or `$0b` while preserving existing flags. |
| Sprites | Convert SPR v3 to v2 using a shared palette across frames, mode-specific transparency and padding for odd dimensions. |
| DDS | Export the main image as BMP, TGA or both. Choose whether to keep the DDS. Supported block formats include BC1–BC5 and BC7, including BC5U. The standalone converter accepts dimensions up to 4,096 × 4,096. |
| Maps | Collect BSP dependencies across archives, check resources, create a `.res` manifest and build a separate folder per map. Choose **Build**, **Ask** or **Skip** for incomplete packs. An optional [exclusion list](https://raw.githubusercontent.com/atmega1337/BSPmanager/refs/heads/main/backlistres.txt) filters common resources. |
| Skyboxes | Resize extracted TGA files in `gfx/env/` to a chosen width and height. A typical GoldSrc size is 256 × 256. |
| Windows integration | Choose Auto, Light or Dark. Register PAK and NAR in the current user's **Open with** menu without changing the default application. |

**Conversion limits.** GoldSrc v10 assigns each vertex to one bone. The v2026 converter selects the strongest weight, so deformation around joints can differ. Indexed textures also have a limited palette. Check the result in your target viewer or game.

## Texture restoration

Enable **Settings → Restore model textures**. Use **Download JSON** or **Update JSON** to obtain the [texture catalog](https://gist.github.com/YoshiokaHaruki/22b7603c90fa7b6b1a044d48722fd431). The app compares `generated_at` with the configured online revision. You can also place a valid `model-textures.json` beside the executable.

Enable **Automatically export required textures** to extract dependencies during the same operation. With this option off, the app asks for confirmation. Standalone DDS export is optional.

This example shows one entry inside the catalog's `models` object.

~~~json
{
  "lstrike/common/models/p_lightningmelee_a.mdl": {
    "placeholder": ["#256256lightningmelee_p.bmp"],
    "texture": ["lstrike/common/models/texture/#256256lightningmelee_p.dds"]
  }
}
~~~

The converted MDL contains a **4 × 1** placeholder. Its prefix `#256256` specifies the required **256 × 256** image. The app locates the DDS, decodes it in memory and embeds indexed pixels and an RGB palette as `lightningmelee_p.bmp`. DDS restoration is limited to models under `lstrike/`. Other archive roots use BMP sources.

If a texture is missing, check that the source archive is indexed and that the full name and dimensions match. A `null` source means the catalog has no replacement for that entry. A catalog lists paths and does not contain the images.

### Local data

The application stores `app-settings.json` (preferences), `pak-index.db` and `nar-index.db` (indexes), and the optional `model-textures.json` next to the executable. Keep the entire framework-dependent folder together. Temporary texture cleanup applies only to files the application extracted for restoration.

## Build from source

Install [Git](https://git-scm.com/downloads/win) and the [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) on Windows. Run the following in PowerShell with access to the repository and NuGet. The first publish restores the required packages.

~~~powershell
git clone https://github.com/YoshiokaHaruki/CSO-Archive-Tools.git
cd CSO-Archive-Tools
$project = ".\src\Csopak.Wpf\Csopak.Wpf.csproj"

dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -p:DebugType=None -o .\publish\framework-dependent

dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:DebugType=None -o .\publish\portable
~~~

The [WPF project](src/Csopak.Wpf/Csopak.Wpf.csproj) targets `net8.0-windows`. Keep the repository layout intact. The project embeds the Python converter, palette repairs, icons and third-party notices. The EXE, PAK and NAR icons are stored together in [Assets](src/Csopak.Wpf/Assets). See [Pak](src/Csopak.Wpf/Pak), [Nar](src/Csopak.Wpf/Nar) and [Services](src/Csopak.Wpf/Services) for readers, extraction and conversion.

## Credits and license

| Project and authors | Use | License |
| --- | --- | --- |
| [cso-pak](https://git.sr.ht/~leite/cso-pak) · leite | PAK reader and SnowCipher code adapted to C# | GPL-3.0 |
| [NARTools / NARToolLib](https://github.com/SmilexGamer/NARTools) · Da_FileServer, 2010 · SmilexGamer | Adapted NAR directory parsing, legacy entries and ICE-based model handling | GPL-3.0-or-later |
| [SharpZipLib 1.4.2](https://github.com/icsharpcode/SharpZipLib) · SharpZipLib contributors | BZip2 decompression for NAR directories | MIT |
| [BCnEncoder.Net 2.3.0](https://github.com/Nominom/BCnEncoder.NET) · Nominom | Block-compressed DDS decoding in C# | Unlicense |
| [CommunityToolkit.HighPerformance 8.4.0](https://github.com/CommunityToolkit/dotnet) · .NET Foundation | Transitive dependency of BCnEncoder.Net | MIT |
| [Fluent System Icons](https://github.com/microsoft/fluentui-system-icons) · Microsoft | [SVG icons, license and notices](src/Csopak.Wpf/Assets/Fluent) | MIT |
| [NumPy](https://numpy.org/) · NumPy developers | Geometry and bone transformations in the Python converter | BSD-3-Clause |
| [Pillow](https://python-pillow.org/) · Pillow contributors | Embedded DDS decoding and palette generation | [MIT-CMU](https://github.com/python-pillow/Pillow/blob/main/LICENSE) |

**Implementation references**

- [BSPmanager by atmega1337](https://github.com/atmega1337/BSPmanager) informed map dependency collection, RES creation and pack options. The C# implementation is independent. The optional exclusion list comes from this project.
- [SmdCut by sanalzio](https://github.com/sanalzio/SmdCut) inspired geometry splitting. The application implements splitting directly in C# on MDL data.
- [Valve's Half-Life SDK](https://github.com/ValveSoftware/halflife) served as a reference for GoldSrc formats and engine limits.

CSO Archive Tools is distributed under the [GNU General Public License v3.0](https://www.gnu.org/licenses/gpl-3.0.html). See [third-party notices](THIRD_PARTY_NOTICES.md) for attribution and licensing details. Game assets remain the property of their respective rights holders.

---

## Русская версия

[English](#cso-archive-tools) · [Быстрый старт](#быстрый-старт) · [Возможности](#возможности) · [Восстановление текстур](#восстановление-текстур) · [Сборка](#сборка-из-исходников) · [Авторы](#авторы-и-лицензия)

**CSO Archive Tools** — приложение для Windows, которое позволяет просматривать архивы **Counter-Strike Online** и подготавливать ресурсы для **GoldSrc и Counter-Strike 1.6**. Можно найти файлы сразу в нескольких PAK и NAR, извлечь модель с текстурами или собрать карту с зависимостями. Программа открывает архивы только для чтения. Все преобразования выполняются над извлечёнными копиями.

**Автор и разработчик** · [Oleg Deynega (YoshiokaHaruki)](https://github.com/YoshiokaHaruki)<br>
**Платформа** · Windows x64 · C# · .NET 8 · WPF/XAML · Python для конвертации IDST v2026

### Быстрый старт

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

#### Когда нужен Python

Для преобразования **IDST v2026 → v10** в обеих сборках нужны [Python 3](https://www.python.org/downloads/windows/), NumPy и свежая версия Pillow с поддержкой BC7. [Скрипт конвертера](tools/mdl2026_to_v10.py) уже встроен в программу. Установите пакеты для интерпретатора, доступного через `python`, `python3` или `py`.

~~~powershell
python -m pip install --upgrade numpy Pillow
~~~

### Возможности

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

### Восстановление текстур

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

#### Локальные данные

Рядом с EXE сохраняются настройки `app-settings.json`, индексы `pak-index.db` и `nar-index.db`, а также необязательный каталог `model-textures.json`. При переносе обычной сборки копируйте папку целиком. Очистка временных текстур затрагивает только файлы, которые программа извлекла для восстановления.

### Сборка из исходников

Установите [Git](https://git-scm.com/downloads/win) и [.NET 8 SDK](https://dotnet.microsoft.com/ru-ru/download/dotnet/8.0) для Windows. Выполните команды в PowerShell. Нужен доступ к репозиторию и NuGet. При первой публикации пакеты загрузятся автоматически.

~~~powershell
git clone https://github.com/YoshiokaHaruki/CSO-Archive-Tools.git
cd CSO-Archive-Tools
$project = ".\src\Csopak.Wpf\Csopak.Wpf.csproj"

dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -p:DebugType=None -o .\publish\framework-dependent

dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:DebugType=None -o .\publish\portable
~~~

[Проект WPF](src/Csopak.Wpf/Csopak.Wpf.csproj) использует `net8.0-windows`. Сохраняйте структуру каталогов при сборке. Программа включает конвертер Python, данные исправления палитр и уведомления о сторонних компонентах. Значки EXE, PAK и NAR находятся в [Assets](src/Csopak.Wpf/Assets). За чтение архивов отвечают [Pak](src/Csopak.Wpf/Pak) и [Nar](src/Csopak.Wpf/Nar), за извлечение и обработку — [Services](src/Csopak.Wpf/Services).

### Авторы и лицензия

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

- [BSPmanager от atmega1337](https://github.com/atmega1337/BSPmanager) послужил примером для поиска зависимостей карт, создания RES и настроек сборки паков. Обработка реализована самостоятельно на C#. Из проекта можно загрузить список исключений.
- [SmdCut от sanalzio](https://github.com/sanalzio/SmdCut) послужил примером разделения геометрии. В приложении алгоритм реализован на C# и работает напрямую с MDL.
- [Half-Life SDK от Valve](https://github.com/ValveSoftware/halflife) использован как справочник по форматам и ограничениям GoldSrc.

CSO Archive Tools распространяется на условиях [GNU General Public License v3.0](https://www.gnu.org/licenses/gpl-3.0.html). Подробности об авторстве и лицензиях приведены в [уведомлениях о сторонних компонентах](THIRD_PARTY_NOTICES.md). Права на игровые ресурсы принадлежат их правообладателям.

[↑ English](#cso-archive-tools)
