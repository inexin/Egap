using System.Globalization;
using System.Numerics;
using System.Text;

using Egami.Barcodes;
using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using Egap.Pdf.Fonts;

namespace Egap.Pdf.Stamping;

/// <summary>
/// Stamping (Phase 7 design 7.3, Q10 and Q11, Build Plan tasks 12 and 13): each stamp is drawing added over (or under) a
/// page's content without touching it, wrapped in an <c>/Artifact</c> marked-content sequence of type Pagination with the
/// subtype Header, Footer or Watermark, as ISO 32000-2 14.8.2.2 marks page furniture, so tagged files stay valid and text
/// extraction can skip it. The sequence's property list also holds <c>/EgapStamp true</c>, which is how
/// <see cref="Remove"/> finds what Egap added and nothing else. On request the sequence sits in an optional content
/// sequence, so viewers can hide the stamps as a layer.
/// </summary>
internal static partial class Stamper
{
    /// <summary>The key in a stamp's property list that marks it as Egap's.</summary>
    internal const string StampKey = "EgapStamp";

    private const double HelveticaAscent = 0.718, HelveticaDescent = 0.207;

    /// <summary>The most copies a tiled stamp puts on one page.</summary>
    internal const int MaxTiles = 10_000;

    public static PdfStampResult Apply(PdfDocument document, PdfStamp stamp)
    {
        int part = PdfA.PdfAWriter.ClaimedPart(document);

        // A PDF/A file whose output intent is CMYK or gray may not paint DeviceRGB: text takes the intent's device space. One
        // without an output intent may paint no device colour at all, so it gets the sRGB intent a new PDF/A file gets.
        if (part > 0 && !(document.Catalog.Get<PdfArray>("OutputIntents") ?? []).Any(i => i.Resolve() is PdfDictionary d && d.GetName("S")?.Value == "GTS_PDFA1"))
        {
            PdfA.PdfAWriter.AddOutputIntent(document);
        }

        string? intent = part > 0 ? PdfA.ColorScan.IntentSpace(document) ?? "GRAY" : null;
        if (intent is "RGB")
        {
            intent = null;
        }

        if (part > 0)
        {
            if (stamp.Kind == PdfStampKind.Text && stamp.Font is null)
            {
                throw new InvalidOperationException("A PDF/A document needs embedded fonts: give the stamp a Font.");
            }

            if (part == 1 && stamp.Layer is not null)
            {
                throw new InvalidOperationException("PDF/A-1 does not allow layers: leave out the stamp's Layer.");
            }

            if (part == 1 && stamp.Opacity < 1)
            {
                throw new InvalidOperationException("PDF/A-1 does not allow transparency: give the stamp an opacity of 1.");
            }

            if (stamp.Kind == PdfStampKind.Image && intent is not null)
            {
                throw new InvalidOperationException("The PDF/A document has no RGB output intent, which an RGB image stamp needs.");
            }
        }

        int count = document.Pages.Count;
        HashSet<int>? chosen = stamp.Pages is null ? null : [.. stamp.Pages];
        if (stamp.PageRange is not null)
        {
            HashSet<int> ranged = [.. stamp.PageRange.Resolve(count).Select(i => i + 1)];
            if (chosen is null)
            {
                chosen = ranged;
            }
            else
            {
                chosen.IntersectWith(ranged);
            }
        }
        CultureInfo culture = stamp.Culture ?? CultureInfo.InvariantCulture;
        PdfReference? helvetica = null, state = null, layer = null;
        PdfFormXObject? shared = null;
        string? firstBates = null, lastBates = null;
        int stamped = 0;
        string title = document.Metadata.Title ?? string.Empty;
        string file = document.FileName ?? string.Empty;
        DateTimeOffset now = document.Clock.GetLocalNow();

        // Text without a font of the caller's is encoded for every page before any is stamped, so a character that cannot be
        // written leaves the document, and the Bates sequence, as they were.
        Queue<byte[]>? encoded = stamp.Kind == PdfStampKind.Text && stamp.Font is null ? [] : null;
        if (encoded is not null)
        {
            long number = stamp.Sequence?.Next ?? 0;
            for (int index = 0; index < count; index++)
            {
                if (chosen is null || chosen.Contains(index + 1))
                {
                    encoded.Enqueue(Encode(Fill(stamp.Template!, index, count, document, title, file, now, stamp.Sequence?.Format(number), culture)));
                    number += stamp.Sequence?.Step ?? 0;
                }
            }
        }

        for (int index = 0; index < count; index++)
        {
            if (chosen is not null && !chosen.Contains(index + 1))
            {
                continue;
            }

            PdfPage page = document.Pages[index];
            string? bates = stamp.Sequence?.Format(stamp.Sequence.Take());
            firstBates ??= bates;
            lastBates = bates ?? lastBates;

            // The stamp's drawing in its own box, y up from its bottom left.
            Action<PdfContentWriter> draw;
            double width, height;
            if (stamp.Kind == PdfStampKind.Text && stamp.Font is null)
            {
                byte[] codes = encoded!.Dequeue();
                width = Standard14Font.Get("Helvetica")!.Measure(codes, stamp.FontSize);
                height = (HelveticaAscent + HelveticaDescent) * stamp.FontSize;
                helvetica ??= Helvetica(document);
                Rgba8 c = stamp.Color;
                void Text(PdfContentWriter w, PdfName font) => w.Rgb(c.R / 255.0, c.G / 255.0, c.B / 255.0).BeginText().Font(font, stamp.FontSize)
                    .MoveText(0, HelveticaDescent * stamp.FontSize).ShowText(codes).EndText();
                if (stamp.Tile is null)
                {
                    PdfName fontName = page.AddResource("Font", helvetica);
                    draw = w => Text(w, fontName);
                }
                else
                {
                    // Tiled, the text is drawn once in a form that each copy places.
                    PdfContentWriter body = new();
                    Text(body, PdfName.Get("F1"));
                    PdfStream textForm = new(new PdfDictionary
                    {
                        ["Type"] = PdfName.Get("XObject"),
                        ["Subtype"] = PdfName.Get("Form"),
                        ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfReal(Math.Max(width, 1)), new PdfReal(height) },
                        ["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = helvetica } },
                    });
                    textForm.SetDecodedBytes(body.ToArray());
                    PdfName textName = page.AddResource("XObject", document.Objects.Add(textForm));
                    draw = w => w.Draw(textName);
                }
            }
            else
            {
                PdfFormXObject form = stamp.Kind switch
                {
                    PdfStampKind.Text => TextForm(document, stamp, intent, Fill(stamp.Template!, index, count, document, title, file, now, bates, culture)),
                    PdfStampKind.Image => shared ??= ImageForm(document, stamp),
                    PdfStampKind.Barcode => shared ??= BarcodeForm(document, stamp, intent),
                    _ => shared ??= stamp.SourcePage!.ToFormXObject(document),
                };
                double scale = stamp.Kind == PdfStampKind.Text ? 1 : stamp.Scale;
                width = form.Width * scale;
                height = form.Height * scale;
                PdfName formName = page.AddResource("XObject", form.Reference);
                draw = w => w.Transform(scale, 0, 0, scale, 0, 0).Draw(formName);
            }

            if (stamp.Opacity < 1)
            {
                state ??= document.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("ExtGState"), ["ca"] = new PdfReal(stamp.Opacity), ["CA"] = new PdfReal(stamp.Opacity) });
            }

