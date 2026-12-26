using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>What a PDF's outline (its bookmarks pane) is built from.</summary>
public enum OutlineFrom
{
    /// <summary>No outline.</summary>
    None,

    /// <summary>Paragraphs with an outline level (the heading styles), nested by level.</summary>
    Headings,

    /// <summary>The document's bookmarks, in document order, leaving out hidden ones (names starting with an underscore).</summary>
    Bookmarks,
}

/// <summary>Whether the blank pages a layout adds go into the PDF.</summary>
public enum BlankPageMode
{
    /// <summary>Every page is written, the inserted blank pages too, as Word and LibreOffice do.</summary>
    Keep,

    /// <summary>
    /// The blank pages the layout added so a section starts on an odd or even page (<see cref="PageLayout.IsInserted"/>)
    /// are left out. A page the document itself leaves empty, such as one between two page breaks, stays.
    /// </summary>
    Omit,
}

/// <summary>How a flow document is saved as PDF (Phase 6 design Q2, Build Plan task 22).</summary>
public sealed record PdfExportOptions
{
    /// <summary>The options with every default.</summary>
    public static PdfExportOptions Default { get; } = new();

    /// <summary>How the document is laid out (fonts); the defaults when <see langword="null"/>.</summary>
    public LayoutOptions? Layout { get; init; }

    /// <summary>
    /// How tracked changes show in the PDF: as if accepted (<see cref="RevisionView.Final"/>, the default, unless
    /// <see cref="Layout"/> asks for another view), marked up in their authors' colours with change bars
    /// (<see cref="RevisionView.Markup"/>), or as if rejected (<see cref="RevisionView.Original"/>). A view other than
    /// <see cref="RevisionView.Final"/> here wins over the one in <see cref="Layout"/>.
    /// </summary>
    public RevisionView RevisionView { get; init; }

    /// <summary>
    /// Which tracked changes <see cref="RevisionView.Markup"/> shows in balloons instead of in the text, as Word's Balloons
    /// choices do; none by default. A choice other than <see cref="RevisionBalloons.Inline"/> here wins over the one in
    /// <see cref="Layout"/>.
    /// </summary>
    public RevisionBalloons RevisionBalloons { get; init; }

    /// <summary>
    /// Whether the PDF is tagged: a structure tree from the model (headings, paragraphs, lists, tables, figures with their
    /// alternative text, notes, links), with headers, footers and borders as artifacts. Always on for PDF/A level a and for
    /// <see cref="UniversalAccessibility"/>.
    /// </summary>
    public bool Tagged { get; init; }

    /// <summary>What the outline is built from; headings by default.</summary>
    public OutlineFrom Outline { get; init; } = OutlineFrom.Headings;

    /// <summary>
    /// Whether the pages are drawn on the document's <see cref="Document.PageColor"/> (and the fill effect a DOCX background
    /// gives it), under everything else and marked as an artifact in a tagged PDF; on by default. False writes white pages,
    /// as Word does unless its "Print background colors and images" option is on. False in <see cref="Layout"/>'s
    /// <see cref="LayoutOptions.DrawPageColor"/> leaves them white too.
    /// </summary>
    public bool DrawPageColor { get; init; } = true;

    /// <summary>Whether hyperlinks (and HYPERLINK fields) become link annotations; on by default.</summary>
    public bool Links { get; init; } = true;

    /// <summary>Whether bookmarks become named destinations, so links from outside can open the PDF at them; on by default.</summary>
    public bool NamedDestinations { get; init; } = true;

    /// <summary>
    /// Whether form controls become PDF form fields at their laid-out place: HTML inputs, check boxes, radio buttons,
    /// selects and text areas, and DOCX plain text, date, drop-down list, combo box and check box content controls. Each
    /// field is named by the control's tag (an HTML name) and starts with its value; the control's own text is taken out of
    /// the page. Off by default.
    /// </summary>
    public bool FormFields { get; init; }

