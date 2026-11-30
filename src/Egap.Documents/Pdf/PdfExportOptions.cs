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
    /// <see cref="ArgumentException"/> with them; PDF/A-3, PDF/A-4f and no PDF/A do.
    /// </summary>
    public bool EmbedSource { get; init; }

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

    /// <summary>How the PDF is saved by <see cref="PdfExport.SaveAsPdf(Egap.Documents.Document, string, PdfExportOptions?)"/>.</summary>
    public PdfSaveOptions? Save { get; init; }

    /// <summary>Whether this export tags the PDF.</summary>
    internal bool IsTagged => Tagged || UniversalAccessibility || Conformance is PdfAConformance.PdfA2a or PdfAConformance.PdfA3a;
}
