using System.Collections.Concurrent;
using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Layout;

using Egap.Documents.Charts;
using Egap.Documents.Layout;

using ConversionWarningKind = Egap.Documents.ConversionWarningKind;

namespace Egap.Spreadsheets.Printing;

/// <summary>What the pages of one print load once and share.</summary>
internal sealed class PrintCache
{
    /// <summary>
    /// The pictures read, by their bytes: a PDF stores a picture once however many pages and drawings show it. Null for one
    /// that cannot be read.
    /// </summary>
    public ConcurrentDictionary<byte[], EncodedImage?> Images { get; } = new(new Bytes());

    private sealed class Bytes : IEqualityComparer<byte[]>
    {
        public bool Equals(byte[]? x, byte[]? y) => ReferenceEquals(x, y) || (x is not null && y is not null && x.AsSpan().SequenceEqual(y));

        // The length and the start and end tell pictures apart well enough; equal hashes compare in full.
        public int GetHashCode(byte[] data)
        {
            HashCode hash = new();
            hash.Add(data.Length);
            hash.AddBytes(data.AsSpan(0, Math.Min(64, data.Length)));
            hash.AddBytes(data.AsSpan(Math.Max(0, data.Length - 64)));
            return hash.ToHashCode();
        }
    }
}

/// <summary>Pictures, charts, slicers and the text of shapes.</summary>
internal sealed partial class SheetPageRenderer
{
    private void DrawPictures()
    {
        foreach (SheetDrawing drawing in sheet.Drawings)
        {
            if (!DrawingParts.Prints(drawing))
            {
                continue;
            }

            (double x, double y, double width, double height) = grid.Bounds(drawing);
            if (width <= 0 || height <= 0)
            {
                continue;
            }

            XElement? content = drawing.Kind is SheetDrawingKind.Picture or SheetDrawingKind.Shape ? DrawingParts.Object(drawing) : null;
            (double degrees, bool flipHorizontal, bool flipVertical) = DrawingParts.Turn(content);
            double centreX = x + (width / 2), centreY = y + (height / 2);
            // Turned nearer a quarter than a half turn, the anchor is the box as turned.
            if (degrees is >= 45 and < 135 or >= 225 and < 315)
            {
                (width, height) = (height, width);
            }

            if (drawing.Kind == SheetDrawingKind.Shape)
            {
                // Text is never mirrored; flipped top to bottom it stands on its head.
                degrees += flipVertical ? 180 : 0;
                flipHorizontal = flipVertical = false;
            }

            (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
            double turnedWidth = degrees == 0 ? width : (width * Math.Abs(cos)) + (height * Math.Abs(sin));
            double turnedHeight = degrees == 0 ? height : (width * Math.Abs(sin)) + (height * Math.Abs(cos));
            x = centreX - (turnedWidth / 2);
            y = centreY - (turnedHeight / 2);
            Action<RectF>? paint = null;
            bool looked = false;
            foreach (Segment row in rows)
            {
                foreach (Segment column in columns)
                {
                    double left = column.Start - column.Skip + x - grid.Columns(0, column.First - 1);
                    double top = row.Start + y - grid.Rows(0, row.First - 1);
                    if (left >= column.Start + column.Size || left + turnedWidth <= column.Start || top >= row.Start + row.Size || top + turnedHeight <= row.Start)
                    {
                        continue;
                    }

                    if (!looked)
                    {
                        looked = true;
                        paint = Painter(drawing, content);
                    }

                    if (paint is null)
                    {
                        // This drawing cannot print; the ones after it still do.
                        break;
                    }

                    canvas.Save();
                    canvas.ClipRect(Rect(column.Start, row.Start, column.Size, row.Size));
                    Begin(t => t.BeginFigure(page, drawing));
                    canvas.Save();
                    try
                    {
                        if (degrees == 0 && !flipHorizontal && !flipVertical)
                        {
                            paint(Rect(left, top, width, height));
                        }
                        else
                        {
                            canvas.Translate((float)(left + (turnedWidth / 2)), (float)(top + (turnedHeight / 2)));
                            canvas.Rotate((float)degrees);
                            canvas.Scale(flipHorizontal ? -1 : 1, flipVertical ? -1 : 1);
                            paint(Rect(-width / 2, -height / 2, width, height));
                        }
                    }
                    finally
                    {
                        canvas.Restore();
                        End();
                        canvas.Restore();
                    }
                }
            }
        }
    }

    /// <summary>What draws the drawing into a box, or null when it cannot print; what is left out is reported.</summary>
    private Action<RectF>? Painter(SheetDrawing drawing, XElement? content)
    {
        switch (drawing.Kind)
        {
            case SheetDrawingKind.Slicer when drawing.Slicer is { } slicer:
                return box => DrawSlicer(slicer, box.X, box.Y, box.Width, box.Height);
            case SheetDrawingKind.Chart when drawing.Chart is { } chart:
                return box => ChartPrinting.Draw(chart, book, canvas, box, colors, fonts);
            case SheetDrawingKind.Picture:
                return PicturePainter(drawing, content);
            case SheetDrawingKind.Shape when DrawingParts.Text(drawing) is { } text:
                Report(drawing, ConversionWarningKind.DrawingDropped, "a shape or text box prints as its text only");
                return box => DrawShapeText(text, box);
            default:
                Report(drawing, ConversionWarningKind.DrawingDropped, "a shape without text, a group or another drawing is left out of the print");
                return null;
        }
    }

    private Action<RectF>? PicturePainter(SheetDrawing drawing, XElement? content)
    {
        if (drawing.ImageData is not { } data)
        {
            LeftOut();
            return null;
        }

        (double l, double t, double r, double b) = DrawingParts.Crop(content);
        double across = 1 - l - r, down = 1 - t - b;
        if (across < 0.001 || down < 0.001)
        {
            return null;
        }

        Action<RectF> draw;
        string type = drawing.ImageContentType ?? "";
        if (PictureDrawers.For(type) is { } drawer)
        {
            draw = box => drawer.Draw(data, type, canvas, box);
        }
        else if (page.Context.Cache.Images.GetOrAdd(data, Load) is { } image)
        {
            draw = box => canvas.DrawImage(image, box);
        }
        else
        {
            LeftOut();
            return null;
        }

        return box =>
        {
            RectF all = box;
            if (l != 0 || t != 0 || r != 0 || b != 0)
            {
                canvas.ClipRect(box);
                double width = box.Width / across, height = box.Height / down;
                all = Rect(box.X - (l * width), box.Y - (t * height), width, height);
            }

            try
            {
                draw(all);
            }
            catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
            {
                // Loading reads only the header: a picture whose pixels cannot be decoded is left out too.
                LeftOut();
            }
        };

        void LeftOut() => Report(drawing, ConversionWarningKind.PictureDropped, "a picture that cannot be read is left out of the print");

        static EncodedImage? Load(byte[] bytes)
        {
            try
            {
                return EncodedImage.Load(bytes);
            }
            catch (Exception e) when (PictureDrawers.IsDrawFailure(e))
            {
                return null;
            }
        }
    }

    private void Report(SheetDrawing drawing, ConversionWarningKind kind, string what) =>
        report?.Invoke(drawing, kind, $"Sheet \"{sheet.Name}\": {what}.");

    /// <summary>A shape's text in its box, in black; its outline and fill are not drawn.</summary>
    private void DrawShapeText(ShapeText text, RectF box)
    {
        double width = Math.Max(1, box.Width - text.Left - text.Right);
        List<TextLayout> layouts = new(text.Paragraphs.Count);
        double height = 0;
        CellFont normal = fonts.NormalFont;
        foreach (ShapeParagraph paragraph in text.Paragraphs)
        {
            RichTextBuilder builder = new();
            bool empty = true;
            foreach (ShapeRun run in paragraph.Runs)
            {
                if (run.Text.Length > 0)
                {
                    builder.Push(Style(run));
                    builder.Append(run.Text);
                    builder.Pop();
                    empty = false;
                }
            }

            if (empty)
            {
                // An empty paragraph still takes a line.
                builder.Push(Style(paragraph.Runs.Count > 0 ? paragraph.Runs[0] : default));
                builder.Append(" ");
                builder.Pop();
            }

            ParagraphStyle style = new()
            {
                DefaultStyle = fonts.TextStyle(normal, Black),
                Align = text.Wraps ? Align(paragraph.Alignment) : TextAlign.Left,
                Fallback = fonts.Fallback,
            };
            TextLayout layout = Paragraph.Create(builder.ToRichText(), style).Layout(text.Wraps ? (float)width : 1e6f);
            layouts.Add(layout);
            height += layout.Height;
        }

        double y = box.Y + text.Anchor switch
        {
            CellVerticalAlignment.Center => text.Top + ((box.Height - text.Top - text.Bottom - height) / 2),
            CellVerticalAlignment.Bottom => box.Height - text.Bottom - height,
            _ => text.Top,
        };
        for (int i = 0; i < layouts.Count; i++)
        {
            double x = box.X + text.Left;
            if (!text.Wraps)
            {
                double room = width - layouts[i].LongestLine;
                x += text.Paragraphs[i].Alignment switch
                {
                    CellHorizontalAlignment.Center => room / 2,
                    CellHorizontalAlignment.Right => room,
                    _ => 0,
                };
            }

            canvas.DrawTextLayout(layouts[i], new Vector2((float)x, (float)y));
            y += layouts[i].Height;
        }

        TextStyle Style(ShapeRun run) =>
            fonts.TextStyle(normal with { Size = run.Size ?? 11, Bold = run.Bold, Italic = run.Italic }, Black);
    }
}
