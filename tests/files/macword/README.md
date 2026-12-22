# Word for the Macintosh test documents

Our own synthetic content, written by Microsoft Word itself and free to redistribute under this repository's MIT licence.
They were made by Lars Dytterud (the Egap maintainer) in an emulator with these Word versions, from the RTF files in
`source-rtf/`, which Word opened and saved in its native format.

| Files | Word | Format |
|---|---|---|
| `w4-*.bin` | Word 4.0 | Macintosh Word 4, data fork in MacBinary III (type `WDBN`) |
| `w51-*.bin` | Word 5.1a | Macintosh Word 5, data fork in MacBinary III (type `WDBN`) |
| `w6-*.bin` | Word 6.0 | A compound file in MacBinary III (type `W6BN`); read by the binary Word reader |
| `w98-*.bin` | Word 98 | A compound file in MacBinary III (type `W8BN`); read by the binary Word reader |

- The `-fast` files hold the same text with edits. Only the `w98-*-fast` files (and `w98-prm-fast.bin`) are really
  fast-saved; Word 4, 5 and 6 did full saves in the emulator (the `layout/*-m-margins-fast.bin` files are real Word 4.0 and
  5.1a Fast Saves).
- Word's user name was set to a made-up one before any file was saved; the files hold no personal name.
- The authoring notes with each document's content are in `CONTENTS.txt`.

- `layout/` holds 17 more documents each that Word 4.0 and Word 5.1a wrote from RTF files, to settle the page layout, headers
  and footers, tabs, borders and character formats, with the numbers Word showed for each, and the two real Fast Save files
  `m-margins-fast`; see `layout/CONTENTS.txt`.
