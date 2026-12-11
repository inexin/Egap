using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.XslFo;

/// <summary>
/// The extensions of Apache FOP that Egap reads (namespace <c>http://xmlgraphics.apache.org/fop/extensions</c>):
/// fox:destination, fox:alt-text and fox:external-document. The rest warn and are left out.
/// </summary>
internal sealed partial class FoReader
{
    /// <summary>The namespace of FOP's extensions.</summary>
    internal const string FoxNamespace = "http://xmlgraphics.apache.org/fop/extensions";

    /// <summary>The most pages one fox:external-document adds.</summary>
    private const int MaxExternalPages = 10_000;

    /// <summary>The ids fox:destination names, checked once the document is read.</summary>
    private List<string>? destinations;

    /// <summary>
    /// fox:destination: a named destination for an id. Every id is one already in a PDF export, so this checks only that the
    /// id is in the document.
    /// </summary>
    private void Destination(FoElement element)
    {
        if (element.Attribute("internal-destination")?.Trim() is { Length: > 0 } id)
        {
            (destinations ??= []).Add(id);
        }
        else
        {
            Warn(ConversionWarningKind.FormattingDropped, "fox:destination without internal-destination");
        }
    }

    /// <summary>Warns of fox:destination ids the document does not have.</summary>
    private void CheckDestinations()
    {
        foreach (string id in destinations ?? [])
        {
            if (!bookmarkNames.Contains(id))
            {
                Warn(ConversionWarningKind.FormattingDropped, "fox:destination naming an id the document does not have");
            }
        }
    }

    /// <summary>Warns of a FOP extension Egap does not read.</summary>
    private void UnknownExtension(FoElement element)
    {
        Warn(ConversionWarningKind.FormattingDropped, $"FOP extension fox:{element.LocalName}, left out");
    }

