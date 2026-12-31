using System.Globalization;

using Egap.Pdf.Objects;

namespace Egap.Pdf.Redaction;

/// <summary>
/// Removes what redaction areas cover from one content stream (Phase 5 design Q9): it walks the content once to find each
/// glyph, path, shading, image and form the areas reach, then writes the content again without them. A glyph goes when its
/// box overlaps an area, and the glyphs around it keep their places through TJ displacements; a path goes by the paths
/// option; a shading and a pattern-filled path are clipped to leave the areas out, unless paths are left as they are; a form
/// the areas reach is redacted in a copy of its own, or removed when that cannot be done. Marked content that lost
/// something no longer repeats it in words. Areas are in the space the walk starts in, the page's default user space. For
/// sanitising (design Q10), <c>visible</c> says which optional content shows, and glyphs of the rest go too.
/// </summary>
internal sealed class ContentRedactor(PdfDocument document, IReadOnlyList<PdfRectangle> areas, IReadOnlyList<PdfRgbColor?> fills, PdfRedactionOptions options, RedactionCounters counters, Func<PdfDictionary, bool>? visible = null)
{
    /// <summary>The most tiles of a pattern looked at one by one; a pattern painted over more is redacted as a whole cell.</summary>
    private const int MaxTiles = 16;

    /// <summary>The first whole number (2^53) a <see cref="double"/> cannot count past by ones.</summary>
    private const double MaxExactWhole = 9_007_199_254_740_992;

    /// <summary>Exactly which glyphs go and what takes their place; null for the glyphs the areas cover.</summary>
    public TextEdit? Edit { get; init; }

    /// <summary>The box what is redacted can be seen in, or null when that is not known.</summary>
    public PdfRectangle? Visible { get; set; }

    private List<List<PdfRectangle>>? apart;

    /// <summary>The forms being redacted, so one that draws itself is not entered again.</summary>
    private readonly HashSet<PdfStream> open = new(ReferenceEqualityComparer.Instance);

    /// <summary>What became of each form already redacted, by where and how it was drawn.</summary>
    private readonly Dictionary<FormKey, FormResult> done = [];

    /// <summary>
    /// Redacts content drawn with <paramref name="resources"/>, starting in <paramref name="state"/>; null when nothing was
    /// covered. <paramref name="owner"/> is the page or form dictionary whose marked content the structure tree names.
    /// </summary>
    public PdfContent? Redact(PdfContent content, PdfDictionary? resources, PdfGraphicsState state, PdfDictionary owner, int depth)
    {
        // Only in a page's own content can a fill be told to show; in forms and patterns it never counts as shown.
        Recorder recorder = new(areas, options, visible) { Edit = Edit, VisibleBox = depth == 0 ? Visible : null };
        PdfMatrix initial = state.Matrix;
        recorder.Walk(content, resources, state, document.Options);

        // A tiling pattern under an area holds what it draws in the file, so a copy of it redacted takes its place.
        HashSet<int> painted = RedactPatterns(recorder.Patterns, resources, initial, depth);

        // So does a soft mask's group, which shows through what is painted under it.
        (Dictionary<int, PdfName> states, HashSet<int> masked) = RedactMasks(recorder, content, resources, depth);
        if (!recorder.Touched && painted.Count == 0 && states.Count == 0)
        {
            return null;
        }

        PdfContent result = new();
        Dictionary<int, List<GlyphHit>> text = recorder.Glyphs.GroupBy(g => g.Operation).ToDictionary(g => g.Key, g => g.ToList());
        HashSet<int> removed = [];
        foreach ((int start, int end) in recorder.RemovedPaths)
        {
            for (int i = start; i <= end; i++)
            {
                removed.Add(i);
            }
        }

        // A clip that leaves the areas out goes before the first operator of a path, as nothing else may stand inside one.
        Dictionary<int, (int End, PdfMatrix Matrix)> excluded = [];
        foreach ((int end, (int start, PdfMatrix matrix)) in recorder.Excluded)
        {
            excluded[start] = (end, matrix);
        }

        // What is taken out, for the marked content around it, and where each sequence's BDC went.
        HashSet<int> changed = [.. removed, .. recorder.HiddenOperations, .. painted, .. masked];
        Dictionary<int, int> sequences = [];
        HashSet<int> moved = [];
        int closing = -1;
        (int First, int Last, bool EvenOdd)? clip = null;

        counters.Paths += recorder.RemovedPaths.Count + recorder.ClipOnly.Count;
        for (int i = 0; i < content.Count; i++)
        {
            PdfOperation operation = At(i);
            if (removed.Contains(i) || moved.Contains(i))
            {
                continue;
            }

            if (excluded.TryGetValue(i, out (int End, PdfMatrix Matrix) exclusion))
            {
                // A shading or a pattern fill reaching the areas: drawn inside a clip that leaves them out.
                closing = exclusion.End;
                for (int j = i; j < closing; j++)
                {
                    // State set between a path's operators is moved ahead of the q, so it still holds after the Q.
                    if (!IsPathOperator(content[j].Operator) && content[j].Operator is not ("BDC" or "BMC" or "EMC"))
                    {
                        result.Add(At(j));
                        moved.Add(j);
                    }
                }

                result.Add(new PdfOperation("q"));
                result.AddRange(ExclusionClip(exclusion.Matrix));
                if (recorder.Clips.TryGetValue(closing, out bool evenOdd))
                {
                    clip = (i, closing, evenOdd);
                }

                if (moved.Contains(i))
                {
                    continue;
                }
            }

            if (recorder.ClipOnly.TryGetValue(i, out string? clipOperator))
            {
                // The path also set a clip: the clip stays, the painting goes.
                result.Add(new PdfOperation(clipOperator));
                result.Add(new PdfOperation("n"));
                changed.Add(i);
                continue;
            }

            if (i == closing)
            {
                result.Add(operation);
                result.Add(new PdfOperation("Q"));
                if (clip is { } again)
                {
                    // The Q undid the path's own clip, so the path sets it once more.
                    for (int j = again.First; j < again.Last; j++)
                    {
                        if (IsPathOperator(content[j].Operator) && content[j].Operator is not ("W" or "W*"))
                        {
                            result.Add(content[j]);
                        }
                    }

                    if (operation.Operator is "s" or "b" or "b*")
                    {
                        result.Add(new PdfOperation("h"));
                    }

                    result.Add(new PdfOperation(again.EvenOdd ? "W*" : "W"));
                    result.Add(new PdfOperation("n"));
                    clip = null;
                }

                closing = -1;
                continue;
            }

            if (text.TryGetValue(i, out List<GlyphHit>? glyphs) && glyphs.Any(g => g.Covered))
            {
                counters.Glyphs += glyphs.Count(g => g.Covered);
                result.AddRange(RewriteText(operation, glyphs));
                changed.Add(i);
                continue;
            }

            if (recorder.Forms.TryGetValue(i, out FormHit? form))
            {
                FormResult redactedForm = RedactForm(form, resources, depth);
                if (redactedForm.Removed)
                {
                    changed.Add(i);
                    continue;
                }

                if (redactedForm.Copy is PdfReference copy && resources is not null)
                {
                    counters.Replaced(form.Form, copy);
                    result.Add(new PdfOperation("Do", AddXObject(resources, copy, form.Name.Value)));
                    changed.Add(i);
                    continue;
                }
            }

            if (recorder.Images.TryGetValue(i, out ImageHit? image))
            {
                if (options.Images == PdfRedactImages.Remove)
                {
                    counters.Images++;
                    changed.Add(i);
                    continue;
                }

                PdfStream? redactedImage;
                try
                {
                    redactedImage = options.Images == PdfRedactImages.Pixels ? ImageRedactor.Redact(document, image.Image, image.Matrix, areas, fills) : null;
                }
                catch (PdfException)
                {
                    // A covered image that cannot be decoded cannot have its pixels redacted, so it goes whole.
                    counters.Images++;
                    changed.Add(i);
                    continue;
                }

                if (redactedImage is not null && resources is not null)
                {
                    // Inline images too become XObjects of their own: an inline image cannot be written back in place.
                    counters.Images++;
                    PdfReference replacement = document.Objects.Add(redactedImage);
                    if (image.Image.Stream is PdfStream original)
                    {
                        counters.Replaced(original, replacement);
                    }

                    result.Add(new PdfOperation("Do", AddXObject(resources, replacement, image.Name?.Value ?? "Im")));
                    changed.Add(i);
                    continue;
                }
            }

            if (operation.Operator == "BDC")
            {
                sequences[i] = result.Count;
            }

            result.Add(operation);
        }

        Untag(content, resources, owner, changed, sequences, result);
        return result;

        // The operation, or for a gs whose soft mask was redacted the one that sets the redacted copy.
        PdfOperation At(int index) => states.TryGetValue(index, out PdfName? state) ? new PdfOperation("gs", state) : content[index];
    }

