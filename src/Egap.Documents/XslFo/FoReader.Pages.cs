namespace Egap.Documents.XslFo;

/// <summary>Page masters, page sequences and the static content of their regions.</summary>
internal sealed partial class FoReader
{
    /// <summary>A simple page master's geometry (XSL 1.1, 6.4.12 to 6.4.19), in points.</summary>
    private sealed record PageGeometry(FoElement Master, FoStyle Style, double Width, double Height)
    {
        public double MarginTop { get; init; }

        public double MarginBottom { get; init; }

        public double MarginLeft { get; init; }

        public double MarginRight { get; init; }

        /// <summary>The region-body's own margins, inside the page's.</summary>
        public double BodyTop { get; init; }

        public double BodyBottom { get; init; }

        public double BodyLeft { get; init; }

        public double BodyRight { get; init; }

        public int Columns { get; init; } = 1;

        public double ColumnGap { get; init; } = 12;

        public string BeforeName { get; init; } = "xsl-region-before";

        public string AfterName { get; init; } = "xsl-region-after";

        public string StartName { get; init; } = "xsl-region-start";

        public string EndName { get; init; } = "xsl-region-end";

        public double BeforeExtent { get; init; }

        public double AfterExtent { get; init; }

        public double StartExtent { get; init; }

        public double EndExtent { get; init; }

        public string? StartAlign { get; init; }

        public string? EndAlign { get; init; }

        /// <summary>Whether the region before (after) spans the page's width over the side regions (precedence="true").</summary>
        public bool BeforePrecedence { get; init; }

        public bool AfterPrecedence { get; init; }

        /// <summary>How far the regions before and after start in from the content rectangle's left edge: the start region's extent when it takes the corner.</summary>
        public double BeforeInsetLeft(bool header) => HasStart && !(header ? BeforePrecedence : AfterPrecedence) ? StartExtent : 0;

        public double BeforeInsetRight(bool header) => HasEnd && !(header ? BeforePrecedence : AfterPrecedence) ? EndExtent : 0;

        public string? BeforeAlign { get; init; }

        public string? AfterAlign { get; init; }

        public bool HasBefore { get; init; }

        /// <summary>How far the page's content is turned anticlockwise: 0, 90, 180 or 270 degrees.</summary>
        public int Turn { get; init; }

        public bool HasAfter { get; init; }

        public bool HasStart { get; init; }

        public bool HasEnd { get; init; }

        /// <summary>The width of the page's content rectangle, which the regions before and after span.</summary>
        public double ContentWidth => Math.Max(1, Width - MarginLeft - MarginRight);

        /// <summary>The width of the region-body's content.</summary>
        public double BodyWidth => Math.Max(1, ContentWidth - BodyLeft - BodyRight);

        /// <summary>The width of one column of the body.</summary>
        public double ColumnWidth => Math.Max(1, (BodyWidth - ((Columns - 1) * ColumnGap)) / Columns);

        /// <summary>Whether two masters put the body in the same place on a page of the same size.</summary>
        public bool SameFrame(PageGeometry other) =>
            Same(Width, other.Width) && Same(Height, other.Height) && Same(MarginTop + BodyTop, other.MarginTop + other.BodyTop)
            && Same(MarginBottom + BodyBottom, other.MarginBottom + other.BodyBottom) && Same(MarginLeft + BodyLeft, other.MarginLeft + other.BodyLeft)
            && Same(MarginRight + BodyRight, other.MarginRight + other.BodyRight);

        private static bool Same(double a, double b) => Math.Abs(a - b) < 0.01;
    }

    /// <summary>The masters a page sequence uses for its first page, odd pages and even pages.</summary>
    /// <summary>The masters of a sequence's pages: its first, odd and even pages, and its last and blank pages where it names them.</summary>
    private sealed record Masters(PageGeometry First, PageGeometry Odd, PageGeometry Even, PageGeometry? Last = null, PageGeometry? Blank = null);

    private void ReadMasters(FoElement set)
    {
        foreach (FoElement master in set.Elements)
        {
            string? name = master.Attribute("master-name")?.Trim();
            if (master.Is("simple-page-master") && name is { Length: > 0 })
            {
                pageMasters.TryAdd(name, master);
            }
            else if (master.Is("page-sequence-master") && name is { Length: > 0 })
            {
                sequenceMasters.TryAdd(name, master);
            }
            else if (master.Is("flow-map"))
            {
                Warn(ConversionWarningKind.LayoutApproximated, "Flow maps, read as the flows' default regions");
            }
            else
            {
                UnknownElement(master);
            }
        }
    }

    private readonly Dictionary<FoElement, PageGeometry> geometries = new(ReferenceEqualityComparer.Instance);