            if (stamp.Layer is string name)
            {
                layer ??= Layer(document, name, part > 1);
            }

            PdfContentWriter content = new();
            if (layer is not null)
            {
                content.BeginMarkedContent("OC", page.AddResource("Properties", layer));
            }

            PdfDictionary properties = new()
            {
                ["Type"] = PdfName.Get("Pagination"),
                ["Subtype"] = PdfName.Get((stamp.Subtype ?? SubtypeOf(stamp.Anchor)).ToString()),
                [StampKey] = PdfBoolean.Get(true),
            };
            content.BeginMarkedContent("Artifact", properties).Save();
            if (state is not null)
            {
                content.GraphicsState(page.AddResource("ExtGState", state));
            }

            if (stamp.Tile is null)
            {
                content.Transform(Placement(page, stamp, width, height));
                draw(content);
            }
            else
            {
                foreach (PdfMatrix copy in Tiles(page, stamp, width, height))
                {
                    content.Save().Transform(copy);
                    draw(content);
                    content.Restore();
                }
            }

            content.Restore().EndMarkedContent();
            if (layer is not null)
            {
                content.EndMarkedContent();
            }

            page.AddContent(content.ToArray(), stamp.Under ? PdfCanvasPlacement.Under : PdfCanvasPlacement.Over);
            stamped++;
        }

        return new PdfStampResult(stamped, firstBates, lastBates);
    }

    /// <summary>The matrix from the stamp's box to the page's user space: anchored on the shown page, offset, turned about its centre.</summary>
    internal static PdfMatrix Placement(PdfPage page, PdfStamp stamp, double width, double height)
    {
        (PdfMatrix shown, double pageWidth, double pageHeight) = PdfPage.Displayed(page.CropBox.Normalize(), page.Rotate, page.UserUnit);
        (double cx, double cy) = Centre(stamp, pageWidth, pageHeight, width, height);
        PdfMatrix inShown = PdfMatrix.Translation(-width / 2, -height / 2) * PdfMatrix.Rotation(stamp.Rotation) * PdfMatrix.Translation(cx, cy);
        return shown.TryInvert(out PdfMatrix back) ? inShown * back : inShown;
    }

    /// <summary>
    /// The matrices of a tiled stamp's copies, from their boxes to the page's user space: a grid on the shown page through
    /// the one stamp's place, its pitch the turned box's bounds and the gaps, leaving out copies whose bounds miss the page.
    /// </summary>
    /// <exception cref="InvalidOperationException">The page would take more than <see cref="MaxTiles"/> copies.</exception>
    internal static List<PdfMatrix> Tiles(PdfPage page, PdfStamp stamp, double width, double height)
    {
        PdfPoint gap = stamp.Tile!.Value;
        (PdfMatrix shown, double pageWidth, double pageHeight) = PdfPage.Displayed(page.CropBox.Normalize(), page.Rotate, page.UserUnit);
        (double cx, double cy) = Centre(stamp, pageWidth, pageHeight, width, height);
        double turn = stamp.Rotation * Math.PI / 180, cos = Math.Abs(Math.Cos(turn)), sin = Math.Abs(Math.Sin(turn));
        double boundsX = (width * cos) + (height * sin), boundsY = (width * sin) + (height * cos);
        double stepX = Math.Max(boundsX + gap.X, 1), stepY = Math.Max(boundsY + gap.Y, 1);

        // Copy i's bounds, centred at cx + i * stepX, overlap 0 to pageWidth when i lies strictly between these. Counted as
        // doubles: a huge page or offset has indexes and counts that an integer does not hold.
        double firstX = Math.Floor((-boundsX / 2 - cx) / stepX) + 1, lastX = Math.Ceiling((pageWidth + (boundsX / 2) - cx) / stepX) - 1;
        double firstY = Math.Floor((-boundsY / 2 - cy) / stepY) + 1, lastY = Math.Ceiling((pageHeight + (boundsY / 2) - cy) / stepY) - 1;
        double columns = Math.Max(0, lastX - firstX + 1), rows = Math.Max(0, lastY - firstY + 1), copies = columns * rows;
        if (!(copies <= MaxTiles))
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"A tiled stamp would put {copies} copies on a page; at most {MaxTiles} are allowed. Make the gaps larger."));
        }

        PdfMatrix back = shown.TryInvert(out PdfMatrix inverse) ? inverse : PdfMatrix.Identity;
        PdfMatrix box = PdfMatrix.Translation(-width / 2, -height / 2) * PdfMatrix.Rotation(stamp.Rotation);
        List<PdfMatrix> tiles = new((int)copies);
        for (int j = 0; j < (int)rows; j++)
        {
            for (int i = 0; i < (int)columns; i++)
            {
                tiles.Add(box * PdfMatrix.Translation(cx + ((firstX + i) * stepX), cy + ((firstY + j) * stepY)) * back);
            }
        }

        return tiles;
    }

    /// <summary>The centre of the one stamp on the shown page: its box aligned to the anchor, then moved by the offset.</summary>
    private static (double X, double Y) Centre(PdfStamp stamp, double pageWidth, double pageHeight, double width, double height)
    {
        int column = (int)stamp.Anchor % 3, row = (int)stamp.Anchor / 3;
        double x = column switch
        {
            0 => 0,
            1 => (pageWidth - width) / 2,
            _ => pageWidth - width,
        };
        double y = row switch
        {
            0 => pageHeight - height,
            1 => (pageHeight - height) / 2,
            _ => 0,
        };
        return (x + stamp.Offset.X + (width / 2), y + stamp.Offset.Y + (height / 2));
    }

    private static PdfStampSubtype SubtypeOf(StampAnchor anchor) => ((int)anchor / 3) switch
    {
        0 => PdfStampSubtype.Header,
        1 => PdfStampSubtype.Watermark,
        _ => PdfStampSubtype.Footer,
    };

    /// <summary>The template with its fields filled for one page; fields it does not know stay as they are.</summary>
    internal static string Fill(string template, int index, int count, PdfDocument document, string title, string file, DateTimeOffset now, string? bates, CultureInfo culture)
    {
        return PdfPlaceholders.Fill(template, new PdfPlaceholderValues
        {
            Page = index + 1,
            TotalPages = count,
            Label = document.Pages.GetLabel(index),
            Now = now,
            Title = title,
            File = file,
            Culture = culture,
            Bates = bates,
        });
    }

    /// <summary>
    /// The text's WinAnsi codes, or an error naming the characters it has none for. The spaces cultures write in numbers and
    /// times that WinAnsi lacks become ones it has: narrow no-break and figure spaces no-break spaces, thin spaces spaces.
    /// </summary>
    private static byte[] Encode(string text)
    {
        text = text.Replace('\u202F', '\u00A0').Replace('\u2007', '\u00A0').Replace('\u2009', ' ');
        if (WinAnsiEncoding.TryEncode(text) is byte[] codes)
        {
            return codes;
        }

        IEnumerable<string> missing = text.EnumerateRunes().Where(r => !r.IsBmp || WinAnsiEncoding.Encode((char)r.Value) is null).Distinct().Take(10)
            .Select(r => Rune.IsControl(r) ? $"U+{r.Value:X4}" : $"U+{r.Value:X4} ({r})");
        throw new InvalidOperationException($"Helvetica, which draws a text stamp without a Font, has no {string.Join(", ", missing)}: give the stamp a Font.");
    }

    private static PdfReference Helvetica(PdfDocument document)
    {
        return document.WrittenResources.ForValue(("StampFont", "Helvetica"), () => document.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type1"),
            ["BaseFont"] = PdfName.Get("Helvetica"),
            ["Encoding"] = PdfName.Get("WinAnsiEncoding"),
        }));
    }

    /// <summary>Text in a caller's typeface, drawn by the canvas so the face is embedded as a subset.</summary>
    private static PdfFormXObject TextForm(PdfDocument document, PdfStamp stamp, string? intent, string text)
    {
        Typeface face = stamp.Font!;
        Font font = new(face, (float)stamp.FontSize);
        float scale = (float)stamp.FontSize / face.UnitsPerEm;
        float ascent = face.Extents.Ascent * scale, descent = -face.Extents.Descent * scale;
        float width = Math.Max(1, font.MeasureText(text).Advance), height = Math.Max(1, ascent + descent);
        return Form(document, width, height, canvas => canvas.DrawText(text, new Vector2(0, ascent), font, new SolidPaint(new RgbaF32(stamp.Color.R / 255f, stamp.Color.G / 255f, stamp.Color.B / 255f, 1))), intent);
    }

    private static PdfFormXObject ImageForm(PdfDocument document, PdfStamp stamp)
    {
        float width = (float)stamp.ImageWidth, height = (float)stamp.ImageHeight;
        return Form(document, width, height, canvas => canvas.DrawImage(stamp.ImageRaster!, new RectF(0, 0, width, height)));
    }

    /// <summary>A barcode as vector paths in a form of the stamp's size, in the stamp's colour.</summary>
    private static PdfFormXObject BarcodeForm(PdfDocument document, PdfStamp stamp, string? intent)
    {
        float width = (float)stamp.ImageWidth, height = (float)stamp.ImageHeight;
        Rgba8 c = stamp.Color;
        SolidPaint paint = new(new RgbaF32(c.R / 255f, c.G / 255f, c.B / 255f, 1));
        return Form(document, width, height, canvas => canvas.DrawBarcode(stamp.BarcodeSymbol!, new RectF(0, 0, width, height), paint, stamp.BarcodeOptions), intent);
    }

    private static PdfFormXObject Form(PdfDocument document, float width, float height, Action<PdfCanvas> draw, string? intent = null)
    {
        PdfCanvas canvas = PdfCanvas.ForForm(document, width, height);
        using (canvas)
        {
            draw(canvas);
        }

        PdfStream form = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfReal(width), new PdfReal(height) },
            ["Resources"] = canvas.FormResources.Clone(),
        });
        form.SetDecodedBytes(intent is null ? canvas.FormContent ?? [] : Recolour(canvas.FormContent ?? [], intent));
        return new PdfFormXObject(form, document.Objects.Add(form), width, height, []);
    }

    /// <summary>The content with each RGB colour (<c>rg</c>, <c>RG</c>) in the output intent's space: luma for GRAY, a plain conversion for CMYK.</summary>
    private static byte[] Recolour(byte[] content, string intent)
    {
        PdfContent operations = PdfContent.Parse(content);
        for (int i = 0; i < operations.Count; i++)
        {
            PdfOperation op = operations[i];
            if (op.Operator is not ("rg" or "RG") || op.GetNumber(0) is not double r || op.GetNumber(1) is not double g || op.GetNumber(2) is not double b)
            {
                continue;
            }

            bool stroke = op.Operator == "RG";
            if (intent == "GRAY")
            {
                operations[i] = new PdfOperation(stroke ? "G" : "g", new PdfReal((0.299 * r) + (0.587 * g) + (0.114 * b)));
            }
            else
            {
                double k = 1 - Math.Max(r, Math.Max(g, b)), w = 1 - k;
                operations[i] = new PdfOperation(stroke ? "K" : "k", new PdfReal(w > 0 ? (w - r) / w : 0), new PdfReal(w > 0 ? (w - g) / w : 0),
                    new PdfReal(w > 0 ? (w - b) / w : 0), new PdfReal(k));
            }
        }

        return operations.ToBytes();
    }

    /// <summary>The optional content group of that name, made and listed (shown, in the viewer's layer list) when there is none.</summary>
    private static PdfReference Layer(PdfDocument document, string name, bool nameConfiguration)
    {
        PdfDictionary catalog = document.Catalog;
        if (catalog.Get<PdfDictionary>("OCProperties") is not PdfDictionary properties)
        {
            catalog["OCProperties"] = properties = new PdfDictionary { ["OCGs"] = new PdfArray(), ["D"] = new PdfDictionary { ["Order"] = new PdfArray() } };
        }

        if (properties.Get<PdfArray>("OCGs") is not PdfArray groups)
        {
            properties["OCGs"] = groups = [];
        }

        if (properties.Get<PdfDictionary>("D") is not PdfDictionary defaults)
        {
            properties["D"] = defaults = [];
        }

        // PDF/A-2 and later need every optional content configuration named.
        if (nameConfiguration && defaults.Get("Name") is null)
        {
            defaults["Name"] = PdfString.FromText("Default");
        }

        foreach (PdfObject item in groups)
        {
            if (item is PdfReference existing && existing.Resolve() is PdfDictionary group && group.GetText("Name") == name)
            {
                return existing;
            }
        }

        PdfReference made = document.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("OCG"), ["Name"] = PdfString.FromText(name) });
        groups.Add(made);
        if (defaults.Get<PdfArray>("Order") is not PdfArray order)
        {
            defaults["Order"] = order = [];
        }

        order.Add(made);
        return made;
    }

    /// <summary>Removes every stamp Egap added: each marked sequence with <c>/EgapStamp</c>, with the layer sequence around it.</summary>
    public static int Remove(PdfDocument document)
    {
        int removed = 0;
        foreach (PdfPage page in document.Pages)
        {
            PdfContent content = page.GetContent();
            List<int> drop = [];
            for (int i = 0; i < content.Count; i++)
            {
                if (!IsStamp(content[i]))
                {
                    continue;
                }

                int depth = 0, end = i;
                for (; end < content.Count; end++)
                {
                    depth += content[end].Operator is "BDC" or "BMC" ? 1 : content[end].Operator == "EMC" ? -1 : 0;
                    if (depth == 0)
                    {
                        break;
                    }
                }

                int start = i;
                if (i > 0 && content[i - 1] is { Operator: "BDC" } before && before.Operands.Count > 0 && before.Operands[0] is PdfName { Value: "OC" }
                    && end + 1 < content.Count && content[end + 1].Operator == "EMC")
                {
                    start = i - 1;
                    end++;
                }

                drop.AddRange(Enumerable.Range(start, Math.Min(end, content.Count - 1) - start + 1));
                removed++;
                i = end;
            }

            if (drop.Count > 0)
            {
                foreach (int at in drop.Distinct().OrderDescending())
                {
                    content.RemoveAt(at);
                }

                page.SetContent(content);
            }
        }

        return removed;
    }

    private static bool IsStamp(PdfOperation operation)
    {
        if (operation.Operator != "BDC" || operation.Operands.Count < 2 || operation.Operands[0] is not PdfName { Value: "Artifact" })
        {
            return false;
        }

        return operation.Operands[1].Resolve() is PdfDictionary properties && properties.GetBool(StampKey) == true;
    }
}
