using System.Text;
using System.Xml.Linq;

namespace Egap.Spreadsheets.Tests;

/// <summary>What a save keeps of a sheet's notes and drawing when something in them changes.</summary>
public sealed class XlsxObjectSaveTests
{
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace X = "urn:schemas-microsoft-com:office:excel";
    private static readonly XNamespace Xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private const string VmlStart = "<xml xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\" xmlns:x=\"urn:schemas-microsoft-com:office:excel\">";

    /// <summary>A note on A1 of its own size and colour, and a button whose caption holds <paramref name="caption"/>.</summary>
    private static Workbook NotesAndButton(string caption)
    {
        string vml = VmlStart
            + "<v:shape id=\"_x0000_s1025\" type=\"#_x0000_t202\" style=\"position:absolute;width:400pt;height:300pt;visibility:hidden\" fillcolor=\"#ff0000\">"
            + "<x:ClientData ObjectType=\"Note\"><x:Anchor>1, 15, 0, 2, 9, 15, 20, 16</x:Anchor><x:Row>0</x:Row><x:Column>0</x:Column></x:ClientData></v:shape>"
            + $"<v:shape id=\"_x0000_s1026\" style=\"position:absolute\"><v:textbox><div>{caption}</div></v:textbox><x:ClientData ObjectType=\"Button\"/></v:shape></xml>";
        return Workbook.Load(WorkbookPackages.XlsxFile(after: "<legacyDrawing r:id=\"rId2\"/>",
            sheetRels: [("rId1", "comments", "../comments1.xml"), ("rId2", "vmlDrawing", "../drawings/vmlDrawing1.vml")],
            parts:
            [
                ("xl/comments1.xml", $"<comments xmlns=\"{XlsxSeed.Main}\"><authors><author>a</author></authors><commentList><comment ref=\"A1\" authorId=\"0\"><text><t>long</t></text></comment></commentList></comments>"),
                ("xl/drawings/vmlDrawing1.vml", vml),
            ]));
    }

