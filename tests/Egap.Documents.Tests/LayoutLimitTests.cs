using System.Buffers.Binary;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Layout stays bounded in time and memory, and skips what it cannot use.</summary>
public sealed class LayoutLimitTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    [Fact]
    public void AnEmbeddedFontPastTheSizeLimitIsSkipped()
    {
        Document document = new();
        document.EmbeddedFonts.Add(new EmbeddedFont("Big", false, false, Woff(declaredSize: 0xF000_0000)));
        document.AddSection().Body.AddParagraph("Text in a fallback font").Runs.First().Format.FontAscii = "Big";

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Single(layout.Pages);
    }

    [Theory]
    [InlineData(WrapMode.Square)]
    [InlineData(WrapMode.TopAndBottom)]
    public void AHeaderPictureOverTheWholeBodyLeavesTheTextOnItsPage(WrapMode wrap)
    {
        Document document = new();
        Section section = document.AddSection();
        Cover(section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary), wrap);
        section.Body.AddParagraph("Body text");

        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(2));
        DocumentLayout layout = document.Layout(Isolated, limit.Token);

        Assert.Single(layout.Pages);
        Assert.Equal("Body text", Assert.Single(layout.Pages[0].BodyLines).Text);

        // Text of several pages goes over it on each of them.
        for (int i = 0; i < 80; i++)
        {
            section.Body.AddParagraph("More " + i);
        }

        layout = document.Layout(Isolated, limit.Token);
        Assert.InRange(layout.Pages.Count, 2, 4);
        Assert.Equal(81, layout.Pages.Sum(p => p.BodyLines.Count()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void HeaderPicturesStackedOverTheWholeBodyLeaveTheTextOnItsPage(int columns)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.ColumnCount = columns;
        HeaderFooter header = section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary);
        Paragraph anchor = header.AddParagraph();
        Add(0, 612, 0, 400);
        Add(0, 612, 400, 392);
        section.Body.AddParagraph("Body text");

        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(2));
        DocumentLayout layout = document.Layout(Isolated, limit.Token);

        Assert.Single(layout.Pages);
        Assert.Equal("Body text", Assert.Single(layout.Pages[0].BodyLines).Text);

        void Add(double x, double width, double y, double height) => anchor.Inlines.Add(new Shape(document, ShapeKind.Rectangle, width, height)
        {
            Floating = new FloatingPlacement
            {
                HorizontalAnchor = HorizontalAnchor.Page,
                VerticalAnchor = VerticalAnchor.Page,
                HorizontalOffset = x,
                VerticalOffset = y,
                Wrap = WrapMode.TopAndBottom,
            },
        });
    }

    [Fact]
    public void AFirstPageHeaderPictureOverTheWholeBodyMovesTheTextToTheNextPage()
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.DifferentFirstPage = true;
        Cover(section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderFirst), WrapMode.Square);
        section.Body.AddParagraph("Body text");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(2, layout.Pages.Count);
        Assert.Single(layout.Pages[1].BodyLines);
    }

    /// <summary>Anchors a shape the size of the page to the header's page.</summary>
    private static void Cover(HeaderFooter header, WrapMode wrap)
    {
        header.AddParagraph().Inlines.Add(new Shape(header.Document, ShapeKind.Rectangle, 612, 792)
        {
            Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Page, VerticalAnchor = VerticalAnchor.Page, Wrap = wrap },
        });
    }

    /// <summary>A WOFF header and one table whose sizes declare <paramref name="declaredSize"/> bytes.</summary>
    private static byte[] Woff(uint declaredSize)
    {
        byte[] data = new byte[68];
        "wOFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 0x0001_0000);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)data.Length);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), declaredSize);
        "glyf"u8.CopyTo(data.AsSpan(44));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(48), 64);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(52), 4);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(56), declaredSize);
        return data;
    }
}
