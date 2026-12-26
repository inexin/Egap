namespace Egap.Documents.Tests;

/// <summary>What fields read and show: their codes and results, their switches and what an update costs.</summary>
public sealed class FieldBehaviorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 0, 5, 9, TimeSpan.Zero);

    [Fact]
    public void EveryKindOfFieldAddedReadsBackAsItself()
    {
        Paragraph paragraph = new Document().AddSection().Body.AddParagraph();
        foreach (FieldKind kind in Enum.GetValues<FieldKind>().Where(k => k != FieldKind.Unknown))
        {
            Assert.Equal(kind, paragraph.AddField(kind).Kind);
        }
    }

    [Theory]
    [InlineData("DATE \\@ \"d\"", "25")]
    [InlineData("DATE \\@ \"M\"", "12")]
    [InlineData("DATE \\@ \"H\"", "0")]
    [InlineData("DATE \\@ \"h\"", "12")]
    [InlineData("DATE \\@ \"m\"", "5")]
    [InlineData("DATE \\@ \"s\"", "9")]
    [InlineData("= 21 \\* CardText", "twenty-one")]
    [InlineData("= 21 \\* OrdText", "twenty-first")]
    [InlineData("= 21 \\* CardText \\* FirstCap", "Twenty-one")]
    [InlineData("= 21 \\* Caps \\* CardText", "Twenty-One")]
    [InlineData("= 21 \\* CardText \\* Upper", "TWENTY-ONE")]
    [InlineData("IF 1 = 1 \"yes\"", "yes")]
    [InlineData("IF 1 = 2 \"yes\"", "")]
    public void AFieldShows(string code, string expected)
    {
        Document document = new();
        Field field = document.AddSection().Body.AddParagraph().AddField(code, "stored");

        document.UpdateFields(Now);

        Assert.Equal(expected, field.Start.GetField()!.Result);
    }

    [Fact]
    public void ANestedFieldsCodeIsInNeitherTheCodeNorTheResult()
    {
        Document document = new();
        document.Properties.SetCustom("Client", "Acme");
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        Field outer = Around(document, paragraph, " DOCPROPERTY ", p => p.AddField("MERGEFIELD Key", "Client"), "", "Acme");

        Assert.Equal(" DOCPROPERTY Client", outer.Code);
        Assert.Equal(FieldKind.DocProperty, outer.Kind);
        document.UpdateFields();
        Assert.Equal("Acme", outer.Start.GetField()!.Result);

        Paragraph entry = document.Sections[0].Body.AddParagraph();
        entry.Inlines.Add(new FieldStart(document));
        entry.AddRun(" TOC ");
        entry.Inlines.Add(new FieldSeparator(document));
        entry.AddRun("Heading ");
        entry.AddField("PAGEREF _Toc1 \\h", "1");
        entry.Inlines.Add(new FieldEnd(document));
        Assert.Equal("Heading 1", ((FieldStart)entry.Inlines[0]).GetField()!.Result);
    }

    [Fact]
    public void AnIfKeepsTheTabsAndBreaksOfItsTexts()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Inlines.Add(new FieldStart(document));
        paragraph.AddRun(" IF 1 = 1 \"Total:");
        paragraph.Inlines.Add(new Tab(document));
        paragraph.AddRun("10");
        paragraph.Inlines.Add(new Break(document));
        paragraph.AddRun("end\" \"\" ");
        paragraph.Inlines.Add(new FieldSeparator(document));
        paragraph.AddRun("old");
        paragraph.Inlines.Add(new FieldEnd(document));

        document.UpdateFields();

        Field field = ((FieldStart)paragraph.Inlines[0]).GetField()!;
        Assert.Equal("Total:\t10\vend", field.Result);
        Assert.Contains(field.ResultNodes, n => n is Tab);
        Assert.Contains(field.ResultNodes, n => n is Break);
    }

    [Fact]
    public void ABookmarksTextLeavesOutResultsInsideAFieldsCode()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        paragraph.Inlines.Add(new BookmarkStart(document, "b"));
        Around(document, paragraph, " IF ", p => p.AddField("MERGEFIELD City", "Paris"), " = \"Paris\" \"yes\" \"no\" ", "yes");
        paragraph.Inlines.Add(new BookmarkEnd(document, "b"));
        Field reference = paragraph.AddField("REF b", "old");

        Assert.Equal("yes", document.GetBookmark("b")!.Text);
        document.UpdateFields();
        Assert.Equal("yes", reference.Start.GetField()!.Result);
    }

    [Theory]
    [InlineData(true, "A")]
    [InlineData(false, "after")]
    public void ABookmarkWithAnEndInsideAFieldsCodeStopsThere(bool startOutside, string expected)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        if (startOutside)
        {
            paragraph.Inlines.Add(new BookmarkStart(document, "b"));
            paragraph.AddRun("A");
        }

        paragraph.Inlines.Add(new FieldStart(document));
        paragraph.AddRun(" DATE ");
        if (!startOutside)
        {
            paragraph.Inlines.Add(new BookmarkStart(document, "b"));
        }
        else
        {
            paragraph.Inlines.Add(new BookmarkEnd(document, "b"));
        }

        paragraph.Inlines.Add(new FieldSeparator(document));
        paragraph.AddRun("after");
        paragraph.Inlines.Add(new FieldEnd(document));
        if (!startOutside)
        {
            paragraph.Inlines.Add(new BookmarkEnd(document, "b"));
        }

        paragraph.AddRun(" rest");
        Field reference = document.Sections[0].Body.AddParagraph().AddField("REF b", "old");

        Assert.Equal(expected, document.GetBookmark("b")!.Text);
        reference.Update();
        Assert.Equal(expected, reference.Start.GetField()!.Result);
    }

    [Fact]
    public void AnUpdateKeepsTheResultsCharacterStyle()
    {
        Document document = new();
        document.Properties.Title = "New";
        CharacterStyle strong = document.Styles.AddCharacterStyle("strong", "Strong");
        Field field = document.AddSection().Body.AddParagraph().AddField("TITLE", "old");
        ((Run)field.ResultNodes[0]).Style = strong;

        document.UpdateFields();

        Assert.Same(strong, ((Run)field.Start.GetField()!.ResultNodes[0]).Style);
    }

    [Fact]
    public void AnIndexHeadingIsAWholeCharacter()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("x").AddField("XE \"\U00020BB7 field\"", "");
        Field index = body.AddParagraph().AddField("INDEX \\h \"A\"", "old");

        document.UpdateFields();

        Assert.Contains("\U00020BB7\r", index.Start.GetField()!.Result, StringComparison.Ordinal);
        DocxFormat.Save(document, new MemoryStream());
    }

    [Fact]
    public void AStyleRefGivesTheHeadingsNumberWhenAskedFor()
    {
        Document document = new();
        List list = document.Lists.AddNumbered();
        Body body = document.AddSection().Body;
        ParagraphStyle heading = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        Paragraph first = body.AddParagraph("Introduction");
        first.Style = heading;
        first.Format.List = list;
        string label = first.ListLabel!.Text.TrimEnd('.');
        Paragraph caption = body.AddParagraph();
        Field number = caption.AddField("STYLEREF \"heading 1\" \\n", "old");
        Field chapter = caption.AddField("STYLEREF 1 \\s", "old");
        Field text = caption.AddField("STYLEREF 1", "old");

        document.UpdateFields();

        Assert.Equal(label, number.Start.GetField()!.Result);
        Assert.Equal(label, chapter.Start.GetField()!.Result);
        Assert.Equal("Introduction", text.Start.GetField()!.Result);
    }

    [Theory]
    [InlineData("price")]
    [InlineData("Price")]
    public void IncludedBookmarksAreFoundInAnyCase(string name)
    {
        Document source = new();
        Paragraph paragraph = source.AddSection().Body.AddParagraph("Secret text ");
        paragraph.Inlines.Add(new BookmarkStart(source, "Price"));
        paragraph.AddRun("42");
        paragraph.Inlines.Add(new BookmarkEnd(source, "Price"));
        paragraph.AddRun(" more");
        Document document = new();
        Field field = document.AddSection().Body.AddParagraph().AddField($"INCLUDETEXT \"part.docx\" {name}", "old");

        document.UpdateFields(new FieldUpdateOptions { IncludeResolver = _ => source });

        Assert.Equal("42", field.Start.GetField()!.Result);
    }

    [Fact]
    public void IncludingAgainLeavesTheRestOfTheParagraphItsStyle()
    {
        Document source = new();
        Body from = source.AddSection().Body;
        from.AddParagraph("Title").Style = (ParagraphStyle)source.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        from.AddParagraph("Body");
        Document document = new();
        Paragraph host = document.AddSection().Body.AddParagraph();
        host.AddField("INCLUDETEXT \"part.docx\"", "old");
        host.AddRun(" after");
        FieldUpdateOptions options = new() { IncludeResolver = _ => source };

        document.UpdateFields(options);
        document.UpdateFields(options);

        Paragraph last = document.Sections[0].Body.Paragraphs.Single(p => p.GetText().EndsWith(" after", StringComparison.Ordinal));
        Assert.NotEqual("heading 1", last.Style?.Name, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void AHeadingWithAFieldInAFieldsCodeShowsOnlyResults()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field toc = body.AddParagraph().AddField("TOC \\n", "old");
        Paragraph heading = body.AddParagraph("Plan ");
        heading.Format.OutlineLevel = 0;
        Around(document, heading, " IF ", p => p.AddField("DOCVARIABLE Kind", "a"), " = \"a\" \"Beta\" \"\" ", "Beta");

        toc.Update();

        Assert.Equal("Plan Beta", toc.Start.GetField()!.Result);
    }

    [Fact]
    public void ATableOfContentsCanCoverABookmarkOnly()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field toc = body.AddParagraph().AddField("TOC \\o \"1-3\" \\b Part2 \\n", "old");
        Heading(body, "One", 0);
        Paragraph two = Heading(body, "Two", 0);
        two.Inlines.Insert(0, new BookmarkStart(document, "Part2"));
        Heading(body, "Three", 1).Inlines.Add(new BookmarkEnd(document, "Part2"));
        Heading(body, "Four", 0);

        document.UpdateFields();

        Assert.Equal("Two\rThree", toc.Start.GetField()!.Result);
    }

    [Fact]
    public void ATableOfContentsLeavesPageNumbersOffTheNamedLevels()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field toc = body.AddParagraph().AddField("TOC \\o \"1-3\" \\n 1-1", "old");
        Heading(body, "One", 0);
        Heading(body, "Two", 1);

        document.UpdateFields();

        Assert.Single(toc.Start.GetField()!.ResultNodes.OfType<FieldStart>());
    }

    [Fact]
    public void ATableOfContentsPutsItsSeparatorBeforeThePageNumber()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field toc = body.AddParagraph().AddField("TOC \\o \"1-3\" \\p \" - \"", "old");
        Heading(body, "One", 0);

        document.UpdateFields();

        Field current = toc.Start.GetField()!;
        Assert.StartsWith("One - ", current.Result, StringComparison.Ordinal);
        Assert.DoesNotContain(current.ResultNodes, n => n is Tab);
        Assert.Empty(body.Paragraphs.First().Format.TabStops ?? []);
    }

    // What each update allocated before grows with the square of the document; the limits are far above what it needs now.
    [Fact]
    public void ReferencesToNothingAreUpdatedWithOneLookAtTheDocument()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 2000; i++)
        {
            body.AddParagraph().AddField("REF missing", "old");
        }

        Assert.InRange(Allocated(() => document.UpdateFields()), 0, 40_000_000);
    }

    [Fact]
    public void ReferencesToBookmarksDoNotReadTheWholeDocumentEach()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 2000; i++)
        {
            Paragraph paragraph = body.AddParagraph();
            paragraph.Inlines.Add(new BookmarkStart(document, "b" + i));
            paragraph.AddRun("text");
            paragraph.Inlines.Add(new BookmarkEnd(document, "b" + i));
            paragraph.AddField("REF b" + i, "old");
        }

        Assert.InRange(Allocated(() => document.UpdateFields()), 0, 40_000_000);
        Assert.Equal("text", document.GetFields().Last().Result);
    }

    [Fact]
    public void StyleReferencesShareOneListOfParagraphs()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Heading(body, "Chapter", 0).Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        for (int i = 0; i < 2000; i++)
        {
            body.AddParagraph().AddField("STYLEREF \"heading 1\"", "old");
        }

        Assert.InRange(Allocated(() => document.UpdateFields()), 0, 40_000_000);
        Assert.Equal("Chapter", document.GetFields().Last().Result);
    }

    [Fact]
    public void FormulasInATableShareItsGrid()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2000, 3);
        for (int i = 1; i <= 2000; i++)
        {
            Row row = table.Rows[i - 1];
            row.Cells[0].Paragraphs.First().AddRun("2");
            row.Cells[1].Paragraphs.First().AddRun("3");
            row.Cells[2].Paragraphs.First().AddField($"= A{i} * B{i}", "old");
        }

        Assert.InRange(Allocated(() => document.UpdateFields()), 0, 60_000_000);
        Assert.Equal("6", document.GetFields().Last().Result);
    }

    [Fact]
    public void HeadingBookmarksAreNamedFromOneLookAtTheDocument()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Field toc = body.AddParagraph().AddField("TOC \\o \"1-3\"", "old");
        for (int i = 0; i < 1500; i++)
        {
            Heading(body, "Heading", 0);
        }

        Assert.InRange(Allocated(() => toc.Update()), 0, 60_000_000);
        Assert.Equal(1500, document.GetBookmarks().Select(b => b.Name).Distinct().Count());
    }

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static Paragraph Heading(Body body, string text, int level)
    {
        Paragraph paragraph = body.AddParagraph(text);
        paragraph.Format.OutlineLevel = level;
        return paragraph;
    }

    /// <summary>A field whose code is <paramref name="before"/>, a nested field and <paramref name="after"/>.</summary>
    private static Field Around(Document document, Paragraph paragraph, string before, Action<Paragraph> nested, string after, string result)
    {
        FieldStart start = new(document);
        paragraph.Inlines.Add(start);
        paragraph.AddRun(before);
        nested(paragraph);
        paragraph.AddRun(after);
        paragraph.Inlines.Add(new FieldSeparator(document));
        paragraph.AddRun(result);
        paragraph.Inlines.Add(new FieldEnd(document));
        return start.GetField()!;
    }
}
