using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>A very small <see cref="DocumentSettings.DefaultTabStop"/> lays out as one of a point.</summary>
public class DefaultTabStopTests
{
    [Fact]
    public void ATinyDefaultTabStopDoesNotMakeAStopForEveryStep()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("a\tb");
        document.Settings.DefaultTabStop = 0.001;
        LayoutOptions options = new() { Fonts = new FontSettings { UseSystemFonts = false } };
        document.Layout(options);
        document.Sections[0].Body.Paragraphs.First().AddRun("c");

        long before = GC.GetAllocatedBytesForCurrentThread();
        document.Layout(options);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 20_000_000);
        Assert.Equal(0.001, document.Settings.DefaultTabStop);
    }

    [Fact]
    public void AnIndentFarBeforeTheMarginDoesNotMakeAStopForEveryStepOfTheWay()
    {
        Document document = new();
        document.Settings.DefaultTabStop = 1;
        LayoutOptions options = new() { Fonts = new FontSettings { UseSystemFonts = false } };
        document.AddSection().Body.AddParagraph("a\tb");
        document.Layout(options);
        document.Sections[0].Body.Paragraphs.First().Format.LeftIndent = -10_000_000;

        long before = GC.GetAllocatedBytesForCurrentThread();
        document.Layout(options);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 20_000_000);
    }
}
