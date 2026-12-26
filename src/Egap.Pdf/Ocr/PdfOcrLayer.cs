using System.Globalization;
using System.Numerics;
using System.Text;

using Egami.Ocr;

namespace Egap.Pdf;

/// <summary>A recognised word: its text and its box on the page, in PDF user space (Phase 5 design Q16).</summary>
/// <param name="Text">The word's text.</param>
/// <param name="Box">Where the word is on the page, in points from the bottom left.</param>
/// <param name="Language">The word's language when the OCR output gives one, such as <c>eng</c> or <c>en</c>.</param>
public sealed record PdfOcrWord(string Text, PdfRectangle Box, string? Language = null);

/// <summary>A recognised line of words, in reading order.</summary>
/// <param name="Words">The words.</param>
public sealed record PdfOcrLine(IReadOnlyList<PdfOcrWord> Words);

/// <summary>
/// An invisible text layer over a scanned page (Phase 5 design Q16): the words OCR found, drawn in render mode 3 (neither
/// filled nor stroked) in a glyphless font Egap builds, each word scaled to its box, so the page can be searched, selected
/// and read aloud while it looks exactly as the scan. Words come from hOCR (Tesseract, Kraken, OCRmyPDF) or ALTO (ABBYY,
/// libraries' digitisation) files, or from any OCR engine as word boxes. The page image is not touched.
/// </summary>
/// <example>
/// <code>
/// using PdfDocument pdf = PdfDocument.Open("scan.pdf");
/// using (FileStream hocr = File.OpenRead("page1.hocr"))
/// {
///     PdfOcrLayer.AddHocr(pdf.Pages[0], hocr);
/// }
///
/// PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);
/// pdf.Save("searchable.pdf");
/// </code>
/// </example>
public static class PdfOcrLayer
{
    /// <summary>The glyphless font's advance for every code, in thousandths of the font size.</summary>
    private const int Advance = 500;

