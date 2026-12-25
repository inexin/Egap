using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

using Egami;
using Egami.Drawing;

namespace Egap.Pdf.Xps;

/// <summary>
/// An XPS or OpenXPS document as a PDF document: the fixed document sequence's documents and pages (ECMA-388 10), each page
/// drawn onto a PDF page by <see cref="XpsPageRenderer"/>.
/// </summary>
internal sealed class XpsConverter : IDisposable
{
    /// <summary>PDF points in one XPS unit, 1/96 inch.</summary>
    /// <summary>How far past the page a box may be and still count: what adding its numbers may be off by.</summary>
    private const double BoxTolerance = 1e-6;

    private const float Points = 72f / 96;

    private readonly XpsPackage package;
    private readonly HashSet<(PdfWarningCode, string)> reported = [];

    // What drawing may still cost, roughly in bytes: see Spend.
    private long allowance = 8_000_000;

    // The document structure and story fragments parts read, each with its size; a part may be named many times over.
    private readonly Dictionary<string, (XElement? Root, int Length)> documentStructures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (XElement? Root, int Length)> storyFragments = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationToken cancellationToken;

    private XpsConverter(XpsPackage package, PdfDocument pdf, XpsDialect dialect, CancellationToken cancellationToken)
    {
        this.cancellationToken = cancellationToken;
        this.package = package;
        Pdf = pdf;
        Dialect = dialect;
    }

    public PdfDocument Pdf { get; }

    public XpsDialect Dialect { get; }

    public XpsPackage Package => package;

    /// <summary>What pages share: fonts, pictures and remote resource dictionaries, by part.</summary>
    public XpsAssets Assets { get; private set; } = null!;

    /// <summary>The colours and colour profiles.</summary>
    public XpsInks Inks { get; private set; } = null!;

    private XpsNavigation? navigation;
    private XpsStructure? structure;