    /// <summary>The geometry of a simple page master: page size and margins, and its regions.</summary>
    private PageGeometry Geometry(FoElement master, FoStyle rootStyle)
    {
        if (geometries.TryGetValue(master, out PageGeometry? known))
        {
            return known;
        }

        FoStyle style = StyleOf(master, rootStyle, 595.28);
        (double width, double height) = PageSize(style);
        style = StyleOf(master, rootStyle, width);
        double top = Math.Max(0, style.Length("margin-top") ?? 0);
        double bottom = Math.Max(0, style.Length("margin-bottom") ?? 0);
        double left = Math.Max(0, style.Length("margin-left") ?? 0);
        double right = Math.Max(0, style.Length("margin-right") ?? 0);
        // A turned page is laid out on its side (or upside down) and shown turned back: the page's margins, which are the
        // page's own, go to the edges they turn to.
        int turn = Orientation(style);
        if (turn is 90 or 270)
        {
            (width, height) = (height, width);
        }

        (top, left, bottom, right) = turn switch
        {
            90 => (left, bottom, right, top),
            180 => (bottom, right, top, left),
            270 => (right, top, left, bottom),
            _ => (top, left, bottom, right),
        };

        if (style.Keyword("writing-mode") is { } mode && mode.StartsWith("tb", StringComparison.Ordinal))
        {
            Warn(ConversionWarningKind.LayoutApproximated, "Vertical writing modes (tb-rl), laid out horizontally");
        }

        PageGeometry geometry = new(master, style, width, height)
        {
            Turn = turn,
            MarginTop = top,
            MarginBottom = bottom,
            MarginLeft = left,
            MarginRight = right,
        };
        double contentWidth = geometry.ContentWidth;
        foreach (FoElement region in master.Elements)
        {
            FoStyle regionStyle = StyleOf(region, style, contentWidth);
            string? regionName = region.Attribute("region-name")?.Trim();
            if (Orientation(regionStyle) != 0)
            {
                Warn(ConversionWarningKind.LayoutApproximated, "Turned regions (reference-orientation on a region), laid out unturned");
            }

            switch (region.IsFo ? region.LocalName : null)
            {
                case "region-body":
                    int columns = (int)Math.Clamp(regionStyle.Number("column-count") ?? 1, 1, 64);
                    geometry = geometry with
                    {
                        BodyTop = regionStyle.Length("margin-top") ?? 0,
                        BodyBottom = regionStyle.Length("margin-bottom") ?? 0,
                        BodyLeft = regionStyle.Length("margin-left") ?? 0,
                        BodyRight = regionStyle.Length("margin-right") ?? 0,
                        Columns = columns,
                        ColumnGap = Math.Max(0, regionStyle.Length("column-gap") ?? 12),
                    };
                    if (regionStyle.Color("background-color") is not null || regionStyle.Border(FoEdge.Before) is not null)
                    {
                        Warn(ConversionWarningKind.PageLayoutDropped, "Backgrounds and borders of page regions");
                    }

                    break;
                case "region-before":
                    geometry = geometry with
                    {
                        HasBefore = true,
                        BeforeName = regionName is { Length: > 0 } ? regionName : "xsl-region-before",
                        BeforeExtent = Math.Max(0, regionStyle.Length("extent") ?? 0),
                        BeforeAlign = regionStyle.Keyword("display-align"),
                        BeforePrecedence = regionStyle.Keyword("precedence") == "true",
                    };
                    break;
                case "region-after":
                    geometry = geometry with
                    {
                        HasAfter = true,
                        AfterName = regionName is { Length: > 0 } ? regionName : "xsl-region-after",
                        AfterExtent = Math.Max(0, regionStyle.Length("extent") ?? 0),
                        AfterAlign = regionStyle.Keyword("display-align"),
                        AfterPrecedence = regionStyle.Keyword("precedence") == "true",
                    };
                    break;
                case "region-start":
                    geometry = geometry with
                    {
                        HasStart = true,
                        StartName = regionName is { Length: > 0 } ? regionName : "xsl-region-start",
                        StartExtent = Math.Max(0, regionStyle.Length("extent") ?? 0),
                        StartAlign = regionStyle.Keyword("display-align"),
                    };
                    break;
                case "region-end":
                    geometry = geometry with
                    {
                        HasEnd = true,
                        EndName = regionName is { Length: > 0 } ? regionName : "xsl-region-end",
                        EndExtent = Math.Max(0, regionStyle.Length("extent") ?? 0),
                        EndAlign = regionStyle.Keyword("display-align"),
                    };
                    break;
                default:
                    UnknownElement(region);
                    break;
            }
        }

        geometries[master] = geometry;
        return geometry;
    }

