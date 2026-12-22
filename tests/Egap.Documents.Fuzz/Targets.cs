namespace Egap.Documents.Fuzz;

/// <summary>
/// The fuzz targets for Egap.Documents' readers. Markdown has no invalid input, so its reader must never throw; the DOCX
/// RTF, DOC and ODT readers may throw only <see cref="DocumentException"/> (a <see cref="DocumentLimitException"/> included). HTML has no
/// invalid input either. Anything else is a crash, and AFL++ reports hangs.
/// </summary>
internal static class Targets
{
    private static readonly Dictionary<string, Action<Stream>> All = new(StringComparer.Ordinal)
    {
        ["markdown"] = Markdown,
        ["package"] = Package,
        ["docx"] = DocxFile,
        ["rtf"] = RtfFile,
        ["xslfo"] = XslFoFile,
        ["doc"] = DocFile,
        ["macword"] = MacWordFile,
        ["odt"] = OdtFile,
        ["odfcrypt"] = EncryptedOdtFile,
        ["cfb"] = CompoundFileTarget,
        ["html"] = Html,
        ["layout"] = LayoutTarget,
        ["pagemedia"] = PageMedia,
        ["mailmerge"] = MailMergeTarget,
        ["csslayout"] = CssLayout,
        ["mime"] = Mime,
        ["mhtml"] = Mhtml,
        ["eml"] = Eml,
        ["msg"] = Msg,
        ["lzfu"] = Lzfu,
        ["tnef"] = Tnef,
        ["smime"] = Smime,
        ["opf"] = Opf,
        ["nav"] = Nav,
        ["epub"] = Epub,
        ["chart"] = ChartPart,
        ["chartstyle"] = ChartStylePart,
        ["math"] = MathTarget,
        ["eps"] = EpsTarget,
        ["compare"] = CompareTarget.Run,
    };

    public static IEnumerable<string> Names => All.Keys;

    public static Action<Stream> Get(string name)
    {
        return All.TryGetValue(name, out Action<Stream>? target) ? target : throw new ArgumentException($"Unknown target {name}.", nameof(name));
    }

    /// <summary>
    /// Any bytes read as Markdown with GitHub's extensions and with CommonMark only; the model must answer GetText and the
    /// list labels and resolve every run's formatting; the writer must write it, and its Markdown must read again.
    /// </summary>
    private static void Markdown(Stream input)
    {
        using StreamReader reader = new(input);
        string text = reader.ReadToEnd();
        foreach (MarkdownExtensions extensions in (MarkdownExtensions[])[MarkdownExtensions.GitHub, MarkdownExtensions.None])
        {
            Document document = MarkdownFormat.Parse(text, new MarkdownLoadOptions { Extensions = extensions });
            _ = document.GetText();
            foreach (Paragraph paragraph in document.Descendants<Paragraph>())
            {
                _ = paragraph.ListLabel;
                _ = paragraph.GetEffectiveFormat();
            }

            foreach (Run run in document.Descendants<Run>())
            {
                _ = run.GetEffectiveFormat();
            }

            // The writer must take anything the reader made, and what it writes must read again.
            string written = MarkdownFormat.ToMarkdown(document);
            _ = MarkdownFormat.Parse(written, new MarkdownLoadOptions { Extensions = extensions }).GetText();
        }
    }

    /// <summary>
    /// Any bytes parsed as an HTML document (encoding sniffed); every element must answer Egami.Css's element members, as
    /// selector matching asks them.
    /// </summary>
    private static void Html(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        Egap.Documents.Html.HtmlDocument document = Egap.Documents.Html.HtmlParsing.Parse(bytes.ToArray(), null);
        Visit(document);

        // The reader maps every page onto the model through the cascade, and the model answers its formatting.
        Document model = HtmlFormat.Load(bytes.ToArray(), out _);
        _ = model.GetText();
        foreach (Paragraph paragraph in model.Descendants<Paragraph>())
        {
            _ = paragraph.ListLabel;
            _ = paragraph.GetEffectiveFormat();
        }

        static void Visit(Egap.Documents.Html.HtmlNode root)
        {
            foreach (Egap.Documents.Html.HtmlElement element in root.Descendants().OfType<Egap.Documents.Html.HtmlElement>())
            {
                Egami.Css.ICssElement css = element;
                _ = css.Parent;
                _ = css.PreviousSibling;
                _ = css.NextSibling;
                _ = css.FirstChild;
                _ = css.IsEmpty;
                _ = css.Id;
                _ = css.HasClass("a");
                _ = css.Attributes.Count();
                if (element.Content is { } content)
                {
                    Visit(content);
                }
            }
        }
    }

    /// <summary>
    /// Any bytes laid out and drawn: as DOCX when they are a package, else as HTML, then each page rendered small. The layout
    /// may throw nothing at all, whatever the reader made (Build Plan task 28).
    /// </summary>
    private static void LayoutTarget(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        byte[] data = bytes.ToArray();
        Document document;
        try
        {
            bool package = data.Length > 2 && data[0] == (byte)'P' && data[1] == (byte)'K';
            bool wordXml = !package && data.AsSpan().IndexOf("w:document"u8) >= 0;
            document = package || wordXml
                ? Egap.Documents.DocxFormat.Load(package ? new MemoryStream(data) : Wrap(data), new Egap.Documents.DocxLoadOptions { Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024, MaxTotalSize = 256 * 1024 * 1024 } })
                : HtmlFormat.Load(data, out _);
        }
        catch (DocumentException)
        {
            return;
        }

