using System.Globalization;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;

using Egap.Spreadsheets.Formulas;

namespace Egap.Spreadsheets.Tests;

/// <summary>
/// The limits of the worksheet functions: results too long for a cell or too large for an array are refused before they are
/// built, work that grows faster than its input is bounded, and arguments at the edges give an error value.
/// </summary>
public sealed class FunctionLimitTests
{
    [Fact]
    public void SearchRefusesAFindTextOver255Characters()
    {
        Assert.Equal("#VALUE!", Answer("SEARCH(\"*\"&REPT(\"a\",300)&\"b\",REPT(\"a\",1000)&\"b\")"));
        Assert.Equal("#VALUE!", Answer("SEARCH(REPT(\"a\",256),REPT(\"a\",400))"));
        Assert.Equal("1", Answer("SEARCH(REPT(\"a\",255),REPT(\"a\",400))"));
        Assert.Equal("1", Answer("FIND(REPT(\"a\",256),REPT(\"a\",400))"));
        Assert.Equal("3", Answer("SEARCH(\"c*e\",\"abcde\")"));
        Assert.Equal("#VALUE!", Answer("SEARCH(\"c*x\",\"abcdecde\")"));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task SearchWithAStarGivesUpOnceTheRestIsNotThere() =>
        Assert.Equal("#VALUE!", await Soon(() => Answer("SEARCH(\"*\"&REPT(\"a\",254)&\"b\",REPT(\"a\",32767))")));

    [Fact]
    public void ADatabaseCriterionThatReadsItselfStops()
    {
        int calls = 0;

        // The function answers FALSE from the hundredth call, so the test ends whatever the criterion does.
        FunctionRegistry.Add("EGAPTEST.AGAIN", 0, 0, _ => ++calls < 100);
        try
        {
            Workbook book = Workbook.Create();
            Worksheet sheet = book.Worksheets[0];
            sheet["A1"].Value = "x";
            sheet["A2"].Value = 1;
            sheet["A3"].Value = 2;
            sheet["F1"].Value = "calc";
            sheet["F2"].Formula = "IF(EGAPTEST.AGAIN(),DSUM(A1:A3,1,INDIRECT(\"F1:F2\"))>-1,FALSE)";
            sheet["G1"].Formula = "DSUM(A1:A3,1,F1:F2)";
            book.CalculateFull();
            Assert.Equal(CellValueKind.Number, sheet["G1"].Value.Kind);
            Assert.InRange(calls, 1, 30);
        }
        finally
        {
            FunctionRegistry.Remove("EGAPTEST.AGAIN");
        }
    }

    [Theory]
    [InlineData("TEXTSPLIT(REPT(\",\",2100)&REPT(\";\",2100),\",\",\";\")")]
    [InlineData("CHOOSEROWS(A1:XFD1,SEQUENCE(257,1,1,0))")]
    [InlineData("CHOOSEROWS(A1:XFD1,SEQUENCE(262144,1,1,0))")]
    [InlineData("CHOOSECOLS(A1:A1048576,{1,1,1,1,1})")]
    public void AnArrayLargerThanArraysMayBeIsRefused(string formula) => Assert.Equal("#VALUE!", Answer(formula));

    [Theory]
    [InlineData("ARRAYTOTEXT(IF(SEQUENCE(2000),REPT(\"a\",32767)))")]
    [InlineData("SUBSTITUTE(REPT(\"a\",32767),\"a\",REPT(\"b\",3000))")]
    [InlineData("REGEXREPLACE(REPT(\"a\",32767),\"^\",REPT(\"$_\",2000))")]
    public void ATextTooLongForACellIsNotBuilt(string formula)
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.Evaluate("REGEXREPLACE(\"a\",\"^\",\"b\")");
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(CellError.Value, sheet.Evaluate(formula).Error);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20_000_000);
    }

    [Fact]
    public void SubstituteStillReplacesWhatFits()
    {
        Assert.Equal("xyzxyz", Answer("SUBSTITUTE(\"aa\",\"a\",\"xyz\")"));
        Assert.Equal("32767", Answer("LEN(SUBSTITUTE(\"a\"&REPT(\"b\",32757),\"a\",\"0123456789\"))"));
        Assert.Equal("#VALUE!", Answer("SUBSTITUTE(\"a\"&REPT(\"b\",32758),\"a\",\"0123456789\")"));
    }

    [Theory]
    [InlineData("XIRR(Sheet2!1:131072,Sheet2!1:131072)")]
    [InlineData("XNPV(0.1,Sheet2!1:131072,Sheet2!1:131072)")]
    [InlineData("XNPV(0.1,Sheet2!A1:XFD257,Sheet2!A1:XFD257)")]
    public void CashFlowsOverMoreCellsThanAnArrayHoldsAreRefused(string formula) => Assert.Equal("#VALUE!", TwoSheets(formula));

    [Theory]
    [InlineData("DB(1000,100,9007199254740991,9007199254740992,6)", "0")]
    [InlineData("DB(1000,100,5,6,6)", "23.8527124588")]
    [InlineData("CUMIPMT(0.1,1152921504606846976,1000,1152921504606846976,1152921504606846976,0)", "-9.0909090909")]
    [InlineData("CUMPRINC(0.1,1E16,1000,1E16,1E16,0)", "-90.9090909091")]
    [InlineData("CUMIPMT(0.1,2147483648,1000,2147483645,2147483646,0)", "-56.5671743733")]
    [InlineData("LCM(SEQUENCE(1000))", "#NUM!")]
    public async Task PeriodsPastWhatCanBeCountedStillAnswer(string formula, string expected) =>
        Assert.Equal(expected, await Soon(() => Answer(formula)));

    // The values Excel gives for these.
    [Theory]
    [InlineData("TBILLPRICE(DATE(9999,1,1),DATE(9999,6,1),0.05)", "#NUM!")]
    [InlineData("TBILLYIELD(DATE(9999,1,1),DATE(9999,6,1),95)", "#NUM!")]
    [InlineData("TBILLEQ(DATE(9999,1,1),DATE(9999,6,1),0.05)", "#NUM!")]
    [InlineData("TBILLPRICE(DATE(9998,12,31),DATE(9999,6,1),0.05)", "97.8888888889")]
    [InlineData("ODDLPRICE(DATE(9999,7,1),DATE(9999,10,1),DATE(9999,6,15),0.05,0.05,100,1)", "#NUM!")]
    [InlineData("ODDLYIELD(DATE(9999,7,1),DATE(9999,10,1),DATE(9999,6,15),0.05,99,100,1)", "#NUM!")]
    [InlineData("ODDLPRICE(DATE(9999,2,1),DATE(9999,3,1),DATE(9999,1,15),0.05,0.05,100,2)", "99.9990779161")]
    public void SecuritiesInTheCalendarsLastYear(string formula, string expected) => Assert.Equal(expected, Answer(formula));

    [Theory]
    [InlineData("LCM(2^27,2^26+1)", "#NUM!")]
    [InlineData("LCM(2^52,3)", "#NUM!")]
    [InlineData("LCM(2^26,2^26+1)", "4.50359969448E+15")]
    [InlineData("LCM(2^52,2)", "4.50359962737E+15")]
    public void AMultiplePastWhatIsExactIsNumberError(string formula, string expected) => Assert.Equal(expected, Answer(formula));

    [Theory]
    [InlineData("SUM(OFFSET(A1,0,0,,5))", "65")]
    [InlineData("SUM(OFFSET(A1,0,0,3,))", "63")]
    [InlineData("SUM(OFFSET(A1,0,0,,))", "11")]
    [InlineData("ROWS(OFFSET(A1:B2,1,1,,))", "2")]
    [InlineData("SUM(OFFSET(A1,0,0,0,5))", "#REF!")]
    public void AnEmptyHeightOrWidthOfOffsetKeepsTheReferences(string formula, string expected)
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        for (int row = 0; row < 3; row++)
        {
            for (int column = 0; column < 5; column++)
            {
                sheet[row, column].Value = ((row + 1) * 10) + column + 1;
            }
        }

        Assert.Equal(expected, Text(sheet.Evaluate(formula)));
    }

    [Theory]
    [InlineData("SUBTOTAL(9,B2:B5)", "3")]
    [InlineData("SUBTOTAL(109,B2:B5)", "3")]
    [InlineData("SUBTOTAL(9,Table1[Amount])", "3")]
    [InlineData("SUBTOTAL(9,B8:B10)", "700")]
    [InlineData("AGGREGATE(9,4,B2:B5)", "15")]
    [InlineData("AGGREGATE(9,5,B2:B5)", "3")]
    public void SubtotalLeavesOutRowsATablesFilterHides(string formula, string expected)
    {
        static string Number(string cell, int value) => $"<c r=\"{cell}\"><v>{value}</v></c>";
        static string Name(string cell, string text) => $"<c r=\"{cell}\" t=\"inlineStr\"><is><t>{text}</t></is></c>";
        string rows = "<row r=\"1\">" + Name("A1", "Name") + Name("B1", "Amount") + "</row>"
            + "<row r=\"2\">" + Name("A2", "n0") + Number("B2", 1) + "</row>"
            + "<row r=\"3\">" + Name("A3", "n1") + Number("B3", 2) + "</row>"
            + "<row r=\"4\" hidden=\"1\">" + Name("A4", "n2") + Number("B4", 4) + "</row>"
            + "<row r=\"5\" hidden=\"1\">" + Name("A5", "n3") + Number("B5", 8) + "</row>"
            + "<row r=\"8\">" + Number("B8", 100) + "</row>"
            + "<row r=\"9\" hidden=\"1\">" + Number("B9", 200) + "</row>"
            + "<row r=\"10\">" + Number("B10", 400) + "</row>";
        string table = $"<table xmlns=\"{WorkbookPackages.Main}\" id=\"1\" name=\"Table1\" displayName=\"Table1\" ref=\"A1:B5\">"
            + "<autoFilter ref=\"A1:B5\"><filterColumn colId=\"0\"><filters><filter val=\"n0\"/><filter val=\"n1\"/></filters></filterColumn></autoFilter>"
            + "<tableColumns count=\"2\"><tableColumn id=\"1\" name=\"Name\"/><tableColumn id=\"2\" name=\"Amount\"/></tableColumns></table>";
        using MemoryStream file = WorkbookPackages.XlsxFile(
            rows,
            "<tableParts count=\"1\"><tablePart r:id=\"rId1\"/></tableParts>",
            [("rId1", "table", "../tables/table1.xml")],
            [("xl/tables/table1.xml", table)]);
        Workbook book = Workbook.Load(file);

        Assert.Equal(expected, Text(book.Worksheets[0].Evaluate(formula)));
    }

    [Theory]
    [InlineData("AGGREGATE(9,0,B2:B9)", "315")]
    [InlineData("AGGREGATE(9,2,B2:B9)", "315")]
    [InlineData("AGGREGATE(9,4,B2:B9)", "315")]
    [InlineData("AGGREGATE(9,6,B2:B9)", "315")]
    [InlineData("AGGREGATE(9,1,B2:B9)", "103")]
    [InlineData("AGGREGATE(9,3,B2:B9)", "103")]
    [InlineData("AGGREGATE(9,5,B2:B9)", "103")]
    [InlineData("AGGREGATE(9,7,B2:B9)", "103")]
    [InlineData("AGGREGATE(14,4,B2:B9,1)", "200")]
    [InlineData("AGGREGATE(14,5,B2:B9,1)", "100")]
    [InlineData("SUBTOTAL(9,B2:B9)", "103")]
    [InlineData("SUBTOTAL(109,B2:B9)", "103")]
    public void OnAFilteredSheetOnlyTheOptionsForHiddenRowsLeaveThemOut(string formula, string expected)
    {
        static string Row(int row, int value, bool hidden = false) =>
            $"<row r=\"{row}\"{(hidden ? " hidden=\"1\"" : "")}><c r=\"B{row}\"><v>{value}</v></c></row>";

        // The filter hides rows 4 and 5; row 9 is hidden by hand below it.
        string rows = Row(2, 1) + Row(3, 2) + Row(4, 4, hidden: true) + Row(5, 8, hidden: true) + Row(8, 100) + Row(9, 200, hidden: true);
        using MemoryStream file = WorkbookPackages.XlsxFile(
            rows,
            "<autoFilter ref=\"A1:B5\"><filterColumn colId=\"0\"><filters><filter val=\"n0\"/></filters></filterColumn></autoFilter>");
        Workbook book = Workbook.Load(file);

        Assert.Equal(expected, Text(book.Worksheets[0].Evaluate(formula)));
    }

    [Theory]
    [InlineData("SUMXMY2(Sheet2!1:1048576,Sheet2!1:1048576)", "0")]
    [InlineData("SUMX2PY2(Sheet2!A:XFD,Sheet2!A:XFD)", "10")]
    [InlineData("TEXTJOIN(\",\",TRUE,Sheet2!A:XFD)", "1,2")]
    [InlineData("CONCAT(Sheet2!1:1048576)", "12")]
    public async Task AWholeSheetIsWalkedByItsCellsInUse(string formula, string expected) =>
        Assert.Equal(expected, await Soon(() => TwoSheets(formula, sheet =>
        {
            sheet["B2"].Value = 1;
            sheet["XFD1048576"].Value = 2;
        })));

    [Fact]
    public void LargeRangesOfTwoShapesPairByPlace()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Value = 3; // place 0 of A1:B40000
        sheet["B40000"].Value = 5; // place 79999
        sheet["A20001"].Value = 7; // place 40000, which has no partner
        sheet["D1"].Value = 1; // place 0 of D1:CE1000, 80 columns
        sheet["CE1000"].Value = 2; // place 79999

        Assert.Equal("13", Text(sheet.Evaluate("SUMXMY2(A1:B40000,D1:CE1000)", new CellAddress(0, 100))));
        sheet["F1"].Formula = "NA()";
        sheet.Workbook.Calculate();
        Assert.Equal("#N/A", Text(sheet.Evaluate("SUMXMY2(A1:B40000,D1:CE1000)", new CellAddress(0, 100))));
    }

    [Fact]
    public void GroupByHoldsOneKeyForEachGroupAndWalksThousandsOfFields()
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet.Evaluate("GROUPBY(SEQUENCE(1,10),1,SUM)");

        // A key for each field above every group would be twelve megabytes for these.
        long before = GC.GetAllocatedBytesForCurrentThread();
        sheet.Evaluate("GROUPBY(SEQUENCE(1,1000),1,SUM)");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 4_000_000);

        // Sixteen thousand groups, one inside the other, on a small stack.
        Assert.Equal("16000", OnSmallStack(() => Text(sheet.Evaluate("INDEX(GROUPBY(SEQUENCE(1,16000),1,SUM),1,16000)"))));
        Assert.Equal("16000", OnSmallStack(() => Text(sheet.Evaluate("INDEX(GROUPBY(SEQUENCE(1,16000),1,SUM,0,0,,,1),1,16000)"))));
    }

    [Theory]
    [InlineData("GROUPBY({\"a\",\"x\";\"b\",\"y\";\"a\",\"y\"},{1;2;4},SUM,0,2)", "a,x,1;a,y,4;a,,5;b,y,2;b,,2;Grand Total,,7")]
    [InlineData("GROUPBY({\"a\",\"x\";\"b\",\"y\";\"a\",\"y\"},{1;2;4},SUM,0,-2)", "Grand Total,,7;a,,5;a,x,1;a,y,4;b,,2;b,y,2")]
    [InlineData("GROUPBY({\"a\",\"x\";\"b\",\"y\";\"a\",\"y\"},{1;2;4},SUM,0,1,-3)", "a,y,4;a,x,1;b,y,2;Total,,7")]
    [InlineData("GROUPBY({\"a\",\"x\";\"b\",\"y\";\"a\",\"y\"},{1;2;4},SUM,0,0,-3,,1)", "a,y,4;b,y,2;a,x,1")]
    [InlineData("PIVOTBY({\"a\";\"b\";\"a\"},{\"p\",\"q\";\"r\",\"s\";\"p\",\"t\"},{1;2;4},SUM,0,0,,0)", ",p,p,r;,q,t,s;a,1,4,;b,,,2")]
    public void GroupByAndPivotByLayOutTheirKeys(string formula, string expected)
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        sheet["A1"].Formula = formula;
        sheet.Workbook.Calculate();
        RangeAddress spilled = sheet.UsedRange!.Value.Address;
        string actual = string.Join(';', Enumerable.Range(0, spilled.RowCount).Select(r =>
            string.Join(',', Enumerable.Range(0, spilled.ColumnCount).Select(c => Text(sheet[r, c].Value)))));

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("GROUPBY({\"a\";\"b\"},{1;2},LAMBDA(x,EGAPTEST.PLACE(SUM(x))),0,0,2)")]
    [InlineData("GROUPBY({\"a\";\"b\"},{1;2},LAMBDA(x,EGAPTEST.PLACE(SUM(x))),0,0,2,,1)")]
    public void ASortByValuesWorksThemOutBeforeItSorts(string formula)
    {
        // A sort wraps what its comparisons throw, so a LAMBDA run inside one could not ask for a larger stack.
        bool compared = false;
        FunctionRegistry.Add("EGAPTEST.PLACE", 1, 1, arguments =>
        {
            compared |= Environment.StackTrace.Contains("Compare", StringComparison.Ordinal);
            return arguments[0].Value;
        });
        try
        {
            Worksheet sheet = Workbook.Create().Worksheets[0];
            Assert.Equal("a", Text(sheet.Evaluate(formula)));
            Assert.False(compared);
        }
        finally
        {
            FunctionRegistry.Remove("EGAPTEST.PLACE");
        }
    }

    private static readonly (string From, string To)[] Damage =
        [("<i>", "<i r=\"-1\">"), ("firstDataRow=\"1\"", "firstDataRow=\"-100\""), ("<field x=\"0\"", "<field x=\"999\"")];

    [Fact]
    public void GetPivotDataOfADamagedTableStillAnswers()
    {
        foreach ((string from, string to) in Damage)
        {
            Workbook book = Workbook.Create();
            Worksheet sheet = book.Worksheets[0];
            sheet["A1"].Value = "Name";
            sheet["B1"].Value = "X";
            sheet["A2"].Value = "a";
            sheet["B2"].Value = 1;
            sheet["A3"].Value = "b";
            sheet["B3"].Value = 2;
            sheet.PivotTables.Add("D1", "Sheet1!A1:B3", new PivotTableOptions { Rows = { "Name" }, Values = { new("X") } });
            MemoryStream file = new();
            book.Save(file);
            Replace(file, "xl/pivotTables/pivotTable1.xml", from, to);
            file.Position = 0;
            Workbook loaded = Workbook.Load(file);

            string answer = Text(loaded.Worksheets[0].Evaluate("GETPIVOTDATA(\"Sum of X\",D1,\"Name\",\"a\")", new CellAddress(20, 20)));
            Assert.True(answer is "1" or "#REF!", answer);
        }
    }

    [Theory]
    [InlineData("REGEXREPLACE(\"a\",\"a|(b)\",REPT(\"${1:-\",10)&\"x\"&REPT(\"}\",10))", "x")]
    [InlineData("REGEXREPLACE(\"a\",\"a|(b)\",REPT(\"${1:-\",11)&\"x\"&REPT(\"}\",11))", "#VALUE!")]
    [InlineData("REGEXREPLACE(\"a\",\"(a)\",REPT(\"${1:+\",11)&\"x\"&REPT(\":y}\",11))", "#VALUE!")]
    [InlineData("REGEXREPLACE(\"ab\",\"(a)\",\"${1:-n}${1:+y:n}${1:-n}\")", "ayab")]
    [InlineData("REGEXTEST(\"a\",REPT(\"[\",15)&\"a\"&REPT(\"]\",15))", "TRUE")]
    [InlineData("REGEXTEST(\"a\",REPT(\"[\",16)&\"a\"&REPT(\"]\",16))", "#VALUE!")]
    [InlineData("REGEXTEST(\"a\",\"[a\"&REPT(\"||b\",2000)&\"]\")", "TRUE")]
    [InlineData("REGEXTEST(\"a\",\"[a\"&REPT(\"--b\",1000)&\"]\")", "TRUE")]
    [InlineData("REGEXTEST(\"a\",\"[a\"&REPT(\"&&a\",1000)&\"]\")", "TRUE")]
    [InlineData("REGEXTEST(\"a\",\"[a~~[a~~[a~~[a~~[a~~[a~~[a~~[a~~b]]]]]]]]\")", "FALSE")]
    public void NestingInPatternsAndReplacementsIsLimitedAsExcelLimitsIt(string formula, string expected) => Assert.Equal(expected, Answer(formula));

    [Theory]
    [InlineData("[abc~~bcd]", "ad")]
    [InlineData("[abc~~bcd~~cde]", "ace")]
    [InlineData("[abc~~bcd~~cde~~a]", "ce")]
    [InlineData("[abc--b--c]", "a")]
    [InlineData("[abc&&bcd&&cde]", "c")]
    [InlineData("[^abc~~bcd]", "bcefg")]
    public void ClassOperatorsTakeTheirOperandsFromTheLeft(string pattern, string matched)
    {
        PcreRegex regex = PcreRegex.Get(pattern, ignoreCase: false)!;

        Assert.Equal(matched, string.Concat("abcdefg".Where(c => regex.Regex.IsMatch(c.ToString()))));
    }

    [Fact]
    public void ALongSymmetricDifferenceIsWrittenOnce()
    {
        // Each operand is written once, so the .NET form grows with the number of operators.
        PcreRegex regex = PcreRegex.Translate("[a" + string.Concat(Enumerable.Repeat("~~b", 16)) + "]", ignoreCase: false)!;
        Assert.InRange(regex.Regex.ToString().Length, 1, 4_000);

        Assert.Equal("FALSE", Answer("REGEXTEST(\"b\",\"[a\"&REPT(\"~~b\",1000)&\"]\")"));
        Assert.Equal("TRUE", Answer("REGEXTEST(\"b\",\"[a\"&REPT(\"~~b\",1001)&\"]\")"));
        Assert.Equal("#VALUE!", Answer("REGEXTEST(\"b\",\"[a\"&REPT(\"~~b\",1025)&\"]\")"));
    }

    [Fact]
    public void APatternThatWouldGrowPastItsLimitIsNotValid()
    {
        // Fourteen classes, each on the right of ~~ in the one around it: the .NET form is past the limit.
        string pattern = string.Concat(Enumerable.Repeat("[a~~", 14)) + "[" + new string('b', 200) + "]" + new string(']', 14);

        Assert.Null(PcreRegex.Get(pattern, ignoreCase: false));
    }

    [Fact]
    public void WideRangesThatOverlapAreWrittenOnce()
    {
        string range = char.ConvertFromUtf32(0x10000) + "-" + char.ConvertFromUtf32(0x10FFFD);
        PcreRegex regex = PcreRegex.Translate("[" + string.Concat(Enumerable.Repeat(range, 50)) + "]", ignoreCase: false)!;

        Assert.InRange(regex.Regex.ToString().Length, 1, 500);
    }

    [Theory]
    [InlineData(0x10000, 0x10FFFF)]
    [InlineData(0x10000, 0x103FF)]
    [InlineData(0x10001, 0x10002)]
    [InlineData(0x103FF, 0x10400)]
    [InlineData(0x10001, 0x107FE)]
    [InlineData(0x10400, 0x10BFF)]
    [InlineData(0x10123, 0x12345)]
    [InlineData(0xFFF0, 0x10010)]
    [InlineData(0x1F600, 0x1F600)]
    public void AWideRangeMatchesItsCharactersAndNoOthers(int low, int high)
    {
        string pattern = "^[" + char.ConvertFromUtf32(low) + "-" + char.ConvertFromUtf32(high) + "]$";
        PcreRegex regex = PcreRegex.Get(pattern, ignoreCase: false)!;
        foreach (int code in new[] { low - 1, low, low + 1, (low + high) / 2, high - 1, high, high + 1, low | 0x3FF, high & ~0x3FF })
        {
            if (code is >= 0x20 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF))
            {
                Assert.True(regex.Regex.IsMatch(char.ConvertFromUtf32(code)) == (code >= low && code <= high), code.ToString("X", CultureInfo.InvariantCulture));
            }
        }
    }

    [Theory]
    [InlineData("FILTERXML(\"<a/>\",\"id('x')\")")]
    [InlineData("FILTERXML(\"<a><b>1</b></a>\",\"//*[id('x')]\")")]
    [InlineData("FILTERXML(\"<r>\"&REPT(\"<a>1</a>\",400)&\"</r>\",\"//a[count(//*[count(//*)>1])>1]\")")]
    public void AnXPathThatCannotRunOrRunsTooLongIsAValueError(string formula) => Assert.Equal("#VALUE!", Answer(formula));

    [Theory]
    [InlineData("//b", "1")]
    [InlineData("//b[last()]", "3")]
    [InlineData("//b[.='2']/preceding-sibling::b", "1")]
    [InlineData("//b[.='2']/following-sibling::b", "3")]
    [InlineData("(//b[2]|//b[1])[1]", "1")]
    [InlineData("//b[not(.=preceding::b)][3]", "3")]
    [InlineData("/r[.='123x']/b[2]", "2")]
    [InlineData("//c/@d", "x")]
    public void FilterXmlStillReadsItsPaths(string path, string expected) =>
        Assert.Equal(expected, Answer($"FILTERXML(\"<r><b>1</b><b>2</b><b>3</b><c d='x'>x</c></r>\",\"{path}\")"));

    [Fact]
    public void FilterXmlFindsTheDistinctValuesOfManySiblings() => Assert.Equal(
        "1", Answer("FILTERXML(\"<t>\"&REPT(\"<s>1</s>\",2000)&\"</t>\",\"//s[not(preceding-sibling::s=.)]\")"));

    [Theory]
    [InlineData("\"<r><b>1</b>\"&REPT(\"<a>\",500)&REPT(\"</a>\",500)&\"</r>\"", "//r[count(//a[count(.//a[not(a)]/ancestor::a)>0])>0]/b")]
    [InlineData("\"<r xmlns:p='u'><b>1</b>\"&REPT(\"<p:a>\",600)&REPT(\"</p:a>\",600)&\"</r>\"", "//r[count(//*[count(//*[name()='z'])=0])>0]/b")]
    public void FilterXmlCountsTheClimbThroughADeepDocument(string xml, string path) =>
        Assert.Equal("#VALUE!", Answer($"FILTERXML({xml},\"{path}\")"));

    private static string Answer(string formula) => Text(Workbook.Create().Worksheets[0].Evaluate(formula));

    private static string TwoSheets(string formula, Action<Worksheet>? fill = null)
    {
        Workbook book = Workbook.Create();
        fill?.Invoke(book.Worksheets.Add("Sheet2"));
        if (book.Worksheets.Count == 1)
        {
            book.Worksheets.Add("Sheet2");
        }

        return Text(book.Worksheets[0].Evaluate(formula));
    }

    private static string Text(CellValue value) => value.Kind switch
    {
        CellValueKind.Number => value.Number.ToString(Math.Abs(value.Number) >= 1e15 ? "0.###########E+0" : "0.##########", CultureInfo.InvariantCulture),
        CellValueKind.Text => value.Text,
        CellValueKind.Boolean => value.Boolean ? "TRUE" : "FALSE",
        CellValueKind.Error => CellValue.ErrorText(value.Error),
        _ => "",
    };

    private static Task<string> Soon(Func<string> answer) =>
        Task.Run(answer).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

    private static string OnSmallStack(Func<string> answer)
    {
        string result = "";
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    result = answer();
                }
                catch (Exception e)
                {
                    failure = ExceptionDispatchInfo.Capture(e);
                }
            },
            1 << 19);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }

    private static void Replace(MemoryStream file, string part, string from, string to)
    {
        using ZipArchive zip = new(file, ZipArchiveMode.Update, leaveOpen: true);
        ZipArchiveEntry entry = zip.GetEntry(part)!;
        string xml;
        using (StreamReader reader = new(entry.Open()))
        {
            xml = reader.ReadToEnd();
        }

        Assert.Contains(from, xml, StringComparison.Ordinal);
        entry.Delete();
        using StreamWriter writer = new(zip.CreateEntry(part).Open(), new UTF8Encoding(false));
        writer.Write(xml.Replace(from, to, StringComparison.Ordinal));
    }
}
