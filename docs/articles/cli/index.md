# The egap command

`egap` turns HTML, Markdown, DOCX, RTF, ODT and images into PDF, and inspects, merges, splits, stamps, redacts, fills,
signs and checks PDFs from a shell, a build script or an AI assistant. It is a .NET tool built on Egap's public API, so it
does what the library does, with the same defaults. Every command is listed with its options in the
[command reference](commands.md).

```sh
dotnet tool install --global Egap.Cli
egap info report.pdf
egap convert notes.md -o notes.pdf --page-size A4 --footer "Page {page} of {total-pages}"
egap merge cover.pdf body.pdf#2-z appendix.pdf -o book.pdf
```

## Conventions

Every command follows the same rules, which are those of Egami's `egami` command.

- **Inputs.** Files, globs (`*`, `?`, `[abc]`, `**`) that egap expands itself, so they behave the same in every shell,
  folders with `--recursive`, or `-` for standard input. From a folder a command takes only the files it reads: PDFs for
  most commands. Several inputs run at once (`--jobs`); a file that fails is reported and the rest carry on, unless
  `--fail-fast`.
- **Outputs.** `-o` takes a file, a folder, a template such as `out/{name}.pdf` (`{name}`, `{ext}`, `{dir}`, `{index}`,
  `{page}`) or `-` for standard output. egap never writes over an input unless you give `--in-place`, which lets a file
  be written over itself but not over another input, and every output is written to a temporary file first, so a failed
  command leaves the old file as it was. Two inputs that would be written to the same file, or two records of
  `merge-data --each`, stop the command before anything is written. Two sheets whose names give one CSV file name are
  numbered.
- **Arguments from a file.** On a command line, `@args.rsp` reads more arguments from the file `args.rsp`. An argument
  that names a file as written, such as `@2x.png`, has a wildcard or names an output (the value of `-o`) is taken as it
  stands. A call to the `mcp` server and a workflow file read no such files.
- **Pages.** One syntax everywhere: `1,3,5-10`, `z` for the last page, `r2` for the second to last, `10-1` backwards,
  `:odd` and `:even`, `x` to leave pages out (`1-z,x5`). A file in `merge` takes its pages after a `#`.
- **Lengths and sizes.** `12mm`, `1.5cm`, `1in` or `72pt`; page sizes `A3`, `A4`, `A5`, `Letter`, `Legal`, `Tabloid` or
  `WxH` such as `210mmx297mm`.
- **Passwords.** `--password-env NAME` reads an environment variable and `--password-file path` the first line of a file;
  with neither, egap asks on the terminal. `--password` works too, with a warning, since it lands in shell history.
- **Saving.** An edit is appended as an incremental update, so signatures stay valid where the change allows; a new
  document (convert, merge, split, impose) is written whole. `--rewrite`, `--linearize` and `--compress` override that.
  An edit that would break a signature stops unless `--allow-invalidating-signatures`. Redaction, sanitizing and PDF/A
  and PDF/X conversion always write the whole file, so no earlier revision keeps what they removed.
- **Output and exit codes.** Text on standard output, warnings and errors on standard error (`-q` and `-v` set how much).
  Report commands take `--json`, with a versioned schema in `docs/schemas`. Exit codes: 0 done, 1 a file failed or a
  check found a problem (compare, verify, pdfa check, pdfx check, preflight), 2 a mistake in the command line, 3 a
  safety limit.
- **Safety limits.** `--limit objects=2M,decoded=512MB,ratio=200,depth=64,xref=512` or `EGAP_LIMITS`, and for PostScript
  `steps=500M,memory=1GB`; `--strict` refuses damaged files instead of repairing them.
