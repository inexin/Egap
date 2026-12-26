using Egami;
using Egami.Pixels;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>What the pages draw for floating objects, borders, shading, rotated shapes, boxed groups and change bars.</summary>
public sealed class PageDrawingDetailTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static readonly ImageData Pixel = new(new byte[] { 1 }, "image/png");

    private static readonly Rgba8 Red = new(255, 0, 0, 255);

    private static bool IsRed(Raster<Rgba8> page, double x, double y)
    {
        Rgba8 pixel = page.GetPixel((int)x, (int)y);
        return pixel is { R: > 180, G: < 90, B: < 90 };
    }

    private static Picture Floating(Document document, Paragraph paragraph, FloatingPlacement placement)
    {
        Picture picture = paragraph.Inlines.Add(new Picture(document, Pixel, 40, 40));
        picture.Floating = placement;
        return picture;
    }

    [Fact]
    public void FloatingObjectsAreDrawnInTheirStackingOrder()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("x");
        Picture above = Floating(document, paragraph, new FloatingPlacement { Wrap = WrapMode.InFrontOfText, ZOrder = 2 });
        Picture below = Floating(document, paragraph, new FloatingPlacement { Wrap = WrapMode.InFrontOfText, ZOrder = 1 });

        Assert.Equal([below, above], document.Layout(Isolated).Pages[0].Boxes.OfType<ObjectBox>().Select(b => (Picture)b.Node!));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AnObjectAlignedInsideIsAtTheGutterSide(int page)
    {
        Document document = new();
        Section section = document.AddSection();
        section.Body.AddParagraph("first");
        Paragraph second = section.Body.AddParagraph("second");
        second.Format.PageBreakBefore = true;
        FloatingPlacement inside = new() { HorizontalAnchor = HorizontalAnchor.Margin, HorizontalAlignment = FloatingAlignment.Inside, Wrap = WrapMode.InFrontOfText };
        Picture picture = Floating(document, page == 1 ? (Paragraph)section.Body.Blocks[0] : second, inside);

        LayoutRect bounds = document.Layout(Isolated).FindBoxes(picture).Single().Box.Bounds;

        Assert.Equal(page == 1 ? 72 : 612 - 72 - 40, bounds.X, 0.01);
    }

    [Fact]
    public void CellBordersTakeTheThemesColours()
    {
        Document document = new();
        document.Theme.Colors[ThemeColor.Accent1] = Red;
        Table table = document.AddSection().Body.AddTable(1, 1);
        table.Format.BorderLeft = new Border(BorderStyle.Single, 6, DocumentColor.FromTheme(ThemeColor.Accent1));

        DocumentLayout layout = document.Layout(Isolated);
        using Raster<Rgba8> page = layout.Pages[0].Render(72);
        LayoutRect cell = layout.FindBoxes(table.Rows[0].Cells[0]).Single().Box.Bounds;

        Assert.True(IsRed(page, cell.X, cell.Y + (cell.Height / 2)));
    }

    [Fact]
    public void ShadingStartsWhereAHangingFirstLineDoes()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("");
        paragraph.Format.LeftIndent = 36;
        paragraph.Format.FirstLineIndent = -18;
        paragraph.Format.Shading = Shading.Solid(DocumentColor.FromRgb(Red));

        DocumentLayout layout = document.Layout(Isolated);
        using Raster<Rgba8> page = layout.Pages[0].Render(72);
        double middle = layout.FindBoxes(paragraph).Select(b => b.Box).OfType<ParagraphBox>().Single().Bounds.Y + 3;

        Assert.True(IsRed(page, 72 + 27, middle));
        Assert.False(IsRed(page, 72 + 9, middle));
    }

    [Fact]
    public void ShadingFollowsMirroredIndents()
    {
        Document document = new();
        Section section = document.AddSection();
        section.Body.AddParagraph("first");
        Paragraph paragraph = section.Body.AddParagraph("");
        paragraph.Format.PageBreakBefore = true;
        paragraph.Format.MirrorIndents = true;
        paragraph.Format.LeftIndent = 0;
        paragraph.Format.RightIndent = 72;
        paragraph.Format.Shading = Shading.Solid(DocumentColor.FromRgb(Red));

        DocumentLayout layout = document.Layout(Isolated);
        using Raster<Rgba8> page = layout.Pages[1].Render(72);
        double middle = layout.FindBoxes(paragraph).Select(b => b.Box).OfType<ParagraphBox>().Single().Bounds.Y + 3;

        Assert.False(IsRed(page, 72 + 36, middle));
        Assert.True(IsRed(page, 612 - 72 - 36, middle));
    }

    [Fact]
    public void ARotatedShapeIsDrawnRotated()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("");
        Shape shape = paragraph.Inlines.Add(new Shape(document, ShapeKind.Rectangle, 100, 10));
        shape.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Page, VerticalAnchor = VerticalAnchor.Page, HorizontalOffset = 200, VerticalOffset = 300, Wrap = WrapMode.InFrontOfText };
        shape.Fill = DocumentColor.FromRgb(Red);
        shape.Rotation = 90;

        using Raster<Rgba8> page = document.Layout(Isolated).Pages[0].Render(72);

        Assert.True(IsRed(page, 250, 340));
        Assert.False(IsRed(page, 210, 305));
    }

    [Fact]
    public void ABoxedGroupsPartStandsInTheColumnItContinuesIn()
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.ColumnCount = 2;
        ContentControl group = new(document) { Box = BoxStyle.Padded(3) };
        section.Body.Blocks.Add(group);
        for (int i = 0; i < 50; i++)
        {
            group.AddParagraph("line");
        }

        DocumentLayout layout = document.Layout(Isolated);
        LayoutRect[] parts = [.. layout.FindBoxes(group).Select(b => b.Box.Bounds)];
        double[] columns = [.. layout.Pages[0].Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Body).Select(a => a.Bounds.X)];

        Assert.Equal(2, parts.Length);
        Assert.Equal(columns, parts.Select(p => p.X));
    }

    [Theory]
    [InlineData("inside", true)]
    [InlineData("outside", false)]
    [InlineData("alternate", false)]
    public void AChangeBarStandsOnTheSideItsPlacementNames(string placement, bool left)
    {
        Document document = XslFoFormat.Parse($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="250pt" page-height="250pt" margin="20pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">
                <fo:block><fo:change-bar-begin change-bar-class="a" change-bar-style="solid" change-bar-color="red" change-bar-width="3pt" change-bar-offset="8pt" change-bar-placement="{placement}"/>One<fo:change-bar-end change-bar-class="a"/></fo:block>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """, out _);

        DocumentLayout layout = document.Layout(Isolated);
        using Raster<Rgba8> page = layout.Pages[0].Render(72);
        double middle = layout.Pages[0].BodyLines.First().Bounds.Y + 5;

        Assert.Equal(left, IsRed(page, 12, middle));
        Assert.Equal(!left, IsRed(page, 250 - 12, middle));
    }

    [Theory]
    [InlineData("alternate")]
    public void AlternateChangeBarsStandOutsideEachOfTwoColumns(string placement)
    {
        Document document = XslFoFormat.Parse($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="250pt" page-height="250pt" margin="20pt"><fo:region-body column-count="2" column-gap="30pt"/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">
                <fo:block><fo:change-bar-begin change-bar-class="a" change-bar-style="solid" change-bar-color="red" change-bar-width="3pt" change-bar-offset="8pt" change-bar-placement="{placement}"/>One</fo:block>
                <fo:block break-before="column">Two<fo:change-bar-end change-bar-class="a"/></fo:block>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """, out _);

        DocumentLayout layout = document.Layout(Isolated);
        using Raster<Rgba8> page = layout.Pages[0].Render(72);
        double middle = layout.Pages[0].BodyLines.First().Bounds.Y + 5;

        Assert.True(IsRed(page, 12, middle));
        Assert.True(IsRed(page, 250 - 12, middle));
    }
}
