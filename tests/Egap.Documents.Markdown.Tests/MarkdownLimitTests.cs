using System.Diagnostics;

using Egap.Documents.Pdf;

namespace Egap.Documents.Markdown.Tests;

/// <summary>Bounds on what a file makes the reader and writer do, and lists, headings, breaks and code they keep.</summary>
public sealed class MarkdownLimitTests
{
    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static TimeSpan Time(Action action)
    {
        Stopwatch watch = Stopwatch.StartNew();
        action();
        return watch.Elapsed;
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AutolinkWithManyParenthesesEndsInLinearTime() =>
        Assert.True(Time(() => MarkdownFormat.Parse("www.example.com/" + new string(')', 400_000))) < TimeSpan.FromSeconds(5));

    [Fact]
    [Trait("Category", "Timing")]
    public void TextWithManyAmpersandsIsEscapedInLinearTime()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph(Repeat("&a", 1_000_000));
        Assert.True(Time(() => MarkdownFormat.ToMarkdown(document)) < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void LinkThatNamesNoFileIsLeftAsItIs()
    {
        string folder = Directory.CreateTempSubdirectory("egap-md-links-").FullName;
        try
        {
            using Egap.Pdf.PdfDocument pdf = PdfConvert.FromMarkdown("![alt](x%00.png) text", new PdfConvertOptions { BaseDirectory = folder });
            Assert.Single(pdf.Pages);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("- a\n  - x\n- b\n  1. one\n  2. two\n", "one", "1.")]
    [InlineData("- a\n  - x\n- b\n  1. one\n  2. two\n", "two", "2.")]
    [InlineData("1. a\n   1. x\n2. b\n\n   3. y\n", "y", "3.")]
    [InlineData("1. a\n\n   1. x\n\n   text\n\n   1. y\n", "y", "1.")]
    [InlineData("1. a\n   1. x\n2. b\n   1) y\n", "y", "1)")]
    public void NestedListsKeepTheirKindAndNumbers(string markdown, string item, string label)
    {
        Document document = MarkdownFormat.Parse(markdown);
        Paragraph paragraph = document.Descendants().OfType<Paragraph>().Single(p => p.GetText() == item);
        Assert.Equal(label, paragraph.ListLabel?.Text);
    }

    [Fact]
    public void DeeplyNestedEmphasisAndAltTextDoNotRecurse() => ChildProcess.Run(typeof(MarkdownLimitTests), nameof(DeeplyNestedEmphasisAndAltTextDoNotRecurse), () =>
    {
        const int Depth = 5_000;
        string emphasis = Repeat("*a ", Depth) + "x" + Repeat(" a*", Depth);
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                Assert.Contains("x", MarkdownFormat.Parse(emphasis).GetText(), StringComparison.Ordinal);
                Picture picture = MarkdownFormat.Parse("![" + emphasis + "](a.png)").Descendants().OfType<Picture>().Single();
                Assert.Contains("x", picture.Description, StringComparison.Ordinal);
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    });

    [Fact]
    public void ManyReferencesToALongNoteDoNotCopyItEachTime()
    {
        Document document = MarkdownFormat.Parse(Repeat("[^1] ", 300) + "\n\n[^1]: " + Repeat("*a*b", 1000));
        int notes = document.Descendants().OfType<Footnote>().Count();
        Assert.InRange(notes, 1, 60);
        Assert.Equal(300, notes + document.Descendants().OfType<Run>().Count(r => r.Text == "1" && r.Format.VerticalPosition == VerticalTextPosition.Superscript));

        // A note referred to a few times is in each place.
        Assert.Equal(3, MarkdownFormat.Parse("a[^1] b[^1] c[^1]\n\n[^1]: note").Descendants().OfType<Footnote>().Count());
    }

    [Theory]
    [InlineData("<div>", "</div>")]
    [InlineData("a <span title=\"", "\">b</span>")]
    [InlineData("![", "](x.png)")]
    [InlineData("```", "\n    code\n    ```")]
    public void ManyReferencesToANoteOfMuchMarkupDoNotCopyItEachTime(string start, string end)
    {
        Document document = MarkdownFormat.Parse(Repeat("[^1] ", 100) + "\n\n[^1]: x\n\n    " + start + new string('a', 200_000) + end);

        Assert.InRange(document.Descendants().OfType<Footnote>().Count(), 1, 40);
    }

    [Fact]
    public void ALongChainOfNotesReferringToNotesIsRead() => ChildProcess.Run(typeof(MarkdownLimitTests), nameof(ALongChainOfNotesReferringToNotesIsRead), () =>
    {
        const int Count = 50_000;
        string markdown = "x[^0]\n\n" + string.Concat(Enumerable.Range(0, Count).Select(i => $"[^{i}]: [^{i + 1}]\n")) + $"[^{Count}]: end";

        Assert.Equal(Count + 1, MarkdownFormat.Parse(markdown).Descendants().OfType<Footnote>().Count());
    });

    [Fact]
    public void NotesOnlyNotesReferToAreNumberedAsTheNotesSay()
    {
        Document document = MarkdownFormat.Parse("a[^1] b[^2] c\n\n[^1]: one, see [^3]\n[^2]: two\n[^3]: three");

        Assert.Equal(["one, see 3", "two", "three"], document.Descendants().OfType<Footnote>().Select(f => f.GetText().Trim('\u0002', ' ', '\r')));
        Assert.Equal("a\u0002 b\u0002\u0002 c", document.Sections[0].Body.Paragraphs.First().GetText());
    }

    [Fact]
    public void ANoteReferredToByAnEarlierNoteKeepsItsNumberWithDefinitionsBetweenParagraphs()
    {
        Document document = MarkdownFormat.Parse("One[^a].\n\n[^a]: See [^c].\n[^c]: C text\n\nTwo[^b].\n\n[^b]: B text");

        Assert.Equal(["See 2.", "C text", "B text"], document.Descendants().OfType<Footnote>().Select(f => f.GetText().Trim('\u0002', ' ', '\r')));
        Assert.Equal(["One\u0002.", "Two\u0002\u0002."], document.Sections[0].Body.Paragraphs.Select(p => p.GetText().TrimEnd('\r')));
    }

    [Fact]
    public void NumberedHeadingsAreHeadings()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        List list = document.Lists.AddNumbered();
        Paragraph first = body.AddParagraph("Introduction");
        first.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        first.SetList(list);
        Paragraph second = body.AddParagraph("Scope");
        second.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading2);
        second.SetList(list, 1);

        string markdown = MarkdownFormat.ToMarkdown(document);
        Assert.Contains("# " + first.ListLabel!.Text.Replace(".", "", StringComparison.Ordinal), markdown, StringComparison.Ordinal);
        Assert.StartsWith("# ", markdown, StringComparison.Ordinal);
        Assert.Contains("\n## ", markdown, StringComparison.Ordinal);
        Assert.Contains(" Scope", markdown, StringComparison.Ordinal);
    }

    private static Document Paragraphs(Action<Paragraph> fill)
    {
        Document document = new();
        fill(document.AddSection().Body.AddParagraph());
        return document;
    }

    [Fact]
    public void LineBreakInATableCellIsABreakTag()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(1, 1);
        Paragraph paragraph = table.Rows[0].Cells[0].Paragraphs.First();
        paragraph.AddRun("Street 1");
        paragraph.AddBreak();
        paragraph.AddRun("Oslo");
        Assert.Contains("Street 1<br>Oslo", MarkdownFormat.ToMarkdown(document), StringComparison.Ordinal);
    }

    [Fact]
    public void EmphasisClosesBeforeALineBreakItDoesNotContinuePast()
    {
        Document ends = Paragraphs(p =>
        {
            p.AddRun("Name").Format.Bold = true;
            p.AddBreak();
            p.AddRun("text");
        });
        Assert.Equal("**Name**\\\ntext\n", MarkdownFormat.ToMarkdown(ends));

        Document continues = Paragraphs(p =>
        {
            p.AddRun("Name").Format.Bold = true;
            p.AddBreak();
            p.AddRun("more").Format.Bold = true;
        });
        Assert.Equal("**Name\\\nmore**\n", MarkdownFormat.ToMarkdown(continues));
    }

    [Fact]
    public void NeighbouringCodeRunsAreOneSpan()
    {
        Document document = Paragraphs(p =>
        {
            p.AddRun("Console").Format.FontName = "Consolas";
            p.AddRun(".").Format.FontName = "Consolas";
            p.AddRun("WriteLine ").Format.FontName = "Courier New";
            p.AddRun("(x)").Format.FontName = "Consolas";
            p.AddRun(" then");
        });
        Assert.Equal("`Console.WriteLine (x)` then\n", MarkdownFormat.ToMarkdown(document));
    }
}
