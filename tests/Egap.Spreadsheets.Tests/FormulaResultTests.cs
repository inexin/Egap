using System.Diagnostics;
using System.Globalization;

namespace Egap.Spreadsheets.Tests;

/// <summary>Results of formulas, functions and calculation as Excel gives them.</summary>
public sealed class FormulaResultTests
{
    [Fact]
    public void ModeMultSpills()
    {
        Worksheet sheet = Column(1, 1, 2, 2, 3, 4);
        sheet["C1"].Formula = "MODE.MULT(A1:A6)";
        sheet.Workbook.Calculate();
        Assert.Equal(1d, sheet["C1"].Value.Number);
        Assert.Equal(2d, sheet["C2"].Value.Number);
    }

    [Theory]
    [InlineData("VALUE(\"$1,000\")", "1000")]
    [InlineData("\"$5\"+1", "6")]
    [InlineData("VALUE(\"2024-03-01T00:00:00Z\")", "#VALUE!")]
    [InlineData("DATEVALUE(\"2024-03-01 10:00+02:00\")", "#VALUE!")]
    [InlineData("VALUE(\"10:00 GMT\")", "#VALUE!")]
    [InlineData("\"25:30\"*24", "25.5")]
    [InlineData("VALUE(\"25:30:15\")*86400", "91815")]
    [InlineData("VALUE(\"1:30.5\")*86400", "90.5")]
    [InlineData("VALUE(\"1:75\")*1440", "135")]
    [InlineData("VALUE(\"10000:00\")", "#VALUE!")]
    [InlineData("VALUE(\"25:75\")", "#VALUE!")]
    [InlineData("YEAR(DATEVALUE(\"5/1/29\"))", "2029")]
    [InlineData("YEAR(DATEVALUE(\"5/1/35\"))", "1935")]
    [InlineData("YEAR(DATEVALUE(\"5/1/2035\"))", "2035")]
    [InlineData("YEARFRAC(DATE(2020,1,1),DATE(9999,12,31),1)", "7979.9972620929")]
    [InlineData("INT(LOG(1000))", "3")]
    [InlineData("INT(LOG(243,3))", "5")]
    [InlineData("BINOM.INV(1000,0.5249,0.9)", "545")]
    [InlineData("CRITBINOM(1000,0.5249,0.5)", "525")]
    [InlineData("FIXED(0.1,20)", "0.10000000000000000000")]
    [InlineData("FIXED(2^60,0)", "1,152,921,504,606,850,000")]
    [InlineData("FIXED(-2^60,2,TRUE)", "1152921504606850000.00")]
    [InlineData("FIXED(1.005,2)", "1.01")]
    [InlineData("YIELD(DATE(2020,1,1),DATE(2050,1,1),0,50,100,4)", "0.0231717643")]
    [InlineData("ODDFYIELD(DATE(2008,11,11),DATE(2071,3,1),DATE(2008,10,15),DATE(2009,3,1),0,50,100,2,0)", "0.0111559646")]
    [InlineData("INDEX(TREND({1,2;3,5}),1,2)", "2.1")]
    [InlineData("COLUMNS(GROWTH({1,2;3,5}))", "2")]
    [InlineData("MDETERM(MUNIT(3))", "1")]
    public void AFormulaGivesWhatExcelGives(string formula, string expected) => Assert.Equal(expected, Answer(formula));

    [Theory]
    [InlineData("ต้นทุน")]
    [InlineData("कीमत")]
    [InlineData("𠮷野")]
    public void ANameWithMarksOrLettersBeyondTheBasicPlaneIsRead(string name)
    {
        Worksheet sheet = Column(5);
        sheet.Workbook.Names.Add(name, "Sheet1!$A$1");
        sheet["B1"].Formula = name + "*2";
        sheet["D1"].Value = name;
        sheet["D2"].Value = 7;
        sheet.Tables.Add("D1:D2", name + "_t");
        sheet["B2"].Formula = "SUM(" + name + "_t[" + name + "])";
        sheet.Workbook.Calculate();
        Assert.Equal(10d, sheet["B1"].Value.Number);
        Assert.Equal(7d, sheet["B2"].Value.Number);

        sheet.InsertRows(0);
        Assert.Equal(name + "*2", sheet["B2"].Formula);
    }

