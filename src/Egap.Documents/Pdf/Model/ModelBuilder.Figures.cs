
using Egap.Pdf;


using Picture = Egap.Documents.Picture;

namespace Egap.Documents.Pdf;

internal sealed partial class ModelBuilder
{
    private readonly List<Inline> floats = [];

    /// <summary>
    /// Writes a figure as a picture (design Q7): a lone image drawn upright keeps its stored bytes when they are a JPEG and its
    /// pixels as a PNG otherwise; anything else (drawings, several images, text over them) is drawn from the page at the
    /// figure resolution. A figure text runs beside floats with square wrapping at its place on the page; others stand in
    /// their own paragraph, centred when centred in their column.
    /// </summary>
    private void WriteFigure(Body body, FigureDraft figure, PlacedItem placed)
    {
        if (!Placeable(figure.Box) || figure.Box.Width < 1 || figure.Box.Height < 1)
        {
            return;
        }

        ImageData image = Image(figure, placed.Page);
        Picture picture = new(document, image, Math.Round(figure.Box.Width, 2), Math.Round(figure.Box.Height, 2));
        if (figure.AltText is { Length: > 0 } alt)
        {
            picture.Description = Clean(alt);
        }

        lists.Break();
        if (FigureFinder.Wrapped(figure, [.. placed.Page.Content.Lines]))
        {
            picture.Floating = new FloatingPlacement
            {
                HorizontalAnchor = HorizontalAnchor.Page,
                HorizontalOffset = Math.Round(figure.Box.Left, 1),
                VerticalAnchor = VerticalAnchor.Paragraph,
                Wrap = WrapMode.Square,
            };
            floats.Add(picture);
            return;
        }

        Paragraph paragraph = new(document) { Style = styles.Normal.Style };
        paragraph.Format.FirstLineIndent = 0;
        paragraph.Format.LeftIndent = 0;
        double center = (figure.Box.Left + figure.Box.Right) / 2;
        Frame frame = placed.Frame;
        paragraph.Format.Alignment = Math.Abs(center - ((frame.Left + frame.Right) / 2)) < frame.Width * 0.05 ? ParagraphAlignment.Center
            : figure.Box.Left - frame.Left > frame.Width * 0.3 && frame.Right - figure.Box.Right < 6 ? ParagraphAlignment.Right
            : ParagraphAlignment.Left;
        if (paragraph.Format.Alignment == ParagraphAlignment.Left)
        {
            paragraph.Format.LeftIndent = StyleSheet.Indent(figure.Box.Left - frame.Left);
        }

        paragraph.Format.LineSpacing = 1;
        paragraph.Format.LineSpacingRule = LineSpacingRule.Multiple;
        paragraph.Inlines.Add(picture);
        body.Blocks.Add(paragraph);
        TakeFloats(paragraph);
        written.Add(new(placed.Page.Content.Index, figure.Box, paragraph));
        last = null;
        lastTable = null;
    }

    /// <summary>Anchors the floating figures waiting for a paragraph at the start of <paramref name="paragraph"/>.</summary>
    private void TakeFloats(Paragraph paragraph)
    {
        for (int i = floats.Count - 1; i >= 0; i--)
        {
            paragraph.Inlines.Insert(0, floats[i]);
        }

        floats.Clear();
    }

    /// <summary>The figure's picture: a lone upright image's own bytes or pixels, else the page drawn over the figure's area.</summary>
    private ImageData Image(FigureDraft figure, PageDraft page)
    {
        return ScenePictures.Of(pdf, figure, page, options.FigureResolution);
    }
}