- **Encrypted files.** A PDF egap makes from an encrypted PDF keeps its encryption, or nothing is written. `split` and
  `merge` make new files, so they refuse encrypted ones, as `convert --append-pdf` and `--letterhead` do; `impose` and
  the `append` step refuse to write without encryption, `compare --markup` refuses an encrypted old file beside a new
  one that is not, and `compare --redline` refuses to write a PDF from an encrypted PDF. A PDF/A or PDF/X file cannot be encrypted, so `pdfa convert`,
  `pdfx convert`, `invoice embed` and `ocr` (which writes PDF/A by default) refuse encrypted input too. Decrypt first with
  `egap decrypt` or a `decrypt` step, encrypt an imposed file with an `encrypt` step, or give `ocr --pdfa none`.
- **Network.** None, except a timestamp authority and OCSP or CRL fetches while signing, and remote HTML resources with
  `--allow-network`.

## Inspecting

```sh
egap info *.pdf
egap info contract.pdf --all
egap info "scans/**/*.pdf" --json
egap text report.pdf --pages 1-3
egap text report.pdf --json -o words.json
egap render report.pdf -o thumbs/ --format png --dpi 72
egap render slides.pdf -o slide.jpg --fit 1920x1080 --pages 1
egap metadata show report.pdf --xmp --outline
egap form list application.pdf --json
egap attach list invoice.pdf
egap portfolio list portfolio.pdf
```

## Workbooks

```
egap info budget.xlsx
egap cells budget.xlsx --range "Totals!A1:C10" --json
egap calc budget.xlsx -o calculated.xlsx
egap convert budget.xlsx -o budget.pdf
egap convert budget.xlsx -o pages/{name}-{page}.png --dpi 150
egap convert budget.xlsx -o budget.csv     # one CSV per visible sheet
egap convert statement.pdf -o statement.xlsx   # a sheet per page; .ods works too
egap convert statement.pdf -o tables.xlsx --tables-only
```

`calc` calculates every formula and saves the results, and warns of circular references and of cells that show errors.
`convert` prints a workbook with its own page setup, and puts a PDF's pages on sheets, one per page with all their text and
tables, or with `--tables-only` only the tables, a sheet each; `--pages` chooses the pages read. `egap mcp` has a read-only `cells` tool that reads a range as JSON.

## Decks