    [Theory]
    [InlineData("SUM(@A1:A3)", 2)]
    [InlineData("COUNT(@A1:A3)", 1)]
    [InlineData("ROWS(@A1:A3)", 1)]
    [InlineData("ABS(@A1:A3)", 2)]
    [InlineData("@A1:A3+1", 3)]
    public void AnAtSignKeepsItsMeaningOnceSaved(string formula, double expected)
    {
        Worksheet sheet = Column(1, 2, 3);
        sheet["D2"].Formula = formula;
        sheet.Workbook.Calculate();
        Assert.Equal(expected, sheet["D2"].Value.Number);

        using MemoryStream stream = new();
        sheet.Workbook.Save(stream);
        stream.Position = 0;
        Workbook saved = Workbook.Load(stream);
        saved.CalculateFull();
        Assert.Equal(expected, saved.Worksheets[0]["D2"].Value.Number);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(4.35)]
    public void ADeviationOfEqualValuesIsNotNegative(double value)
    {
        Worksheet sheet = Column();
        sheet["A1"].Value = "x";
        sheet["C1"].Value = "x";
        for (int row = 2; row <= 4; row++)
        {
            sheet["A" + row].Value = value;
        }

        foreach (string function in (string[])["DSTDEV", "DSTDEVP", "DVAR", "DVARP"])
        {
            CellValue answer = sheet.Evaluate(function + "(A1:A4,1,C1:C2)");
            Assert.Equal(CellValueKind.Number, answer.Kind);
            Assert.InRange(answer.Number, 0, 1e-12);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ACriteriaRangeOfWholeColumnsIsReadAsFarAsItIsUsed()
    {
        Worksheet sheet = Column();
        sheet["A1"].Value = "x";
        sheet["A2"].Value = 3;
        Worksheet other = sheet.Workbook.Worksheets.Add("Other");
        other["D1"].Value = "x";
        other["D2"].Value = 3;
        Quick(() => Assert.Equal(3d, sheet.Evaluate("DSUM(A1:A2,1,Other!D:ZZ)").Number));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALongBinomialRangeIsSummedQuickly() => Quick(() =>
    {
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal("1", Answer("BINOM.DIST.RANGE(100000,0.5,0,100000)"));
        }

        Assert.Equal("0.501261563", Answer("BINOM.DIST.RANGE(100000,0.5,49000,50000)"));
        Assert.Equal("0.000865268", Answer("BINOM.DIST.RANGE(1000,0.5,400,450)"));
    });

    [Fact]
    [Trait("Category", "Timing")]
    public void FrequencyWithManyBinsIsQuick()
    {
        Worksheet sheet = Column();
        for (int row = 0; row < 60_000; row++)
        {
            sheet[row, 0].Value = row;
        }

        Quick(() => Assert.Equal(60_000d, sheet.Evaluate("SUM(--(FREQUENCY(A1:A60000,A1:A60000)>0))").Number));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AHypergeometricTailOfNothingEndsAtOnce() => Quick(() =>
    {
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal("0", Answer("HYPGEOM.DIST(490000000,1000000000,1000000000,2000000000,TRUE)"));
            Assert.Equal("1", Answer("HYPGEOM.DIST(510000000,1000000000,1000000000,2000000000,TRUE)"));
        }
    });

    [Theory]
    [InlineData("XMATCH(5,A1:A100,0,2)", "5")]
    [InlineData("XLOOKUP(5,A:A,B:B,,0,2)", "50")]
    [InlineData("XMATCH(9.5,A:A,-1,2)", "9")]
    [InlineData("XMATCH(9.5,A:A,1,2)", "10")]
    [InlineData("XMATCH(11,A:A,-1,2)", "10")]
    [InlineData("XMATCH(\"x\",A:A,0,2)", "#N/A")]
    [InlineData("XMATCH(Z1,A:A,0,2)", "11")]
    public void ABinarySearchOfAWholeColumnPassesTheBlanksBelowTheData(string formula, string expected)
    {
        Worksheet sheet = Column(1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        for (int row = 0; row < 10; row++)
        {
            sheet[row, 1].Value = (row + 1) * 10;
        }

        Assert.Equal(expected, Text(sheet.Evaluate(formula)));
    }

    // The values Excel gives: searching downwards, the blanks below the data count as greater than every value too.
    [Theory]
    [InlineData("XMATCH(5,A1:A100,0,-2)", "#N/A")]
    [InlineData("XMATCH(5,A1:A100,-1,-2)", "#N/A")]
    [InlineData("XMATCH(5,A1:A100,1,-2)", "100")]
    [InlineData("XMATCH(5,A1:A10,0,-2)", "6")]
    public void ABinarySearchDownwardsOverBlanksBelowTheData(string formula, string expected) =>
        Assert.Equal(expected, Text(Column(10, 9, 8, 7, 6, 5, 4, 3, 2, 1).Evaluate(formula)));

    [Fact]
    [Trait("Category", "Timing")]
    public void LookupsOfWholeColumnsAreReadAsFarAsTheyAreUsed()
    {
        Worksheet sheet = Column(1, 2, 3);
        Quick(() =>
        {
            for (int i = 0; i < 300; i++)
            {
                Assert.Equal(CellError.NotAvailable, sheet.Evaluate("XMATCH(9,A:A)").Error);
                Assert.Equal(3d, sheet.Evaluate("XMATCH(9,A:A,-1)").Number);
            }
        });
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void TextAfterAManyTimesRepeatedDelimiterIsQuick() =>
        Quick(() => Assert.Equal("", Answer("TEXTAFTER(REPT(\"a\",16000)&\"b\",\"a\",16001,0,1)")));

    [Fact]
    [Trait("Category", "Timing")]
    public void ABesselFunctionOfAHugeOrderEndsAtOnce() =>
        Quick(() => Assert.Equal("0", Answer("BESSELK(730,400000000)")), seconds: 1.5);

    [Fact]
    public void GroupingByManyKeysDoesNotCopyTheBaseForEachGroup()
    {
        Worksheet sheet = Column();
        for (int row = 0; row < 4_000; row++)
        {
            sheet[row, 0].Value = row;
            sheet[row, 1].Value = 1;
        }

        sheet.Evaluate("ROWS(GROUPBY(A1:A2,B1:B2,PERCENTOF))");
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(4_001d, sheet.Evaluate("ROWS(GROUPBY(A1:A4000,B1:B4000,PERCENTOF))").Number);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 60_000_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ASortedLookupInAWideTableDoesNotVisitEveryCell()
    {
        Worksheet sheet = Column();
        for (int row = 0; row < 20_000; row++)
        {
            for (int column = 0; column < 26; column++)
            {
                sheet[row, column].Value = row;
            }
        }

        Quick(() =>
        {
            for (int i = 0; i < 1_000; i++)
            {
                Assert.Equal(17d, sheet.Evaluate("VLOOKUP(17,A:Z,3,TRUE)").Number);
            }
        });
    }

    [Fact]
    public void SumProductSeesAnErrorWhereTheFirstRangeIsBlank()
    {
        Worksheet sheet = Column(1);
        sheet["A3"].Value = 3;
        sheet["B1"].Value = 1;
        sheet["B2"].Formula = "NA()";
        sheet["B3"].Value = 1;
        sheet.Workbook.Calculate();
        Assert.Equal(CellError.NotAvailable, sheet.Evaluate("SUMPRODUCT(A1:A3,B1:B3)").Error);
    }

    [Theory]
    [InlineData("INDEX(MMULT(SEQUENCE(1700,1700),SEQUENCE(1700,1700)),1,1)", "#VALUE!")]
    [InlineData("INDEX(MINVERSE(MUNIT(1700)),1,1)", "#NUM!")]
    [InlineData("INDEX(MMULT(SEQUENCE(100,100,1,0),SEQUENCE(100,100,1,0)),1,1)", "100")]
    public void AMatrixProductHasALimitOnItsWork(string formula, string expected) => Assert.Equal(expected, Answer(formula));

    [Theory]
    [InlineData("LINEST")]
    [InlineData("LOGEST")]
    [InlineData("TREND")]
    [InlineData("GROWTH")]
    public void ARegressionTakesSixtyFourVariables(string function)
    {
        Assert.NotEqual("#REF!", Answer("INDEX(" + function + "(SEQUENCE(70),SEQUENCE(70,64)),1,1)"));
        Assert.Equal("#REF!", Answer("INDEX(" + function + "(SEQUENCE(70),SEQUENCE(70,65)),1,1)"));
    }

    [Theory]
    [InlineData("SUMIF(A1:A3,1,B1)", 30, 70)]
    [InlineData("AVERAGEIF(A1:A3,1,B1)", 10, 70d / 3)]
    public void AStretchedSumRangeIsRecalculated(string formula, double before, double after)
    {
        Worksheet sheet = Column(1, 1, 1);
        sheet["B1"].Value = 10;
        sheet["B2"].Value = 10;
        sheet["B3"].Value = 10;
        sheet["C1"].Formula = formula;
        sheet.Workbook.Calculate();
        Assert.Equal(before, sheet["C1"].Value.Number);

        sheet["B3"].Value = 50;
        sheet.Workbook.Calculate();
        Assert.Equal(after, sheet["C1"].Value.Number, 1e-9);
    }

    [Theory]
    [InlineData("REGEXEXTRACT(\"😀\",\"\\S\")", "😀")]
    [InlineData("REGEXREPLACE(\"😀\",\"\\W\",\"_\")", "_")]
    [InlineData("REGEXREPLACE(\"😀a\",\"\\D\",\"_\")", "__")]
    [InlineData("REGEXREPLACE(\"😀a\",\"[\\S]\",\"_\")", "__")]
    [InlineData("REGEXREPLACE(\"😀a\",\"[\\D]\",\"_\")", "__")]
    [InlineData("REGEXREPLACE(\"😀a\",\"[^\\s]\",\"_\")", "__")]
    [InlineData("REGEXREPLACE(\"😀 \",\"[^\\S]\",\"_\")", "😀_")]
    [InlineData("REGEXREPLACE(\"m² ½Ⅷ 5\",\"[\\W]\",\"\")", "m²½Ⅷ5")]
    [InlineData("REGEXREPLACE(\"m²_½ 5\",\"[\\W_]+\",\"\")", "m²½5")]
    [InlineData("REGEXREPLACE(\"a_-b\",\"[^\\W_]\",\"#\")", "#_-#")]
    [InlineData("REGEXREPLACE(\"😀a\",\"[^😀]\",\"\")", "😀")]
    [InlineData("REGEXREPLACE(\"😀a😁\",\"[^😀]\",\"_\")", "😀__")]
    [InlineData("REGEXREPLACE(\"😀a\",\"[^😀a]\",\"_\")", "😀a")]
    [InlineData("REGEXREPLACE(\"😀a😁\",\"[^😀]+\",\"_\")", "😀_")]
    [InlineData("REGEXTEST(\"😀\",\"[^😀]\")", "FALSE")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^alnum:]]\",\"_\")", "a_b_é")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^punct:]]\",\"_\")", "_-___")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^word:]]\",\"_\")", "a_b_é")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^xdigit:]]\",\"_\")", "a_b__")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^blank:]]\",\"_\")", "___ _")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^graph:]]\",\"_\")", "a-b_é")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^print:]]\",\"_\")", "a-b é")]
    [InlineData("REGEXREPLACE(\"a-b é\",\"[[:^ascii:]]\",\"_\")", "a-b _")]
    [InlineData("REGEXREPLACE(\"a 1\t😀\",\"[\\H]\",\"_\")", "_ _\t_")]
    [InlineData("REGEXREPLACE(\"a 1\",\"[^\\V]\",\"_\")", "a 1")]
    [InlineData("REGEXREPLACE(\"a 1_😀\",\"[\\P{Xan}]\",\"#\")", "a#1##")]
    [InlineData("REGEXREPLACE(\"a 1_😀\",\"[\\P{Xwd}]\",\"#\")", "a#1_#")]
    [InlineData("REGEXREPLACE(\"a 1_😀\",\"[\\P{Xsp}]\",\"#\")", "# ###")]
    [InlineData("REGEXREPLACE(\"a 1_😀\",\"[\\P{Any}]\",\"#\")", "a 1_😀")]
    [InlineData("REGEXREPLACE(\"a 1_😀\",\"\\P{Any}\",\"#\")", "a 1_😀")]
    [InlineData("REGEXREPLACE(\"a 1_😀\",\"[\\P{L&}]\",\"#\")", "a####")]
    [InlineData("REGEXREPLACE(\"a 1_😀\",\"[^\\H\\d]\",\"#\")", "a#1_😀")]
    [InlineData("REGEXREPLACE(\"a1\",\"[\\P{L}]\",\"#\")", "a#")]
    [InlineData("REGEXTEST(\"سلام\",\"\\p{Arabic}\")", "TRUE")]
    [InlineData("REGEXTEST(\"ﻼ\",\"\\p{Arabic}\")", "TRUE")]
    [InlineData("REGEXTEST(\"abc😀\",\"\\p{Arabic}\")", "FALSE")]
    [InlineData("REGEXTEST(\"😀\",\"\\P{Arabic}\")", "TRUE")]
    public void APatternMatchesAsInExcel(string formula, string expected) => Assert.Equal(expected, Answer(formula));

    [Theory]
    [InlineData("Latin", "a")]
    [InlineData("Greek", "α")]
    [InlineData("Cyrillic", "д")]
    [InlineData("Armenian", "ա")]
    [InlineData("Hebrew", "א")]
    [InlineData("Arabic", "س")]
    [InlineData("Devanagari", "क")]
    [InlineData("Bengali", "ক")]
    [InlineData("Thai", "ต")]
    [InlineData("Georgian", "ა")]
    [InlineData("Hangul", "한")]
    [InlineData("Hiragana", "ひ")]
    [InlineData("Katakana", "カ")]
    [InlineData("Han", "野")]
    public void EveryScriptIsKnown(string script, string letter) =>
        Assert.Equal("TRUE", Answer("REGEXTEST(\"" + letter + "\",\"\\p{" + script + "}\")"));

    [Fact]
    public void ACircularReferenceIsReportedBesideASpill()
    {
        Worksheet sheet = Column();
        sheet["A1"].Formula = "B1+1";
        sheet["B1"].Formula = "A1+1";
        sheet["D1"].Formula = "SEQUENCE(3)";
        CalculationResult result = sheet.Workbook.Calculate();
        Assert.NotEmpty(result.CircularReferences);
        Assert.Equal(3d, sheet["D3"].Value.Number);
    }

    private static Worksheet Column(params double[] values)
    {
        Worksheet sheet = Workbook.Create().Worksheets[0];
        for (int row = 0; row < values.Length; row++)
        {
            sheet[row, 0].Value = values[row];
        }

        return sheet;
    }

    private static string Answer(string formula) => Text(Workbook.Create().Worksheets[0].Evaluate(formula));

    private static string Text(CellValue value) => value.Kind switch
    {
        CellValueKind.Number => value.Number.ToString("0.##########", CultureInfo.InvariantCulture),
        CellValueKind.Text => value.Text,
        CellValueKind.Boolean => value.Boolean ? "TRUE" : "FALSE",
        CellValueKind.Error => CellValue.ErrorText(value.Error),
        _ => "",
    };

    /// <summary>Runs work that takes milliseconds, and many seconds where it grows with the sheet rather than the data.</summary>
    private static void Quick(Action work, double seconds = 4)
    {
        Stopwatch watch = Stopwatch.StartNew();
        work();
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, seconds);
    }

    [Theory]
    [InlineData("VALUE(\"1,5\")", "1.5")]
    [InlineData("\"1.234,5\"+1", "1235.5")]
    public void ACultureMadeFromTheInvariantOneReadsItsOwnSeparators(string formula, string expected)
    {
        CultureInfo culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = ".";
        Workbook book = Workbook.Create();
        book.Culture = culture;

        Assert.Equal(double.Parse(expected, CultureInfo.InvariantCulture), book.Worksheets[0].Evaluate(formula).Number);
    }
}
