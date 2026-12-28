using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Charts;

namespace Egap.Documents.Docx;

/// <summary>Inlines: runs, field characters, marks, hyperlinks, content controls, notes, comments, drawings and islands.</summary>
internal sealed partial class DocxWriter
{
    /// <summary>
    /// Writes <paramref name="inlines"/> into <paramref name="parent"/>, wrapping runs of inlines that share a tracked change
    /// in one w:ins or w:del. Field code runs (between a field start and its separator) are written as instrText.
    /// </summary>
    /// <remarks>
    /// A tracked change can only hold runs (ECMA-376 Part 1, 17.13.5.14 and 17.13.5.18), so a hyperlink or content control
    /// with one is written outside it, and its tracked change goes on the inlines inside: <c>w:hyperlink</c> holding
    /// <c>w:del</c> holding runs of <c>w:delText</c>, as Word writes it. A deletion wrapped round the hyperlink, with
    /// <c>w:t</c> inside, makes Word call the file corrupt.
    /// </remarks>
    private void WriteInlines(IEnumerable<Inline> inlines, XElement parent)
    {
        Revision? open = null;
        XElement target = parent;
        foreach (Inline inline in inlines)
        {
            Revision? revision = inline.Revision ?? containerRevision;
            Revision? wrap = inline is CompositeInline ? null : revision;
            if (revision is { MoveName: not null })
            {
                StartMoveRange(revision, parent);
            }

            if (!ReferenceEquals(wrap, open))
            {
                open = wrap;
                target = parent;
                if (open is not null && RevisionElement(open, mark: false) is { } wrapper)
                {
                    parent.Add(wrapper);

                    // A deletion inside an insertion: the content goes into the inner of the two.
                    target = wrapper.Elements().FirstOrDefault() ?? wrapper;
                }
            }

            if (inline is CompositeInline && revision is not null)
            {
                Revision? outer = containerRevision;
                containerRevision = revision;
                WriteInline(inline, target);
                containerRevision = outer;
            }
            else
            {
                WriteInline(inline, target);
            }

            if (moveRanges is not null && revision is not null && EndMoveRange(revision, inline, parent))
            {
                open = null;
                target = parent;
            }
        }
    }

    private void OpenField() => (openFields ??= []).Add(true);

    private void SeparateField()
    {
        if (openFields is { Count: > 0 })
        {
            openFields[^1] = false;
        }
    }

    private void CloseField()
    {
        if (openFields is { Count: > 0 })
        {
            openFields.RemoveAt(openFields.Count - 1);
        }
    }

    /// <summary>
    /// Starts the range of a named move before its first inline: the range's name pairs the move's source and destination.
    /// Out of line, so the loop that writes every paragraph's inlines stays as small as it was.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void StartMoveRange(Revision move, XElement parent)
    {
        if (move.Kind is not (RevisionKind.MoveFrom or RevisionKind.MoveTo) || MoveRanges().ContainsKey(move))
        {
            return;
        }

        int id = NextRevisionId();
        MoveRanges()[move] = id;
        parent.Add(new XElement(Ns.W + (move.Kind == RevisionKind.MoveFrom ? "moveFromRangeStart" : "moveToRangeStart"),
            new XAttribute(Ns.W + "id", id), new XAttribute(Ns.W + "name", move.MoveName!), RevisionAttributes(move.Author, move.Date)));
    }

    /// <summary>Ends a move's range after its last inline; returns whether it did.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private bool EndMoveRange(Revision move, Inline inline, XElement parent)
    {
        if (!moveRanges!.TryGetValue(move, out int id) || !ReferenceEquals(moveEnds![move], inline))
        {
            return false;
        }

        parent.Add(new XElement(Ns.W + (move.Kind == RevisionKind.MoveFrom ? "moveFromRangeEnd" : "moveToRangeEnd"), new XAttribute(Ns.W + "id", id)));
        return true;
    }

    /// <summary>The move ranges started, found with the last inline of each named move the first time one is written.</summary>
    private Dictionary<Revision, int> MoveRanges()
    {
        if (moveRanges is null)
        {
            moveEnds = new(ReferenceEqualityComparer.Instance);
            foreach (Inline inline in document.Descendants<Inline>())
            {
                if (inline.Revision is { Kind: RevisionKind.MoveFrom or RevisionKind.MoveTo, MoveName: not null } move)
                {
                    moveEnds[move] = inline;
                }
            }

            moveRanges = new(ReferenceEqualityComparer.Instance);
        }

        return moveRanges;
    }

