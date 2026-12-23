using System.Text;

using Egami;
using Egami.Colors;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

public sealed partial class XpsTests
{
    private static bool Skipped(PdfDocument pdf) => pdf.Warnings.Any(w => w.Code == PdfWarningCode.XpsContentSkipped);

    private static string Glyph(string attributes) => $"<Glyphs FontUri=\"{FontName}\" OriginX=\"10\" OriginY=\"60\" Fill=\"#000000\" {attributes}/>";

    // ECMA-388 12.1: FontRenderingEmSize is required and not negative; zero draws nothing and is no fault
    [Theory]
    [InlineData("", true)]
    [InlineData("FontRenderingEmSize=\"-4\"", true)]
    [InlineData("FontRenderingEmSize=\"0\"", false)]
    public void ASizeThatDrawsNothingIsSaidWhenItIsWrong(string size, bool warned)
    {
        using PdfDocument pdf = Convert(Glyph($"UnicodeString=\"M\" {size}"));

        Assert.Equal(warned, Skipped(pdf));
        Assert.DoesNotContain("M", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    // ECMA-388 12.1.3: a Glyphs element with neither UnicodeString nor Indices says nothing
    [Fact]
    public void GlyphsWithoutTextOrIndicesAreSaid()
    {
        using PdfDocument pdf = Convert(Glyph("FontRenderingEmSize=\"20\""));

        Assert.True(Skipped(pdf));
    }

    // ECMA-388 12.1.6 style simulations on sideways text keep the text
    [Fact]
    public void SidewaysItalicTextKeepsItsText()
    {
        using PdfDocument pdf = Convert(Glyph("FontRenderingEmSize=\"20\" IsSideways=\"true\" StyleSimulations=\"ItalicSimulation\" UnicodeString=\"MM\""));

        Assert.Equal("MM", string.Concat(pdf.Pages[0].ExtractText().Where(c => !char.IsWhiteSpace(c))));
        Assert.Empty(pdf.Warnings);
    }

    // ECMA-388 12.1.6: sideways italic skews the character's right edge down, which leans the page's verticals to the right
    [Fact]
    public void SidewaysItalicLeansAsUprightItalicDoes()
    {
        using PdfDocument pdf = ConvertText("<Glyphs Fill=\"#000000\" FontRenderingEmSize=\"64\" OriginX=\"4\" OriginY=\"48\" IsSideways=\"true\" StyleSimulations=\"ItalicSimulation\" UnicodeString=\"I\"/>");

        // A sideways I is a bar lying flat, whose ends now slant.
        (_, int top, _, int bottom) = Ink(pdf, 0, 96);
        Assert.True(FirstDark(pdf, top + 1) > FirstDark(pdf, bottom - 1) + 1);
    }

    private static int FirstDark(PdfDocument pdf, int y)
    {
        int x = 0;
        while (x < 95 && Pixel(pdf, x, y).R >= 128)
        {
            x++;
        }

        return x;
    }

    // ECMA-388 12.1.1: the FontUri fragment is a face number
    [Fact]
    public void AFaceThatIsNotANumberIsSaid()
    {
        using PdfDocument pdf = Convert($"<Glyphs FontUri=\"{FontName}#x\" FontRenderingEmSize=\"20\" OriginX=\"0\" OriginY=\"40\" Fill=\"#000000\" UnicodeString=\"M\"/>");

        Assert.True(Skipped(pdf));
    }

    // ECMA-388 9.3.4 xml:lang of the first page is the document's language
    [Fact]
    public void TheFirstPagesLanguageIsTheDocuments()
    {
        using PdfDocument pdf = Convert("");

        Assert.Equal("en-US", pdf.Catalog.Get<PdfString>("Lang")!.ToText());
    }

    // ECMA-388 18.6.8 a degenerate figure shows its caps when they are not flat
    [Theory]
    [InlineData("Round", 0)]
    [InlineData("Flat", 255)]
    public void AZeroLengthFigureIsItsCaps(string cap, int expected)
    {
        using PdfDocument pdf = Convert($"<Path Stroke=\"#000000\" StrokeThickness=\"20\" StrokeStartLineCap=\"{cap}\" StrokeEndLineCap=\"{cap}\" Data=\"M48,48 L48,48\"/>");

        Assert.Equal(expected, Pixel(pdf, 48, 48).R);
    }

    // ECMA-388 11.2.2 IsStroked="false": the figure's line caps are not put at the gap
    [Fact]
    public void NoLineCapBesideAnUnstrokedSegment()
    {
        using PdfDocument pdf = Convert(
            "<Path Stroke=\"#000000\" StrokeThickness=\"20\" StrokeStartLineCap=\"Square\" StrokeEndLineCap=\"Square\"><Path.Data><PathGeometry><PathFigure StartPoint=\"20,48\">"
            + "<PolyLineSegment Points=\"40,48\"/><PolyLineSegment Points=\"70,48\" IsStroked=\" false \"/></PathFigure></PathGeometry></Path.Data></Path>");

        Assert.Equal(0, Pixel(pdf, 12, 48).R);
        Assert.Equal(255, Pixel(pdf, 45, 48).R);
    }

    // ECMA-388 18.6.4 a dash array of zeros leaves the stroke solid
    [Fact]
    public void AnAllZeroDashArrayIsSolid()
    {
        using PdfDocument pdf = Convert("<Path Stroke=\"#000000\" StrokeThickness=\"10\" StrokeDashArray=\"0 0\" Data=\"M0,48 H96\"/>");

        Assert.Equal(0, Pixel(pdf, 48, 48).R);
    }

    // ECMA-388 14.2.2 a resource reference; 9.3.2 a property given twice
    [Fact]
    public void AResourceReferenceMayEndInSpaceAndTwiceIsSaid()
    {
        using PdfDocument pdf = Convert(
            "<Canvas><Canvas.Resources><ResourceDictionary><SolidColorBrush x:Key=\"k\" Color=\"#000000\"/></ResourceDictionary></Canvas.Resources>"
            + "<Path Fill=\"{StaticResource k} \" Data=\"M0,0 H40 V40 H0 Z\"/></Canvas>"
            + "<Path Fill=\"#000000\" Data=\"M50,50 H90 V90 H50 Z\"><Path.Fill><SolidColorBrush Color=\"#FF0000\"/></Path.Fill></Path>");

        Assert.Equal(0, Pixel(pdf, 20, 20).R);
        Assert.Equal(0, Pixel(pdf, 70, 70).R);
        Assert.Contains("twice", Assert.Single(pdf.Warnings).Message, StringComparison.Ordinal);
    }

    // ECMA-388 16.2.1 the innermost link is the one followed
    [Fact]
    public void AChildsLinkLiesOverItsCanvass()
    {
        using PdfDocument pdf = Convert($"<Canvas FixedPage.NavigateUri=\"https://example.org/outer\">{Box(0, 0, "FixedPage.NavigateUri=\"https://example.org/inner\"")}{Box(0, 30)}</Canvas>");

        string[] uris = [.. pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>().Select(l => ((PdfUriAction)l.Action!).Uri!)];
        Assert.Equal("https://example.org/inner", uris[^1]);
        Assert.Contains("https://example.org/outer", uris[..^1]);
    }

    // ECMA-388 16.2.1 a link's area ends at the element's Clip
    [Fact]
    public void ALinksAreaIsClipped()
    {
        using PdfDocument pdf = Convert(Box(0, 0, "Clip=\"M0,0 H10 V10 H0 Z\" FixedPage.NavigateUri=\"https://example.org/\""));

        PdfRectangle area = Assert.Single(pdf.Pages[0].Annotations).Rectangle;
        Assert.Equal((7.5, 7.5), (area.Width, area.Height));
    }

    // ECMA-388 16.2.3 a number after a document's address counts the pages of the whole sequence
    [Fact]
    public void APageNumberCountsTheWholeSequence()
    {
        XpsFile xps = new();
        xps.Document(Page(Box(0, 0, "FixedPage.NavigateUri=\"../../2/FixedDocument.fdoc#3\""), 96, 96), Page("", 96, 96));
        xps.Document(Page("", 96, 96), Page("", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal(2, Assert.Single(pdf.Pages[0].Annotations.OfType<PdfLinkAnnotation>()).Destination!.GetPageIndex(pdf));
    }

    // ECMA-388 16.1.1 a story goes on in the order its StoryFragmentReferences give, not the pages'
    [Fact]
    public void AStoryFollowsItsReferences()
    {
        XpsFile xps = new();
        xps.Document(Page(Line("a", 20), 96, 96), Page(Line("b", 20), 96, 96));
        Structure(xps, "<Story StoryName=\"body\"><StoryFragmentReference Page=\"2\"/><StoryFragmentReference Page=\"1\"/></Story>");
        Fragments(xps, 1, "<StoryFragment StoryName=\"body\" FragmentType=\"Content\"><StoryBreak/><TableStructure><TableRowGroupStructure><TableRowStructure><TableCellStructure><ParagraphStructure><NamedElement NameReference=\"a\"/></ParagraphStructure></TableCellStructure></TableRowStructure></TableRowGroupStructure></TableStructure></StoryFragment>");
        Fragments(xps, 2, "<StoryFragment StoryName=\"body\" FragmentType=\"Content\"><ParagraphStructure><NamedElement NameReference=\"b\"/></ParagraphStructure><StoryBreak/></StoryFragment>");

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal("Document(Sect(P,Table(TBody(TR(TD(P))))))", Tree(pdf.Structure.Root!));
    }

    // ECMA-388 16.4 a canvas with an alternate text is one figure
    [Fact]
    public void ACanvasWithATextForItIsAFigure()
    {
        XpsFile xps = new();
        xps.Document(Page($"<Canvas AutomationProperties.Name=\"Two boxes\">{Box(0, 0)}{Box(0, 30)}</Canvas>{Line("a", 80)}", 96, 96));
        Fragments(xps, 1, "<StoryFragment><ParagraphStructure><NamedElement NameReference=\"a\"/></ParagraphStructure></StoryFragment>");

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal("Two boxes", Assert.Single(pdf.Structure.Root!.DescendantsAndSelf(), e => e.Type == PdfStructureType.Figure).AlternateText);
    }

    // ECMA-388 9.3 (ECMA-376 Part 3): an element may declare itself ignorable, and AlternateContent may declare for its branch
    [Fact]
    public void IgnorableDeclaredWhereItIsUsed()
    {
        const string Mc = "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"";
        using PdfDocument pdf = Convert(
            $"<v:Thing xmlns:v=\"urn:v\" {Mc} mc:Ignorable=\"v\"/>"
            + $"<mc:AlternateContent {Mc} xmlns:v=\"urn:v\" mc:Ignorable=\"v\"><mc:Fallback><v:Thing/><Path Fill=\"#000000\" Data=\"M0,0 H40 V40 H0 Z\"/></mc:Fallback></mc:AlternateContent>");

        Assert.Equal(0, Pixel(pdf, 20, 20).R);
        Assert.Empty(pdf.Warnings);
    }

    // ECMA-388 9.3.1 a relationships part with a DTD is not read, which is said
    [Fact]
    public void ADamagedRelationshipsPartIsSaid()
    {
        XpsFile xps = new();
        xps.Document(Page("", 96, 96));
        xps.Add("/Documents/1/Pages/_rels/1.fpage.rels", "application/vnd.openxmlformats-package.relationships+xml", Encoding.UTF8.GetBytes("<!DOCTYPE a []><Relationships/>"));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes(), new PdfXpsOptions());

        Assert.True(Skipped(pdf));
    }

    // ECMA-388 10.1 a sequence with no pages is not a document; 10.2 a page is used once
    [Fact]
    public void PagesAreNamedOnce()
    {
        XpsFile empty = new();
        Assert.Throws<PdfException>(() => PdfDocument.FromXps(empty.Bytes()));

        XpsFile twice = new();
        twice.Document(Page("", 96, 96));
        byte[] file = Repeat(twice, "/Documents/1/FixedDocument.fdoc", "<PageContent Source=\"Pages/1.fpage\"></PageContent>");

        using PdfDocument pdf = PdfDocument.FromXps(file);

        Assert.Single(pdf.Pages);
        Assert.True(Skipped(pdf));
    }

    // ECMA-388 10.3.1 BleedBox that just reaches the page's edges, in numbers that do not add exactly
    [Fact]
    public void ABleedBoxMayEndAtThePagesEdge()
    {
        XpsFile xps = new();
        xps.Document("<FixedPage xmlns=\"NS\" Width=\"100.3\" Height=\"100\" xml:lang=\"en\" BleedBox=\"-0.1,-0.1,100.4,100.2\"/>");

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.True(pdf.Pages[0].MediaBox.Width > 75.25);
    }

    // ECMA-388 17 (ECMA-376 Part 2) keywords given one value element each
    [Fact]
    public void KeywordsInValuesAreKeptApart()
    {
        XpsFile xps = new();
        xps.Document(Page("", 96, 96));
        xps.Add("/meta.xml", "application/vnd.openxmlformats-package.core-properties+xml", Encoding.UTF8.GetBytes(
            "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\"><cp:keywords><cp:value>one</cp:value><cp:value>two</cp:value></cp:keywords></cp:coreProperties>"));
        xps.PackageRelationships.Add(("http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties", "/meta.xml"));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal("one, two", pdf.Metadata.Keywords);
    }

    // ECMA-388 13.7 and 18.3.3: outside the cone of an outside origin is the last stop's colour, alpha and all
    [Fact]
    public void OutsideTheConeIsTheLastColourAtItsAlpha()
    {
        using PdfDocument pdf = Convert(
            "<Path Data=\"M0,0 H96 V96 H0 Z\"><Path.Fill><RadialGradientBrush MappingMode=\"Absolute\" Center=\"60,48\" GradientOrigin=\"10,48\" RadiusX=\"20\" RadiusY=\"20\">"
            + Stops("RadialGradientBrush", ("#FF000000", "0"), ("#80000000", "1")) + "</RadialGradientBrush></Path.Fill></Path>");

        Assert.InRange(Pixel(pdf, 3, 5).R, 122, 132);
        Assert.InRange(Pixel(pdf, 3, 90).R, 122, 132);
    }

    // ECMA-388 13.5.1 ScRgbLinearInterpolation: a colour taken at an end with no stop is blended in linear light
    [Fact]
    public void AnEndColourIsBlendedInLinearLight()
    {
        using PdfDocument pdf = Convert(
            "<Path Data=\"M0,0 H96 V96 H0 Z\"><Path.Fill><LinearGradientBrush ColorInterpolationMode=\"ScRgbLinearInterpolation\" MappingMode=\"Absolute\" StartPoint=\"0,0\" EndPoint=\"96,0\">"
            + Stops("LinearGradientBrush", ("#000000", "-1"), ("#FFFFFF", "1")) + "</LinearGradientBrush></Path.Fill></Path>");

        // Half the light is 188 in sRGB, not 128.
        Assert.InRange(Pixel(pdf, 0, 48).R, 182, 195);
    }

    // ECMA-388 18.1.3 and 18.7.1 a brush whose transform has no inverse is its average colour
    [Fact]
    public void ABrushSquashedFlatIsItsAverage()
    {
        using PdfDocument pdf = Convert(
            "<Path Data=\"M0,0 H96 V96 H0 Z\"><Path.Fill><LinearGradientBrush Transform=\"0,0,0,0,0,0\" MappingMode=\"Absolute\" StartPoint=\"0,0\" EndPoint=\"96,0\">"
            + Stops("LinearGradientBrush", ("#000000", "0"), ("#FFFFFF", "1")) + "</LinearGradientBrush></Path.Fill></Path>");

        Assert.InRange(Pixel(pdf, 48, 48).R, 126, 129);
    }

    // ECMA-388 18.7.3 tiles are spaced exactly
    [Fact]
    public void TilesKeepTheirSpacing()
    {
        using PdfDocument pdf = Convert($"<Path Data=\"M0,0 H96 V96 H0 Z\"><Path.Fill><VisualBrush Viewbox=\"0,0,8,8\" Viewport=\"0,0,8,8\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" TileMode=\"Tile\"><VisualBrush.Visual>{Box(0, 0)}</VisualBrush.Visual></VisualBrush></Path.Fill></Path>");

        PdfDictionary patterns = pdf.Pages[0].Resources!.Get<PdfDictionary>("Pattern")!;
        Assert.Equal(2, ((PdfStream)patterns.Entries.Single().Value.Resolve()).Dictionary.GetInt("TilingType"));
    }

    // ECMA-388 9.1.5.3 a TIFF resolution without a unit is per inch
    [Fact]
    public void ATiffWithoutAResolutionUnitIsPerInch()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4);
        raster.Row(0).Fill(new Rgb8(0, 0, 0));
        raster.Metadata.Resolution = new Resolution(192, 192, ResolutionUnit.None);
        using MemoryStream tiff = new();
        raster.Save(tiff, TiffFormat.Info);
        XpsFile xps = new();
        xps.Add("/a.tif", "image/tiff", tiff.ToArray());
        xps.Document(Page(
            "<Path Data=\"M0,0 H96 V96 H0 Z\"><Path.Fill><ImageBrush ImageSource=\"/a.tif\" Viewbox=\"0,0,2,2\" ViewboxUnits=\"Absolute\" Viewport=\"0,0,96,96\" ViewportUnits=\"Absolute\"/></Path.Fill></Path>",
            96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        // The whole picture, 2 units across, fills the page: its black first row is the top quarter.
        Assert.Equal(0, Pixel(pdf, 80, 10).R);
    }

    // ECMA-388 15.2: of an n-channel colour of three that cannot be used, the first channel alone is read, as gray
    [Fact]
    public void AnUnusableThreeChannelColourIsItsFirstChannel()
    {
        XpsFile xps = new();
        xps.Add("/three.icc", Profile, Icc("spac", "3CLR"));
        xps.Document(Page("<Path Fill=\"ContextColor /three.icc 1,0.5,0,0\" Data=\"M0,0 H96 V96 H0 Z\"/>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Rgba8 pixel = Pixel(pdf, 48, 48);
        Assert.True(pixel.R == pixel.G && pixel.G == pixel.B && pixel.R is > 100 and < 200, pixel.ToString());
    }

    // ECMA-388 15.3: a picture's gray profile cannot describe colours, which are then kept as they are
    [Fact]
    public void AColourPictureDoesNotTakeAGrayProfile()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4);
        for (int y = 0; y < 4; y++)
        {
            raster.Row(y).Fill(new Rgb8(0, 0, 255));
        }

        raster.Metadata.IccProfile = ColorProfile.GraySrgb.ToIcc();
        using MemoryStream png = new();
        raster.Save(png, "png");
        XpsFile xps = new();
        xps.Add("/a.png", "image/png", png.ToArray());
        xps.Document(Page(
            "<Path Data=\"M0,0 H96 V96 H0 Z\"><Path.Fill><ImageBrush ImageSource=\"/a.png\" Viewbox=\"0,0,4,4\" ViewboxUnits=\"Absolute\" Viewport=\"0,0,96,96\" ViewportUnits=\"Absolute\"/></Path.Fill></Path>",
            96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Rgba8 pixel = Pixel(pdf, 48, 48);
        Assert.True(pixel.B > 200 && pixel.R < 60, pixel.ToString());
    }

    /// <summary>The package with a part's first child written twice.</summary>
    private static byte[] Repeat(XpsFile xps, string part, string child)
    {
        byte[] bytes = xps.Bytes();
        using MemoryStream file = new();
        file.Write(bytes);
        using (System.IO.Compression.ZipArchive zip = new(file, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            System.IO.Compression.ZipArchiveEntry entry = zip.GetEntry(part.TrimStart('/'))!;
            string xml;
            using (StreamReader reader = new(entry.Open()))
            {
                xml = reader.ReadToEnd();
            }

            entry.Delete();
            using Stream written = zip.CreateEntry(part.TrimStart('/')).Open();
            written.Write(Encoding.UTF8.GetBytes(xml.Replace(child, child + child, StringComparison.Ordinal)));
        }

        return file.ToArray();
    }
}
