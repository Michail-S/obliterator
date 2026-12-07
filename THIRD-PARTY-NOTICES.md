# Third-party notices

Obliterator is distributed under the MIT License (see [LICENSE](LICENSE)). The published
executables also contain the following third-party components.

| Component | License |
| --- | --- |
| [.NET runtime and libraries](https://github.com/dotnet/runtime) | MIT |
| [Avalonia UI](https://github.com/AvaloniaUI/Avalonia) | MIT |
| [SkiaSharp](https://github.com/mono/SkiaSharp) / [HarfBuzzSharp](https://github.com/mono/SkiaSharp) | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT |
| [Inter typeface](https://github.com/rsms/inter) (via Avalonia.Fonts.Inter) | SIL Open Font License 1.1 |
| [Lucide icons](https://github.com/lucide-icons/lucide) (path data in `Styles/Theme.axaml`) | ISC |

The test project additionally uses [xUnit](https://github.com/xunit/xunit) (Apache 2.0) and
[Microsoft.NET.Test.Sdk](https://github.com/microsoft/vstest) (MIT); neither ships in the app.

## Lucide

```
ISC License

Copyright (c) for portions of Lucide are held by Cole Bemis 2013-2022 as part of Feather (MIT).
All other copyright (c) for Lucide are held by Lucide Contributors 2022.

Permission to use, copy, modify, and/or distribute this software for any purpose with or without
fee is hereby granted, provided that the above copyright notice and this permission notice appear
in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS
SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE
AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT,
NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE
OF THIS SOFTWARE.
```

## Inter

The Inter typeface is © The Inter Project Authors and licensed under the SIL Open Font License,
Version 1.1: <https://openfontlicense.org>.

## Prior art

The overwrite techniques follow publicly documented behaviour of GNU coreutils `shred`, Eraser,
BleachBit and Sysinternals SDelete, and the published erase standards (NIST SP 800-88, DoD
5220.22-M, Gutmann 1996, Schneier 1996). No source code from those projects is included.