    private static List<XElement> Shapes(Workbook book)
    {
        Dictionary<string, byte[]> parts = XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package);
        string name = parts.Keys.Single(k => k.EndsWith(".vml", StringComparison.Ordinal));
        return [.. XlsxSeed.Xml(parts, name).Root!.Elements(V + "shape")];
    }

    private static XElement Note(List<XElement> shapes, int row) =>
        shapes.Single(s => (string?)s.Element(X + "ClientData")?.Element(X + "Row") == row.ToString(System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void ANoteKeepsItsShapeWhenAnotherIsAdded()
    {
        Workbook book = NotesAndButton("Run");

        book.Worksheets[0].Comments.Add("B2", "x");
        List<XElement> shapes = Shapes(book);

        Assert.Equal(3, shapes.Count);
        Assert.Equal("#ff0000", (string?)Note(shapes, 0).Attribute("fillcolor"));
        Assert.Equal("1, 15, 0, 2, 9, 15, 20, 16", (string?)Note(shapes, 0).Element(X + "ClientData")!.Element(X + "Anchor"));
        Assert.Equal(shapes.Count, shapes.Select(s => (string?)s.Attribute("id")).Distinct().Count());
    }

    [Fact]
    public void AMovedNoteTakesItsShapeAlong()
    {
        Workbook book = NotesAndButton("Run");
        Worksheet sheet = book.Worksheets[0];

        sheet.InsertRows(0, 2);
        sheet.Comments.Find(new CellAddress(2, 0))!.Visible = true;
        XElement note = Note(Shapes(book), 2);

        Assert.Equal("#ff0000", (string?)note.Attribute("fillcolor"));
        Assert.Equal("1, 15, 2, 2, 9, 15, 22, 16", (string?)note.Element(X + "ClientData")!.Element(X + "Anchor"));
        Assert.NotNull(note.Element(X + "ClientData")!.Element(X + "Visible"));
        Assert.EndsWith("visibility:visible", (string?)note.Attribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void FormControlsStayWhenTheirCaptionsBreakLinesAsExcelWritesThem()
    {
        Workbook book = NotesAndButton("Run<br>now");

        book.Worksheets[0].Comments.Add("B2", "x");
        List<XElement> shapes = Shapes(book);

        Assert.Contains(shapes, s => (string?)s.Element(X + "ClientData")?.Attribute("ObjectType") == "Button");
        Assert.Equal("#ff0000", (string?)Note(shapes, 0).Attribute("fillcolor"));
    }

    private const string Picture = "<xdr:pic><xdr:nvPicPr><xdr:cNvPr id=\"2\" name=\"Picture\"/><xdr:cNvPicPr/></xdr:nvPicPr><xdr:blipFill>"
        + "<a:blip r:embed=\"rId1\" r:link=\"rId3\"><a:extLst><a:ext uri=\"{96DAC541-7B7A-43D3-8B79-37D633B846F1}\">"
        + "<asvg:svgBlip xmlns:asvg=\"http://schemas.microsoft.com/office/drawing/2016/SVG/main\" r:embed=\"rId2\"/></a:ext></a:extLst></a:blip>"
        + "</xdr:blipFill><xdr:spPr/></xdr:pic>";

    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static Workbook Drawing(string more = "")
    {
        const string corner = "<xdr:from><xdr:col>0</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>0</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from>"
            + "<xdr:to><xdr:col>2</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>2</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>";
        string drawing = $"<xdr:wsDr xmlns:xdr=\"{Xdr}\" xmlns:a=\"{A}\" xmlns:r=\"{WorkbookPackages.Rel.TrimEnd('/')}\">"
            + $"<xdr:twoCellAnchor>{corner}{Picture}<xdr:clientData/></xdr:twoCellAnchor>{more}</xdr:wsDr>";
        return Workbook.Load(WorkbookPackages.XlsxFile(after: "<drawing r:id=\"rId1\"/>", sheetRels: [("rId1", "drawing", "../drawings/drawing1.xml")],
            parts:
            [
                ("xl/drawings/drawing1.xml", drawing),
                ("xl/drawings/_rels/drawing1.xml.rels", WorkbookPackages.Relationships(("rId1", "image", "../media/image1.png"),
                    ("rId2", "image", "../media/image2.svg"), ("rId3", "image", "../media/image3.png"))),
                ("xl/media/image1.png", "one"),
                ("xl/media/image2.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"),
                ("xl/media/image3.png", "three"),
            ]));
    }

    [Fact]
    public void RemovingTheLastPictureKeepsWhatElseTheDrawingHolds()
    {
        Workbook book = Drawing("<mc:AlternateContent xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\">"
            + "<mc:Choice xmlns:a14=\"http://schemas.microsoft.com/office/drawing/2010/main\" Requires=\"a14\"><xdr:twoCellAnchor/></mc:Choice></mc:AlternateContent>");
        Worksheet sheet = book.Worksheets[0];

        sheet.Drawings.Remove(sheet.Drawings[0]);
        Dictionary<string, byte[]> parts = XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package);

        XElement root = XlsxSeed.Xml(parts, "xl/drawings/drawing1.xml").Root!;
        Assert.Equal(["AlternateContent"], root.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void RemovingTheLastPictureOfAnOtherwiseEmptyDrawingRemovesTheDrawing()
    {
        Workbook book = Drawing();
        Worksheet sheet = book.Worksheets[0];

        sheet.Drawings.Remove(sheet.Drawings[0]);

        Assert.DoesNotContain("xl/drawings/drawing1.xml", XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package).Keys);
    }

    [Fact]
    public void AReplacedPictureNamesNothingOfTheOldOne()
    {
        Workbook book = Drawing();

        book.Worksheets[0].Drawings[0].ImageData = Png;
        Dictionary<string, byte[]> parts = XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package);

        XElement blip = XlsxSeed.Xml(parts, "xl/drawings/drawing1.xml").Descendants(A + "blip").Single();
        Assert.Single(blip.Attributes(), a => a.Name.NamespaceName.EndsWith("relationships", StringComparison.Ordinal));
        Assert.Empty(blip.Elements());
        Assert.DoesNotContain("svg", Encoding.UTF8.GetString(parts["xl/drawings/_rels/drawing1.xml.rels"]), StringComparison.Ordinal);
    }
    [Fact]
    public void ChartsOfAWorkbookShareWhatTheyReadOfItsCells()
    {
        Workbook made = Workbook.Create();
        for (int row = 0; row < 1500; row++)
        {
            made.Worksheets[0][row, 0].Value = row;
        }

        (_, MemoryStream package) = XlsxSeed.RoundTrip(made);
        Workbook book = Workbook.Load(package, new WorkbookLoadOptions { Limits = new Egap.Documents.DocumentLimits { MaxTotalSize = 1L << 20 } });
        Worksheet sheet = book.Worksheets[0];
        RangeAddress data = RangeAddress.Parse("A1:A1500");

        SheetDrawing first = sheet.Drawings.AddChart(RangeAddress.Parse("C1:H10"), Egap.Documents.Charts.ChartType.Line, data);
        SheetDrawing second = sheet.Drawings.AddChart(RangeAddress.Parse("C11:H20"), Egap.Documents.Charts.ChartType.Line, data);

        // 1 MiB leaves 1,024 cells: the reference that starts within them is read whole, and nothing after it.
        Assert.Equal(1500, first.Chart!.Series[0].Values.Count);
        Assert.Equal(0, second.Chart!.Series[0].Values.Count);

        // Filling the first again counts its own cells once, not twice.
        first.RefreshChart();
        Assert.Equal(1500, first.Chart.Series[0].Values.Count);
    }
}
