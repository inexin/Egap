using System.Diagnostics;

namespace Egap.Documents.Tests;

/// <summary>What Find and Replace, field updates and layout make of field codes and unusual switch values.</summary>
public sealed class FieldTextTests
{
    [Fact]
    public void FindAndReplaceLeaveFieldCodesAlone()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph paragraph = body.AddParagraph("Page date ");
        Field page = paragraph.AddField("PAGE \\* MERGEFORMAT", "page 1");
        Field date = paragraph.AddField("DATE", "today");

        Assert.Equal(["Page", "page"], document.Find("page").Select(m => m.Value));
        Assert.Equal(1, document.Replace("date", "day"));
        Assert.Equal(2, document.Replace("page", "Side"));
        Assert.Equal(0, document.Replace("MERGEFORMAT", "x"));
        Assert.Contains("PAGE", page.Start.GetField()!.Code, StringComparison.Ordinal);
        Assert.Equal("Side 1", page.Start.GetField()!.Result);
        Assert.Contains("DATE", date.Start.GetField()!.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void CodeThatRunsOnIntoTheNextParagraphIsLeftOut()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph("alpha ");
        first.Inlines.Add(new FieldStart(document));
        first.AddRun("IF alpha ");
        Paragraph second = body.AddParagraph("alpha");
        second.Inlines.Add(new FieldSeparator(document));
        second.AddRun("alpha");
        second.Inlines.Add(new FieldEnd(document));
        second.AddRun(" alpha");

        Assert.Equal(3, document.Find("alpha").Count);
        Assert.Equal(2, second.Replace("alpha", "beta"));
        Assert.Equal(1, first.Replace("alpha", "beta"));
        Assert.Equal(0, first.Replace("IF", "x"));
    }

    [Theory]
    [InlineData("DISPLAYBARCODE \"ABC\" CODE128 \\h 1e40")]
    [InlineData("DISPLAYBARCODE \"ABC\" QR \\h 1e40")]
    public void ABarcodeHeightIsHeldToAPage(string code)
    {
        BarcodeField.Symbol symbol = BarcodeField.Parse(FieldCode.Parse(code))!;
        (float width, float height) = BarcodeField.Size(symbol, null);
        Assert.InRange(width, 1, 100_000);
        Assert.InRange(height, 1, 1600);

        Document document = new();
        document.AddSection().Body.AddParagraph().AddField(code, "x");
        Assert.NotEmpty(document.Layout().Pages);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void AnIndexLanguageThatIsNoLanguageIsPassedOver(string language)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Apple").AddField("XE \"Apple\"", "");
        Field index = body.AddParagraph().AddField($"INDEX \\z \"{language}\"", "x");

        document.UpdateFields();

