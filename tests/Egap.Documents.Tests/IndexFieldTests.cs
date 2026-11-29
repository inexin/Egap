using Egap.Documents;

namespace Egap.Documents.Tests;

public sealed class IndexFieldTests
{
    [Fact]
    public void FixtureIndexesGiveWordsResults()
    {
        string path = Fixture("index.word.docx");
        if (!File.Exists(path))
        {
            Assert.Skip("index.word.docx is made by tools/update-field-fixtures.ps1 and has not been yet.");
        }

        Document document = Document.Load(path);
        List<(FieldStart Start, string Code, string Expected)> expected =
            [.. document.GetFields().Where(f => f.Kind == FieldKind.Index).Select(f => (f.Start, f.Code.Trim(), Lines(f)))];
        Assert.NotEmpty(expected);

        document.UpdateFields();

        List<string> failures = [];
        foreach ((FieldStart start, string code, string result) in expected)
        {
            string actual = Lines(start.GetField()!);
            if (actual != result)
            {
                failures.Add($"{{{code}}}:\nWord:\n{result}\nEgap:\n{actual}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {expected.Count} indexes differ:\n" + string.Join("\n\n", failures));
    }

    [Fact]
    public void ColumnsFixtureGivesWordsEntries()
    {
        // Word puts an index with columns in a section of its own between continuous section breaks, so its INDEX field
        // starts in one section and ends in another, which Egap's model cannot hold: the field does not load from Word's
        // file. Its paragraphs do, and Egap's index of the same fixture has the same lines.
        string path = Fixture("index-columns.word.docx");
        if (!File.Exists(path))
        {
            Assert.Skip("index-columns.word.docx is made by tools/update-field-fixtures.ps1 and has not been yet.");
        }

        Document word = Document.Load(path);
        string expected = string.Join('\n', word.Descendants().OfType<Paragraph>().Where(p => StyleOf(p).StartsWith("Index", StringComparison.Ordinal))
            .Select(p => StyleOf(p) + ": " + Shown(p)));
        Section indexSection = word.Sections.Single(s => s.PageSetup.ColumnCount == 2);
        Assert.Contains(indexSection.Body.Blocks.OfType<Paragraph>(), p => StyleOf(p) == "Index Heading");

        Document document = Document.Load(Fixture("index-columns.docx"));
        document.UpdateFields();
        string actual = Lines(document.GetFields().Single(f => f.Kind == FieldKind.Index));
        Assert.Equal(expected + "\n: ", actual);
    }

    [Fact]
    public void FixtureIndexListsEntriesWithTheirPages()
    {
        Document document = Document.Load(Fixture("index.docx"));
        document.UpdateFields();
        Dictionary<string, string> indexes = Indexes(document);

        string all = indexes["INDEX"];
        Assert.Contains("Index 1: Apple, 1, _2_, 3", all);
        Assert.Contains("Index 1: Banana, *1*", all);
        Assert.Contains("Index 1: Lemon, _*3*_", all);
        Assert.Contains("Index 1: Durian, 2–3", all);
        Assert.Contains("Index 1: Cherry. See Fruit, Stone fruit", all);
        Assert.Contains("Index 1: Fruit\nIndex 2: Apple, 1\nIndex 2: Banana, 1\nIndex 2: Date\nIndex 3: Medjool, 2", all);
        Assert.Contains("Index 1: Ratio:Golden, 2", all);
        Assert.StartsWith("Index 1: 2024 report, 1", all);
        Assert.EndsWith("Index 1: Ratio:Golden, 2\n: ", all);
        Assert.DoesNotContain("Elder", all);

        Assert.Contains("Index Heading: 2\nIndex 1: 2024 report", indexes[@"INDEX \h ""A"""]);
        Assert.Contains("Index Heading: A\nIndex 1: Ærfugl, 1\nIndex 1: Ål, 4\nIndex 1: Apple", indexes[@"INDEX \h ""A"""]);
        Assert.Contains("Index Heading: E\nIndex 1: Éclair, 2\nIndex 1: eel", indexes[@"INDEX \h ""A"""]);
        Assert.Contains("Index Heading: Ø\nIndex 1: Østers", indexes[@"INDEX \h ""A"""]);
        Assert.Contains("Index Heading: B\nIndex 1: Banana", indexes[@"INDEX \h ""A"""]);
        Assert.Contains("Index 1: Apple; 1 and _2_ and 3", indexes[@"INDEX \e ""; "" \l "" and """]);
        Assert.Contains("Index 1: Cherry; See Fruit and Stone fruit", indexes[@"INDEX \e ""; "" \l "" and """]);
        Assert.Contains("Index 1: Durian, 2 to 3", indexes[@"INDEX \g "" to """]);
        Assert.Contains("Index 1: Cherry — See Fruit, Stone fruit", indexes[@"INDEX \k "" — """]);
        Assert.Equal("Index 1: Elder, 2\n: ", indexes[@"INDEX \f ""x"""]);
        Assert.Equal("Index 1: Ål, 4\nIndex 1: Kiwi, 3, 4\nIndex 1: Lemon, _*3*_\n: ", indexes[@"INDEX \b Late"]);
        Assert.Contains("Index 1: Fruit: Apple, 1; Banana, 1; Date; Medjool, 2; Mango, 4", indexes[@"INDEX \r"]);
        Assert.Contains("Index 1: Grape: Red; Seedless, 3", indexes[@"INDEX \r"]);
        Assert.Contains("Index 1: Apple, 1.1, _1.2_, 2.3", indexes[@"INDEX \s Chapter \d ""."""]);
        Assert.Contains("Index 1: Durian, 1.2–2.3", indexes[@"INDEX \s Chapter \d ""."""]);
        Assert.Contains("Index 1: Apple, 1, _2_, 3\nIndex 1: Fig, 3\nIndex 1: apple pie", indexes[@"INDEX \y"]);
        Assert.EndsWith("Index 1: Ærfugl, 1\nIndex 1: Østers, 3\nIndex 1: Ål, 4\n: ", indexes[@"INDEX \z ""1044"""]);
        Assert.Contains("Index 1: Apple→" + "1", indexes["INDEX \\e \"\t\""]);
        Assert.Contains("Index 1: Cherry→See Fruit, Stone fruit", indexes["INDEX \\e \"\t\""]);

        string letters = indexes[@"INDEX \p ""a--e"""];
        Assert.StartsWith("Index 1: Ærfugl, 1\nIndex 1: Ål, 4\nIndex 1: Apple", letters);
        Assert.DoesNotContain("Fig", letters);
        Assert.DoesNotContain("Éclair", letters);
        Assert.DoesNotContain("2024", letters);
    }

    [Fact]
    public void IndexStylesAreWords()
    {
        Document document = Document.Load(Fixture("index.docx"));
        document.UpdateFields();
        ParagraphStyle level2 = (ParagraphStyle)document.Styles["Index2"]!;
        Assert.Equal("Index2", level2.Id);
        Assert.Equal(22, level2.ParagraphFormat.LeftIndent);
        Assert.Equal(-11, level2.ParagraphFormat.FirstLineIndent);
        Assert.Equal(0, level2.ParagraphFormat.SpaceAfter);
        ParagraphStyle heading = (ParagraphStyle)document.Styles["IndexHeading"]!;
        Assert.Equal("IndexHeading", heading.Id);
        Assert.Equal("index 1", heading.Next?.Name);
    }

    [Fact]
    public void ColumnsApplyToTheIndexsOwnSection()
    {
        Document document = Document.Load(Fixture("index-columns.docx"));
        document.UpdateFields();
        Field index = document.GetFields().Single(f => f.Kind == FieldKind.Index);
        Assert.Equal(2, index.Start.GetAncestor<Section>()!.PageSetup.ColumnCount);
        Assert.Equal(1, document.Sections[0].PageSetup.ColumnCount ?? 1);
        Assert.StartsWith("Index Heading: 2\nIndex 1: 2024 report, 1", Lines(index.Start.GetField()!));
    }

    [Fact]
    public void ColumnsLeaveASharedSectionAlone()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.Write("Text");
        builder.InsertField("XE \"Alpha\"");
        builder.Writeln();
        builder.InsertField(@"INDEX \c ""2""");
        document.UpdateFields();
        Assert.Null(document.Sections[0].PageSetup.ColumnCount);
        Assert.Equal("Index 1: Alpha, 1\n: ", Lines(document.GetFields().Single(f => f.Kind == FieldKind.Index)));
    }

    [Fact]
    public void NoEntriesGiveWordsText()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.InsertField("INDEX", "old");
        Assert.Equal(1, document.UpdateFields());
        Assert.Equal(DocumentIndex.NoEntries, document.GetFields().Single().Result);
    }

