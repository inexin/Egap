using System.Text.Json;

using Egap.Documents;
using Egap.Pdf;
using Egap.Presentations;

namespace Egap.Cli.Tests;

/// <summary><c>egap convert</c>, <c>render</c>, <c>info</c> and <c>text</c> on decks.</summary>
public sealed class PresentationCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    /// <summary>Three slides, the second hidden, the first with notes.</summary>
    private string Deck(string name = "talk.pptx")
    {
        Presentation deck = Presentation.Create();
        SlideMaster master = deck.SlideMasters[0];
        Slide first = deck.Slides.Add(master.GetLayout(SlideLayoutType.Title)!);
        first.SetPlaceholderText(PlaceholderType.CenteredTitle, "Opening");
        first.SetPlaceholderText(PlaceholderType.Subtitle, "A short talk");
        first.NotesText = "Greet the room";
        Slide second = deck.Slides.Add(master.GetLayout(SlideLayoutType.TitleAndContent)!);
        second.SetPlaceholderText(PlaceholderType.Title, "Backup");
        second.Hidden = true;
        Slide third = deck.Slides.Add(master.GetLayout(SlideLayoutType.TitleAndContent)!);
        third.SetPlaceholderText(PlaceholderType.Title, "Plan");
        third.SetPlaceholderText(PlaceholderType.Content, "Build\rShip");
        deck.Save(_tool.PathOf(name));
        return name;
    }

    [Fact]
    public void InfoListsSlidesLayoutsHiddenSlidesAndFonts()
    {
        ToolRun run = _tool.Run("info", Deck());
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Contains("talk.pptx: PPTX deck, 3 slides, 1 hidden (2), 13.33 x 7.5 in (Widescreen)", run.Text, StringComparison.Ordinal);
        Assert.Contains("Title and Content: 2 slides", run.Text, StringComparison.Ordinal);
        Assert.Contains("Fonts: ", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void APowerPoint97DeckReadsLikeAnyOther()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Oracle", "ppt", "d-text.ppt"), _tool.PathOf("old.ppt"));
        ToolRun info = _tool.Run("info", "old.ppt");
        Assert.Equal(ExitCodes.Success, info.Code);
        Assert.Contains("old.ppt: PPT deck, 7 slides, 13.33 x 7.5 in", info.Text, StringComparison.Ordinal);

        ToolRun text = _tool.Run("text", "old.ppt", "--pages", "3");
        Assert.Equal(ExitCodes.Success, text.Code);
        Assert.Equal("Next steps\nPlan the launch\nTrain the team\nShip the product\n", text.Text);

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "old.ppt", "-o", "old.pdf").Code);
        using PdfDocument pdf = PdfDocument.Open(_tool.PathOf("old.pdf"));
        Assert.Equal(7, pdf.Pages.Count);

        // The deck written as PPTX, ODP, OTP or FODP by the output's extension, with every slide.
        foreach (string target in (string[])["new.pptx", "new.odp", "new.otp", "new.fodp"])
        {
            Assert.Equal(ExitCodes.Success, _tool.Run("convert", "old.ppt", "-o", target).Code);
            Presentation written = Presentation.Load(_tool.PathOf(target));
            Assert.Equal(7, written.Slides.Count);
            Assert.Equal(Path.GetExtension(target)[1..], written.Format.ToString().ToLowerInvariant());
        }

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "old.ppt", "-o", "locked.pptx", "--save-password", "secret").Code);
        Assert.Equal(7, Presentation.Load(_tool.PathOf("locked.pptx"), new PresentationLoadOptions { Password = "secret" }).Slides.Count);
        File.WriteAllText(_tool.PathOf("note.md"), "# Note\n");
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "note.md", "-o", "note.pptx").Code);
    }

    [Fact]
    public void InfoJsonMatchesItsSchema()
    {
        ToolRun run = _tool.Run("info", Deck(), "--json");
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Empty(Schema.Check("egap-info-1.json", run.Text));
        using JsonDocument json = JsonDocument.Parse(run.Text);
        JsonElement deck = json.RootElement.GetProperty("files")[0];
        Assert.Equal(3, deck.GetProperty("slides").GetInt32());
        Assert.Equal(2, deck.GetProperty("hiddenSlides")[0].GetInt32());
        Assert.Equal(960, deck.GetProperty("slideSize")[0].GetDouble());
    }

    [Fact]
    public void TextGivesEachShownSlideWithNotesWhenAsked()
    {
        string file = Deck();
        ToolRun run = _tool.Run("text", file);
        Assert.Equal(ExitCodes.Success, run.Code);
        Assert.Equal("Opening\nA short talk\n\fPlan\nBuild\nShip\n", run.Text);

        ToolRun notes = _tool.Run("text", file, "--notes", "--hidden", "--pages", "1-2");
        Assert.Equal("Opening\nA short talk\nNotes\nGreet the room\n\fBackup\n", notes.Text);
    }

    [Fact]
    public void ConvertWritesADocumentWithASectionPerSlide()
    {
        string file = Deck();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", file, "-o", "talk.docx").Code);
        Document document = Document.Load(_tool.PathOf("talk.docx"));
        Assert.Equal(2, document.Sections.Count);

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", file, "-o", "talk.md", "--no-notes", "--slides", "1").Code);
        string markdown = File.ReadAllText(_tool.PathOf("talk.md"));
        Assert.Contains("# Opening", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Greet", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Plan", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void ConvertWritesThePdfOfTheChosenSlidesOrTheirHandouts()
    {
        string file = Deck();
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", file, "-o", "talk.pdf").Code);
        using (PdfDocument pdf = PdfDocument.Open(_tool.PathOf("talk.pdf")))
        {
            Assert.Equal(2, pdf.Pages.Count);
        }

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", file, "-o", "all.pdf", "--hidden").Code);
        using (PdfDocument pdf = PdfDocument.Open(_tool.PathOf("all.pdf")))
        {
            Assert.Equal(3, pdf.Pages.Count);
        }

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", file, "-o", "handouts.pdf", "--print", "handouts", "--handout-slides", "1").Code);
        using (PdfDocument pdf = PdfDocument.Open(_tool.PathOf("handouts.pdf")))
        {
            Assert.Equal(2, pdf.Pages.Count);
        }

        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", file, "-o", "x.pdf", "--handout-slides", "5").Code);
    }

    [Fact]
    public void ConvertAndRenderWriteAFilePerSlide()
    {
        string file = Deck();
        ToolRun images = _tool.Run("convert", file, "-o", "out/", "--to", "png", "--dpi", "24");
        Assert.Equal(ExitCodes.Success, images.Code);
        Assert.True(File.Exists(_tool.PathOf("out/talk-1.png")));
        Assert.True(File.Exists(_tool.PathOf("out/talk-3.png")));
        Assert.False(File.Exists(_tool.PathOf("out/talk-2.png")));

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", file, "-o", "svg/", "--to", "svg", "--slides", "3").Code);
        Assert.StartsWith("<svg", File.ReadAllText(_tool.PathOf("svg/talk-3.svg")).TrimStart().Split('\n').First(l => l.Contains("<svg", StringComparison.Ordinal)).TrimStart(), StringComparison.Ordinal);

        Assert.Equal(ExitCodes.Success, _tool.Run("render", file, "-o", "slides/{name}-{page}.jpg", "--fit", "320", "--pages", "1").Code);
        Assert.True(File.Exists(_tool.PathOf("slides/talk-1.jpg")));
        Assert.Equal(ExitCodes.Success, _tool.Run("render", file, "-o", "notes/", "--format", "png", "--print", "notes", "--dpi", "24").Code);
        Assert.True(File.Exists(_tool.PathOf("notes/talk-1.png")));
    }

    [Fact]
    public void DeckOptionsOnOtherFilesAreUsageErrors()
    {
        File.WriteAllText(_tool.PathOf("note.md"), "# Hi\n");
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "note.md", "-o", "note.docx", "--slides", "1").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "note.md", "-o", "note.svg").Code);
        Assert.Equal(ExitCodes.Usage, _tool.Run("text", Deck(), "--json").Code);
    }

    [Fact]
    public void ConvertMakesADeckOfAPdfsPages()
    {
        _tool.Write("in.html", """
            <h1>Quarterly report</h1>
            <p>Sales rose in every region.</p>
            <p style="page-break-before: always">Second page</p>
            """u8.ToArray());
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "in.html", "-o", "in.pdf").Code);

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "in.pdf", "-o", "out.pptx").Code);
        Presentation deck = Presentation.Load(_tool.PathOf("out.pptx"));
        Assert.Equal(2, deck.Slides.Count);
        Assert.Contains("Quarterly report", deck.Slides[0].Shapes.OfType<AutoShape>().Select(s => s.TextBody?.Text ?? ""));

        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "in.pdf", "-o", "second.pptx", "--pages", "2").Code);
        Assert.Single(Presentation.Load(_tool.PathOf("second.pptx")).Slides);
        Assert.Equal(ExitCodes.Usage, _tool.Run("convert", "in.html", "-o", "page.pptx", "--pages", "1").Code);

        // The OpenDocument decks too.
        Assert.Equal(ExitCodes.Success, _tool.Run("convert", "in.pdf", "-o", "out.odp").Code);
        Presentation odp = Presentation.Load(_tool.PathOf("out.odp"));
        Assert.Equal(2, odp.Slides.Count);
        Assert.Contains(odp.Slides[0].Shapes.OfType<AutoShape>(), s => (s.TextBody?.Text ?? "").Contains("Quarterly report", StringComparison.Ordinal));
    }
}
