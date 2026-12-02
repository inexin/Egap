# Egap.Presentations.Fuzz

Fuzzing harness for Egap.Presentations' reader and editing, run with SharpFuzz and AFL++ in the same Docker image as
Egap.Pdf.Fuzz (`tests/Egap.Pdf.Fuzz/Dockerfile`, through `tools/fuzz-afl.py`), or with the managed mutator on any machine.

| Target | Input | Seeds |
|---|---|---|
| `pptx` | Any bytes read as a PPTX package: every master, layout and slide walked (shapes, text, tables, placeholders, notes, comments, sections, transitions, animations, properties, show settings), then saved, loaded and walked again, and made a document (`ToDocument` with hidden slides, saved as DOCX and read back, and `Document.Load`); may throw only `DocumentException` | `tests/fuzz-seeds/pptx/*` (deflated and stored) |
| `pptxedit` | The same, with edits between: transitions changed, a shape's animations and a shape removed, tables grown, notes set, a slide added, moved, removed and duplicated, the slides imported into a new deck (keeping their masters, and taking its own) and one back, the slides resized to 4:3, text found and replaced (plain and by regex), titles set and fitted, body placeholders filled with a picture, pictures changed, shapes marked decorative and given an autofit, table columns widened, charts given a value more and their type changed, a chart added to each slide, all text fitted, properties and show settings set; saved as another kind (PPSX or PPTX), loaded, edited and saved again; may throw only `DocumentException` | `tests/fuzz-seeds/pptx/*` |
| `odp` | Any bytes read as an OpenDocument presentation (ODP, OTP or flat FODP, encrypted with the password `Egap pässword 1` or not): the package or flat file, the styles, master pages, pages, shapes, text, tables, pictures, chart objects and formulas made into the deck, which is walked, saved as PPTX, loaded and walked, edited as `pptxedit` edits, saved again, and made a document; may throw only `DocumentException` | `tests/fuzz-seeds/odp/*` (deflated and stored, a template, a flat file and an encrypted package) |
| `odpwrite` | Any bytes read as a PPTX or OpenDocument presentation (encrypted with the password `Egap pässword 1` or not), then written by Egap's ODP writer: saved as ODP, loaded and walked, saved as ODP again from what came back, saved as flat FODP and as encrypted ODP, each loaded and walked; may throw only `DocumentException` | `tests/fuzz-seeds/pptx/*` and `tests/fuzz-seeds/odp/*` |
| `ppt` | Any bytes read as a PowerPoint 97-2003 file: the compound file, the user edits and persist directory, the document, master, slide and notes records, their OfficeArt drawings and text, and the PresentationML copies newer PowerPoint keeps beside them, made into the deck, which is walked, saved as PPTX, loaded and walked, edited as `pptxedit` edits, saved again, and made a document; may throw only `DocumentException` | `tests/fuzz-seeds/ppt/*` (two-slide files from the tests' writer, one with a second user edit and one without the Current User stream, and two decks PowerPoint saved) |
| `frompdf` | Any bytes read as a PDF: its first five pages made slides by `Presentation.FromPdf` (figures at 36 dpi), the deck saved as PPTX, loaded again and its first slide drawn; may throw only `PdfException` while opening, and `PdfLimitException` | `tests/fuzz-seeds/layout/*` |
| `pptxcrypt` | Any bytes read as an encrypted presentation with the password `Egap pässword 1`: the compound file, the EncryptionInfo, agile or standard decryption, then the deck walked and saved; may throw only `DocumentException` | `tests/fuzz-seeds/pptx-encrypted/*` (agile with one spin, and standard) |

The seeds are decks Egap makes; `seeds <folder>` writes them again:

```
dotnet build tests/Egap.Presentations.Fuzz -c Release
dotnet tests/Egap.Presentations.Fuzz/bin/Release/net10.0/Egap.Presentations.Fuzz.dll seeds tests/fuzz-seeds
```

Daytime runs are 10 minutes per target at most. With the managed mutator:

```
dotnet tests/Egap.Presentations.Fuzz/bin/Release/net10.0/Egap.Presentations.Fuzz.dll mutate pptx 600 tests/fuzz-seeds/pptx findings/pptx
```

With AFL++ in Docker:

```
python tools/fuzz-afl.py 0.17 pptx pptxedit pptxcrypt odp odpwrite ppt
```

`replay <target> <folder>` runs each finding in a folder and prints every distinct failure once, with the first file that
shows it.