    /// <summary>The page size: page-width and page-height, else the size shorthand, else A4.</summary>
    private static (double Width, double Height) PageSize(FoStyle style)
    {
        const double A4Width = 595.28, A4Height = 841.89;
        double? width = style.Length("page-width");
        double? height = style.Length("page-height");
        bool? landscape = null;
        if (style.Raw("size") is { } size)
        {
            List<FoValue> values = [.. style.Get("size")];
            List<double> lengths = [.. values.Where(v => v.IsNumeric).Select(v => v.Number)];
            if (lengths.Count >= 1)
            {
                width ??= lengths[0];
                height ??= lengths.Count > 1 ? lengths[1] : lengths[0];
            }

            foreach (FoValue value in values.Where(v => v.Kind == FoValueKind.Name))
            {
                (double w, double h)? named = value.Text?.ToUpperInvariant() switch
                {
                    "A3" => (841.89, 1190.55),
                    "A4" => (A4Width, A4Height),
                    "A5" => (419.53, 595.28),
                    "B4" => (708.66, 1000.63),
                    "B5" => (498.9, 708.66),
                    "LETTER" => (612.0, 792.0),
                    "LEGAL" => (612.0, 1008.0),
                    "LEDGER" => (792.0, 1224.0),
                    _ => null,
                };
                if (named is { } paper)
                {
                    width ??= paper.w;
                    height ??= paper.h;
                }

                landscape = value.Text switch
                {
                    "landscape" => true,
                    "portrait" => false,
                    _ => landscape,
                };
            }

            _ = size;
        }

        double w = width is > 0 and < 14400 ? width.Value : A4Width;
        double h = height is > 0 and < 14400 ? height.Value : A4Height;
        if ((landscape == true && w < h) || (landscape == false && w > h))
        {
            (w, h) = (h, w);
        }

        return (w, h);
    }

    /// <summary>
    /// The masters a page sequence uses: a simple page master for every page, or a page sequence master's first, odd and even
    /// pages (XSL 1.1, 6.4.7 to 6.4.11). Masters for the last page and blank pages are not used.
    /// </summary>
    private Masters? MastersOf(FoElement sequence, FoStyle rootStyle)
    {
        string name = sequence.Attribute("master-reference")?.Trim() ?? "";
        if (pageMasters.TryGetValue(name, out FoElement? simple))
        {
            PageGeometry one = Geometry(simple, rootStyle);
            return new Masters(one, one, one);
        }

        if (!sequenceMasters.TryGetValue(name, out FoElement? master))
        {
            return null;
        }

        PageGeometry? first = null, odd = null, even = null, last = null, only = null, blankPage = null;
        List<(PageGeometry Page, bool Repeats)> references = [];
        bool firstPage = true;
        foreach (FoElement part in master.Elements)
        {
            switch (part.IsFo ? part.LocalName : null)
            {
                case "single-page-master-reference" or "repeatable-page-master-reference":
                    if (Referenced(part) is { } geometry)
                    {
                        if (firstPage)
                        {
                            first = geometry;
                            firstPage = false;
                        }

                        references.Add((geometry, part.Is("repeatable-page-master-reference") && part.Attribute("maximum-repeats")?.Trim() != "1"));
                    }

                    break;
                case "repeatable-page-master-alternatives":
                    foreach (FoElement conditional in part.Fo("conditional-page-master-reference"))
                    {
                        if (Referenced(conditional) is not { } alternative)
                        {
                            continue;
                        }

                        string position = conditional.Attribute("page-position")?.Trim() ?? "any";
                        string parity = conditional.Attribute("odd-or-even")?.Trim() ?? "any";
                        string blank = conditional.Attribute("blank-or-not-blank")?.Trim() ?? "any";
                        // Blank pages and the last page take the masters named for them, their static content as the
                        // blank pages' and the last page's own headers and footers.
                        if (blank == "blank")
                        {
                            blankPage ??= alternative;
                            continue;
                        }

                        if (position == "only")
                        {
                            only ??= alternative;
                            continue;
                        }

                        if (position == "last")
                        {
                            last ??= alternative;
                            continue;
                        }

                        if (firstPage && position is "first" or "any" && parity is "odd" or "any")
                        {
                            first ??= alternative;
                        }

                        if (position is "rest" or "any")
                        {
                            if (parity is "odd" or "any")
                            {
                                odd ??= alternative;
                            }

                            if (parity is "even" or "any")
                            {
                                even ??= alternative;
                            }
                        }
                    }

                    firstPage = false;
                    break;
                default:
                    UnknownElement(part);
                    break;
            }

        }

        // The masters referred to one after another: the first is the first page's, the last that repeats takes the pages
        // after it. The model has no page for one between them.
        if (references.Count > 0)
        {
            int repeating = references.FindLastIndex(r => r.Repeats);
            PageGeometry? rest = repeating >= 0 ? references[repeating].Page : references.Count > 1 ? references[^1].Page : null;
            if (references.Exists(r => !ReferenceEquals(r.Page, references[0].Page) && !ReferenceEquals(r.Page, rest)))
            {
                Warn(ConversionWarningKind.PageLayoutDropped, "Page masters of a sequence past its first and repeating ones, left out");
            }

            odd ??= rest;
            even ??= rest;
        }

        // A master for a sequence's only page stands for the last page only where no other is named for that.
        if (only is not null)
        {
            Warn(ConversionWarningKind.LayoutApproximated, last is null
                ? "Page masters for a sequence's only page, used for its last page"
                : "Page masters for a sequence's only page, left out for the one for its last page");
            last ??= only;
        }

        PageGeometry? any = first ?? odd ?? even;
        if (any is null)
        {
            return null;
        }

        odd ??= even ?? any;
        even ??= odd;
        first ??= odd;
        return new Masters(first, odd, even, last, blankPage);

        PageGeometry? Referenced(FoElement reference)
        {
            string target = reference.Attribute("master-reference")?.Trim() ?? "";
            if (pageMasters.TryGetValue(target, out FoElement? page))
            {
                return Geometry(page, rootStyle);
            }

            Warn(ConversionWarningKind.PageLayoutDropped, "Page master references to masters that do not exist");
            return null;
        }
    }

