using System.Text;

namespace Egap.Documents.XslFo;

/// <summary>
/// Reads XSL-FO (XSL 1.1) into the model: the layout master set's page masters into section page setups, each page sequence
/// into a section, its flow into the body and its static content into headers, footers and margin boxes, and the bookmark
/// tree into the outline a PDF export writes.
/// </summary>
internal sealed partial class FoReader
{
    private readonly Document document;
    private readonly XslFoLoadOptions options;
    private readonly double pixel;
    private readonly Dictionary<(ConversionWarningKind Kind, string Message), int> warnings = [];
    private readonly Dictionary<string, FoElement> pageMasters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FoElement> sequenceMasters = new(StringComparer.Ordinal);
    private readonly HashSet<string> bookmarkNames = new(StringComparer.Ordinal);

    /// <summary>The paragraphs read, each with whether its block asks for hyphenation.</summary>
    private readonly List<(Paragraph Paragraph, bool Hyphenate)> hyphenated = [];

    /// <summary>The first marker of each class in the page sequence being read, for <c>fo:retrieve-marker</c>.</summary>
    private Dictionary<string, FoElement> markers = new(StringComparer.Ordinal);

    /// <summary>How the next section starts, from the previous page sequence's force-page-count.</summary>

    private int elementCount;

    private FoReader(XslFoLoadOptions options)
    {
        this.options = options;
        pixel = options.SourceResolution > 0 && double.IsFinite(options.SourceResolution) ? 72 / options.SourceResolution : 1;
        document = new Document { DiscardsSpaceAtBreaks = true, TypographicLineMetrics = true };

        // Formatters stretch the spaces of a justified line and nothing else, lay a line ending in a forced break out as a
        // last line, and draw decorations as the text's own.
        document.Settings.WordCompatibility.JustifiesLikeWord = false;
        document.Settings.WordCompatibility.SpacesLikeWord = false;
        document.Settings.WordCompatibility.DecoratesLikeWord = false;

        // Cell margins hold the borders' room (FoReader.Tables), so rows add none of their own.
        document.Settings.WordCompatibility.BordersTakeRowRoom = false;

        // FOP shrinks a justified line's spaces to fit one more word, as Word 2013 does (word-spacing normal).
        document.Settings.WordCompatibility.ShrinkJustifiedSpaces = true;
        ParagraphFormat paragraph = document.Styles.DefaultParagraphFormat;
        paragraph.SpaceAfter = 0;
        paragraph.SpaceBefore = 0;
        paragraph.LineSpacing = 1;
        paragraph.LineSpacingRule = LineSpacingRule.Multiple;
        RunFormat run = document.Styles.DefaultRunFormat;
        run.ThemeFontAscii = null;
        run.ThemeFontHighAnsi = null;
        run.ThemeFontEastAsia = null;
        run.ThemeFontComplexScript = null;
        run.FontAscii = SansSerif;
        run.FontHighAnsi = SansSerif;
        run.FontEastAsia = SansSerif;
        run.FontComplexScript = SansSerif;
        run.Size = 12;
        run.SizeComplexScript = 12;
    }

    /// <summary>The font a generic sans-serif family stands for; serif and monospace below.</summary>
    private const string SansSerif = "Arial";

    private const string Serif = "Times New Roman";

    private const string Monospace = "Courier New";

    public static Document Read(byte[] bytes, XslFoLoadOptions options, out IReadOnlyList<ConversionWarning> warnings)
    {
        options.Limits.Cancellation.ThrowIfCancellationRequested();
        FoElement root = FoTreeReader.Read(bytes, options.Limits);
        FoReader reader = new(options);
        reader.ReadRoot(root);
        warnings = [.. reader.warnings.Select(w => new ConversionWarning(w.Key.Kind, w.Key.Message, w.Value)).OrderBy(w => w.Kind).ThenBy(w => w.Message, StringComparer.Ordinal)];
        reader.document.SourceFormat = DocumentFormatKind.XslFo;
        return reader.document;
    }

    private void Warn(ConversionWarningKind kind, string message)
    {
        warnings[(kind, message)] = warnings.GetValueOrDefault((kind, message)) + 1;
    }

    /// <summary>Warns of an attribute that is not an XSL property.</summary>
    private void UnknownProperty(string name)
    {
        Warn(ConversionWarningKind.FormattingDropped, name.Contains(':', StringComparison.Ordinal)
            ? $"Extension property {name}"
            : $"Unknown property {name}");
    }

    /// <summary>Warns of an element the reader does not know or does not read in that place.</summary>
    private void UnknownElement(FoElement element)
    {
        if (element.NamespaceUri == FoxNamespace)
        {
            UnknownExtension(element);
            return;
        }

        Warn(element.IsFo ? ConversionWarningKind.LayoutApproximated : ConversionWarningKind.DrawingDropped, element.IsFo
            ? $"Unknown or misplaced formatting object {element}"
            : $"Element {element.LocalName} in namespace {element.NamespaceUri}");
    }

    /// <summary>The properties of <paramref name="element"/>, checking for cancellation now and then.</summary>
    private FoStyle StyleOf(FoElement element, FoStyle? parent, double referenceWidth)
    {
        if ((++elementCount & 255) == 0)
        {
            options.Limits.Cancellation.ThrowIfCancellationRequested();
        }

        return new FoStyle(parent, element, referenceWidth, pixel, UnknownProperty);
    }

    /// <summary>The ids that fo:page-number-citation-last cites: where their elements end gets a bookmark of its own.</summary>
    private readonly HashSet<string> lastCited = new(StringComparer.Ordinal);

