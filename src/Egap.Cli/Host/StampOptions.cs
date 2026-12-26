using System.CommandLine;
using System.Text.RegularExpressions;

using Egami;
using Egami.Barcodes;
using Egami.Pixels;
using Egami.Svg;

using Egap.Pdf;

namespace Egap.Cli.Host;

/// <summary>
/// The options that describe one stamp, shared by <c>egap stamp</c> (and its step) and <c>egap convert</c>, so a flag means
/// the same in both: text with placeholders, page numbers, a watermark, an image, a barcode or Bates numbers, with its
/// placement and look.
/// </summary>
internal sealed partial class StampOptions
{
    private readonly Option<string?> _text = new("--text") { Description = "Text with {page}, {total-pages}, {label}, {date}, {time}, {title} and {file}, such as \"Page {page} of {total-pages}\".", HelpName = "template" };
    private readonly Option<bool> _pageNumbers = new("--page-numbers") { Description = "\"Page {page} of {total-pages}\" at the bottom centre." };
    private readonly Option<string?> _watermark = new("--watermark") { Description = "Large faint text across the middle of each page, such as DRAFT.", HelpName = "text" };
    private readonly Option<string?> _image = new("--image") { Description = "An image file (PNG, JPEG, SVG and the other formats Egami reads); give --width.", HelpName = "file" };
    private readonly Option<string?> _barcode = new("--barcode") { Description = "A barcode, format:data such as qr:https://example.com or code128:A-123; give --width.", HelpName = "format:data" };
    private readonly Option<string?> _bates = new("--bates") { Description = "Bates numbers with this prefix, such as ACME-; numbering goes on across the files of a batch, one file at a time in input order.", HelpName = "prefix" };
    private readonly Option<int?> _batesDigits = new("--bates-digits") { Description = "Digits in a Bates number; 6 by default.", HelpName = "count" };
    private readonly Option<long?> _batesStart = new("--bates-start") { Description = "The first Bates number; 1 by default.", HelpName = "number" };
    private readonly Option<string?> _anchor = new("--anchor") { Description = "Where on the page: top-left, top-center, top-right, middle-left, center, middle-right, bottom-left, bottom-center or bottom-right.", HelpName = "place" };
    private readonly Option<string?> _offset = new("--offset") { Description = "Move from the anchor, x right and y up, such as 10mm,15mm.", HelpName = "x,y" };
    private readonly Option<string?> _width = new("--width") { Description = "The image's or barcode's width, such as 40mm.", HelpName = "length" };
    private readonly Option<string?> _height = new("--height") { Description = "The image's or barcode's height; by default from its shape.", HelpName = "length" };
    private readonly Option<double?> _fontSize = new("--font-size") { Description = "Text size in points.", HelpName = "points" };
    private readonly Option<string?> _color = new("--color") { Description = "Text color, such as #c00 or #336699.", HelpName = "color" };
    private readonly Option<double?> _opacity = new("--opacity") { Description = "From 0 (invisible) to 1 (solid).", HelpName = "0-1" };
    private readonly Option<double?> _rotation = new("--rotation") { Description = "Degrees, counterclockwise.", HelpName = "degrees" };
    private readonly Option<bool> _under = new("--under") { Description = "Put the stamp under the page's content instead of over it." };
    private readonly Option<string?> _tile = new("--tile") { Description = "Repeat the stamp in a grid over each page, with these gaps between copies, such as 200 or 72pt,1in (across,up).", HelpName = "gap" };
    private readonly Option<string?> _layer = new("--layer") { Description = "Put the stamp on a layer of this name, which viewers can hide.", HelpName = "name" };

    /// <summary>
    /// Adds the options to a command, with <paramref name="remove"/> and <paramref name="pages"/> (egap stamp's own) in their
    /// places when given.
    /// </summary>
    public void AddTo(Command command, Option? remove = null, Option? pages = null)
    {
        foreach (Option? option in (Option?[])[_text, _pageNumbers, _watermark, _image, _barcode, _bates, _batesDigits, _batesStart, remove, _anchor, _offset, _width, _height, _fontSize, _color, _opacity, _rotation, pages, _under, _tile, _layer])
        {
            if (option is not null)
            {
                command.Options.Add(option);
            }
        }
    }

    /// <summary>Whether the stamp asked for is Bates numbers, which must be applied to files in input order.</summary>
    public bool HasBates(ParseResult result) => result.GetValue(_bates) is not null;

    /// <summary>How many of the kinds of stamp (--text, --page-numbers, --watermark, --image, --barcode, --bates) were given.</summary>
    public int Kinds(ParseResult result)
    {
        return (result.GetValue(_text) is null ? 0 : 1) + (result.GetValue(_pageNumbers) ? 1 : 0) + (result.GetValue(_watermark) is null ? 0 : 1)
            + (result.GetValue(_image) is null ? 0 : 1) + (result.GetValue(_barcode) is null ? 0 : 1) + (result.GetValue(_bates) is null ? 0 : 1);
    }