    /// <summary>
    /// Redacts the group of each soft mask that something under an area is painted with, in a copy set by a graphics state of
    /// its own; a group that cannot be redacted becomes an empty one. Returns the <c>gs</c> operations to replace, with the
    /// graphics state each now names, and the operations painted through a mask that lost something.
    /// </summary>
    private (Dictionary<int, PdfName> States, HashSet<int> Painted) RedactMasks(Recorder recorder, PdfContent content, PdfDictionary? resources, int depth)
    {
        Dictionary<int, PdfName> states = [];
        HashSet<int> painted = [];
        if (resources is null || recorder.Masked is null)
        {
            return (states, painted);
        }

        int added = 0;
        foreach (((PdfDictionary mask, PdfMatrix matrix) set, List<int> marks) in recorder.Masked)
        {
            // A mask set outside this content is the outer content's to redact.
            if (recorder.MaskSets?.GetValueOrDefault(set) is not List<int> operations || set.mask.Get("G")?.Resolve() is not PdfStream group)
            {
                continue;
            }

            PdfMatrix placed = (PdfMatrix.FromArray(group.Dictionary.Get<PdfArray>("Matrix")) ?? PdfMatrix.Identity) * set.matrix;
            FormResult redacted = RedactForm(new FormHit(group, PdfName.Get("G"), new PdfGraphicsState(placed)), resources, depth);
            if (redacted.Copy is null && !redacted.Removed)
            {
                continue;
            }

            PdfReference copy = redacted.Copy ?? EmptyGroup(group);
            painted.UnionWith(marks);
            Dictionary<PdfName, PdfName> named = [];
            foreach (int operation in operations)
            {
                if (content[operation].GetName(0) is not PdfName name)
                {
                    continue;
                }

                if (!named.TryGetValue(name, out PdfName? own))
                {
                    if (resources.Get<PdfDictionary>("ExtGState")?.Get<PdfDictionary>(name) is not PdfDictionary state)
                    {
                        continue;
                    }

                    PdfDictionary replaced = state.Clone();
                    PdfDictionary replacedMask = set.mask.Clone();
                    replacedMask["G"] = copy;
                    replaced["SMask"] = replacedMask;
                    PdfDictionary entries = ContentGraph.OwnCategory(resources, "ExtGState");
                    do
                    {
                        own = PdfName.Get(string.Create(CultureInfo.InvariantCulture, $"{name.Value}R{added++}"));
                    }
                    while (entries.Get(own) is not null);

                    entries[own] = replaced;
                    named[name] = own;
                }

                states[operation] = own;
            }
        }

        return (states, painted);
    }

    private PdfReference EmptyGroup(PdfStream group)
    {
        PdfStream empty = new(group.Dictionary.Clone());
        foreach (string key in (string[])["Filter", "DecodeParms", "Resources", "Metadata", "PieceInfo"])
        {
            empty.Dictionary.Remove(key);
        }

        empty.SetDecodedBytes([]);
        return document.Objects.Add(empty);
    }

    /// <summary>
    /// For each operation of the content that shows text, the operations that move as far and show none: a <c>TJ</c> of
    /// displacements, so text after it stays where it was.
    /// </summary>
    public static Dictionary<int, List<PdfOperation>> WithoutText(PdfDocument document, PdfContent content, PdfDictionary? resources)
    {
        Recorder recorder = new([], PdfRedactionOptions.Default, null);
        recorder.Walk(content, resources, new PdfGraphicsState(PdfMatrix.Identity), document.Options);
        return recorder.Glyphs.GroupBy(g => g.Operation).ToDictionary(g => g.Key, g => RewriteText(content[g.Key], [.. g.Select(h => h with { Covered = true })]));
    }

    /// <summary>The box the state's clips leave, or null when none bounds it.</summary>
    private static PdfRectangle? ClipBounds(PdfGraphicsState state)
    {
        PdfRectangle? all = null;
        foreach (PdfClipPath clip in state.Clips)
        {
            if (clip.Path.GetBounds(clip.Matrix) is PdfRectangle b)
            {
                all = all is PdfRectangle a
                    ? new PdfRectangle(Math.Max(a.Left, b.Left), Math.Max(a.Bottom, b.Bottom), Math.Min(a.Right, b.Right), Math.Min(a.Top, b.Top))
                    : b;
            }
        }

        return all;
    }

    private static bool IsPathOperator(string op)
    {
        return op is "m" or "l" or "c" or "v" or "y" or "h" or "re" or "W" or "W*";
    }

    /// <summary>
    /// Marked content that lost something no longer repeats it: its <c>/ActualText</c>, <c>/Alt</c> and <c>/E</c> go (a
    /// named property list is written out without them), and its <c>/MCID</c> is noted for the structure tree.
    /// </summary>
    private void Untag(PdfContent content, PdfDictionary? resources, PdfDictionary owner, HashSet<int> changed, Dictionary<int, int> sequences, PdfContent result)
    {
        if (changed.Count == 0)
        {
            return;
        }

        Stack<int> around = new();
        HashSet<int> touched = [];
        for (int i = 0; i < content.Count; i++)
        {
            switch (content[i].Operator)
            {
                case "BDC" or "BMC":
                    around.Push(i);
                    break;
                case "EMC":
                    around.TryPop(out _);
                    break;
                default:
                    if (changed.Contains(i))
                    {
                        // Innermost first: once one is noted, so are those around it.
                        foreach (int sequence in around)
                        {
                            if (!touched.Add(sequence))
                            {
                                break;
                            }
                        }
                    }

                    break;
            }
        }

        foreach (int sequence in touched)
        {
            PdfOperation begin = content[sequence];
            if (begin.Operator != "BDC" || begin.Operands.Count < 2)
            {
                continue;
            }

            PdfDictionary? properties = begin.Operands[1] switch
            {
                PdfDictionary inline => inline,
                PdfName name => resources?.Get<PdfDictionary>("Properties")?.Get<PdfDictionary>(name),
                _ => null,
            };
            // A sequence marked only to carry associated files (14.13) goes on as plain marked content.
            bool files = begin.Operands[0] is PdfName { Value: "AF" } && properties?.ContainsKey("MCID") != true;
            if (files && sequences.TryGetValue(sequence, out int plain))
            {
                result[plain] = new PdfOperation("BMC", begin.Operands[0]);
                continue;
            }

            if (properties is null)
            {
                continue;
            }

            if (properties.GetInt("MCID") is long mcid and >= 0 and <= int.MaxValue)
            {
                counters.Tags.Add((owner, (int)mcid));
            }

            if (StructureCleanup.HoldsContent(properties) && sequences.TryGetValue(sequence, out int at))
            {
                PdfDictionary stripped = properties.Clone();
                StructureCleanup.StripAll(stripped);
                result[at] = new PdfOperation("BDC", begin.Operands[0], stripped);
            }
        }
    }

    /// <summary>
    /// The text operation without its covered glyphs: one <c>TJ</c> whose displacements stand where the removed glyphs were,
    /// so every kept glyph stays where it was. <c>'</c> and <c>"</c> keep their line move and spacing as operations of their own.
    /// </summary>
    /// <summary>How far showing a glyph moves the text position (9.4.4), in the thousandths of the font size TJ counts in.</summary>
    internal static double Advance(PdfGraphicsState state, PdfFont metrics, PdfGlyph glyph)
    {
        double spacing = state.CharacterSpacing + (glyph.IsWordSpace ? state.WordSpacing : 0);
        if (metrics.GetVerticalMetrics(glyph.Code) is { } vertical)
        {
            return state.FontSize == 0 ? 0 : ((vertical.Advance / 1000 * state.FontSize) + spacing) / state.FontSize * 1000;
        }

        return state.FontSize == 0 ? glyph.Width : glyph.Width + (spacing / state.FontSize * 1000);
    }

