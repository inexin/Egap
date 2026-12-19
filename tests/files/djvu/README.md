# DjVu test files

Small DjVu files for `PdfDocument.FromDjVu`, drawn by egap-compare's `tools/djvu/make-egap-test-files.py` (DejaVu fonts,
fixed seeds) and encoded with DjVuLibre 3.5.28 (Debian trixie `djvulibre-bin`, GPL-2.0, run only):

| File | What it is | Commands |
| --- | --- | --- |
| `bilevel.djvu` | 600×400 at 300 dpi, text only, with hidden text, title and author | `cjb2 -dpi 300 -lossy`; `djvused set-txt`, `set-meta` in a shared annotation |
| `colour.djvu` | 600×400 at 150 dpi: brown text and a red heading on warm paper | `cjb2 -dpi 150` mask; `djvumake INFO=600,400,150 Sjbz=mask PPM=page.ppm` |
| `palette.djvu` | the same page on flat paper, colours in a palette | `cpaldjvu -dpi 150 -colors 4` |
| `rainbow.djvu` | 600×400 at 150 dpi, each word in one of ten colours | `cjb2 -dpi 150` mask; `djvumake ... Sjbz=mask PPM=page.ppm` |
| `photo.djvu` | a 300×200 picture at 100 dpi, no mask | `c44 -dpi 100` |
| `rotated.djvu` | `bilevel.djvu` turned a quarter anticlockwise | `djvused -e 'select 1; set-rotation 1' -s` |
| `links.djvu` | three bundled pages (text, noise, compound with a palette foreground) with a link area, a bookmark outline (`NAVM`) and a page title | copied from Egami's `tests/images/djvu` (its `manifest.json` lists the chunks) |
| `shared.djvu` | three text pages sharing one shape dictionary (`Djbz` in a `DJVI`) | the same; made with minidjvu 0.8 |
| `compound-jpeg.djvu` | 320×240 at 100 dpi: JB2 mask, JPEG background and JPEG foreground (`BGjp`, `FGjp`) | the same |
| `jpeg2000.djvu` | 201×147 at 100 dpi: a JPEG 2000 background (`BG2k`) alone | the same |
| `text3-mmr.djvu` | 512×300 at 300 dpi: a text page whose mask is MMR (`Smmr`) | the same |
| `book.djvu` | `bilevel`, `colour` and `photo` bundled | `djvm -c` |
| `no-pages.djvu` | a bundle whose directory lists only a shared file, so the book has no page | found by fuzzing |
| `indirect/` | `book.djvu` as an indirect book, `index.djvu` and a file per page | `djvmcvt -i book.djvu indirect index.djvu` |