    /// <summary>
    /// Adds the words of an hOCR file's first page, its <c>ocr_page</c> box mapped onto the page's crop box as the page shows
    /// it. On a page turned by <see cref="PdfPage.Rotate"/> 90 or 270 the file may describe the page as shown or as stored:
    /// whichever has the shape nearer the <c>ocr_page</c> box's is taken, as shown when neither is nearer (a square page or
    /// box). On a page turned by 180 the file is taken to describe the page as shown. The words run the way the file's
    /// picture does. Returns how many words were added.
    /// </summary>
    public static int AddHocr(PdfPage page, Stream hocr)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(hocr);
        Matrix3x2 toPage = Matrix3x2.Identity;
        List<PdfOcrLine> lines = Ocr.HocrReader.Read(hocr, (width, height) => Placement(page, width, height, out toPage));
        return AddLines(page, lines, toPage);
    }

    /// <summary>
    /// Adds the words of an ALTO file's first page, its page size mapped onto the page's crop box as the page shows it, on
    /// turned pages as <see cref="AddHocr"/> does. Returns how many words were added.
    /// </summary>
    public static int AddAlto(PdfPage page, Stream alto)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(alto);
        Matrix3x2 toPage = Matrix3x2.Identity;
        List<PdfOcrLine> lines = Ocr.AltoReader.Read(alto, (width, height) => Placement(page, width, height, out toPage));
        return AddLines(page, lines, toPage);
    }

    /// <summary>
    /// The box an OCR page of <paramref name="width"/> by <paramref name="height"/> is mapped onto, and the matrix from that
    /// box to the page's user space: the crop box itself, or the page as <c>/Rotate</c> shows it, turned back.
    /// </summary>
    private static PdfRectangle Placement(PdfPage page, double width, double height, out Matrix3x2 toPage)
    {
        PdfRectangle crop = page.CropBox.Normalize();
        int rotate = page.Rotate;
        toPage = Matrix3x2.Identity;

        // Shapes are compared as ratios' logarithms, so a shape and its turn are equally far from a square.
        if (rotate == 0 || (rotate != 180 && Math.Abs(Math.Log(width / height * crop.Height / crop.Width)) < Math.Abs(Math.Log(width / height * crop.Width / crop.Height)) - 1e-9))
        {
            return crop;
        }

        float left = (float)crop.Left, bottom = (float)crop.Bottom, right = (float)crop.Right, top = (float)crop.Top;
        toPage = rotate switch
        {
            // Shown x runs up the stored page and shown y towards its left.
            90 => new Matrix3x2(0, 1, -1, 0, left + (float)crop.Width, bottom),
            180 => new Matrix3x2(-1, 0, 0, -1, right, top),
            _ => new Matrix3x2(0, -1, 1, 0, left, top),
        };
        return rotate == 180 ? new PdfRectangle(0, 0, crop.Width, crop.Height) : new PdfRectangle(0, 0, crop.Height, crop.Width);
    }

    /// <summary>Reads the lines of an hOCR file's first page, mapped onto <paramref name="pageBox"/>.</summary>
    public static IReadOnlyList<PdfOcrLine> ReadHocr(Stream hocr, PdfRectangle pageBox)
    {
        ArgumentNullException.ThrowIfNull(hocr);
        return Ocr.HocrReader.Read(hocr, (_, _) => pageBox);
    }

    /// <summary>Reads the lines of an ALTO file's first page, mapped onto <paramref name="pageBox"/>.</summary>
    public static IReadOnlyList<PdfOcrLine> ReadAlto(Stream alto, PdfRectangle pageBox)
    {
        ArgumentNullException.ThrowIfNull(alto);
        return Ocr.AltoReader.Read(alto, (_, _) => pageBox);
    }

    /// <summary>
    /// Adds lines of words as invisible text over the page's content: each line one text object, each word placed at its
    /// box's bottom left, sized to the box's height and scaled across its width. Returns how many words were added.
    /// </summary>
    public static int AddLines(PdfPage page, IEnumerable<PdfOcrLine> lines)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(lines);
        return AddLines(page, lines, Matrix3x2.Identity);
    }

    /// <summary>Adds lines whose boxes <paramref name="toPage"/> takes to the page's user space.</summary>
    private static int AddLines(PdfPage page, IEnumerable<PdfOcrLine> lines, Matrix3x2 toPage)
    {
        bool tagged = page.Document.Structure.Exists;
        return Write(page, lines.Select(line => line.Words
            .Where(w => !string.IsNullOrWhiteSpace(w.Text) && w.Box.Width > 0 && w.Box.Height > 0)
            .Select(w => new PlacedWord(w.Text.Trim(), Vector2.Transform(new Vector2((float)w.Box.Left, (float)w.Box.Bottom), toPage),
                Vector2.TransformNormal(new Vector2((float)w.Box.Width, 0), toPage), Vector2.TransformNormal(new Vector2(0, (float)w.Box.Height), toPage),
                tagged && IsLanguageTag(w.Language) ? w.Language : null))
            .ToList()));
    }

    /// <summary>
    /// Adds an OCR engine's words as invisible text over the page's content. Each word's quad is mapped from the image's
    /// pixels to the page's user space by <paramref name="imageToPage"/>; a rotated or skewed word gets a text matrix along
    /// its own baseline and is scaled across its width, so selection follows the scan. Words less sure than
    /// <paramref name="minConfidence"/> are left out; a word's language goes on a <c>/Span</c> with <c>/Lang</c> when the
    /// document is tagged. Returns how many words were added.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="result">The words, in pixels of the image the engine read.</param>
    /// <param name="imageToPage">The image's pixels (origin at the top left) to the page's user space.</param>
    /// <param name="minConfidence">The lowest confidence kept, from 0 (all words, the default) to 1; words with no confidence are kept.</param>
    public static int AddResult(PdfPage page, OcrResult result, PdfMatrix imageToPage, double minConfidence = 0)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(result);
        Matrix3x2 matrix = new((float)imageToPage.A, (float)imageToPage.B, (float)imageToPage.C, (float)imageToPage.D, (float)imageToPage.E, (float)imageToPage.F);
        bool tagged = page.Document.Structure.Exists;
        List<List<PlacedWord>> lines = [];
        foreach (OcrLine line in result.Lines)
        {
            List<PlacedWord> words = [];
            foreach (OcrWord word in line.Words)
            {
                if (string.IsNullOrWhiteSpace(word.Text) || word.Confidence < minConfidence)
                {
                    continue;
                }

                OcrQuad quad = word.Box.Transform(matrix);
                Vector2 along = quad.BottomRight - quad.BottomLeft, up = quad.TopLeft - quad.BottomLeft;
                if (along.Length() > 0 && up.Length() > 0 && float.IsFinite(along.X + along.Y + up.X + up.Y + quad.BottomLeft.X + quad.BottomLeft.Y))
                {
                    words.Add(new PlacedWord(word.Text.Trim(), quad.BottomLeft, along, up, tagged && IsLanguageTag(word.Language) ? word.Language : null));
                }
            }

            lines.Add(words);
        }

        return Write(page, lines);
    }

    /// <summary>Writes the words, one text object per line, after the page's content. Returns how many were written.</summary>
    private static int Write(PdfPage page, IEnumerable<IReadOnlyList<PlacedWord>> wordLines)
    {
        List<IReadOnlyList<PlacedWord>> lines = [.. wordLines.Where(l => l.Count > 0)];
        if (lines.Count == 0)
        {
            return 0;
        }

        // The page's own resources take the font, so inherited, shared or indirect dictionaries are never changed in place.
        Ocr.GlyphlessFont font = Ocr.GlyphlessFont.For(page.Document);
        string name = Pages.PageDrawing.AddResource(page, PdfName.Get("Font"), font.Reference).Value;
        StringBuilder text = new();
        int count = 0;
        foreach (IReadOnlyList<PlacedWord> words in lines)
        {
            if (words.Count == 0)
            {
                continue;
            }

            text.Append("BT 3 Tr\n");
            for (int i = 0; i < words.Count; i++)
            {
                PlacedWord word = words[i];
                string shown = i + 1 < words.Count ? word.Text + " " : word.Text;
                float width = word.Along.Length(), size = word.Up.Length();
                double natural = Ocr.GlyphlessFont.CountCodes(word.Text) * Advance / 1000.0 * size;
                double scale = natural > 0 ? width / natural * 100 : 100;
                Vector2 x = word.Along / width, y = word.Up / size;
                if (word.Language is { Length: > 0 } language)
                {
                    text.Append("/Span <</Lang (").Append(language).Append(")>> BDC ");
                }

                text.Append(CultureInfo.InvariantCulture, $"/{name} {Number(size)} Tf {Number(scale)} Tz {Number(x.X)} {Number(x.Y)} {Number(y.X)} {Number(y.Y)} {Number(word.Origin.X)} {Number(word.Origin.Y)} Tm <");
                font.AppendCodes(text, shown);

                text.Append("> Tj");
                text.Append(word.Language is { Length: > 0 } ? " EMC\n" : "\n");
                count++;
            }

            text.Append("ET\n");
        }

        if (count > 0)
        {
            font.Save();

            // The layer goes after the page's content, wrapped so its state does not leak into anything drawn later. Every
            // state the content leaves saved is restored, and one q more is saved for each Q it has too many.
            PdfContent content = page.GetContent();
            PdfContent layer = PdfContent.Parse(Encoding.ASCII.GetBytes("q\n" + text + "Q\n"));
            (int depth, int lowest) = (0, 0);
            foreach (PdfOperation operation in content)
            {
                depth += operation.Operator switch { "q" => 1, "Q" => -1, _ => 0 };
                lowest = Math.Min(lowest, depth);
            }

            for (int i = lowest; i <= 0; i++)
            {
                content.Insert(0, new PdfOperation("q"));
            }

            for (int i = lowest; i <= depth; i++)
            {
                content.Add(new PdfOperation("Q"));
            }

            foreach (PdfOperation operation in layer)
            {
                content.Add(operation);
            }

            page.SetContent(content);
        }

        return count;
    }

    /// <summary>
    /// Writes upright lines of invisible words compactly, for pages whose text is level: each line one <c>Tf</c> and one
    /// <c>Tm</c> at its box's bottom left, sized to the line's height, and each word a <c>Tz</c> that scales it to its
    /// box's width and a <c>TJ</c> whose leading number moves the pen to the word's left edge. A space ends every word but
    /// the line's last, so extractors keep the words apart. Returns how many words were written.
    /// </summary>
    /// <param name="text">The content stream text to append to; the caller wraps it in <c>BT 3 Tr</c> and <c>ET</c>.</param>
    /// <param name="font">The glyphless font's resource name.</param>
    /// <param name="glyphs">The glyphless font, which gives each character its code; save it after the last line.</param>
    /// <param name="lines">Each line's words: their text and their boxes (left, bottom, width, height) in user space.</param>
    internal static int WriteLevelLines(StringBuilder text, string font, Ocr.GlyphlessFont glyphs, IEnumerable<IReadOnlyList<(string Text, double Left, double Bottom, double Width, double Height)>> lines)
    {
        int count = 0;
        foreach (IReadOnlyList<(string Text, double Left, double Bottom, double Width, double Height)> line in lines)
        {
            if (line.Count == 0)
            {
                continue;
            }

            double bottom = line.Min(w => w.Bottom);
            double size = Math.Round(line.Max(w => w.Bottom + w.Height) - bottom, 2);
            double left = Math.Round(line[0].Left, 2);
            bottom = Math.Round(bottom, 2);
            if (!(size > 0) || !double.IsFinite(size + left + bottom))
            {
                continue;
            }

            text.Append(CultureInfo.InvariantCulture, $"/{font} {Number(size)} Tf 1 0 0 1 {Number(left)} {Number(bottom)} Tm\n");

            // The pen as the viewer will place it, from the rounded numbers written, so rounding never builds up along the line.
            double pen = left;
            for (int i = 0; i < line.Count; i++)
            {
                (string word, double x, _, double width, _) = line[i];
                string shown = i + 1 < line.Count ? word + " " : word;
                int codes = Ocr.GlyphlessFont.CountCodes(word);
                double natural = codes * Advance / 1000.0 * size;
                double scale = Math.Round(natural > 0 ? width / natural * 100 : 100, 2);
                if (!(scale > 0))
                {
                    continue;
                }

                double th = scale / 100;
                double move = Math.Round(-(x - pen) * 1000 / (size * th), 1);
                text.Append(CultureInfo.InvariantCulture, $"{Number(scale)} Tz[");
                if (move != 0)
                {
                    text.Append(Number(move)).Append(' ');
                }

                text.Append('<');
                glyphs.AppendCodes(text, shown);

                text.Append(">]TJ\n");
                pen += (-move / 1000 * size * th) + ((codes + shown.Length - word.Length) * Advance / 1000.0 * size * th);
                count++;
            }
        }

        return count;
    }

    private static string Number(double value)
    {
        return Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>Whether a language name is a plain tag (letters, digits and hyphens) that can go in a <c>/Lang</c> string as it is.</summary>
    private static bool IsLanguageTag(string? language)
    {
        return language is { Length: > 0 and <= 35 } && language.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
    }

    /// <summary>A word in user space: its baseline start, the vectors along its baseline and up its height, and its language.</summary>
    private readonly record struct PlacedWord(string Text, Vector2 Origin, Vector2 Along, Vector2 Up, string? Language);
}