    /// <summary>The section a page sequence becomes: its page setup from its masters, its flow and its static content.</summary>
    private void PageSequence(FoElement sequence, FoStyle parentStyle)
    {
        Masters? masters = MastersOf(sequence, parentStyle);
        if (masters is null)
        {
            Warn(ConversionWarningKind.PageLayoutDropped, "Page sequences naming a master that does not exist, laid out on A4 pages");
            FoElement fallback = new(FoElement.FoNamespace, "simple-page-master", "fo", null);
            fallback.Attributes.Add(("", "master-name", "", ""));
            fallback.Attributes.Add(("", "margin", "", "72pt"));
            PageGeometry plain = Geometry(fallback, parentStyle);
            masters = new Masters(plain, plain, plain);
        }

        PageGeometry page = masters.Odd;
        if (!masters.First.SameFrame(page) || !masters.Even.SameFrame(page) || masters.Last?.SameFrame(page) == false || masters.Blank?.SameFrame(page) == false)
        {
            Warn(ConversionWarningKind.PageLayoutDropped, "Page masters of different sizes or margins in one page sequence, laid out with the one for odd pages");
        }

        // A first page with other columns than the rest: the sequence starts with the first page's columns and takes the
        // others' at its first page break, as a title page before the text does.
        int? laterColumns = null;
        if (masters.First.Columns != page.Columns)
        {
            laterColumns = page.Columns;
            Warn(ConversionWarningKind.LayoutApproximated, "Page masters with other columns on the first page than the rest, changing columns at the first page break");
        }

        if (masters.Even.Columns != page.Columns)
        {
            Warn(ConversionWarningKind.PageLayoutDropped, "Even page masters with other columns than odd ones, laid out with the odd pages' columns");
        }

        Section section = document.AddSection();
        section.MarkerScope = ++pageSequences;

        // XSL-FO draws no line above footnotes: only the static content of xsl-footnote-separator, where there is some.
        section.NoteSeparator = new NoteStory(document);
        section.PageTurn = page.Turn;
        PageSetup setup = section.PageSetup;
        ApplyGeometry(setup, laterColumns is null ? page : masters.First);
        setup.HeaderDistance = page.MarginTop;
        setup.FooterDistance = page.MarginBottom;
        FoStyle style = StyleOf(sequence, parentStyle, page.ColumnWidth);
        switch (sequence.Attribute("initial-page-number")?.Trim())
        {
            case "auto-odd":
                setup.SectionStart = SectionStart.OddPage;
                break;
            case "auto-even":
                setup.SectionStart = SectionStart.EvenPage;
                break;
            case { } number when int.TryParse(number, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value) && value >= 0:
                setup.PageNumberStart = value;
                break;
        }

        // force-page-count (XSL 1.1, 7.27.6): a blank page at the sequence's end when its count or last number asks for one.
        setup.ForcePageCount = sequence.Attribute("force-page-count")?.Trim() switch
        {
            "even" => ForcedPageCount.Even,
            "odd" => ForcedPageCount.Odd,
            "end-on-even" => ForcedPageCount.EndOnEven,
            "end-on-odd" => ForcedPageCount.EndOnOdd,
            _ => null,
        };

        if (sequence.Attribute("format") is { } format)
        {
            setup.PageNumberStyle = format.Trim() switch
            {
                "i" => NumberStyle.LowerRoman,
                "I" => NumberStyle.UpperRoman,
                "a" => NumberStyle.LowerLetter,
                "A" => NumberStyle.UpperLetter,
                "01" => NumberStyle.DecimalZero,
                "1" => NumberStyle.Decimal,
                _ => Unsupported(),
            };

            NumberStyle Unsupported()
            {
                Warn(ConversionWarningKind.PageLayoutDropped, "Page number formats other than 1, 01, i, I, a and A");
                return NumberStyle.Decimal;
            }
        }

        if (sequence.Attribute("grouping-separator") is not null)
        {
            Warn(ConversionWarningKind.PageLayoutDropped, "Grouping separators in page numbers");
        }

        if (sequence.FirstFo("title") is { } title && document.Properties.Title is null)
        {
            string text = Collapse(title.Text);
            if (text.Length > 0)
            {
                document.Properties.Title = text;
            }
        }

        // Markers are found before the flow is read, so the static content can show the first of each class.
        markers = new(StringComparer.Ordinal);
        markersRetrieved = 0;
        sectionGeometry = page;
        currentSection = section;
        List<FoElement> flows = [.. sequence.Fo("flow")];
        FoElement? flow = flows.Count > 0 ? flows[0] : null;
        foreach (FoElement each in flows)
        {
            CollectMarkers(each, 0);
        }

        if (flows.Count > 1)
        {
            Warn(ConversionWarningKind.LayoutApproximated, "More than one flow in a page sequence, read one after another into the body");
        }

        // Static content comes first, so sections the flow starts copy the header and footer distances it sets.
        List<(HeaderFooter Story, double Distance)> distances = [];
        foreach (FoElement child in sequence.Elements)
        {
            if (child.Is("static-content"))
            {
                StaticContent(child, style, section, masters, distances);
            }
            else if (!(child.IsFo && child.LocalName is "flow" or "title" or "static-content"))
            {
                UnknownElement(child);
            }
        }

        PlaceAt(section, distances);

        // A sequence without content in a region shows none there, not the region of the sequence before it.
        bool differentFirst = !ReferenceEquals(masters.First, masters.Odd) && (masters.First.BeforeName != page.BeforeName || masters.First.AfterName != page.AfterName
            || masters.First.HasBefore != page.HasBefore || masters.First.HasAfter != page.HasAfter
            || section.HeadersFooters[HeaderFooterKind.HeaderFirst] is not null || section.HeadersFooters[HeaderFooterKind.FooterFirst] is not null);
        section.PageSetup.DifferentFirstPage = differentFirst ? true : null;
        foreach (HeaderFooterKind kind in (ReadOnlySpan<HeaderFooterKind>)[HeaderFooterKind.HeaderPrimary, HeaderFooterKind.FooterPrimary])
        {
            if (section.HeadersFooters[kind] is null)
            {
                section.HeadersFooters.GetOrAdd(kind).AddParagraph();
            }
        }

        if (differentFirst)
        {
            foreach (HeaderFooterKind kind in (ReadOnlySpan<HeaderFooterKind>)[HeaderFooterKind.HeaderFirst, HeaderFooterKind.FooterFirst])
            {
                if (section.HeadersFooters[kind] is null)
                {
                    section.HeadersFooters.GetOrAdd(kind).AddParagraph();
                }
            }
        }

        if (!ReferenceEquals(masters.Even, masters.Odd))
        {
            evenOddSections.Add(section);
        }

        // The last and blank pages' masters show only the static content that flows to their own regions: empty headers
        // and footers where nothing does.
        foreach ((PageGeometry? special, HeaderFooterKind kind) in (ReadOnlySpan<(PageGeometry?, HeaderFooterKind)>)
            [(masters.Last, HeaderFooterKind.HeaderLast), (masters.Last, HeaderFooterKind.FooterLast), (masters.Blank, HeaderFooterKind.HeaderBlank), (masters.Blank, HeaderFooterKind.FooterBlank)])
        {
            if (special is not null && section.HeadersFooters[kind] is null)
            {
                section.HeadersFooters.GetOrAdd(kind).AddParagraph();
            }
        }

        // The flow last: sections it starts for span="all" blocks and column changes copy this one's page setup.
        if (flow is not null)
        {
            PageGeometry opening = laterColumns is null ? page : masters.First;
            FoStyle flowStyle = StyleOf(flow, style, opening.ColumnWidth);
            Flow body = new(section.Body, opening.ColumnWidth) { Section = section, Columns = opening.Columns, LaterColumns = laterColumns };
            AddId(sequence, body, false);
            AddId(flow, body, false);
            Content(flow, flowStyle, body, null);
            Finish(body);
            MarkIfCited(flow, body);
            foreach (FoElement next in flows.Skip(1))
            {
                AddId(next, body, false);
                Content(next, StyleOf(next, style, body.Width), body, null);
                Finish(body);
                MarkIfCited(next, body);
            }

            MarkIfCited(sequence, body);
        }
        else
        {
            section.Body.AddParagraph();
            Flow body = new(section.Body, page.ColumnWidth);
            AddId(sequence, body, false);
            Finish(body);
            MarkIfCited(sequence, body);
        }

        // The sequence's last page and its forced page count belong to the last section its flow made.
        Section final = document.Sections[^1];
        if (!ReferenceEquals(final, section))
        {
            final.PageSetup.ForcePageCount = setup.ForcePageCount;
            for (int s = document.Sections.IndexOf(section); s < document.Sections.Count - 1; s++)
            {
                document.Sections[s].PageSetup.ForcePageCount = null;
            }

            foreach (HeaderFooterKind kind in (ReadOnlySpan<HeaderFooterKind>)[HeaderFooterKind.HeaderLast, HeaderFooterKind.FooterLast])
            {
                if (section.HeadersFooters[kind] is { } story)
                {
                    story.Remove();
                    final.HeadersFooters.Add(story);
                }
            }
        }

        currentSection = null;
    }

