using System.Text;

namespace Egap.Documents.XslFo;

/// <summary>Inline formatting objects: inlines, links, page numbers, leaders, graphics, footnotes and floats.</summary>
internal sealed partial class FoReader
{
    private void InlineElement(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        if (element.Is("bidi-override") && style.Keyword("unicode-bidi") == "bidi-override")
        {
            Warn(ConversionWarningKind.FormattingDropped, "Bidi overrides (fo:bidi-override), laid out with the bidi algorithm");
        }

        Content(element, style, flow, frame, Decorate(style, state), depth);
    }

    private void BasicLink(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        LinkSpec? link = null;
        if (element.Attribute("internal-destination")?.Trim() is { Length: > 0 } anchor)
        {
            link = new LinkSpec(null, anchor);
        }
        else if (element.Attribute("external-destination") is { } external && Address(external) is { Length: > 0 } address)
        {
            link = new LinkSpec(address, null);
        }

        Content(element, style, flow, frame, Decorate(style, state) with { Link = link ?? state.Link }, depth);
    }

    /// <summary>The address in a uri-specification: <c>url(...)</c>, quoted or not, or the text as it is.</summary>
    private static string Address(string specification)
    {
        string text = specification.Trim();
        if (text.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && text.EndsWith(')'))
        {
            text = text[4..^1].Trim();
        }

        if (text.Length >= 2 && text[0] is '\'' or '"' && text[^1] == text[0])
        {
            text = text[1..^1];
        }

        return text.Trim();
    }

    // ---- Page numbers -----------------------------------------------------------------------------------------------

    /// <summary>fo:page-number: a PAGE field, which layout fills with the page's number in its section's format.</summary>
    private void PageNumber(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        AddField(flow, frame, style, Decorate(style, state), "PAGE", "1");
    }

    /// <summary>
    /// fo:page-number-citation: a PAGEREF field to the bookmark of the id it cites, which layout fills with that page's
    /// number once the pages are known. fo:page-number-citation-last cites the hidden bookmark where the element ends, whose
    /// page the layout finds as the last its paragraph is on.
    /// </summary>
    private void PageCitation(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        string target = element.Attribute("ref-id")?.Trim() ?? "";
        if (target.Length == 0 || target.Any(char.IsWhiteSpace) || target.Contains('"', StringComparison.Ordinal))
        {
            Warn(ConversionWarningKind.FieldsFlattened, "Page number citations without a usable ref-id");
            return;
        }

        AddField(flow, frame, style, Decorate(style, state), element.Is("page-number-citation-last") ? $"PAGEREF {LastPagePrefix}{target}" : $"PAGEREF {target}", "1");
    }

    /// <summary>A field in the line: start, code, separator, result and end, its runs formatted as the text around.</summary>
    private void AddField(Flow flow, Frame frame, FoStyle style, InlineState state, string code, string result)
    {
        RunFormat format = StartField(flow, frame, style, state, code);
        NodeCollection<Inline> target = Target(flow, frame, state.Link);
        Run resultRun = new(document, result);
        resultRun.Format.ShareRaw(format);
        target.Add(resultRun);
        target.Add(new FieldEnd(document));
        flow.LastRun = null;
        flow.AtLineStart = false;
    }

    /// <summary>A field's start and code, ready for its result; returns the format its runs take.</summary>
    private RunFormat StartField(Flow flow, Frame frame, FoStyle style, InlineState state, string code)
    {
        NodeCollection<Inline> target = Target(flow, frame, state.Link);
        RunFormat format = new();
        format.CopyRaw(RunFormatOf(style));
        ApplyState(format, state);
        target.Add(new FieldStart(document) { IsDirty = true });
        Run codeRun = new(document, " " + code + " ");
        codeRun.Format.ShareRaw(format);
        target.Add(codeRun);
        target.Add(new FieldSeparator(document));
        flow.LastRun = null;
        return format;
    }

