using System.Buffers.Binary;
using System.Globalization;

using Egami;
using Egami.Drawing;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Metafiles;

namespace Egap.Documents.Rtf;

/// <summary>The inlines: runs, tabs and breaks, fields, bookmarks, notes, comments, pictures, shapes and kept islands.</summary>
internal sealed partial class RtfWriter
{
    /// <summary>The fields whose groups are open, innermost last.</summary>
    private readonly List<OpenField> openFields = [];

    /// <summary>The fields below this count belong to an enclosing story or cell and stay open.</summary>
    private int fieldFloor;

    /// <summary>Counts the paragraphs written, so a field knows whether it closes in the paragraph it opened in.</summary>
    private int paragraphSerial;

    /// <summary>A note's first paragraph starts with its automatic mark.</summary>
    private bool noteMarkPending;

    /// <summary>A field being written: the paragraph it opened in and whether its result has begun.</summary>
    private sealed class OpenField(int paragraph, Revision? revision)
    {
        public int Paragraph { get; } = paragraph;

        /// <summary>The field's tracked change, which a group of its own holds; null when it has none.</summary>
        public Revision? Revision { get; } = revision;

        /// <summary>The field is in a group of its own that holds its tracked change.</summary>
        public bool Tracked => Revision is not null;

        public bool Separated { get; set; }
    }

    private void WriteInlines(Paragraph paragraph)
    {
        List<(int Index, string Markup)>? kept = options.KeepUnknownGroups ? paragraph.Extensions.Get<RtfExtension>(RtfExtension.Format)?.Inline : null;
        int next = 0;
        NodeCollection<Inline> inlines = paragraph.Inlines;
        for (int i = 0; i < inlines.Count; i++)
        {
            while (kept is not null && next < kept.Count && kept[next].Index <= i)
            {
                Raw(kept[next++].Markup);
            }

            WriteInline(inlines[i]);
        }

        while (kept is not null && next < kept.Count)
        {
            Raw(kept[next++].Markup);
        }
    }

    private void WriteInline(Inline inline)
    {
        switch (inline)
        {
            case Run run:
                WriteRun(run);
                break;
            case Tab { Formatting: var formatting }:
                bool tab = OpenMarked(inline);
                if (formatting is null)
                {
                    Word("tab");
                }
                else
                {
                    Open();
                    RunWords(FormatOf(formatting), formatting.Style is { IsInDocument: true } ? formatting.Style : null);
                    Word("tab");
                    Close();
                }

                CloseMarked(tab);
                break;
            case Break @break:
                bool breakGroup = OpenMarked(inline);
                Word(@break.Kind switch { BreakKind.Page => "page", BreakKind.Column => "column", _ => "line" });
                CloseMarked(breakGroup);
                break;
            case FieldStart start:
                StartField(start);
                break;
            case FieldSeparator:
                if (openFields.Count > fieldFloor && !openFields[^1].Separated)
                {
                    Close();
                    Open();
                    Word("fldrslt");
                    openFields[^1].Separated = true;
                    if (openFields[^1].Paragraph != paragraphSerial && current is not null)
                    {
                        // The instruction's group took a paragraph's properties set inside it along when it closed.
                        ParagraphProperties(current, currentLevel);
                    }
                }

                break;
            case FieldEnd:
                if (openFields.Count > fieldFloor)
                {
                    CloseField();
                }

                break;
            case BookmarkStart start:
                bool startGroup = OpenMarked(inline);
                TextDestination("bkmkstart", start.Name);
                CloseMarked(startGroup);
                break;
            case BookmarkEnd end:
                bool endGroup = OpenMarked(inline);
                TextDestination("bkmkend", end.Name);
                CloseMarked(endGroup);
                break;
            case CommentRangeStart start:
                TextDestination("atrfstart", start.CommentId.ToString(CultureInfo.InvariantCulture));
                break;
            case CommentRangeEnd end:
                TextDestination("atrfend", end.CommentId.ToString(CultureInfo.InvariantCulture));
                break;
            case EditableRangeStart rangeStart:
                WriteEditableRange(rangeStart.Id, rangeStart);
                break;
            case EditableRangeEnd rangeEnd:
                WriteEditableRange(rangeEnd.Id, null);
                break;
            case Comment comment:
                WriteComment(comment);
                break;
            case Footnote note:
                bool noteGroup = OpenMarked(inline);
                WriteNote(note);
                CloseMarked(noteGroup);
                break;
            case Hyperlink link:
                bool linkGroup = OpenMarked(inline);
                WriteHyperlink(link);
                CloseMarked(linkGroup);
                break;
            case Ruby ruby:
                warnings.Add(ConversionWarningKind.FormattingDropped, "Ruby is written as its base text.");
                bool rubyGroup = OpenMarked(inline);
                foreach (Inline child in ruby.Inlines)
                {
                    WriteInline(child);
                }

                CloseMarked(rubyGroup);
                break;
            case InlineContentControl control:
                warnings.Add(ConversionWarningKind.ContentControlsDropped, "RTF has no content controls; their content was kept.");
                bool controlGroup = OpenMarked(inline);
                foreach (Inline child in control.Inlines)
                {
                    WriteInline(child);
                }

                CloseMarked(controlGroup);
                break;
            case Picture picture:
                bool pictureGroup = OpenMarked(inline);
                WritePicture(picture);
                CloseMarked(pictureGroup);
                break;
            case Shape { Kind: ShapeKind.Other, TextBox: null } shape when WriteShapeDrawing(shape):
                break;
            case Shape shape:
                WriteShape(shape);
                break;
            case Island island:
                bool islandGroup = OpenMarked(inline);
                WriteIsland(island);
                CloseMarked(islandGroup);
                break;
        }
    }

