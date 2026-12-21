# Egap.Documents.Fuzz

Fuzzing harnesses for Egap.Documents' readers (Phase 6 design Q19), run with SharpFuzz and AFL++ in the same Docker image as
Egap.Pdf.Fuzz (`tests/Egap.Pdf.Fuzz/Dockerfile`). A reader must never throw; anything thrown is a crash, and AFL++ also
reports hangs.

| Target | Input | Seeds |
|---|---|---|
| `markdown` | Any bytes read as Markdown, with GitHub's extensions and CommonMark only; text, list labels and every run's and paragraph's formatting read back; written as Markdown and read again | `tests/fuzz-seeds/markdown/*` |
| `package` | Any bytes read as an OPC package (ZIP, content types, relationships); every part's relationships resolved and every XML part loaded; may throw only `DocumentException` | `tests/fuzz-seeds/package/*` |
| `rtf` | Any bytes read as RTF; text, list labels, fields and every node's effective formatting read back; cloned and written as DOCX that must read again, and as RTF that must read again and write the same RTF; may throw only `DocumentException` | `tests/fuzz-seeds/rtf/*` |
| `xslfo` | Any bytes read as XSL-FO; text, list labels, fields and every node's effective formatting read back; cloned and written as DOCX that must read again, and its first pages laid out and drawn; may throw only `DocumentException` | `tests/fuzz-seeds/xslfo/*` |
| `doc` | Any bytes read as a binary Word document (Word 97 to 2003, Word 6 and 95); text, list labels, fields and every node's effective formatting read back; cloned and written as DOCX that must read again; may throw only `DocumentException` | `tests/fuzz-seeds/doc/*` |
| `macword` | Any bytes read as a Word 4 or 5 document for the Macintosh, bare or in a MacBinary, AppleSingle or AppleDouble wrapper; text, list labels, fields and every node's effective formatting read back; cloned and written as DOCX that must read again; may throw only `DocumentException` | `tests/fuzz-seeds/macword/*` |
| `odt` | Any bytes read as OpenDocument Text, a package or a flat file; text, list labels, fields and every node's effective formatting read back; cloned and written as DOCX that must read again, and as an ODT package and a flat ODT that must read and write again; may throw only `DocumentException` | `tests/fuzz-seeds/odt/*` |
| `odfcrypt` | Any bytes read as an encrypted ODT with the password `pw`: key derivation, decryption, checksums and the inner package of whole-package encryption; may throw only `DocumentException` | `tests/files/encrypted/*.odt` |
| `cfb` | Any bytes read as a compound file, every stream read; then as an encrypted DOCX with the password `pw` (the seeds use a spin count of 1); may throw only `DocumentException` | `tests/fuzz-seeds/cfb/*` |
| `eps` | Any bytes as an EPS picture in a document: its PostScript run or its preview read, then drawn, saved as a PDF that must open with one page, and written as RTF | `tests/fuzz-seeds/eps/*` |
| `csslayout` | Any bytes read as HTML with flex and grid containers, rounded and shadowed boxes and positioned boxes; laid out and drawn; written as HTML that must read and lay out again, and as DOCX that must read again | `tests/fuzz-seeds/csslayout/*` |
| `mime` | Any bytes read as a MIME message, every part's headers and text read; may throw only `DocumentException`. The quoted-printable codec decodes any bytes, and what it encodes decodes back | `tests/fuzz-seeds/mime/*` |
| `mhtml` | Any bytes read as an MHTML archive; written as MHTML that must read again; may throw only `DocumentException` | `tests/fuzz-seeds/mhtml/*` |
| `eml` | Any bytes read as an e-mail message (EML or EMLX): every field, attachment and attached message read, and laid out as a document with its header block; may throw only `DocumentException` | `tests/fuzz-seeds/eml/*` |
| `msg` | Any bytes read as an Outlook MSG file: every property, recipient, attachment and embedded message read, appointment fields among them, and laid out as a document; may throw only `DocumentException` | `tests/fuzz-seeds/msg/*` |
| `lzfu` | Any bytes read as compressed RTF ([MS-OXRTFCP]) and the result unwrapped as HTML and as text ([MS-OXRTFEX]); may throw only `DocumentException` | `tests/fuzz-seeds/lzfu/*` |
| `tnef` | Any bytes read as a TNEF stream (winmail.dat, [MS-OXTNEF]) attached to a message, its body and attachments read in place of the file, and laid out as a document; may throw only `DocumentException` | `tests/fuzz-seeds/tnef/*` |
| `smime` | Any bytes read as S/MIME (RFC 8551): an opaque pkcs7-mime part unwrapped when signed, and a multipart/signed signature's signers named; laid out as a document; may throw only `DocumentException` | `tests/fuzz-seeds/smime/*` |
| `opf` | Any bytes read as an EPUB package document in a book that holds nothing else; may throw only `DocumentException` | `tests/fuzz-seeds/opf/*` |
| `nav` | Any bytes read as an EPUB 3 navigation document and as an EPUB 2 NCX; may throw only `DocumentException` | `tests/fuzz-seeds/nav/*` |
| `epub` | Any bytes read as an EPUB book; written as EPUB that must read again; may throw only `DocumentException` | `tests/fuzz-seeds/epub/*` |
| `math` | Any bytes as an equation, OMML when they name its namespace and MathML otherwise; laid out on a narrow page so it breaks, drawn, written as UnicodeMath, as HTML (MathML) that must read again, and as a tagged PDF with formula tags | `tests/fuzz-seeds/math/*` |
| `chart` | Any bytes read as a chart part: every property read, an edit made, saved and read again; may throw only `DocumentException` | `tests/fuzz-seeds/chart/*` |
| `compare` | Any bytes as two Markdown documents split at the first form feed (or one document and edits chosen from the bytes), compared with three sets of options; the result must accept to the revised document and reject to the original, also after a trip through DOCX, and nothing may throw | `tests/fuzz-seeds/compare/*` |

Daytime runs are 10 minutes per target: `python tools/fuzz-afl.py 0.17 markdown`. Without AFL++, the in-process mutator
runs a target the same way: `dotnet run --project tests/Egap.Documents.Fuzz -c Release -- mutate compare 600 tests/fuzz-seeds/compare findings`.