    /// <summary>The prefix of the hidden bookmarks that mark where a cited element ends.</summary>
    internal const string LastPagePrefix = "_FoLast_";

    private void FindLastCited(FoElement root)
    {
        Stack<FoElement> pending = new();
        pending.Push(root);
        while (pending.Count > 0)
        {
            FoElement element = pending.Pop();
            if (element.Is("page-number-citation-last") && element.Attribute("ref-id")?.Trim() is { Length: > 0 } id && lastCited.Count < 4096)
            {
                lastCited.Add(id);
            }

            foreach (FoElement child in element.Elements)
            {
                pending.Push(child);
            }
        }
    }

    private void ReadRoot(FoElement root)
    {
        FindLastCited(root);
        FoStyle rootStyle = StyleOf(root, null, 595.28);
        if (root.FirstFo("layout-master-set") is { } masters)
        {
            ReadMasters(masters);
        }
        else
        {
            throw new DocumentException("The file is not XSL-FO: it has no fo:layout-master-set.");
        }

        foreach (FoElement child in root.Elements)
        {
            if (child.NamespaceUri == FoxNamespace)
            {
                switch (child.LocalName)
                {
                    case "destination":
                        Destination(child);
                        break;
                    case "external-document":
                        ExternalDocument(child, rootStyle);
                        break;
                    default:
                        UnknownExtension(child);
                        break;
                }

                continue;
            }

            switch (child.IsFo ? child.LocalName : null)
            {
                case "declarations":
                    foreach (FoElement declaration in child.Elements)
                    {
                        if (declaration.NamespaceUri == FoxNamespace && declaration.LocalName == "destination")
                        {
                            Destination(declaration);
                        }
                        else if (declaration.NamespaceUri == FoxNamespace)
                        {
                            UnknownExtension(declaration);
                        }
                    }

                    break;
                case "layout-master-set" or "bookmark-tree":
                    break;
                case "page-sequence":
                    PageSequence(child, rootStyle);
                    break;
                case "page-sequence-wrapper":
                    Wrapper(child, rootStyle);
                    break;
                default:
                    UnknownElement(child);
                    break;
            }
        }

        if (document.Sections.Count == 0)
        {
            Section empty = document.AddSection();
            empty.Body.AddParagraph();
        }

        if (root.FirstFo("bookmark-tree") is { } tree)
        {
            document.Outline = Bookmarks(tree, 0);
        }

        FinishHeaders();
        FinishHyphenation();
        CheckDestinations();

        void Wrapper(FoElement wrapper, FoStyle parent)
        {
            FoStyle style = StyleOf(wrapper, parent, parent.ReferenceWidth);
            foreach (FoElement child in wrapper.Elements)
            {
                if (child.Is("page-sequence"))
                {
                    PageSequence(child, style);
                }
                else if (child.Is("page-sequence-wrapper"))
                {
                    Wrapper(child, style);
                }
                else
                {
                    UnknownElement(child);
                }
            }
        }
    }

    // ---- Bookmarks --------------------------------------------------------------------------------------------------

    /// <summary>The outline from a bookmark tree (XSL 1.1, 6.12): each bookmark's title, the id it goes to and whether it starts open.</summary>
    private List<OutlineEntry> Bookmarks(FoElement parent, int depth)
    {
        List<OutlineEntry> entries = [];
        if (depth >= options.Limits.MaxDepth)
        {
            return entries;
        }

        foreach (FoElement bookmark in parent.Fo("bookmark"))
        {
            string title = Collapse(bookmark.FirstFo("bookmark-title")?.Text ?? "");
            string? target = bookmark.Attribute("internal-destination")?.Trim();
            if (target is null && bookmark.Attribute("external-destination") is not null)
            {
                Warn(ConversionWarningKind.LayoutApproximated, "Bookmarks to external destinations, kept without their target");
            }

            entries.Add(new OutlineEntry(title, target is { Length: > 0 } ? target : null, bookmark.Attribute("starting-state") != "hide", Bookmarks(bookmark, depth + 1)));
        }

        return entries;
    }

    /// <summary>The text with runs of white space made one space and none at the ends.</summary>
    private static string Collapse(string text)
    {
        StringBuilder collapsed = new(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                space = collapsed.Length > 0;
            }
            else
            {
                if (space)
                {
                    collapsed.Append(' ');
                    space = false;
                }

                collapsed.Append(c);
            }
        }

        return collapsed.ToString();
    }

    // ---- Hyphenation ------------------------------------------------------------------------------------------------

    /// <summary>
    /// XSL turns hyphenation on per block (<c>hyphenate="true"</c>), the model for the document with paragraphs that
    /// suppress it: when a block asks for it the document hyphenates, with no hyphenation zone, and every other paragraph
    /// suppresses it.
    /// </summary>
    private void FinishHyphenation()
    {
        if (!hyphenated.Exists(p => p.Hyphenate))
        {
            return;
        }

        document.Settings.AutoHyphenation = true;
        document.Settings.HyphenationZone = 0;
        foreach ((Paragraph paragraph, bool hyphenate) in hyphenated)
        {
            paragraph.Format.SuppressAutoHyphens = !hyphenate;
        }
    }
}

/// <summary>An entry of a document's own outline, read from a file that has one (XSL-FO's bookmark tree).</summary>
/// <param name="Title">The text the entry shows.</param>
/// <param name="Bookmark">The bookmark the entry goes to, or null for none.</param>
/// <param name="Open">Whether the entry starts with its children shown.</param>
/// <param name="Children">The entries under it.</param>
internal sealed record OutlineEntry(string Title, string? Bookmark, bool Open, IReadOnlyList<OutlineEntry> Children);
