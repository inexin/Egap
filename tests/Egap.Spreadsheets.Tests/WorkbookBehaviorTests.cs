using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Charts;

namespace Egap.Spreadsheets.Tests;

/// <summary>Sheets, cells, ranges and files doing what Excel does: filters, styles, rules, tables, edits, Replace and Sort.</summary>
public sealed class WorkbookBehaviorTests
{
    private const string Sheet1 = "xl/worksheets/sheet1.xml";

    private static readonly XNamespace Ns = XlsxSeed.Main;

    private static readonly CellStyle Red = CellStyle.Default with { Fill = CellFill.Solid(CellColor.FromRgb(255, 0, 0)) };

    private static readonly CellStyle Green = CellStyle.Default with { Fill = CellFill.Solid(CellColor.FromRgb(0, 255, 0)) };

    [Fact]
    public void ASmallPercentageShowsAtLeastOneItem()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        Column(sheet, "A1", "N", 1, 2, 3, 4, 5);
        MemoryStream file = new(Rewrite(Save(book), Sheet1, xml => xml.Replace("</sheetData>",
            "</sheetData><autoFilter ref=\"A1:A6\"><filterColumn colId=\"0\"><top10 percent=\"1\" val=\"10\"/></filterColumn></autoFilter>", StringComparison.Ordinal)));
        Assert.Equal(1, Workbook.Load(file).Worksheets[0].AutoFilter!.Apply());
    }

    [Fact]
    public void AStyleChangeToEmptyCellsStartsFromTheirColumnsStyle()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.Columns[2].Style = Red;
        sheet.Range("C1:C3").UpdateStyle(s => s with { Font = s.Font with { Bold = true } });
        Assert.Equal(Red.Fill, sheet["C2"].Style.Fill);
        Assert.True(sheet["C2"].Style.Font.Bold);

        sheet.Range("C1:C3").SetStyle(CellStyle.Default);
        Assert.Equal(CellStyle.Default, sheet["C2"].Style);
        Assert.Equal(Red, sheet.Columns[2].Style);

        // Empty cells with nothing of their own are written with the default style, which wins over the column's.
        sheet.Columns[3].Style = Red;
        sheet.Range("D1:D3").SetStyle(CellStyle.Default);
        Assert.Contains("r=\"D2\"", Part(sheet.Workbook, Sheet1), StringComparison.Ordinal);
    }

    [Fact]
    public void AConditionalFormatMayStateTheDefaultColorFillAndNumberFormat()
    {
        Workbook made = Workbook.Create();
        Worksheet first = made.Worksheets[0];
        first["A1"].Value = 1.5;
        first["A1"].Style = Red with { NumberFormat = "0.00", Font = CellFont.Default with { Color = CellColor.FromRgb(255, 255, 255) } };
        first.ConditionalFormats.Add("A1", ConditionalFormatRule.Expression("A1>0", CellStyle.Default with { Font = CellFont.Default with { Italic = true } }));
        byte[] saved = Rewrite(Save(made), "xl/styles.xml", xml =>
        {
            XDocument styles = XDocument.Parse(xml);
            styles.Root!.Element(Ns + "dxfs")!.Element(Ns + "dxf")!.ReplaceNodes(
                new XElement(Ns + "font", new XElement(Ns + "color", new XAttribute("theme", 1))),
                new XElement(Ns + "numFmt", new XAttribute("numFmtId", 0), new XAttribute("formatCode", "General")),
                new XElement(Ns + "fill", new XElement(Ns + "patternFill", new XAttribute("patternType", "none"))));
            return styles.ToString(SaveOptions.DisableFormatting);
        });

        CellStyle shown = Workbook.Load(new MemoryStream(saved)).Worksheets[0].ConditionalFormats.Evaluate(CellAddress.Parse("A1")).Style;
        Assert.Equal("General", shown.NumberFormat);
        Assert.NotEqual(Red.Fill, shown.Fill);
        Assert.NotEqual(CellColor.FromRgb(255, 255, 255), shown.Font.Color);
    }

    [Fact]
    public void AConditionalFormatFormulaIsSavedWithoutItsEqualsSign()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet.ConditionalFormats.Add("A1:A3", ConditionalFormatRule.Expression("=A1>0", Red));
        sheet.ConditionalFormats.Add("B1:B3", ConditionalFormatRule.CellIs(ComparisonOperator.Between, "=1", "=2", Red));
        Assert.Equal(["A1>0", "1", "2"], XDocument.Parse(Part(book, Sheet1)).Descendants(Ns + "formula").Select(f => f.Value));
    }

    [Fact]
    public void ACultureWithoutAGroupSeparatorStillReadsNumbers()
    {
        CultureInfo culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberGroupSeparator = "";
        Workbook book = Workbook.LoadCsv(new MemoryStream("5\n1.50\n"u8.ToArray()), new CsvOptions { Culture = culture });
        Assert.Equal(5, book.Worksheets[0]["A1"].Value.Number);
        Assert.Equal(1.5, book.Worksheets[0]["A2"].Value.Number);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ADataTableOfAWideSparseRangeReadsOnlyWhatIsThere()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Value = 1;
        sheet[999, 999].Value = 2;

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        System.Data.DataTable table = sheet.UsedRange!.Value.ToDataTable(new DataExportOptions { Header = false });

        // Columns by columns by rows is a thousand million reads here.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.Equal(1_000, table.Columns.Count);
        Assert.Equal(2, table.Rows.Count);
    }

    [Fact]
    public void AListItemLongerThanACellHoldsIsCut()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "a";
        sheet.DataValidations.Add(RangeAddress.Parse("A1"), DataValidationType.List, "\"" + new string('x', 40_000) + ",a\"");
        Assert.Equal(CellValue.MaxTextLength, sheet.DataValidations.ListItems(CellAddress.Parse("A1"))[0].Text.Length);
        Assert.Empty(sheet.DataValidations.FindInvalid());
    }

    [Theory]
    [InlineData("General")]
    [InlineData("0;-0;0")]
    public void TextKeepsItsControlCharacters(string format)
    {
        const string text = "12\u000134\u000156";
        Assert.Equal(text, NumberFormatCode.Parse(format).Format(text));
    }

    [Fact]
    public void APrintAreaMayBeAFormula()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        Column(sheet, "A1", "a", 1, 2);
        sheet.PageSetup.PrintArea = [RangeAddress.Parse("A1")];
        byte[] saved = Rewrite(Save(book), "xl/workbook.xml", xml =>
        {
            XDocument workbook = XDocument.Parse(xml);
            workbook.Descendants(Ns + "definedName").Single().Value = "OFFSET(Sheet1!$A$1,0,0,COUNTA(Sheet1!$A:$A),5)";
            return workbook.ToString(SaveOptions.DisableFormatting);
        });

        Assert.Equal([RangeAddress.Parse("A1:E3")], Workbook.Load(new MemoryStream(saved)).Worksheets[0].PageSetup.PrintArea);
    }

    [Theory]
    [InlineData("pageWrap=\"2\"")]
    [InlineData("pageWrap=\"2\" pageOverThenDown=\"1\"")]
    public void ReportFiltersKeepTheirLayoutAtARefresh(string layout)
    {
        Workbook made = Workbook.Create();
        Worksheet data = made.Worksheets[0];
        data.Name = "Data";
        string[] names = ["P", "Q", "R", "S", "T", "N"];
        for (int c = 0; c < names.Length; c++)
        {
            data[0, c].Value = names[c];
            data[1, c].Value = c == 5 ? 1 : names[c] + "1";
        }

        PivotTableOptions options = new() { Rows = { "T" }, Values = { new PivotValueField("N") }, Filters = { "P", "Q", "R", "S" } };
        made.Worksheets.Add("Report").PivotTables.Add("A8", "Data!A1:F2", options);
        byte[] saved = Rewrite(Save(made), "xl/pivotTables/pivotTable1.xml",
            xml => xml.Replace("<pivotTableDefinition ", "<pivotTableDefinition " + layout + " ", StringComparison.Ordinal));

        Workbook book = Workbook.Load(new MemoryStream(saved));
        Worksheet report = book.Worksheets["Report"];
        report.Range("A1:H11").Clear();
        report.PivotTables[0].Refresh();

        // The filters end a row above the table, two rows of two, three columns apart.
        string[] captions = [.. InOrder.Captions.Select(a => report[a].Value.ToString())];
        Assert.Equal(layout.Contains("Over", StringComparison.Ordinal) ? InOrder.OverThenDown : InOrder.DownThenOver, captions);
        Assert.All(InOrder.Values, a => Assert.False(report[a].Value.IsEmpty));
    }

    [Fact]
    public void AChartOfRowsWithTextLabelsAndNoHeaderChartsEveryRow()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        string[] regions = ["East", "West", "North"];
        for (int r = 0; r < 3; r++)
        {
            sheet[r, 0].Value = regions[r];
            sheet[r, 1].Value = (r + 1) * 10;
        }

        Chart chart = sheet.Drawings.AddChart(RangeAddress.Parse("D1:J12"), ChartType.Column, RangeAddress.Parse("A1:B3")).Chart!;
        Assert.Equal([10d, 20d, 30d], Assert.Single(chart.Series).Values.Numbers);
        Assert.Equal(regions, chart.Series[0].Categories.Text);
    }

    [Fact]
    public void CellsOutOfColumnOrderAreAllRead()
    {
        using SheetReader reader = SheetReader.Open(WorkbookPackages.XlsxFile(
            "<row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"C1\"><v>3</v></c><c r=\"B1\"><v>2</v></c></row>"));
        Assert.True(reader.Read());
        Assert.Equal([1d, 2d, 3d], Enumerable.Range(0, 3).Select(c => reader[c].Number));
    }

    [Fact]
    public void RenamingATableRenamesItInFormulas()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        Column(sheet, "A1", "n", 1, 2);
        SheetTable table = sheet.Tables.Add("A1:A3", "Sales");
        sheet["D1"].Formula = "SUM(Sales[n])+ROWS(Sales)";
        book.Names.Add("Total", "SUM(Sales[n])");
        table.Name = "Orders";
        Assert.Equal("SUM(Orders[n])+ROWS(Orders)", sheet["D1"].Formula);
        Assert.Equal("SUM(Orders[n])", book.Names.Single().Formula);
        book.CalculateFull();
        Assert.Equal(5, sheet["D1"].Value.Number);
    }

    [Fact]
    public void RenamingATableColumnWritesItsHeaderCell()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "Region";
        sheet["B1"].Value = "Amount";
        sheet["B2"].Value = 4;
        SheetTable table = sheet.Tables.Add("A1:B2", "T");
        sheet["D1"].Formula = "SUM(T[Amount])";
        table.Columns[1].Name = "Revenue";
        Assert.Equal("Revenue", sheet["B1"].Value.Text);
        Assert.Equal("SUM(T[Revenue])", sheet["D1"].Formula);
        table.Columns[1].Name = "Region";
        Assert.Equal("Region2", table.Columns[1].Name);
        Save(book);
        Assert.Equal("Region2", sheet["B1"].Value.Text);
    }

    [Theory]
    [InlineData(WorkbookFormat.Xlsx)]
    [InlineData(WorkbookFormat.Ods)]
    public void ASaveNamesAColumnEverywhereBeforeItWritesAnything(WorkbookFormat format)
    {
        Workbook book = Workbook.Create();
        Worksheet first = book.Worksheets[0];
        Worksheet second = book.Worksheets.Add("Data");
        Column(second, "A1", "Qty", 2, 3);
        second.Tables.Add("A1:A3", "T");
        first["A1"].Formula = "SUM(T[Qty])";
        book.Names.Add("Total", "SUM(T[Qty])");
        first.ConditionalFormats.Add("A1", ConditionalFormatRule.Expression("SUM(T[Qty])>0", Red));
        first.DataValidations.Add(RangeAddress.Parse("B1"), DataValidationType.Custom, "SUM(T[Qty])>0");
        second["A1"].Value = "Amount";

        byte[] saved = Save(book, format);
        if (format == WorkbookFormat.Xlsx)
        {
            using ZipArchive zip = new(new MemoryStream(saved));
            foreach (string name in (string[])["xl/workbook.xml", Sheet1])
            {
                using StreamReader reader = new(zip.GetEntry(name)!.Open(), Encoding.UTF8);
                string xml = reader.ReadToEnd();
                Assert.DoesNotContain("Qty", xml, StringComparison.Ordinal);
                Assert.Contains("T[Amount]", xml, StringComparison.Ordinal);
            }
        }

        Workbook loaded = Workbook.Load(new MemoryStream(saved));
        loaded.CalculateFull();
        Assert.Equal(5, loaded.Worksheets[0]["A1"].Value.Number);
        Assert.Equal(saved, Save(book, format));
    }

    [Fact]
    public void ANumberTypedIntoATableHeaderNamesTheColumn()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = "Region";
        sheet["B1"].Value = "2023";
        sheet["B2"].Value = 4;
        SheetTable table = sheet.Tables.Add("A1:B2", "T");
        sheet["D1"].Formula = "SUM(T[2023])";
        sheet["B1"].Value = 2024;
        Save(book);
        Assert.Equal("2024", table.Columns[1].Name);
        Assert.Equal("2024", sheet["B1"].Value.Text);
        Assert.Equal("SUM(T[2024])", sheet["D1"].Formula);
    }

    [Theory]
    [InlineData(0x0001)]
    [InlineData(0xD800)]
    public void ASheetNameNoFileCanHoldIsRefused(int character)
    {
        string name = "Q1" + (char)character;
        Workbook book = Workbook.Create();
        Assert.Throws<ArgumentException>(() => book.Worksheets.Add(name));
        Assert.Throws<ArgumentException>(() => book.Worksheets[0].Name = name);
        using SheetWriter writer = SheetWriter.Create(new MemoryStream());
        Assert.Throws<ArgumentException>(() => writer.StartSheet(name));
        writer.StartSheet("Fine");
    }

    [Theory]
    [InlineData("colorScale", "<cfvo type=\"min\"/><cfvo type=\"formula\" val=\"$G$1\"/><color rgb=\"FFFF0000\"/><color rgb=\"FF00FF00\"/>")]
    [InlineData("dataBar", "<cfvo type=\"num\" val=\"$G$1\"/><cfvo type=\"max\"/><color rgb=\"FFFF0000\"/>")]
    public void ThresholdFormulasFollowTheCellsTheyRead(string type, string inside)
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(after:
            $"<conditionalFormatting sqref=\"A1:A3\"><cfRule type=\"{type}\" priority=\"1\"><{type}>{inside}</{type}></cfRule></conditionalFormatting>"));
        book.Worksheets[0].InsertRows(0);
        Assert.Equal("$G$2", Thresholds(book).Single(v => v.Contains('$', StringComparison.Ordinal)));
        book.Worksheets[0].Range("G2").MoveTo(book.Worksheets[0]["H5"]);
        Assert.Equal("$H$5", Thresholds(book).Single(v => v.Contains('$', StringComparison.Ordinal)));

        static IEnumerable<string> Thresholds(Workbook book) =>
            XDocument.Parse(Part(book, Sheet1)).Descendants(Ns + "cfvo").Select(e => (string?)e.Attribute("val") ?? "");
    }

    [Fact]
    public void MovingAPivotTablesSourceMovesTheReference()
    {
        Workbook book = Workbook.Create();
        Worksheet data = book.Worksheets[0];
        data.Name = "Data";
        data["A1"].Value = "Region";
        data["B1"].Value = "Units";
        data["A2"].Value = "East";
        data["B2"].Value = 2;
        book.Worksheets.Add("Report").PivotTables.Add("A3", "Data!A1:B2", new PivotTableOptions { Rows = { "Region" }, Values = { new PivotValueField("Units") } });
        data.Range("A1:B2").MoveTo(data["E4"]);
        XElement source = XDocument.Parse(Part(book, "xl/pivotCache/pivotCacheDefinition1.xml")).Descendants(Ns + "worksheetSource").Single();
        Assert.Equal("E4:F5", (string?)source.Attribute("ref"));
        Assert.Equal(1, book.RefreshPivotTables());
    }

    [Theory]
    [InlineData(400, 110)]
    [InlineData(10, 3)]
    public void AutoFitTakesAZoomedFontSizeThatNoFontHas(int zoom, double size)
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.View.ZoomScale = zoom;
        sheet["A1"].Value = "Title";
        sheet["A1"].Style = CellStyle.Default with { Font = CellFont.Default with { Size = size } };
        sheet.Range("A1").AutoFitColumns();
        sheet.Range("A1").AutoFitRows();
        Assert.True(sheet.Columns[0].Width > 0);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AutoFitWrapsALongTextWithoutMeasuringItAllForEveryLine()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.Columns[0].Width = 1;
        string text = new('x', CellValue.MaxTextLength);
        sheet["A1"].Value = text;
        sheet["A1"].Style = CellStyle.Default with { Alignment = CellStyle.Default.Alignment with { WrapText = true } };

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        sheet.Range("A1").AutoFitRows();
        double height = sheet.Rows[0].AutoFit();

        // The guard is far above what it takes, and below what measuring the whole text for every line takes.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.True(height > 400, height.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AFilteredCopyThatIsRefusedChangesNothing()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        Column(sheet, "A1", "h", 1, 2);
        sheet["G1"].Value = "kept";
        sheet.MergedCells.Add(RangeAddress.Parse("G2:G3"));
        MemoryStream file = new(Rewrite(Save(book), Sheet1, xml => xml.Replace("<row r=\"2\"", "<row r=\"2\" hidden=\"1\"", StringComparison.Ordinal).Replace("</sheetData>",
            "</sheetData><autoFilter ref=\"A1:A3\"><filterColumn colId=\"0\"><filters><filter val=\"2\"/></filters></filterColumn></autoFilter>", StringComparison.Ordinal)));
        Worksheet loaded = Workbook.Load(file).Worksheets[0];
        Assert.Throws<InvalidOperationException>(() => loaded.Range("A1:B3").CopyTo(loaded["G1"]));
        Assert.Equal("kept", loaded["G1"].Value.Text);
    }

    [Fact]
    public void CopiedConditionalFormatsKeepTheirOrderOfPriority()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = 7;
        ConditionalFormatRule over = ConditionalFormatRule.CellIs(ComparisonOperator.GreaterThan, "0", Green);
        ConditionalFormatRule first = ConditionalFormatRule.CellIs(ComparisonOperator.GreaterThan, "5", Red);
        sheet.ConditionalFormats.Add("A1:A10", over);
        sheet.ConditionalFormats.Add("A1:A10", first);
        over.Priority = 2;
        first.Priority = 1;
        sheet.Range("A1:A10").CopyTo(sheet["D1"]);
        Worksheet loaded = Workbook.Load(new MemoryStream(Save(book))).Worksheets[0];
        Assert.Equal(Red.Fill, loaded.ConditionalFormats.Evaluate(CellAddress.Parse("A1")).Style.Fill);
        Assert.Equal(Red.Fill, loaded.ConditionalFormats.Evaluate(CellAddress.Parse("D1")).Style.Fill);
    }

    [Theory]
    [InlineData("rows")]
    [InlineData("delete")]
    [InlineData("copy")]
    public void PartOfAWhatIfDataTableCannotBeChanged(string edit)
    {
        Worksheet sheet = Workbook.Load(WorkbookPackages.XlsxFile(
            "<row r=\"2\"><c r=\"B2\"><f t=\"dataTable\" ref=\"B2:D4\" dt2D=\"1\" dtr=\"1\" r1=\"G1\" r2=\"G2\"/><v>1</v></c><c r=\"C2\"><v>2</v></c></row>"
            + "<row r=\"3\"><c r=\"B3\"><v>3</v></c></row>")).Worksheets[0];
        Assert.Throws<InvalidOperationException>(() =>
        {
            switch (edit)
            {
                case "rows":
                    sheet.InsertRows(2);
                    break;
                case "delete":
                    sheet.DeleteRows(1);
                    break;
                default:
                    sheet.Range("F1").CopyTo(sheet["C3"]);
                    break;
            }
        });
    }

    [Theory]
    [InlineData("oneCell", 1, 9)]
    [InlineData("absolute", 1, 9)]
    [InlineData("twoCell", 1, 19)]
    public void InsertedRowsSizeAnObjectAsItsAnchorSays(string editAs, int from, int to)
    {
        Workbook made = Workbook.Create();
        made.Worksheets[0].Drawings.AddPicture(RangeAddress.Parse("B2:C9"), Picture());
        byte[] saved = Rewrite(Save(made), "xl/drawings/drawing1.xml", xml =>
        {
            XDocument drawing = XDocument.Parse(xml);
            drawing.Root!.Elements().Single().SetAttributeValue("editAs", editAs);
            return drawing.ToString(SaveOptions.DisableFormatting);
        });

        Worksheet sheet = Workbook.Load(new MemoryStream(saved)).Worksheets[0];
        sheet.InsertRows(5, 10);
        Assert.Equal(from, sheet.Drawings[0].From.Cell.Row);
        Assert.Equal(to, sheet.Drawings[0].To.Cell.Row);
    }

    [Fact]
    public void RemovedExtensionsLeaveNoEmptyContainers()
    {
        const string extensions = "<extLst><ext uri=\"{CCE6A557-97BC-4b89-ADB6-D9C93CAAB3DF}\" xmlns:x14=\"http://schemas.microsoft.com/office/spreadsheetml/2009/9/main\" "
            + "xmlns:xm=\"http://schemas.microsoft.com/office/excel/2006/main\"><x14:dataValidations count=\"1\"><x14:dataValidation type=\"list\">"
            + "<x14:formula1><xm:f>Sheet1!$B$1:$B$2</xm:f></x14:formula1><xm:sqref>A5</xm:sqref></x14:dataValidation></x14:dataValidations></ext></extLst>";
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(after: extensions));
        book.Worksheets[0].DeleteRows(4);
        Assert.DoesNotContain("dataValidations", Part(book, Sheet1), StringComparison.Ordinal);
    }

    [Fact]
    public void AColumnInsertedInATableKeepsItsHeaderText()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Value = "a";
        sheet["B1"].Value = "b";
        sheet.Range("A1:B1").UpdateStyle(s => s with { Font = s.Font with { Bold = true } });
        sheet.Tables.Add("A1:B3", "T");
        sheet.InsertColumns(1);
        Assert.Equal("Column1", sheet["B1"].Value.Text);
        Assert.True(sheet["B1"].Style.Font.Bold);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("**")]
    public void ReplacingEverythingWritesTheReplacementOnce(string what)
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Value = "abc";
        sheet["A2"].Value = 5;
        sheet.Replace(what, "x");
        Assert.Equal("x", sheet["A1"].Value.Text);
        Assert.Equal("x", sheet["A2"].Value.Text);
    }

    [Fact]
    public void ReplaceInADateOfA1904WorkbookStaysInItsDateSystem()
    {
        Workbook book = Workbook.Create();
        book.Date1904 = true;
        Worksheet sheet = book.Worksheets[0];
        sheet["A1"].Value = 40000;
        sheet["A1"].Style = CellStyle.Default with { NumberFormat = "m/d/yyyy" };
        Assert.Equal(1, sheet.Replace("/2013", "/2014"));
        Assert.Equal(40365, sheet["A1"].Value.Number);
    }

    [Fact]
    public void ReplaceLeavesSpilledCellsAndRefusesPartOfAnArray()
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        Column(sheet, "A1", "apple", "fig", "plum");
        sheet["B1"].Formula = "SORT(A1:A3)";
        book.Calculate();
        sheet.Range("B1:B3").Replace("fig", "kiwi");
        book.Calculate();
        Assert.Equal("fig", sheet["B2"].Value.Text);

        sheet.Range("C1:C3").SetArrayFormula("A1:A3");
        book.Calculate();
        Assert.Throws<InvalidOperationException>(() => sheet.Range("C2").Replace("fig", "kiwi"));
    }

    [Theory]
    [InlineData("Due 1/5/2025", "Due ", "d")]
    [InlineData("A 50%", "A ", "%")]
    public void ReplaceGivesAGeneralCellTheFormatOfWhatIsTyped(string text, string what, string inFormat)
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Value = text;
        sheet.Replace(what, "");
        Assert.Equal(CellValueKind.Number, sheet["A1"].Value.Kind);
        Assert.Contains(inFormat, sheet["A1"].Style.NumberFormat, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A1:B3")]
    [InlineData("A1:B2")]
    public void ARangeWithASpillIsNotSorted(string range)
    {
        Workbook book = Workbook.Create();
        Worksheet sheet = book.Worksheets[0];
        Column(sheet, "D1", 3, 1, 2);
        Column(sheet, "B1", 2, 3, 1);
        sheet["A1"].Formula = "D1:D3*1";
        book.Calculate();
        Assert.Throws<InvalidOperationException>(() => sheet.Range(range).Sort(new SortField(1)));
        Assert.Equal(2, sheet["B1"].Value.Number);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SortingGoesOverTheFormulasOnceAndNotOnceForEveryRow()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        const int rows = 20_000;
        for (int r = 0; r < rows; r++)
        {
            sheet[r, 0].Value = rows - r;
            for (int c = 1; c < 6; c++)
            {
                sheet[r, c].Formula = "A1";
            }
        }

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        sheet.Range(new RangeAddress(new CellAddress(0, 0), new CellAddress(rows - 1, 5))).Sort(new SortField(0));

        // Once for every row is two thousand million steps.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), watch.Elapsed.ToString());
        Assert.Equal(1, sheet["A1"].Value.Number);
    }

    [Fact]
    public void SortingKeepsWhatTheFileHoldsAboutACell()
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(
            "<row r=\"1\"><c r=\"A1\"><v>2</v></c><c r=\"B1\" t=\"e\" vm=\"1\"><v>#VALUE!</v></c></row><row r=\"2\"><c r=\"A2\"><v>1</v></c></row>"));
        book.Worksheets[0].Range("A1:B2").Sort(new SortField(0));
        XElement cell = XDocument.Parse(Part(book, Sheet1)).Descendants(Ns + "c").Single(c => c.Attribute("vm") is not null);
        Assert.Equal("B2", (string?)cell.Attribute("r"));
    }

    [Fact]
    public void ACsvFileIsNotTouchedWhenItCannotBeWritten()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, "old");
        try
        {
            Workbook book = Workbook.Create();
            Worksheet sheet = book.Worksheets[0];
            book.Worksheets.Add("Other");
            Assert.Throws<ArgumentException>(() => sheet.SaveAsCsv(path, new CsvOptions { Separator = '"' }));
            book.Worksheets.Remove(sheet);
            Assert.Throws<InvalidOperationException>(() => sheet.SaveAsCsv(path));
            Assert.Equal("old", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RemovingASheetTurnsReferencesToItIntoRefErrors()
    {
        Workbook made = Workbook.Create();
        made.Worksheets[0]["A1"].Formula = "Data!A1";
        made.Worksheets.Add("Data")["A1"].Value = 5;
        made.Names.Add("Kept", "Data!$A$1");
        made.Calculate();
        Workbook book = Workbook.Load(new MemoryStream(Save(made)));
        book.Worksheets.Remove(book.Worksheets["Data"]);
        book.Calculate();
        Assert.Equal("#REF!", book.Worksheets[0]["A1"].Formula);
        Assert.Equal(CellValue.FromError(CellError.Reference), book.Worksheets[0]["A1"].Value);
        Assert.Equal("#REF!", book.Names.Single().Formula);
    }

    [Theory]
    [InlineData("Alpha", "SUM('B 2:Delta'!A1)", 9)]
    [InlineData("Delta", "SUM(Alpha:Gamma!A1)", 6)]
    [InlineData("Gamma", "SUM(Alpha:Delta!A1)", 7)]
    [InlineData("Alpha,B 2,Gamma", "SUM(Delta!A1)", 4)]
    [InlineData("Delta,Gamma,B 2", "SUM(Alpha!A1)", 1)]
    [InlineData("Alpha,B 2,Gamma,Delta", "SUM(#REF!)", null)]
    public void RemovingTheEndSheetOfAReferenceAcrossSheetsNarrowsIt(string removed, string formula, int? sum)
    {
        Workbook book = Workbook.Create();
        Worksheet summary = book.Worksheets[0];
        summary.Name = "Out";
        string[] names = ["Alpha", "B 2", "Gamma", "Delta"];
        for (int i = 0; i < names.Length; i++)
        {
            book.Worksheets.Add(names[i])["A1"].Value = i + 1;
        }

        summary["A1"].Formula = "SUM(Alpha:Delta!A1)";
        book.Names.Add("Across", "Alpha:Delta!$A$1");
        book.Calculate();
        foreach (string name in removed.Split(','))
        {
            book.Worksheets.Remove(book.Worksheets[name]);
        }

        book.Calculate();
        Assert.Equal(formula, summary["A1"].Formula);
        Assert.Equal(formula["SUM(".Length..^1].Replace("A1", "$A$1", StringComparison.Ordinal), book.Names.Single().Formula);
        Assert.Equal(sum is { } number ? number : CellValue.FromError(CellError.Reference), summary["A1"].Value);
    }

    [Fact]
    public void MovingASheetRecalculatesReferencesAcrossSheets()
    {
        Workbook made = Workbook.Create();
        made.Worksheets[0].Name = "One";
        made.Worksheets.Add("Two");
        made.Worksheets.Add("Three");
        made.Worksheets.Add("Out")["A1"].Formula = "SUM(One:Two!A1)";
        for (int i = 0; i < 3; i++)
        {
            made.Worksheets[i]["A1"].Value = i + 1;
        }

        made.Calculate();
        Workbook book = Workbook.Load(new MemoryStream(Save(made)));
        book.Worksheets.Move(book.Worksheets["Three"], 1);
        book.Calculate();
        Assert.Equal(6, book.Worksheets["Out"]["A1"].Value.Number);
    }

    [Fact]
    public void AWorksheetCannotTakeAChartSheetsName()
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(
            sheets: "<sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Sheet2\" sheetId=\"2\" r:id=\"rId2\"/>",
            workbookRels: [("rId2", "chartsheet", "chartsheets/sheet1.xml")],
            parts: [("xl/chartsheets/sheet1.xml", $"<chartsheet xmlns=\"{XlsxSeed.Main}\"><sheetViews><sheetView workbookViewId=\"0\"/></sheetViews></chartsheet>")]));
        Assert.Throws<ArgumentException>(() => book.Worksheets.Add("sheet2"));
        Assert.Throws<ArgumentException>(() => book.Worksheets[0].Name = "Sheet2");
        Assert.Equal("Sheet3", book.Worksheets.Add().Name);
    }

    private static class InOrder
    {
        public static readonly string[] DownThenOver = ["P", "R", "Q", "S"];

        public static readonly string[] OverThenDown = ["P", "Q", "R", "S"];

        public static readonly string[] Captions = ["A10", "D10", "A11", "D11"];

        /// <summary>The cells the four filters' values are written to.</summary>
        public static readonly string[] Values = ["B10", "E10", "B11", "E11"];
    }

    private static void Column(Worksheet sheet, string top, params object[] values)
    {
        CellAddress at = CellAddress.Parse(top);
        for (int r = 0; r < values.Length; r++)
        {
            sheet[at.Row + r, at.Column].Value = values[r] is int number ? number : (string)values[r];
        }
    }

    /// <summary>The first bytes of a PNG file, which is all a picture needs to be taken as one.</summary>
    private static byte[] Picture() => [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 1, 0, 0, 0, 1];

    private static byte[] Save(Workbook book)
    {
        using MemoryStream stream = new();
        book.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Save(Workbook book, WorkbookFormat format)
    {
        using MemoryStream stream = new();
        book.Save(stream, new WorkbookSaveOptions { Format = format });
        return stream.ToArray();
    }

    private static string Part(Workbook book, string name)
    {
        using ZipArchive zip = new(new MemoryStream(Save(book)));
        using StreamReader reader = new(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static byte[] Rewrite(byte[] package, string name, Func<string, string> change)
    {
        using MemoryStream stream = new();
        using (ZipArchive from = new(new MemoryStream(package)))
        using (ZipArchive to = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Assert.NotNull(from.GetEntry(name));
            foreach (ZipArchiveEntry entry in from.Entries)
            {
                using Stream target = to.CreateEntry(entry.FullName).Open();
                if (entry.FullName == name)
                {
                    using StreamReader reader = new(entry.Open(), Encoding.UTF8);
                    target.Write(Encoding.UTF8.GetBytes(change(reader.ReadToEnd())));
                }
                else
                {
                    using Stream source = entry.Open();
                    source.CopyTo(target);
                }
            }
        }

        return stream.ToArray();
    }
}