    // ---- Leaders ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// fo:leader (XSL 1.1, 6.6.9). A leader that fills the rest of the line (a justified last line, or a length of 100%)
    /// becomes a tab to a right tab stop at the end indent, with dots, a rule or nothing in front of it, as tables of
    /// contents use it. A leader of a fixed length becomes that many dots, a rule of that length, or spaces.
    /// </summary>
    private void Leader(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        string pattern = style.Keyword("leader-pattern") ?? "space";

        // use-content repeats the leader's own text: one of the characters Word's leaders draw becomes that leader; other
        // text, a dot leader drawn with the text instead of dots.
        string? content = null;
        if (pattern == "use-content")
        {
            content = MarkerText(element);
            (pattern, content) = content switch
            {
                "" => ("space", null),
                "." => ("dots", null),
                "-" => ("rule-dashed", null),
                "_" => ("rule", null),
                "\u00B7" => ("middle-dots", null),
                _ => ("dots", content.Length > 64 ? content[..64] : content),
            };
        }

        TabLeader leader = pattern switch
        {
            "dots" => TabLeader.Dot,
            "rule-dashed" => TabLeader.Hyphen,
            "middle-dots" => TabLeader.MiddleDot,
            "rule" => style.Keyword("rule-style") == "dotted" ? TabLeader.Dot : style.Keyword("rule-style") == "dashed" ? TabLeader.Hyphen
                : (style.Length("rule-thickness") ?? 1) > 1.5 ? TabLeader.Heavy : TabLeader.Underscore,
            _ => TabLeader.None,
        };
        double width = flow.Width;
        FoValue? optimum = style.Component("leader-length", "optimum") is [{ IsNumeric: true } o, ..] ? o : null;
        FoValue? maximum = style.Component("leader-length", "maximum") is [{ IsNumeric: true } m, ..] ? m : null;
        // A justified last line stretches only a leader that may grow past its optimum (leader-length.maximum, 100% at first).
        bool elastic = maximum is not { } longest || longest.Resolve(width) > (optimum?.Resolve(width) ?? 12);
        bool fills = (elastic && frame.Style.Keyword("text-align-last") == "justify") || optimum is { Percent: >= 100 } || (optimum?.Resolve(width) ?? 0) >= width - frame.Style.StartIndent - frame.Style.EndIndent;
        NodeCollection<Inline> target = Target(flow, frame, state.Link);
        if (fills)
        {
            // The tab stop sits at the paragraph's end indent; positions count from the start margin.
            Paragraph paragraph = flow.Current!;
            double position = width - frame.Style.EndIndent - flow.Origin + flow.ShiftLeft;
            List<TabStop> stops = [.. paragraph.Format.TabStops ?? []];
            if (!stops.Exists(s => Math.Abs(s.Position - position) < 0.01))
            {
                stops.Add(new TabStop(position, TabAlignment.Right, leader));
            }

            paragraph.Format.TabStops = stops;
            if (flow.FilledLine)
            {
                Warn(ConversionWarningKind.LayoutApproximated, "More than one filling leader on a line, each after the first taking a line of its own");
            }

            flow.FilledLine = true;
            if (content is not null)
            {
                paragraph.LeaderContent = content;
            }

            Tab tab = new(document);
            target.Add(tab);
            flow.LastRun = null;
            flow.AtLineStart = true;
            return;
        }

        double length = optimum?.Resolve(width) ?? maximum?.Resolve(width) ?? 12;
        if (length <= 0)
        {
            return;
        }

        // A tiny font would ask for billions of characters: the count is capped.
        double size = Math.Max(style.FontSize, 0.1);
        string text = content is not null ? string.Concat(Enumerable.Repeat(content, LeaderCount(length / (size * 0.5 * content.Length)) / content.Length + 1)) : leader switch
        {
            TabLeader.MiddleDot => new string('\u00B7', LeaderCount(length / (size * 0.28))),
            TabLeader.Dot => new string('.', LeaderCount(length / (size * 0.28))),
            TabLeader.Underscore or TabLeader.Heavy or TabLeader.Hyphen => new string('_', LeaderCount(length / (size * 0.5))),
            _ => new string(' ', LeaderCount(length / (size * 0.28))),
        };
        Run run = new(document, text);
        run.Format.CopyRaw(RunFormatOf(style));
        ApplyState(run.Format, Decorate(style, state));
        target.Add(run);
        flow.LastRun = null;
        flow.AtLineStart = false;
        Warn(ConversionWarningKind.LayoutApproximated, "Leaders of a set length, written as characters");
    }

    /// <summary>How many characters draw a leader: at least one, at most <see cref="MaxLeaderCharacters"/>.</summary>
    private static int LeaderCount(double count) => double.IsNaN(count) ? 1 : (int)Math.Clamp(count, 1, MaxLeaderCharacters);

    private const int MaxLeaderCharacters = 4096;

    // ---- Graphics ---------------------------------------------------------------------------------------------------

    /// <summary>fo:external-graphic (XSL 1.1, 6.6.5): the image its src names, sized by content-width and content-height and its viewport.</summary>
    private void ExternalGraphic(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        string source = Address(element.Attribute("src") ?? "");
        if (LoadResource(source) is not { } bytes)
        {
            return;
        }

        string type = ImageData.GuessContentType(bytes);
        if (type == "application/octet-stream" && source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            type = "image/svg+xml";
        }

        if (type is "application/octet-stream")
        {
            Warn(ConversionWarningKind.PictureDropped, "Graphics in formats Egap does not read");
            return;
        }

        if (!images.TryGetValue(bytes, out ImageData? image))
        {
            images[bytes] = image = new ImageData(bytes, type);
        }

        AddPicture(image, Intrinsic(image), style, flow, frame, state);
    }