    /// <summary>How far showing a string of codes moves the text position, in TJ units.</summary>
    private static double Advance(PdfGraphicsState state, PdfFont metrics, byte[] codes)
    {
        double advance = 0;
        for (int i = 0; i < codes.Length;)
        {
            int code = metrics.ReadCode(codes, i, out int length);
            i += length;
            advance += Advance(state, metrics, new PdfGlyph(code, length, metrics.GetWidth(code), PdfMatrix.Identity, length == 1 && code == 32));
        }

        return advance;
    }

    private static List<PdfOperation> RewriteText(PdfOperation operation, List<GlyphHit> glyphs)
    {
        List<PdfOperation> result = [];
        List<PdfObject> items;
        switch (operation.Operator)
        {
            case "TJ" when operation.Operands is [PdfArray array]:
                items = [.. array.Select(i => i.Resolve())];
                break;
            case "Tj" when operation.Operands is [PdfString single]:
                items = [single];
                break;
            case "'" when operation.Operands is [PdfString quoted]:
                result.Add(new PdfOperation("T*"));
                items = [quoted];
                break;
            case "\"" when operation.Operands is [var wordSpacing, var characterSpacing, PdfString quoted2]:
                result.Add(new PdfOperation("Tw", wordSpacing));
                result.Add(new PdfOperation("Tc", characterSpacing));
                result.Add(new PdfOperation("T*"));
                items = [quoted2];
                break;
            default:
                return [operation];
        }

        PdfArray rewritten = [];
        int next = 0;
        bool hex = false;
        double pending = 0;
        List<byte> kept = [];

        void FlushKept()
        {
            if (kept.Count > 0)
            {
                rewritten.Add(PdfString.FromBytes([.. kept], hex));
                kept.Clear();
            }
        }

        void FlushPending()
        {
            if (pending != 0)
            {
                rewritten.Add(new PdfReal(pending));
                pending = 0;
            }
        }

        foreach (PdfObject item in items)
        {
            if (item is PdfInteger or PdfReal)
            {
                FlushKept();
                pending += item is PdfInteger integer ? integer.Value : ((PdfReal)item).Value;
                continue;
            }

            if (item is not PdfString text)
            {
                continue;
            }

            hex = text.IsHex;
            ReadOnlySpan<byte> bytes = text.Bytes;
            int at = 0;
            while (at < bytes.Length && next < glyphs.Count)
            {
                GlyphHit glyph = glyphs[next++];
                int length = Math.Min(glyph.Glyph.CodeLength, bytes.Length - at);
                if (glyph.Covered)
                {
                    // Where the glyph's advance went: a displacement of the same size (9.4.3), in thousandths of the font size.
                    FlushKept();
                    if (glyph.Insertion is { } insertion)
                    {
                        // The new text starts where the glyph did, or ends where it did, and the pen then goes on as if only
                        // the glyph had been removed.
                        pending += insertion.AnchorRight ? glyph.InsertedAdvance - glyph.Advance : 0;
                        FlushPending();
                        rewritten.Add(PdfString.FromBytes(insertion.Codes, hex: true));
                        pending = (insertion.AnchorRight ? glyph.Advance - glyph.InsertedAdvance : 0) + glyph.InsertedAdvance - glyph.Advance;
                    }
                    else
                    {
                        pending -= glyph.Advance;
                    }
                }
                else
                {
                    FlushPending();
                    kept.AddRange(bytes.Slice(at, length));
                }

                at += length;
            }

            // Codes the walk did not show (it stopped early): kept as they were.
            if (at < bytes.Length)
            {
                FlushPending();
                kept.AddRange(bytes[at..]);
            }
        }

        FlushKept();
        FlushPending();
        // The array is one operand: passed alone, it would be taken as the operand list.
        result.Add(new PdfOperation("TJ", new PdfObject[] { rewritten }));
        return result;
    }

    /// <summary>
    /// A clip that leaves the areas out, in the user space of <paramref name="ctm"/>: a rectangle far beyond the page with each
    /// area cut out by the even-odd rule. Areas that overlap go in clips of their own, which intersect, as the rule would
    /// put back what two of them share.
    /// </summary>
    private List<PdfOperation> ExclusionClip(PdfMatrix ctm)
    {
        List<PdfOperation> clip = [];
        if (!ctm.TryInvert(out PdfMatrix inverse))
        {
            return [new PdfOperation("re", Number(0), Number(0), Number(0), Number(0)), new PdfOperation("W"), new PdfOperation("n")];
        }

        PdfRectangle far = inverse.Transform(new PdfRectangle(-100_000, -100_000, 100_000, 100_000));
        foreach (List<PdfRectangle> group in ApartGroups())
        {
            clip.Add(new PdfOperation("re", Number(far.Left), Number(far.Bottom), Number(far.Width), Number(far.Height)));
            foreach (PdfRectangle area in group)
            {
                // Each corner mapped on its own, as the current space may be turned or skewed against the page.
                PdfPoint[] corners =
                [
                    inverse.Transform(new PdfPoint(area.Left, area.Bottom)), inverse.Transform(new PdfPoint(area.Right, area.Bottom)),
                    inverse.Transform(new PdfPoint(area.Right, area.Top)), inverse.Transform(new PdfPoint(area.Left, area.Top)),
                ];
                clip.Add(new PdfOperation("m", Number(corners[0].X), Number(corners[0].Y)));
                for (int i = 1; i < 4; i++)
                {
                    clip.Add(new PdfOperation("l", Number(corners[i].X), Number(corners[i].Y)));
                }

                clip.Add(new PdfOperation("h"));
            }

            clip.Add(new PdfOperation("W*"));
            clip.Add(new PdfOperation("n"));
        }

        return clip;
    }

    /// <summary>The areas in as few groups as a first fit finds with no two of a group overlapping, found once.</summary>
    private List<List<PdfRectangle>> ApartGroups()
    {
        if (apart is not null)
        {
            return apart;
        }

        apart = [];
        foreach (PdfRectangle area in areas)
        {
            List<PdfRectangle>? group = apart.Find(g => !g.Exists(other => Overlaps(area, other)));
            if (group is null)
            {
                apart.Add(group = []);
            }

            group.Add(area);
        }

        return apart;
    }

    /// <summary>
    /// Redacts a form the areas reach, in a copy of its own (so other pages and other uses keep the original until the save
    /// drops it). A form that cannot be redacted (unreadable, drawing itself, nested too deep or past the run's budget) is
    /// removed, as what it holds cannot be known.
    /// </summary>
    private FormResult RedactForm(FormHit form, PdfDictionary? resources, int depth)
    {
        if (resources is null)
        {
            return FormResult.Kept;
        }

        PdfGraphicsState state = form.State;
        PdfDictionary? own = form.Form.Dictionary.Get<PdfDictionary>("Resources");
        FormKey key = new(form.Form, own is null ? resources : null, state.Matrix, state.Font, state.FontSize, state.CharacterSpacing, state.WordSpacing,
            state.HorizontalScaling, state.Leading, state.TextRise, state.LineWidth, state.FillColor.Family, state.FillColor.Pattern, ClipBounds(state));
        if (done.TryGetValue(key, out FormResult? known))
        {
            return known;
        }

        if (depth >= document.Options.MaxNestingDepth)
        {
            return Unreadable();
        }

        if (!counters.MayWalk(form.Form))
        {
            counters.PastBudget = true;
            return Unreadable();
        }

        if (!open.Add(form.Form))
        {
            return Unreadable();
        }

        try
        {
            PdfContent content;
            try
            {
                if (form.Form.UndecodedFilter is not null)
                {
                    return done[key] = Unreadable();
                }

                content = counters.Content(form.Form);
            }
            catch (PdfException)
            {
                return done[key] = Unreadable();
            }

            counters.Walked(form.Form, content.Count);
            PdfDictionary formResources = own?.Clone() ?? resources;
            PdfContent? redacted = Redact(content, formResources, state, form.Form.Dictionary, depth + 1);

            if (redacted is null)
            {
                return done[key] = FormResult.Kept;
            }

            counters.Forms++;
            PdfStream copy = new(form.Form.Dictionary.Clone());
            copy.Dictionary.Remove("Filter");
            copy.Dictionary.Remove("DecodeParms");

            // Private application data and metadata describe the form as it was.
            copy.Dictionary.Remove("PieceInfo");
            copy.Dictionary.Remove("Metadata");
            if (own is not null)
            {
                HashSet<PdfObject> before = new(ReferenceEqualityComparer.Instance);
                counters.DropUnused(content, redacted, formResources, before);
                copy.Dictionary["Resources"] = formResources;
            }

            copy.SetDecodedBytes(redacted.ToBytes());
            return done[key] = new FormResult(document.Objects.Add(copy), false);
        }
        finally
        {
            open.Remove(form.Form);
        }

        FormResult Unreadable()
        {
            counters.Forms++;
            return FormResult.Gone;
        }
    }

