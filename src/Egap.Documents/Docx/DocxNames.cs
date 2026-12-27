using System.Globalization;
using System.Xml.Linq;

namespace Egap.Documents.Docx;

/// <summary>The XML namespaces DOCX uses, in their transitional spelling.</summary>
internal static class Ns
{
    public static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    public static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    public static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    public static readonly XNamespace Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    public static readonly XNamespace Asvg = "http://schemas.microsoft.com/office/drawing/2016/SVG/main";

    /// <summary>Egap's own extension to a picture's blip: the PDF file a PDF picture shows, kept beside its PNG.</summary>
    public static readonly XNamespace EgapPdf = "urn:egap:drawing:pdf";

    /// <summary>The <c>a:ext</c> URI of Egap's PDF extension; readers that do not know it skip it, as DrawingML lets them.</summary>
    public const string EgapPdfExtension = "{5E0C7D2B-8A4F-4C1E-9B36-2F7A1D9E4C58}";

    /// <summary>The relationship type from a part to the PDF file a PDF picture keeps.</summary>
    public const string EgapPdfRelationship = "urn:egap:relationships:pdf";
    public static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    public static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    public static readonly XNamespace O = "urn:schemas-microsoft-com:office:office";
    public static readonly XNamespace W10 = "urn:schemas-microsoft-com:office:word";
    public static readonly XNamespace W14 = "http://schemas.microsoft.com/office/word/2010/wordml";
    public static readonly XNamespace W15 = "http://schemas.microsoft.com/office/word/2012/wordml";
    public static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    public static readonly XNamespace Wpg = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
    public static readonly XNamespace Wp14 = "http://schemas.microsoft.com/office/word/2010/wordprocessingDrawing";
    public static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    public static readonly XNamespace Cx1 = "http://schemas.microsoft.com/office/drawing/2015/9/8/chartex";
    public static readonly XNamespace Cx2 = "http://schemas.microsoft.com/office/drawing/2015/10/21/chartex";
    public static readonly XNamespace Cx4 = "http://schemas.microsoft.com/office/drawing/2016/5/10/chartex";
    public static readonly XNamespace Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    public static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    public static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    public static readonly XNamespace DcTerms = "http://purl.org/dc/terms/";
    public static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    public static readonly XNamespace Xml = XNamespace.Xml;

    /// <summary>The namespaces the reader understands, for markup compatibility choices.</summary>
    public static bool Understood(string ns)
    {
        return ns == W.NamespaceName || ns == R.NamespaceName || ns == Wp.NamespaceName || ns == A.NamespaceName || ns == Pic.NamespaceName
            || ns == Wps.NamespaceName || ns == Wp14.NamespaceName || ns == V.NamespaceName || ns == O.NamespaceName || ns == M.NamespaceName
            || ns == W14.NamespaceName || ns == Cx1.NamespaceName || ns == Cx2.NamespaceName || ns == Cx4.NamespaceName || ns == Wpg.NamespaceName;
    }
}

/// <summary>DOCX's units and simple types: twips, half-points, eighths of a point, EMUs, on and off.</summary>
internal static class DocxUnits
{
    public const double Twip = 1 / 20.0;
    public const double HalfPoint = 0.5;
    public const double EighthPoint = 1 / 8.0;
    public const double Emu = 1 / 12700.0;

    /// <summary>ST_OnOff: absent value or true, 1, on mean on; false, 0, off mean off.</summary>
    public static bool OnOff(XElement element)
    {
        string? value = (string?)element.Attribute(Ns.W + "val");
        return value is null or "true" or "1" or "on";
    }

