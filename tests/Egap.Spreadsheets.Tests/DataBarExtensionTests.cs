using System.IO.Compression;
using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Spreadsheets.Printing;

namespace Egap.Spreadsheets.Tests;

/// <summary>Data bars as Excel 2010 and later write them, with their lengths, automatic ends and axis.</summary>
public sealed class DataBarExtensionTests
{
    private const string Id = "{11111111-2222-3333-4444-555555555555}";

    /// <summary>A1:A3 with a blue data bar over them and the extension Excel writes, saved and loaded.</summary>
    private static Worksheet Bars(double[] values, string attributes = "", string low = "autoMin", string high = "autoMax", string? highFormula = null)
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        for (int i = 0; i < values.Length; i++)
        {
            sheet[i, 0].Value = values[i];
        }

        sheet.Columns[0].Width = 30;
        sheet.ConditionalFormats.Add("A1:A3", ConditionalFormatRule.DataBar(CellColor.FromRgb(0, 0, 255)));
        using MemoryStream file = new();
        book.Save(file);
        using (ZipArchive zip = new(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
            XDocument xml;
            using (Stream stream = entry.Open())
            {
                xml = XDocument.Load(stream);
            }

            XNamespace main = xml.Root!.Name.Namespace;
            XNamespace x14 = "http://schemas.microsoft.com/office/spreadsheetml/2009/9/main";
            XElement rule = xml.Descendants(main + "cfRule").Single();
            rule.Add(new XElement(main + "extLst", new XElement(main + "ext", new XAttribute("uri", "{B025F937-C7B1-47D3-B67F-A62EFF666E3E}"),
                new XElement(x14 + "id", Id))));
            string extension = $$"""
                <extLst xmlns="{{main.NamespaceName}}" xmlns:x14="{{x14.NamespaceName}}" xmlns:xm="http://schemas.microsoft.com/office/excel/2006/main">
                  <ext uri="{78C0D931-6437-407d-A8EE-F0AAD7539E65}">
                    <x14:conditionalFormattings><x14:conditionalFormatting>
                      <x14:cfRule type="dataBar" id="{{Id}}">
                        <x14:dataBar minLength="0" maxLength="100" {{attributes}}>
                          <x14:cfvo type="{{low}}"/><x14:cfvo type="{{high}}">{{(highFormula is null ? "" : $"<xm:f>{highFormula}</xm:f>")}}</x14:cfvo>
                          <x14:negativeFillColor rgb="FFFF0000"/><x14:axisColor rgb="FF000000"/>
                        </x14:dataBar>
                      </x14:cfRule>
                      <xm:sqref>A1:A3</xm:sqref>
                    </x14:conditionalFormatting></x14:conditionalFormattings>
                  </ext>
                </extLst>
                """;
            xml.Root.Add(XElement.Parse(extension));
            string name = entry.FullName;
            entry.Delete();
            using Stream written = zip.CreateEntry(name).Open();
            xml.Save(written);
        }

        file.Position = 0;
        return Workbook.Load(file).Worksheets[0];
    }

    /// <summary>For each of the three rows, where its blue and its red start and end, as shares of the column.</summary>
    private static (double Start, double End, bool Red)?[] Drawn(Worksheet sheet)
    {
        sheet.PageSetup.PaperSize = 9;
        // The numbers would be read as bar pixels; a format of nothing hides them.
        for (int row = 0; row < 3; row++)
        {
            sheet[row, 0].Style = CellStyle.Default with { NumberFormat = ";;;" };
        }

        SheetPrintLayout layout = sheet.Paginate(new SheetPrintOptions { Fonts = FontSettings.Portable });
        SheetPage page = layout.Pages[0];
        using Raster<Rgba8> image = page.Render(144);
        double left = sheet.PageSetup.LeftMargin * 144, top = sheet.PageSetup.TopMargin * 144;
        double width = page.Paginator.Grid.Column(0) * 2, height = page.Paginator.Grid.Row(0) * 2;
        var rows = new (double, double, bool)?[3];
        for (int row = 0; row < 3; row++)
        {
            int y = (int)(top + (height * (row + 0.5))), first = -1, last = -1;
            bool red = false;
            for (int x = 0; x < image.Width; x++)
            {
                Rgba8 p = image.GetPixel(x, y);
                bool isRed = p.R > 200 && p.G < 60 && p.B < 60;
                if (isRed || (p.B > 200 && p.R < 60 && p.G < 60))
                {
                    first = first < 0 ? x : first;
                    last = x;
                    red |= isRed;
                }
            }

            if (first >= 0)
            {
                rows[row] = ((first - left) / width, (last + 1 - left) / width, red);
            }
        }

        return rows;
    }

    private static void Is((double Start, double End, bool Red)? bar, double start, double end, bool red = false)
    {
        Assert.NotNull(bar);
        Assert.Equal(start, bar.Value.Start, 0.06);
        Assert.Equal(end, bar.Value.End, 0.06);
        Assert.Equal(red, bar.Value.Red);
    }

    [Fact]
    public void AThresholdFormulaFollowsInsertedRows()
    {
        Worksheet sheet = Bars([10, 20, 40], low: "min", high: "num", highFormula: "$A$6");
        sheet["A6"].Value = 80;

        sheet.InsertRows(4, 2);

        Is(Drawn(sheet)[2], 0, 0.43);
        using MemoryStream saved = new();
        sheet.Workbook.Save(saved);
        using ZipArchive zip = new(saved, ZipArchiveMode.Read);
        using StreamReader reader = new(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        Assert.Contains(">$A$8</", reader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void AutomaticEndsStartAtZero()
    {
        var bars = Drawn(Bars([10, 20, 40]));

        Is(bars[0], 0, 0.25);
        Is(bars[1], 0, 0.5);
        Is(bars[2], 0, 1);
    }

    [Fact]
    public void NegativeValuesGoLeftOfAnAxis()
    {
        var bars = Drawn(Bars([-10, 0, 30]));

        Is(bars[0], 0, 0.25, red: true);
        Assert.True(bars[1] is null || bars[1]!.Value.End - bars[1]!.Value.Start < 0.03);
        Is(bars[2], 0.25, 1);
    }

    [Fact]
    public void WithoutAnAxisAllBarsStartAtTheLeft()
    {
        var bars = Drawn(Bars([-10, 0, 10], "axisPosition=\"none\""));

        Is(bars[1], 0, 0.5);
        Is(bars[2], 0, 1);
    }

    [Fact]
    public void AMiddleAxisGivesEachSideHalf()
    {
        var bars = Drawn(Bars([-10, 5, 10], "axisPosition=\"middle\""));

        Is(bars[0], 0, 0.5, red: true);
        Is(bars[1], 0.5, 0.75);
        Is(bars[2], 0.5, 1);
    }

    [Fact]
    public void ZerosDrawNoBarAndTheFractionFollowsTheEnds()
    {
        Assert.All(Drawn(Bars([0, 0, 0])), Assert.Null);

        ConditionalFormatEvaluation evaluation = new(Bars([10, 20, 40]));

        Assert.Equal([0.25, 0.5, 1], [.. Enumerable.Range(0, 3).Select(row => evaluation[row, 0].DataBar!.Value.Fraction)]);
    }
}