    /// <summary>The page sequences read so far: each one's sections are the scope of its retrieve-markers.</summary>
    private int pageSequences;

    /// <summary>The section the flow is going into now: span="all" blocks start sections of their own.</summary>
    private Section? currentSection;

    /// <summary>The geometry of the page sequence being read.</summary>
    private PageGeometry? sectionGeometry;

    /// <summary>The sections whose page sequences use different masters for odd and even pages.</summary>
    private readonly List<Section> evenOddSections = [];

    /// <summary>
    /// A page setup from a page master. The body's margins are the page's and the region-body's together, given as exact
    /// (negative) margins so a header or footer taller than its region overlaps the body, as in XSL, instead of pushing it.
    /// </summary>
    /// <summary>
    /// The page a section that leaves the first page's columns takes: the size and margins of the master for the odd pages,
    /// and its column width for the flow.
    /// </summary>
    private void TakeLaterGeometry(Section section, Flow flow)
    {
        if (sectionGeometry is not { } page)
        {
            return;
        }

        PageSetup setup = section.PageSetup;
        int? columns = setup.ColumnCount;
        double? spacing = setup.ColumnSpacing, header = setup.HeaderDistance, footer = setup.FooterDistance;
        bool? equal = setup.EqualColumnWidths;
        ApplyGeometry(setup, page);
        (setup.ColumnCount, setup.ColumnSpacing, setup.EqualColumnWidths) = (columns, spacing, equal);
        (setup.HeaderDistance, setup.FooterDistance) = (header, footer);
        flow.Width = page.ColumnWidth;
    }