    /// <summary>
    /// fo:instream-foreign-object (XSL 1.1, 6.6.6): an SVG drawing as a picture, or MathML as an equation; other XML is left
    /// out.
    /// </summary>
    private void ForeignObject(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        FoElement? content = element.Elements.FirstOrDefault();
        if (content is null)
        {
            return;
        }

        if (content.NamespaceUri == "http://www.w3.org/2000/svg" && content.LocalName == "svg")
        {
            byte[] svg = Encoding.UTF8.GetBytes(content.ToXml());
            ImageData image = new(svg, "image/svg+xml");
            AddPicture(image, Intrinsic(image), style, flow, frame, state);
            return;
        }

        if (content.NamespaceUri == "http://www.w3.org/1998/Math/MathML" && content.LocalName == "math")
        {
            try
            {
                System.Xml.Linq.XElement math = System.Xml.Linq.XElement.Parse(content.ToXml());
                Island island = new(document, IslandKind.Math, "html", math.ToString(System.Xml.Linq.SaveOptions.DisableFormatting))
                {
                    Text = OfficeMath.UnicodeMath.Write(OfficeMath.MathMLReader.Read(math)),
                };
                Target(flow, frame, state.Link).Add(island);
                flow.LastRun = null;
                flow.AtLineStart = false;
            }
            catch (System.Xml.XmlException)
            {
                Warn(ConversionWarningKind.DrawingDropped, "MathML that could not be read");
            }

            return;
        }

        Warn(ConversionWarningKind.DrawingDropped, $"Foreign objects in namespace {content.NamespaceUri}");
    }

    /// <summary>An image's size in points: a bitmap's pixels and an SVG drawing's user units at the source resolution.</summary>
    private (double Width, double Height) Intrinsic(ImageData image)
    {
        if (image.ContentType == "image/svg+xml")
        {
            try
            {
                using MemoryStream stream = new(image.Bytes.ToArray(), writable: false);
                Egami.Svg.SvgDocument svg = Egami.Svg.SvgDocument.Load(stream);
                return (Math.Max(1, svg.Size.X * pixel), Math.Max(1, svg.Size.Y * pixel));
            }
            catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException or ArgumentException or NotSupportedException or Egami.EgamiException)
            {
                return (100 * pixel, 100 * pixel);
            }
        }

        // ImageSize gives sizes at 96 pixels an inch.
        (double width, double height) = ImageSize.Intrinsic(image);
        if (Layout.PictureDrawers.IsPdf(image.ContentType))
        {
            return (width, height);
        }

