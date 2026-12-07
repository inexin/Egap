# Fonts

Egap.Pdf and Egap.Documents use open fonts with the same glyph widths as the fonts documents name most. Text set in a substitute keeps
the original's line breaks.

| Font in the document | Substitute |
| --- | --- |
| Helvetica, Arial | Liberation Sans |
| Times, Times New Roman | Liberation Serif |
| Courier, Courier New | Liberation Mono |
| Calibri | Carlito |
| Cambria | Caladea |

Egap.Pdf and Egap.Documents use them on their own when a font is missing. You can also use them with Egami.Fonts directly:

```csharp
using Egami.Fonts;
using Egami.Fonts.Substitutes;

Typeface? arial = SubstituteFonts.Find("Arial", FontStyle.Normal);   // Liberation Sans
FontCollection all = SubstituteFonts.Collection;                    // every bundled face
```

The fonts are under the SIL Open Font License 1.1, and their licences ship in the package.

## Where a document's fonts come from

When Egap.Documents lays out a document, for PDF or for pictures of its pages, it looks for each font the document names
in this order, as `FontSettings` sets it:

1. The fonts embedded in the document, such as a DOCX saved with Word's *Embed fonts in the file*.
2. Your own collections in `FontSettings.Collections`: the way to ship fonts with your program, such as the custom fonts
   of a certificate template.
3. The fonts installed on the machine, and on Windows the fonts Office downloads on demand (such as Aptos), unless
   `UseSystemFonts` is off.
4. Another family from `Substitutions`, a table of names you give, looked up through the same chain.
5. The metric-compatible substitutes above, unless `UseStandardSubstitutes` is off.
6. The hint in a Word file's font table: the font's alternative name, or else Times New Roman, Arial or Courier New for a
   serif, sans-serif or monospaced font, each looked up as above.
7. The last resort, `LastResortFamily` (Liberation Sans by default).

Only the fonts in the table above keep the original's line breaks. Any other missing font, such as a decorative one,
gets a font of the same kind at best and lays out differently, so ship it in a collection. `FontSettings.Portable` leaves the
system's fonts out, so a server with no fonts installed lays a document out as a laptop does.

Every font that was not used as the document asked is listed in `DocumentLayout.FontSubstitutions`, as a
`FontSubstitution` that names the font asked for, the one used, and why: `Missing`, `Synthesized` (bold or italic made
from the regular face) or `GlyphFallback` (some characters came from another font). A layout with
`LayoutOptions.Strict` throws a `LayoutException` instead when a font has no stand-in but the last resort.

```csharp
using Egami.Fonts;
using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;

FontCollection ours = new();
ours.AddDirectory("fonts");                                        // the fonts the templates use
FontSettings fonts = new() { Collections = [ours], UseSystemFonts = false };

Document certificate = Document.Load("certificate.docx");
foreach (FontSubstitution s in certificate.Layout(new LayoutOptions { Fonts = fonts }).FontSubstitutions)
{
    Console.WriteLine($"{s.Requested} -> {s.Used} ({s.Reason})");
}

certificate.SaveAsPdf("certificate.pdf", new PdfExportOptions { Layout = new LayoutOptions { Fonts = fonts } });
```

## Fonts in the PDF

Every font a PDF export draws with is embedded as a subset of the glyphs it uses, with a map back to the text, so the
text can be searched and copied. A font whose licence does not allow embedding (its OS/2 `fsType` bits) is drawn as
outlines instead, with a warning.