    /// <summary>The PDF/A part and level the file is written to, with Phase 5's writer rules; none by default.</summary>
    public PdfAConformance Conformance { get; init; }

    /// <summary>Whether the file claims PDF/UA-1 (and is tagged); off by default.</summary>
    public bool UniversalAccessibility { get; init; }

    /// <summary>The document's language (a BCP 47 tag such as "en-US"); the default text language of its styles when <see langword="null"/>.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// How the document's comments go into the PDF: left out by default, or as annotations any PDF viewer shows, with
    /// replies and resolved state; <see cref="PdfToDocument"/> reads them back as comments.
    /// </summary>
    public PdfCommentMode Comments { get; init; }

    /// <summary>Whether resolved comments are written too (marked <c>Completed</c>); on by default.</summary>
    public bool IncludeResolvedComments { get; init; } = true;

    /// <summary>
    /// Whether a DOCX of the document is embedded as the PDF's source (an associated file at the catalog's <c>/AF</c> with
    /// <c>AFRelationship /Source</c>), making a hybrid PDF that <see cref="PdfToDocument"/> opens again as the document instead of
    /// analysing its pages. Off by default. PDF/A-1 and PDF/A-2 do not allow it: the export throws an
    /// <see cref="ArgumentException"/> with them; PDF/A-3, PDF/A-4f and no PDF/A do. Redacting the PDF later removes the copy.
    /// The copy holds the whole document, so the export throws an <see cref="ArgumentException"/> when <see cref="Pages"/>
    /// leaves any page out; a range that covers every page works.
    /// </summary>
    public bool EmbedSource { get; init; }

    /// <summary>
    /// Whether a picture that carries a georeference, such as a GeoTIFF, keeps its coordinates: the page gets a geospatial
    /// viewport (ISO 32000-2, 12.10) over the picture as it is drawn, cropped, scaled, turned or mirrored, so map viewers show
    /// latitude and longitude over it. On by default. A coordinate reference system Egap cannot register leaves the picture
    /// without coordinates, with a <see cref="PdfWarningCode.GeoReferenceNotKept"/> warning in <see cref="PdfDocument.Warnings"/>.
    /// </summary>
    public bool KeepGeoReference { get; init; } = true;

    /// <summary>
    /// The pages to write, such as <c>PdfPageRange.Parse("1-3,8,z")</c>; every page when <see langword="null"/> (the default).
    /// Pages are counted as laid out (the first page is 1), before <see cref="BlankPages"/> leaves any out, and are written in
    /// the order chosen, each once. Links, named destinations and outline entries that lead to a page not written are left
    /// out. When pages are left out, the PDF gets page labels, so a viewer shows each page's printed number.
    /// </summary>
    /// <remarks>
    /// The export throws an <see cref="ArgumentOutOfRangeException"/> when the range names a page the document does not have,
    /// and an <see cref="ArgumentException"/> when it chooses no page, or leaves a page out while <see cref="EmbedSource"/> is on.
    /// </remarks>
    public PdfPageRange? Pages { get; init; }

    /// <summary>
    /// Whether the blank pages the layout adds before a section that starts on an odd or even page are written;
    /// <see cref="BlankPageMode.Keep"/> by default. With <see cref="BlankPageMode.Omit"/> the other pages keep their numbers:
    /// page fields such as PAGE and NUMPAGES count the laid-out pages, and page labels make a viewer show those numbers.
    /// </summary>
    public BlankPageMode BlankPages { get; init; }