        Egap.Documents.Layout.DocumentLayout layout = document.Layout(new Egap.Documents.Layout.LayoutOptions { Fonts = new Egap.Documents.Layout.FontSettings { UseSystemFonts = false } });
        foreach (Egap.Documents.Layout.PageLayout page in layout.Pages.Take(3))
        {
            _ = page.Render(6);
            if (page.BodyLines.FirstOrDefault() is { } line)
            {
                _ = layout.HitTest(page, line.Bounds.X + 5, line.Bounds.Y + 1);
            }
        }
    }

    /// <summary>
    /// Any bytes as an EPS picture, its PostScript run and its preview read: the document laid out and drawn, saved as a PDF that
    /// must open with one page, and written as RTF. Nothing may throw.
    /// </summary>
    private static void EpsTarget(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        Document document = new();
        document.AddSection().Body.AddParagraph("Figure ").AddPicture(new ImageData(bytes.ToArray(), "application/postscript"), 100, 50);
        _ = document.Layout(new Egap.Documents.Layout.LayoutOptions { Fonts = Egap.Documents.Layout.FontSettings.Portable }).Pages[0].Render(36);
        using MemoryStream pdf = new();
        Egap.Documents.Pdf.PdfExport.SaveAsPdf(document, pdf);
        using Egap.Pdf.PdfDocument opened = Egap.Pdf.PdfDocument.Open(pdf.ToArray());
        if (opened.Pages.Count != 1)
        {
            throw new InvalidOperationException("Broken invariant: the document is one page.");
        }

        RtfFormat.Save(document, new MemoryStream());
    }

    /// <summary>
    /// Any bytes as an equation: OMML (an <c>m:oMath</c> or <c>m:oMathPara</c>) when they name its namespace, else MathML;
    /// laid out in a line that breaks, drawn, written as UnicodeMath, MathML (HTML) and a tagged PDF with its formula tags.
    /// Nothing may throw.
    /// </summary>
    private static void MathTarget(Stream input)
    {
        using StreamReader reader = new(input);
        string markup = reader.ReadToEnd();
        bool omml = markup.Contains("officeDocument/2006/math", StringComparison.Ordinal);
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageWidth = 200;
        Paragraph paragraph = section.Body.AddParagraph("x ");
        Island island = new(document, IslandKind.Math, omml ? "docx" : "html", markup);
        paragraph.Inlines.Add(island);
        _ = Egap.Documents.OfficeMath.MathIslands.Tree(island) is { } tree ? Egap.Documents.OfficeMath.UnicodeMath.Write(tree) : "";

        Egap.Documents.Layout.DocumentLayout layout = document.Layout(new Egap.Documents.Layout.LayoutOptions { Fonts = new Egap.Documents.Layout.FontSettings { UseSystemFonts = false } });
        foreach (Egap.Documents.Layout.PageLayout page in layout.Pages.Take(2))
        {
            _ = page.Render(6);
        }

        _ = HtmlFormat.Parse(HtmlFormat.ToHtml(document, out _)).GetText();
        Egap.Documents.Pdf.PdfExport.SaveAsPdf(document, Stream.Null, new Egap.Documents.Pdf.PdfExportOptions { Tagged = true });
    }

    /// <summary>
    /// Any bytes read as HTML with its @page margin boxes, running elements and table of contents placeholder, laid out
    /// (two passes for the page numbers), and written back as HTML, which must read again, and as DOCX.
    /// </summary>
    private static void PageMedia(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        Document document = HtmlFormat.Load(bytes.ToArray(), out _);
        foreach (Field toc in document.GetFields().Where(f => f.Kind == FieldKind.Toc).Take(4).ToList())
        {
            _ = toc.Update();
        }

        Egap.Documents.Layout.DocumentLayout layout = document.Layout(new Egap.Documents.Layout.LayoutOptions { Fonts = new Egap.Documents.Layout.FontSettings { UseSystemFonts = false } });
        foreach (Egap.Documents.Layout.PageLayout page in layout.Pages.Take(2))
        {
            _ = page.Render(6);
        }

        _ = HtmlFormat.Parse(HtmlFormat.ToHtml(document, out _)).GetText();
        DocxFormat.Save(document, Stream.Null);
    }

    /// <summary>
    /// Any bytes read as HTML with flex and grid containers, boxes with rounded corners and shadows, and positioned boxes:
    /// laid out with every page drawn, written back as HTML, which must read and lay out again, and as DOCX, whose
    /// borderless tables must read again.
    /// </summary>
    private static void CssLayout(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        Document document = HtmlFormat.Load(bytes.ToArray(), out _);
        Egap.Documents.Layout.LayoutOptions options = new() { Fonts = new Egap.Documents.Layout.FontSettings { UseSystemFonts = false } };
        Egap.Documents.Layout.DocumentLayout layout = document.Layout(options);
        foreach (Egap.Documents.Layout.PageLayout page in layout.Pages.Take(3))
        {
            _ = page.Render(6);
        }

        Document again = HtmlFormat.Parse(HtmlFormat.ToHtml(document, out _));
        _ = again.Layout(options).Pages.Count;
        using MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        _ = DocxFormat.Load(new MemoryStream(docx.ToArray())).GetText();
    }

    /// <summary>
    /// Any bytes read as a DOCX template (or a bare document.xml) and merged with records that have nested regions: in
    /// place, one per record and all together; the merged document must lay out and save.
    /// </summary>
    private static void MailMergeTarget(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        byte[] data = bytes.ToArray();
        Document template;
        try
        {
            bool package = data.Length > 2 && data[0] == (byte)'P' && data[1] == (byte)'K';
            template = DocxFormat.Load(package ? new MemoryStream(data) : Wrap(data), new DocxLoadOptions { Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024, MaxTotalSize = 256 * 1024 * 1024 } });
        }
        catch (DocumentException)
        {
            return;
        }

        static IMergeData Record(int n) => MergeData.From(new Dictionary<string, object?>
        {
            ["Name"] = "Name " + n,
            ["Amount"] = 1234.5 * n,
            ["Date"] = new DateOnly(2026, 10, n + 1),
            ["Empty"] = null,
            ["Lines"] = Enumerable.Range(0, 3).Select(i => (IMergeData)MergeData.From(new Dictionary<string, object?>
            {
                ["Item"] = "Item " + i,
                ["Qty"] = i,
                ["Tags"] = new List<Dictionary<string, object?>> { new() { ["Tag"] = "a" }, new() { ["Tag"] = "b" } },
            })).ToList(),
        });

        Document all = template.MailMergeAll([Record(1), Record(2)], new MailMergeOptions { RemoveEmptyParagraphs = true });
        _ = template.MailMerge([Record(3)]).Single().GetText();
        _ = template.FillMergeFields(Record(4));
        _ = template.GetText();
        Egap.Documents.Layout.DocumentLayout layout = all.Layout(new Egap.Documents.Layout.LayoutOptions { Fonts = new Egap.Documents.Layout.FontSettings { UseSystemFonts = false } });
        _ = layout.Pages[0].Render(6);
        DocxFormat.Save(all, Stream.Null);
    }

    /// <summary>Any bytes read as an OPC package: every part's relationships resolved and every XML part loaded.</summary>
    /// <summary>A chart style part, drawn with a waterfall that takes its look from it.</summary>
    private static void ChartStylePart(Stream input)
    {
        try
        {
            Egap.Documents.Charts.Chart chart = Egap.Documents.Charts.Chart.Create(Egap.Documents.Charts.ChartType.Waterfall);
            chart.Plots[0].Series.Add([1, 2], ["a", "b"], "Series");
            chart.Title.Text = "Title";
            chart.UseStylePart(System.Xml.Linq.XDocument.Load(System.Xml.XmlReader.Create(input, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit })).Root);
            using Egami.Raster<Egami.Pixels.Rgba8> picture = Egami.Raster.Create(240, 150, new Egami.Pixels.Rgba8(255, 255, 255, 255));
            using Egami.Drawing.RasterCanvas<Egami.Pixels.Rgba8> canvas = new(picture);
            chart.Draw(canvas, new Egami.Drawing.RectF(0, 0, 240, 150));
        }
        catch (System.Xml.XmlException)
        {
        }
    }

    /// <summary>A chart part: every property read, an edit made and the part saved and read back.</summary>
    private static void ChartPart(Stream input)
    {
        try
        {
            Egap.Documents.Charts.Chart chart = Egap.Documents.Charts.Chart.Load(input, new DocumentLimits { MaxPartSize = 16 * 1024 * 1024, MaxTotalSize = 16 * 1024 * 1024 });
            Walk(chart, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));
            using (Egami.Raster<Egami.Pixels.Rgba8> picture = Egami.Raster.Create(240, 150, new Egami.Pixels.Rgba8(255, 255, 255, 255)))
            using (Egami.Drawing.RasterCanvas<Egami.Pixels.Rgba8> canvas = new(picture))
            {
                chart.Draw(canvas, new Egami.Drawing.RectF(0, 0, 240, 150));
            }

            chart.Title.Text = "Edited";
            chart.HasLegend = !chart.HasLegend;
            foreach (Egap.Documents.Charts.ChartSeries series in chart.Series)
            {
                series.Name = "Edited";
                series.Values.SetNumbers([1, null, 2]);
                series.Categories.SetText(["a", null, "b"]);
            }

            foreach (Egap.Documents.Charts.ChartAxis axis in chart.Axes)
            {
                axis.Minimum = 1;
                axis.Title.Text = "Edited";
            }

            using MemoryStream saved = new();
            chart.Save(saved);
            saved.Position = 0;
            _ = Egap.Documents.Charts.Chart.Load(saved).Series.Count;
        }
        catch (DocumentException)
        {
        }
    }

    /// <summary>Reads every public property of the chart model that hangs from an object, a capped number of items of each list.</summary>
    private static void Walk(object? value, int depth, HashSet<object> seen)
    {
        if (value is null or string || value.GetType().IsPrimitive || value.GetType().IsEnum || depth > 8 || !seen.Add(value))
        {
            return;
        }

        if (value is System.Collections.IEnumerable items)
        {
            foreach (object? item in items.Cast<object?>().Take(64))
            {
                Walk(item, depth + 1, seen);
            }

            return;
        }

        if (value.GetType().Namespace != "Egap.Documents.Charts")
        {
            return;
        }

        foreach (System.Reflection.PropertyInfo property in value.GetType().GetProperties())
        {
            if (property.GetIndexParameters().Length == 0)
            {
                object? read;
                try
                {
                    read = property.GetValue(value);
                }
                catch (System.Reflection.TargetInvocationException error) when (error.InnerException is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                    throw;
                }

                Walk(read, depth + 1, seen);
            }
        }
    }

    private static void Package(Stream input)
    {
        try
        {
            Egap.Documents.Docx.OpcPackage package = Egap.Documents.Docx.OpcPackage.Read(input, new DocumentLimits { MaxPartSize = 64 * 1024 * 1024, MaxTotalSize = 256 * 1024 * 1024 });
            foreach (Egap.Documents.Docx.OpcPart part in package.Parts)
            {
                _ = part.Relationships;
                if (part.ContentType.EndsWith("xml", StringComparison.Ordinal))
                {
                    try
                    {
                        _ = part.LoadXml();
                    }
                    catch (DocumentException)
                    {
                    }
                }
            }
        }
        catch (DocumentException)
        {
        }
    }

    /// <summary>
    /// Any bytes as a compound file ([MS-CFB]): the directory and every stream read; then as an encrypted DOCX opened with
    /// the password "pw", which the seeds use with a spin count of 1. May throw only <see cref="DocumentException"/>.
    /// </summary>
    private static void CompoundFileTarget(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        byte[] data = bytes.ToArray();
        DocumentLimits limits = new() { MaxPartSize = 64 * 1024 * 1024, MaxTotalSize = 256 * 1024 * 1024 };
        try
        {
            Egap.Documents.Office.CompoundFile file = Egap.Documents.Office.CompoundFile.Read(data, limits);
            foreach (Egap.Documents.Office.CompoundFileEntry entry in file.Entries)
            {
                if (entry.Type == Egap.Documents.Office.CompoundFileEntryType.Stream)
                {
                    _ = file.ReadStream(entry);
                }
            }

            _ = Egap.Documents.Office.OfficeEncryption.IsEncryptedPackage(file);
        }
        catch (DocumentException)
        {
        }

        try
        {
            _ = Egap.Documents.DocxFormat.Load(new MemoryStream(data), new Egap.Documents.DocxLoadOptions { Limits = limits, Password = "pw" }).GetText();
        }
        catch (DocumentException)
        {
        }
    }

    /// <summary>
    /// Any bytes as a DOCX: a ZIP package read whole, or anything else as the main part's XML in a package with styles and
    /// numbering, so mutations reach the reader's mapping. The model must then answer GetText, effective formats, list
    /// labels, note marks and fields, and write it back both ways (as read and from the model) to a file that reads again.
    /// </summary>
    private static void DocxFile(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        bytes.Position = 0;
        Stream package = bytes;
        if (bytes.Length < 2 || bytes.GetBuffer()[0] != (byte)'P' || bytes.GetBuffer()[1] != (byte)'K')
        {
            package = Wrap(bytes.ToArray());
        }

        Document document;
        try
        {
            document = Egap.Documents.DocxFormat.Load(package, new Egap.Documents.DocxLoadOptions { Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024, MaxTotalSize = 256 * 1024 * 1024 } });
        }
        catch (DocumentException)
        {
            return;
        }

        _ = document.GetText();
        foreach (Node node in document.Descendants())
        {
            switch (node)
            {
                case Paragraph paragraph:
                    _ = paragraph.ListLabel;
                    _ = paragraph.GetEffectiveFormat();
                    break;
                case Run run:
                    _ = run.GetEffectiveFormat();
                    break;
                case Footnote note:
                    _ = note.Mark;
                    break;
                case Table table:
                    _ = table.GetEffectiveFormat();
                    break;
                case Cell cell:
                    _ = cell.GetEffectiveFormat();
                    break;
            }
        }

        foreach (Field field in document.GetFields())
        {
            _ = field.Code;
            _ = field.Result;
        }

        _ = document.Clone();

        // The writer must write what the reader read, as read and from the model, and both must read again.
        foreach (bool regenerate in (ReadOnlySpan<bool>)[false, true])
        {
            using MemoryStream written = new();
            Egap.Documents.Docx.DocxWriter.Write(document, written, regenerate);
            written.Position = 0;
            _ = Egap.Documents.DocxFormat.Load(written).GetText();
        }
    }

    /// <summary>
    /// Any bytes read as RTF; may throw only <see cref="DocumentException"/>. The model must answer its text, list labels and
    /// effective formats and clone, the DOCX writer must write it as DOCX that reads again, and the RTF writer must write RTF
    /// that reads again and writes the same RTF.
    /// </summary>
    private static void RtfFile(Stream input)
    {
        Document document;
        try
        {
            document = RtfFormat.Load(input, new RtfLoadOptions { Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 } });
        }
        catch (DocumentException)
        {
            return;
        }

        Exercise(document);
        _ = document.Clone();
        using MemoryStream written = new();
        Egap.Documents.Docx.DocxWriter.Write(document, written, true);
        written.Position = 0;
        _ = Egap.Documents.DocxFormat.Load(written).GetText();

        byte[] rtf = SaveRtf(document);
        byte[] again = SaveRtf(RtfFormat.Load(new MemoryStream(rtf), new RtfLoadOptions { Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 } }));
        if (!rtf.AsSpan().SequenceEqual(again))
        {
            throw new InvalidOperationException("RTF written, read and written again is not the same RTF.");
        }

        static byte[] SaveRtf(Document document)
        {
            using MemoryStream stream = new();
            RtfFormat.Save(document, stream);
            return stream.ToArray();
        }
    }

    /// <summary>
    /// Any bytes read as XSL-FO; may throw only <see cref="DocumentException"/>. The model must answer its text, list labels
    /// and effective formats and clone, the DOCX writer must write it as DOCX that reads again, and its first pages must lay
    /// out and draw.
    /// </summary>
    private static void XslFoFile(Stream input)
    {
        // XML that is not XSL-FO goes through a fixed XSLT 1.0 style sheet first: a <book> outright, any root through an
        // xml-stylesheet instruction (which may name only that sheet).
        using MemoryStream copy = new();
        input.CopyTo(copy);
        byte[] bytes = copy.ToArray();
        ReadOnlySpan<byte> span = bytes;
        bool instruction = span.IndexOf("xml-stylesheet"u8) >= 0;
        bool book = !instruction && span.IndexOf("<book"u8) >= 0;
        Document document;
        try
        {
            document = XslFoFormat.Load(new MemoryStream(bytes, writable: false), new XslFoLoadOptions
            {
                Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 },
                Stylesheet = book ? BookStylesheet.Value : null,
                StylesheetParameters = book ? new Dictionary<string, string> { ["edition"] = "2" } : null,
                ApplyStylesheetInstruction = instruction,
                BaseUri = new Uri("file:///fuzz/"),
                ResourceResolver = uri => uri.AbsolutePath == "/fuzz/book.xsl" ? System.Text.Encoding.UTF8.GetBytes(BookXslt) : null,
            });
        }
        catch (DocumentException)
        {
            return;
        }

        Exercise(document);
        _ = document.Clone();
        using MemoryStream written = new();
        Egap.Documents.Docx.DocxWriter.Write(document, written, true);
        written.Position = 0;
        _ = Egap.Documents.DocxFormat.Load(written).GetText();
        Egap.Documents.Layout.DocumentLayout layout = document.Layout(new Egap.Documents.Layout.LayoutOptions { Fonts = new Egap.Documents.Layout.FontSettings { UseSystemFonts = false } });
        foreach (Egap.Documents.Layout.PageLayout page in layout.Pages.Take(2))
        {
            _ = page.Render(6);
        }
    }

    /// <summary>The style sheet the xslfo target turns a &lt;book&gt; with, compiled once.</summary>
    private static readonly Lazy<XslFoStylesheet> BookStylesheet = new(() => XslFoStylesheet.Parse(BookXslt));

    /// <summary>A small DocBook-like style sheet: chapters, sections, paragraphs, lists, tables, notes and cross references.</summary>
    private const string BookXslt = """
        <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <xsl:param name="edition" select="'1'"/>
          <xsl:template match="/*">
            <fo:root font-size="10pt">
              <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="200pt" page-height="300pt" margin="20pt"><fo:region-body margin-top="12pt"/><fo:region-before extent="10pt"/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p">
                <fo:static-content flow-name="xsl-region-before"><fo:block font-size="6pt">Edition <xsl:value-of select="$edition"/>, <fo:retrieve-marker retrieve-class-name="c"/></fo:block></fo:static-content>
                <fo:flow flow-name="xsl-region-body">
                  <xsl:for-each select="chapter"><fo:block text-align-last="justify"><xsl:value-of select="title"/><fo:leader leader-pattern="dots"/><fo:page-number-citation ref-id="{generate-id()}"/></fo:block></xsl:for-each>
                  <xsl:apply-templates select="*"/>
                </fo:flow>
              </fo:page-sequence>
            </fo:root>
          </xsl:template>
          <xsl:template match="chapter|section">
            <fo:block id="{generate-id()}" font-weight="bold" keep-with-next="always" role="H1"><fo:marker marker-class-name="c"><xsl:value-of select="title"/></fo:marker><xsl:value-of select="title"/></fo:block>
            <xsl:apply-templates select="*[not(self::title)]"/>
          </xsl:template>
          <xsl:template match="para"><fo:block space-after="3pt"><xsl:apply-templates/></fo:block></xsl:template>
          <xsl:template match="emphasis"><fo:inline font-style="italic"><xsl:apply-templates/></fo:inline></xsl:template>
          <xsl:template match="xref">page <fo:page-number-citation ref-id="{generate-id(id(@linkend))}"/></xsl:template>
          <xsl:template match="footnote"><fo:footnote><fo:inline baseline-shift="super">*</fo:inline><fo:footnote-body><fo:block><xsl:apply-templates/></fo:block></fo:footnote-body></fo:footnote></xsl:template>
          <xsl:template match="itemizedlist"><fo:list-block><xsl:for-each select="listitem"><fo:list-item><fo:list-item-label end-indent="label-end()"><fo:block>-</fo:block></fo:list-item-label><fo:list-item-body start-indent="body-start()"><fo:block><xsl:apply-templates/></fo:block></fo:list-item-body></fo:list-item></xsl:for-each></fo:list-block></xsl:template>
          <xsl:template match="table"><fo:table><fo:table-body><xsl:for-each select="row"><fo:table-row><xsl:for-each select="entry"><fo:table-cell><fo:block><xsl:value-of select="."/></fo:block></fo:table-cell></xsl:for-each></fo:table-row></xsl:for-each></fo:table-body></fo:table></xsl:template>
          <xsl:template match="graphic"><fo:block><fo:external-graphic src="{@fileref}" fox:alt-text="{@alt}" xmlns:fox="http://xmlgraphics.apache.org/fop/extensions"/></fo:block></xsl:template>
        </xsl:stylesheet>
        """;

    /// <summary>
    /// Any bytes read as a binary Word document; may throw only <see cref="DocumentException"/>. The model must answer its
    /// text, list labels and effective formats and clone, and the DOCX writer must write it as DOCX that reads again.
    /// </summary>
    private static void DocFile(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        bytes.Position = 0;
        _ = Document.Identify(bytes);
        Document document;
        try
        {
            document = Egap.Documents.Doc.DocReader.Read(bytes.ToArray(), new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 }, "pw", null, out _);
        }
        catch (DocumentException)
        {
            return;
        }

        Exercise(document);
        _ = document.Clone();
        using MemoryStream written = new();
        Egap.Documents.Docx.DocxWriter.Write(document, written, true);
        written.Position = 0;
        _ = Egap.Documents.DocxFormat.Load(written).GetText();
    }

    /// <summary>
    /// Any bytes read as a Word 4 or 5 document for the Macintosh, bare or in a MacBinary, AppleSingle or AppleDouble wrapper;
    /// may throw only <see cref="DocumentException"/>. The model must answer its text, list labels and effective formats and
    /// clone, and the DOCX writer must write it as DOCX that reads again.
    /// </summary>
    private static void MacWordFile(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        bytes.Position = 0;
        _ = Document.Identify(bytes);
        Document document;
        try
        {
            document = Egap.Documents.Doc.DocReader.ReadMacWord(bytes.ToArray(), new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 }, out _);
        }
        catch (DocumentException)
        {
            return;
        }

        Exercise(document);
        _ = document.Clone();
        using MemoryStream written = new();
        Egap.Documents.Docx.DocxWriter.Write(document, written, true);
        written.Position = 0;
        _ = Egap.Documents.DocxFormat.Load(written).GetText();
    }

    /// <summary>
    /// Any bytes read as OpenDocument Text, packaged or flat; may throw only <see cref="DocumentException"/>. The model must
    /// answer its text, list labels and effective formats and clone, the DOCX writer must write it as DOCX that reads again,
    /// and the ODT writer must write it as an ODT package and a flat file that read again and write again.
    /// </summary>
    private static void OdtFile(Stream input)
    {
        Document document;
        try
        {
            document = OdtFormat.Load(input, new OdtLoadOptions { Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 } });
        }
        catch (DocumentException)
        {
            return;
        }

        Exercise(document);
        _ = document.Clone();
        using MemoryStream written = new();
        Egap.Documents.Docx.DocxWriter.Write(document, written, true);
        written.Position = 0;
        _ = Egap.Documents.DocxFormat.Load(written).GetText();

        foreach (OdtKind kind in (OdtKind[])[OdtKind.Document, OdtKind.FlatDocument])
        {
            using MemoryStream odt = new();
            OdtFormat.Save(document, odt, new OdtSaveOptions { Kind = kind });
            odt.Position = 0;
            Document again = OdtFormat.Load(odt, new OdtLoadOptions { Limits = new DocumentLimits { MaxPartSize = 256 * 1024 * 1024 } });
            Exercise(again);
            using MemoryStream twice = new();
            OdtFormat.Save(again, twice, new OdtSaveOptions { Kind = kind });
        }
    }

    /// <summary>
    /// Any bytes read as an encrypted ODT with the password "pw" (the seeds are LibreOffice's three encryptions with it); may
    /// throw only <see cref="DocumentException"/>. A file that decrypts must read as any other ODT does.
    /// </summary>
    private static void EncryptedOdtFile(Stream input)
    {
        Document document;
        try
        {
            document = OdtFormat.Load(input, new OdtLoadOptions { Password = "pw", Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024 } });
        }
        catch (DocumentException)
        {
            return;
        }

        Exercise(document);
    }

    /// <summary>Reads back a document's text, list labels, fields and every node's effective formatting.</summary>
    private static void Exercise(Document document)
    {
        _ = document.GetText();
        foreach (Node node in document.Descendants())
        {
            switch (node)
            {
                case Paragraph paragraph:
                    _ = paragraph.ListLabel;
                    _ = paragraph.GetEffectiveFormat();
                    break;
                case Run run:
                    _ = run.GetEffectiveFormat();
                    break;
                case Footnote note:
                    _ = note.Mark;
                    break;
                case Table table:
                    _ = table.GetEffectiveFormat();
                    break;
                case Cell cell:
                    _ = cell.GetEffectiveFormat();
                    break;
            }
        }

        foreach (Field field in document.GetFields())
        {
            _ = field.Code;
            _ = field.Result;
        }
    }

    /// <summary>Any bytes read as a MIME message; may throw only <see cref="DocumentException"/>. Every part answers its headers.</summary>
    private static void Mime(Stream input)
    {
        byte[] data = ReadAll(input);
        try
        {
            using MimeKit.MimeMessage message = Egap.Documents.Html.MimeInput.Parse(data, 0, data.Length, new DocumentLimits());
            foreach (MimeKit.MimeEntity leaf in Egap.Documents.Html.MimeInput.Leaves(message.Body))
            {
                _ = Egap.Documents.Html.MimeInput.MediaType(leaf);
                _ = Egap.Documents.Html.MimeInput.ContentId(leaf);
                _ = Egap.Documents.Html.MimeInput.ContentLocation(leaf);
                if (leaf is MimeKit.MimePart part)
                {
                    _ = Egap.Documents.Html.MimeInput.BodyText(part, new DocumentLimits());
                }
            }
        }
        catch (DocumentException)
        {
        }

        // What Egap's quoted-printable writer writes decodes to the bytes it was given.
        string encoded = Egap.Documents.Html.QuotedPrintable.Encode(data);
        byte[] qp = System.Text.Encoding.ASCII.GetBytes("Content-Transfer-Encoding: quoted-printable\r\n\r\n" + encoded);
        using MimeKit.MimeMessage again = Egap.Documents.Html.MimeInput.Parse(qp, 0, qp.Length, new DocumentLimits());
        byte[] decoded = Egap.Documents.Html.MimeInput.Body((MimeKit.MimePart)again.Body!, new DocumentLimits());
        if (!decoded.AsSpan().SequenceEqual(Lf(data)))
        {
            throw new InvalidOperationException("Quoted-printable did not round trip.");
        }
    }

    /// <summary>Bytes with each lone LF as CRLF, as quoted-printable writes line breaks.</summary>
    private static byte[] Lf(byte[] bytes)
    {
        List<byte> result = new(bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == 10 && (i == 0 || bytes[i - 1] != 13))
            {
                result.Add(13);
            }

            result.Add(bytes[i]);
        }

        return [.. result];
    }

    /// <summary>Any bytes read as an MHTML archive; may throw only <see cref="DocumentException"/>. The model is written back and read again.</summary>
    private static void Mhtml(Stream input)
    {
        Document document;
        try
        {
            document = HtmlFormat.LoadMhtml(ReadAll(input), out _);
        }
        catch (DocumentException)
        {
            return;
        }

        _ = document.GetText();
        string written = document.ToMhtml();
        _ = HtmlFormat.LoadMhtml(System.Text.Encoding.ASCII.GetBytes(written), out _).GetText();
    }

    /// <summary>
    /// Any bytes read as an e-mail message (EML or EMLX): every field, attachment and attached message read, and the message laid
    /// out as a document with its header block; may throw only <see cref="DocumentException"/>.
    /// </summary>
    private static void Eml(Stream input)
    {
        EmailMessage message;
        try
        {
            message = EmailFormat.ReadMessage(ReadAll(input));
        }
        catch (DocumentException)
        {
            return;
        }

        WalkMessage(message);
        _ = EmailFormat.ToDocument(message, new EmailLoadOptions { AttachmentSizes = true }).GetText();
    }

    /// <summary>
    /// Any bytes read as an Outlook MSG file: every property, recipient, attachment and embedded message read, the calendar
    /// fields of an appointment or meeting among them, and the message laid out as a document;
    /// may throw only <see cref="DocumentException"/>.
    /// </summary>
    private static void Msg(Stream input)
    {
        byte[] bytes = ReadAll(input);
        EmailMessage message;
        try
        {
            message = Egap.Documents.Email.Msg.MsgReader.Read(bytes, 0, bytes.Length, new DocumentLimits());
        }
        catch (DocumentException)
        {
            return;
        }

        WalkMessage(message);
        try
        {
            _ = EmailFormat.ToDocument(message, new EmailLoadOptions { AttachmentSizes = true }).GetText();
        }
        catch (DocumentException)
        {
            // An RTF body that the RTF reader refuses.
        }
    }

    /// <summary>
    /// Any bytes read as compressed RTF ([MS-OXRTFCP]), and what it holds unwrapped as HTML and as text ([MS-OXRTFEX]); may
    /// throw only <see cref="DocumentException"/>.
    /// </summary>
    private static void Lzfu(Stream input)
    {
        byte[] rtf;
        try
        {
            rtf = Egap.Documents.Email.Msg.CompressedRtf.Decompress(ReadAll(input), 16 * 1024 * 1024);
        }
        catch (DocumentException)
        {
            return;
        }

        try
        {
            _ = Egap.Documents.Email.Msg.RtfUnwrap.Kind(rtf);
            _ = Egap.Documents.Email.Msg.RtfUnwrap.Unwrap(rtf, true, new DocumentLimits());
            _ = Egap.Documents.Email.Msg.RtfUnwrap.Unwrap(rtf, false, new DocumentLimits());
        }
        catch (DocumentLimitException)
        {
        }
    }

    /// <summary>
    /// Any bytes read as a TNEF stream (winmail.dat, [MS-OXTNEF]) attached to a message: its body and attachments read in place
    /// of the file, and the message laid out as a document; may throw only <see cref="DocumentException"/>.
    /// </summary>
    private static void Tnef(Stream input)
    {
        string mime = $"""
            From: a@example.com
            Subject: t
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary=XX

            --XX
            Content-Type: text/plain

            Plain.
            --XX
            Content-Type: application/ms-tnef; name=winmail.dat
            Content-Transfer-Encoding: base64

            {Convert.ToBase64String(ReadAll(input), Base64FormattingOptions.InsertLineBreaks)}
            --XX--

            """;
        ReadMail(mime);
    }

    /// <summary>
    /// Any bytes read as S/MIME (RFC 8551): as an opaque application/pkcs7-mime part, unwrapped when it is signed-data, and as the
    /// signature of a multipart/signed message, its signers named; each message laid out as a document; may throw only
    /// <see cref="DocumentException"/>.
    /// </summary>
    private static void Smime(Stream input)
    {
        string cms = Convert.ToBase64String(ReadAll(input), Base64FormattingOptions.InsertLineBreaks);
        ReadMail($"""
            From: a@example.com
            Subject: t
            MIME-Version: 1.0
            Content-Type: application/pkcs7-mime; smime-type=signed-data; name=smime.p7m
            Content-Transfer-Encoding: base64

            {cms}

            """);
        ReadMail($"""
            From: a@example.com
            Subject: t
            MIME-Version: 1.0
            Content-Type: multipart/signed; protocol="application/pkcs7-signature"; micalg=sha-256; boundary=XX

            --XX
            Content-Type: text/plain

            Signed.
            --XX
            Content-Type: application/pkcs7-signature; name=smime.p7s
            Content-Transfer-Encoding: base64

            {cms}
            --XX--

            """);
    }

    /// <summary>The message <paramref name="text"/>, its lines ended as mail ends them, read and laid out.</summary>
    private static void ReadMail(string text)
    {
        byte[] mime = System.Text.Encoding.ASCII.GetBytes(text.ReplaceLineEndings("\r\n"));
        EmailMessage message;
        try
        {
            message = EmailFormat.ReadMessage(mime);
        }
        catch (DocumentException)
        {
            return;
        }

        WalkMessage(message);
        _ = (message.Signatures.Count, message.IsEncrypted);
        try
        {
            _ = EmailFormat.ToDocument(message, new EmailLoadOptions { AttachmentSizes = true }).GetText();
        }
        catch (DocumentException)
        {
            // An RTF body that the RTF reader refuses.
        }
    }

    private static void WalkMessage(EmailMessage message)
    {
        _ = message.Headers.Count + message.From.Count + message.To.Count + message.Cc.Count + message.Bcc.Count;
        _ = (message.Subject, message.Date, message.Importance, message.HtmlBody?.Length, message.TextBody?.Length, message.MessageClass);
        if (message.Appointment is { } appointment)
        {
            _ = (appointment.Start, appointment.End, appointment.Location, appointment.Recurrence, appointment.Frequency, appointment.Organizer);
        }

        foreach (EmailAttachment attachment in message.Attachments)
        {
            _ = (attachment.FileName, attachment.ContentType, attachment.Size, attachment.Data.Length);
            if (attachment.Message is { } inner)
            {
                WalkMessage(inner);
            }
        }
    }

    /// <summary>Any bytes read as a book's package document, in a container that holds nothing else; may throw only <see cref="DocumentException"/>.</summary>
    private static void Opf(Stream input)
    {
        byte[] book = Book(("OEBPS/content.opf", ReadAll(input)));
        ReadBook(book);
    }

    /// <summary>Any bytes read as a book's EPUB 3 navigation document and as its EPUB 2 NCX; may throw only <see cref="DocumentException"/>.</summary>
    private static void Nav(Stream input)
    {
        byte[] data = ReadAll(input);
        byte[] opf = System.Text.Encoding.UTF8.GetBytes(
            "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"u\"><metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">"
            + "<dc:identifier id=\"u\">x</dc:identifier><dc:title>t</dc:title><dc:language>en</dc:language></metadata><manifest>"
            + "<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/><item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>"
            + "<item id=\"c\" href=\"c.xhtml\" media-type=\"application/xhtml+xml\"/></manifest><spine toc=\"ncx\"><itemref idref=\"c\"/></spine></package>");
        byte[] chapter = "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><h1 id=\"a\">A</h1><p id=\"b\">B</p></body></html>"u8.ToArray();
        ReadBook(Book(("OEBPS/content.opf", opf), ("OEBPS/nav.xhtml", data), ("OEBPS/c.xhtml", chapter)));
        ReadBook(Book(("OEBPS/content.opf", opf), ("OEBPS/toc.ncx", data), ("OEBPS/c.xhtml", chapter)));
    }

    /// <summary>
    /// Any bytes read as an EPUB book; may throw only <see cref="DocumentException"/>. The model is written as EPUB, which
    /// must read again.
    /// </summary>
    private static void Epub(Stream input)
    {
        ReadBook(ReadAll(input));
    }

    private static void ReadBook(byte[] book)
    {
        Document document;
        try
        {
            document = EpubFormat.Load(new MemoryStream(book), new EpubLoadOptions { Limits = new DocumentLimits { MaxPartSize = 64 * 1024 * 1024, MaxTotalSize = 256 * 1024 * 1024 } });
        }
        catch (DocumentException)
        {
            return;
        }

        _ = document.GetText();
        foreach (Paragraph paragraph in document.Descendants<Paragraph>())
        {
            _ = paragraph.GetEffectiveFormat();
        }

        _ = EpubFormat.Load(new MemoryStream(document.ToEpub())).GetText();
    }

    /// <summary>A ZIP container with an EPUB mimetype, a container.xml pointing at OEBPS/content.opf, and the files.</summary>
    private static byte[] Book(params (string Name, byte[] Data)[] files)
    {
        using MemoryStream stream = new();
        using (System.IO.Compression.ZipArchive zip = new(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("mimetype", "application/epub+zip"u8.ToArray());
            Add("META-INF/container.xml", "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\"><rootfiles><rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>"u8.ToArray());
            foreach ((string name, byte[] data) in files)
            {
                Add(name, data);
            }

            void Add(string name, byte[] data)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return stream.ToArray();
    }

    private static byte[] ReadAll(Stream input)
    {
        using MemoryStream bytes = new();
        input.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static MemoryStream Wrap(byte[] documentXml)
    {
        const string w = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
        Egap.Documents.Docx.OpcPackageWriter writer = new();
        writer.AddPart("/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", documentXml);
        writer.AddPart("/word/styles.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml", System.Text.Encoding.UTF8.GetBytes(
            "<w:styles " + w + "><w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr></w:style>"
            + "<w:style w:type=\"character\" w:styleId=\"Strong\"><w:name w:val=\"Strong\"/><w:rPr><w:b/></w:rPr></w:style>"
            + "<w:style w:type=\"table\" w:styleId=\"Grid\"><w:name w:val=\"Table Grid\"/><w:tblStylePr w:type=\"firstRow\"><w:rPr><w:b/></w:rPr></w:tblStylePr></w:style></w:styles>"));
        writer.AddPart("/word/numbering.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml", System.Text.Encoding.UTF8.GetBytes(
            "<w:numbering " + w + "><w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/></w:lvl>"
            + "<w:lvl w:ilvl=\"1\"><w:numFmt w:val=\"lowerRoman\"/><w:lvlText w:val=\"%1.%2\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num></w:numbering>"));
        writer.AddRelationship("/", "rId1", Egap.Documents.Docx.OpcRelationshipTypes.OfficeDocument, "word/document.xml");
        writer.AddRelationship("/word/document.xml", "rId1", Egap.Documents.Docx.OpcRelationshipTypes.Styles, "styles.xml");
        writer.AddRelationship("/word/document.xml", "rId2", Egap.Documents.Docx.OpcRelationshipTypes.Numbering, "numbering.xml");
        MemoryStream stream = new();
        writer.Save(stream);
        stream.Position = 0;
        return stream;
    }
}
