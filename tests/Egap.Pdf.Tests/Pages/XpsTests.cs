using System.Globalization;
using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Fonts;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

/// <summary>XPS and OpenXPS to PDF. Each test names the ECMA-388 (OpenXPS, first edition) clause it checks.</summary>
public sealed class XpsTests
{
    private const string Microsoft = "http://schemas.microsoft.com/xps/2005/06";
    private const string OpenXps = "http://schemas.openxps.org/oxps/v1.0";
    private const string FontName = "/Resources/Fonts/noto.ttf";

    private static readonly byte[] NotoBytes = File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));
    private static readonly Typeface Noto = Typeface.FromMemory(NotoBytes);

    // 9.1 Package and parts, 10 fixed documents and pages
    [Theory]
    [InlineData(Microsoft)]
    [InlineData(OpenXps)]
    public void EveryPageOfEveryDocumentBecomesAPage(string ns)
    {
        XpsFile xps = new(ns);
        xps.Document(Page("", 96, 192), Page("", 288, 96));
        xps.Document(Page("", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(
            [(72.0, 144.0), (216.0, 72.0), (72.0, 72.0)],
            pdf.Pages.Select(p => (p.MediaBox.Width, p.MediaBox.Height)));
        Assert.Empty(pdf.Warnings);
    }

    // 10.3 FixedPage, chosen with PdfXpsOptions
    [Fact]
    public void KeepsThePagesAskedForInTheOrderGiven()
    {
        XpsFile xps = new();
        xps.Document(Page("", 96, 96), Page("", 192, 96), Page("", 288, 96));

        using PdfDocument pdf = PdfDocument.FromXps(new MemoryStream(xps.Bytes()), new PdfXpsOptions { Pages = PdfPageRange.Parse("3,1") });

        Assert.Equal([216.0, 72.0], pdf.Pages.Select(p => p.MediaBox.Width));
    }

    // 9.1.1 the StartPart relationship
    [Fact]
    public void RefusesWhatIsNotAnXpsDocument()
    {
        Assert.Throws<PdfException>(() => PdfDocument.FromXps("not a package"u8.ToArray()));

        using MemoryStream file = new();
        using (ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream entry = zip.CreateEntry("[Content_Types].xml").Open();
            entry.Write("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"u8);
        }

        Assert.Throws<PdfException>(() => PdfDocument.FromXps(file.ToArray()));
    }

    // 9.1 interleaved pieces (ECMA-376 Part 2, 7.2.5)
    [Fact]
    public void JoinsAPartStoredInPieces()
    {
        XpsFile xps = new();
        xps.Document(Page("""<Path Fill="#FF0000" Data="M0,0 H96 V96 H0 Z"/>""", 96, 96));
        byte[] page = xps.Parts["/Documents/1/Pages/1.fpage"];
        xps.Parts.Remove("/Documents/1/Pages/1.fpage");
        xps.Parts["/Documents/1/Pages/1.fpage/[0].piece"] = page[..20];
        xps.Parts["/Documents/1/Pages/1.fpage/[1].last.piece"] = page[20..];

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(pdf, 48, 48));
    }

    // 9.3 markup compatibility (ECMA-376 Part 3)
    [Fact]
    public void TakesTheFallbackAndSkipsWhatMayBeIgnored()
    {
        XpsFile xps = new();
        xps.Document(Page(
            """
            <mc:AlternateContent>
              <mc:Choice Requires="n"><n:Shiny/></mc:Choice>
              <mc:Fallback><Path Fill="#00FF00" Data="M0,0 H48 V96 H0 Z"/></mc:Fallback>
            </mc:AlternateContent>
            <n:Extra><Path Fill="#000000" Data="M48,0 H96 V96 H48 Z"/></n:Extra>
            """,
            96,
            96,
            """xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" xmlns:n="urn:newer" mc:Ignorable="n" """));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(new Rgba8(0, 255, 0, 255), Pixel(pdf, 24, 48));
        Assert.Equal(new Rgba8(255, 255, 255, 255), Pixel(pdf, 72, 48));
        Assert.Empty(pdf.Warnings);
    }

    // 9.3 markup compatibility: ProcessContent keeps an ignored element's children, MustUnderstand refuses the part
    [Theory]
    [InlineData("""mc:Ignorable="n" mc:ProcessContent="n:Wrapper" """, 0)]
    [InlineData("""mc:MustUnderstand="n" """, 1)]
    public void ProcessesContentAndMustUnderstand(string attributes, int warnings)
    {
        XpsFile xps = new();
        xps.Document(Page(
            """<n:Wrapper><Path Fill="#000000" Data="M0,0 H96 V96 H0 Z"/></n:Wrapper>""",
            96,
            96,
            $"""xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" xmlns:n="urn:newer" {attributes}"""));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(warnings, pdf.Warnings.Count);
        Assert.Equal(warnings == 0 ? 0 : 255, Pixel(pdf, 48, 48).R);
    }

    // 18.6 StrokeLineJoin and StrokeMiterLimit
    [Theory]
    [InlineData("Miter", true)]
    [InlineData("Bevel", false)]
    [InlineData("Round", false)]
    public void JoinsStrokedLines(string join, bool cornerFilled)
    {
        using PdfDocument pdf = Convert($"""<Path Stroke="#000000" StrokeThickness="24" StrokeLineJoin="{join}" StrokeMiterLimit="4" Data="M20,90 V20 H90"/>""");

        Assert.Equal(cornerFilled, Pixel(pdf, 9, 9).R < 128);
    }

    // 9.1.5 picture formats: JPEG and TIFF as well as PNG (JPEG XR has no writer here; the gate draws WPF's)
    [Theory]
    [InlineData("jpg", "image/jpeg")]
    [InlineData("tif", "image/tiff")]
    public void ReadsEveryPictureFormat(string format, string type)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16);
        for (int y = 0; y < 16; y++)
        {
            raster.Row(y).Fill(new Rgb8(0, 0, 0));
        }

        using MemoryStream file = new();
        raster.Save(file, format);
        XpsFile xps = new();
        xps.Add($"/Resources/p.{format}", type, file.ToArray());
        xps.Document(Page(
            $"""<Path Data="M0,0 H96 V96 H0 Z"><Path.Fill><ImageBrush ImageSource="/Resources/p.{format}" Viewbox="0,0,16,16" Viewport="0,0,96,96"/></Path.Fill></Path>""",
            96,
            96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.InRange(Pixel(pdf, 48, 48).R, 0, 3);
        Assert.Empty(pdf.Warnings);
    }

    // 10.3.1 BleedBox and 10.3.2 ContentBox
    [Fact]
    public void KeepsBleedAndContentBoxes()
    {
        XpsFile xps = new();
        xps.Document(Page("", 96, 192, """BleedBox="-8,-16,112,224" ContentBox="8,8,80,100" """));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfPage page = pdf.Pages[0];
        Assert.Equal(new PdfRectangle(0, 0, 84, 168), page.MediaBox);
        Assert.Equal(new PdfRectangle(0, 0, 84, 168), page.BleedBox);
        Assert.Equal(new PdfRectangle(6, 12, 78, 156), page.CropBox);
        Assert.Equal(new PdfRectangle(6, 12, 78, 156), page.TrimBox);
        Assert.Equal(new PdfRectangle(12, 75, 72, 150), page.ArtBox);
    }

    // 11.2.3 abbreviated geometry and its fill rule
    [Theory]
    [InlineData("F0 M0,0 H96 V96 H0 Z M24,24 h48 v48 h-48 z", 255)]
    [InlineData("F1 M0,0 H96 V96 H0 Z M24,24 h48 v48 h-48 z", 0)]
    [InlineData("M0,0 96,0 96,96 0,96 M24,24 L72,24 72,72 24,72", 255)]
    public void FillsByTheFillRule(string data, int middle)
    {
        using PdfDocument pdf = Convert($"""<Path Fill="#000000" Data="{data}"/>""");

        Assert.Equal((byte)middle, Pixel(pdf, 48, 48).R);
        Assert.Equal(0, Pixel(pdf, 8, 48).R);
    }

    // 11.2.3 curve commands: C, Q, S and A
    [Theory]
    [InlineData("M0,96 C0,0 96,0 96,96 Z")]
    [InlineData("M0,96 Q48,-48 96,96 Z")]
    [InlineData("M0,96 C0,48 24,24 48,24 S96,48 96,96 Z")]
    [InlineData("M0,96 A48,48 0 0 1 96,96 Z")]
    [InlineData("m0,96 a48,48,0,0,1,96,0z")]
    public void DrawsCurves(string data)
    {
        using PdfDocument pdf = Convert($"""<Path Fill="#000000" Data="{data}"/>""");

        Assert.Equal(0, Pixel(pdf, 48, 80).R);
        Assert.Equal(255, Pixel(pdf, 2, 40).R);
        Assert.Empty(pdf.Warnings);
    }

    // 11.2.1 PathGeometry, 11.2.2 figures and segments: IsStroked and IsFilled
    [Fact]
    public void StrokesOnlyStrokedSegmentsAndFillsOnlyFilledFigures()
    {
        using PdfDocument pdf = Convert(
            """
            <Path Fill="#FF0000" Stroke="#000000" StrokeThickness="8">
              <Path.Data><PathGeometry>
                <PathFigure StartPoint="8,8">
                  <PolyLineSegment Points="88,8"/>
                  <PolyLineSegment Points="88,40" IsStroked="false"/>
                  <PolyLineSegment Points="8,40"/>
                </PathFigure>
                <PathFigure StartPoint="8,56" IsFilled="false" IsClosed="true">
                  <PolyLineSegment Points="88,56 88,88 8,88"/>
                </PathFigure>
              </PathGeometry></Path.Data>
            </Path>
            """);

        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(pdf, 48, 24));
        Assert.Equal(new Rgba8(0, 0, 0, 255), Pixel(pdf, 48, 8));
        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(pdf, 86, 24));
        Assert.Equal(new Rgba8(255, 255, 255, 255), Pixel(pdf, 48, 72));
        Assert.Equal(new Rgba8(0, 0, 0, 255), Pixel(pdf, 8, 72));
    }

    // 11.2.2.2 ArcSegment, PolyBezierSegment and PolyQuadraticBezierSegment; a geometry's own Transform (14.4.5)
    [Fact]
    public void ReadsEverySegmentAndTheGeometrysTransform()
    {
        using PdfDocument pdf = Convert(
            """
            <Path Fill="#000000">
              <Path.Data><PathGeometry Transform="1,0,0,1,0,48">
                <PathFigure StartPoint="0,48">
                  <ArcSegment Point="32,48" Size="16,16" RotationAngle="0" IsLargeArc="false" SweepDirection="Clockwise"/>
                  <PolyBezierSegment Points="32,0 64,0 64,48"/>
                  <PolyQuadraticBezierSegment Points="80,0 96,48"/>
                </PathFigure>
              </PathGeometry></Path.Data>
            </Path>
            """);

        Assert.Equal(0, Pixel(pdf, 16, 90).R);
        Assert.Equal(0, Pixel(pdf, 48, 80).R);
        Assert.Equal(0, Pixel(pdf, 80, 80).R);
        Assert.Equal(255, Pixel(pdf, 48, 40).R);
    }

    // 14.4 transforms, 14.3 clipping, 14.1 canvas
    [Fact]
    public void AppliesTransformsThenClips()
    {
        using PdfDocument pdf = Convert(
            """
            <Canvas RenderTransform="1,0,0,1,48,0" Clip="M0,0 H24 V96 H0 Z">
              <Path Fill="#000000" Data="M0,0 H48 V48 H0 Z">
                <Path.RenderTransform><MatrixTransform Matrix="1,0,0,1,0,48"/></Path.RenderTransform>
              </Path>
            </Canvas>
            """);

        Assert.Equal(0, Pixel(pdf, 60, 72).R);
        Assert.Equal(255, Pixel(pdf, 84, 72).R);
        Assert.Equal(255, Pixel(pdf, 60, 24).R);
        Assert.Equal(255, Pixel(pdf, 24, 72).R);
    }

    // 14.5 composition: a canvas's opacity applies to its content as one group
    [Fact]
    public void FadesACanvasAsOne()
    {
        using PdfDocument pdf = Convert(
            """
            <Canvas Opacity="0.5">
              <Path Fill="#000000" Data="M0,0 H64 V96 H0 Z"/>
              <Path Fill="#000000" Data="M32,0 H96 V96 H32 Z"/>
            </Canvas>
            """);

        Assert.InRange(Pixel(pdf, 16, 48).R, 126, 129);
        Assert.Equal(Pixel(pdf, 16, 48), Pixel(pdf, 48, 48));
    }

    // 15.2 colour syntax: #RRGGBB, #AARRGGBB, scRGB; 13.2 SolidColorBrush
    [Theory]
    [InlineData("""Fill="#0000FF" """, 0, 0, 255)]
    [InlineData("""Fill="#800000FF" """, 127, 127, 255)]
    [InlineData("""Fill="sc#0,0.2158605,1" """, 0, 128, 255)]
    [InlineData("""Fill="#0000FF" Opacity="0.5" """, 128, 128, 255)]
    public void ReadsColours(string attributes, int r, int g, int b)
    {
        using PdfDocument pdf = Convert($"""<Path {attributes} Data="M0,0 H96 V96 H0 Z"/>""");

        Rgba8 pixel = Pixel(pdf, 48, 48);
        Assert.InRange(pixel.R, r - 1, r + 1);
        Assert.InRange(pixel.G, g - 1, g + 1);
        Assert.InRange(pixel.B, b - 1, b + 1);
    }

    // 18.6 StrokeDashArray and StrokeDashOffset, in multiples of the thickness
    [Fact]
    public void DashesStrokes()
    {
        using PdfDocument pdf = Convert("""<Path Stroke="#000000" StrokeThickness="8" StrokeDashArray="2 2" StrokeDashOffset="1" Data="M0,48 H96"/>""");

        Assert.Equal(0, Pixel(pdf, 4, 48).R);
        Assert.Equal(255, Pixel(pdf, 16, 48).R);
        Assert.Equal(0, Pixel(pdf, 32, 48).R);
    }

    // 14.2 resource dictionaries: references, redefinition and a remote dictionary (14.2.3.1)
    [Fact]
    public void FindsResourcesInScope()
    {
        XpsFile xps = new();
        xps.Add(
            "/Resources/shared.dict",
            "application/vnd.ms-package.xps-resourcedictionary+xml",
            $"""<ResourceDictionary xmlns="{Microsoft}" xmlns:x="{Microsoft}/resourcedictionary-key"><SolidColorBrush x:Key="green" Color="#00FF00"/></ResourceDictionary>""");
        xps.Document(Page(
            """
            <FixedPage.Resources><ResourceDictionary>
              <SolidColorBrush x:Key="ink" Color="#FF0000"/>
              <PathGeometry x:Key="left" Figures="M0,0 H48 V96 H0 Z"/>
            </ResourceDictionary></FixedPage.Resources>
            <Canvas>
              <Canvas.Resources><ResourceDictionary Source="/Resources/shared.dict"/></Canvas.Resources>
              <Path Fill="{StaticResource green}" Data="M48,0 H96 V48 H48 Z"/>
              <Path Fill="{StaticResource ink}" Data="{StaticResource left}"/>
            </Canvas>
            <Path Fill="{StaticResource green}" Data="M48,48 H96 V96 H48 Z"/>
            """,
            96,
            96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(pdf, 24, 48));
        Assert.Equal(new Rgba8(0, 255, 0, 255), Pixel(pdf, 72, 24));
        Assert.Equal(new Rgba8(255, 255, 255, 255), Pixel(pdf, 72, 72));
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.XpsContentSkipped && w.Message.Contains("green", StringComparison.Ordinal));
    }

    // 14.2.3 a remote dictionary is read once however many elements refer to it, and so is one that is missing
    [Fact]
    public void ReadsARemoteDictionaryOnce()
    {
        static (long Allocated, int Warnings) Draw(int references)
        {
            string brushes = string.Concat(Enumerable.Range(0, 2000).Select(i => $"<SolidColorBrush x:Key=\"b{i}\" Color=\"#FF0000\"/>"));
            XpsFile xps = new();
            xps.Add(
                "/Resources/shared.dict",
                "application/vnd.ms-package.xps-resourcedictionary+xml",
                $"""<ResourceDictionary xmlns="{Microsoft}" xmlns:x="{Microsoft}/resourcedictionary-key">{brushes}</ResourceDictionary>""");
            string canvases = string.Concat(Enumerable.Repeat(
                """
                <Canvas><Canvas.Resources><ResourceDictionary Source="/Resources/shared.dict"/></Canvas.Resources>
                  <Path Fill="{StaticResource b1999}" Data="M0,0 H96 V96 H0 Z"/></Canvas>
                <Canvas><Canvas.Resources><ResourceDictionary Source="/Resources/none.dict"/></Canvas.Resources></Canvas>
                """,
                references));
            xps.Document(Page(canvases, 96, 96));
            byte[] bytes = xps.Bytes();

            long before = GC.GetAllocatedBytesForCurrentThread();
            using PdfDocument pdf = PdfDocument.FromXps(bytes);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(new Rgba8(255, 0, 0, 255), Pixel(pdf, 48, 48));
            return (allocated, pdf.Warnings.Count);
        }

        (long once, int warned) = Draw(1);
        (long often, int warnedOften) = Draw(200);

        // Reading the dictionary again for each reference would take some hundreds of megabytes.
        Assert.InRange(often - once, long.MinValue, 20_000_000);
        Assert.Equal((1, 1), (warned, warnedOften));
    }

    // 12.1 Glyphs: text from UnicodeString, searchable, in an embedded subset
    [Fact]
    public void KeepsTextAsText()
    {
        using PdfDocument pdf = ConvertText("""<Glyphs Fill="#000000" FontRenderingEmSize="16" OriginX="8" OriginY="48" UnicodeString="Hello XPS"/>""");

        Assert.Equal("Hello XPS", pdf.Pages[0].ExtractText().Trim());
        Assert.Empty(pdf.Warnings);
    }

    // 12.1.3 Indices: advances in hundredths of the em and offsets
    [Fact]
    public void PlacesGlyphsAsIndicesSay()
    {
        using PdfDocument pdf = ConvertText("""<Glyphs Fill="#000000" FontRenderingEmSize="16" OriginX="8" OriginY="48" UnicodeString="II" Indices=",350;,,0,200"/>""");

        (int left, int top, _, _) = Ink(pdf, 0, 40);
        (int left2, int top2, _, _) = Ink(pdf, 40, 96);
        Assert.InRange(left2 - left, 55, 57);
        Assert.InRange(top - top2, 31, 33);
    }

    // 12.1.3 Indices alone, with no UnicodeString
    [Fact]
    public void ShowsGlyphsGivenByIndexAlone()
    {
        using PdfDocument pdf = ConvertText($"""<Glyphs Fill="#000000" FontRenderingEmSize="64" OriginX="24" OriginY="72" Indices="{Noto.GetGlyph('I')};{Noto.GetGlyph('I')}"/>""");

        (int left, _, int right, _) = Ink(pdf, 0, 96);
        Assert.InRange(right - left, 20, 40);
        Assert.Empty(pdf.Warnings);
    }

    // 12.1.3.2 cluster mapping: two characters shown by one glyph, one character by two
    [Fact]
    public void KeepsTheTextOfClusters()
    {
        ushort o = Noto.GetGlyph('o');
        using PdfDocument pdf = ConvertText(
            $"""<Glyphs Fill="#000000" FontRenderingEmSize="16" OriginX="8" OriginY="48" UnicodeString="ffix" Indices="(3:1){o};(1:2){o};{o}"/>""");

        Assert.Equal("ffix", pdf.Pages[0].ExtractText().Trim());
    }

    // 12.1.4 a UnicodeString starting with {} has the braces left off
    [Fact]
    public void DropsTheEscapeBeforeABrace()
    {
        using PdfDocument pdf = ConvertText("""<Glyphs Fill="#000000" FontRenderingEmSize="16" OriginX="8" OriginY="48" UnicodeString="{}{a}"/>""");

        Assert.Equal("{a}", pdf.Pages[0].ExtractText().Trim());
    }

    // 12.1.5 BidiLevel: an odd level lays glyphs leftwards from the origin
    [Fact]
    public void LaysOutRightToLeftRunsFromTheirRightEdge()
    {
        using PdfDocument pdf = ConvertText("""<Glyphs Fill="#000000" FontRenderingEmSize="24" OriginX="80" OriginY="48" BidiLevel="1" UnicodeString="IL"/>""");

        (int left, _, int right, _) = Ink(pdf, 0, 96);
        Assert.InRange(right, 70, 80);
        Assert.InRange(left, 55, 68);
    }

    // 12.1.6 style simulations
    [Fact]
    public void SimulatesBoldAndItalic()
    {
        static (int Left, int Top, int Right, int Bottom) Box(string simulations)
        {
            using PdfDocument pdf = ConvertText($"""<Glyphs Fill="#000000" FontRenderingEmSize="80" OriginX="24" OriginY="80" UnicodeString="I" StyleSimulations="{simulations}"/>""");
            return Ink(pdf, 0, 96);
        }

        var plain = Box("None");
        var bold = Box("BoldSimulation");
        var italic = Box("ItalicSimulation");

        // 2% of an em of 80 wider and taller, and no lower; the slant of 20 degrees over the letter's height.
        Assert.InRange((bold.Right - bold.Left) - (plain.Right - plain.Left), 1, 2);
        Assert.InRange(plain.Top - bold.Top, 1, 2);
        Assert.Equal(plain.Bottom, bold.Bottom);
        double height = plain.Bottom - plain.Top + 1;
        Assert.InRange((italic.Right - italic.Left) - (plain.Right - plain.Left), (height * 0.364) - 2, (height * 0.364) + 2);
    }

    // 12.1.6.1 sideways text: turned a quarter turn counter-clockwise
    [Fact]
    public void TurnsSidewaysGlyphs()
    {
        using PdfDocument pdf = ConvertText("""<Glyphs Fill="#000000" FontRenderingEmSize="64" OriginX="4" OriginY="48" IsSideways="true" UnicodeString="I"/>""");

        (int left, int top, int right, int bottom) = Ink(pdf, 0, 96);
        Assert.True(right - left > bottom - top, "A sideways I lies flat.");
        Assert.InRange((top + bottom) / 2, 46, 50);
        Assert.InRange(left, 4, 30);
    }

    // 9.1.7.3 embedded font obfuscation
    [Fact]
    public void ReadsAnObfuscatedFont()
    {
        const string Name = "4D2E3F1A-9B8C-4D5E-8F90-112233445566";
        byte[] key = System.Convert.FromHexString(Name.Replace("-", "", StringComparison.Ordinal));
        byte[] hidden = (byte[])NotoBytes.Clone();
        for (int i = 0; i < 32; i++)
        {
            hidden[i] ^= key[15 - (i % 16)];
        }

        XpsFile xps = new();
        xps.Add($"/Resources/{Name}.odttf", "application/vnd.ms-package.obfuscated-opentype", hidden);
        xps.Document(Page($"""<Glyphs Fill="#000000" FontUri="/Resources/{Name}.odttf" FontRenderingEmSize="16" OriginX="8" OriginY="48" UnicodeString="hidden"/>""", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal("hidden", pdf.Pages[0].ExtractText().Trim());
        Assert.Empty(pdf.Warnings);
    }

    // 13.4 ImageBrush: viewbox in the picture's units (its density), viewport on the page
    [Fact]
    public void PaintsAPictureBrush()
    {
        // 4 by 4 pixels at 192 dpi are 2 by 2 units: the viewbox takes the right half.
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4);
        for (int y = 0; y < 4; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < 4; x++)
            {
                row[x] = x < 2 ? new Rgb8(255, 0, 0) : new Rgb8(0, 0, 255);
            }
        }

        raster.Metadata.Resolution = new Egami.Metadata.Resolution(192, 192, Egami.Metadata.ResolutionUnit.PerInch);
        using MemoryStream png = new();
        raster.Save(png, "png");
        XpsFile xps = new();
        xps.Add("/Resources/two.png", "image/png", png.ToArray());
        xps.Document(Page(
            """
            <Path Data="M0,0 H96 V96 H0 Z">
              <Path.Fill><ImageBrush ImageSource="/Resources/two.png" Viewbox="1,0,1,2" ViewboxUnits="Absolute" Viewport="24,24,48,48" ViewportUnits="Absolute"/></Path.Fill>
            </Path>
            """,
            96,
            96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(new Rgba8(0, 0, 255, 255), Pixel(pdf, 30, 48));
        Assert.Equal(new Rgba8(0, 0, 255, 255), Pixel(pdf, 66, 48));
        Assert.Equal(new Rgba8(255, 255, 255, 255), Pixel(pdf, 12, 48));
        Assert.Equal(new Rgba8(255, 255, 255, 255), Pixel(pdf, 84, 48));
        Assert.Empty(pdf.Warnings);
    }

    // 9.3 and 10: what is broken is left out and said, and the rest is converted
    [Fact]
    public void SkipsWhatIsBroken()
    {
        XpsFile xps = new();
        xps.Add("/Resources/bad.ttf", "application/vnd.ms-opentype", "not a font"u8.ToArray());
        xps.Document(
            Page(
                """
                <Glyphs Fill="#000000" FontUri="/Resources/bad.ttf" FontRenderingEmSize="16" OriginX="8" OriginY="48" UnicodeString="x"/>
                <Glyphs Fill="#000000" FontUri="/Resources/none.ttf" FontRenderingEmSize="16" OriginX="8" OriginY="48" UnicodeString="x"/>
                <Path Data="M0,0 H96 V96 H0 Z"><Path.Fill><ImageBrush ImageSource="file:///c:/windows/win.ini" Viewbox="0,0,1,1" Viewport="0,0,1,1"/></Path.Fill></Path>
                <Path Fill="#000000" Data="M0,0 H48 V48 H0 Z nonsense"/>
                """,
                96,
                96),
            "<FixedPage");

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(0, Pixel(pdf, 24, 24).R);
        Assert.All(pdf.Warnings, w => Assert.Equal(PdfWarningCode.XpsContentSkipped, w.Code));
        Assert.Equal(5, pdf.Warnings.Count);
    }

    // 9.3: a DTD is an error
    [Fact]
    public void ReadsNoDtd()
    {
        XpsFile xps = new();
        xps.Document("""<!DOCTYPE FixedPage [<!ENTITY a "b">]>""" + Page("", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(PdfWarningCode.XpsContentSkipped, Assert.Single(pdf.Warnings).Code);
    }

    // 17 digital signatures are not carried over
    [Fact]
    public void SaysThatSignaturesAreNotKept()
    {
        XpsFile xps = new();
        xps.Document(Page("", 96, 96));
        xps.PackageRelationships.Add(("http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/origin", "/origin.sigs"));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(PdfWarningCode.XpsFeatureIgnored, Assert.Single(pdf.Warnings).Code);
    }

    private static string Page(string content, int width, int height, string attributes = "") =>
        $"""<FixedPage xmlns="NS" xmlns:x="NS/resourcedictionary-key" {attributes} Width="{width}" Height="{height}" xml:lang="en-US">{content}</FixedPage>""";

    private static PdfDocument Convert(string content)
    {
        XpsFile xps = new();
        xps.Document(Page(content, 96, 96));
        return PdfDocument.FromXps(xps.Bytes());
    }

    private static PdfDocument ConvertText(string glyphs) =>
        Convert(glyphs.Replace("<Glyphs ", $"<Glyphs FontUri=\"{FontName}\" ", StringComparison.Ordinal));

    /// <summary>A pixel of the first page drawn at 96 dpi, one pixel per XPS unit.</summary>
    private static Rgba8 Pixel(PdfDocument pdf, int x, int y)
    {
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 96 });
        return page.Row(y)[x];
    }

    /// <summary>The box of the dark pixels between two columns.</summary>
    private static (int Left, int Top, int Right, int Bottom) Ink(PdfDocument pdf, int from, int to)
    {
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 96 });
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = 0; y < page.Height; y++)
        {
            for (int x = from; x < to; x++)
            {
                if (page.Row(y)[x].R < 128)
                {
                    (left, top) = (Math.Min(left, x), Math.Min(top, y));
                    (right, bottom) = (Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return (left, top, right, bottom);
    }

    /// <summary>A small XPS package made in memory.</summary>
    private sealed class XpsFile(string ns = Microsoft)
    {
        private readonly List<List<string>> documents = [];
        private readonly Dictionary<string, string> types = [];

        public Dictionary<string, byte[]> Parts { get; } = [];

        public List<(string Type, string Target)> PackageRelationships { get; } = [];

        public void Add(string name, string type, byte[] data)
        {
            Parts[name] = data;
            types[name] = type;
        }

        public void Add(string name, string type, string xml) => Add(name, type, Encoding.UTF8.GetBytes(xml.Replace(Microsoft, ns, StringComparison.Ordinal)));

        public void Document(params string[] pages)
        {
            int number = documents.Count + 1;
            List<string> names = [];
            for (int i = 0; i < pages.Length; i++)
            {
                string name = $"/Documents/{number}/Pages/{i + 1}.fpage";
                Add(name, "application/vnd.ms-package.xps-fixedpage+xml", pages[i].Replace("\"NS", "\"" + ns, StringComparison.Ordinal));
                names.Add(name);
            }

            documents.Add(names);
        }

        public byte[] Bytes()
        {
            if (!Parts.ContainsKey(FontName))
            {
                Add(FontName, "application/vnd.ms-opentype", NotoBytes);
            }

            StringBuilder sequence = new($"<FixedDocumentSequence xmlns=\"{ns}\">");
            for (int d = 0; d < documents.Count; d++)
            {
                sequence.Append(CultureInfo.InvariantCulture, $"<DocumentReference Source=\"/Documents/{d + 1}/FixedDocument.fdoc\"/>");
                string pages = string.Concat(documents[d].Select((_, i) => $"<PageContent Source=\"Pages/{i + 1}.fpage\"/>"));
                Add($"/Documents/{d + 1}/FixedDocument.fdoc", "application/vnd.ms-package.xps-fixeddocument+xml", $"<FixedDocument xmlns=\"{ns}\">{pages}</FixedDocument>");
            }

            Add("/FixedDocumentSequence.fdseq", "application/vnd.ms-package.xps-fixeddocumentsequence+xml", sequence + "</FixedDocumentSequence>");
            string relationships = string.Concat(PackageRelationships.Prepend((ns + "/fixedrepresentation", "/FixedDocumentSequence.fdseq"))
                .Select((r, i) => $"<Relationship Id=\"R{i}\" Type=\"{r.Item1}\" Target=\"{r.Item2}\"/>"));

            using MemoryStream file = new();
            using (ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Entry(string name, byte[] data)
                {
                    using Stream entry = zip.CreateEntry(name.TrimStart('/'), CompressionLevel.Fastest).Open();
                    entry.Write(data);
                }

                string overrides = string.Concat(types.Select(t => $"<Override PartName=\"{t.Key}\" ContentType=\"{t.Value}\"/>"));
                Entry("[Content_Types].xml", Encoding.UTF8.GetBytes($"<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">{overrides}</Types>"));
                Entry("_rels/.rels", Encoding.UTF8.GetBytes($"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{relationships}</Relationships>"));
                foreach ((string name, byte[] data) in Parts)
                {
                    Entry(name, data);
                }
            }

            return file.ToArray();
        }
    }
}