`convert`, `render`, `info` and `text` read PowerPoint decks (PPTX, PPTM, PPSX, PPSM, POTX and POTM, and PowerPoint
97-2003's PPT, PPS and POT) and OpenDocument presentations (ODP, OTP and FODP). A deck converts to PDF, to a picture or SVG file per slide, and through its document
form to DOCX, HTML, Markdown, text and the other document formats. `--slides` picks slides by number and `--hidden` takes hidden slides too; `--print` chooses slides, notes pages or
handouts for PDF and pictures.

```powershell
egap info talk.pptx --json
egap convert talk.pptx -o talk.pdf --print notes
egap convert talk.pptx -o talk.md --slides 1-5 --no-notes
egap render talk.pptx -o slides/ --format png --fit 1280
egap text talk.pptx --notes
```

## Converting

`convert` picks the direction from the output's extension. HTML reads its images and style sheets from its own folder
only, unless `--allow-path` or `--allow-network` says otherwise.

To PDF, `--pages` writes only the pages chosen, counted as laid out, and `--blank-pages omit` leaves out the blank pages a
document gets so a section starts on an odd or even page; the pages keep their printed numbers as page labels. The stamp
options of `egap stamp` (`--watermark`, `--text`, `--page-numbers`, `--image`, `--barcode`, `--bates` with their placement and
look) stamp every page of the new PDF, counting its own pages. A workbook takes `--pages` and the stamp options too.

`--letterhead` puts page 1 of a PDF file behind the text of every page, as vectors. Give two files separated by a comma
for one letterhead on the first page and another on the rest. `--append-pdf` adds the pages of a PDF file after the
document. Each page keeps its own size, its form fields stay fillable and its links keep working. Add `#` and pages, such
as `form.pdf#1-2`, to choose pages. Give `--append-pdf` once per file. A field whose name the document already uses gets
a new name, with a warning.

```sh
egap convert page.html -o page.pdf --page-size Letter --margins 20mm --tagged
egap convert "docs/*.md" -o out/{name}.pdf --toc pages --header "|{title}|"
egap convert letter.docx -o letter.pdf --pdfa 2b
egap convert photo.jpg -o photo.pdf
egap convert figure.eps -o figure.pdf                        # PostScript and EPS, run by Egap itself
egap convert paper.ps -o paper.pdf --pages 1-10 --limit steps=500M
egap convert map.tif -o map.pdf                              # a GeoTIFF keeps its map coordinates; --no-geo leaves them out
egap convert report.pdf -o report.docx
egap convert report.pdf -o report.md --mode flow
egap convert draft.docx -o review.pdf --comments annotations   # comments as PDF annotations
egap convert draft.docx -o printed.pdf --comments margin        # comments in balloons beside each page
egap convert draft.docx -o markup.pdf --revisions markup --balloons revisions --comments margin  # Word's Print Markup
egap convert report.docx -o report.pdf --embed-source        # a hybrid PDF: converts back to the DOCX
egap convert brochure.docx -o brochure.pdf --optimize ebook  # pictures written once, at 150 dpi
egap convert survey.docx -o survey.pdf --optimize screen --image-dpi 120 --jpeg-quality 70
egap convert book.docx -o book.pdf --blank-pages omit         # without the blank pages before odd-page sections
egap convert report.docx -o summary.pdf --pages 1-3,z        # some pages only, counted as laid out
egap convert report.docx -o draft.pdf --watermark DRAFT      # a watermark, as egap stamp draws it
egap convert letter.docx -o letter.pdf --letterhead paper.pdf               # the company paper behind every page
egap convert letter.docx -o letter.pdf --letterhead first.pdf,others.pdf    # one for page 1, another for the rest
egap convert letter.docx -o pack.pdf --append-pdf application.pdf#1-2       # a fillable form after the letter
egap convert sales.xlsx -o sales.pdf --text "Page {page} of {total-pages}" --anchor bottom-right
egap convert notes.md -o notes.html
egap convert letter.rtf -o letter.docx
egap convert report.docx -o report.rtf
egap convert report.docx -o report.odt
egap convert minutes.odt -o minutes.pdf
egap convert page.html -o page.pdf --allow-network
egap convert locked.docx -o open.rtf --password-env DOCX_PASSWORD          # an encrypted DOCX, opened
egap convert report.docx -o locked.docx --save-password-env DOCX_PASSWORD  # saved encrypted
egap convert report.docx -o locked.odt --save-password-env ODT_PASSWORD    # an encrypted ODT
```

`--password` opens encrypted PDF, DOCX and ODT inputs, and `--save-password` encrypts a DOCX output as Word 2013 and
later do, and an ODT or OTT output with AES-256. Both come as `-env` and `-file` too, like every password. A document's
editing restriction (read only, comments, tracked changes or forms) and its editable ranges carry through every
conversion between DOCX, RTF and ODT.

`--set key=value` passes a setting to the writer of the format being written; give it once per setting. A setting the
writer does not take stops the run with a usage error. PDF takes `language`, `links`, `named-destinations`, `outline`,
`form-fields`, `ua`, `resolved-comments` and `strict`; HTML takes `embed-images` and `page-setup`; Markdown takes `images`
(files, data-uris, placeholders or omit), `images-folder`, `figure-dpi`, `svg-figures`, `min-image-size`,
`background-images`, `html-figures` and `front-matter`; text takes `headers-footers`, `notes` and `newline` (lf or crlf);
RTF takes `unknown-groups` (false leaves out the unknown `\*` groups an RTF input kept); ODT, OTT, FODT and FOTT take
`version` (1.2, 1.3 or 1.4), `encryption` (aes-cbc or aes-gcm, with `--save-password`) and `unknown-markup` (false
leaves out the markup an ODT input kept). DOCX takes none. Markdown
images go to a folder named after the output, such as `report.images` for `report.md`.

```sh
egap convert report.docx -o report.pdf --set outline=bookmarks --set language=en-GB
egap convert report.docx -o report.md --set images=data-uris --set front-matter=true
egap convert report.docx -o report.txt --set newline=crlf --set headers-footers=true
egap convert notes.md -o notes.html --set page-setup=false
egap convert old.rtf -o clean.rtf --set unknown-groups=false
egap convert report.docx -o report.odt --set version=1.2
```

`--revisions` says how a document's tracked changes are written: accepted (`final`), marked (`markup`) or rejected
(`original`). PDF, HTML and Markdown show markup coloured, with change bars in a PDF; DOCX, RTF and ODT keep the tracked
changes for markup and get the document with them settled for the other two.

```sh
egap convert reviewed.docx --revisions markup -o redline.pdf
egap convert reviewed.docx --revisions final -o clean.docx
```

## Comparing documents

`compare` takes two documents of any format egap reads, also of two different formats, and writes the differences as
tracked changes (`--output`, DOCX, RTF or ODT) or as a redline (`--redline`, PDF, HTML, EPUB or Markdown). It lists the
changes, or writes them as JSON with `--json`, and exits with 1 when the documents differ. Two PDFs are compared page by
page as before (see [Signing and checking](#signing-and-checking)); `--as-documents` reads them through layout analysis
and compares them as documents. A PDF beside any other format is always read as a document.

```sh
egap compare v1.docx v2.docx --output redline.docx --author Legal
egap compare v1.docx v2.odt --redline redline.pdf
egap compare v1.md v2.md --granularity character --no-formatting --json
egap compare a.pdf b.pdf --as-documents --output changes.docx
```

The switches match the library's options (see [Comparing documents](../guides/comparing-documents.md)): `--granularity
word|character`, `--base original|revised`, `--author`, and `--no-formatting`, `--no-case`, `--no-whitespace`,
`--no-moves`, `--no-headers`, `--no-notes`, `--no-textboxes`, `--no-fields` and `--no-comments` to leave a part out.
RTF and ODT have no tracked moves, so a move is written to them as a deletion and an insertion, with a warning.

## Pages

```sh
egap merge a.pdf b.pdf#2-z c.pdf#1,3 -o all.pdf
egap split book.pdf -o chapters/ --range 1-12 --range 13-40 --range 41-z
egap split scans.pdf -o "out/{name}-{page:000}.pdf" --every 2
egap pages scan.pdf --rotate 90:2-4 --delete 5 -o fixed.pdf
egap pages book.pdf --select 1,3-z --blank end --label 1:r --label 3:D -o book2.pdf
egap impose handout.pdf --nup 2x2 --sheet A4 -o handout-4up.pdf
egap impose zine.pdf --booklet -o zine-booklet.pdf
egap stamp report.pdf --page-numbers -o numbered.pdf
egap stamp draft.pdf --watermark DRAFT --opacity 0.2 -o watermarked.pdf
egap stamp draft.pdf --watermark CONFIDENTIAL --font-size 28 --opacity 0.15 --tile 25mm,20mm -o tiled.pdf
egap stamp "evidence/*.pdf" --bates ACME- --bates-digits 6 -o stamped/
```

## Editing and protecting

```sh
egap metadata set report.pdf --title "Annual report" --author "Ada Lovelace" --in-place
egap metadata set report.pdf --outline outline.json -o report2.pdf
egap metadata strip report.pdf -o clean.pdf
egap optimize scan.pdf --preset ebook -o small.pdf
egap encrypt report.pdf --owner-password-env OWNER --user-password-env READER --allow print -o locked.pdf
egap decrypt locked.pdf --password-env OWNER -o open.pdf
egap redact statement.pdf --regex "\d{4} \d{4} \d{4} \d{4}" -o redacted.pdf
egap redact form.pdf --rect 1:20mm,250mm,80mm,10mm -o redacted.pdf
egap sanitize upload.pdf --keep metadata -o safe.pdf
egap form fill application.pdf --data answers.json --flatten -o filled.pdf
egap form export filled.pdf -o answers.xfdf
egap form import application.pdf --data answers.fdf --skip-read-only -o filled.pdf
egap comments export reviewed.pdf -o comments.xfdf
egap comments import clean.pdf --data comments.xfdf -o commented.pdf
egap attach add report.pdf --file data.csv --relationship data -o report-with-data.pdf
egap attach extract report.pdf -o attachments/
egap portfolio create cover.pdf --file q1.pdf --file Reports/2026=q2.pdf --view details -o portfolio.pdf
egap portfolio extract portfolio.pdf -o files/
egap invoice embed invoice.pdf --xml factur-x.xml -o e-invoice.pdf
```

`redact` warns of each `--text` or `--regex` that matched nothing. `attach extract` and `portfolio extract` replace no
file: when a name is taken in the output folder, the new file is numbered (`report-2.txt`, then `report-3.txt`) and a
warning says so. `attach add` and `portfolio create` refuse two files that would share one name in the PDF.

The lengths of `redact --rect` are measured on the page as a viewer shows it: from the lower left corner of its crop box,
after its rotation.

## Signing and checking

`sign` always appends its signature as an incremental update. The certificate comes from a PFX file, a PEM certificate
and key, or the Windows and macOS certificate store.

```sh
egap sign contract.pdf --cert me.pfx --cert-password-env PFX_PASSWORD --reason Approved -o signed.pdf
egap sign contract.pdf --cert me.pem --key me-key.pem --level b-t --timestamp http://timestamp.example.com -o signed.pdf
egap sign contract.pdf --cert-store 3F2A9C1E5B7D4E8A9C217D4E5F6A8B90C1D2E3F4 --visible 1:20mm,250mm,60mm,20mm -o signed.pdf
egap verify signed.pdf --trust root.cer
egap verify "contracts/*.pdf" --system-trust --json
egap compare v1.pdf v2.pdf --markup changes.pdf
egap pdfa check archive.pdf
egap pdfa convert report.pdf --level 2b -o report-a.pdf
egap pdfa check report.pdf --ua
```

## Print production

```sh
egap preflight flyer.pdf --profile sheetfed-coated
egap preflight flyer.pdf --max-ink 300 --bleed 3mm --json
egap pdfx convert flyer.pdf --level x-4 --output-condition FOGRA39 -o flyer-x4.pdf
egap pdfx check flyer-x4.pdf --level x-4
egap separations flyer.pdf -o plates --coverage --json
egap color flyer.pdf --target FOGRA39 -o flyer-cmyk.pdf
```

## Scans and mail merge

`ocr` makes scans searchable through an OCR program you install, such as Tesseract: it runs the program on each page
image and adds the words as invisible text. The output is PDF/A-2b unless `--pdfa none`. Pages that already have text are
left alone; `--mode redo` replaces an earlier OCR layer and `--mode force` reads every page. A page the program fails on
is left as it was, with a warning.

```sh
egap ocr scan.pdf --engine-command "tesseract {image} {output} -l {langs} --dpi {dpi} hocr" --lang eng -o searchable.pdf
egap ocr "scans/*.pdf" --engine-command "tesseract {image} {output} -l {langs} hocr" --lang eng+nor --mode redo -o "ocr/{name}.pdf"
egap ocr-layer scan.pdf --hocr "ocr/page-{page}.hocr" -o searchable.pdf
egap clean scan.pdf --deskew --remove-blank-pages --grayscale -o tidy.pdf
egap merge-data letter.docx --data people.json -o letters.pdf
egap merge-data letter.docx --data people.csv --each --name-field Name -o "letters/{name}.pdf"
```

## Pipelines and workflows

`run` chains steps over each input, joined by a bare `+`. Every edit command is a step with the same options, `append`
adds the pages of other files, and `save` writes; there may be several saves, and the last step must be one.
`egap run --list` lists the steps.

```sh
egap run scan.pdf pages --rotate 90:1 + clean --deskew + stamp --page-numbers + save out.pdf --linearize
egap run "in/*.pdf" --jobs 8 stamp --watermark CONFIDENTIAL + save "out/{name}.pdf" + encrypt --owner-password-env OWNER + save "locked/{name}.pdf"
egap run cover.pdf append body.pdf#2-z + metadata --title Book + save book.pdf
egap run report.pdf --dry-run pages --delete 2 + save "out/{name}.pdf"
egap run --save-workflow print.json --dry-run pdfx --level x-4 --output-condition FOGRA39 + save "print/{name}.pdf"
egap run "jobs/*.pdf" --workflow print.json
```

A workflow file holds the same steps as JSON, each step's options named without their dashes:

```json
{
  "$schema": "https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-workflow-1.json",
  "egap": 1,
  "steps": [
    { "op": "pages", "rotate": [ "90:1" ] },
    { "op": "stamp", "page-numbers": true },
    { "op": "save", "path": "out/{name}.pdf", "linearize": true }
  ]
}
```

## AI assistants

`egap mcp` serves every command as a tool over the Model Context Protocol, for Claude, GitHub Copilot, Cursor and other
assistants. Tools read and write only inside the folders the assistant opened and those given with `--allow`; sign,
encrypt and decrypt are offered only with `--allow-sign`, and passwords come only from environment variables. `ocr` is
never offered, since it runs the program the call names.

```sh
egap mcp --allow ~/Documents/pdfs
egap mcp --allow ./contracts --allow-sign
```

To add it to an assistant, register the command `egap` with the argument `mcp`, or, without installing the tool, `dnx`
with `Egap.Cli --yes -- mcp`.

Besides its tools, egap serves a few documents as MCP resources, which an assistant can read before it calls a tool:

| Resource | Holds |
| --- | --- |
| `egap://schema/workflow` | The JSON schema of a workflow object, as `run` takes it |
| `egap://formats` | The formats `convert` reads, with their extensions, and those it writes, with the settings `--set` takes |
| `egap://guide` | The [guide for coding agents](https://inexin.github.io/Egap/v2/agents/Egap.Cli.md): commands, workflow files, exit codes, common mistakes |

and offers common jobs as MCP prompts, which assistants show as commands (in Claude Code, `/mcp__egap__shrink_pdf`). Each
returns one message that names the tools to call and keeps to the folder rules: paths inside the allowed folders, results
in new files, never over an input.

| Prompt | Arguments | Does |
| --- | --- | --- |
| `convert_folder` | `folder`, `format` | Every document in the folder converted (to PDF unless `format` says), in a new folder named after the format |
| `mail_merge` | `template`, `data` | A DOCX template filled from JSON or CSV records, one PDF per record |
| `compare_documents` | `old`, `new` | The changes between two versions listed, with a marked copy or one with tracked changes |
| `redact_pdf` | `file`, `phrases` | The phrases found, marked for review first, then removed for good and checked |
| `shrink_pdf` | `inputs`, `preset` | PDFs made smaller with an `optimize` preset, lossless unless `preset` says |

`format` and `preset` may be left out.

## More tools

`egap <name>` runs a program called `egap-<name>` from the PATH, as git and dotnet do. `egap preview` therefore starts
[egap-preview](../guides/index.md) when the Egap.Preview tool is installed:

```sh
egap preview letter.docx
```

## JSON schemas

| Command | Schema |
| --- | --- |
| `info --json` | [egap-info-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-info-1.json) |
| `text --json` | [egap-text-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-text-1.json) |
| `metadata show --json` | [egap-metadata-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-metadata-1.json) |
| `form list --json` | [egap-form-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-form-1.json) |
| `compare --json` | [egap-compare-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-compare-1.json) (PDFs), [egap-document-compare-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-document-compare-1.json) (documents) |
| `verify --json` | [egap-verify-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-verify-1.json) |
| `pdfa check --json`, `pdfx check --json` | [egap-pdfa-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-pdfa-1.json) |
| `preflight --json` | [egap-preflight-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-preflight-1.json) |
| `separations --json` | [egap-separations-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-separations-1.json) |
| `run --workflow` | [egap-workflow-1.json](https://raw.githubusercontent.com/inexin/Egap/main/docs/schemas/egap-workflow-1.json) |