    private void WriteInline(Inline inline, XElement target)
    {
        DocxExtension? kept = Kept(inline);
        if (kept is not null && WrittenBetween(inline, kept))
        {
            // Written from between the blocks, where the reader found it.
            if (inline is BookmarkStart hoisted && kept.Original is { } element && DocxUnits.Int(element.W("id")) is int hoistedId)
            {
                bookmarkIds[hoisted.Name] = hoistedId;
            }

            return;
        }

        // Moved-from text stays w:t inside w:moveFrom; only a deletion uses w:delText.
        bool deleted = (inline.Revision ?? containerRevision)?.Kind == RevisionKind.Deletion;
        switch (inline)
        {
            case Run run:
                // Text is field code while the innermost open field is before its separator (17.16.23).
                WriteRun(run, kept, target, openFields is { Count: > 0 } && openFields[^1], deleted);
                break;
            case Tab tab:
                {
                    XElement tabRun = RunWith(kept, kept?.Original?.Name == Ns.W + "ptab" ? new XElement(kept.Original) : new XElement(Ns.W + "tab"));
                    // A tab from another format, or made by a field update, has no run properties kept: its own are written.
                    if (kept?.RunProperties is null && tab.Formatting is { } formatting && DocxPropertyWriter.Run(formatting.Format, formatting.Style, null) is { } tabProperties)
                    {
                        tabRun.AddFirst(tabProperties);
                    }

                    target.Add(tabRun);
                    break;
                }

            case Break breakNode:
                {
                    XElement br = kept?.Original is { } original && original.Name == Ns.W + "br" ? new XElement(original) : new XElement(Ns.W + "br");
                    br.SetAttributeValue(Ns.W + "type", breakNode.Kind switch
                    {
                        BreakKind.Page => "page",
                        BreakKind.Column => "column",
                        _ => null,
                    });
                    target.Add(RunWith(kept, br));
                    break;
                }

            case FieldStart start:
                {
                    XElement fldChar = kept?.Original is { } original && original.Name == Ns.W + "fldChar" ? new XElement(original) : new XElement(Ns.W + "fldChar");
                    fldChar.SetAttributeValue(Ns.W + "fldCharType", "begin");
                    fldChar.SetAttributeValue(Ns.W + "fldLock", start.IsLocked ? "1" : null);
                    fldChar.SetAttributeValue(Ns.W + "dirty", start.IsDirty ? "1" : null);
                    target.Add(RunWith(kept, fldChar));
                    OpenField();
                    break;
                }

            case FieldSeparator:
                target.Add(RunWith(kept, new XElement(Ns.W + "fldChar", new XAttribute(Ns.W + "fldCharType", "separate"))));
                SeparateField();
                break;
            case FieldEnd:
                target.Add(RunWith(kept, new XElement(Ns.W + "fldChar", new XAttribute(Ns.W + "fldCharType", "end"))));
                CloseField();
                break;
            case BookmarkStart start:
                {
                    int id = BookmarkId(start, kept);
                    XElement element = kept?.Original is { } original ? new XElement(original) : new XElement(Ns.W + "bookmarkStart");
                    element.SetAttributeValue(Ns.W + "id", id);
                    element.SetAttributeValue(Ns.W + "name", start.Name);
                    target.Add(element);
                    break;
                }

            case BookmarkEnd end:
                if (bookmarkIds.TryGetValue(end.Name, out int endId) || (kept?.Original is { } endElement && DocxUnits.Int(endElement.W("id")) is int keptEndId && (endId = keptEndId) >= 0))
                {
                    XElement element = kept?.Original is { } original ? new XElement(original) : new XElement(Ns.W + "bookmarkEnd");
                    element.SetAttributeValue(Ns.W + "id", endId);
                    target.Add(element);
                }

                break;
            case CommentRangeStart rangeStart:
                target.Add(new XElement(Ns.W + "commentRangeStart", new XAttribute(Ns.W + "id", rangeStart.CommentId)));
                break;
            case CommentRangeEnd rangeEnd:
                target.Add(new XElement(Ns.W + "commentRangeEnd", new XAttribute(Ns.W + "id", rangeEnd.CommentId)));
                break;
            case EditableRangeStart rangeStart:
                target.Add(DocxProtection.StartElement(rangeStart));
                break;
            case EditableRangeEnd rangeEnd:
                target.Add(new XElement(Ns.W + "permEnd", new XAttribute(Ns.W + "id", rangeEnd.Id)));
                break;
            case Hyperlink link:
                WriteHyperlink(link, kept, target);
                break;
            case Ruby ruby:
                target.Add(RunWith(kept, WriteRuby(ruby, kept)));
                break;
            case InlineContentControl control:
                {
                    XElement content = new(Ns.W + "sdtContent");
                    WriteInlines(control.Inlines, content);
                    target.Add(new XElement(Ns.W + "sdt", SdtProperties(control.Properties, kept, kept?.Original), SdtEnd(kept), content));
                    break;
                }

            case Footnote note:
                WriteNoteReference(note, kept, target, deleted);
                break;
            case Comment comment:
                target.Add(RunWith(kept, new XElement(Ns.W + "commentReference", new XAttribute(Ns.W + "id", comment.Id))));
                break;
            case Picture picture:
                target.Add(RunWith(kept, WritePicture(picture, kept)));
                break;
            case Shape shape when inNotes && !(kept?.Original is not null && string.Equals(kept.PartName, currentPart, StringComparison.OrdinalIgnoreCase)):
                WriteShapeInNote(shape, kept, target);
                break;
            case Shape shape:
                target.Add(RunWith(kept, WriteShape(shape, kept)));
                break;
            case Island island:
                WriteIsland(island, kept, target, deleted);
                break;
        }
    }