    private static void ApplyGeometry(PageSetup setup, PageGeometry page)
    {
        setup.PageWidth = page.Width;
        setup.PageHeight = page.Height;
        setup.Orientation = page.Width > page.Height ? PageOrientation.Landscape : PageOrientation.Portrait;
        setup.MarginTop = -Math.Max(0.01, page.MarginTop + page.BodyTop);
        setup.MarginBottom = -Math.Max(0.01, page.MarginBottom + page.BodyBottom);
        setup.MarginLeft = Math.Max(0, page.MarginLeft + page.BodyLeft);
        setup.MarginRight = Math.Max(0, page.MarginRight + page.BodyRight);
        setup.HeaderDistance = page.MarginTop;
        setup.FooterDistance = page.MarginBottom;
        if (page.Columns > 1)
        {
            setup.ColumnCount = page.Columns;
            setup.ColumnSpacing = page.ColumnGap;
            setup.EqualColumnWidths = true;
        }
    }

    /// <summary>
    /// Static content (XSL 1.1, 6.4.20) for the regions that name its flow: the region before is the header, the region after
    /// the footer, for the first, odd and even pages as the masters have them; the regions at the start and end become margin
    /// boxes in the middle of the left and right margins.
    /// </summary>
    private void StaticContent(FoElement content, FoStyle sequenceStyle, Section section, Masters masters, List<(HeaderFooter Story, double Distance)> distances)
    {
        string flowName = content.Attribute("flow-name")?.Trim() ?? "";
        if (flowName == "xsl-footnote-separator" && section.NoteSeparator is { } separator)
        {
            separator.Blocks.Clear();
            Flow separatorFlow = new(separator, masters.Odd.ColumnWidth) { Static = true };
            Content(content, StyleOf(content, sequenceStyle, masters.Odd.ColumnWidth), separatorFlow, null);
            Finish(separatorFlow);
            return;
        }

        PageGeometry odd = masters.Odd;
        List<(HeaderFooterKind Kind, PageGeometry Page)> targets = [];
        if (flowName == odd.BeforeName && odd.HasBefore)
        {
            targets.Add((HeaderFooterKind.HeaderPrimary, odd));
        }

        if (flowName == odd.AfterName && odd.HasAfter)
        {
            targets.Add((HeaderFooterKind.FooterPrimary, odd));
        }

        if (!ReferenceEquals(masters.First, odd))
        {
            if (flowName == masters.First.BeforeName && masters.First.HasBefore)
            {
                targets.Add((HeaderFooterKind.HeaderFirst, masters.First));
            }

            if (flowName == masters.First.AfterName && masters.First.HasAfter)
            {
                targets.Add((HeaderFooterKind.FooterFirst, masters.First));
            }
        }

        if (!ReferenceEquals(masters.Even, odd))
        {
            if (flowName == masters.Even.BeforeName && masters.Even.HasBefore)
            {
                targets.Add((HeaderFooterKind.HeaderEven, masters.Even));
            }

            if (flowName == masters.Even.AfterName && masters.Even.HasAfter)
            {
                targets.Add((HeaderFooterKind.FooterEven, masters.Even));
            }
        }

        foreach ((PageGeometry? special, HeaderFooterKind header, HeaderFooterKind footer) in (ReadOnlySpan<(PageGeometry?, HeaderFooterKind, HeaderFooterKind)>)
            [(masters.Last, HeaderFooterKind.HeaderLast, HeaderFooterKind.FooterLast), (masters.Blank, HeaderFooterKind.HeaderBlank, HeaderFooterKind.FooterBlank)])
        {
            if (special is null)
            {
                continue;
            }

            if (flowName == special.BeforeName && special.HasBefore)
            {
                targets.Add((header, special));
            }

            if (flowName == special.AfterName && special.HasAfter)
            {
                targets.Add((footer, special));
            }
        }

        foreach ((HeaderFooterKind kind, PageGeometry page) in targets)
        {
            HeaderFooter story = section.HeadersFooters.GetOrAdd(kind);
            story.Blocks.Clear();
            FoStyle style = StyleOf(content, sequenceStyle, page.ContentWidth);

            // The regions before and after span the page's content rectangle; the story sits between the body's margins.
            // Without precedence they stop at the side regions.
            double insetLeft = page.BeforeInsetLeft(story.IsHeader), insetRight = page.BeforeInsetRight(story.IsHeader);
            Flow flow = new(story, Math.Max(1, page.ContentWidth - insetLeft - insetRight)) { ShiftLeft = insetLeft - page.BodyLeft, ShiftRight = insetRight - page.BodyRight, Static = true };
            Content(content, style, flow, null);
            Finish(flow);
            bool header = story.IsHeader;
            string? align = header ? page.BeforeAlign : page.AfterAlign;
            double extent = header ? page.BeforeExtent : page.AfterExtent;
            double estimate = EstimateHeight(story);
            double distance = header ? page.MarginTop : page.MarginBottom;
            if (header && align is "after" or "center" && extent > estimate)
            {
                distance += (extent - estimate) * (align == "center" ? 0.5 : 1);
            }
            else if (!header && align is not ("after" or "center") && extent > estimate)
            {
                // The footer's text starts at the top of its region: the model sets footers on their bottom edge.
                distance += extent - estimate;
            }
            else if (!header && align == "center" && extent > estimate)
            {
                distance += (extent - estimate) / 2;
            }

            distances.Add((story, distance));
        }

        // The side regions run down the content rectangle's edges, between the regions before and after that take the
        // corners (precedence="true"), as boxes in the page margins at the region's place.
        bool margin = false;
        foreach ((bool start, PageGeometry page) in (ReadOnlySpan<(bool, PageGeometry)>)[(true, odd), (false, odd)])
        {
            if ((start && page.HasStart && flowName == page.StartName) || (!start && page.HasEnd && flowName == page.EndName))
            {
                MarginBox box = section.MarginBoxes.GetOrAdd(start ? MarginBoxPosition.LeftTop : MarginBoxPosition.RightTop);
                box.Blocks.Clear();
                double width = Math.Max(1, start ? page.StartExtent : page.EndExtent);
                double top = page.MarginTop + (page.HasBefore && page.BeforePrecedence ? page.BeforeExtent : 0);
                double bottom = page.Height - page.MarginBottom - (page.HasAfter && page.AfterPrecedence ? page.AfterExtent : 0);
                box.Region = (start ? page.MarginLeft : page.Width - page.MarginRight - width, top, width, Math.Max(1, bottom - top), start ? page.StartAlign : page.EndAlign);
                FoStyle style = StyleOf(content, sequenceStyle, width);
                Flow flow = new(box, width) { Static = true };
                Content(content, style, flow, null);
                Finish(flow);
                margin = true;
            }
        }

        if (targets.Count == 0 && !margin && flowName is not ("xsl-footnote-separator" or "xsl-before-float-separator"))
        {
            Warn(ConversionWarningKind.PageLayoutDropped, "Static content for regions the page masters do not have");
        }
    }