    /// <summary>
    /// Redacts the cell of each tiling pattern painted under an area, in a copy that takes its name; returns the operations
    /// that paint with a pattern that lost something.
    /// </summary>
    private HashSet<int> RedactPatterns(List<PatternPaint> paints, PdfDictionary? resources, PdfMatrix start, int depth)
    {
        HashSet<int> painted = [];
        if (resources is null)
        {
            return painted;
        }

        foreach (IGrouping<PdfName, PatternPaint> uses in paints.GroupBy(p => p.Name))
        {
            if (resources.Get<PdfDictionary>("Pattern")?.Get(uses.Key) is not PdfStream pattern || pattern.Dictionary.GetInt("PatternType") != 1
                || (PdfMatrix.FromArray(pattern.Dictionary.Get<PdfArray>("Matrix")) ?? PdfMatrix.Identity) * start is var matrix && !matrix.TryInvert(out PdfMatrix inverse)
                || PdfRectangle.FromArray(pattern.Dictionary.Get<PdfArray>("BBox")) is not PdfRectangle box)
            {
                continue;
            }

            // What one area reaches through several paints, such as thin strips, counts as one region.
            IEnumerable<PdfRectangle> regions = uses.GroupBy(u => u.Area, u => u.Region).Select(g => inverse.Transform(g.Aggregate(Union)));
            // A cell that is one picture and also shows whole, away from the areas, holds nothing the page does not show anyway;
            // redacting its pixels would take them from every tile.
            if (options.Images == PdfRedactImages.Pixels && options.Paths == PdfRedactPaths.Covered && ShowsAWholeTile(pattern, box.Normalize(), matrix, uses)
                && IsOnePicture(pattern, box.Normalize(), resources))
            {
                painted.UnionWith(uses.Select(u => u.Operation));
                continue;
            }

            if (RedactPattern(pattern, CellAreas(pattern, box.Normalize(), regions), resources, depth) is not PdfStream copy)
            {
                continue;
            }

            PdfReference reference = document.Objects.Add(copy);
            counters.Replaced(pattern, reference);
            ContentGraph.OwnCategory(resources, "Pattern")[uses.Key] = reference;
            painted.UnionWith(uses.Select(u => u.Operation));
        }

        return painted;
    }

    private static PdfRectangle Union(PdfRectangle a, PdfRectangle b)
    {
        return new PdfRectangle(Math.Min(a.Left, b.Left), Math.Min(a.Bottom, b.Bottom), Math.Max(a.Right, b.Right), Math.Max(a.Top, b.Top));
    }

    /// <summary>
    /// The areas of a pattern's cell that the regions, in pattern space, reach: each region moved to the first tile from every
    /// tile it touches, or the whole cell when there are too many.
    /// </summary>
    private static List<PdfRectangle> CellAreas(PdfStream pattern, PdfRectangle box, IEnumerable<PdfRectangle> regions)
    {
        double across = Math.Abs(pattern.Dictionary.GetNumber("XStep") ?? 0), up = Math.Abs(pattern.Dictionary.GetNumber("YStep") ?? 0);
        List<PdfRectangle> cell = [];
        double tiles = 0;
        foreach (PdfRectangle region in regions)
        {
            double left = Math.Ceiling((region.Left - box.Right) / across), right = Math.Floor((region.Right - box.Left) / across);
            double bottom = Math.Ceiling((region.Bottom - box.Top) / up), top = Math.Floor((region.Top - box.Bottom) / up);
            if (right < left || top < bottom)
            {
                continue;
            }

            // Far enough from the origin a tile's number can no longer be counted up by one; the whole cell then stands for it.
            tiles += (right - left + 1) * (top - bottom + 1);
            if (!(tiles <= MaxTiles) || Math.Max(Math.Max(-left, right), Math.Max(-bottom, top)) >= MaxExactWhole)
            {
                return [box];
            }

            for (double i = left; i <= right; i++)
            {
                for (double j = bottom; j <= top; j++)
                {
                    PdfRectangle moved = new(region.Left - (i * across), region.Bottom - (j * up), region.Right - (i * across), region.Top - (j * up));
                    if (Overlaps(moved, box))
                    {
                        cell.Add(moved);
                    }
                }
            }
        }

        return cell;
    }