    /// <summary>Opens a group with the inline's tracked change when it has one; true when it opened one.</summary>
    private bool OpenMarked(Inline inline)
    {
        if (inline.Revision is not { } revision)
        {
            if (!InheritsChange(Effective(inline)))
            {
                return false;
            }

            Open();
            EndInheritedChange(Effective(inline));
            return true;
        }

        Open();
        RevisionWords(revision);
        EndInheritedChange(revision);
        return true;
    }

    /// <summary>An inline's tracked change: its own, or that of the link or other inline it is in.</summary>
    private static Revision? Effective(Inline inline)
    {
        for (Node? node = inline; node is Inline current; node = node.Parent)
        {
            if (current.Revision is { } revision)
            {
                return revision;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an inline with <paramref name="revision"/> sits in a tracked field whose group holds another change: a field
    /// whose start, code, separator and end are tracked around a result that is not (a field that became plain text).
    /// </summary>
    private bool InheritsChange(Revision? revision)
    {
        for (int k = fieldFloor; k < openFields.Count; k++)
        {
            if (openFields[k].Revision is { } outer && (revision is null || revision.Removes != outer.Removes))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Turns off, for this group, the tracked changes of the fields around it that <paramref name="revision"/> is not.</summary>
    private void EndInheritedChange(Revision? revision)
    {
        bool deleted = false, inserted = false;
        for (int k = fieldFloor; k < openFields.Count; k++)
        {
            if (openFields[k].Revision is { } outer && (revision is null || revision.Removes != outer.Removes))
            {
                deleted |= outer.Removes;
                inserted |= !outer.Removes;
            }
        }

        if (deleted)
        {
            Word("deleted", 0);
        }

        if (inserted)
        {
            Word("revised", 0);
        }
    }

    private void CloseMarked(bool open)
    {
        if (open)
        {
            Close();
        }
    }

    /// <summary>Writes an inline, in a group with its tracked change when it has one.</summary>
    private void Marked(Inline inline, Action write)
    {
        if (inline.Revision is not { } revision)
        {
            write();
            return;
        }

        Open();
        RevisionWords(revision);
        write();
        Close();
    }

    private void WriteRun(Run run)
    {
        string text = run.Text;
        if (text.Length == 0)
        {
            return;
        }

        Open();
        RunWords(FormatOf(run), run.Style is { IsInDocument: true } ? run.Style : null);
        if (run.Revision is { } revision)
        {
            RevisionWords(revision);
        }

        EndInheritedChange(Effective(run));

        if (run.FormatRevision is { OldFormat: RunFormat old } change)
        {
            Word("crauth", Author(change.Author));
            if (Dttm(change.Date) is int date)
            {
                Word("crdate", date);
            }

            Destination("oldcprops");
            RunWords(old, null);
            Close();
        }

        Text(text);
        Close();
    }

    /// <summary>A run's text with the formatting the paragraph's style gives and nothing of its own.</summary>
    private void PlainRun(string text)
    {
        Open();
        RunWords(given.Run(current?.Style, null), null);
        Text(text);
        Close();
    }

    /// <summary>A tracked insertion or deletion; a move is written as the insertion or deletion it is in RTF.</summary>
    private void RevisionWords(Revision revision)
    {
        if (revision.Kind is RevisionKind.MoveFrom or RevisionKind.MoveTo)
        {
            warnings.Add(ConversionWarningKind.MovesSplit, "RTF has no tracked moves; moved text was written as a deletion and an insertion.");
        }

        int author = Author(revision.Author);
        int? date = Dttm(revision.Date);
        if (revision.Removes)
        {
            Word("deleted");
            Word("revauthdel", author);
            if (date is int deleted)
            {
                Word("revdttmdel", deleted);
            }
        }
        else
        {
            Word("revised");
            Word("revauth", author);
            if (date is int inserted)
            {
                Word("revdttm", inserted);
            }
        }
    }

    /// <summary>An ignorable destination that holds text: <c>{\*\word text}</c>.</summary>
    private void TextDestination(string word, string text)
    {
        Destination(word);
        Space();
        Text(text);
        Close();
    }

    // ---- Fields ----

    private void StartField(FieldStart start)
    {
        if (start.Revision is { } revision)
        {
            // The field in a group with its change, so its start, code, result and end all take it.
            Open();
            RevisionWords(revision);
        }

        Open();
        Word("field");
        if (start.IsLocked)
        {
            Word("fldlock");
        }

        if (start.IsDirty)
        {
            Word("flddirty");
        }

        Destination("fldinst");
        openFields.Add(new OpenField(paragraphSerial, start.Revision));
    }

    /// <summary>
    /// Closes the innermost field's groups. A field that opened in an earlier paragraph took that paragraph's state with it,
    /// so the paragraph being written says its formatting again.
    /// </summary>
    private void CloseField()
    {
        OpenField field = openFields[^1];
        openFields.RemoveAt(openFields.Count - 1);
        Close();
        Close();
        if (field.Tracked)
        {
            Close();
        }
        if (field.Paragraph != paragraphSerial && current is not null)
        {
            ParagraphProperties(current, currentLevel);
        }
    }

    /// <summary>Closes the fields the story or cell being written opened and left open.</summary>
    private void CloseFields()
    {
        while (openFields.Count > fieldFloor)
        {
            CloseField();
        }
    }

    /// <summary>A hyperlink, as the <c>HYPERLINK</c> field RTF has for it.</summary>
    private void WriteHyperlink(Hyperlink link)
    {
        System.Text.StringBuilder code = new(" HYPERLINK ");
        if (!string.IsNullOrEmpty(link.Address))
        {
            Quoted(link.Address);
        }

        Switch("l", link.Anchor);
        Switch("o", link.Tooltip);
        Switch("t", link.Target);

        Open();
        Word("field");
        Destination("fldinst");
        PlainRun(code.ToString());
        Close();
        Open();
        Word("fldrslt");
        foreach (Inline child in link.Inlines)
        {
            WriteInline(child);
        }

        Close();
        Close();

        void Switch(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                code.Append('\\').Append(name).Append(' ');
                Quoted(value);
            }
        }

        void Quoted(string value)
        {
            code.Append('"').Append(value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append("\" ");
        }
    }

    // ---- Notes and comments ----

    private void WriteNote(Footnote note)
    {
        if (note.CustomMark is { Length: > 0 } mark)
        {
            // A mark of its own is text before the note, as Word writes it.
            Open();
            RunWords(given.Run(current?.Style, null), null);
            Word("super");
            Text(mark);
            Close();
        }
        else
        {
            Open();
            Word("super");
            Word("chftn");
            Close();
        }

        Open();
        Word("footnote");
        if (note.Kind == NoteKind.Endnote)
        {
            Word("ftnalt");
        }

        noteMarkPending = note.CustomMark is not { Length: > 0 };
        WriteInnerStory(note.Story.Blocks);
        noteMarkPending = false;
        Close();
    }

    private void WriteComment(Comment comment)
    {
        Open();
        TextDestination("atnid", comment.Initials ?? "");
        TextDestination("atnauthor", comment.Author);
        Word("chatn");
        Destination("annotation");
        TextDestination("atnref", comment.Id.ToString(CultureInfo.InvariantCulture));
        if (Dttm(comment.Date) is int date)
        {
            TextDestination("atndate", date.ToString(CultureInfo.InvariantCulture));
        }

        if (comment.ParentId is int parent)
        {
            TextDestination("atnparent", parent.ToString(CultureInfo.InvariantCulture));
        }

        WriteInnerStory(comment.Story.Blocks);
        Close();
        Close();
    }

    /// <summary>
    /// Writes a story inside a paragraph (a note, a comment, a text box): the paragraph and fields around it wait until it is
    /// done, and its own fields close inside it.
    /// </summary>
    private void WriteInnerStory(NodeCollection<Block> blocks)
    {
        Paragraph? outer = current;
        int outerLevel = currentLevel;
        int outerFloor = fieldFloor;
        fieldFloor = openFields.Count;
        try
        {
            WriteStory(blocks, null);
        }
        finally
        {
            fieldFloor = outerFloor;
            current = outer;
            currentLevel = outerLevel;
        }
    }

    // ---- Pictures ----

    private void WritePicture(Picture picture)
    {
        if (picture.Floating is { } floating)
        {
            ShapeGroup(floating, picture.Width, picture.Height, 75, () =>
            {
                Property("pib", () => PictGroup(picture.Image, picture.Width, picture.Height, picture.Crop, null, null, inShape: true));
                TextProperty("wzTitle", picture.Title);
                TextProperty("wzDescription", picture.Description);
            });
            return;
        }

        PictGroup(picture.Image, picture.Width, picture.Height, picture.Crop, picture.Title, picture.Description, inShape: false);
    }

    /// <summary>A DrawingML shape RTF has no type for as an EMF picture of it; false when Egap does not draw it.</summary>
    /// <remarks>Its own method, so that the closure is made for such shapes only, not for every inline.</remarks>
    private bool WriteShapeDrawing(Shape shape) =>
        WriteDrawing(shape.Floating, shape.Width, shape.Height, shape.Title, shape.Description, (c, r) => Layout.PageDrawing.DrawDrawing(shape, c, r), shape);

    /// <summary>
    /// A drawing Egap draws itself (a chart, shape group, SmartArt or DrawingML shape, which RTF has no form of) written as an
    /// EMF picture, inline or floating as the drawing is; false, writing nothing, when it cannot be drawn.
    /// </summary>
    private bool WriteDrawing(FloatingPlacement? floating, double width, double height, string? title, string? description, Func<Canvas, RectF, bool> draw, Inline? tracked = null)
    {
        if (Metafile(draw, width, height) is not { } emf)
        {
            return false;
        }

        // A shape's tracked change goes around the picture; an island's is opened by its caller.
        bool marked = tracked is not null && OpenMarked(tracked);
        if (floating is not null)
        {
            ShapeGroup(floating, width, height, 75, () =>
            {
                Property("pib", () => VectorPict(emf, draw, width, height, default, null, null, inShape: true));
                TextProperty("wzTitle", title);
                TextProperty("wzDescription", description);
            });
        }
        else
        {
            VectorPict(emf, draw, width, height, default, title, description, inShape: false);
        }

        CloseMarked(marked);
        return true;
    }

    /// <summary>The largest EMF an EPS picture is written as.</summary>
    private const int MaxEpsMetafile = 4 << 20;

    /// <summary>
    /// A <c>\pict</c> group: the picture shown at <paramref name="width"/> by <paramref name="height"/> points after its crop.
    /// PNG, JPEG and EMF are written as they are, WMF without its placeable header, and SVG and EPS as an EMF of their vectors;
    /// other images are converted to PNG.
    /// </summary>
    private void PictGroup(ImageData image, double width, double height, (double Left, double Top, double Right, double Bottom) crop, string? title, string? description, bool inShape)
    {
        bool eps = Layout.PictureDrawers.IsEps(image.ContentType);
        if ((eps || image.ContentType == "image/svg+xml") && Layout.PictureDrawers.For(image.ContentType) is { } drawer)
        {
            ReadOnlyMemory<byte> file = image.Bytes;
            bool Draw(Canvas canvas, RectF rect)
            {
                object? outer = Layout.PictureDrawers.Owner;
                Layout.PictureDrawers.Owner = document;
                try
                {
                    drawer.Draw(file, canvas, rect);
                }
                finally
                {
                    Layout.PictureDrawers.Owner = outer;
                }

                return true;
            }

            // A plot of very many marks is smaller as a PNG.
            if (Metafile(Draw, width, height) is { } emf && (!eps || emf.Length <= MaxEpsMetafile))
            {
                VectorPict(emf, Draw, width, height, crop, title, description, inShape);
                return;
            }
        }

        if (Blip(image, width, height) is not { } blip)
        {
            warnings.Add(ConversionWarningKind.PictureDropped, "A picture Egap could not convert for RTF was left out.");
            return;
        }

        Pict(blip, width, height, crop, title, description);
    }

    /// <summary>
    /// Vectors as an EMF (EMF+ with GDI records beside them, which Word draws), in <c>\shppict</c> with a PNG of the same
    /// drawing in <c>\nonshppict</c> for readers without EMF; a shape's own picture (<c>\sp pib</c>) holds the EMF alone.
    /// </summary>
    private void VectorPict(byte[] emf, Func<Canvas, RectF, bool> draw, double width, double height, (double Left, double Top, double Right, double Bottom) crop, string? title, string? description, bool inShape)
    {
        if (inShape)
        {
            Pict((emf, "emfblip", null), width, height, crop, title, description);
            return;
        }

        Destination("shppict");
        Pict((emf, "emfblip", null), width, height, crop, title, description);
        Close();
        if (Rendered(draw, width, height) is { } png)
        {
            Open();
            Word("nonshppict");
            Pict(png, width, height, crop, null, null);
            Close();
        }
    }

    /// <summary>What <paramref name="draw"/> draws over <paramref name="width"/> by <paramref name="height"/> points as an EMF file, or null when it draws nothing.</summary>
    private static byte[]? Metafile(Func<Canvas, RectF, bool> draw, double width, double height)
    {
        if (!(width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height)))
        {
            return null;
        }

        // The canvas's units are pixels at the EMF's resolution; the drawing is in points, scaled to them.
        float scale = EmfWriteOptions.Default.Dpi / 72f;
        float pixelsWide = (float)Math.Clamp(width * scale, 1, 32767), pixelsHigh = (float)Math.Clamp(height * scale, 1, 32767);
        try
        {
            using MemoryStream stream = new();
            bool drawn;
            using (EmfCanvas canvas = new(stream, pixelsWide, pixelsHigh))
            {
                canvas.Scale(pixelsWide / (float)width, pixelsHigh / (float)height);
                drawn = draw(canvas, new RectF(0, 0, (float)width, (float)height));
            }

            return drawn ? stream.ToArray() : null;
        }
        catch (Exception e) when (Layout.PictureDrawers.IsDrawFailure(e))
        {
            return null;
        }
    }

    private void Pict((ReadOnlyMemory<byte> Bytes, string Word, (long, long)? Pixels) blip, double width, double height, (double Left, double Top, double Right, double Bottom) crop, string? title, string? description)
    {
        Open();
        Word("pict");
        if (!string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(description))
        {
            Destination("picprop");
            TextProperty("wzTitle", title);
            TextProperty("wzDescription", description);
            Close();
        }

        double left = Math.Clamp(crop.Left, -10, 0.99);
        double right = Math.Clamp(crop.Right, -10, 0.99 - Math.Max(0, left));
        double top = Math.Clamp(crop.Top, -10, 0.99);
        double bottom = Math.Clamp(crop.Bottom, -10, 0.99 - Math.Max(0, top));

        // The goal size is the whole picture's; the crops come off it, so what shows is the width asked for.
        long goalWidth = Math.Max(1, Twips(width / Math.Max(0.01, 1 - left - right)));
        long goalHeight = Math.Max(1, Twips(height / Math.Max(0.01, 1 - top - bottom)));
        Word("picscalex", 100);
        Word("picscaley", 100);
        Word("piccropl", Clamp(left * goalWidth));
        Word("piccropr", Clamp(right * goalWidth));
        Word("piccropt", Clamp(top * goalHeight));
        Word("piccropb", Clamp(bottom * goalHeight));
        (long picw, long pich) = blip.Pixels is { } pixels ? pixels : (Clamp(goalWidth * 2540.0 / 1440), Clamp(goalHeight * 2540.0 / 1440));
        Word("picw", picw);
        Word("pich", pich);
        Word("picwgoal", goalWidth);
        Word("pichgoal", goalHeight);
        if (blip.Word == "wmetafile")
        {
            Word("wmetafile", 8);
        }
        else
        {
            Word(blip.Word);
        }

        output.AppendLine();
        ReadOnlySpan<byte> bytes = blip.Bytes.Span;
        while (bytes.Length > 0)
        {
            int count = Math.Min(64, bytes.Length);
            output.Append(Convert.ToHexStringLower(bytes[..count])).AppendLine();
            bytes = bytes[count..];
        }

        Close();
    }

    /// <summary>The bytes RTF stores for a picture, the blip word that says their format, and the size in pixels of a raster image.</summary>
    private (ReadOnlyMemory<byte> Bytes, string Word, (long, long)? Pixels)? Blip(ImageData image, double width, double height)
    {
        image = Layout.PictureDrawers.Viewable(image, document);
        ReadOnlyMemory<byte> bytes = image.Bytes;
        if (bytes.Length == 0)
        {
            return null;
        }

        switch (image.ContentType)
        {
            case "image/png":
                return (bytes, "pngblip", Pixels(bytes));
            case "image/jpeg":
                return (bytes, "jpegblip", Pixels(bytes));
            case "image/x-emf" or "image/emf":
                return (bytes, "emfblip", null);
            case "image/x-wmf" or "image/wmf":
                // RTF holds the metafile without its placeable header.
                return bytes.Length > 22 && BinaryPrimitives.ReadUInt32LittleEndian(bytes.Span) == 0x9AC6CDD7
                    ? (bytes[22..], "wmetafile", null)
                    : (bytes, "wmetafile", null);
            case "image/svg+xml":
                warnings.Add(ConversionWarningKind.PictureDropped, "RTF has no SVG pictures; an SVG Egap could not write as an EMF was written as a PNG.");
                return Layout.PictureDrawers.For("image/svg+xml") is { } drawer
                    ? Rendered((canvas, rect) =>
                    {
                        drawer.Draw(bytes, canvas, rect);
                        return true;
                    }, width, height)
                    : null;
        }

        try
        {
            using Raster raster = Raster.Load(bytes, Imaging.Context);
            using MemoryStream png = new();
            raster.Save(png, PngFormat.Info);
            return (png.ToArray(), "pngblip", (raster.Width, raster.Height));
        }
        catch (Exception e) when (e is EgamiException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A drawing in points as a PNG at twice its size in pixels at 96 an inch, or null when it draws nothing.</summary>
    private static (ReadOnlyMemory<byte> Bytes, string Word, (long, long)? Pixels)? Rendered(Func<Canvas, RectF, bool> draw, double width, double height)
    {
        if (!(width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height)))
        {
            return null;
        }

        int pixelsWide = (int)Math.Clamp(Math.Ceiling(width / ImageSize.PointsPerPixel * 2), 1, 4096);
        int pixelsHigh = (int)Math.Clamp(Math.Ceiling(height / ImageSize.PointsPerPixel * 2), 1, 4096);
        try
        {
            using Raster<Egami.Pixels.Rgba8> raster = Raster.Create(pixelsWide, pixelsHigh, new Egami.Pixels.Rgba8(0, 0, 0, 0));
            using (RasterCanvas<Egami.Pixels.Rgba8> canvas = new(raster))
            {
                canvas.Scale(pixelsWide / (float)width, pixelsHigh / (float)height);
                if (!draw(canvas, new RectF(0, 0, (float)width, (float)height)))
                {
                    return null;
                }
            }

            using MemoryStream png = new();
            raster.Save(png, PngFormat.Info);
            return (png.ToArray(), "pngblip", (pixelsWide, pixelsHigh));
        }
        catch (Exception e) when (Layout.PictureDrawers.IsDrawFailure(e))
        {
            return null;
        }
    }

    private static (long, long)? Pixels(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            RasterInfo info = Raster.Probe(bytes);
            return (info.Width, info.Height);
        }
        catch (Exception e) when (e is EgamiException or ArgumentException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    // ---- Shapes ----

    private void WriteShape(Shape shape)
    {
        if (shape.Floating is null)
        {
            warnings.Add(ConversionWarningKind.LayoutApproximated, "RTF shapes float; each shape in the text was anchored to its line.");
        }

        FloatingPlacement placement = shape.Floating ?? new FloatingPlacement
        {
            HorizontalAnchor = HorizontalAnchor.Character,
            VerticalAnchor = VerticalAnchor.Line,
            Wrap = WrapMode.InFrontOfText,
        };
        if (shape.Kind == ShapeKind.Other)
        {
            warnings.Add(ConversionWarningKind.DrawingDropped, "A shape RTF has no simple type for was written as a rectangle.");
        }

        int type = shape.Kind switch
        {
            ShapeKind.RoundedRectangle => 2,
            ShapeKind.Ellipse => 3,
            ShapeKind.Triangle => 5,
            ShapeKind.RightArrow => 13,
            ShapeKind.Line => 20,
            _ => shape.TextBox is not null ? 202 : 1,
        };
        Marked(shape, () => ShapeGroup(placement, shape.WrittenWidth, shape.Height, type, () =>
        {
            Property("fFilled", shape.Fill is null ? 0 : 1);
            if (shape.Fill is { } fill)
            {
                Property("fillColor", Bgr(fill));
            }

            Property("fLine", shape.Outline is null ? 0 : 1);
            if (shape.Outline is { } outline)
            {
                Property("lineWidth", Emu(outline.Width));
                Property("lineColor", Bgr(outline.Color));
            }

            if (shape.Rotation != 0 && double.IsFinite(shape.Rotation))
            {
                Property("rotation", Clamp(shape.Rotation % 360 * 65536));
            }

            TextProperty("wzTitle", shape.Title);
            TextProperty("wzDescription", shape.Description);
            if (shape.TextBox is { } box)
            {
                (double left, double top, double right, double bottom) = shape.TextInsets ?? (7.2, 3.6, 7.2, 3.6);
                Property("dxTextLeft", Emu(left));
                Property("dyTextTop", Emu(top));
                Property("dxTextRight", Emu(right));
                Property("dyTextBottom", Emu(bottom));
                Property("fFitShapeToText", shape.FitToText ? 1 : 0);
                if (shape.HasAutomaticWidth)
                {
                    Property("WrapText", 2);
                }

                if (shape.TextVerticalAlignment != VerticalAlignment.Top)
                {
                    Property("anchorText", shape.TextVerticalAlignment == VerticalAlignment.Center ? 1 : 2);
                }

                Open();
                Word("shptxt");
                WriteInnerStory(box.Blocks);
                Close();
            }
        }));
    }

    /// <summary>A <c>\shp</c> group: the bounds, anchoring and wrapping of <paramref name="placement"/>, then the properties <paramref name="properties"/> writes.</summary>
    private void ShapeGroup(FloatingPlacement placement, double width, double height, int type, Action properties)
    {
        long left = Twips(placement.HorizontalOffset);
        long top = Twips(placement.VerticalOffset);
        Open();
        Word("shp");
        Destination("shpinst");
        Word("shpleft", left);
        Word("shptop", top);
        Word("shpright", left + Twips(width));
        Word("shpbottom", top + Twips(height));
        Word(placement.HorizontalAnchor switch
        {
            HorizontalAnchor.Page => "shpbxpage",
            HorizontalAnchor.Margin or HorizontalAnchor.LeftMargin or HorizontalAnchor.RightMargin or HorizontalAnchor.InsideMargin or HorizontalAnchor.OutsideMargin => "shpbxmargin",
            _ => "shpbxcolumn",
        });
        Word("shpbxignore");
        Word(placement.VerticalAnchor switch
        {
            VerticalAnchor.Page => "shpbypage",
            VerticalAnchor.Margin or VerticalAnchor.TopMargin or VerticalAnchor.BottomMargin or VerticalAnchor.InsideMargin or VerticalAnchor.OutsideMargin => "shpbymargin",
            _ => "shpbypara",
        });
        Word("shpbyignore");
        Word("shpwr", placement.Wrap switch
        {
            WrapMode.TopAndBottom => 1,
            WrapMode.Square => 2,
            WrapMode.Tight => 4,
            WrapMode.Through => 5,
            _ => 3,
        });
        Word("shpwrk", placement.WrapSide switch { WrapSide.Left => 1, WrapSide.Right => 2, WrapSide.Largest => 3, _ => 0 });
        Word("shpfblwtxt", placement.Wrap == WrapMode.BehindText ? 1 : 0);
        Word("shpz", Math.Clamp(placement.ZOrder, 0, int.MaxValue));
        Property("shapeType", type);
        Property("posrelh", placement.HorizontalAnchor switch
        {
            HorizontalAnchor.Margin => 0,
            HorizontalAnchor.Page => 1,
            HorizontalAnchor.Character => 3,
            HorizontalAnchor.LeftMargin => 4,
            HorizontalAnchor.RightMargin => 5,
            HorizontalAnchor.InsideMargin => 6,
            HorizontalAnchor.OutsideMargin => 7,
            _ => 2,
        });
        Property("posrelv", placement.VerticalAnchor switch
        {
            VerticalAnchor.Margin => 0,
            VerticalAnchor.Page => 1,
            VerticalAnchor.Line => 3,
            VerticalAnchor.TopMargin => 4,
            VerticalAnchor.BottomMargin => 5,
            VerticalAnchor.InsideMargin => 6,
            VerticalAnchor.OutsideMargin => 7,
            _ => 2,
        });
        if (Alignment(placement.HorizontalAlignment) is int posh)
        {
            Property("posh", posh);
        }

        if (Alignment(placement.VerticalAlignment) is int posv)
        {
            Property("posv", posv);
        }

        Property("fBehindDocument", placement.Wrap == WrapMode.BehindText ? 1 : 0);
        Property("dxWrapDistLeft", Emu(placement.DistanceLeft));
        Property("dxWrapDistRight", Emu(placement.DistanceRight));
        Property("dyWrapDistTop", Emu(placement.DistanceTop));
        Property("dyWrapDistBottom", Emu(placement.DistanceBottom));
        Property("fAllowOverlap", placement.AllowOverlap ? 1 : 0);
        Property("fLayoutInCell", placement.LayoutInCell ? 1 : 0);
        properties();
        Close();
        Close();
        output.AppendLine();

        static int? Alignment(FloatingAlignment alignment) => alignment switch
        {
            FloatingAlignment.Start => 1,
            FloatingAlignment.Center => 2,
            FloatingAlignment.End => 3,
            FloatingAlignment.Inside => 4,
            FloatingAlignment.Outside => 5,
            _ => null,
        };
    }

    /// <summary>A shape property: <c>{\sp{\sn name}{\sv value}}</c>.</summary>
    private void Property(string name, long value)
    {
        Property(name, () => Plain(value.ToString(CultureInfo.InvariantCulture)));
    }

    private void TextProperty(string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            Property(name, () => Text(value));
        }
    }

    private void Property(string name, Action value)
    {
        Open();
        Word("sp");
        Open();
        Word("sn");
        Space();
        Plain(name);
        Close();
        Open();
        Word("sv");
        Space();
        value();
        Close();
        Close();
    }

    /// <summary>A colour as a shape property wants it: blue, green and red from the high byte down.</summary>
    private long Bgr(DocumentColor color)
    {
        Egami.Pixels.Rgba8 rgb = color.Resolve(document.Theme, new Egami.Pixels.Rgba8(0, 0, 0, 255));
        return rgb.R | (rgb.G << 8) | (rgb.B << 16);
    }

    /// <summary>Points as EMUs, 12,700 to the point.</summary>
    private static long Emu(double points) => Clamp(points * 12700);

    // ---- Islands ----

    private void WriteIsland(Island island)
    {
        if (island.Format == RtfExtension.Format)
        {
            Raw(island.Markup);
            return;
        }

        if (island.Fallback is { } fallback)
        {
            warnings.Add(ConversionWarningKind.DrawingDropped, "Content kept from another format was written as its picture.");
            Picture picture = new(document, fallback, island.Width, island.Height) { Floating = island.Floating };
            WritePicture(picture);
            return;
        }

        if (WriteDrawing(island.Floating, island.Width, island.Height, null, null, (c, r) => Layout.PageDrawing.DrawDrawing(island, c, r)))
        {
            warnings.Add(ConversionWarningKind.DrawingDropped, "Charts, shape groups and SmartArt RTF cannot hold were written as EMF pictures of them.");
            return;
        }

        warnings.Add(ConversionWarningKind.DrawingDropped, "Content kept from another format was written as its text.");
        if (island.Text.Length > 0)
        {
            PlainRun(island.Text);
        }
    }
}