    /// <summary>
    /// A section has one header distance and one footer distance: the odd pages'. The headers and footers of other masters
    /// that stand further in than that take the difference as space; those that stand nearer the edge cannot.
    /// </summary>
    private void PlaceAt(Section section, List<(HeaderFooter Story, double Distance)> distances)
    {
        foreach ((HeaderFooter story, double distance) in distances)
        {
            if (story.Kind == HeaderFooterKind.HeaderPrimary)
            {
                section.PageSetup.HeaderDistance = distance;
            }
            else if (story.Kind == HeaderFooterKind.FooterPrimary)
            {
                section.PageSetup.FooterDistance = distance;
            }
        }

        foreach ((HeaderFooter story, double distance) in distances)
        {
            if (story.Kind is HeaderFooterKind.HeaderPrimary or HeaderFooterKind.FooterPrimary)
            {
                continue;
            }

            bool header = story.IsHeader;
            double further = distance - ((header ? section.PageSetup.HeaderDistance : section.PageSetup.FooterDistance) ?? 0);
            if (further > 0.5 && story.Blocks.Count > 0 && (header ? story.Blocks[0] : story.Blocks[^1]) is Paragraph edge)
            {
                if (header)
                {
                    edge.Format.SpaceBefore = (edge.Format.SpaceBefore ?? 0) + further;
                }
                else
                {
                    edge.Format.SpaceAfter = (edge.Format.SpaceAfter ?? 0) + further;
                }
            }
            else if (Math.Abs(further) > 0.5)
            {
                Warn(ConversionWarningKind.LayoutApproximated, "Headers and footers of other masters at other distances from the page's edge, placed at the odd pages'");
            }
        }
    }