    /// <summary>The text fox:alt-text gives an image, or null.</summary>
    private static string? AltText(FoElement element) =>
        element.Attribute(FoxNamespace, "alt-text") is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    /// <summary>
    /// fox:external-document: the pages of a PDF file, or an image, each on a page of its own, sized as the page or image is
    /// unless page-width and page-height say otherwise (the content then shrinks to fit, and text-align and display-align
    /// place it).
    /// </summary>
    private void ExternalDocument(FoElement element, FoStyle parentStyle)
    {
        FoStyle style = new(parentStyle, element, 595.28, pixel, name =>
        {
            if (name != "pages")
            {
                UnknownProperty(name);
            }
        });
        string source = Address(element.Attribute("src") ?? "");
        if (LoadResource(source) is not { } bytes)
        {
            return;
        }

        bool pdf = bytes.AsSpan().IndexOf("%PDF-"u8) is >= 0 and < 1024;
        string type = pdf ? "application/pdf" : ImageData.GuessContentType(bytes);
        if (!pdf && type == "application/octet-stream" && source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            type = "image/svg+xml";
        }

        if (type == "application/octet-stream")
        {
            Warn(ConversionWarningKind.PictureDropped, "fox:external-document files in formats Egap does not read");
            return;
        }

        int count = 1;
        if (pdf)
        {
            try
            {
                count = PictureDrawers.PdfPageCount(bytes);
            }
            catch (InvalidDataException)
            {
                Warn(ConversionWarningKind.PictureDropped, "fox:external-document PDF files that could not be read");
                return;
            }
        }

        double? pageWidth = style.Has("page-width") ? style.Length("page-width") : null;
        double? pageHeight = style.Has("page-height") ? style.Length("page-height") : null;
        string? align = style.Keyword("text-align");
        string? displayAlign = style.Keyword("display-align");
        string? alt = AltText(element);
        string? id = element.Attribute("id")?.Trim();
        int added = 0;
        foreach (int number in PageNumbers(element.Attribute("pages"), count))
        {
            options.Limits.Cancellation.ThrowIfCancellationRequested();
            if (added++ == MaxExternalPages)
            {
                Warn(ConversionWarningKind.PageLayoutDropped, $"fox:external-document pages past the first {MaxExternalPages}");
                break;
            }

            ImageData image;
            (double Width, double Height) size;
            try
            {
                image = pdf ? ImageData.FromPdf(bytes, number) : new ImageData(bytes, type);
                size = pdf ? ImageSize.PdfPage(bytes, number, PdfPageBox.CropBox) : Intrinsic(image);
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException)
            {
                Warn(ConversionWarningKind.PictureDropped, "fox:external-document pages that could not be read");
                continue;
            }

            double width = Math.Clamp(pageWidth ?? size.Width, 1, 14400);
            double height = Math.Clamp(pageHeight ?? size.Height, 1, 14400);
            double scale = Math.Min(1, Math.Min(width / Math.Max(size.Width, 0.1), height / Math.Max(size.Height, 0.1)));
            double shownWidth = Math.Max(0.1, size.Width * scale);
            double shownHeight = Math.Max(0.1, size.Height * scale);

            Section section = document.AddSection();
            section.MarkerScope = ++pageSequences;
            PageSetup setup = section.PageSetup;
            setup.PageWidth = width;
            setup.PageHeight = height;
            setup.Orientation = width > height ? PageOrientation.Landscape : PageOrientation.Portrait;
            setup.MarginTop = -0.01;
            setup.MarginBottom = -0.01;
            setup.MarginLeft = 0;
            setup.MarginRight = 0;
            setup.HeaderDistance = 0;
            setup.FooterDistance = 0;
            foreach (HeaderFooterKind kind in (ReadOnlySpan<HeaderFooterKind>)[HeaderFooterKind.HeaderPrimary, HeaderFooterKind.FooterPrimary])
            {
                section.HeadersFooters.GetOrAdd(kind).AddParagraph();
            }

            Paragraph paragraph = section.Body.AddParagraph();
            paragraph.Format.SpaceBefore = displayAlign switch
            {
                "center" => Math.Max(0, (height - shownHeight) / 2 - 0.02),
                "after" => Math.Max(0, height - shownHeight - 0.04),
                _ => 0,
            };
            paragraph.Format.SpaceAfter = 0;
            paragraph.Format.LineSpacingRule = LineSpacingRule.Multiple;
            paragraph.Format.LineSpacing = 1;
            paragraph.Format.Alignment = align switch
            {
                "center" => ParagraphAlignment.Center,
                "end" or "right" => ParagraphAlignment.Right,
                _ => ParagraphAlignment.Left,
            };
            paragraph.MarkFormat.Size = 1;
            if (added == 1 && id is { Length: > 0 } && bookmarkNames.Add(id))
            {
                paragraph.Inlines.Add(new BookmarkStart(document, id));
                paragraph.Inlines.Add(new BookmarkEnd(document, id));
            }

            Picture picture = paragraph.AddPicture(image, shownWidth, shownHeight);
            picture.Description = alt;
        }
    }

    /// <summary>
    /// The pages a <c>pages</c> attribute names, such as <c>1-3,7</c> or <c>2-</c>, counted from 1 and kept to the file's
    /// <paramref name="count"/>; every page when it names none.
    /// </summary>
    internal static IEnumerable<int> PageNumbers(string? pages, int count)
    {
        if (string.IsNullOrWhiteSpace(pages))
        {
            for (int i = 1; i <= count; i++)
            {
                yield return i;
            }

            yield break;
        }

        foreach (string part in pages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int dash = part.IndexOf('-', StringComparison.Ordinal);
            int first = Number(dash < 0 ? part : part[..dash], 1);
            int last = dash < 0 ? first : Number(part[(dash + 1)..], count);
            for (int i = Math.Max(1, first); i <= Math.Min(count, last); i++)
            {
                yield return i;
            }
        }

        static int Number(string text, int empty) =>
            text.Trim().Length == 0 ? empty
            : int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value) ? value : 0;
    }

    /// <summary>
    /// The PDF structure type a block's role property names (XSL 1.1, 7.5.1), for tagged output; null when it names none
    /// that PDF defines.
    /// </summary>
    private string? StructureRole(FoStyle style)
    {
        if (style.Raw("role")?.Trim() is not { Length: > 0 } role)
        {
            return null;
        }

        if (PdfStructureType.StandardNames.Contains(role))
        {
            return role;
        }

        Warn(ConversionWarningKind.FormattingDropped, "Roles that are not standard PDF structure types");
        return null;
    }
}
