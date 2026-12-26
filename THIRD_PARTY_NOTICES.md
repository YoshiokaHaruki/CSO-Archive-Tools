# Сторонние проекты, код и ресурсы

## Декодирование текстур DDS

Для декодирования блоков используется [BCnEncoder.Net 2.3.0](https://github.com/Nominom/BCnEncoder.NET) автора Nominom на условиях [Unlicense](https://unlicense.org/). Зависимость [CommunityToolkit.HighPerformance 8.4.0](https://github.com/CommunityToolkit/dotnet) распространяется по лицензии MIT. Оригинальный текст лицензии приведён ниже.

# .NET Community Toolkit

Copyright © .NET Foundation and Contributors

All rights reserved.

## MIT License (MIT)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the “Software”), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED *AS IS*, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NON-INFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## cso-pak

Проект [leite/cso-pak](https://git.sr.ht/~leite/cso-pak) использован как источник реализации формата PAK и шифра SnowCipher. Реализация на C# перенесена и адаптирована из исходного кода проекта. Лицензия — GNU GPL v3.0; текст приведён в [COPYING](COPYING). Исходные уведомления об авторстве должны сохраняться при распространении соответствующего кода.

## BSPmanager

Проект [atmega1337/BSPmanager](https://github.com/atmega1337/BSPmanager) использован как ориентир для анализа зависимостей BSP, создания RES, сборки паков карт и набора настроек. Изученная ревизия: `ea5b235c99155f42f9302425a495b64568b25391`. Реализация обработки карт написана самостоятельно на C#; Python-код BSPmanager в приложение не включён.

По действию пользователя приложение скачивает список исключений [backlistres.txt](https://raw.githubusercontent.com/atmega1337/BSPmanager/refs/heads/main/backlistres.txt) из этого репозитория. Лицензия репозитория BSPmanager — GNU GPL v3.0; см. [исходную лицензию](https://github.com/atmega1337/BSPmanager/blob/main/LICENSE) и [COPYING](COPYING).

## NARTools / NARToolLib

Copyright (c) 2010 Da_FileServer. Разбор каталога NAR, декодирование записей старого формата NAR и алгоритм расшифровки CSO GoldSrc-моделей на основе ICE адаптированы из [NARTools/NARToolLib](https://github.com/SmilexGamer/NARTools), репозиторий SmilexGamer. Целевой формат моделей в этом приложении — v10. Лицензия — GNU GPL v3.0 или более поздняя версия; см. [COPYING](COPYING).

## SharpZipLib

SharpZipLib используется для распаковки BZip2-заголовков каталога NAR. Copyright (c) 2000–2023 SharpZipLib contributors. Лицензия — MIT; сведения о лицензии входят в пакет зависимости.

## Microsoft Fluent System Icons

Значки интерфейса взяты из [Microsoft Fluent System Icons](https://github.com/microsoft/fluentui-system-icons), ревизия `a347af95478f989038cccbf085978865264c048a`. Лицензия — MIT. Оригинальные уведомления сохранены в [LICENSE](src/Csopak.Wpf/Assets/Fluent/LICENSE) и [NOTICE](src/Csopak.Wpf/Assets/Fluent/NOTICE).

## SmdCut — источник идеи разделения

Скрипт [sanalzio/SmdCut](https://github.com/sanalzio/SmdCut) изучен как пример разделения геометрии на части. Его код не включён в приложение: GoldSrcModelSplitter реализован самостоятельно на C# и работает непосредственно с MDL. Подробности — в [описании разделения моделей](tools/model-splitting.ru.md).
