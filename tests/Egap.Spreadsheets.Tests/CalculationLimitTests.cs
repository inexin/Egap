using System.Diagnostics;
using System.IO.Compression;

using Egap.Spreadsheets.Formulas;
using Egap.Spreadsheets.Recalculation;

namespace Egap.Spreadsheets.Tests;

/// <summary>The limits on what one calculation works out and keeps, and the order it works in.</summary>
public sealed class CalculationLimitTests
{
    private static Worksheet Sheet() => Workbook.Create().Worksheets[0];

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Theory]
    [InlineData(2958465.999999, false)]
    [InlineData(2957003.999999, true)]
    public void TheLastSecondOfTheYear9999IsADate(double serial, bool date1904) =>
        Assert.Equal(new DateTime(9999, 12, 31, 23, 59, 59), ExcelValues.ToDateTime(serial, date1904));

    [Theory]
    [InlineData(2957004)]
    [InlineData(2958000)]
    public void ADayAfter9999IsNoDateInThe1904System(double serial) => Assert.Null(ExcelValues.ToDateTime(serial, date1904: true));

    [Theory]
    [InlineData("1", "+1", 9000)]
    [InlineData("1", "%", 9000)]
    [InlineData("A1", ":A1", 20000)]
    public void AFormulaOfTooManyOperatorsIsNotRead(string start, string link, int count)
    {
        string formula = start + string.Concat(Enumerable.Repeat(link, count));

        Assert.Null(FormulaParser.TryParse(formula, r1c1: false, default));
    }

    [Fact]
    public void AFormulaAsLongAsExcelAllowsIsCalculatedAndSavedOnASmallStack()
    {
        Worksheet sheet = Sheet();
        string formula = "SUM(_xlfn.IFNA(1,0))" + string.Concat(Enumerable.Repeat("+1", 4000));
        double result = 0;
        Exception? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    sheet["A1"].Formula = formula;
                    sheet.Workbook.Calculate();
                    result = sheet["A1"].Value.Number;
                    using MemoryStream xlsx = new();
                    sheet.Workbook.Save(xlsx);
                    using MemoryStream ods = new();
                    sheet.Workbook.Save(ods, new WorkbookSaveOptions { Format = WorkbookFormat.Ods });
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            },
            1 << 18);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(4001, result);
    }

    [Fact]
    public void NamesThatEachUseTheNextTwiceAreWorkedOutOnce()
    {
        const int Names = 20;
        Worksheet sheet = Sheet();
        Workbook book = sheet.Workbook;
        for (int i = 0; i < Names; i++)
        {
            book.Names.Add($"n_{i}", $"=n_{i + 1}+n_{i + 1}");
        }

        book.Names.Add($"n_{Names}", "=1");
        sheet["A1"].Formula = "n_0";

        long allocated = Allocated(() => book.Calculate());

        Assert.Equal(1 << Names, sheet["A1"].Value.Number);
        Assert.InRange(allocated, 0, 4 << 20);
    }

    [Fact]
    public void ARandomNameGivesANewNumberEachTime()
    {
        Worksheet sheet = Sheet();
        Workbook book = sheet.Workbook;
        book.Names.Add("low", "=0");
        book.Names.Add("noise", "=low+low+RAND()");
        sheet["A1"].Formula = "=ROWS(UNIQUE(MAKEARRAY(200,1,LAMBDA(r,c,noise))))";

        book.Calculate();

        Assert.Equal(200, sheet["A1"].Value.Number);
    }

    [Fact]
    public void LambdaCallsAreCountedOverTheWholeFormula()
    {
        Worksheet sheet = Sheet();
        Workbook book = sheet.Workbook;
        book.Names.Add("F", "=LAMBDA(n,IF(n=0,1,F(n-1)+F(n-1)))");
        sheet["A1"].Formula = "=SUM(MAKEARRAY(20,1,LAMBDA(r,c,F(18))))";
        sheet["B1"].Formula = "=SUM(MAKEARRAY(20,1,LAMBDA(r,c,F(10))))";

        book.Calculate();

        Assert.Equal(CellError.Number, sheet["A1"].Value.Error);
        Assert.Equal(20 * 1024, sheet["B1"].Value.Number);
    }

    [Theory]
    [InlineData("=SUM(LEN(REPT(\"x\",32000)&SEQUENCE(4300)))")]
    [InlineData("=SUM(LEN(REPT(\"x\",32000+0*SEQUENCE(4300))))")]
    [InlineData("=SUM(LEN(MAKEARRAY(4300,1,LAMBDA(r,c,REPT(\"x\",32000)))))")]
    public void TheTextOfAnEvaluationsArraysIsLimited(string formula)
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Formula = formula;

        sheet.Workbook.Calculate();

        Assert.Equal(CellError.Value, sheet["A1"].Value.Error);
    }

    [Theory]
    [InlineData("=VLOOKUP(\"x\",CHOOSE({1,2},B1:B3,A1:A3),2,FALSE)", 2)]
    [InlineData("=SUM(CHOOSE({1,2},A1:A3,A1:A3))", 12)]
    [InlineData("=SUM(CHOOSE({2,1},A1:A3,100))", 306)]
    public void ChooseWithAnArrayOfIndexesJoinsWholeRanges(string formula, double expected)
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = 1;
        sheet["A2"].Value = 2;
        sheet["A3"].Value = 3;
        sheet["B1"].Value = "a";
        sheet["B2"].Value = "x";
        sheet["B3"].Value = "c";
        sheet["D10"].Formula = formula;

        sheet.Workbook.Calculate();

        Assert.Equal(expected, sheet["D10"].Value.Number);
    }

    [Theory]
    [InlineData("=SUMPRODUCT(ROW(A1:A3))", 6)]
    [InlineData("=SUMPRODUCT((MOD(ROW(A1:A4),2)=0)*A1:A4)", 6)]
    [InlineData("=SUM(COLUMN(A1:C1)*A1:C1)", 1)]
    [InlineData("=SUM(ROW(1:4))", 10)]
    public void RowAndColumnOfARangeGiveEveryNumber(string formula, double expected)
    {
        Worksheet sheet = Sheet();
        for (int i = 0; i < 4; i++)
        {
            sheet[i, 0].Value = i + 1;
        }

        sheet["E1"].Formula = formula;

        sheet.Workbook.Calculate();

        Assert.Equal(expected, sheet["E1"].Value.Number);
    }

    // What Excel gives for an ordinary formula, as a file saved without dynamic arrays holds it.
    [Theory]
    [InlineData("SUM(ROW(A1:A3))", 1)]
    [InlineData("MAX(ROW(A1:A3))", 1)]
    [InlineData("COUNT(COLUMN(A1:C1))", 1)]
    [InlineData("SUMPRODUCT(ROW(A1:A3))", 6)]
    [InlineData("SUM(RowsN)", 6)]
    [InlineData("CHOOSE({1,2},A1:A3,C1:C3)", 2)]
    [InlineData("CHOOSE({1,2},A1:A3,C1:C3)*2", 4)]
    [InlineData("SUM(CHOOSE({1,2},A1:A3,A1:A3))", 12)]
    public void AnOrdinaryFormulaTakesTheFirstRowUnlessAnArgumentTakesThemAll(string formula, double expected)
    {
        Worksheet sheet = Sheet();
        sheet.Workbook.Names.Add("RowsN", $"ROW({sheet.Name}!$A$1:$A$3)");
        for (int i = 0; i < 3; i++)
        {
            sheet[i, 0].Value = i + 1;
        }

        Assert.Equal(expected, sheet.Evaluate(formula, CellAddress.Parse("B2")).Number);
    }

    // Typed, these take every number, so they are saved as dynamic formulas for Excel to do the same.
    [Theory]
    [InlineData("=SUM(ROW(A1:A3))", 6)]
    [InlineData("=MAX(ROW(A1:A3))", 3)]
    [InlineData("=SUM(ROW(OFFSET(A1,0,0,3,1)))", 6)]
    [InlineData("=SUM(ROW(INDIRECT(\"1:3\")))", 6)]
    public void ATypedFormulaThatTakesEveryRowIsDynamic(string formula, double expected)
    {
        Worksheet sheet = Sheet();
        sheet["E5"].Formula = formula;

        sheet.Workbook.Calculate();

        Assert.True(ArrayAnalysis.Spills(FormulaParser.Parse(formula[1..], r1c1: false, default)));
        Assert.Equal(expected, sheet["E5"].Value.Number);
    }

    [Fact]
    public void RowOfARangeSpills()
    {
        Worksheet sheet = Sheet();
        sheet["E1"].Formula = "=ROW(A5:A7)";
        sheet["G1"].Formula = "=COLUMN(B1:C1)";

        sheet.Workbook.Calculate();

        Assert.Equal([5, 6, 7], new[] { sheet["E1"].Value.Number, sheet["E2"].Value.Number, sheet["E3"].Value.Number });
        Assert.Equal(3, sheet["H1"].Value.Number);
    }

    [Fact]
    public void IfnaIsStoredWithItsPrefix() => Assert.Equal("_xlfn.IFNA", FutureFunctions.StoredName("IFNA"));

    [Theory]
    [InlineData("SUM(Old!A1:Old!A5)", "SUM(New!A1:New!A5)")]
    [InlineData("SUM(Old!$A$1:Old!$A$5)", "SUM(New!$A$1:New!$A$5)")]
    [InlineData("SUM($A$1:Old!$A$5)", "SUM($A$1:New!$A$5)")]
    public void ARangeThatNamesTheSheetAtBothCornersFollowsARename(string before, string after) =>
        Assert.Equal(after, SheetRename.Apply(before, "Old", "New"));

    [Theory]
    [InlineData("Value", "IF(Value!A1>0,1,#VALUE!)", "IF(Data!A1>0,1,#VALUE!)")]
    [InlineData("Ref", "IF(A1,#REF!,Ref!#REF!)", "IF(A1,#REF!,Data!#REF!)")]
    [InlineData("Num", "#NUM!+Num!A1", "#NUM!+Data!A1")]
    [InlineData("Null", "#NULL!+Null!A1", "#NULL!+Data!A1")]
    [InlineData("Name", "#NAME?&Name!A1", "#NAME?&Data!A1")]
    [InlineData("0", "#DIV/0!+'0'!A1", "#DIV/0!+Data!A1")]
    public void ARenameLeavesErrorValuesAsTheyAre(string sheet, string before, string after) =>
        Assert.Equal(after, SheetRename.Apply(before, sheet, "Data"));

    [Fact]
    public void ArrayFormulasFillNoMoreCellsThanTheWorkbookMayHold()
    {
        Worksheet sheet = Sheet();
        Workbook book = sheet.Workbook;
        book.Calculate();
        book.Calculator!.ArrayCellLimit = 10;
        sheet.Range("A1:A8").SetArrayFormula("1");
        sheet.Range("B1:B8").SetArrayFormula("2");
        sheet["C1"].Formula = "=SEQUENCE(8)";

        book.Calculate();

        Assert.Equal(1, sheet["A8"].Value.Number);
        Assert.True(sheet["B8"].Value.IsEmpty);
        Assert.Equal(CellError.Spill, sheet["C1"].Value.Error);
    }

    [Theory]
    [InlineData("INDIRECT(\"B1\")")]
    [InlineData("OFFSET(A1,0,1)")]
    [InlineData("SUM(INDIRECT(\"B\"&1))")]
    public void AReferenceWorkedOutAsAFormulaRunsIsCalculatedFirst(string formula)
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = 1;
        sheet["B1"].Formula = "A1*2";
        sheet["C1"].Formula = formula;
        sheet["D1"].Formula = "C1+1";

        sheet.Workbook.Calculate();
        Assert.Equal(2, sheet["C1"].Value.Number);
        Assert.Equal(3, sheet["D1"].Value.Number);

        sheet["A1"].Value = 5;
        sheet.Workbook.Calculate();
        Assert.Equal(10, sheet["C1"].Value.Number);
        Assert.Equal(11, sheet["D1"].Value.Number);
    }

    [Fact]
    public void AnOrderSetByWhatFormulasReadNeverMakesACircle()
    {
        Worksheet sheet = Sheet();
        sheet["A2"].Formula = "=ROWS(INDIRECT(\"1:5\"))";
        sheet["B1"].Formula = "A2+1";

        CalculationResult first = sheet.Workbook.Calculate();
        CalculationResult second = sheet.Workbook.Calculate();

        Assert.Empty(first.CircularReferences);
        Assert.Empty(second.CircularReferences);
        Assert.Equal(6, sheet["B1"].Value.Number);
    }

    [Theory]
    [InlineData("A1", "=ROW(A1)", 1)]
    [InlineData("A2", "=ROWS(A$1:A2)", 2)]
    [InlineData("D1", "=COLUMN(D1)", 4)]
    [InlineData("C10", "=SUM(C1:INDEX(C:C,ROW()-1))", 3)]
    [InlineData("C10", "=SUM(INDEX(C:C,1):INDEX(C:C,2))", 3)]
    public void AskingWhereAReferenceIsMakesNoCircle(string cell, string formula, double expected)
    {
        Worksheet sheet = Sheet();
        sheet["C1"].Value = 1;
        sheet["C2"].Value = 2;
        sheet[cell].Formula = formula;

        CalculationResult result = sheet.Workbook.Calculate();

        Assert.Empty(result.CircularReferences);
        Assert.Equal(expected, sheet[cell].Value.Number);
    }

    [Theory]
    [InlineData("A1", "=INDEX(A1:A3,1)")]
    [InlineData("C3", "=SUM(C1:INDEX(C:C,ROW()))")]
    [InlineData("C3", "=SUM(C5:INDEX(C:C,1))")]
    [InlineData("A3", "=CELL(\"row\",A3)")]
    [InlineData("A1", "=SHEET(A1)")]
    [InlineData("A1", "=FORMULATEXT(A1)")]
    [InlineData("A1", "=OFFSET(A1,1,0)")]
    public void AFormulaThatExcelCallsCircularIsOne(string cell, string formula)
    {
        Worksheet sheet = Sheet();
        sheet[cell].Formula = formula;

        CalculationResult result = sheet.Workbook.Calculate();

        Assert.Single(result.CircularReferences);
    }

    [Fact]
    public void EveryCircleIsReportedWhenOneIsFoundOnlyAsFormulasRun()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Formula = "=A1+1";
        sheet["C1"].Formula = "=INDEX(C1:C3,1)";

        CalculationResult result = sheet.Workbook.Calculate();

        Assert.Equal(["A1", "C1"], result.CircularReferences.SelectMany(ring => ring).Select(cell => cell.Address.ToString()).Order());
    }

    [Fact]
    public void ARunningTotalDownALongColumnCalculatesInLittleMemory()
    {
        const int Rows = 8000;
        Worksheet sheet = Sheet();
        sheet.Workbook.Calculation.Concurrent = false;
        for (int i = 0; i < Rows; i++)
        {
            sheet[i, 0].Formula = "1";
            sheet[i, 1].Formula = $"SUM(A$1:A{i + 1})";
        }

        long allocated = Allocated(() => sheet.Workbook.Calculate());

        Assert.Equal(Rows, sheet[Rows - 1, 1].Value.Number);
        Assert.InRange(allocated, 0, 60 << 20);
    }

    [Fact]
    public void ManyReadersOfALargeSpillAreCollectedOnce()
    {
        Worksheet sheet = Sheet();
        sheet.Workbook.Calculation.Concurrent = false;
        sheet["A1"].Formula = "=SEQUENCE(20000)";
        sheet.Workbook.Calculate();
        for (int i = 0; i < 800; i++)
        {
            sheet[i, 2].Formula = "COUNT(A$1:A$20000)";
        }

        long allocated = Allocated(() => sheet.Workbook.CalculateFull());

        Assert.Equal(20000, sheet["C800"].Value.Number);
        Assert.InRange(allocated, 0, 40 << 20);
    }

    [Theory]
    [InlineData("A:A")]
    [InlineData("A1:A100")]
    [InlineData("A1:CV1")]
    [InlineData("1:3")]
    [InlineData("A1:AZ100")]
    public void TheReadersOfALargeRangeAreFoundFromItsCells(string range)
    {
        DependencyGraph graph = new();
        CellKey reader = new(0, 500, 200);
        graph.Set(reader, [new Precedent(0, RangeAddress.Parse(range))], isVolatile: false);
        RangeAddress read = RangeAddress.Parse(range);

        Assert.Equal([reader], graph.Dependents(new CellKey(0, read.First.Row, read.First.Column)));
        Assert.Equal([reader], graph.Dependents(new CellKey(0, Math.Min(read.Last.Row, 99), Math.Min(read.Last.Column, 99))));
        Assert.Empty(graph.Dependents(new CellKey(0, 600, 300)));
        Assert.Empty(graph.Dependents(new CellKey(1, read.First.Row, read.First.Column)));

        graph.Remove(reader);
        Assert.Empty(graph.Dependents(new CellKey(0, read.First.Row, read.First.Column)));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyReadersOfWholeColumnsArePlannedQuickly()
    {
        const int Rows = 40_000;
        DependencyGraph graph = new();
        RangeAddress table = RangeAddress.Parse("F:H");
        for (int i = 0; i < Rows; i++)
        {
            graph.Set(new CellKey(0, i, 1), [new Precedent(new CellKey(0, i, 0)), new Precedent(0, table)], isVolatile: false);
        }

        graph.ChangedAll();
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        CalculationPlan plan = graph.Plan();

        Assert.Equal(Rows, plan.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Planned in {watch.Elapsed}.");
    }

    private static string Times(string term, int count) => string.Join(",", Enumerable.Repeat(term, count));

    [Theory]
    [InlineData("SUM(" + "SEQUENCE(2048,2048),SEQUENCE(2048,2048),SEQUENCE(2048,2048),SEQUENCE(2048,2048),SEQUENCE(2048,2048))")]
    [InlineData("LET(f,LAMBDA(me,n,IF(n=0,0,LET(x,SEQUENCE(2048,2048),INDEX(x,1,1)+me(me,n-1)))),f(f,6))")]
    public void ArraysHeldAtOnceAreLimited(string formula) => Assert.Equal(CellError.Value, Sheet().Evaluate(formula).Error);

    [Theory]
    [InlineData("SUM(SEQUENCE(2048,2048),SEQUENCE(2048,2048),SEQUENCE(2048,2048))", 1.5d * 4_194_304 * 4_194_305)]
    [InlineData("LET(x,SEQUENCE(2048,2048),SUM(x,x,x,x,x,x)/SUM(x))", 6d)]
    [InlineData("SUM(SUM(SEQUENCE(2048,2048)^0),SUM(SEQUENCE(2048,2048)^0),SUM(SEQUENCE(2048,2048)^0))", 3d * 4_194_304)]
    public void ArraysCountOnceAndOnlyWhileHeld(string formula, double expected) =>
        Assert.Equal(expected, Sheet().Evaluate(formula).Number);

    [Fact]
    public void LargeValuesOfNamesAreKeptOnlyUpToTheLimit()
    {
        Worksheet sheet = Sheet();
        sheet.Workbook.Names.Add("nest_0", "1");
        for (int i = 1; i <= 8; i++)
        {
            sheet.Workbook.Names.Add($"nest_{i}", $"nest_{i - 1}+nest_{i - 1}");
        }

        for (int i = 1; i <= 5; i++)
        {
            sheet.Workbook.Names.Add($"big_{i}", "SEQUENCE(2048,2048)");
        }

        Assert.Equal(CellError.Value, sheet.Evaluate("nest_8+SUM(big_1)+SUM(big_2)+SUM(big_3)+SUM(big_4)+SUM(big_5)").Error);
    }

    [Fact]
    public void StackedRangesAreNotReadPastWhatAnArrayMayHold()
    {
        Worksheet sheet = Sheet();
        CellValue result = default;

        long allocated = Allocated(() => result = sheet.Evaluate($"ROWS(HSTACK({Times("A1:A1048576", 20)}))"));

        Assert.Equal(CellError.Value, result.Error);
        Assert.InRange(allocated, 0, 250_000_000);
    }

    [Fact]
    public void SubtotalsUpToTheRowAboveMakeNoCircle()
    {
        Worksheet sheet = Sheet();
        for (int row = 1; row <= 9; row++)
        {
            sheet[$"C{row}"].Value = 1;
            sheet[$"C{row + 10}"].Value = 2;
        }

        sheet["C10"].Formula = "=SUM(C1:INDEX(C:C,ROW()-1))";
        sheet["C20"].Formula = "=SUM(C11:INDEX(C:C,ROW()-1))";

        CalculationResult result = sheet.Workbook.Calculate();

        Assert.Empty(result.CircularReferences);
        Assert.Equal(9, sheet["C10"].Value.Number);
        Assert.Equal(18, sheet["C20"].Value.Number);
    }

    [Fact]
    public void ARunningBalanceThroughIndexMakesNoCircle()
    {
        Worksheet sheet = Sheet();
        sheet["C2"].Value = 0;
        for (int row = 3; row <= 6; row++)
        {
            sheet[$"B{row}"].Value = row;
            sheet[$"C{row}"].Formula = "=INDEX(C:C,ROW()-1)+INDEX($A:$B,ROW(),2)";
        }

        CalculationResult result = sheet.Workbook.Calculate();

        Assert.Empty(result.CircularReferences);
        Assert.Equal(18, sheet["C6"].Value.Number);
    }

    [Theory]
    [InlineData("=INDEX($A$1:$AZ$4000,ROW(),2)")]
    [InlineData("=INDEX($A$1:$AZ$4000,MATCH(ROW(),$A$1:$A$4000,0),2)")]
    public void IndexOverARangeThatHoldsItsFormulasIsEnteredOnce(string formula)
    {
        Worksheet sheet = Sheet();
        for (int row = 1; row <= 4000; row++)
        {
            sheet[$"A{row}"].Value = row;
            sheet[$"B{row}"].Value = row * 2;
            sheet[$"AZ{row}"].Formula = formula;
        }

        CalculationResult result = default!;
        long allocated = Allocated(() => result = sheet.Workbook.Calculate());

        Assert.Empty(result.CircularReferences);
        Assert.Equal(8000, sheet["AZ4000"].Value.Number);
        Assert.InRange(allocated, 0, 40_000_000);
    }

    [Fact]
    public void FormulasThatNameARangeHoldingThemShareIt()
    {
        Worksheet sheet = Sheet();
        sheet["A1"].Value = 1;
        for (int row = 2; row <= 2000; row++)
        {
            sheet[$"A{row}"].Formula = "=INDEX($A$1:$AZ$2000,MATCH(1,$A$1:$A$1,0),MATCH(1,$A$1:$A$1,0))";
        }

        long allocated = Allocated(() => sheet.Workbook.Calculate());

        Assert.InRange(allocated, 0, 40_000_000);
    }

    [Fact]
    public void AFormulaWhoseIndexGaveItsOwnCellIsCalculatedOnceItNoLongerDoes()
    {
        Worksheet sheet = Sheet();
        sheet["A3"].Value = 7;
        sheet["B1"].Value = 5;
        sheet["A5"].Formula = "=INDEX(A1:A10,B1)";
        Assert.Single(sheet.Workbook.Calculate().CircularReferences);

        sheet["B1"].Value = 3;
        CalculationResult result = sheet.Workbook.Calculate();

        Assert.Empty(result.CircularReferences);
        Assert.Equal(7, sheet["A5"].Value.Number);

        sheet["B1"].Value = 5;
        Assert.Single(sheet.Workbook.Calculate().CircularReferences);
    }

    [Fact]
    public void ReadsRecordedEarlierDoNotStopAFormulaFollowingWhatItReadsNow()
    {
        Worksheet sheet = Sheet();
        sheet["D1"].Value = 1;
        sheet["C1"].Value = "B1";
        sheet["A1"].Formula = "=INDIRECT(C1)";
        sheet["B1"].Formula = "=D1+1";
        sheet.Workbook.Calculate();

        sheet["B1"].Formula = "=A1";
        sheet["C1"].Value = "E1";
        sheet["E1"].Formula = "=F1+1";
        sheet["F1"].Value = 1;
        sheet.Workbook.Calculate();
        Assert.Equal(2, sheet["A1"].Value.Number);

        sheet["F1"].Value = 10;
        sheet.Workbook.Calculate();

        Assert.Equal(11, sheet["A1"].Value.Number);
        Assert.Equal(11, sheet["B1"].Value.Number);
    }

    [Fact]
    public void ALongChainOfRangesInAnArgumentIsReadOnASmallStack()
    {
        // A file may hold a formula longer than one set on a cell.
        Workbook made = Workbook.Create();
        made.Worksheets[0]["A1"].Value = 3;
        made.Worksheets[0]["B1"].Formula = "SUM(A1:A1)";
        using MemoryStream file = new();
        made.Save(file);
        using (ZipArchive zip = new(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.GetEntry("xl/worksheets/sheet1.xml")!;
            string xml;
            using (StreamReader reader = new(entry.Open()))
            {
                xml = reader.ReadToEnd();
            }

            Assert.Contains("SUM(A1:A1)", xml, StringComparison.Ordinal);
            entry.Delete();
            using StreamWriter writer = new(zip.CreateEntry("xl/worksheets/sheet1.xml").Open());
            writer.Write(xml.Replace("SUM(A1:A1)", "SUM(A1:A1" + string.Concat(Enumerable.Repeat(":A1:A1", 4000)) + ")", StringComparison.Ordinal));
        }

        Workbook book = Workbook.Load(new MemoryStream(file.ToArray()));
        Exception? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    book.CalculateFull();
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            },
            256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(3, book.Worksheets[0]["B1"].Value.Number);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void RecordingWhatManyFormulasThatNameOneCellReadDoesNotSearchItsReaders()
    {
        DependencyGraph graph = new();
        Precedent shared = new(new CellKey(0, 0, 0));
        const int Count = 40_000;
        for (int row = 0; row < Count; row++)
        {
            graph.Set(new CellKey(0, row, 2), [shared], isVolatile: false);
        }

        Stopwatch watch = Stopwatch.StartNew();
        for (int row = 0; row < Count; row++)
        {
            graph.SetRuntime(new CellKey(0, row, 2), [new Precedent(new CellKey(0, row, 1))]);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), watch.Elapsed.ToString());
    }
}
