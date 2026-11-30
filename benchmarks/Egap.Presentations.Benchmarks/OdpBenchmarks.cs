using System.Globalization;
using System.IO.Compression;
using System.Text;

using BenchmarkDotNet.Attributes;

using Egap.Documents.Charts;

namespace Egap.Presentations.Benchmarks;

/// <summary>
/// The 50-slide deck of <see cref="PptxBenchmarks"/> as an OpenDocument presentation written by hand (titles, bullets, five
/// shapes and a 4x4 table a slide, notes, transitions), loaded beside the same deck as PPTX.
/// </summary>
[MemoryDiagnoser]
public class OdpBenchmarks
{
    private const string Ns =
        "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" "
        + "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" "
        + "xmlns:draw=\"urn:oasis:names:tc:opendocument:xmlns:drawing:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" "
        + "xmlns:svg=\"urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" "
        + "xmlns:presentation=\"urn:oasis:names:tc:opendocument:xmlns:presentation:1.0\" "
        + "xmlns:smil=\"urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0\" office:version=\"1.3\"";

    private byte[] odp = [];
    private byte[] pptx = [];

    [GlobalSetup]
    public void Setup()
    {
        odp = Odp();
        PptxBenchmarks pptxBenchmarks = new();
        pptxBenchmarks.Setup();
        pptx = pptxBenchmarks.File;
    }

    [Benchmark(Baseline = true, Description = "Load 50 slides, PPTX")]
    public Presentation LoadPptx() => Presentation.Load(new MemoryStream(pptx, writable: false));

    [Benchmark(Description = "Load 50 slides, ODP")]
    public Presentation LoadOdp() => Presentation.Load(new MemoryStream(odp, writable: false));

    /// <summary>The hand-written ODP deck, for <see cref="OdpSaveBenchmarks"/>.</summary>
    internal byte[] File => odp;

    private static byte[] Odp()
    {
        StringBuilder pages = new();
        for (int i = 0; i < 50; i++)
        {
            pages.Append(CultureInfo.InvariantCulture, $"<draw:page draw:name=\"Slide {i + 1}\" draw:style-name=\"dp1\" draw:master-page-name=\"Office\">")
                .Append(CultureInfo.InvariantCulture, $"<draw:frame presentation:style-name=\"Office-title\" presentation:class=\"title\" svg:x=\"0.5in\" svg:y=\"0.3in\" svg:width=\"12.3in\" svg:height=\"1.2in\"><draw:text-box><text:p>Slide {i + 1}</text:p></draw:text-box></draw:frame>")
                .Append("<draw:frame presentation:style-name=\"Office-outline1\" presentation:class=\"outline\" svg:x=\"0.5in\" svg:y=\"1.7in\" svg:width=\"6in\" svg:height=\"3in\"><draw:text-box><text:list>")
                .Append("<text:list-item><text:p>First point</text:p></text:list-item><text:list-item><text:p>Second point</text:p></text:list-item>")
                .Append("<text:list-item><text:p>Third point with a longer line of text</text:p></text:list-item></text:list></draw:text-box></draw:frame>");
            for (int s = 0; s < 5; s++)
            {
                pages.Append(CultureInfo.InvariantCulture, $"<draw:rect draw:style-name=\"gr1\" draw:name=\"Box {s}\" draw:corner-radius=\"0.1in\" svg:x=\"{60 + (s * 120)}pt\" svg:y=\"400pt\" svg:width=\"100pt\" svg:height=\"60pt\"/>");
            }

            pages.Append("<draw:frame svg:x=\"500pt\" svg:y=\"120pt\" svg:width=\"400pt\" svg:height=\"160pt\"><table:table><table:table-column table:number-columns-repeated=\"4\" table:style-name=\"co1\"/>");
            for (int r = 0; r < 4; r++)
            {
                pages.Append("<table:table-row table:style-name=\"ro1\">");
                for (int c = 0; c < 4; c++)
                {
                    pages.Append(CultureInfo.InvariantCulture, $"<table:table-cell table:style-name=\"ce1\"><text:p>R{r}C{c}</text:p></table:table-cell>");
                }

                pages.Append("</table:table-row>");
            }

            pages.Append("</table:table></draw:frame>")
                .Append("<presentation:notes><draw:page-thumbnail presentation:class=\"page\" svg:x=\"1in\" svg:y=\"1in\" svg:width=\"5in\" svg:height=\"2.8in\"/>")
                .Append("<draw:frame presentation:class=\"notes\" svg:x=\"1in\" svg:y=\"4.5in\" svg:width=\"5in\" svg:height=\"4in\"><draw:text-box><text:p>Speaker notes for this slide.</text:p></draw:text-box></draw:frame></presentation:notes>")
                .Append("</draw:page>");
        }

        string content = $"<office:document-content {Ns}><office:automatic-styles>"
            + "<style:style style:name=\"dp1\" style:family=\"drawing-page\"><style:drawing-page-properties presentation:transition-type=\"automatic\" presentation:duration=\"PT00H00M03S\" smil:type=\"fade\" smil:subtype=\"crossfade\"/></style:style>"
            + "<style:style style:name=\"gr1\" style:family=\"graphic\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#4472c4\" draw:stroke=\"solid\" svg:stroke-color=\"#2f528f\" svg:stroke-width=\"1pt\" draw:textarea-vertical-align=\"middle\"/></style:style>"
            + "<style:style style:name=\"co1\" style:family=\"table-column\"><style:table-column-properties style:column-width=\"100pt\"/></style:style>"
            + "<style:style style:name=\"ro1\" style:family=\"table-row\"><style:table-row-properties style:row-height=\"40pt\"/></style:style>"
            + "<style:style style:name=\"ce1\" style:family=\"table-cell\"><style:graphic-properties draw:fill=\"solid\" draw:fill-color=\"#dae3f3\"/><style:table-cell-properties fo:border=\"0.5pt solid #ffffff\" fo:padding=\"0.05in\"/></style:style>"
            + $"</office:automatic-styles><office:body><office:presentation>{pages}</office:presentation></office:body></office:document-content>";
        string styles = $"<office:document-styles {Ns}><office:styles>"
            + "<style:style style:name=\"Office-title\" style:family=\"presentation\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/><style:text-properties fo:font-size=\"44pt\" style:font-name=\"Calibri Light\"/></style:style>"
            + "<style:style style:name=\"Office-outline1\" style:family=\"presentation\"><style:graphic-properties draw:fill=\"none\" draw:stroke=\"none\"/><style:text-properties fo:font-size=\"28pt\" style:font-name=\"Calibri\"/></style:style>"
            + "</office:styles><office:automatic-styles><style:page-layout style:name=\"PM1\"><style:page-layout-properties fo:page-width=\"13.333in\" fo:page-height=\"7.5in\"/></style:page-layout></office:automatic-styles>"
            + "<office:master-styles><style:master-page style:name=\"Office\" style:page-layout-name=\"PM1\">"
            + "<draw:frame presentation:style-name=\"Office-title\" presentation:class=\"title\" svg:x=\"0.5in\" svg:y=\"0.3in\" svg:width=\"12.3in\" svg:height=\"1.2in\"><draw:text-box/></draw:frame>"
            + "<draw:frame presentation:style-name=\"Office-outline1\" presentation:class=\"outline\" svg:x=\"0.5in\" svg:y=\"1.7in\" svg:width=\"12.3in\" svg:height=\"5in\"><draw:text-box/></draw:frame>"
            + "</style:master-page></office:master-styles></office:document-styles>";

        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text, CompressionLevel level)
            {
                using Stream entry = zip.CreateEntry(name, level).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }

            Add("mimetype", "application/vnd.oasis.opendocument.presentation", CompressionLevel.NoCompression);
            Add("content.xml", content, CompressionLevel.Optimal);
            Add("styles.xml", styles, CompressionLevel.Optimal);
            Add("META-INF/manifest.xml",
                "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\" manifest:version=\"1.3\">"
                + "<manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"application/vnd.oasis.opendocument.presentation\"/>"
                + "<manifest:file-entry manifest:full-path=\"content.xml\" manifest:media-type=\"text/xml\"/>"
                + "<manifest:file-entry manifest:full-path=\"styles.xml\" manifest:media-type=\"text/xml\"/></manifest:manifest>",
                CompressionLevel.Optimal);
        }

        return stream.ToArray();
    }
}

/// <summary>The 50-slide deck of <see cref="PptxBenchmarks"/> saved as PPTX and as ODP, and the ODP deck saved as ODP again.</summary>
[MemoryDiagnoser]
public class OdpSaveBenchmarks
{
    private Presentation fromPptx = null!;
    private Presentation fromOdp = null!;

    [GlobalSetup]
    public void Setup()
    {
        OdpBenchmarks odp = new();
        odp.Setup();
        PptxBenchmarks pptx = new();
        pptx.Setup();
        fromPptx = Presentation.Load(new MemoryStream(pptx.File, writable: false));
        fromOdp = Presentation.Load(new MemoryStream(odp.File, writable: false));
    }

    [Benchmark(Baseline = true, Description = "Save 50 slides as PPTX")]
    public long SavePptx() => Save(fromPptx, PresentationFormat.Pptx);

    [Benchmark(Description = "Save 50 slides as ODP")]
    public long SaveOdp() => Save(fromPptx, PresentationFormat.Odp);

    [Benchmark(Description = "Save 50 slides read from ODP as ODP")]
    public long SaveOdpFromOdp() => Save(fromOdp, PresentationFormat.Odp);

    private static long Save(Presentation deck, PresentationFormat format)
    {
        using MemoryStream stream = new();
        deck.Save(stream, new PresentationSaveOptions { Format = format });
        return stream.Length;
    }
}

/// <summary>Saves a deck of 20 slides, a chart each (column, line, pie and scatter in turn), as ODP: each chart an ODF chart object with its picture.</summary>
[MemoryDiagnoser]
public class OdpChartSaveBenchmarks
{
    private static readonly ChartType[] Types = [ChartType.Column, ChartType.Line, ChartType.Pie, ChartType.Scatter];
    private Presentation deck = null!;

    [GlobalSetup]
    public void Setup()
    {
        deck = Presentation.Create();
        for (int i = 0; i < 20; i++)
        {
            Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
            Chart chart = Chart.Create(Types[i % Types.Length]);
            for (int s = 0; s < 3; s++)
            {
                chart.Plots[0].Series.Add([1 + s, 4 - s, 2.5, 3 + i % 4, 5], ["Jan", "Feb", "Mar", "Apr", "May"], "Series " + (s + 1).ToString(CultureInfo.InvariantCulture));
            }

            chart.HasTitle = true;
            chart.Title.Text = "Chart " + (i + 1).ToString(CultureInfo.InvariantCulture);
            slide.Shapes.AddChart(chart, new ShapeTransform(914400, 914400, 6400800, 4114800));
        }
    }

    [Benchmark(Baseline = true, Description = "Save 20 chart slides as PPTX")]
    public long SavePptx() => Save(PresentationFormat.Pptx);

    [Benchmark(Description = "Save 20 chart slides as ODP")]
    public long SaveOdp() => Save(PresentationFormat.Odp);

    private long Save(PresentationFormat format)
    {
        using MemoryStream stream = new();
        deck.Save(stream, new PresentationSaveOptions { Format = format });
        return stream.Length;
    }
}