    [Fact]
    public void EntriesShowNothingAndNeedNoIndex()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.Write("Text");
        Field entry = builder.InsertField("XE \"Alpha\"");
        Assert.Equal(0, document.UpdateFields());
        Assert.Equal("", entry.Result);
        Assert.Equal(FieldKind.IndexEntry, entry.Kind);
    }

    [Fact]
    public void FieldUpdateBuildsOneIndex()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.Write("One");
        builder.InsertField("XE \"Beta\"");
        builder.InsertBreak(BreakKind.Page);
        builder.Write("Two");
        builder.InsertField("XE \"Alpha\"");
        builder.InsertField("XE \"Beta\"");
        builder.Writeln();
        Field index = builder.InsertField("INDEX");
        Assert.True(index.Update());
        Assert.Equal("Index 1: Alpha, 2\nIndex 1: Beta, 1, 2\n: ", Lines(index.Start.GetField()!));
    }

    [Fact]
    public void UpdatingTwiceGivesTheSameIndex()
    {
        Document document = Document.Load(Fixture("index.docx"));
        document.UpdateFields();
        Dictionary<string, string> first = Indexes(document);
        document.UpdateFields();
        Assert.Equal(first, Indexes(document));
    }

    [Fact]
    public void EntriesInHeadersAndIndexesAreLeftOut()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.MoveToHeaderFooter(HeaderFooterKind.HeaderPrimary);
        builder.Write("Head");
        builder.InsertField("XE \"Header entry\"");
        builder.MoveToDocumentEnd();
        builder.Write("Body");
        builder.InsertField("XE \"Body entry\"");
        builder.Writeln();
        builder.InsertField("INDEX");
        document.UpdateFields();
        document.UpdateFields();
        Assert.Equal("Index 1: Body entry, 1\n: ", Lines(document.GetFields().Single(f => f.Kind == FieldKind.Index)));
    }

    [Theory]
    [InlineData(@"XE ""Fruit:Apple"" \b \i \f ""x"" \y ""ringo"" \r Mark \t ""See also""", "Fruit:Apple", @"\B,\I,\F=x,\Y=ringo,\R=Mark,\T=See also")]
    [InlineData(@"INDEX \r \y \h ""A"" \c ""2"" \e "", "" \z ""1044""", "", @"\R,\Y,\H=A,\C=2,\E=, ,\Z=1044")]
    [InlineData(@"INDEX \b Part \s Chapter \d ""-"" \p ""a--m"" \k "". "" \g ""-"" \l "", "" \f ""x""", "", @"\B=Part,\S=Chapter,\D=-,\P=a--m,\K=. ,\G=-,\L=, ,\F=x")]
    public void SwitchesParse(string code, string argument, string switches)
    {
        FieldCode parsed = FieldCode.Parse(code);
        Assert.Equal(argument, parsed.Arguments.Count > 0 ? parsed.Arguments[0] : "");
        Assert.Equal(switches, string.Join(',', parsed.Switches.Select(s => s.Value is null ? s.Name : s.Name + "=" + s.Value)));
    }

    /// <summary>Each INDEX field's lines, by its trimmed code.</summary>
    private static Dictionary<string, string> Indexes(Document document)
    {
        return document.GetFields().Where(f => f.Kind == FieldKind.Index).ToDictionary(f => f.Code.Trim(), Lines);
    }

    /// <summary>The index's result as lines of "style: text"; bold as *text*, italic as _text_, tabs as →.</summary>
    private static string Lines(Field field)
    {
        List<string> lines = [];
        System.Text.StringBuilder line = new();
        string style = StyleOf(field.Start.Paragraph!);
        Stack<bool> codes = new();
        foreach (Node node in field.ResultNodes)
        {
            switch (node)
            {
                case FieldStart:
                    codes.Push(true);
                    break;
                case FieldSeparator when codes.Count > 0:
                    codes.Pop();
                    codes.Push(false);
                    break;
                case FieldEnd when codes.Count > 0:
                    codes.Pop();
                    break;
                case Run run when !codes.Contains(true):
                    string piece = run.Text;
                    if (run.Format.Bold == true)
                    {
                        piece = "*" + piece + "*";
                    }

                    if (run.Format.Italic == true)
                    {
                        piece = "_" + piece + "_";
                    }

                    line.Append(piece);
                    break;
                case Tab when !codes.Contains(true):
                    line.Append('→');
                    break;
                case Paragraph paragraph when !codes.Contains(true):
                    lines.Add(style + ": " + line);
                    line.Clear();
                    style = StyleOf(paragraph);
                    break;
            }
        }

        lines.Add(style + ": " + line);
        return string.Join('\n', lines);
    }

    /// <summary>A paragraph's text as shown, bold as *text*, italic as _text_, tabs as →, field codes left out.</summary>
    private static string Shown(Paragraph paragraph)
    {
        System.Text.StringBuilder line = new();
        Stack<bool> codes = new();
        foreach (Inline inline in paragraph.Descendants().OfType<Inline>())
        {
            switch (inline)
            {
                case FieldStart:
                    codes.Push(true);
                    break;
                case FieldSeparator when codes.Count > 0:
                    codes.Pop();
                    codes.Push(false);
                    break;
                case FieldEnd when codes.Count > 0:
                    codes.Pop();
                    break;
                case Run run when !codes.Contains(true):
                    line.Append(run.Format.Italic == true ? "_" : "").Append(run.Format.Bold == true ? "*" : "").Append(run.Text)
                        .Append(run.Format.Bold == true ? "*" : "").Append(run.Format.Italic == true ? "_" : "");
                    break;
                case Tab when !codes.Contains(true):
                    line.Append('→');
                    break;
            }
        }

        return line.ToString();
    }

    /// <summary>The paragraph's style as Word's UI names it: "Index 1", "Index Heading".</summary>
    private static string StyleOf(Paragraph paragraph)
    {
        string name = paragraph.Style?.Name ?? "";
        return name.StartsWith("index", StringComparison.Ordinal) ? System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name) : name;
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "files", "fields", name);
}
