using System.Diagnostics;
using System.Text;

namespace Egap.Documents.Tests;

/// <summary>Bringing styles and lists into another document, and built-in styles whose ids are taken.</summary>
public class StyleImportTests
{
    private const string ChildVariable = "EGAP_TEST_STYLE_CHILD";

    [Fact]
    public void AStyleThatNumbersWithItsOwnLinkedListImports()
    {
        // Runs apart: an import that goes round for ever ends the process.
        RunsInAChild(nameof(ImportLinkedListStyle));
    }

    [Fact]
    public void ALongBasedOnChainImports()
    {
        RunsInAChild(nameof(ImportLongChain));
    }

    [Fact]
    public void ImportLinkedListStyle()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable(ChildVariable) == "1", "Run by AStyleThatNumbersWithItsOwnLinkedListImports.");
        OnASmallStack(() =>
        {
            Document source = new();
            Body body = source.AddSection().Body;
            ParagraphStyle heading = source.Styles.AddParagraphStyle("Numbered", "Numbered");
            List list = source.Lists.AddNumbered();
            heading.ParagraphFormat.List = list;
            list.Definition.Levels[0].LinkedStyle = heading;
            Paragraph paragraph = body.AddParagraph("x");
            paragraph.Style = heading;

            Document target = new();
            Paragraph copy = target.Import(paragraph);
            target.AddSection().Body.Blocks.Add(copy);

            ParagraphStyle style = (ParagraphStyle)target.Styles["Numbered"]!;
            Assert.Same(style, copy.Style);
            List copied = style.ParagraphFormat.List!;
            Assert.Same(style, copied.Definition.Levels[0].LinkedStyle);
            Assert.Single(target.Lists);
            Assert.Single(target.Lists.Definitions);
        });
    }

    [Fact]
    public void ImportLongChain()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable(ChildVariable) == "1", "Run by ALongBasedOnChainImports.");
        OnASmallStack(() =>
        {
            Document source = new();
            ParagraphStyle style = source.Styles.AddParagraphStyle("s0");
            for (int i = 1; i < 3000; i++)
            {
                ParagraphStyle next = source.Styles.AddParagraphStyle("s" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                next.BasedOn = style;
                next.Next = style;
                style = next;
            }

            Paragraph paragraph = source.AddSection().Body.AddParagraph("x");
            paragraph.Style = style;

            Document target = new();
            target.Import(paragraph);

            Assert.Equal("s2998", target.Styles["s2999"]!.BasedOn!.Id);
            Assert.Equal("s0", target.Styles["s1"]!.BasedOn!.Id);
        });
    }

    [Theory]
    [InlineData(BuiltInStyle.Toc1)]
    [InlineData(BuiltInStyle.Heading1)]
    [InlineData(BuiltInStyle.Hyperlink)]
    public void ABuiltInWhoseIdIsAnotherKindOfStyleGetsAnotherId(BuiltInStyle builtIn)
    {
        Document document = new();
        Document fresh = new();
        Style expected = fresh.Styles.AddBuiltIn(builtIn);
        Style other = expected.Type == StyleType.Paragraph ? document.Styles.AddCharacterStyle(expected.Id) : document.Styles.AddParagraphStyle(expected.Id);

        Style added = document.Styles.AddBuiltIn(builtIn);

        Assert.NotSame(other, added);
        Assert.Equal(expected.Type, added.Type);
        Assert.Equal(expected.Id + "1", added.Id);
        Assert.Same(added, document.Styles.AddBuiltIn(builtIn));
    }

    [Fact]
    public void ATableOfContentsAndAHyperlinkUseTheirOwnKindOfStyle()
    {
        Document document = new();
        document.Styles.AddCharacterStyle("TOC1");
        document.Styles.AddParagraphStyle("Hyperlink");
        DocumentBuilder builder = new(document);
        builder.InsertTableOfContents();
        builder.InsertParagraph();
        builder.ParagraphFormat.OutlineLevel = 0;
        builder.Write("Title");
        builder.InsertParagraph();
        builder.InsertHyperlink("link", "https://example.com/");

        document.UpdateFields();

        Assert.Contains(document.Descendants<Paragraph>(), p => p.Style?.Id == "TOC11");
    }

    private static void OnASmallStack(Action action)
    {
        Exception? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static void RunsInAChild(string test)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { "exec", typeof(StyleImportTests).Assembly.Location, "-method", $"{typeof(StyleImportTests).FullName}.{test}" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment[ChildVariable] = "1";
        using Process child = Process.Start(start)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> errors = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!child.WaitForExit(60_000))
        {
            child.Kill(entireProcessTree: true);
            Assert.Fail("The child process did not finish.");
        }

        string said = output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult();
        Assert.True(child.ExitCode == 0, said.Length > 2000 ? said[..2000] : said);
        Assert.Contains("Total: 1", said, StringComparison.Ordinal);
    }
}
