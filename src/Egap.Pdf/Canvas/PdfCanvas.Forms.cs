using Egami;
using Egami.Drawing;
using Egami.Operations;

namespace Egap.Pdf;

/// <content>Form XObjects on the canvas: whole pages drawn inside a page (Phase 7 design Q8).</content>
public sealed partial class PdfCanvas
{
    /// <summary>
    /// Draws a form XObject, such as a page made with <see cref="PdfPage.ToFormXObject(PdfDocument)"/>, stretched to fill
    /// <paramref name="destination"/> in the canvas's space; the form is written once however often it is drawn.
    /// </summary>
    /// <param name="form">The form; it must belong to the canvas's document.</param>
    /// <param name="destination">Where it goes, its top left first as for images.</param>
    /// <param name="paint">Opacity and blend mode; null for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="form"/> is null.</exception>
    public void DrawForm(PdfFormXObject form, RectF destination, Paint? paint = null)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.Width <= 0 || form.Height <= 0 || destination.Width == 0 || destination.Height == 0)
        {
            return;
        }

        PdfName name = AddResource("XObject", form.Reference);
        GraphicsGroup g = OpenGroup();
        SetAlpha(g, paint?.Opacity ?? 1, paint?.BlendMode ?? BlendMode.SourceOver);

        // The form is y up from its bottom left; the canvas is y down.
        double sx = destination.Width / form.Width, sy = destination.Height / form.Height;
        content.Save().Transform(sx, 0, 0, -sy, destination.X, destination.Y + destination.Height).Draw(name).Restore();
    }

    /// <summary>
    /// Fills what the clip leaves with tiles of a form, as a tiling pattern: the first tile fills <paramref name="tile"/> in
    /// the canvas's space and the others repeat it, every other column or row mirrored when flipped. Each tile is drawn at
    /// <paramref name="opacity"/>; the form must be a transparency group for that to fade it as one.
    /// </summary>
    internal void DrawTiledForm(PdfFormXObject form, RectF tile, bool flipX, bool flipY, float opacity)
    {
        CloseGroup();
        PdfDictionary resources = new() { ["XObject"] = new PdfDictionary { ["Fm0"] = form.Reference } };
        double alpha = Math.Round(opacity, 4);
        if (alpha < 1)
        {
            resources["ExtGState"] = new PdfDictionary { ["GS0"] = new PdfDictionary { ["ca"] = new PdfReal(alpha), ["CA"] = new PdfReal(alpha) } };
        }

        double sx = tile.Width / form.Width, sy = tile.Height / form.Height;
        PdfContentWriter cells = new();
        for (int i = 0; i < (flipX ? 2 : 1); i++)
        {
            for (int j = 0; j < (flipY ? 2 : 1); j++)
            {
                // The form is y up; a mirrored cell flips about the edge it shares with the first.
                cells.Save();
                if (alpha < 1)
                {
                    cells.GraphicsState("GS0");
                }

                cells.Transform(
                    i == 1 ? -sx : sx, 0, 0, j == 1 ? sy : -sy,
                    i == 1 ? tile.X + (2 * tile.Width) : tile.X,
                    j == 1 ? tile.Y + tile.Height : tile.Y + tile.Height).Draw("Fm0").Restore();
            }
        }

        float width = (flipX ? 2 : 1) * tile.Width, height = (flipY ? 2 : 1) * tile.Height;
        PdfStream pattern = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Pattern"),
            ["PatternType"] = new PdfInteger(1),
            ["PaintType"] = new PdfInteger(1),
            // Spacing kept exactly, so that many small tiles do not drift.
            ["TilingType"] = new PdfInteger(2),
            ["BBox"] = new PdfArray { Real(tile.X), Real(tile.Y), Real(tile.X + width), Real(tile.Y + height) },
            ["XStep"] = Real(width),
            ["YStep"] = Real(height),
            ["Matrix"] = MatrixArray(Pdf(Matrix) * PatternBase),
            ["Resources"] = resources,
        });
        pattern.SetDecodedBytes(cells.ToArray());
        PdfName name = AddResource("Pattern", Page.Document.Objects.Add(pattern));
        RectF bounds = DeviceClipBounds;
        content.Save().ColorSpace("Pattern").Color([], name);
        content.Rectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height).Fill(false).Restore();
    }
}