    /// <summary>
    /// Whether a rectangle painted with the pattern holds a whole tile that no area reaches, and every paint that reaches an
    /// area is one the areas are clipped out of. Only the tiles towards the rectangle's corners and middle are tried.
    /// </summary>
    private bool ShowsAWholeTile(PdfStream pattern, PdfRectangle box, PdfMatrix matrix, IEnumerable<PatternPaint> uses)
    {
        double across = Math.Abs(pattern.Dictionary.GetNumber("XStep") ?? 0), up = Math.Abs(pattern.Dictionary.GetNumber("YStep") ?? 0);
        if (across <= 0 || up <= 0 || !IsUpright(matrix) || !matrix.TryInvert(out PdfMatrix inverse) || uses.Any(u => u.Unclipped))
        {
            return false;
        }

        foreach (PdfRectangle rectangle in uses.Select(u => u.Shown).OfType<PdfRectangle>().Distinct())
        {
            PdfRectangle within = inverse.Transform(rectangle);
            double left = Math.Ceiling((within.Left - box.Left) / across), right = Math.Floor((within.Right - box.Right) / across);
            double bottom = Math.Ceiling((within.Bottom - box.Bottom) / up), top = Math.Floor((within.Top - box.Top) / up);
            if (!(right >= left && top >= bottom))
            {
                continue;
            }

            foreach (double i in (double[])[left, left + 1, Math.Floor((left + right) / 2), right - 1, right])
            {
                foreach (double j in (double[])[bottom, bottom + 1, Math.Floor((bottom + top) / 2), top - 1, top])
                {
                    if (i < left || i > right || j < bottom || j > top)
                    {
                        continue;
                    }

                    PdfRectangle tile = matrix.Transform(new PdfRectangle(box.Left + (i * across), box.Bottom + (j * up), box.Right + (i * across), box.Top + (j * up)));
                    if (!areas.Any(a => Overlaps(a, tile)))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a pattern's cell places one opaque picture inside its box and does nothing else, with tiles that do not
    /// overlap: then every tile shows the picture as it is.
    /// </summary>
    private bool IsOnePicture(PdfStream pattern, PdfRectangle box, PdfDictionary resources)
    {
        const double Slack = 0.001;
        if (Math.Abs(pattern.Dictionary.GetNumber("XStep") ?? 0) < box.Width - Slack || Math.Abs(pattern.Dictionary.GetNumber("YStep") ?? 0) < box.Height - Slack
            || pattern.Dictionary.GetInt("PaintType") != 1 || pattern.UndecodedFilter is not null)
        {
            return false;
        }

        PdfContent content;
        try
        {
            content = counters.Content(pattern);
        }
        catch (PdfException)
        {
            return false;
        }

        // cm and Do, in a q and Q of their own or not.
        int first = content.Count == 4 && content[0].Operator == "q" && content[3].Operator == "Q" ? 1 : 0;
        if (content.Count != 2 + (2 * first) || content[first] is not { Operator: "cm", Operands.Count: 6 } place
            || content[first + 1] is not { Operator: "Do" } draw || draw.GetName(0) is not PdfName name
            || PdfMatrix.FromArray(new PdfArray(place.Operands)) is not PdfMatrix matrix || !matrix.TryInvert(out _))
        {
            return false;
        }

        PdfRectangle placed = matrix.Transform(new PdfRectangle(0, 0, 1, 1));
        PdfDictionary? image = (pattern.Dictionary.Get<PdfDictionary>("Resources") ?? resources).Get<PdfDictionary>("XObject")?.Get<PdfStream>(name)?.Dictionary;
        return image?.GetName("Subtype")?.Value == "Image"
            && placed.Left >= box.Left - Slack && placed.Bottom >= box.Bottom - Slack && placed.Right <= box.Right + Slack && placed.Top <= box.Top + Slack
            && !image.ContainsKey("OC") && !image.ContainsKey("SMask") && !image.ContainsKey("Mask") && !image.ContainsKey("SMaskInData") && !image.ContainsKey("ImageMask")
            && (image.Get<PdfObject>("ColorSpace") switch
            {
                PdfName space => space.Value is "DeviceGray" or "DeviceRGB" or "DeviceCMYK",
                PdfArray space => space.Count > 0 && space.Get<PdfName>(0)?.Value == "ICCBased",
                _ => false,
            });
    }

    /// <summary>Whether a matrix keeps rectangles along the axes, so their bounds are the rectangles themselves.</summary>
    private static bool IsUpright(PdfMatrix matrix)
    {
        return (matrix.B == 0 && matrix.C == 0) || (matrix.A == 0 && matrix.D == 0);
    }

    /// <summary>The rectangle a path is, when it is one rectangle along the axes, with an area, once mapped; else null.</summary>
    private static PdfRectangle? AsRectangle(PdfPath path, PdfMatrix matrix)
    {
        IReadOnlyList<PdfPathSegment> segments = path.Segments;
        if (segments is not [{ Verb: PdfPathVerb.MoveTo }, { Verb: PdfPathVerb.LineTo }, { Verb: PdfPathVerb.LineTo }, { Verb: PdfPathVerb.LineTo }, { Verb: PdfPathVerb.Close }])
        {
            return null;
        }

        PdfPoint a = matrix.Transform(segments[0].Point), b = matrix.Transform(segments[1].Point);
        PdfPoint c = matrix.Transform(segments[2].Point), d = matrix.Transform(segments[3].Point);
        static bool Same(double x, double y) => Math.Abs(x - y) <= 0.001;

        // Sides along the axes turn about, and opposite corners are apart both ways.
        bool across = Same(a.Y, b.Y) && Same(b.X, c.X) && Same(c.Y, d.Y) && Same(d.X, a.X);
        bool up = Same(a.X, b.X) && Same(b.Y, c.Y) && Same(c.X, d.X) && Same(d.Y, a.Y);
        return (across || up) && !Same(a.X, c.X) && !Same(a.Y, c.Y) ? path.GetBounds(matrix) : null;
    }

    /// <summary>
    /// The pattern with what the areas cover taken out of its cell; null when nothing is. A cell that cannot be redacted
    /// (unreadable, nested too deep or past the run's budget) is left empty. Paths stay: they hold no text or pixels, and a
    /// pattern repeats them far from the areas.
    /// </summary>
    private PdfStream? RedactPattern(PdfStream pattern, List<PdfRectangle> cell, PdfDictionary resources, int depth)
    {
        if (cell.Count == 0 || open.Contains(pattern))
        {
            return null;
        }

        PdfDictionary? own = pattern.Dictionary.Get<PdfDictionary>("Resources");
        PdfDictionary cellResources = own?.Clone() ?? resources;
        PdfContent? content = null, redacted = null;
        bool readable = depth < document.Options.MaxNestingDepth && pattern.UndecodedFilter is null;
        if (readable && !counters.MayWalk(pattern))
        {
            counters.PastBudget = true;
            readable = false;
        }

        if (readable)
        {
            try
            {
                content = counters.Content(pattern);
            }
            catch (PdfException)
            {
                readable = false;
            }
        }

        if (content is not null)
        {
            counters.Walked(pattern, content.Count);
            open.Add(pattern);
            try
            {
                PdfRedactionOptions within = options with { Paths = PdfRedactPaths.None };
                ContentRedactor inside = new(document, cell, [.. cell.Select(_ => (PdfRgbColor?)null)], within, counters);
                inside.open.UnionWith(open);
                redacted = inside.Redact(content, cellResources, new PdfGraphicsState(PdfMatrix.Identity), pattern.Dictionary, depth + 1);
            }
            finally
            {
                open.Remove(pattern);
            }

            if (redacted is null)
            {
                return null;
            }
        }

        PdfStream copy = new(pattern.Dictionary.Clone());
        copy.Dictionary.Remove("Filter");
        copy.Dictionary.Remove("DecodeParms");
        copy.Dictionary.Remove("Metadata");
        if (own is not null && content is not null)
        {
            HashSet<PdfObject> before = new(ReferenceEqualityComparer.Instance);
            counters.DropUnused(content, redacted!, cellResources, before);
            copy.Dictionary["Resources"] = cellResources;
        }

        copy.SetDecodedBytes(redacted?.ToBytes() ?? []);
        counters.Forms++;
        return copy;
    }

    /// <summary>
    /// Registers an XObject in the resources and returns its name: the one it has, else one not yet taken, made from
    /// <paramref name="stem"/>.
    /// </summary>
    private static PdfName AddXObject(PdfDictionary resources, PdfReference reference, string stem)
    {
        PdfDictionary xobjects = ContentGraph.OwnCategory(resources, "XObject");
        stem += "R";
        string name = stem;
        for (int n = 1; xobjects.Get(name) is not null; n++)
        {
            if (xobjects[name] is PdfReference held && held.Equals(reference))
            {
                return PdfName.Get(name);
            }

            name = string.Create(CultureInfo.InvariantCulture, $"{stem}{n}");
        }

        xobjects[name] = reference;
        return PdfName.Get(name);
    }

    private static PdfReal Number(double value)
    {
        return new PdfReal(Math.Round(value, 4));
    }

    /// <summary>One glyph found: its operation, where it is, whether an area covers it, and its advance in TJ units.</summary>
    internal sealed record GlyphHit(int Operation, PdfGlyph Glyph, bool Covered, double Advance)
    {
        /// <summary>New text shown where this glyph was, and its advance in TJ units.</summary>
        public TextInsertion? Insertion { get; init; }

        public double InsertedAdvance { get; init; }
    }

    /// <summary>A tiling pattern painted by an operation where an area reaches: which area, and the part of it painted.</summary>
    internal sealed record PatternPaint(int Operation, PdfName Name, int Area, PdfRectangle Region)
    {
        /// <summary>What a filled rectangle painted with the pattern shows, when that is known.</summary>
        public PdfRectangle? Shown { get; init; }

        /// <summary>Whether the operation may paint the pattern inside an area.</summary>
        public bool Unclipped { get; init; }
    }

    /// <summary>A form drawn by an operation, with the graphics state it inherits, its matrix applied.</summary>
    internal sealed record FormHit(PdfStream Form, PdfName Name, PdfGraphicsState State);

    /// <summary>A form and what its redaction depends on: where it is drawn and the state it inherits.</summary>
    private sealed record FormKey(PdfStream Form, PdfDictionary? Resources, PdfMatrix Matrix, PdfDictionary? Font, double FontSize,
        double CharacterSpacing, double WordSpacing, double Scaling, double Leading, double Rise, double LineWidth, string Fill, PdfName? Pattern,
        PdfRectangle? Clip);

    /// <summary>What a form's use becomes: itself, a redacted copy, or nothing.</summary>
    private sealed record FormResult(PdfReference? Copy, bool Removed)
    {
        public static FormResult Kept { get; } = new(null, false);

        public static FormResult Gone { get; } = new(null, true);
    }

    /// <summary>An image drawn by an operation (an XObject or inline), with the matrix that places its unit square.</summary>
    internal sealed record ImageHit(PdfImage Image, PdfName? Name, PdfMatrix Matrix);

    /// <summary>The walk that finds what the areas cover, operation by operation, at the content's own level only.</summary>
    private sealed class Recorder(IReadOnlyList<PdfRectangle> areas, PdfRedactionOptions options, Func<PdfDictionary, bool>? visible) : PdfContentWalker
    {
        private int index = -1;
        private int pathStart = -1;

        public TextEdit? Edit { get; init; }

        public PdfRectangle? VisibleBox { get; init; }

        /// <summary>The place that last took new text, and how many glyphs there have in a row.</summary>
        private (GlyphPlace Place, int Count) inserted;

        /// <summary>
        /// The new text a glyph at this place takes, or null. Glyphs that follow each other at one place take it only as many
        /// times as texts were asked for there.
        /// </summary>
        private TextInsertion? Insertion(GlyphPlace place)
        {
            if (!Edit!.Insertions.TryGetValue(place, out (TextInsertion Text, int Count) here))
            {
                return null;
            }

            inserted = (place, inserted.Place == place ? inserted.Count + 1 : 1);
            return inserted.Count <= here.Count ? here.Text : null;
        }

        public List<GlyphHit> Glyphs { get; } = [];

        public List<(int Start, int End)> RemovedPaths { get; } = [];

        public Dictionary<int, string> ClipOnly { get; } = [];

        /// <summary>By the painting operator's index: where its clip goes and the space it is in.</summary>
        public Dictionary<int, (int Start, PdfMatrix Matrix)> Excluded { get; } = [];

        /// <summary>The paths that set a clip too, by painting operator: whether by the even-odd rule.</summary>
        public Dictionary<int, bool> Clips { get; } = [];

        /// <summary>Paths, images, forms and shadings in hidden marked content, or themselves hidden.</summary>
        public HashSet<int> HiddenOperations { get; } = [];

        public Dictionary<int, FormHit> Forms { get; } = [];

        public List<PatternPaint> Patterns { get; } = [];

        public Dictionary<int, ImageHit> Images { get; } = [];

        /// <summary>By soft mask and the matrix it was set under: the <c>gs</c> operations that set it.</summary>
        public Dictionary<(PdfDictionary Mask, PdfMatrix Matrix), List<int>>? MaskSets { get; private set; }

        /// <summary>The same, for the masks something under an area is painted through: the operations that paint it.</summary>
        public Dictionary<(PdfDictionary Mask, PdfMatrix Matrix), List<int>>? Masked { get; private set; }

        /// <summary>Notes the soft mask of what is painted here, when an area reaches it: a text edit leaves masks alone.</summary>
        private void NoteMask(PdfRectangle? painted)
        {
            // Asked for every glyph and path, so the test without a mask allocates nothing.
            if (State.SoftMask is PdfDictionary mask && Edit is null)
            {
                NoteMask(mask, painted);
            }
        }

        private void NoteMask(PdfDictionary mask, PdfRectangle? painted)
        {
            if (painted is PdfRectangle bounds && !areas.Any(a => Overlaps(a, bounds)))
            {
                return;
            }

            Masked ??= [];
            if (!Masked.TryGetValue((mask, State.SoftMaskMatrix), out List<int>? marks))
            {
                Masked[(mask, State.SoftMaskMatrix)] = marks = [];
            }

            marks.Add(index);
        }

        public bool Touched => Glyphs.Any(g => g.Covered) || RemovedPaths.Count > 0 || ClipOnly.Count > 0 || Excluded.Count > 0 || Forms.Count > 0
            || (Images.Count > 0 && options.Images != PdfRedactImages.None) || HiddenOperations.Count > 0;

        protected override void OnOperation(PdfOperation operation)
        {
            if (Depth != 0)
            {
                return;
            }

            index++;
            textClips |= operation.Operator == "Tr" && operation.Operands.Any(o => o is PdfInteger { Value: >= 4 } or PdfReal { Value: >= 4 });
            if (operation.Operator == "gs" && operation.GetName(0) is PdfName named
                && Resources?.Get<PdfDictionary>("ExtGState")?.Get<PdfDictionary>(named)?.Get<PdfDictionary>("SMask") is PdfDictionary set)
            {
                MaskSets ??= [];
                if (!MaskSets.TryGetValue((set, State.Matrix), out List<int>? operations))
                {
                    MaskSets[(set, State.Matrix)] = operations = [];
                }

                operations.Add(index);
            }

            if (operation.Operator is "m" or "l" or "c" or "v" or "y" or "h" or "re" && pathStart < 0)
            {
                pathStart = index;
            }

            if (operation.Operator is "Do" or "sh" or "BI" or "S" or "s" or "f" or "F" or "f*" or "B" or "B*" or "b" or "b*" && (InHidden() || DrawsHidden(operation)))
            {
                HiddenOperations.Add(index);
            }
        }

        private bool InHidden()
        {
            return visible is not null && MarkedContent.Count > 0 && MarkedContent.Any(m => m.OptionalContent is { } group && !visible(group));
        }

        /// <summary>Whether an XObject's own <c>/OC</c> hides it.</summary>
        private bool DrawsHidden(PdfOperation operation)
        {
            return visible is not null && operation.Operator == "Do" && operation.GetName(0) is PdfName name
                && Resources?.Get<PdfDictionary>("XObject")?.Get<PdfStream>(name)?.Dictionary.Get<PdfDictionary>("OC") is PdfDictionary group && !visible(group);
        }

        protected override void OnGlyph(PdfGlyph glyph)
        {
            if (Depth != 0)
            {
                return;
            }

            PdfGraphicsState state = State;
            PdfDictionary? font = state.Font;
            PdfFont metrics = font is null ? PdfFont.FromDictionary([]) : PdfFont.FromDictionary(font);
            PdfRectangle box;
            double advance = ContentRedactor.Advance(state, metrics, glyph);
            if (metrics.GetVerticalMetrics(glyph.Code) is { } vertical)
            {
                // A vertical glyph hangs below its vertical origin, half its width either side (9.7.4.3). The matrix has the
                // horizontal origin at its own, so the vertical origin's height is added.
                double half = glyph.Width / 2000;
                double top = vertical.OriginY / 1000, x = vertical.OriginX / 1000;
                box = glyph.Matrix.Transform(new PdfRectangle(x - half, top + (vertical.Advance / 1000), x + half, top));
            }
            else
            {
                (double ascent, double descent) = Extent(metrics, glyph.Code);
                box = glyph.Matrix.Transform(new PdfRectangle(0, descent, glyph.Width / 1000, ascent));
            }

            bool covered = InHidden() || (Edit is null
                ? areas.Any(a => Covers(a, box, options.GlyphOverlap))
                : Edit.Shown.Contains(new GlyphPlace(glyph.Matrix, glyph.Code)) || Edit.Boxes.Any(a => Covers(a, box, options.GlyphOverlap)));
            GlyphHit hit = new(index, glyph, covered, advance);
            if (covered && Edit is not null && Insertion(new GlyphPlace(glyph.Matrix, glyph.Code)) is TextInsertion insertion)
            {
                hit = hit with { Insertion = insertion, InsertedAdvance = Advance(state, metrics, insertion.Codes) };
            }

            Glyphs.Add(hit);
            NoteMask(box);

            // The pattern a removed glyph was painted with may hold what it showed.
            if (covered && Edit is null)
            {
                NotePattern(state.FillColor.Pattern, box);
                NotePattern(state.StrokeColor.Pattern, box);
            }
        }

        protected override void OnPaintPath(PdfPath path, PdfPathPaint paint)
        {
            if (Depth != 0)
            {
                return;
            }

            int start = pathStart < 0 ? index : pathStart;
            pathStart = -1;
            if (paint == PdfPathPaint.None || path.IsEmpty || path.GetBounds(State.Matrix) is not PdfRectangle bounds)
            {
                return;
            }

            // A stroke reaches half its width beyond the path.
            if ((paint & PdfPathPaint.Stroke) != 0)
            {
                double half = State.LineWidth / 2 * Math.Max(Math.Abs(State.Matrix.A) + Math.Abs(State.Matrix.C), Math.Abs(State.Matrix.B) + Math.Abs(State.Matrix.D));
                bounds = new PdfRectangle(bounds.Left - half, bounds.Bottom - half, bounds.Right + half, bounds.Top + half);
            }

            bool touched = areas.Any(a => Overlaps(a, bounds));
            if (!touched)
            {
                return;
            }

            NoteMask(bounds);

            bool painted = (paint & (PdfPathPaint.Stroke | PdfPathPaint.Fill | PdfPathPaint.EvenOddFill)) != 0;
            bool covered = areas.Any(a => Contains(a, bounds));
            bool pattern = (paint & (PdfPathPaint.Fill | PdfPathPaint.EvenOddFill)) != 0 && (State.FillColor.Pattern is not null || State.FillColor.Family == "Pattern");
            if (Edit is null)
            {
                // A pattern fill is clipped out of the areas, the whole painting operator with it; other patterns are not.
                bool unclipped = !pattern || options.Paths == PdfRedactPaths.None;
                if ((paint & (PdfPathPaint.Fill | PdfPathPaint.EvenOddFill)) != 0)
                {
                    // A stroke painted with the fill can hide it, however wide it is.
                    NotePattern(State.FillColor.Pattern, bounds, State.FillColor.Pattern is null || (paint & PdfPathPaint.Stroke) != 0 ? null : Seen(path), unclipped);
                }

                if ((paint & PdfPathPaint.Stroke) != 0)
                {
                    NotePattern(State.StrokeColor.Pattern, bounds, null, unclipped);
                }
            }

            bool remove = painted && options.Paths switch
            {
                PdfRedactPaths.Touched => true,
                PdfRedactPaths.Covered => covered,
                _ => false,
            };
            if (remove)
            {
                if ((paint & (PdfPathPaint.Clip | PdfPathPaint.EvenOddClip)) != 0)
                {
                    ClipOnly[index] = (paint & PdfPathPaint.EvenOddClip) != 0 ? "W*" : "W";
                }
                else
                {
                    RemovedPaths.Add((start, index));
                }
            }
            else if (pattern && options.Paths != PdfRedactPaths.None)
            {
                Excluded[index] = (start, State.Matrix);
                if ((paint & (PdfPathPaint.Clip | PdfPathPaint.EvenOddClip)) != 0)
                {
                    Clips[index] = (paint & PdfPathPaint.EvenOddClip) != 0;
                }
            }
        }

        /// <summary>The most clips and marked sequences a fill is looked at through before it no longer counts as shown.</summary>
        private const int MaxSeenThrough = 8;

        /// <summary>Whether text has been set to clip, which the clips of the graphics state do not hold.</summary>
        private bool textClips;

        /// <summary>
        /// The part of a filled rectangle that can be told to show: opaque, with nothing that may hide it, inside the clips and
        /// the box around the content; else null.
        /// </summary>
        private PdfRectangle? Seen(PdfPath path)
        {
            PdfGraphicsState state = State;
            if (VisibleBox is not PdfRectangle seen || textClips || state.SoftMask is not null || state.FillAlpha < 1
                || state.BlendMode.Value is not ("Normal" or "Compatible") || state.Clips.Count > MaxSeenThrough
                || MarkedContent.Count > MaxSeenThrough || MarkedContent.Any(m => m.Tag.Value == "OC")
                || AsRectangle(path, state.Matrix) is not PdfRectangle filled)
            {
                return null;
            }

            seen = seen.Intersect(filled);
            foreach (PdfClipPath clip in state.Clips)
            {
                if (AsRectangle(clip.Path, clip.Matrix) is not PdfRectangle left)
                {
                    return null;
                }

                seen = seen.Intersect(left);
            }

            return seen.IsEmpty ? null : seen;
        }

        private void NotePattern(PdfName? pattern, PdfRectangle bounds, PdfRectangle? shown = null, bool unclipped = false)
        {
            if (pattern is null)
            {
                return;
            }

            for (int a = 0; a < areas.Count; a++)
            {
                if (Overlaps(areas[a], bounds))
                {
                    Patterns.Add(new PatternPaint(index, pattern, a, areas[a].Intersect(bounds)) { Shown = shown, Unclipped = unclipped });
                }
            }
        }

        protected override void OnImage(PdfStream? image, PdfInlineImage? inlineImage, PdfName? name)
        {
            if (Depth != 0)
            {
                return;
            }

            PdfRectangle placed = State.Matrix.Transform(new PdfRectangle(0, 0, 1, 1));
            if (!areas.Any(a => Overlaps(a, placed)))
            {
                return;
            }

            NoteMask(placed);
            if (options.Images == PdfRedactImages.None)
            {
                return;
            }

            PdfImage? drawn = image is not null ? new PdfImage(image, Resources) : inlineImage is not null ? new PdfImage(inlineImage, Resources, ReadOptions) : null;
            if (drawn is not null)
            {
                Images[index] = new ImageHit(drawn, name, State.Matrix);
                if (drawn.IsStencilMask && Edit is null)
                {
                    NotePattern(State.FillColor.Pattern, placed, unclipped: true);
                }
            }
        }

        protected override void OnShading(PdfObject? shading, PdfName name)
        {
            // A shading paints the clip, so it matters only where an area reaches that.
            if (Depth == 0 && (ClipBounds(State) is not PdfRectangle clip || areas.Any(a => Overlaps(a, clip))))
            {
                NoteMask(null);
                if (options.Paths != PdfRedactPaths.None)
                {
                    Excluded[index] = (index, State.Matrix);
                }
            }
        }

        protected override bool OnBeginForm(PdfStream form, PdfName name)
        {
            if (Depth == 0)
            {
                PdfRectangle box = form.Dictionary.Get<PdfArray>("BBox") is { Count: 4 } b ? Box(b) : new PdfRectangle(-100_000, -100_000, 100_000, 100_000);
                if (areas.Any(a => Overlaps(a, State.Matrix.Transform(box))))
                {
                    Forms[index] = new FormHit(form, name, State.Clone());
                    NoteMask(null);

                    // The form may paint with a pattern set out here, which the names in here are not those of.
                    if (Edit is null)
                    {
                        PdfRectangle drawn = State.Matrix.Transform(box);
                        NotePattern(State.FillColor.Pattern, drawn, unclipped: true);
                        NotePattern(State.StrokeColor.Pattern, drawn, unclipped: true);
                    }
                }
            }

            return false;
        }

        protected override bool OnBeginType3Glyph(PdfGlyph glyph, PdfStream procedure)
        {
            return false;
        }

        /// <summary>A rectangle from an array of four numbers, its corners in either order.</summary>
        private static PdfRectangle Box(PdfArray array)
        {
            double[] n = [.. Enumerable.Range(0, 4).Select(i => array.Get<PdfObject>(i) switch { PdfInteger integer => integer.Value, PdfReal real => real.Value, _ => 0 })];
            return new PdfRectangle(Math.Min(n[0], n[2]), Math.Min(n[1], n[3]), Math.Max(n[0], n[2]), Math.Max(n[1], n[3]));
        }

        /// <summary>
        /// The font's ascent and descent in text space: its descriptor's, or the usual 0.8 and −0.2 of the em. A Type 3
        /// font's come from its <c>/FontBBox</c>, or the glyph's <c>d1</c> box, through its <c>/FontMatrix</c>.
        /// </summary>
        private static (double Ascent, double Descent) Extent(PdfFont font, int code)
        {
            if (font.Type == PdfFontType.Type3)
            {
                PdfRectangle box = font.BoundingBox;
                if (box.Height <= 0 && GlyphBox(font, code) is PdfRectangle glyph)
                {
                    box = glyph;
                }

                if (box.Height > 0)
                {
                    PdfRectangle placed = font.FontMatrix.Transform(box);
                    return (placed.Top, placed.Bottom);
                }
            }

            PdfDictionary? descriptor = font.Descriptor;
            double ascent = descriptor?.GetNumber("Ascent") is double a && a > 0 ? a / 1000 : 0.8;
            double descent = descriptor?.GetNumber("Descent") is double d && d < 0 ? d / 1000 : -0.2;
            return (ascent, descent);
        }

        /// <summary>The box a Type 3 glyph's procedure declares with <c>d1</c>, or null.</summary>
        private static PdfRectangle? GlyphBox(PdfFont font, int code)
        {
            if (font.GetGlyphName(code) is not string name || font.Dictionary.Get<PdfDictionary>("CharProcs")?.Get<PdfStream>(name) is not PdfStream procedure)
            {
                return null;
            }

            try
            {
                return PdfContent.Read(procedure).FirstOrDefault() is { Operator: "d1", Operands.Count: 6 } d1
                    && ObjectValues.Number(d1.Operands[3]) is double bottom && ObjectValues.Number(d1.Operands[5]) is double top
                    ? new PdfRectangle(0, Math.Min(bottom, top), 1, Math.Max(bottom, top))
                    : null;
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                return null;
            }
        }
    }

    internal static bool Overlaps(PdfRectangle a, PdfRectangle b)
    {
        return a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;
    }

    /// <summary>Whether at least <paramref name="share"/> of the box lies inside the area; 0 means any overlap at all.</summary>
    internal static bool Covers(PdfRectangle area, PdfRectangle box, double share)
    {
        // A box with no width or height (a combining mark, a glyph squeezed flat) counts on the area's edge too, where a
        // mark at the end of its word lies.
        if (box.Right - box.Left <= 0 || box.Top - box.Bottom <= 0)
        {
            const double Edge = 0.001;
            return area.Left - Edge <= box.Right && box.Left <= area.Right + Edge && area.Bottom - Edge <= box.Top && box.Bottom <= area.Top + Edge
                && (box.Right - box.Left > 0 ? area.Left < box.Right && box.Left < area.Right : true)
                && (box.Top - box.Bottom > 0 ? area.Bottom < box.Top && box.Bottom < area.Top : true);
        }

        if (!Overlaps(area, box))
        {
            return false;
        }

        double size = (box.Right - box.Left) * (box.Top - box.Bottom);
        if (share <= 0)
        {
            return true;
        }

        double inside = (Math.Min(area.Right, box.Right) - Math.Max(area.Left, box.Left)) * (Math.Min(area.Top, box.Top) - Math.Max(area.Bottom, box.Bottom));
        return inside >= share * size;
    }

    internal static bool Contains(PdfRectangle outer, PdfRectangle inner)
    {
        return outer.Left <= inner.Left && outer.Bottom <= inner.Bottom && inner.Right <= outer.Right && inner.Top <= outer.Top;
    }
}

/// <summary>
/// The glyphs a text replacement removes, by the code and matrix each is shown with, or by its box where it has none, and the
/// codes that take their place, by those of the glyph they stand in for.
/// </summary>
internal sealed record TextEdit(IReadOnlySet<GlyphPlace> Shown, IReadOnlyList<PdfRectangle> Boxes, IReadOnlyDictionary<GlyphPlace, (TextInsertion Text, int Count)> Insertions);

/// <summary>A glyph as a text edit knows it: its code and its matrix, which a glyph of no width shares with the next one.</summary>
internal readonly record struct GlyphPlace(PdfMatrix Matrix, int Code);

/// <summary>Codes of the removed glyph's font to show in its place; with <paramref name="AnchorRight"/>, ending where it ended.</summary>
internal sealed record TextInsertion(byte[] Codes, bool AnchorRight);

/// <summary>What a redaction run removed, counted as it goes.</summary>
internal sealed class RedactionCounters
{
    public int Glyphs { get; set; }

    public int Paths { get; set; }

    public int Images { get; set; }

    public int Forms { get; set; }

    public int Annotations { get; set; }

    /// <summary>The fields of the widgets removed, looked up through one walk of the form.</summary>
    public Forms.WidgetFields? Fields { get; set; }

    /// <summary>
    /// The budget for walking a form or pattern that was walked before: so many walks and operators for the run, and more
    /// for each page redacted. A first walk is free, as the file holds what it reads.
    /// </summary>
    private const long MaxWalksAgain = 20_000, WalksAgainPerPage = 16, MaxOperationsAgain = 20_000_000, OperationsAgainPerPage = 100_000;

    private readonly HashSet<PdfStream> walked = new(ReferenceEqualityComparer.Instance);
    private long walksAgain, operationsAgain, pages;

    /// <summary>Whether a form or pattern may still be walked.</summary>
    public bool MayWalk(PdfStream stream)
    {
        return !walked.Contains(stream)
            || (walksAgain < MaxWalksAgain + (WalksAgainPerPage * pages) && operationsAgain < MaxOperationsAgain + (OperationsAgainPerPage * pages));
    }

    /// <summary>Whether a form was removed, or a pattern cell emptied, because it may not be walked again.</summary>
    public bool PastBudget { get; set; }

    private readonly Dictionary<PdfStream, PdfContent?> contents = new(ReferenceEqualityComparer.Instance);

    /// <summary>The content of a form or pattern, kept from its second reading on.</summary>
    public PdfContent Content(PdfStream stream)
    {
        if (contents.TryGetValue(stream, out PdfContent? content) && content is not null)
        {
            return content;
        }

        bool again = contents.ContainsKey(stream);
        content = PdfContent.Read(stream);
        contents[stream] = again ? content : null;
        return content;
    }

    /// <summary>The forms and annotations that stay but lost something of what they show, for the structure tree.</summary>
    public HashSet<PdfDictionary> Changed { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>What the content streams of the run name, each read once.</summary>
    public ContentGraph.NameCache Names { get; } = new();

    /// <summary>
    /// Drops from a copy's resources what its content used before redaction and no longer does. The names looked up on the
    /// way count against the budget, as each copy looks them up again.
    /// </summary>
    public void DropUnused(PdfContent original, PdfContent redacted, PdfDictionary resources, HashSet<PdfObject> before)
    {
        long visited = Names.Visited;
        ContentGraph.Use(original, resources, before, Names);
        ContentGraph.Prune(resources, redacted, before, Candidates, Names);
        operationsAgain += Names.Visited - visited;
    }

    /// <summary>Notes a walk of a form or pattern and its operators.</summary>
    public void Walked(PdfStream stream, int operations)
    {
        if (!walked.Add(stream))
        {
            walksAgain++;
            operationsAgain += operations;
        }
    }

    /// <summary>Resources the redacted content used, to be dropped where nothing uses them any more.</summary>
    public HashSet<PdfObject> Candidates { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The marked content, by page or form and identifier, that lost something.</summary>
    public HashSet<(PdfDictionary Owner, int Mcid)> Tags { get; } = [];

    /// <summary>The annotations removed.</summary>
    public HashSet<PdfDictionary> Removed { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The page being redacted, or null outside one.</summary>
    public PdfDictionary? Page
    {
        get;
        set
        {
            field = value;
            pages += value is null ? 0 : 1;
        }
    }

    /// <summary>The redacted copies of XObjects, by the original and the page that draws the copy.</summary>
    private readonly Dictionary<(PdfStream Original, PdfDictionary? Page), PdfReference> copies = [];

    private readonly Dictionary<PdfStream, PdfReference> anyCopy = new(ReferenceEqualityComparer.Instance);

    /// <summary>Notes that <paramref name="copy"/> is drawn in place of <paramref name="original"/>.</summary>
    public void Replaced(PdfStream original, PdfReference copy)
    {
        copies.TryAdd((original, Page), copy);
        anyCopy.TryAdd(original, copy);
    }

    /// <summary>The copy drawn on a page in place of an XObject, or null when that page draws none.</summary>
    public PdfReference? CopyOn(PdfStream original, PdfDictionary? page)
    {
        return copies.GetValueOrDefault((original, page));
    }

    /// <summary>Forgets the copies noted, once the pages they were noted for draw none of them.</summary>
    public void ForgetCopies()
    {
        copies.Clear();
        anyCopy.Clear();
    }

    /// <summary>A copy drawn anywhere in place of an XObject, or null when there is none.</summary>
    public PdfReference? CopyOf(PdfStream original)
    {
        return anyCopy.GetValueOrDefault(original);
    }
}