    public static PdfDocument Convert(ReadOnlyMemory<byte> data, PdfXpsOptions options, CancellationToken cancellationToken)
    {
        XpsPackage package = XpsPackage.Open(data, cancellationToken);
        PdfDocument? pdf = null;
        try
        {
            (XpsDialect dialect, string start) = Start(package);
            pdf = PdfDocument.Create();
            using XpsConverter converter = new(package, pdf, dialect, cancellationToken);
            converter.Assets = new XpsAssets(converter);
            converter.Inks = new XpsInks(converter);
            converter.Run(start, options, cancellationToken);
            converter.FinishFonts();
            foreach (string part in package.Damaged)
            {
                converter.Warn(PdfWarningCode.XpsContentSkipped, $"The part {part} is not well-formed XML, or has a DTD; what it says was left out.");
            }
            return pdf;
        }
        catch
        {
            pdf?.Dispose();
            package.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Assets?.Dispose();
        package.Dispose();
    }

    /// <summary>Records a warning, each message once.</summary>
    public void Warn(PdfWarningCode code, string message)
    {
        if (reported.Add((code, message)))
        {
            Pdf.Log.Add(code, message);
        }
    }

    /// <summary>
    /// Takes the cost of drawing something, roughly in bytes of output, from what the document may cost: eight million and
    /// four for each byte of markup read. Markup that is drawn once stays far within it; a small file that has the same
    /// content drawn over and over, through references to resources, runs out, and what is left is not drawn.
    /// </summary>
    public bool Spend(long cost)
    {
        allowance -= cost;
        if (allowance >= 0)
        {
            return true;
        }

        Warn(PdfWarningCode.XpsContentSkipped, "The document repeats its content too many times over; the rest of the repeats were left out.");
        return false;
    }

    /// <summary>A part of pages' markup; null, with a warning, when it cannot be read.</summary>
    public XElement? Markup(string part, string rootName) => Xml(part, XName.Get(rootName, Dialect.Markup), Dialect.Understood);

    /// <summary>A part's XML, with markup compatibility applied; null, with a warning, when it cannot be read.</summary>
    public XElement? Xml(string part, XName rootName, IReadOnlyCollection<string> understood) => Xml(part, rootName, understood, out _);

    private XElement? Xml(string part, XName rootName, IReadOnlyCollection<string> understood, out int length)
    {
        length = 0;
        if (package.Read(part) is not { } data)
        {
            Warn(PdfWarningCode.XpsContentSkipped, $"The part {part} is missing or damaged.");
            return null;
        }

        try
        {
            length = data.Length;
            allowance += 4L * data.Length;
            XElement root = XpsMarkup.Load(data, understood, cancellationToken);
            if (root.Name == rootName)
            {
                return root;
            }

            Warn(PdfWarningCode.XpsContentSkipped, $"The part {part} is not a {rootName.LocalName}.");
        }
        catch (XmlException e)
        {
            Warn(PdfWarningCode.XpsContentSkipped, $"The part {part} is not well-formed XML: {e.Message}");
        }

        return null;
    }

    /// <summary>
    /// A part of the documentstructure namespace, read once. Naming it again costs its size of the drawing allowance, since
    /// what it says is gone through again; <see langword="null"/> when that is used up.
    /// </summary>
    private XElement? Shared(Dictionary<string, (XElement? Root, int Length)> read, string part, string rootName)
    {
        if (read.TryGetValue(part, out (XElement? Root, int Length) known))
        {
            return known.Root is not null && Spend(known.Length) ? known.Root : null;
        }

        XNamespace ns = Dialect.Markup + "/documentstructure";
        XElement? root = Xml(part, ns + rootName, [ns.NamespaceName, XNamespace.Xml.NamespaceName], out int length);
        read[part] = (root, length);
        return root;
    }

    /// <summary>
    /// Writes the fonts' subsets, so that the text reads before the document is saved. A font too damaged for one is left
    /// without its program, and the others still written.
    /// </summary>
    private void FinishFonts()
    {
        // A font is written once, so each round goes past the one that failed before it.
        for (int i = 0; i < 1000; i++)
        {
            try
            {
                Pdf.WrittenResources.Finish();
                return;
            }
            catch (EgamiException)
            {
                Warn(PdfWarningCode.XpsContentSkipped, "A font is damaged and could not be embedded; its text may not show.");
            }
        }
    }

    /// <summary>The dialect and the fixed document sequence, from the package's StartPart relationship (ECMA-388 9.1.1).</summary>
    private static (XpsDialect Dialect, string Start) Start(XpsPackage package)
    {
        foreach (XpsRelationship relationship in package.Relationships("/"))
        {
            foreach (XpsDialect dialect in (XpsDialect[])[XpsDialect.Microsoft, XpsDialect.OpenXps])
            {
                if (relationship.Type == dialect.StartPart)
                {
                    return (dialect, relationship.Target);
                }
            }
        }

        throw XpsPackage.NotXps("the package has no fixed document sequence.");
    }

    private void Run(string start, PdfXpsOptions options, CancellationToken cancellationToken)
    {
        (List<string> pages, List<XpsDocumentPart> documents) = Pages(start, cancellationToken);
        if (pages.Count == 0)
        {
            throw XpsPackage.NotXps("it has no pages.");
        }
        if (package.Relationships("/").Any(r => r.Type == "http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/origin"))
        {
            Warn(PdfWarningCode.XpsFeatureIgnored, "The document has digital signatures; they were not checked and the PDF does not carry them.");
        }

        IReadOnlyList<int> wanted = (options.Pages ?? PdfPageRange.All).Resolve(pages.Count);
        if (options.Links || options.Outline)
        {
            navigation = new XpsNavigation(this, start, pages, documents);
        }

        Dictionary<int, XElement> structures = [];
        for (int i = 0; i < documents.Count && (options.Outline || options.Structure); i++)
        {
            if (DocumentStructure(documents[i].Part) is { } found)
            {
                structures[i] = found;
                if (options.Outline)
                {
                    navigation!.Outline(found, found.Annotation<string>()!);
                }
            }
        }

        // A document is tagged when any of its pages says what its content is.
        if (options.Structure && wanted.Any(i => Related(pages[i], "storyfragments") is not null))
        {
            structure = new XpsStructure(this);
            foreach ((int document, XElement found) in structures)
            {
                structure.Stories(found, document);
            }

            // The fragments are read first, so that each story goes on in the order it says (16.1.1).
            foreach (int index in wanted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int document = documents.FindLastIndex(d => d.First <= index);
                if (Related(pages[index], "storyfragments") is { } fragments
                    && Shared(storyFragments, fragments, "StoryFragments") is { } stories)
                {
                    structure.Fragments(stories, index, document, index - documents[document].First + 1);
                }
            }

            structure.Build();
        }

        foreach (int index in wanted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Page(pages[index], index, cancellationToken);
        }

        structure?.Finish(cancellationToken);
        navigation?.Finish(options.Links, options.Outline);
        XpsNavigation.Metadata(this);
    }

    /// <summary>The part a relationship of a kind in the document's dialect leads to (ECMA-388 16.1).</summary>
    private string? Related(string part, string kind) =>
        package.Relationships(part).FirstOrDefault(r => r.Type == Dialect.Markup + "/" + kind).Target;

    private XElement? DocumentStructure(string document)
    {
        if (Related(document, "documentstructure") is not { } part || Shared(documentStructures, part, "DocumentStructure") is not { } root)
        {
            return null;
        }

        // What its references are relative to.
        if (root.Annotation<string>() is null)
        {
            root.AddAnnotation(part);
        }
        return root;
    }

    /// <summary>The page parts, in the order of the documents and their pages.</summary>
    private (List<string> Pages, List<XpsDocumentPart> Documents) Pages(string start, CancellationToken cancellationToken)
    {
        List<XpsDocumentPart> documents = [];
        XElement sequence = Markup(start, "FixedDocumentSequence") ?? throw XpsPackage.NotXps("its fixed document sequence cannot be read.");
        List<string> pages = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (XElement reference in sequence.Elements(sequence.Name.Namespace + "DocumentReference"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = XpsPackage.Resolve(start, (string?)reference.Attribute("Source") ?? "");

            // A document or page may be referred to once only (M3.3, M3.6).
            if (!seen.Add(name))
            {
                Warn(PdfWarningCode.XpsContentSkipped, $"The document {name} is referred to twice; it was used once.");
                continue;
            }

            if (Markup(name, "FixedDocument") is not { } document)
            {
                continue;
            }

            XpsDocumentPart part = new(name, pages.Count);
            XNamespace ns = document.Name.Namespace;
            foreach (XElement content in document.Elements(ns + "PageContent"))
            {
                string page = XpsPackage.Resolve(name, (string?)content.Attribute("Source") ?? "");
                if (!seen.Add(page))
                {
                    Warn(PdfWarningCode.XpsContentSkipped, $"The page {page} is referred to twice; it was used once.");
                    continue;
                }

                foreach (XElement target in content.Elements(ns + "PageContent.LinkTargets").Elements(ns + "LinkTarget"))
                {
                    if ((string?)target.Attribute("Name") is { Length: > 0 } listed)
                    {
                        part.LinkTargets.TryAdd(listed, pages.Count);
                    }
                }

                pages.Add(page);
            }

            part.Count = pages.Count - part.First;
            documents.Add(part);
        }

        return (pages, documents);
    }

    private void Page(string part, int index, CancellationToken cancellationToken)
    {
        XElement? root = Markup(part, "FixedPage");
        double width = XpsValues.Number((string?)root?.Attribute("Width"), 0);
        double height = XpsValues.Number((string?)root?.Attribute("Height"), 0);
        if (width < 1 || height < 1)
        {
            if (root is not null)
            {
                Warn(PdfWarningCode.XpsContentSkipped, string.Create(CultureInfo.InvariantCulture, $"The page {part} has no valid size; US Letter was used."));
            }

            (width, height) = (816, 1056);
        }

        // The bleed box holds the whole page and may reach past it; anything else is ignored (10.3).
        double[] bleed = XpsValues.Numbers((string?)root?.Attribute("BleedBox"), 4) is [<= 0, <= 0, _, _] b
            && b[2] >= width - b[0] - BoxTolerance && b[3] >= height - b[1] - BoxTolerance ? b : [0, 0, width, height];
        double left = -bleed[0] * Points, top = -bleed[1] * Points;
        double mediaWidth = bleed[2] * Points, mediaHeight = bleed[3] * Points;
        PdfRectangle media = new(0, 0, mediaWidth, mediaHeight);
        PdfRectangle trim = new(left, mediaHeight - top - (height * Points), left + (width * Points), mediaHeight - top);
        PdfPage page = Pdf.Pages.AddBlank(media);
        if (trim != media)
        {
            page.BleedBox = media;
            page.TrimBox = trim;
            page.CropBox = trim;
        }

        if (XpsValues.Numbers((string?)root?.Attribute("ContentBox"), 4) is [>= 0, >= 0, >= 0, >= 0] c
            && c[0] < width && c[1] < height && c[2] <= width - c[0] + BoxTolerance && c[3] <= height - c[1] + BoxTolerance)
        {
            page.ArtBox = new PdfRectangle(trim.Left + (c[0] * Points), trim.Top - ((c[1] + c[3]) * Points), trim.Left + ((c[0] + c[2]) * Points), trim.Top - (c[1] * Points));
        }

        navigation?.Drawn(index, page);
        if (root is null)
        {
            return;
        }

        // The document's language is the first one a page gives.
        if ((string?)root.Attribute(XNamespace.Xml + "lang") is { Length: > 0 and < 64 } language && language != "und")
        {
            if (!Pdf.Catalog.ContainsKey("Lang"))
            {
                Pdf.Catalog["Lang"] = PdfString.FromText(language);
            }

            if (structure is not null)
            {
                structure.Root.Language ??= language;
            }
        }

        Dictionary<string, XpsTag>? names = structure?.Names(index);

        using PdfCanvas canvas = new(page);
        canvas.RunsCarryOwnText = true;
        canvas.Concat(Matrix3x2.CreateScale(Points));
        XpsPageMarks? marks = navigation is null && structure is null ? null : new(canvas, page, index, navigation, structure, names);
        new XpsPageRenderer(this, canvas, cancellationToken, marks).Page(root, part);
        Assets.Release(root);
        foreach (PdfWarning warning in canvas.Warnings)
        {
            Warn(warning.Code, warning.Message);
        }
    }
}