    /// <summary>The height a header or footer's text takes, from its paragraphs' line heights and spacing, assuming a line each.</summary>
    private static double EstimateHeight(BlockContainer story)
    {
        double height = 0;
        foreach (Block block in story.Blocks)
        {
            if (block is Paragraph paragraph)
            {
                ParagraphFormat format = paragraph.Format;
                double line = format.LineSpacingRule is LineSpacingRule.AtLeastCentered or LineSpacingRule.Exactly or LineSpacingRule.AtLeast && format.LineSpacing is { } spacing
                    ? spacing
                    : 14.4;
                height += line + (format.SpaceBefore ?? 0) + (format.SpaceAfter ?? 0);
            }
            else
            {
                // A table or a group: its height is not known before layout.
                return double.MaxValue;
            }
        }

        return height;
    }

    /// <summary>
    /// The model keeps different odd and even headers for the whole document: once a sequence has them, every section shows
    /// its own header on even pages too, so a section with one master for all pages gets copies of its odd ones.
    /// </summary>
    private void FinishHeaders()
    {
        FinishEvenHeaders();
        FinishBlankHeaders();
    }

    /// <summary>
    /// A section without its own header for blank pages takes the one of a section before it. A page sequence that names no
    /// master for blank pages shows its own on them instead.
    /// </summary>
    private void FinishBlankHeaders()
    {
        bool earlier = false;
        int scope = 0;
        foreach (Section section in document.Sections)
        {
            bool own = section.HeadersFooters[HeaderFooterKind.HeaderBlank] is not null || section.HeadersFooters[HeaderFooterKind.FooterBlank] is not null;
            bool first = section.MarkerScope != scope;
            scope = section.MarkerScope;
            if (own)
            {
                earlier = true;
                continue;
            }

            // The sections a sequence starts after its first inherit from it.
            if (!earlier || !first)
            {
                continue;
            }

            // A page that makes a count even, or a sequence start on an odd page, is an even one.
            bool odd = section.PageSetup.ForcePageCount is ForcedPageCount.Odd or ForcedPageCount.EndOnOdd;
            foreach ((HeaderFooterKind primary, HeaderFooterKind even, HeaderFooterKind blank) in (ReadOnlySpan<(HeaderFooterKind, HeaderFooterKind, HeaderFooterKind)>)
                [(HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderEven, HeaderFooterKind.HeaderBlank), (HeaderFooterKind.FooterPrimary, HeaderFooterKind.FooterEven, HeaderFooterKind.FooterBlank)])
            {
                if ((odd ? null : section.HeadersFooters[even]) is { } story)
                {
                    CopyStory(story, section.HeadersFooters.GetOrAdd(blank));
                }
                else if (section.HeadersFooters[primary] is { } plain)
                {
                    CopyStory(plain, section.HeadersFooters.GetOrAdd(blank));
                }
            }
        }
    }

    private static void CopyStory(HeaderFooter source, HeaderFooter target)
    {
        foreach (Block block in source.Blocks)
        {
            target.Blocks.Add((Block)block.Clone());
        }

        if (target.Blocks.Count == 0)
        {
            target.AddParagraph();
        }
    }

    private void FinishEvenHeaders()
    {
        if (evenOddSections.Count == 0)
        {
            return;
        }

        document.Settings.EvenAndOddHeaders = true;
        HashSet<Section> evenOdd = new(evenOddSections, ReferenceEqualityComparer.Instance);
        foreach (Section section in document.Sections)
        {
            foreach ((HeaderFooterKind primary, HeaderFooterKind even) in (ReadOnlySpan<(HeaderFooterKind, HeaderFooterKind)>)
                [(HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderEven), (HeaderFooterKind.FooterPrimary, HeaderFooterKind.FooterEven)])
            {
                // A section with neither (a span="all" block or a column change starts one) takes both from the one before.
                if (section.HeadersFooters[even] is not null || section.HeadersFooters[primary] is null)
                {
                    continue;
                }

                HeaderFooter target = section.HeadersFooters.GetOrAdd(even);
                if (!evenOdd.Contains(section) && section.HeadersFooters[primary] is { } source)
                {
                    foreach (Block block in source.Blocks)
                    {
                        target.Blocks.Add((Block)block.Clone());
                    }
                }

                if (target.Blocks.Count == 0)
                {
                    target.AddParagraph();
                }
            }
        }
    }

    /// <summary>The first marker of each class in a flow, kept with the properties it inherits there.</summary>
    private void CollectMarkers(FoElement element, int depth)
    {
        if (depth > options.Limits.MaxDepth)
        {
            return;
        }

        foreach (FoElement child in element.Elements)
        {
            if (child.Is("marker"))
            {
                if (child.Attribute("marker-class-name")?.Trim() is { Length: > 0 } name && !markers.ContainsKey(name))
                {
                    markers[name] = child;
                }

                continue;
            }

            if (child.IsFo)
            {
                CollectMarkers(child, depth + 1);
            }
        }
    }
}