    /// <summary>A twips measure (or one with units: pt, in, cm, mm, pc, pi) in points, or null; null too when it is too large to hold.</summary>
    public static double? Points(string? value, double unit = Twip)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = value.Trim();
        (string Suffix, double Factor)[] units = [("pt", 1), ("in", 72), ("cm", 72 / 2.54), ("mm", 72 / 25.4), ("pc", 12), ("pi", 12)];
        foreach ((string suffix, double factor) in units)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && double.TryParse(value[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out double withUnit) && double.IsFinite(withUnit * factor))
            {
                return withUnit * factor;
            }
        }

        // Dividing by the whole number of units per point keeps 1701 twips at 85.05 exactly, where multiplying by 0.05 does not.
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number / Math.Round(1 / unit) : null;
    }

    /// <summary>
    /// A measure in the file's own unit (twips by default, or half-points), as the Word property stream takes it; one
    /// with units (pt, in, cm, mm, pc, pi) is converted to it. Null when it is not a number.
    /// </summary>
    public static double? Raw(string? value, double unit = Twip)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            return double.IsFinite(number) ? number : null;
        }

        return Points(value, unit) is double points && double.IsFinite(points * Math.Round(1 / unit)) ? points * Math.Round(1 / unit) : null;
    }

    /// <summary>An integer attribute, or null.</summary>
    public static int? Int(string? value)
    {
        return value is not null && long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)
            ? (int)Math.Clamp(number, int.MinValue, int.MaxValue) : null;
    }

    /// <summary>Points as twips text.</summary>
    public static string Twips(double points)
    {
        return Math.Round(points * 20).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Points as half-points text.</summary>
    public static string HalfPoints(double points)
    {
        return Math.Round(points * 2).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Points as EMU text.</summary>
    public static string Emus(double points)
    {
        return Math.Round(points * 12700).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The w:val attribute of an element.</summary>
    public static string? Val(this XElement? element)
    {
        return (string?)element?.Attribute(Ns.W + "val");
    }

    /// <summary>A w: attribute's value.</summary>
    public static string? W(this XElement element, string name)
    {
        return (string?)element.Attribute(Ns.W + name);
    }
}

/// <summary>
/// On the element of a bookmark, comment range or permission range mark that sat between blocks, rows or cells: where the
/// reader put the mark. It holds no node, since copies of the document share the element and each has marks of its own.
/// </summary>
internal sealed class HoistedMark
{
    /// <summary>
    /// The w:p of the paragraph that took the mark, or what stands for one not read from a w:p; null when none did.
    /// </summary>
    public XElement? Home { get; set; }

    /// <summary>Whether <paramref name="mark"/> is still in the paragraph the reader put it in.</summary>
    public bool IsHome(Inline mark) =>
        mark.Parent is Paragraph { HasExtensions: true } paragraph
        && paragraph.Extensions.Get<DocxExtension>(DocxExtension.Format) is var kept
        && (kept?.Original ?? kept?.Snapshot as XElement) == Home;
}

/// <summary>
/// What the DOCX reader keeps on a node for the writer (Phase 6 design Q7): the element as read and the node's version at
/// the end of loading, so an unchanged node is written back exactly; the attributes and children the model does not map,
/// with their place, for a changed one.
/// </summary>
internal class DocxExtension
{
    public const string Format = "docx";

    /// <summary>The node's element as read.</summary>
    public XElement? Original { get; set; }

    /// <summary>The node's version when loading ended (a paragraph's or story's <c>Version</c>, a table's stamp).</summary>
    public long Version { get; set; } = -1;

    /// <summary>The part a header, footer or the document's main story came from, for the writer to reuse its name.</summary>
    public string? PartName { get; set; }

    /// <summary>For a block read from an mc:AlternateContent: that element, written back while the block is unchanged.</summary>
    public XElement? Wrapper { get; set; }

    /// <summary>The reading this came from, so a node imported from another document is written from the model.</summary>
    public DocxPackageData? Source { get; set; }

    /// <summary>For an inline read from inside a w:r (a tab, a field character, a drawing): that run's properties.</summary>
    public XElement? RunProperties { get; set; }

    /// <summary>Markup that sat between this block and the one before it (bookmarks, permission and move ranges).</summary>
    public List<XElement>? Before { get; set; }

    /// <summary>Markup that sat after this block at the end of its container.</summary>
    public List<XElement>? After { get; set; }

    /// <summary>
    /// For a mark the reader moved into a paragraph from between blocks, rows or cells: <see cref="Original"/> is its element,
    /// annotated with a <see cref="HoistedMark"/>, and the writer writes it from there.
    /// </summary>
    public bool Hoisted { get; set; }

    /// <summary>For an island: whether its markup sat inside a w:r.</summary>
    public bool InRun { get; set; }

    /// <summary>What the node held when loading ended, where its version cannot tell (a picture's image, a section's setup).</summary>
    public object? Snapshot { get; set; }

    /// <summary>The element's attributes the model does not map, such as w14:paraId and the rsids.</summary>
    public List<XAttribute>? Attributes { get; set; }

    /// <summary>Child elements the model does not map, each with the number of mapped children before it.</summary>
    public List<(int Index, XElement Element)>? Children { get; set; }

    /// <summary>Unmapped children of property elements (pPr, rPr, tblPr and the like), by the property element's name.</summary>
    public Dictionary<string, List<XElement>>? UnknownProperties { get; set; }

    public static DocxExtension Of(Node node)
    {
        DocxExtension? extension = node.Extensions.Get<DocxExtension>(Format);
        if (extension is null)
        {
            extension = new DocxExtension();
            node.Extensions.Set(Format, extension);
        }

        return extension;
    }

    /// <summary>The data of a new row or cell read from inside <paramref name="controls"/>.</summary>
    public static DocxExtension Of(Node node, XElement[]? controls)
    {
        if (controls is null)
        {
            return Of(node);
        }

        DocxWrappedExtension extension = new() { Controls = controls };
        node.Extensions.Set(Format, extension);
        return extension;
    }

    public void AddUnknownProperty(string container, XElement element)
    {
        UnknownProperties ??= [];
        if (!UnknownProperties.TryGetValue(container, out List<XElement>? list))
        {
            list = [];
            UnknownProperties[container] = list;
        }

        list.Add(element);
    }
}

/// <summary>
/// The data of a table row or cell read from inside content controls (or w:customXml). A type of its own, so that the other
/// nodes carry no field for it.
/// </summary>
internal sealed class DocxWrappedExtension : DocxExtension
{
    /// <summary>Those elements, outermost first.</summary>
    public required XElement[] Controls { get; init; }
}

/// <summary>
/// What the DOCX reader keeps on the document for the writer: the package as read (unknown parts, macros, custom XML and
/// relationships go back from here), the main part's name and the formatting version when loading ended, so unchanged
/// styles, numbering and settings parts are written back as they were.
/// </summary>
internal sealed class DocxPackageData
{
    public required OpcPackage Package { get; init; }

    /// <summary>Whether marks that sat between blocks, rows or cells were moved into paragraphs.</summary>
    public bool HasHoistedMarks { get; set; }

    public required string MainPartName { get; init; }

    public required string MainContentType { get; init; }

    /// <summary>The main part's root element as read, without children: its namespace declarations and attributes.</summary>
    public XElement? MainRoot { get; set; }

    /// <summary>The document's background (w:background), kept as read.</summary>
    public XElement? Background { get; set; }

    /// <summary>The page colour the background gave when read: the background is written back as read while it is unchanged.</summary>
    public DocumentColor? BackgroundColor { get; set; }

    /// <summary>The fill effect read from the background, kept to tell whether the page colour was set since.</summary>
    public DrawingML.PageFill? BackgroundFill { get; set; }

    /// <summary>Other children of the main part's root after the body (a second body in a damaged file), kept as read.</summary>
    public List<XElement> RootExtras { get; } = [];

    /// <summary>The document's <see cref="Document.FormattingVersion"/> when loading ended.</summary>
    public long FormattingVersion { get; set; } = -1;

    /// <summary>Each style's element as read, by style id.</summary>
    public Dictionary<string, XElement> Styles { get; } = new(StringComparer.Ordinal);

    /// <summary>The note stories Word keeps outside the text (separators and continuation notices), by part.</summary>
    public List<XElement> SpecialNotes { get; } = [];

    /// <summary>The largest w:id in the story parts, so ids the writer gives new revisions do not repeat kept ones.</summary>
    public int MaxMarkupId { get; set; }

    /// <summary>Notes and comments no reference in the text points at, kept for the writer to put back.</summary>
    public List<XElement> Unreferenced { get; } = [];

    /// <summary>The embedded fonts as read, to tell which were added or removed since.</summary>
    public EmbeddedFont[] EmbeddedFonts { get; set; } = [];

    /// <summary>Parts the reader mapped into the model, which the writer writes from the model.</summary>
    public HashSet<string> MappedParts { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static DocxPackageData? Of(Document document)
    {
        return document.Extensions.Get<DocxPackageData>(DocxExtension.Format);
    }
}

/// <summary>What a picture showed when it was read, so the writer can tell whether it changed.</summary>
internal sealed record PictureState(ImageData Image, double Width, double Height, string? Title, string? Description, FloatingPlacement? Floating, string? SourceUrl,
    (double, double, double, double) Crop)
{
    public static PictureState Of(Picture picture)
    {
        return new PictureState(picture.Image, picture.Width, picture.Height, picture.Title, picture.Description, picture.Floating, picture.SourceUrl, picture.Crop);
    }

    public bool Matches(Picture picture)
    {
        return ReferenceEquals(Image, picture.Image) && this == Of(picture) with { Image = Image };
    }
}

/// <summary>What a shape showed when it was read, so the writer can tell whether only its text changed.</summary>
internal sealed record ShapeState(ShapeKind Kind, double Width, double Height, DocumentColor? Fill, Border? Outline, FloatingPlacement? Floating, double Rotation, string? Title, string? Description,
    double CornerRadius, BoxShadow? Shadow, (double, double, double, double)? TextInsets, bool FitToText,
    VerticalAlignment TextVerticalAlignment)
{
    public static ShapeState Of(Shape shape)
    {
        return new ShapeState(shape.Kind, shape.Width, shape.Height, shape.Fill, shape.Outline, shape.Floating, shape.Rotation, shape.Title, shape.Description,
            shape.CornerRadius, shape.Shadow, shape.TextInsets, shape.FitToText, shape.TextVerticalAlignment);
    }
}

/// <summary>What a content control held when it was read: its properties and its child nodes.</summary>
internal sealed record ControlState(ContentControlKind Kind, string? Tag, string? Title, bool LockContents, bool LockControl, bool ShowingPlaceholder, bool? IsChecked, IReadOnlyList<string>? Items, Node[] Children)
{
    public static ControlState Of(ContentControlProperties properties, IEnumerable<Node> children)
    {
        return new ControlState(properties.Kind, properties.Tag, properties.Title, properties.LockContents, properties.LockControl, properties.ShowingPlaceholder, properties.IsChecked, properties.Items, [.. children]);
    }

    public bool Matches(ContentControlProperties properties, IEnumerable<Node> children)
    {
        ControlState now = Of(properties, children);
        return now with { Children = Children } == this && Children.SequenceEqual(now.Children);
    }
}

/// <summary>The tracked changes Word records that the document model does not list: DOCX keeps their markup.</summary>
internal static class UnlistedChanges
{
    /// <summary>What an element of this name tracks a change of, or null for another element.</summary>
    public static string? What(string localName) => localName switch
    {
        "tblPrChange" => "a table's properties",
        "tblPrExChange" => "a row's table properties",
        "tblGridChange" => "a table's column widths",
        "trPrChange" => "a row's properties",
        "tcPrChange" => "a cell's properties",
        "cellIns" or "cellDel" or "cellMerge" => "cells inserted, deleted or merged",
        "sectPrChange" => "a section's properties",
        "rPrChange" => "a paragraph mark's formatting",
        _ => null,
    };

    /// <summary>
    /// Takes the markup of the changes out of a part's XML, as accepting them leaves it; a run's own formatting change is
    /// one the model lists, so only a paragraph mark's goes.
    /// </summary>
    /// <returns>Whether there was any.</returns>
    public static bool Accept(XElement root)
    {
        List<XElement> changes = [.. root.Descendants().Where(e => e.Name.Namespace == Ns.W && What(e.Name.LocalName) is not null
            && (e.Name.LocalName != "rPrChange" || e.Parent?.Parent?.Name == Ns.W + "pPr"))];
        changes.ForEach(e => e.Remove());
        return changes.Count > 0;
    }
}