    /// <summary>The stamp the options describe, on every page; <see langword="null"/> when none of its kinds was given.</summary>
    public PdfStamp? Build(EgapSession session, ParseResult result)
    {
        int kinds = Kinds(result);
        if (kinds == 0)
        {
            return null;
        }

        if (kinds > 1)
        {
            throw new UsageException("Give one of --text, --page-numbers, --watermark, --image, --barcode and --bates.");
        }

        PdfStamp stamp = Create(session, result);
        if (result.GetValue(_anchor) is { } anchor)
        {
            stamp = stamp with { Anchor = Anchor(anchor) };
        }

        if (result.GetValue(_offset) is { } offset)
        {
            (double x, double y) = Values.Pair(offset, "--offset");
            stamp = stamp with { Offset = new PdfPoint(x, y) };
        }

        if (result.GetValue(_tile) is { } tile)
        {
            (double x, double y) = tile.Contains(',', StringComparison.Ordinal) ? Values.Pair(tile, "--tile") : (Values.Points(tile, "--tile"), Values.Points(tile, "--tile"));
            stamp = stamp with { Tile = x >= 0 && y >= 0 ? new PdfPoint(x, y) : throw new UsageException("--tile gaps must be zero or more.") };
        }

        return stamp with
        {
            FontSize = result.GetValue(_fontSize) ?? stamp.FontSize,
            Color = result.GetValue(_color) is { } color ? Values.Color(color, "--color") : stamp.Color,
            Opacity = result.GetValue(_opacity) is double opacity ? opacity is >= 0 and <= 1 ? opacity : throw new UsageException("--opacity runs from 0 to 1.") : stamp.Opacity,
            Rotation = result.GetValue(_rotation) ?? stamp.Rotation,
            Under = result.GetValue(_under) || stamp.Under,
            Layer = result.GetValue(_layer) ?? stamp.Layer,
        };
    }

    private PdfStamp Create(EgapSession session, ParseResult result)
    {
        if (result.GetValue(_text) is { } text)
        {
            return PdfStamp.Text(text);
        }

        if (result.GetValue(_pageNumbers))
        {
            return PdfStamp.Text("Page {page} of {total-pages}");
        }

        if (result.GetValue(_watermark) is { } watermark)
        {
            return PdfStamp.Watermark(watermark);
        }

        if (result.GetValue(_bates) is { } prefix)
        {
            // One sequence for the whole command, so the numbers run on from one file of a batch to the next.
            return PdfStamp.Bates(new PdfBatesSequence(prefix, result.GetValue(_batesDigits) ?? 6, result.GetValue(_batesStart) ?? 1));
        }

        double width = result.GetValue(_width) is { } w ? Values.Points(w, "--width") : throw new UsageException("An image or barcode stamp needs --width, such as 40mm.");
        if (result.GetValue(_image) is { } file)
        {
            Raster image = Picture(session.ResolvePath(file), width);
            double height = result.GetValue(_height) is { } h ? Values.Points(h, "--height") : width * image.Height / image.Width;
            return PdfStamp.Image(image, width, height);
        }

        string spec = result.GetValue(_barcode)!;
        int colon = spec.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !Enum.TryParse(spec[..colon].Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out BarcodeFormat format) || format is BarcodeFormat.None or BarcodeFormat.Linear or BarcodeFormat.Matrix or BarcodeFormat.All)
        {
            throw new UsageException($"--barcode '{spec}' is not format:data with a format of qr, data-matrix, pdf417, aztec, code128, code39, itf, ean13, ean8, upc-a or upc-e.");
        }

        Barcode barcode = Barcode.Create(format, spec[(colon + 1)..]);
        double barHeight = result.GetValue(_height) is { } bh ? Values.Points(bh, "--height") : format is BarcodeFormat.Qr or BarcodeFormat.DataMatrix or BarcodeFormat.Aztec ? width : width / 3;
        return PdfStamp.Barcode(barcode, width, barHeight);
    }

    /// <summary>
    /// The stamp with <c>{file}</c> filled from the input's name. A document opened from memory (<c>--in-place</c>) or made
    /// by <c>convert</c> carries no file name of its own.
    /// </summary>
    public static PdfStamp ForFile(PdfStamp stamp, InputFile input)
    {
        if (stamp.Template is not { } template || input.Path is not { } path)
        {
            return stamp;
        }

        // A brace in the file's name is doubled, so that it is not read as a placeholder.
        string name = Path.GetFileName(path).Replace("{", "{{", StringComparison.Ordinal);
        string filled = FilePlaceholder().Replace(template, match => match.Value == "{{" ? match.Value : name);
        return filled == template ? stamp : stamp with { Template = filled };
    }

    [GeneratedRegex(@"\{\{|\{file(?::[^}]*)?\}")]
    private static partial Regex FilePlaceholder();

    /// <summary>An image file's pixels; an SVG drawing is drawn at 300 dpi for the width it is stamped at.</summary>
    private static Raster Picture(string path, double width)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".svg" or ".svgz"))
        {
            return Raster.Load(path);
        }

        using FileStream stream = File.OpenRead(path);
        int pixels = (int)Math.Clamp(Math.Round(width * 300 / 72), 1, 8192);
        return SvgDocument.Load(stream).Rasterize<Rgba8>(new SvgRenderOptions { Width = pixels });
    }

    private static StampAnchor Anchor(string text)
    {
        return text switch
        {
            "top-left" => StampAnchor.TopLeft,
            "top-center" => StampAnchor.TopCenter,
            "top-right" => StampAnchor.TopRight,
            "middle-left" => StampAnchor.MiddleLeft,
            "center" => StampAnchor.Center,
            "middle-right" => StampAnchor.MiddleRight,
            "bottom-left" => StampAnchor.BottomLeft,
            "bottom-center" => StampAnchor.BottomCenter,
            "bottom-right" => StampAnchor.BottomRight,
            _ => throw new UsageException($"--anchor '{text}' is not top-left, top-center, top-right, middle-left, center, middle-right, bottom-left, bottom-center or bottom-right."),
        };
    }
}
