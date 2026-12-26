# Third-party notices

Egap is MIT-licensed. It includes the following material under its own terms.

## Adobe Core14 font metrics

`src/Egap.Pdf/Fonts/Standard14/*.afm`, embedded in Egap.Pdf.dll, are Adobe's AFM font metrics for the 14 PDF standard fonts,
unchanged. They come with `MustRead.txt` in the same folder, also embedded, which holds Adobe's notice:

```
This file and the 14 PostScript(R) AFM files it accompanies may be used, copied, 
and distributed for any purpose and without charge, with or without modification, 
provided that all copyright notices are retained; that the AFM files are not 
distributed without this file; that all modifications to this file or any of 
the AFM files are prominently noted in the modified file(s); and that this 
paragraph is not modified. Adobe Systems has no responsibility or obligation 
to support the use of the AFM files.
```

## Adobe Glyph List

`src/Egap.Pdf/Fonts/Data/glyphlist.txt` and `zapfdingbats.txt`, embedded in Egap.Pdf.dll, are the Adobe Glyph List and the
ITC Zapf Dingbats glyph list from [adobe-type-tools/agl-aglfn](https://github.com/adobe-type-tools/agl-aglfn), unchanged:

```
Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

Redistributions of source code must retain the above copyright notice,
this list of conditions and the following disclaimer.

Redistributions in binary form must reproduce the above copyright
notice, this list of conditions and the following disclaimer in the
documentation and/or other materials provided with the distribution.

Neither the name of Adobe nor the names of its contributors may be
used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Adobe CMap resources

`src/Egap.Pdf/Fonts/Data/cmaps.bin`, embedded in Egap.Pdf.dll, holds Adobe's predefined CMaps from
[adobe-type-tools/cmap-resources](https://github.com/adobe-type-tools/cmap-resources) release 20231115, packed by
`tools/pack-cmaps.py` into codespaces and CID ranges (comments left out), with CID-to-Unicode tables read backwards from its
Uni...-UTF32-H CMaps:

```
Copyright 1990-2023 Adobe. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

Redistributions of source code must retain the above copyright notice,
this list of conditions and the following disclaimer.

Redistributions in binary form must reproduce the above copyright
notice, this list of conditions and the following disclaimer in the
documentation and/or other materials provided with the distribution.

Neither the name of Adobe nor the names of its contributors may be
used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Foxit fonts

`src/Egap.Pdf/Fonts/Substitutes/FoxitSymbol.pfb` and `FoxitDingbats.pfb`, embedded in Egap.Pdf.dll as substitutes for the
standard 14's Symbol and ZapfDingbats when a PDF does not embed them, are Foxit fonts PDFium contributed, unchanged, as pdf.js
6.3.289 ships them in `standard_fonts`. Their
licence is in `LICENSE_FOXIT` in the same folder:

```
Copyright 2014 PDFium Authors. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * Neither the name of Google Inc. nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## ECMA-376 preset shape definitions

`src/Egap.Documents/DrawingML/PresetGeometries.g.cs`, compiled into Egap.Documents.dll, holds the 187 preset shape geometries
(adjust values, guide formulas, paths and text rectangles) of `presetShapeDefinitions.xml`, which ships with ECMA-376 Part 1,
5th edition (December 2016), *Office Open XML File Formats — Fundamentals and Markup Language Reference*, in
`OfficeOpenXML-DrawingMLGeometries.zip`. `tools/gen-preset-shapes.py` rewrites each definition in a compact text form; the
formulas and paths are unchanged. That file lists `upDownArrow` twice and has no `upArrow`; `upArrow` is written by the script
as `downArrow` turned upside down.

`src/Egap.Documents/DrawingML/PresetTextWarps.g.cs` holds the 40 preset text warps (WordArt shapes) of
`presetTextWarpDefinitions.xml`, from the same zip, rewritten by `tools/gen-preset-text-warps.py` in the same compact form;
the formulas and paths are unchanged.

Copyright © Ecma International. Ecma International publishes ECMA-376 free of charge at
<https://ecma-international.org/publications-and-standards/standards/ecma-376/>.

## Unicode mappings of the Wingdings and Webdings fonts

`src/Egap.Documents/Layout/SymbolFonts.cs`, compiled into Egap.Documents.dll, holds the Unicode characters of the codes of
Wingdings 2, Wingdings 3 and Webdings, taken from the mapping in ISO/IEC JTC1/SC2/WG2 document N4384 (Unicode L2/12-368),
*Status of encoding of Wingdings and Webdings Symbols*, <https://www.unicode.org/wg2/docs/n4384.pdf>.

```
UNICODE LICENSE V3

COPYRIGHT AND PERMISSION NOTICE

Copyright © 1991-2026 Unicode, Inc.

NOTICE TO USER: Carefully read the following legal agreement. BY DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA
FILES, AND/OR SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE TERMS AND CONDITIONS OF THIS
AGREEMENT. IF YOU DO NOT AGREE, DO NOT DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.

Permission is hereby granted, free of charge, to any person obtaining a copy of data files and any associated documentation
(the "Data Files") or software and any associated documentation (the "Software") to deal in the Data Files or Software
without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, and/or sell
copies of the Data Files or Software, and to permit persons to whom the Data Files or Software are furnished to do so,
provided that either (a) this copyright and permission notice appear with all copies of the Data Files or Software, or
(b) this copyright and permission notice appear in associated Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF THIRD PARTY RIGHTS.

IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT
OR CONSEQUENTIAL DAMAGES, OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF
CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA FILES
OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall not be used in advertising or otherwise to promote
the sale, use or other dealings in these Data Files or Software without prior written authorization of the copyright holder.
```
