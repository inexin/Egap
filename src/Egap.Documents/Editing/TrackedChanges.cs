using System.Collections;

using Egap.Documents.Docx;

namespace Egap.Documents;

/// <summary>What part of a node a <see cref="TrackedChange"/> is about.</summary>
public enum TrackedChangeTarget
{
    /// <summary>The node itself: an inline inserted, deleted or moved.</summary>
    Node,

    /// <summary>A paragraph's mark: inserted or deleted (a deleted mark joins the paragraph to the next).</summary>
    ParagraphMark,

    /// <summary>A table row, inserted or deleted.</summary>
    Row,

    /// <summary>A run's or paragraph's formatting.</summary>
    Format,
}

/// <summary>
/// One tracked change in a document (Phase 6 design Q8): a <see cref="Revision"/> or <see cref="FormatRevision"/> on a node,
/// which can be accepted or rejected on its own.
/// </summary>
public sealed class TrackedChange
{
    internal TrackedChange(Node node, TrackedChangeTarget target)
    {
        Node = node;
        Target = target;
    }

    /// <summary>The node the change is on.</summary>
    public Node Node { get; }

    /// <summary>What part of the node it is about.</summary>
    public TrackedChangeTarget Target { get; }

    /// <summary>The insertion, deletion or move; null for a format change.</summary>
    public Revision? Revision => Target switch
    {
        TrackedChangeTarget.Node => ((Inline)Node).Revision,
        TrackedChangeTarget.ParagraphMark => ((Paragraph)Node).MarkRevision,
        TrackedChangeTarget.Row => ((Row)Node).Revision,
        _ => null,
    };

    /// <summary>The format change; null for an insertion, deletion or move.</summary>
    public FormatRevision? FormatRevision => Target == TrackedChangeTarget.Format
        ? Node switch { Run run => run.FormatRevision, Paragraph paragraph => paragraph.FormatRevision, _ => null }
        : null;

    /// <summary>Who made the change.</summary>
    public string Author => Revision?.Author ?? FormatRevision?.Author ?? "";

    /// <summary>When, if known.</summary>
    public DateTimeOffset? Date => Revision?.Date ?? FormatRevision?.Date;

    /// <summary>Makes the change part of the document: inserted content stays, deleted content goes, new formatting stays.</summary>
    public void Accept()
    {
        Apply(accept: true);
    }

    /// <summary>Undoes the change: inserted content goes, deleted content stays, the old formatting comes back.</summary>
    public void Reject()
    {
        Apply(accept: false);
    }

    private void Apply(bool accept)
    {
        switch (Target)
        {
            case TrackedChangeTarget.Node when Node is Inline inline && inline.Revision is { } revision:
                if (revision.Removes == accept)
                {
                    inline.Remove();
                }
                else
                {
                    inline.Revision = accept ? null : revision.Insertion;
                }

                break;
            case TrackedChangeTarget.Row when Node is Row row && row.Revision is { } revision:
                if (revision.Removes == accept)
                {
                    Table? owner = row.Table;
                    row.Remove();
                    if (owner is { Rows.Count: 0 })
                    {
                        // A table whose last row goes goes with it.
                        owner.Remove();
                    }
                }
                else
                {
                    row.Revision = accept ? null : revision.Insertion;
                }

                break;
            case TrackedChangeTarget.ParagraphMark when Node is Paragraph paragraph && paragraph.MarkRevision is { } revision:
                paragraph.MarkRevision = !accept && revision.Removes ? revision.Insertion : null;
                if (revision.Removes == accept)
                {
                    JoinWithNext(paragraph);
                }

                break;
            case TrackedChangeTarget.Format when Node is Run run && run.FormatRevision is { } change:
                if (!accept)
                {
                    run.Format.ClearFormatting();
                    run.Format.Apply(change.OldFormat);
                    if (change.StyleChanged)
                    {
                        run.Style = (CharacterStyle?)change.OldStyle;
                    }
                }

                run.FormatRevision = null;
                break;
            case TrackedChangeTarget.Format when Node is Paragraph paragraph && paragraph.FormatRevision is { } change:
                if (!accept)
                {
                    paragraph.Format.ClearFormatting();
                    paragraph.Format.Apply(change.OldFormat);
                    if (change.StyleChanged)
                    {
                        paragraph.Style = (ParagraphStyle?)change.OldStyle;
                    }
                }

                paragraph.FormatRevision = null;
                break;
        }
    }

    /// <summary>
    /// Removes a paragraph's mark: its inlines move to the start of the next paragraph, which keeps its own formatting, as when
    /// a paragraph mark is deleted in Word. A paragraph with no next paragraph in its container (the last one, or one before a
    /// table) stays, unless it is empty and not alone in its container: then it goes. Bookmarks and range ends do not count
    /// as content; they move to the end of the paragraph before, or the paragraph stays for them when there is none. A mark
    /// that ends a section takes the section break with it: the section's content joins the next section.
    /// </summary>
    private static void JoinWithNext(Paragraph paragraph)
    {
        if (paragraph.NextSibling is null && paragraph.Parent is Body { Section: { NextSibling: Section following } section } body)
        {
            // The mark ends a section: its break goes with it, and the section's content joins the next section, which keeps
            // its own page setup and headers, as when a section break is deleted in Word.
            List<Block> blocks = [.. body.Blocks];
            body.Blocks.Clear();
            for (int i = 0; i < blocks.Count; i++)
            {
                following.Body.Blocks.Insert(i, blocks[i]);
            }

            section.Remove();
        }

        if (paragraph.NextSibling is not Paragraph next)
        {
            if (paragraph.NextSibling is null && paragraph.PreviousSibling is null)
            {
                return;
            }

            if (paragraph.Inlines.Count == 0)
            {
                paragraph.Remove();
            }
            else if (paragraph.PreviousSibling is Paragraph previous && paragraph.Inlines.All(IsMarker))
            {
                List<Inline> markers = [.. paragraph.Inlines];
                paragraph.Inlines.Clear();
                foreach (Inline marker in markers)
                {
                    previous.Inlines.Add(marker);
                }

                paragraph.Remove();
            }

            return;
        }

        List<Inline> inlines = [.. paragraph.Inlines];
        paragraph.Inlines.Clear();
        for (int i = 0; i < inlines.Count; i++)
        {
            next.Inlines.Insert(i, inlines[i]);
        }

        paragraph.Remove();
    }