    /// <summary>
    /// A shape in a footnote, endnote or comment, where Word takes no DrawingML shape and no text box and fails on the file:
    /// a text box's text goes in the line, its paragraphs apart by line breaks, and another shape is drawn in VML.
    /// </summary>
    private void WriteShapeInNote(Shape shape, DocxExtension? kept, XElement target)
    {
        if (shape.TextBox is { } box)
        {
            List<bool>? outer = openFields;
            openFields = null;
            bool first = true;
            foreach (Paragraph paragraph in box.Descendants<Paragraph>().Where(p => p.OwnerStory == box))
            {
                if (!first)
                {
                    target.Add(new XElement(Ns.W + "r", new XElement(Ns.W + "br")));
                }

                first = false;
                WriteInlines(paragraph.Inlines, target);
            }

            openFields = outer;
            return;
        }

        static string Points(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "pt";
        XElement drawn = new(
            Ns.V + (shape.Kind switch { ShapeKind.Ellipse => "oval", ShapeKind.RoundedRectangle => "roundrect", _ => "rect" }),
            new XAttribute("style", "width:" + Points(shape.Width) + ";height:" + Points(shape.Height)),
            shape.Fill is { } fill ? new XAttribute("fillcolor", "#" + DocxPropertyWriter.Hex(fill.Resolve(document.Theme, default))) : new XAttribute("filled", "f"),
            shape.Outline is { Style: not BorderStyle.None } outline
                ? new object[] { new XAttribute("strokecolor", "#" + DocxPropertyWriter.Hex(outline.Color.Resolve(document.Theme, default))), new XAttribute("strokeweight", Points(outline.Width)) }
                : new XAttribute("stroked", "f"));
        target.Add(RunWith(kept, new XElement(Ns.W + "pict", drawn)));
    }

    /// <summary>A w:r holding <paramref name="content"/> with the run properties the reader kept for it.</summary>
    private static XElement RunWith(DocxExtension? kept, XElement content)
    {
        XElement run = new(Ns.W + "r");
        if (kept?.RunProperties is { } rPr)
        {
            run.Add(new XElement(rPr));
        }

        run.Add(content);
        return run;
    }

    private void WriteRun(Run run, DocxExtension? kept, XElement target, bool fieldCode, bool deleted)
    {
        XElement r = new(Ns.W + "r");
        if (kept?.Attributes is { } attributes)
        {
            r.Add(attributes.Select(a => new XAttribute(a)));
        }

        XElement? change = null;
        if (run.FormatRevision is { OldFormat: RunFormat old } revision)
        {
            change = new XElement(Ns.W + "rPrChange", new XAttribute(Ns.W + "id", NextRevisionId()), RevisionAttributes(revision.Author, revision.Date),
                DocxPropertyWriter.Run(old, revision.StyleChanged ? (CharacterStyle?)revision.OldStyle : run.Style, null) ?? new XElement(Ns.W + "rPr"));
        }

        if (DocxPropertyWriter.Run(run.Format, run.Style, kept?.UnknownProperties?.GetValueOrDefault("rPr"), change) is { } rPr)
        {
            r.Add(rPr);
        }

        if (kept?.Original is { } symbol && symbol.Name == Ns.W + "sym" && run.Text == DocxReader.SymbolText(symbol))
        {
            XElement written = new(symbol);
            if (written.Attribute(Ns.W + "font") is { } symbolFont && run.Format.FontAscii is { Length: > 0 } font)
            {
                symbolFont.Value = font;
            }

            r.Add(written);
            target.Add(r);
            return;
        }

        string textName = (fieldCode, deleted) switch
        {
            (true, true) => "delInstrText",
            (true, false) => "instrText",
            (false, true) => "delText",
            _ => "t",
        };
        StringBuilder pending = new();
        foreach (char c in Text(run.Text))
        {
            // Tabs and line breaks inside text stay text, as Word reads them from w:t; breaks of the model are Break nodes.
            XElement? special = c switch
            {
                '\u2011' => new XElement(Ns.W + "noBreakHyphen"),
                '\u00AD' => new XElement(Ns.W + "softHyphen"),
                _ => null,
            };
            if (special is null)
            {
                pending.Append(c);
                continue;
            }

            Flush();
            r.Add(special);
        }

        Flush();
        target.Add(r);

        void Flush()
        {
            if (pending.Length == 0)
            {
                return;
            }

            string value = pending.ToString();
            XElement t = new(Ns.W + textName, value);
            if (value[0] is ' ' or '\t' or '\n' or '\r' || value[^1] is ' ' or '\t' or '\n' or '\r' || value.Contains("  ", StringComparison.Ordinal))
            {
                t.Add(new XAttribute(XNamespace.Xml + "space", "preserve"));
            }

            r.Add(t);
            pending.Clear();
        }
    }

    private int BookmarkId(BookmarkStart start, DocxExtension? kept)
    {
        int id;
        if (kept?.Original is { } original && DocxUnits.Int(original.W("id")) is int keptId && !bookmarkIds.ContainsValue(keptId))
        {
            id = keptId;
        }
        else
        {
            while (usedBookmarkIds.Contains(nextBookmarkId))
            {
                nextBookmarkId++;
            }

            id = nextBookmarkId++;
            usedBookmarkIds.Add(id);
        }

        bookmarkIds[start.Name] = id;
        return id;
    }

    /// <summary>
    /// A phonetic guide (17.3.3.25): <c>w:rubyPr</c> with the settings Word asks for (a size, a raise and the base's size
    /// from the base's first run when the ruby sets none), the annotation as one run and the base's inlines.
    /// </summary>
    private XElement WriteRuby(Ruby ruby, DocxExtension? kept)
    {
        double baseSize = ruby.BaseFontSize ?? ruby.Runs.FirstOrDefault()?.GetEffectiveFormat().Size ?? 10.5;
        double size = ruby.FontSize ?? Math.Max(1, Math.Round(baseSize) / 2);
        double raise = ruby.Raise ?? Math.Round(baseSize * 2 * 6 / 7) / 2;
        List<XElement> properties =
        [
            DocxPropertyWriter.Val("rubyAlign", ruby.Alignment switch
            {
                RubyAlignment.DistributeLetter => "distributeLetter",
                RubyAlignment.DistributeSpace => "distributeSpace",
                RubyAlignment.Left => "left",
                RubyAlignment.Right => "right",
                RubyAlignment.RightVertical => "rightVertical",
                _ => "center",
            }),
            DocxPropertyWriter.Val("hps", DocxUnits.HalfPoints(size)),
            DocxPropertyWriter.Val("hpsRaise", DocxUnits.HalfPoints(raise)),
            DocxPropertyWriter.Val("hpsBaseText", DocxUnits.HalfPoints(baseSize)),
            DocxPropertyWriter.Val("lid", ruby.Language ?? "ja-JP"),
        ];
        if (kept?.Original?.Element(Ns.W + "rubyPr") is { } original)
        {
            // What the model does not name (w:dirty) stays.
            properties.AddRange(original.Elements().Where(e => properties.All(p => p.Name != e.Name)).Select(e => new XElement(e)));
        }

        RunFormat format = new();
        format.CopyRaw(ruby.TextFormat);
        format.Size = size;
        format.SizeComplexScript ??= size;
        XElement annotation = new(Ns.W + "r");
        if (DocxPropertyWriter.Run(format, null, null) is { } rPr)
        {
            annotation.Add(rPr);
        }

        annotation.Add(new XElement(Ns.W + "t", Text(ruby.Text)));
        XElement rubyBase = new(Ns.W + "rubyBase");
        WriteInlines(ruby.Inlines, rubyBase);
        return new XElement(Ns.W + "ruby", new XElement(Ns.W + "rubyPr", properties), new XElement(Ns.W + "rt", annotation), rubyBase);
    }

    private void WriteHyperlink(Hyperlink link, DocxExtension? kept, XElement target)
    {
        XElement element = new(Ns.W + "hyperlink");
        if (kept?.Original is { } original)
        {
            element.Add(original.Attributes().Where(a => a.Name.Namespace != Ns.R && a.Name.LocalName is not ("anchor" or "tooltip" or "tgtFrame")).Select(a => new XAttribute(a)));
        }

        if (link.Address is { Length: > 0 } address)
        {
            string? id = null;
            if (kept?.Original is { } keptOriginal && (string?)keptOriginal.Attribute(Ns.R + "id") is { } keptId
                && string.Equals(kept.PartName, currentPart, StringComparison.OrdinalIgnoreCase)
                && data!.Package.GetPart(currentPart)?.GetRelationship(keptId) is { External: true } relationship && relationship.Target == address)
            {
                id = keptId;
            }

            if (id is null)
            {
                id = package.NextRelationshipId(currentPart);
                package.AddRelationship(currentPart, id, OpcRelationshipTypes.Hyperlink, address, external: true);
            }

            element.SetAttributeValue(Ns.R + "id", id);
        }

        element.SetAttributeValue(Ns.W + "anchor", link.Anchor);
        element.SetAttributeValue(Ns.W + "tooltip", link.Tooltip);
        element.SetAttributeValue(Ns.W + "tgtFrame", link.Target);
        WriteInlines(link.Inlines, element);
        target.Add(element);
    }

    /// <summary>
    /// A drop-down list's or combo box's items as <c>w:listItem</c> elements: an item that <paramref name="read"/> has keeps
    /// its value, a new one is its own display text and value.
    /// </summary>
    private static IEnumerable<XElement> ListItems(ContentControlProperties properties, XElement? read)
    {
        Dictionary<string, XElement> items = new(StringComparer.Ordinal);
        if (read is not null)
        {
            foreach ((XElement element, string text) in read.Elements(Ns.W + "listItem").Zip(DocxReader.ListItems(read)))
            {
                items.TryAdd(text, element);
            }
        }

        return (properties.Items ?? []).Select(i => items.TryGetValue(i, out XElement? kept)
            ? new XElement(kept)
            : new XElement(Ns.W + "listItem", new XAttribute(Ns.W + "displayText", i), new XAttribute(Ns.W + "value", i)));
    }

    private static bool ItemsUnchanged(ContentControlProperties properties, XElement read)
    {
        return DocxReader.ListItems(read).SequenceEqual(properties.Items ?? [], StringComparer.Ordinal);
    }

    /// <summary>The kind a kept sdtPr child names, or null for a child that names none.</summary>
    private static ContentControlKind? KindOf(XElement element)
    {
        return element.Name.LocalName switch
        {
            "text" when element.Name.Namespace == Ns.W => ContentControlKind.PlainText,
            "date" => ContentControlKind.Date,
            "dropDownList" => ContentControlKind.DropDownList,
            "comboBox" => ContentControlKind.ComboBox,
            "docPartObj" or "docPartList" => ContentControlKind.BuildingBlockGallery,
            "checkbox" => ContentControlKind.CheckBox,
            "repeatingSection" when element.Name.Namespace == Ns.W15 => ContentControlKind.RepeatingSection,
            _ => null,
        };
    }

    private static XElement SdtProperties(ContentControlProperties properties, DocxExtension? kept, XElement? original)
    {
        List<XElement> children = [];
        if (properties.Title is { } title)
        {
            children.Add(DocxPropertyWriter.Val("alias", title));
        }

        if (properties.Tag is { } tag)
        {
            children.Add(DocxPropertyWriter.Val("tag", tag));
        }

        if (properties.LockContents || properties.LockControl)
        {
            children.Add(DocxPropertyWriter.Val("lock", (properties.LockControl, properties.LockContents) switch
            {
                (true, true) => "sdtContentLocked",
                (true, false) => "sdtLocked",
                _ => "contentLocked",
            }));
        }

        List<XElement> extras = kept?.UnknownProperties?.GetValueOrDefault("sdtPr") ?? [];
        if (properties.ShowingPlaceholder)
        {
            children.Add(new XElement(Ns.W + "showingPlcHdr"));
        }

        XElement? kindElement = extras.Find(e => KindOf(e) is not null);
        XElement? replaced = null;
        if (kindElement is not null && (KindOf(kindElement) != properties.Kind || (kindElement.Name.LocalName is "dropDownList" or "comboBox" && !ItemsUnchanged(properties, kindElement))))
        {
            // The kind or the items were changed: the model's are written, not the kept element.
            replaced = kindElement;
            extras = [.. extras.Where(e => e != kindElement)];
            kindElement = null;
        }

        if (kindElement is null)
        {
            switch (properties.Kind)
            {
                case ContentControlKind.PlainText:
                    children.Add(new XElement(Ns.W + "text"));
                    break;
                case ContentControlKind.Date:
                    children.Add(new XElement(Ns.W + "date"));
                    break;
                case ContentControlKind.DropDownList:
                    children.Add(new XElement(Ns.W + "dropDownList", ListItems(properties, replaced)));
                    break;
                case ContentControlKind.ComboBox:
                    children.Add(new XElement(Ns.W + "comboBox", ListItems(properties, replaced)));
                    break;
                case ContentControlKind.Picture:
                    children.Add(new XElement(Ns.W + "picture"));
                    break;
                case ContentControlKind.Group:
                    children.Add(new XElement(Ns.W + "group"));
                    break;
                case ContentControlKind.BuildingBlockGallery:
                    children.Add(new XElement(Ns.W + "docPartObj"));
                    break;
                case ContentControlKind.Citation:
                    children.Add(new XElement(Ns.W + "citation"));
                    break;
                case ContentControlKind.Bibliography:
                    children.Add(new XElement(Ns.W + "bibliography"));
                    break;
                case ContentControlKind.Equation:
                    children.Add(new XElement(Ns.W + "equation"));
                    break;
                case ContentControlKind.CheckBox:
                    children.Add(new XElement(Ns.W14 + "checkbox", new XElement(Ns.W14 + "checked", new XAttribute(Ns.W14 + "val", properties.IsChecked == true ? "1" : "0"))));
                    break;
                case ContentControlKind.RepeatingSection:
                    children.Add(new XElement(Ns.W15 + "repeatingSection"));
                    break;
            }
        }
        else if (properties.Kind == ContentControlKind.CheckBox && extras.Find(e => e.Name == Ns.W14 + "checkbox") is { } checkbox)
        {
            XElement copy = new(checkbox);
            extras = [.. extras.Where(e => e != checkbox)];
            copy.Element(Ns.W14 + "checked")?.SetAttributeValue(Ns.W14 + "val", properties.IsChecked == true ? "1" : "0");
            children.Add(copy);
        }

        // sdtPr has no schema sequence that matters to Word beyond rPr first; keep the original order where it can be found.
        children.AddRange(extras.Select(e => new XElement(e)));
        if (original?.Element(Ns.W + "sdtPr") is { } originalPr)
        {
            List<XName> order = [.. originalPr.Elements().Select(e => e.Name)];
            children = [.. children.Select((e, i) => (e, i)).OrderBy(x => order.IndexOf(x.e.Name) is int at && at >= 0 ? at : order.Count + x.i).Select(x => x.e)];
        }

        return new XElement(Ns.W + "sdtPr", children);
    }

    private void WriteNoteReference(Footnote note, DocxExtension? kept, XElement target, bool deleted)
    {
        bool endnote = note.Kind == NoteKind.Endnote;
        XElement reference = new(Ns.W + (endnote ? "endnoteReference" : "footnoteReference"), new XAttribute(Ns.W + "id", noteIds[note]));
        XElement run = new(Ns.W + "r");
        run.Add(kept?.RunProperties is { } rPr
            ? new XElement(rPr)
            : new XElement(Ns.W + "rPr", DocxPropertyWriter.Val("rStyle", endnote ? "EndnoteReference" : "FootnoteReference")));
        run.Add(reference);
        if (note.CustomMark is { } mark)
        {
            reference.SetAttributeValue(Ns.W + "customMarkFollows", "1");
            // Deleted text is w:delText, also a note's own mark (ECMA-376 Part 1, 17.3.3.7).
            run.Add(new XElement(Ns.W + (deleted ? "delText" : "t"), mark));
        }

        target.Add(run);
    }

    private void WriteIsland(Island island, DocxExtension? kept, XElement target, bool deleted)
    {
        // A copy can share its part only while nobody changed it, and only with an island of this file.
        if (island.NewChart
            || (island.IsChartCopy && (island.LoadedChart is { IsChanged: true } || editedChartParts.Contains(island.ChartPart!) || data?.Package.GetPart(island.ChartPart!.Name) != island.ChartPart)))
        {
            target.Add(RunWith(kept, WriteNewChart(island)));
            return;
        }

        if (island.Format != DocxExtension.Format || Parse(island.Markup) is not { } markup)
        {
            if (island.Kind == IslandKind.Math && island.Format != DocxExtension.Format)
            {
                if (OfficeMath.MathIslands.Tree(island) is { } tree)
                {
                    target.Add(OfficeMath.Omml.Write(tree));
                    return;
                }

                warnings.Add(ConversionWarningKind.DrawingDropped, "An equation that could not be read was saved as its text.");
            }

            if (island.Text.Length > 0)
            {
                target.Add(new XElement(Ns.W + "r", new XElement(Ns.W + (deleted ? "delText" : "t"), Text(island.Text))));
            }
            else if (island.Fallback is { Bytes.Length: > 0 } image)
            {
                // An object DOCX cannot hold as it is: the picture that stands for it.
                Picture stand = new(document, image, island.Width > 0 ? island.Width : 72, island.Height > 0 ? island.Height : 72) { Floating = island.Floating };
                target.Add(RunWith(kept, WritePicture(stand, null)));
            }
            else if (island.Kind != IslandKind.Other || island.Width > 0 || island.Height > 0)
            {
                warnings.Add(ConversionWarningKind.DrawingDropped, "An object from another format has no picture and was left out.");
            }

            return;
        }

        // An island brought over from another DOCX says itself whether it sat in a run.
        DocxExtension? source = kept ?? island.Extensions.Get<DocxExtension>(DocxExtension.Format);
        bool runLevel = source?.InRun ?? markup.Name.Namespace == Ns.W && markup.Name.LocalName is "drawing" or "pict" or "object" or "contentPart" or "ruby";

        // An island read from a markup compatibility choice goes back with every branch.
        XElement content = kept?.Original is { } original && MarkupCompatibility.IsAlternateContent(original) ? new XElement(original) : markup;
        content = kept is null && source is { Source: { } foreign } && foreign != data
            ? RebaseForeign(content, foreign, source.PartName)
            : Rebase(content, kept?.PartName, copy: false);
        target.Add(runLevel ? RunWith(kept, content) : content);
    }

    /// <summary>The chart parts this save replaced because their island's chart was edited.</summary>
    private readonly HashSet<OpcPart> editedChartParts = [];

    /// <summary>Gives a new part its own copies of what a part of the read file points at, and of what those point at.</summary>
    private void CopyRelatedParts(OpcPart from, string to, Dictionary<OpcPart, string> copied)
    {
        foreach (OpcRelationship related in from.Relationships)
        {
            if (related.External || data?.Package.GetPart(OpcPackage.ResolveTarget(from.Name, related.Target)) is not { } part)
            {
                package.AddRelationship(to, related.Id, related.Type, related.Target, related.External);
                continue;
            }

            if (!copied.TryGetValue(part, out string? name))
            {
                string stem = part.Name;
                int dot = stem.LastIndexOf('.');
                string extension = dot > stem.LastIndexOf('/') ? stem[dot..] : "";
                stem = stem[..^extension.Length].TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
                name = UniquePartName(stem, extension);
                copied[part] = name;
                package.AddPart(name, part.ContentType, part.Data);
                CopyRelatedParts(part, name, copied);
            }

            package.AddRelationship(to, related.Id, related.Type, RelationshipTarget(to, name), external: false);
        }
    }

    private XElement WriteNewChart(Island island)
    {
        bool extended = island.Chart!.IsExtended;
        string partName = UniquePartName(extended ? "/word/charts/chartEx" : "/word/charts/chart", ".xml");

        // A copy of a chart in this file has its own copies of the parts its part points at, such as its workbook, so that
        // editing one chart's data in Word leaves the other's alone; in another file it cannot have them.
        Chart chart = island.Chart!;
        if (island.ChartPart is { } from && data?.Package.GetPart(from.Name) == from)
        {
            CopyRelatedParts(from, partName, []);
        }
        else
        {
            chart = chart.WithoutRelatedParts();
        }

        package.AddPart(partName, extended ? Chart.ExtendedContentType : Chart.ContentType, chart.ToBytes());
        string relationship = package.NextRelationshipId(currentPart);
        package.AddRelationship(currentPart, relationship, extended ? Chart.ExtendedRelationship : Chart.Relationship, RelationshipTarget(currentPart, partName));
        long cx = (long)Math.Round(island.Width * 12700);
        long cy = (long)Math.Round(island.Height * 12700);
        int id = NextDrawingId();
        XElement graphic = new(
            Ns.A + "graphic",
            new XElement(
                Ns.A + "graphicData",
                new XAttribute("uri", extended ? ChartNs.ExtendedUri : ChartNs.ChartUri),
                extended
                    ? new XElement(ChartNs.Cx + "chart", new XAttribute(XNamespace.Xmlns + "cx", ChartNs.ExtendedUri), new XAttribute(XNamespace.Xmlns + "r", ChartNs.R.NamespaceName), new XAttribute(Ns.R + "id", relationship))
                    : new XElement(ChartNs.C + "chart", new XAttribute(XNamespace.Xmlns + "c", ChartNs.ChartUri), new XAttribute(XNamespace.Xmlns + "r", ChartNs.R.NamespaceName), new XAttribute(Ns.R + "id", relationship))));
        XElement drawing = new(Ns.W + "drawing", Frame(island.Floating, cx, cy, id, "Chart " + id, null, null, graphic));

        // Word reads a chart of a newer kind only behind a markup compatibility choice that names the kind's namespace.
        return !extended ? drawing : new XElement(
            MarkupCompatibility.Mc + "AlternateContent",
            new XAttribute(XNamespace.Xmlns + "mc", MarkupCompatibility.Mc.NamespaceName),
            new XElement(
                MarkupCompatibility.Mc + "Choice",
                new XAttribute(XNamespace.Xmlns + "cx1", Ns.Cx1.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "cx2", Ns.Cx2.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "cx4", Ns.Cx4.NamespaceName),
                new XAttribute("Requires", chart.Type switch { ChartType.Funnel => "cx2", ChartType.RegionMap => "cx4", _ => "cx1" }),
                drawing));
    }

    private XElement WritePicture(Picture picture, DocxExtension? kept)
    {
        if (!regenerate && kept?.Original is { } original && kept.Snapshot is PictureState state && state.Matches(picture)
            && string.Equals(kept.PartName, currentPart, StringComparison.OrdinalIgnoreCase))
        {
            return new XElement(original);
        }

        long cx = (long)Math.Round(picture.Width * 12700);
        long cy = (long)Math.Round(picture.Height * 12700);
        int id = NextDrawingId();
        XElement blip = new(Ns.A + "blip");
        if (picture.IsPdfPage && picture.Image.Bytes.Length > 0 && Layout.PictureDrawers.Portable(picture.Image) is { } png
            && !Layout.PictureDrawers.IsPdf(png.ContentType))
        {
            // A PDF picture: Word shows the PNG blip; the PDF stays beside it in Egap's own extension, which Word skips.
            blip.SetAttributeValue(Ns.R + "embed", MediaRelationship(picture.Fallback is { Bytes.Length: > 0 } stand ? stand : png));
            blip.Add(new XElement(Ns.A + "extLst", new XElement(
                Ns.A + "ext",
                new XAttribute("uri", Ns.EgapPdfExtension),
                new XElement(Ns.EgapPdf + "pdfBlip", new XAttribute(XNamespace.Xmlns + "egap", Ns.EgapPdf.NamespaceName),
                    new XAttribute(Ns.R + "embed", PdfRelationship(picture.Image)), new XAttribute("type", picture.Image.ContentType)))));
        }
        else if (picture.Image.Bytes.Length > 0 && picture.Image.ContentType == "image/svg+xml" && picture.Fallback is { Bytes.Length: > 0 } fallback)
        {
            // Word's form of an SVG picture: the raster stand-in as the blip, the SVG in an extension beside it.
            blip.SetAttributeValue(Ns.R + "embed", MediaRelationship(fallback));
            blip.Add(new XElement(Ns.A + "extLst", new XElement(
                Ns.A + "ext",
                new XAttribute("uri", "{96DAC541-7B7A-43D3-8B79-37D633B846F1}"),
                new XElement(Ns.Asvg + "svgBlip", new XAttribute(XNamespace.Xmlns + "asvg", Ns.Asvg.NamespaceName), new XAttribute(Ns.R + "embed", MediaRelationship(picture.Image))))));
        }
        else if (picture.Image.Bytes.Length > 0)
        {
            blip.SetAttributeValue(Ns.R + "embed", MediaRelationship(picture.Image));
        }
        else if (picture.SourceUrl is { } url)
        {
            string linkId = package.NextRelationshipId(currentPart);
            package.AddRelationship(currentPart, linkId, OpcRelationshipTypes.Image, url, external: true);
            blip.SetAttributeValue(Ns.R + "link", linkId);
        }

        XElement blipFill = new(Ns.Pic + "blipFill", blip);
        (double left, double top, double right, double bottom) = picture.Crop;
        if (left != 0 || top != 0 || right != 0 || bottom != 0)
        {
            XElement rect = new(Ns.A + "srcRect");
            foreach ((string name, double value) in (ReadOnlySpan<(string, double)>)[("l", left), ("t", top), ("r", right), ("b", bottom)])
            {
                if (value != 0)
                {
                    rect.SetAttributeValue(name, Math.Round(value * 100000).ToString(CultureInfo.InvariantCulture));
                }
            }

            blipFill.Add(rect);
        }

        blipFill.Add(new XElement(Ns.A + "stretch", new XElement(Ns.A + "fillRect")));
        XElement pic = new(
            Ns.Pic + "pic",
            new XElement(Ns.Pic + "nvPicPr", new XElement(Ns.Pic + "cNvPr", new XAttribute("id", id), new XAttribute("name", "Picture " + id)), new XElement(Ns.Pic + "cNvPicPr")),
            blipFill,
            new XElement(Ns.Pic + "spPr", new XElement(Ns.A + "xfrm", new XElement(Ns.A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(Ns.A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
                new XElement(Ns.A + "prstGeom", new XAttribute("prst", "rect"), new XElement(Ns.A + "avLst"))));
        XElement graphic = new(Ns.A + "graphic", new XElement(Ns.A + "graphicData", new XAttribute("uri", "http://schemas.openxmlformats.org/drawingml/2006/picture"), pic));
        return new XElement(Ns.W + "drawing", Frame(picture.Floating, cx, cy, id, "Picture " + id, picture.Title, picture.Description, graphic));
    }

    /// <summary>
    /// The blocks of a story inside the one being written, such as a text box: its fields are its own.
    /// </summary>
    private List<XElement> WriteStory(IEnumerable<Block> blocks)
    {
        List<bool>? outer = openFields;
        openFields = null;
        List<XElement> written = [.. WriteBlocks(blocks, ensureParagraph: true)];
        openFields = outer;
        return written;
    }

    private XElement WriteShape(Shape shape, DocxExtension? kept)
    {
        if (!regenerate && kept?.Original is { } original && ShapeUnchanged(shape, kept))
        {
            return new XElement(original);
        }

        // A shape whose own settings are as read keeps its markup (VML or DrawingML, every branch); only its text is new.
        if (kept is { Original: { } read, Snapshot: ShapeState state } && state == ShapeState.Of(shape)
            && string.Equals(kept.PartName, currentPart, StringComparison.OrdinalIgnoreCase))
        {
            XElement copy = new(read);
            List<XElement> contents = [.. copy.Descendants(Ns.W + "txbxContent").Where(c => !c.Ancestors(Ns.W + "txbxContent").Any())];
            if (shape.TextBox is { } textBox && contents.Count > 0)
            {
                // The text is written once and copied into the other branches. A box that holds another box keeps only the
                // first: a copy in each branch would double the file with every level.
                XElement first = contents[0];
                first.ReplaceNodes(WriteStory(textBox.Blocks));
                bool nested = textBox.Descendants<Shape>().Any(s => s.TextBox is not null);
                foreach (XElement content in contents.Skip(1))
                {
                    if (!nested)
                    {
                        content.ReplaceNodes(first.Elements());
                    }
                    else if (content.Ancestors(MarkupCompatibility.Mc + "Fallback").FirstOrDefault() is { } fallback && !first.Ancestors().Contains(fallback))
                    {
                        // A fallback with two boxes is met twice, and goes once.
                        if (fallback.Parent is not null)
                        {
                            fallback.Remove();
                        }
                    }
                    else
                    {
                        content.ReplaceNodes(new XElement(Ns.W + "p"));
                    }
                }

                return copy;
            }
        }

        long cx = (long)Math.Round(shape.WrittenWidth * 12700);
        long cy = (long)Math.Round(shape.Height * 12700);
        int id = NextDrawingId();
        XElement spPr = new(Ns.Wps + "spPr", new XElement(Ns.A + "xfrm", shape.Rotation != 0 ? new XAttribute("rot", Math.Round(shape.Rotation * 60000).ToString(CultureInfo.InvariantCulture)) : null,
            new XElement(Ns.A + "off", new XAttribute("x", 0), new XAttribute("y", 0)), new XElement(Ns.A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
            Geometry(shape, kept));
        spPr.Add(shape.Fill is { } fill ? new XElement(Ns.A + "solidFill", DrawingColor(fill)) : new XElement(Ns.A + "noFill"));
        spPr.Add(shape.Outline is { Style: not BorderStyle.None } outline
            ? new XElement(Ns.A + "ln", new XAttribute("w", Math.Round(outline.Width * 12700).ToString(CultureInfo.InvariantCulture)), new XElement(Ns.A + "solidFill", DrawingColor(outline.Color)))
            : new XElement(Ns.A + "ln", new XElement(Ns.A + "noFill")));
        if (shape.Shadow is { } shadow)
        {
            // An outer shadow: its offset as a distance and direction (clockwise from the right), its blur as the radius.
            double distance = Math.Sqrt((shadow.OffsetX * shadow.OffsetX) + (shadow.OffsetY * shadow.OffsetY));
            double direction = (Math.Atan2(shadow.OffsetY, shadow.OffsetX) * 180 / Math.PI + 360) % 360;
            XElement color = DrawingColor(shadow.Color);
            if (shadow.Opacity < 1)
            {
                color.Add(new XElement(Ns.A + "alpha", new XAttribute("val", Math.Round(Math.Clamp(shadow.Opacity, 0, 1) * 100000).ToString(CultureInfo.InvariantCulture))));
            }

            spPr.Add(new XElement(Ns.A + "effectLst", new XElement(Ns.A + "outerShdw",
                new XAttribute("blurRad", Math.Round(Math.Max(0, shadow.Blur) * 12700).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("dist", Math.Round(distance * 12700).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("dir", Math.Round(direction * 60000).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("algn", "ctr"), new XAttribute("rotWithShape", "0"), color)));
        }

        XElement wsp = new(Ns.Wps + "wsp", new XElement(Ns.Wps + "cNvSpPr"), spPr);
        if (shape.TextBox is { } box)
        {
            string previous = currentPart;
            wsp.Add(new XElement(Ns.Wps + "txbx", new XElement(Ns.W + "txbxContent", WriteStory(box.Blocks))));
            currentPart = previous;
        }

        XElement bodyPr = new(Ns.Wps + "bodyPr");
        if (shape.HasAutomaticWidth)
        {
            bodyPr.Add(new XAttribute("wrap", "none"));
        }

        if (shape.TextInsets is { } insets)
        {
            foreach ((string name, double value) in (ReadOnlySpan<(string, double)>)[("lIns", insets.Left), ("tIns", insets.Top), ("rIns", insets.Right), ("bIns", insets.Bottom)])
            {
                bodyPr.Add(new XAttribute(name, Math.Round(value * 12700).ToString(CultureInfo.InvariantCulture)));
            }
        }

        if (shape.TextVerticalAlignment != VerticalAlignment.Top)
        {
            bodyPr.Add(new XAttribute("anchor", shape.TextVerticalAlignment == VerticalAlignment.Center ? "ctr" : "b"));
        }

        if (shape.FitToText)
        {
            bodyPr.Add(new XElement(Ns.A + "spAutoFit"));
        }

        wsp.Add(bodyPr);
        XElement graphic = new(Ns.A + "graphic", new XElement(Ns.A + "graphicData", new XAttribute("uri", "http://schemas.microsoft.com/office/word/2010/wordprocessingShape"), wsp));
        return new XElement(Ns.W + "drawing", Frame(shape.Floating, cx, cy, id, "Shape " + id, shape.Title, shape.Description, graphic));
    }

    /// <summary>The shape's geometry: the file's own for a kind the model does not name, else the preset for its kind.</summary>
    private static XElement Geometry(Shape shape, DocxExtension? kept)
    {
        if (shape.Kind == ShapeKind.Other && kept?.Original?.Descendants(Ns.Wps + "spPr").FirstOrDefault() is { } spPr
            && (spPr.Element(Ns.A + "custGeom") ?? spPr.Element(Ns.A + "prstGeom")) is { } geometry)
        {
            return new XElement(geometry);
        }

        if (shape.CornerRadius > 0 && shape.Kind is ShapeKind.Rectangle or ShapeKind.RoundedRectangle)
        {
            // The radius as a share of the shorter side, in 100 000ths, as the roundRect preset's adj guide takes it.
            double shorter = Math.Max(0.01, Math.Min(shape.Width, shape.Height));
            int adj = (int)Math.Round(Math.Clamp(shape.CornerRadius / shorter, 0, 0.5) * 100000);
            return new XElement(Ns.A + "prstGeom", new XAttribute("prst", "roundRect"),
                new XElement(Ns.A + "avLst", new XElement(Ns.A + "gd", new XAttribute("name", "adj"), new XAttribute("fmla", "val " + adj.ToString(CultureInfo.InvariantCulture)))));
        }

        return new XElement(Ns.A + "prstGeom", new XAttribute("prst", shape.Kind switch
        {
            ShapeKind.RoundedRectangle => "roundRect",
            ShapeKind.Ellipse => "ellipse",
            ShapeKind.Line => "line",
            ShapeKind.Triangle => "triangle",
            ShapeKind.RightArrow => "rightArrow",
            ShapeKind.Other => "rect",
            _ => "rect",
        }), new XElement(Ns.A + "avLst"));
    }

    private bool ShapeUnchanged(Shape shape, DocxExtension kept)
    {
        if (!string.Equals(kept.PartName, currentPart, StringComparison.OrdinalIgnoreCase) || shape.Paragraph is not { } paragraph
            || Kept(paragraph) is not { } paragraphKept || paragraph.Version != paragraphKept.Version)
        {
            return false;
        }

        return shape.TextBox is not { } box || (Kept(box) is { } boxKept && box.Version == boxKept.Version
            && box.Descendants<Paragraph>().All(p => ParagraphUnchanged(p, currentPart)));
    }

    private static XElement DrawingColor(DocumentColor color)
    {
        return color.Kind switch
        {
            DocumentColorKind.Theme => new XElement(Ns.A + "schemeClr", Luminance(color), new XAttribute("val", color.Theme switch
            {
                ThemeColor.Dark1 => "tx1",
                ThemeColor.Light1 => "bg1",
                ThemeColor.Dark2 => "tx2",
                ThemeColor.Light2 => "bg2",
                ThemeColor.Hyperlink => "hlink",
                ThemeColor.FollowedHyperlink => "folHlink",
                _ => DocxPropertyWriter.ThemeColorName(color.Theme),
            })),
            DocumentColorKind.Rgb => new XElement(Ns.A + "srgbClr", new XAttribute("val", DocxPropertyWriter.Hex(color.Rgb))),
            _ => new XElement(Ns.A + "srgbClr", new XAttribute("val", "000000")),
        };
    }

    /// <summary>
    /// A theme colour's tint and shade as DrawingML's luminance changes, which move the colour's luminance as Word's tint and
    /// shade do: l(1 - shade)(1 - tint) + tint.
    /// </summary>
    private static IEnumerable<XElement> Luminance(DocumentColor color)
    {
        if (color.Tint <= 0 && color.Shade <= 0)
        {
            yield break;
        }

        static XAttribute Share(double value) => new("val", Math.Round(Math.Clamp(value, 0, 1) * 100000).ToString(CultureInfo.InvariantCulture));
        yield return new XElement(Ns.A + "lumMod", Share((1 - color.Shade) * (1 - color.Tint)));
        if (color.Tint > 0)
        {
            yield return new XElement(Ns.A + "lumOff", Share(color.Tint));
        }
    }

    /// <summary>Whether the part being written is the footnotes, the endnotes or the comments.</summary>
    private bool inNotes;

    /// <summary>The wp:inline or wp:anchor frame around a drawing's graphic.</summary>
    private XElement Frame(FloatingPlacement? floating, long cx, long cy, int id, string name, string? title, string? description, XElement graphic)
    {
        XElement docPr = new(Ns.Wp + "docPr", new XAttribute("id", id), new XAttribute("name", name));
        if (description is not null)
        {
            docPr.SetAttributeValue("descr", description);
        }

        if (title is not null)
        {
            docPr.SetAttributeValue("title", title);
        }

        XElement extent = new(Ns.Wp + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy));

        // Word allows no floating drawing in a footnote, endnote or comment, and hangs on one: there it is written in the line.
        if (floating is null || inNotes)
        {
            return new XElement(Ns.Wp + "inline", new XAttribute("distT", 0), new XAttribute("distB", 0), new XAttribute("distL", 0), new XAttribute("distR", 0),
                extent, docPr, new XElement(Ns.Wp + "cNvGraphicFramePr"), graphic);
        }

        static long Emu(double points) => (long)Math.Round(points * 12700);
        XElement anchor = new(
            Ns.Wp + "anchor",
            new XAttribute("distT", Emu(floating.DistanceTop)),
            new XAttribute("distB", Emu(floating.DistanceBottom)),
            new XAttribute("distL", Emu(floating.DistanceLeft)),
            new XAttribute("distR", Emu(floating.DistanceRight)),
            new XAttribute("simplePos", 0),
            new XAttribute("relativeHeight", Math.Clamp(floating.ZOrder, 0, uint.MaxValue)),
            new XAttribute("behindDoc", floating.Wrap == WrapMode.BehindText ? 1 : 0),
            new XAttribute("locked", floating.Locked ? 1 : 0),
            new XAttribute("layoutInCell", floating.LayoutInCell ? 1 : 0),
            new XAttribute("allowOverlap", floating.AllowOverlap ? 1 : 0),
            new XElement(Ns.Wp + "simplePos", new XAttribute("x", 0), new XAttribute("y", 0)),
            Position("positionH", floating.HorizontalAnchor switch
            {
                HorizontalAnchor.Page => "page",
                HorizontalAnchor.Margin => "margin",
                HorizontalAnchor.Character => "character",
                HorizontalAnchor.LeftMargin => "leftMargin",
                HorizontalAnchor.RightMargin => "rightMargin",
                HorizontalAnchor.InsideMargin => "insideMargin",
                HorizontalAnchor.OutsideMargin => "outsideMargin",
                _ => "column",
            }, floating.HorizontalAlignment, floating.HorizontalOffset, horizontal: true),
            Position("positionV", floating.VerticalAnchor switch
            {
                VerticalAnchor.Page => "page",
                VerticalAnchor.Margin => "margin",
                VerticalAnchor.Line => "line",
                VerticalAnchor.TopMargin => "topMargin",
                VerticalAnchor.BottomMargin => "bottomMargin",
                VerticalAnchor.InsideMargin => "insideMargin",
                VerticalAnchor.OutsideMargin => "outsideMargin",
                _ => "paragraph",
            }, floating.VerticalAlignment, floating.VerticalOffset, horizontal: false),
            extent,
            new XElement(Ns.Wp + "effectExtent", new XAttribute("l", 0), new XAttribute("t", 0), new XAttribute("r", 0), new XAttribute("b", 0)));
        string side = floating.WrapSide switch
        {
            WrapSide.Left => "left",
            WrapSide.Right => "right",
            WrapSide.Largest => "largest",
            _ => "bothSides",
        };
        anchor.Add(floating.Wrap switch
        {
            WrapMode.BehindText or WrapMode.InFrontOfText => new XElement(Ns.Wp + "wrapNone"),
            WrapMode.TopAndBottom => new XElement(Ns.Wp + "wrapTopAndBottom"),
            WrapMode.Tight or WrapMode.Through => new XElement(Ns.Wp + (floating.Wrap == WrapMode.Tight ? "wrapTight" : "wrapThrough"), new XAttribute("wrapText", side), Polygon(floating.WrapPolygon)),
            _ => new XElement(Ns.Wp + "wrapSquare", new XAttribute("wrapText", side)),
        });
        anchor.Add(docPr, new XElement(Ns.Wp + "cNvGraphicFramePr"), graphic);
        return anchor;

        static XElement Position(string name, string relativeFrom, FloatingAlignment alignment, double offset, bool horizontal)
        {
            XElement position = new(Ns.Wp + name, new XAttribute("relativeFrom", relativeFrom));
            if (alignment == FloatingAlignment.None)
            {
                position.Add(new XElement(Ns.Wp + "posOffset", Emu(offset)));
            }
            else
            {
                position.Add(new XElement(Ns.Wp + "align", alignment switch
                {
                    FloatingAlignment.Start => horizontal ? "left" : "top",
                    FloatingAlignment.Center => "center",
                    FloatingAlignment.End => horizontal ? "right" : "bottom",
                    FloatingAlignment.Inside => "inside",
                    _ => "outside",
                }));
            }

            return position;
        }

        static XElement Polygon(IReadOnlyList<(double X, double Y)>? points)
        {
            IReadOnlyList<(double X, double Y)> list = points is { Count: >= 3 } ? points : [(0, 0), (0, 1), (1, 1), (1, 0), (0, 0)];
            XElement polygon = new(Ns.Wp + "wrapPolygon", new XAttribute("edited", 0));
            for (int i = 0; i < list.Count; i++)
            {
                polygon.Add(new XElement(Ns.Wp + (i == 0 ? "start" : "lineTo"), new XAttribute("x", Math.Round(list[i].X * 21600)), new XAttribute("y", Math.Round(list[i].Y * 21600))));
            }

            return polygon;
        }
    }

    /// <summary>The relationship id, from the part being written, of a media part holding a PDF picture's file, written once for all its pages.</summary>
    private string PdfRelationship(ImageData image)
    {
        ImageData file = new(image.Bytes, "application/pdf");
        if (!media.TryGetValue(file, out string? partName))
        {
            partName = UniquePartName("/word/media/document", ".pdf");
            package.AddPart(partName, "application/pdf", image.Bytes.ToArray());
            writtenParts.Add(partName);
            media[file] = partName;
        }

        string id = package.NextRelationshipId(currentPart);
        package.AddRelationship(currentPart, id, Ns.EgapPdfRelationship, RelationshipTarget(currentPart, partName));
        return id;
    }

    /// <summary>The relationship id, from the part being written, of a media part holding <paramref name="image"/>.</summary>
    private string MediaRelationship(ImageData image)
    {
        image = Layout.PictureDrawers.Portable(image);
        if (!media.TryGetValue(image, out string? partName))
        {
            string extension = image.ContentType switch
            {
                "image/png" => ".png",
                "image/jpeg" => ".jpeg",
                "image/gif" => ".gif",
                "image/bmp" => ".bmp",
                "image/tiff" => ".tiff",
                "image/x-emf" => ".emf",
                "image/x-wmf" => ".wmf",
                "image/svg+xml" => ".svg",
                "image/webp" => ".webp",
                _ when Layout.PictureDrawers.IsEps(image.ContentType) => ".eps",
                _ => ".bin",
            };
            partName = UniquePartName("/word/media/image", extension);
            package.AddPart(partName, image.ContentType, image.Bytes.ToArray());
            writtenParts.Add(partName);
            media[image] = partName;
        }

        string id = package.NextRelationshipId(currentPart);
        package.AddRelationship(currentPart, id, OpcRelationshipTypes.Image, RelationshipTarget(currentPart, partName));
        return id;
    }
}
