# Third-party notices and credits

## DDS decoding

[Nominom/BCnEncoder.NET 2.3.0](https://github.com/Nominom/BCnEncoder.NET) decodes block-compressed DDS images. Nominom releases the library under the [Unlicense](https://unlicense.org/).

Its dependency [CommunityToolkit.HighPerformance 8.4.0](https://github.com/CommunityToolkit/dotnet) is part of the .NET Community Toolkit. Its MIT license follows.

Copyright © .NET Foundation and Contributors

All rights reserved.

## MIT License (MIT)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the “Software”), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED *AS IS*, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NON-INFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## cso-pak

The C# PAK reader and SnowCipher implementation were ported and adapted from [leite/cso-pak](https://git.sr.ht/~leite/cso-pak). The original project is licensed under the [GNU GPL v3.0](https://www.gnu.org/licenses/gpl-3.0.html). Retain the original copyright notices when distributing the relevant code.

## NARTools / NARToolLib

Copyright (c) 2010 Da_FileServer. NAR directory parsing, legacy NAR entry decoding and ICE-based handling of CSO GoldSrc models were adapted from [NARTools / NARToolLib](https://github.com/SmilexGamer/NARTools), hosted by SmilexGamer. CSO Archive Tools targets GoldSrc model version 10. License: [GNU GPL v3.0 or later](https://www.gnu.org/licenses/gpl-3.0.html).

## SharpZipLib

[SharpZipLib](https://github.com/icsharpcode/SharpZipLib) decompresses BZip2 directory headers in NAR archives. Copyright (c) 2000–2023 SharpZipLib contributors. The package includes the MIT license.

## Microsoft Fluent System Icons

The user interface uses SVG icons from [Microsoft Fluent System Icons](https://github.com/microsoft/fluentui-system-icons/tree/a347af95478f989038cccbf085978865264c048a). The source tree retains the original [MIT license](src/Csopak.Wpf/Assets/Fluent/LICENSE) and [notice](src/Csopak.Wpf/Assets/Fluent/NOTICE).

## Vortigaunt

[Vortigaunt](https://github.com/iQuitt/Vortigaunt) by [iQuit](https://github.com/iQuitt) served as a reference for SPR v3 to v2 conversion, shared animation palettes and transparency handling. The [upstream sprite converter](https://github.com/iQuitt/Vortigaunt/blob/master/src/core/SpriteLoader.cpp) uses libimagequant. CSO Archive Tools builds its palette in C# using weighted median cut.

Vortigaunt is licensed under [GNU GPL v3.0 only](https://github.com/iQuitt/Vortigaunt/blob/master/LICENSE) with [additional terms](https://github.com/iQuitt/Vortigaunt/blob/master/ADDITIONAL-TERMS.md).

## BSPmanager

[atmega1337/BSPmanager](https://github.com/atmega1337/BSPmanager/tree/ea5b235c99155f42f9302425a495b64568b25391) served as a reference for BSP dependency analysis, RES file generation, map packs and related settings. Map processing was implemented independently in C#. The application does not include BSPmanager's Python code.

At the user's request, the application downloads the [resource exclusion list](https://raw.githubusercontent.com/atmega1337/BSPmanager/refs/heads/main/backlistres.txt) from BSPmanager. See the [upstream GNU GPL v3.0 license](https://github.com/atmega1337/BSPmanager/blob/main/LICENSE).

## SmdCut

[sanalzio/SmdCut](https://github.com/sanalzio/SmdCut) inspired the approach to splitting model geometry. CSO Archive Tools does not include SmdCut code. GoldSrcModelSplitter operates directly on MDL data and was implemented independently in C#.