    /// <summary>
    /// Stamps drawn on the new PDF after its pages (see <see cref="PdfStamp"/>): a watermark, page numbers, a Bates number,
    /// an image or another page, marked as page furniture, so tagged PDFs and PDF/UA stay valid. None by default.
    /// </summary>
    /// <remarks>
    /// Templates such as <c>{page}</c> and <c>{total-pages}</c> count the PDF's own pages, after <see cref="Pages"/> and
    /// <see cref="BlankPages"/>. Where the file must embed its fonts (PDF/A, PDF/UA), a text stamp without a
    /// <see cref="PdfStamp.Font"/> takes the document's default font. PDF/A-1 has no transparency: a stamp with an
    /// <see cref="PdfStamp.Opacity"/> below 1 is drawn opaque, its colour blended toward white by the opacity, and a
    /// <see cref="LayoutWarning"/> of kind <see cref="LayoutWarningKind.StampDrawnOpaque"/> goes to the
    /// <see cref="LayoutOptions.OnWarning"/> of <see cref="Layout"/> (or of the document's default layout options).
    /// </remarks>
    public IReadOnlyList<PdfStamp>? Stamps { get; init; }

    /// <summary>
    /// How the PDF is made smaller: a preset of <see cref="PdfOptimizeOptions"/> such as
    /// <see cref="PdfOptimizeOptions.Ebook"/>, changeable with <c>with</c>; null (the default) writes every image as before.
    /// Images are written once each, after the last page is drawn, at the size their largest placement needs: downsampled
    /// above the threshold times the target resolution, photos as JPEG and the rest as Flate or CCITT G4 by
    /// <see cref="PdfDocument.Optimize"/>'s rules, and a JPEG already at or under the target and quality goes in as stored.
    /// The parts of pictures a crop hides are cut out of the samples (a stored JPEG's only when
    /// <see cref="PdfOptimizeOptions.LossyImages"/>). Unlike <see cref="PdfDocument.Optimize"/>, which keeps an image's
    /// stored encoding unless the new one is 5% smaller, nothing is encoded twice to compare: a photo is written as JPEG
    /// without checking Flate. Then duplicates are merged, fonts subset and empty content removed as the options say
    /// (<see cref="PdfDocument.OptimizeAsDrawn"/>). <see cref="PdfExport.ToPdf(Egap.Documents.Document, PdfExportOptions?)"/>
    /// returns a document whose <see cref="PdfDocument.LastOptimizeReport"/> says what was done.
    /// </summary>
    /// <example>
    /// <code>
    /// word.SaveAsPdf("small.pdf", new PdfExportOptions { Optimize = PdfOptimizeOptions.Ebook with { JpegQuality = 80 } });
    /// </code>
    /// </example>
    public PdfOptimizeOptions? Optimize { get; init; }

    /// <summary>
    /// How PDF pages placed as pictures (see <see cref="ImageData.FromPdf"/>) go into the PDF: as the pages themselves, with
    /// their text and vectors (<see cref="PdfPictureMode.Vector"/>, the default), or as images at
    /// <see cref="PdfPictureDpi"/> (<see cref="PdfPictureMode.Raster"/>), for output that must hold nothing copied from
    /// another file. Pages placed as they are share the fonts and images they copy: twenty pages of one file add about that
    /// file's size. In a PDF/A export a page goes in as converted to the PDF/A part; one the conversion cannot fix is drawn
    /// at 300 dots per inch, with a <see cref="LayoutWarning"/> of kind <see cref="LayoutWarningKind.PdfPictureRasterized"/>.
    /// In a tagged PDF each placed page is one Figure with the picture's alternative text.
    /// </summary>
    public PdfPictureMode PdfPictures { get; init; }

    /// <summary>The resolution PDF pictures are drawn at with <see cref="PdfPictureMode.Raster"/>, in dots per inch; 300 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 1 and 2400.</exception>
    public double PdfPictureDpi
    {
        get;
        init => field = value is >= 1 and <= 2400 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The resolution must be between 1 and 2400 dots per inch.");
    } = 300;

    /// <summary>How the PDF is saved by <see cref="PdfExport.SaveAsPdf(Egap.Documents.Document, string, PdfExportOptions?)"/>.</summary>
    public PdfSaveOptions? Save { get; init; }

    /// <summary>Whether this export tags the PDF.</summary>
    internal bool IsTagged => Tagged || UniversalAccessibility || Conformance is PdfAConformance.PdfA2a or PdfAConformance.PdfA3a;
}