        return (width / 0.75 * pixel, height / 0.75 * pixel);
    }

    /// <summary>
    /// A picture of the image at the size its properties give: content-width and content-height (auto, scale-to-fit and its
    /// variants, a length or a percentage of the image's own size), scaled uniformly unless scaling says otherwise, in a
    /// viewport of width and height.
    /// </summary>
    private void AddPicture(ImageData image, (double Width, double Height) intrinsic, FoStyle style, Flow flow, Frame frame, InlineState state)
    {
        double? viewportWidth = style.Length("inline-progression-dimension") ?? style.Length("width");
        double? viewportHeight = style.Length("block-progression-dimension") ?? style.Length("height");
        double? width = Content(style.Get("content-width"), intrinsic.Width, viewportWidth);
        double? height = Content(style.Get("content-height"), intrinsic.Height, viewportHeight);
        bool uniform = style.Keyword("scaling") != "non-uniform";
        if (style.Keyword("content-width") == "scale-to-fit" && style.Keyword("content-height") == "scale-to-fit" && uniform && viewportWidth is > 0 && viewportHeight is > 0)
        {
            double scale = Math.Min(viewportWidth.Value / intrinsic.Width, viewportHeight.Value / intrinsic.Height);
            (width, height) = (intrinsic.Width * scale, intrinsic.Height * scale);
        }
        else if (width is null && height is null)
        {
            (width, height) = intrinsic;
        }
        else if (width is null)
        {
            width = uniform ? intrinsic.Width * (height!.Value / intrinsic.Height) : intrinsic.Width;
        }
        else if (height is null)
        {
            height = uniform ? intrinsic.Height * (width.Value / intrinsic.Width) : intrinsic.Height;
        }
        else if (uniform && style.Keyword("content-width") != "scale-to-fit" && !style.Has("content-height"))
        {
            height = intrinsic.Height * (width.Value / intrinsic.Width);
        }

        double w = Math.Clamp(width!.Value, 0.1, 14400);
        double h = Math.Clamp(height!.Value, 0.1, 14400);
        Picture picture = new(document, image, w, h);
        if (AltText(style.Element) is { } alt)
        {
            picture.Description = alt;
        }
        else if (style.Raw("content-type") is null && style.Keyword("role") is { } role)
        {
            picture.Description = role;
        }

        Target(flow, frame, state.Link).Add(picture);
        flow.LastRun = null;
        flow.AtLineStart = false;
        if (viewportWidth is > 0 && viewportHeight is > 0 && (Math.Abs(viewportWidth.Value - w) > 0.5 || Math.Abs(viewportHeight.Value - h) > 0.5))
        {
            Warn(ConversionWarningKind.LayoutApproximated, "Graphic viewports larger or smaller than their content, sized to the content");
        }

        static double? Content(IReadOnlyList<FoValue> values, double natural, double? viewport) => values switch
        {
            [{ Kind: FoValueKind.Name, Text: "scale-to-fit" }, ..] => viewport ?? natural,
            [{ Kind: FoValueKind.Name, Text: "scale-down-to-fit" }, ..] => viewport is { } v ? Math.Min(v, natural) : natural,
            [{ Kind: FoValueKind.Name, Text: "scale-up-to-fit" }, ..] => viewport is { } v ? Math.Max(v, natural) : natural,
            [{ IsNumeric: true } length, ..] => length.Resolve(natural) is > 0 and var points ? points : null,
            _ => null,
        };
    }

    /// <summary>
    /// The bytes an address names: a <c>data:</c> address decoded, another fetched through the options' resolver; null, with a
    /// warning, when it cannot be had.
    /// </summary>
    private byte[]? LoadResource(string address)
    {
        if (address.Length == 0)
        {
            return null;
        }

        // Each address is read once: the same bytes, and the same picture, stand everywhere it is named.
        bool data = address.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
        string key = data ? address : Resolve(address)?.AbsoluteUri ?? address;
        if (!resources.TryGetValue(key, out byte[]? bytes))
        {
            bytes = ReadResource(address);
            if (bytes is { LongLength: var length })
            {
                if (length > options.Limits.MaxPartSize)
                {
                    throw new DocumentLimitException($"A graphic is {length} bytes, more than the limit of {options.Limits.MaxPartSize}.");
                }

                if (length > options.Limits.MaxTotalSize - resourceBytes)
                {
                    throw new DocumentLimitException($"The graphics come to more than the limit of {options.Limits.MaxTotalSize} bytes.");
                }

                resourceBytes += length;
            }

            resources[key] = bytes;
        }

        if (bytes is null || bytes.Length == 0)
        {
            Warn(ConversionWarningKind.ResourceNotLoaded, "Graphics no resolver gave");
            return null;
        }

        return bytes;
    }

    private readonly Dictionary<string, byte[]?> resources = new(StringComparer.Ordinal);
    private readonly Dictionary<byte[], ImageData> images = new(ReferenceEqualityComparer.Instance);
    private long resourceBytes;

    private byte[]? ReadResource(string address)
    {
        byte[]? bytes;
        if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            bytes = DataAddress(address);
        }
        else if (options.ResourceResolver is { } resolver && Resolve(address) is { } uri)
        {
            try
            {
                bytes = resolver(uri);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                bytes = null;
            }
        }
        else
        {
            bytes = null;
        }

        return bytes;
    }

    private Uri? Resolve(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? absolute) && absolute.Scheme.Length > 1)
        {
            return absolute;
        }

        return options.BaseUri is { } baseUri && Uri.TryCreate(baseUri, address, out Uri? relative) ? relative : null;
    }

    private static byte[]? DataAddress(string address)
    {
        int comma = address.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return null;
        }

        string header = address[5..comma];
        string data = address[(comma + 1)..];
        try
        {
            return header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(Uri.UnescapeDataString(data))
                : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ---- Footnotes --------------------------------------------------------------------------------------------------

    /// <summary>
    /// fo:footnote (XSL 1.1, 6.12.3): a note whose mark is the text of its inline, the citation, and whose text is its
    /// footnote-body. The layout shows a note's mark before its text, so a label at the start of the body that repeats the
    /// mark is left out.
    /// </summary>
    private void FootnoteElement(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        FoElement? citation = element.FirstFo("inline");
        FoElement? body = element.FirstFo("footnote-body");
        if (flow.Static)
        {
            // Notes are not made in headers and footers; the citation stays as text.
            if (citation is not null)
            {
                InlineElement(citation, style, flow, frame, state, depth + 1);
            }

            Warn(ConversionWarningKind.LayoutApproximated, "Footnotes in static content, shown as their citation");
            return;
        }

        string mark = citation is null ? "" : Collapse(citation.Text);
        if (citation is not null)
        {
            AddId(citation, flow, true);
        }

        Footnote note = new(document) { CustomMark = mark };
        Target(flow, frame, state.Link).Add(note);
        flow.LastRun = null;
        flow.AtLineStart = false;
        if (citation is not null)
        {
            MarkIfCited(citation, flow);
        }

        if (body is not null)
        {
            FoStyle bodyStyle = StyleOf(body, style, (flow.Section?.PageSetup is { } setup ? PageBodyWidth(setup) : flow.Width));
            Flow inside = new(note.Story, bodyStyle.ReferenceWidth) { Static = true };
            Content(body, bodyStyle, inside, null, default, depth);
            Finish(inside);
            if (mark.Length > 0)
            {
                DropLeadingMark(note.Story, mark);
            }
        }
        else
        {
            note.AddParagraph();
        }
    }

    /// <summary>The width a section's body has, from its page setup.</summary>
    private static double PageBodyWidth(PageSetup setup) => Math.Max(1, (setup.PageWidth ?? 595.28) - (setup.MarginLeft ?? 0) - (setup.MarginRight ?? 0));

    /// <summary>Takes a leading <paramref name="mark"/> (and the tab or spaces after it) off a note's first paragraph.</summary>
    private static void DropLeadingMark(NoteStory story, string mark)
    {
        if (story.Blocks.Count == 0 || story.Blocks[0] is not Paragraph first)
        {
            return;
        }

        int left = mark.Length;
        List<Run> drop = [];
        bool word = char.IsLetterOrDigit(mark[^1]);
        foreach (Inline inline in first.Inlines)
        {
            if (inline is BookmarkStart)
            {
                continue;
            }

            if (inline is not Run run)
            {
                // The whole mark is taken: a list's label ends at its tab.
                if (left == 0)
                {
                    break;
                }

                return;
            }

            string text = run.Text;
            if (left > 0)
            {
                string want = mark[^left..];
                if (text.Length <= want.Length && want.StartsWith(text, StringComparison.Ordinal))
                {
                    drop.Add(run);
                    left -= text.Length;
                    continue;
                }

                if (text.StartsWith(want, StringComparison.Ordinal))
                {
                    // Only a label goes, not the start of a longer word or number.
                    int taken = want.Length;
                    if (word && !EndsLabel(text, ref taken))
                    {
                        return;
                    }

                    foreach (Run gone in drop)
                    {
                        gone.Remove();
                    }

                    run.Text = text[taken..].TrimStart(' ', ' ');
                    if (run.Text.Length == 0)
                    {
                        run.Remove();
                    }

                    DropTab(first);
                    return;
                }

                return;
            }

            // The mark's runs are all taken: what follows in the same place in the line may not go on the word.
            if (word && drop.Count > 0 && run.Format.Position == drop[^1].Format.Position)
            {
                int taken = 0;
                if (!EndsLabel(text, ref taken))
                {
                    return;
                }

                run.Text = text[taken..];
                if (run.Text.Length == 0)
                {
                    run.Remove();
                }
            }

            break;
        }

        if (left == 0)
        {
            foreach (Run gone in drop)
            {
                gone.Remove();
            }

            DropTab(first);
        }

        // Whether a label ends at text[taken]: at the end, at white space, or at punctuation a label takes with it.
        static bool EndsLabel(string text, ref int taken)
        {
            if (taken >= text.Length || char.IsWhiteSpace(text[taken]))
            {
                return true;
            }

            if (text[taken] is '.' or ')' or ':' or ']' && (taken + 1 >= text.Length || char.IsWhiteSpace(text[taken + 1])))
            {
                taken++;
                return true;
            }

            return false;
        }

        static void DropTab(Paragraph paragraph)
        {
            Inline? next = paragraph.Inlines.FirstOrDefault(i => i is not BookmarkStart);
            if (next is Tab)
            {
                next.Remove();
                paragraph.Format.FirstLineIndent = 0;
            }
            else if (next is Run run && run.Text.StartsWith(' '))
            {
                run.Text = run.Text.TrimStart(' ');
            }
        }
    }

    // ---- Floats -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// fo:float (XSL 1.1, 6.12.2). A side float becomes a floating picture (when it holds one graphic) or a text box at the
    /// start or end of the column that text wraps around; a before float is placed where it stands.
    /// </summary>
    private void FloatElement(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, frame is not null);
        string side = style.Keyword("float") ?? "none";
        if (side is "none" or "before" || flow.Static)
        {
            if (side == "before")
            {
                Warn(ConversionWarningKind.LayoutApproximated, "Before floats, placed where they stand");
            }

            Close(flow);
            Content(element, style, flow, frame, state, depth);
            return;
        }

        bool end = side switch
        {
            "end" or "outside" => !style.RightToLeft,
            "right" => true,
            "left" or "start" or "inside" => style.RightToLeft && side is "start" or "inside",
            _ => false,
        };
        if (side is "inside" or "outside")
        {
            Warn(ConversionWarningKind.LayoutApproximated, "Inside and outside floats, placed at the start or end");
        }

        FloatingPlacement placement = new()
        {
            HorizontalAnchor = HorizontalAnchor.Column,
            HorizontalAlignment = end ? FloatingAlignment.End : FloatingAlignment.Start,
            VerticalAnchor = VerticalAnchor.Paragraph,
            Wrap = WrapMode.Square,
            WrapSide = WrapSide.Both,
            DistanceLeft = end ? 6 : 0,
            DistanceRight = end ? 0 : 6,
            DistanceTop = 0,
            DistanceBottom = 3,
        };

        // A float that holds one graphic (in a block or not) floats as that picture.
        Inline floating;
        if (SoleGraphic(element) is { } graphic)
        {
            Flow scratch = new(new Body(document), flow.Width);
            Frame temporary = new(style, null);
            foreach (FoElement holder in graphic.Path)
            {
                AddId(holder, flow, frame is not null);
            }

            AddId(graphic.Element, flow, frame is not null);
            Element(graphic.Element, graphic.Style(this, style, flow.Width), scratch, temporary, default, depth + 1);
            Picture? picture = scratch.Container.Descendants<Picture>().FirstOrDefault();
            if (picture is null)
            {
                return;
            }

            picture.Remove();
            picture.Floating = placement;
            floating = picture;
        }
        else
        {
            double width = FloatWidth(element, style, flow.Width);
            Shape box = new(document, ShapeKind.Rectangle, width, 12)
            {
                Floating = placement,
                FitToText = true,
                TextInsets = (0, 0, 0, 0),
            };
            TextBoxStory story = box.AddTextBox();
            FoStyle inner = style.Within(width);
            Flow inside = new(story, width) { Origin = 0 };
            Content(element, inner, inside, null, default, depth);
            Finish(inside);
            floating = box;
            Warn(ConversionWarningKind.LayoutApproximated, "Side floats, sized as text boxes");
        }

        if (flow.Current is not null && frame is not null)
        {
            Target(flow, frame, null).Add(floating);
        }
        else
        {
            flow.PendingFloats.Add(floating);
        }
    }

    /// <summary>A float's one graphic, with the elements between to style it; null when the float holds more than that.</summary>
    private static GraphicPath? SoleGraphic(FoElement element)
    {
        List<FoElement> path = [];
        FoElement current = element;
        while (true)
        {
            List<FoElement> children = [.. current.Elements];
            bool text = current.Children.Any(c => c is string s && !string.IsNullOrWhiteSpace(s));
            if (children.Count != 1 || text)
            {
                return null;
            }

            FoElement only = children[0];
            // Only a picture floats as one: MathML becomes an equation, which a text box holds.
            if (only.IsFo && (only.LocalName == "external-graphic" || (only.LocalName == "instream-foreign-object"
                && only.Elements.FirstOrDefault() is { NamespaceUri: "http://www.w3.org/2000/svg", LocalName: "svg" })))
            {
                return new GraphicPath(only, path);
            }

            if (!(only.IsFo && only.LocalName is "block" or "block-container" or "wrapper" or "inline"))
            {
                return null;
            }

            path.Add(only);
            current = only;
        }
    }

    /// <summary>A graphic inside a float, and the blocks it sits in, whose properties it inherits.</summary>
    private sealed record GraphicPath(FoElement Element, List<FoElement> Path)
    {
        public FoStyle Style(FoReader reader, FoStyle floatStyle, double width)
        {
            FoStyle style = floatStyle;
            foreach (FoElement element in Path)
            {
                style = reader.StyleOf(element, style, width);
            }

            return style;
        }
    }

    /// <summary>A side float's width: the width a block or block container in it gives, else a third of the column.</summary>
    private double FloatWidth(FoElement element, FoStyle style, double available)
    {
        foreach (FoElement child in element.Elements)
        {
            FoStyle childStyle = StyleOf(child, style, available);
            if ((childStyle.Length("inline-progression-dimension") ?? childStyle.Length("width")) is > 0 and double width)
            {
                // Indents that pull the block into the margin may not take the box's whole width.
                double outer = width + childStyle.StartIndent + childStyle.EndIndent;
                return Math.Min(outer >= 1 ? outer : width, Math.Max(1, available));
            }
        }

        return Math.Max(36, available / 3);
    }

    // ---- Inline containers and markers --------------------------------------------------------------------------------

    /// <summary>fo:inline-container: its blocks' text, read into the line as inline text.</summary>
    private void InlineContainer(FoElement element, FoStyle parentStyle, Flow flow, Frame frame, InlineState state, int depth)
    {
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        AddId(element, flow, true);
        Warn(ConversionWarningKind.LayoutApproximated, "Inline containers, read as text in the line");
        InlineBlocks(element, style, flow, frame, Decorate(style, state), depth);

        void InlineBlocks(FoElement parent, FoStyle parentStyle, Flow flow, Frame frame, InlineState state, int depth)
        {
            if (depth > options.Limits.MaxDepth)
            {
                return;
            }

            bool first = true;
            foreach (object child in parent.Children)
            {
                if (child is string text)
                {
                    AddText(text, parentStyle, flow, frame, state);
                }
                else if (child is FoElement { IsFo: true, LocalName: "block" or "block-container" } block)
                {
                    if (!first)
                    {
                        AddText(" ", parentStyle, flow, frame, state);
                    }

                    InlineBlocks(block, StyleOf(block, parentStyle, flow.Width), flow, frame, state, depth + 1);
                    first = false;
                }
                else if (child is FoElement other)
                {
                    Element(other, parentStyle, flow, frame, state, depth + 1);
                }
            }
        }
    }

    /// <summary>
    /// fo:marker (XSL 1.1, 6.13.5) in the flow: its class and text wait for the paragraph that starts the block it belongs
    /// to, which the layout finds on its pages. Its formatting is that of the retrieve-marker it shows in.
    /// </summary>
    private void Marker(FoElement element, Flow flow)
    {
        if (flow.Static || element.Attribute("marker-class-name")?.Trim() is not { Length: > 0 } name)
        {
            return;
        }

        flow.PendingMarkers ??= [];
        if (flow.PendingMarkers.Count < 64)
        {
            flow.PendingMarkers.Add((name, MarkerText(element), currentTable));
        }
    }

    /// <summary>A marker's text, its white space collapsed, at most 4096 characters; retrieve-markers in it add nothing.</summary>
    private string MarkerText(FoElement marker)
    {
        StringBuilder text = new();
        Append(marker, 0);
        StringBuilder collapsed = new();
        foreach (char c in text.ToString())
        {
            if (char.IsWhiteSpace(c))
            {
                if (collapsed.Length > 0 && collapsed[^1] != ' ')
                {
                    collapsed.Append(' ');
                }
            }
            else if (collapsed.Length < 4096)
            {
                collapsed.Append(c);
            }
        }

        return collapsed.ToString().TrimEnd();

        void Append(FoElement element, int depth)
        {
            if (depth > options.Limits.MaxDepth || text.Length > 8192)
            {
                return;
            }

            foreach (object child in element.Children)
            {
                if (child is string s)
                {
                    text.Append(s);
                }
                else if (child is FoElement inner && !inner.Is("retrieve-marker") && !inner.Is("marker"))
                {
                    if (inner.IsFo && inner.LocalName is "block" or "block-container")
                    {
                        text.Append(' ');
                    }

                    Append(inner, depth + 1);
                }
            }
        }
    }

    /// <summary>
    /// fo:retrieve-marker (XSL 1.1, 6.13.6): a MARKER field the layout fills on each page with the text of the marker its
    /// retrieve-position and retrieve-boundary pick, in the formatting of the first marker of its class in the page sequence
    /// (whose content stands as the field's stored result).
    /// </summary>
    private void RetrieveMarker(FoElement element, FoStyle parentStyle, Flow flow, Frame? frame, InlineState state, int depth, bool table = false)
    {
        string name = element.Attribute("retrieve-class-name")?.Trim().Replace("\"", "", StringComparison.Ordinal) ?? "";
        if (name.Length == 0)
        {
            return;
        }

        string position = element.Attribute(table ? "retrieve-position-within-table" : "retrieve-position")?.Trim() switch
        {
            "first-including-carryover" => "first-including-carryover",
            "last-starting-within-page" or "last-starting" => "last-starting-within-page",
            "last-ending-within-page" or "last-ending" => "last-ending-within-page",
            _ => "first-starting-within-page",
        };

        // A table marker looks in its table's rows on the page (its fragment there) or, for the boundary "table", in the
        // rows before them too.
        string boundary = table ? element.Attribute("retrieve-boundary-within-table")?.Trim() switch
        {
            "table" => "page-sequence",
            _ => "page",
        }
        : element.Attribute("retrieve-boundary")?.Trim() switch
        {
            "page" => "page",
            "document" => "document",
            _ => "page-sequence",
        };
        if (table && currentTable == 0)
        {
            return;
        }

        string code = table ? $"MARKER \"{name}\" {position} {boundary} {currentTable}" : $"MARKER \"{name}\" {position} {boundary}";

        // A marker that retrieves its own class (directly or through others) would expand without end, and markers that
        // retrieve others several times each would expand exponentially: a class is not retrieved inside itself, and a page
        // sequence retrieves a bounded number of markers.
        FoElement? marker = markers.GetValueOrDefault(name);
        if (marker is not null && (retrieving.Contains(name) || ++markersRetrieved > MaxRetrievedMarkers || !TakeMarkerContent(marker)))
        {
            Warn(ConversionWarningKind.FormattingDropped, "Markers that retrieve themselves, or too many retrieved markers, left out");
            marker = null;
        }

        // The marker's content takes the properties where it is retrieved (XSL 1.1, 6.13.6), its own text and objects as they are.
        FoStyle style = StyleOf(element, parentStyle, flow.Width);
        Frame here = frame ?? new Frame(style, null);
        if (retrieving.Count > 0)
        {
            // Inside a marker's stored result, which the layout replaces as a whole: its content alone.
            if (marker is not null)
            {
                Expand(marker, style, flow, frame, state, depth);
            }

            return;
        }

        bool blocks = marker is not null && marker.Elements.Any(e => e.IsFo && e.LocalName is "block" or "block-container" or "table" or "table-and-caption" or "list-block");
        if (blocks)
        {
            // Block content: its first paragraph holds the field; the text of the rest shows in it.
            int before = flow.Container.Blocks.Count;
            Expand(marker!, style, flow, frame, state, depth);
            if (flow.Container.Blocks.Count > before)
            {
                Block opening = flow.Container.Blocks[before];
                if (opening is not Paragraph)
                {
                    Warn(ConversionWarningKind.LayoutApproximated, "Markers that start with a table, a list or a box, shown as their first paragraph");
                    Paragraph? inner = opening.Descendants<Paragraph>().FirstOrDefault();
                    inner?.Remove();
                    while (flow.Container.Blocks.Count > before)
                    {
                        flow.Container.Blocks.RemoveAt(flow.Container.Blocks.Count - 1);
                    }

                    flow.Current = null;
                    flow.Target = null;
                    if (inner is not null)
                    {
                        flow.Container.Blocks.Add(inner);
                    }
                }
            }

            if (flow.Container.Blocks.Count > before && flow.Container.Blocks[before] is Paragraph paragraph)
            {
                RunFormat format = paragraph.Inlines.OfType<Run>().FirstOrDefault()?.Format is { } first ? first : RunFormatOf(style);
                paragraph.Inlines.Insert(0, new FieldStart(document) { IsDirty = true });
                Run codeRun = new(document, " " + code + " ");
                codeRun.Format.CopyRaw(format);
                paragraph.Inlines.Insert(1, codeRun);
                paragraph.Inlines.Insert(2, new FieldSeparator(document));
                paragraph.Inlines.Add(new FieldEnd(document));
                while (flow.Container.Blocks.Count > before + 1)
                {
                    flow.Container.Blocks[^1].Remove();
                }

                flow.Current = null;
                flow.Target = null;
                return;
            }
        }
        else if (marker is not null)
        {
            StartField(flow, here, style, state, code);
            Expand(marker, style, flow, frame, state, depth);
            Target(flow, here, state.Link).Add(new FieldEnd(document));
            return;
        }

        AddField(flow, here, style, state, code, "");
    }

    /// <summary>A marker's content where it is retrieved, as its stored result.</summary>
    private void Expand(FoElement marker, FoStyle style, Flow flow, Frame? frame, InlineState state, int depth)
    {
        string name = marker.Attribute("marker-class-name")?.Trim() ?? "";
        retrieving.Add(name);
        try
        {
            Content(marker, style, flow, frame, state, depth);
        }
        finally
        {
            retrieving.Remove(name);
        }
    }

    /// <summary>
    /// Counts a marker's content against what all retrieve-markers in the file may copy; false when it would go past that.
    /// </summary>
    private bool TakeMarkerContent(FoElement marker)
    {
        if (!markerSizes.TryGetValue(marker, out long size))
        {
            Stack<FoElement> pending = new();
            pending.Push(marker);
            while (pending.TryPop(out FoElement? element))
            {
                // An element costs what some hundred characters do; its attributes can hold data such as a picture.
                size += 100;
                foreach ((_, _, _, string value) in element.Attributes)
                {
                    size += value.Length;
                }

                foreach (object child in element.Children)
                {
                    if (child is string text)
                    {
                        size += text.Length;
                    }
                    else
                    {
                        pending.Push((FoElement)child);
                    }
                }
            }

            markerSizes[marker] = size;
        }

        if (size > MaxRetrievedContent - retrievedContent)
        {
            return false;
        }

        retrievedContent += size;
        return true;
    }

    /// <summary>The most characters (and elements, as 100 each) of marker content the file's retrieve-markers copy.</summary>
    private const long MaxRetrievedContent = 8_000_000;

    /// <summary>Each marker's size, counted once.</summary>
    private readonly Dictionary<FoElement, long> markerSizes = new(ReferenceEqualityComparer.Instance);

    private long retrievedContent;

    /// <summary>The most markers one page sequence retrieves.</summary>
    private const int MaxRetrievedMarkers = 1024;

    /// <summary>The marker classes being retrieved now, one inside another.</summary>
    private readonly HashSet<string> retrieving = new(StringComparer.Ordinal);

    /// <summary>How many markers the page sequence being read has retrieved.</summary>
    private int markersRetrieved;
}