    private static bool IsMarker(Inline inline)
    {
        return inline is BookmarkStart or BookmarkEnd or CommentRangeStart or CommentRangeEnd or EditableRangeStart or EditableRangeEnd;
    }
}

/// <summary>A document's tracked changes in document order, to read, accept or reject.</summary>
public sealed class TrackedChangeCollection : IEnumerable<TrackedChange>
{
    private readonly Document document;

    internal TrackedChangeCollection(Document document)
    {
        this.document = document;
    }

    /// <summary>How many tracked changes the document has.</summary>
    public int Count => Find().Count();

    /// <summary>
    /// Accepts every change. A document read from DOCX can hold tracked changes these do not list, such as a table's or a
    /// section's properties, inserted or deleted cells and a paragraph mark's formatting (loading warns of them): those are
    /// accepted too, the cells tracked as deleted going at once and the rest of their markup when the document is saved as
    /// DOCX. They are not counted.
    /// </summary>
    /// <returns>How many of the listed changes were accepted.</returns>
    public int AcceptAll()
    {
        int accepted = ApplyAll(accept: true);
        document.UnlistedChangesAccepted = true;
        RemoveDeletedCells();
        return accepted;
    }

    /// <summary>
    /// Rejects every change. Tracked changes of DOCX that these do not list stay as they are: the old properties of a
    /// table, row, cell or section are not restored.
    /// </summary>
    /// <returns>How many changes were rejected.</returns>
    public int RejectAll()
    {
        return ApplyAll(accept: false);
    }

    /// <summary>
    /// The changes in document order, as they were when the walk started, so each can be accepted or rejected as it comes.
    /// </summary>
    public IEnumerator<TrackedChange> GetEnumerator()
    {
        return Find().ToList().GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    private int ApplyAll(bool accept)
    {
        // Format changes first, then inline and row changes from the end, then paragraph marks from the end, so removing nodes
        // and joining paragraphs moves nothing still to do, and a paragraph whose content all went is empty when its mark goes.
        List<TrackedChange> changes = [.. Find()];
        foreach (TrackedChange change in changes.Where(c => c.Target == TrackedChangeTarget.Format))
        {
            Do(change, accept);
        }

        foreach (TrackedChange change in Enumerable.Reverse(changes).Where(c => c.Target is TrackedChangeTarget.Node or TrackedChangeTarget.Row))
        {
            Do(change, accept);
        }

        foreach (TrackedChange change in Enumerable.Reverse(changes).Where(c => c.Target == TrackedChangeTarget.ParagraphMark))
        {
            Do(change, accept);
        }

        return changes.Count;
    }

    private void RemoveDeletedCells()
    {
        List<Cell> deleted = [.. document.Descendants<Cell>().Where(cell =>
            cell.Extensions.Get<DocxExtension>(DocxExtension.Format)?.UnknownProperties?.GetValueOrDefault("tcPr") is { } kept
            && kept.Exists(e => e.Name == Ns.W + "cellDel"))];
        foreach (Cell cell in deleted)
        {
            if (cell.Parent is not Row row)
            {
                continue;
            }

            Table? table = row.Table;
            cell.Remove();
            if (row.Cells.Count == 0)
            {
                row.Remove();
                if (table is { Rows.Count: 0 })
                {
                    table.Remove();
                }
            }
        }
    }

    private static void Do(TrackedChange change, bool accept)
    {
        if (accept)
        {
            change.Accept();
        }
        else
        {
            // Rejecting a deletion of inserted content leaves the insertion, which is rejected too.
            bool insertedToo = change.Revision?.Insertion is not null;
            change.Reject();
            if (insertedToo)
            {
                change.Reject();
            }
        }
    }

    private IEnumerable<TrackedChange> Find()
    {
        foreach (Node node in document.Descendants())
        {
            switch (node)
            {
                case Run { FormatRevision: not null } run:
                    yield return new TrackedChange(run, TrackedChangeTarget.Format);
                    break;
                case Paragraph { FormatRevision: not null } paragraph:
                    yield return new TrackedChange(paragraph, TrackedChangeTarget.Format);
                    break;
            }

            switch (node)
            {
                case Inline { Revision: not null } inline:
                    yield return new TrackedChange(inline, TrackedChangeTarget.Node);
                    break;
                case Row { Revision: not null } row:
                    yield return new TrackedChange(row, TrackedChangeTarget.Row);
                    break;
            }
        }

        // Paragraph marks come after the paragraph's content in document order.
        foreach (Paragraph paragraph in document.Descendants<Paragraph>())
        {
            if (paragraph.MarkRevision is not null)
            {
                yield return new TrackedChange(paragraph, TrackedChangeTarget.ParagraphMark);
            }
        }
    }
}