        Assert.Contains("Apple", string.Concat(document.Descendants<Run>().Select(r => r.Text).Skip(1)), StringComparison.Ordinal);
        Assert.NotEqual("x", index.Start.GetField()!.Result);
    }

    [Theory]
    [InlineData("= ROUND(10^30, 2)", "1000000000000000000000000000000")]
    [InlineData("= ROUND((0-8)^0.5, 1)", "NaN")]
    [InlineData("= SIGN((0-8)^0.5)", "NaN")]
    [InlineData("= ROUND(5, 0-400)", "0")]
    [InlineData("= --+-1%% * 10000", "-1")]
    [InlineData("= 2^1^1 + 10 - 4 - 3", "5")]
    public void AFormulaAtTheEdgeOfTheNumbersHasAResult(string code, string expected)
    {
        Assert.Equal(expected, Updated(code));
    }

    [Theory]
    [InlineData("(", ")")]
    [InlineData("-", "")]
    [InlineData("ABS(", ")")]
    [InlineData("1^", "")]
    public void AFormulaNestedTooDeepGivesAnError(string open, string close)
    {
        string Nested(int levels) => "= " + string.Concat(Enumerable.Repeat(open, levels)) + "1" + string.Concat(Enumerable.Repeat(close, levels));

        Assert.Equal("1", Updated(Nested(200)));
        Assert.StartsWith("!Syntax Error", Updated(Nested(300)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AVeryLongChainIsWorkedOut()
    {
        // In a process of its own: running out of stack would end the whole test run.
        const string Child = "EGAP_TEST_CHILD";
        if (Environment.GetEnvironmentVariable(Child) is null)
        {
            ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                ArgumentList = { "exec", typeof(FieldTextTests).Assembly.Location, "-method", $"{typeof(FieldTextTests).FullName}.{nameof(AVeryLongChainIsWorkedOut)}" },
                Environment = { [Child] = "1" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            _ = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            if (!process.WaitForExit(TimeSpan.FromMinutes(3)))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("The child process did not end.");
            }

            string text = await output;
            Assert.True(process.ExitCode == 0 && text.Contains("Total: 1", StringComparison.Ordinal), $"Exit code {process.ExitCode}: {text}");
            return;
        }

        Assert.Equal("100000", Updated("= " + string.Join('+', Enumerable.Repeat("1", 100_000))));
        Assert.Equal("0", Updated("= 1" + new string('%', 100_000)));
    }

    [Fact]
    public void SequencesStartAgainAfterTheHeadingsTheyName()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        List<Field> figures = [];
        void Heading(int level) => body.AddParagraph("Chapter").Format.OutlineLevel = level;
        void Figure(string code = "SEQ Figure \\s 1") => figures.Add(body.AddParagraph("Figure ").AddField(code, "x"));
        Heading(0);
        Figure();
        Figure();
        Heading(1);
        Figure();
        Heading(0);
        Figure();
        Figure("SEQ Figure \\c \\s 1");
        Figure();
        Heading(1);
        Figure("SEQ Figure \\s 2");
        Figure("SEQ Figure");

        document.UpdateFields();

        Assert.Equal(["1", "2", "3", "1", "1", "2", "1", "2"], figures.Select(f => f.Start.GetField()!.Result));
    }

    [Theory]
    [InlineData("\\r")]
    [InlineData("\\n")]
    [InlineData("\\w")]
    [InlineData("\\p")]
    public void AReferenceToANumberKeepsItsResult(string option)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph heading = body.AddParagraph();
        heading.Inlines.Add(new BookmarkStart(document, "_Ref1"));
        heading.AddRun("Methods");
        heading.Inlines.Add(new BookmarkEnd(document, "_Ref1"));
        Field number = body.AddParagraph().AddField($"REF _Ref1 {option} \\h", "2.1");
        Field text = body.AddParagraph().AddField("REF _Ref1 \\h", "old");

        document.UpdateFields();

        Assert.Equal("2.1", number.Start.GetField()!.Result);
        Assert.Equal("Methods", text.Start.GetField()!.Result);
    }

    [Fact]
    public void OneUpdateWritesABoundedAmount()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph();
        first.Inlines.Add(new BookmarkStart(document, "b0"));
        first.AddRun("x");
        first.Inlines.Add(new BookmarkEnd(document, "b0"));
        List<Field> last = [];
        for (int level = 1; level <= 18; level++)
        {
            Paragraph paragraph = body.AddParagraph();
            paragraph.Inlines.Add(new BookmarkStart(document, $"b{level}"));
            last = [paragraph.AddField($"REF b{level - 1}", "old"), paragraph.AddField($"REF b{level - 1}", "old")];
            paragraph.Inlines.Add(new BookmarkEnd(document, $"b{level}"));
        }

        document.UpdateFields(new FieldUpdateOptions { MaxResultCharacters = 20_000 });

        Assert.InRange(document.Descendants<Run>().Sum(r => (long)r.Text.Length), 1, 60_000);
        Assert.Equal("old", last[0].Start.GetField()!.Result);
    }

    [Fact]
    public void TabsAndBreaksCountForMoreThanCharactersAgainstTheAmountWritten()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph();
        first.Inlines.Add(new BookmarkStart(document, "b0"));
        for (int i = 0; i < 20; i++)
        {
            first.Inlines.Add(new Tab(document));
        }

        first.Inlines.Add(new BookmarkEnd(document, "b0"));
        for (int level = 1; level <= 8; level++)
        {
            Paragraph paragraph = body.AddParagraph();
            paragraph.Inlines.Add(new BookmarkStart(document, $"b{level}"));
            paragraph.AddField($"REF b{level - 1}", "old");
            paragraph.AddField($"REF b{level - 1}", "old");
            paragraph.Inlines.Add(new BookmarkEnd(document, $"b{level}"));
        }

        document.UpdateFields(new FieldUpdateOptions { MaxResultCharacters = 20_000 });

        Assert.InRange(document.Descendants<Tab>().Count(), 20, 250);
    }

    [Fact]
    public void OneUpdateSpendsABoundedAmountOnOperands()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph();
        first.Inlines.Add(new BookmarkStart(document, "a"));
        first.AddRun(new string('a', 2000));
        first.Inlines.Add(new BookmarkEnd(document, "a"));
        List<Field> fields = [];
        for (int i = 0; i < 10; i++)
        {
            fields.Add(body.AddParagraph().AddField("IF a = *b \"x\" \"y\"", "old"));
            fields.Add(body.AddParagraph().AddField("= a + 1", "old"));
        }

        document.UpdateFields(new FieldUpdateOptions { MaxOperandWork = 10_000 });

        Assert.Equal("y", fields[0].Start.GetField()!.Result);
        Assert.All(fields.TakeLast(10), f => Assert.Equal("old", f.Start.GetField()!.Result));
    }

    [Theory]
    [InlineData("= DEFINED(Total + Tax + Fee) + 1 + 1", "2")]
    [InlineData("= DEFINED(1 + 1/0 + 1) + 5 + 5", "10")]
    public void AnErrorInsideDefinedLeavesTheSumAroundItAsItIs(string code, string expected)
    {
        Assert.Equal(expected, Updated(code));
    }

    [Theory]
    [InlineData("TOC \\o")]
    [InlineData("TOC \\o \\h \\z")]
    public void AnOutlineSwitchWithoutARangeListsEveryLevel(string code)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field field = body.AddParagraph().AddField(code, "old");
        for (int level = 1; level <= 3; level++)
        {
            Paragraph heading = body.AddParagraph();
            heading.AddRun($"Heading {level}");
            heading.Format.OutlineLevel = level - 1;
        }

        document.UpdateFields();

        Assert.Equal(3, Entries(document, field).Count);
    }

    [Fact]
    public void AFieldLeftOpenInAHeaderDoesNotTakeABodyBookmarksTextAway()
    {
        Document document = new();
        Section section = document.AddSection();
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph().Inlines.Add(new FieldStart(document));
        Section second = document.AddSection();
        Paragraph paragraph = second.Body.AddParagraph();
        paragraph.Inlines.Add(new BookmarkStart(document, "B"));
        paragraph.AddRun("text");
        paragraph.Inlines.Add(new BookmarkEnd(document, "B"));
        Field field = second.Body.AddParagraph().AddField("REF B", "old");

        document.UpdateFields();

        Assert.Equal("text", field.Start.GetField()!.Result);
    }

    [Theory]
    [InlineData("Los Angeles", "B")]
    [InlineData("Rio de Janeiro", "B")]
    [InlineData("New York", "A")]
    [InlineData("12\" pipe", "B")]
    [InlineData("\\x", "B")]
    [InlineData("", "B")]
    public void ANestedResultIsOneOperand(string city, string expected)
    {
        Document document = new();
        document.Variables["City"] = city;
        Field field = NestedInIf(document, "DOCVARIABLE City", " IF ", " = \"New York\" \"A\" \"B\"");

        document.UpdateFields();

        Assert.Equal(expected, field.Start.GetField()!.Result);
    }

    /// <summary>A field whose code is <paramref name="before"/>, a nested field and <paramref name="after"/>.</summary>
    private static Field NestedInIf(Document document, string nested, string before, string after)
    {
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        FieldStart start = new(document);
        paragraph.Inlines.Add(start);
        paragraph.AddRun(before);
        paragraph.AddField(nested, "");
        paragraph.AddRun(after);
        paragraph.Inlines.Add(new FieldSeparator(document));
        paragraph.AddRun("old");
        paragraph.Inlines.Add(new FieldEnd(document));
        return start.GetField()!;
    }

    [Fact]
    public void AListOfFiguresListsTheCaptions()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field list = body.AddParagraph().AddField("TOC \\h \\z \\n \\c \"Figure\"", "old");
        foreach (string name in (string[])["Map", "Plan"])
        {
            Paragraph caption = body.AddParagraph("Figure ");
            caption.AddField("SEQ Figure", "9");
            caption.AddRun($": {name}");
        }

        body.AddParagraph("Table ").AddField("SEQ Table", "9");

        document.UpdateFields();

        Assert.Equal(["Figure 1: Map", "Figure 2: Plan"], Entries(document, list));
    }

    [Theory]
    [InlineData("TOC", "Heading")]
    [InlineData("TOC \\h", "Heading")]
    [InlineData("TOC \\c \"Figure\"", "No table of figures entries found.")]
    [InlineData("TOC \\f", "old")]
    [InlineData("TOC \\a \"Figure\"", "old")]
    public void ATableOfContentsListsWhatItsSwitchesName(string code, string expected)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field toc = body.AddParagraph().AddField(code + " \\n", "old");
        body.AddParagraph("Heading").Format.OutlineLevel = 2;

        document.UpdateFields();

        Assert.Equal([expected], Entries(document, toc));
    }

    [Fact]
    public void TableOfContentsEntriesHaveTheirHeadingsNumbers()
    {
        Document document = new();
        List list = document.Lists.AddNumbered();
        Body body = document.AddSection().Body;
        Field toc = body.AddParagraph().AddField("TOC \\o \"1-3\" \\n", "old");
        foreach ((string text, int level) in (ValueTuple<string, int>[])[("Introduction", 0), ("Scope", 1)])
        {
            Paragraph heading = body.AddParagraph(text);
            heading.Format.OutlineLevel = level;
            heading.Format.List = list;
            heading.Format.ListLevel = level;
        }

        string[] labels = [.. body.Paragraphs.Skip(1).Select(p => p.ListLabel!.Text)];

        document.UpdateFields();

        Assert.Equal([$"{labels[0]}\tIntroduction", $"{labels[1]}\tScope"], Entries(document, toc));
    }

    private static List<string> Entries(Document document, Field field)
    {
        Field current = field.Start.GetField()!;
        return [.. current.Result.Split(ControlChar.ParagraphBreak, StringSplitOptions.RemoveEmptyEntries)];
    }

    private static string Updated(string code)
    {
        Document document = new();
        Field field = document.AddSection().Body.AddParagraph().AddField(code, "x");
        document.UpdateFields();
        return field.Start.GetField()!.Result;
    }
}
