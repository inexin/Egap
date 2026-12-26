using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Docx;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>How <see cref="SlideCollection.Import(Slide, SlideImportOptions?)"/> dresses a slide from another presentation.</summary>
public enum SlideFormatting
{
    /// <summary>
    /// The slide takes the look of this presentation: it follows the layout here that matches its own by type and name (by
    /// name, then type, then Title and Content, then the first), as PowerPoint's Reuse Slides does by default.
    /// </summary>
    UseDestination,

    /// <summary>
    /// The slide keeps its look: its layout and master come with it, with the master's theme, unless this presentation
    /// already has the same ones (an earlier import's, say), which it then follows.
    /// </summary>
    KeepSource,
}

/// <summary>How slides from another presentation are imported.</summary>
public sealed class SlideImportOptions
{
    /// <summary>Whose look the slides take; <see cref="SlideFormatting.UseDestination"/> by default.</summary>
    public SlideFormatting Formatting { get; init; }

    /// <summary>Whether the slides' notes pages come with them; true by default.</summary>
    public bool IncludeNotes { get; init; } = true;

    /// <summary>Whether the slides' comments come with them, their authors added here when missing; true by default.</summary>
    public bool IncludeComments { get; init; } = true;
}

/// <summary>Duplicating slides, and importing them from other presentations.</summary>
public sealed partial class Presentation
{
    private const string LegacyAuthorsRelationship = PptxNames.Office + "commentAuthors";
    private const string LegacyCommentsRelationship = PptxNames.Office + "comments";
    private const string ModernAuthorsRelationship = "http://schemas.microsoft.com/office/2018/10/relationships/authors";
    private const string ModernCommentsRelationship = "http://schemas.microsoft.com/office/2018/10/relationships/comments";
    private const string CreationIdUri = "{BB962C8B-B14F-4D97-AF65-F5344CB8AC3E}";
    private const uint FirstMasterId = 2_147_483_648;

    internal Slide DuplicateSlide(Slide slide, int index)
    {
        // Charts made or changed since the last save go into their parts and workbooks first, which the copy takes.
        WriteCharts();
        PartCopier copier = new(Package, Package);
        string name = Package.UniqueName("/ppt/slides/slide", ".xml");
        copier.Copy(slide.PartName, name);
        Slide copy = AddSlideEntry(index, name, slide.Layout);
        AfterCopy(copier, copy, null, []);
        return copy;
    }

    internal List<Slide> ImportSlides(IReadOnlyList<Slide> slides, int index, SlideImportOptions options)
    {
        List<Slide> made = [];
        Dictionary<Presentation, ImportState> states = [];
        List<(string Part, OpcRelationship Link, ImportState State)> links = [];
        foreach (Slide slide in slides)
        {
            if (slide.Presentation == this)
            {
                made.Add(DuplicateSlide(slide, index + made.Count));
                continue;
            }

            if (!states.TryGetValue(slide.Presentation, out ImportState? state))
            {
                slide.Presentation.WriteCharts();
                states[slide.Presentation] = state = new ImportState(this, slide.Presentation, options, links);
            }

            SlideLayout? layout = state.LayoutFor(slide);
            string name = Package.UniqueName("/ppt/slides/slide", ".xml");
            state.Layout = layout;
            state.Copier.Copy(slide.PartName, name);
            Slide copy = AddSlideEntry(index + made.Count, name, layout);
            AfterCopy(state.Copier, copy, slide.Presentation, [.. links.Select(l => l.Part + "|" + l.Link.Id)]);
            state.Copier.ForgetOwnedParts();
            made.Add(copy);
        }

        // Links between the slides imported point at their copies; links to slides left behind go.
        foreach ((string part, OpcRelationship link, ImportState state) in links)
        {
            if (state.Copier.Copies.GetValueOrDefault(link.TargetName) is { } copied && Slides.List.Any(s => s.PartName == copied))
            {
                Package.AddRelationship(part, PptxNames.SlideRelationship, copied, link.Id, external: false);
            }
            else if (Package.GetPart(part) is { } owner)
            {
                RemoveReferences(Package.Xml(owner), link.Id);
            }
        }

        return made;
    }

    /// <summary>Adds the slide list entry, the presentation's relationship and the model's slide for a slide part already in the package.</summary>
    private Slide AddSlideEntry(int index, string name, SlideLayout? layout, bool lastSection = false)
    {
        string rid = Package.AddRelationship(main.Part.Name, PptxNames.SlideRelationship, name);
        XElement list = main.Root.Element(PptxNames.P + "sldIdLst") ?? AddList();
        uint id = Math.Max(255, list.Elements(PptxNames.P + "sldId").Select(e => PptxNames.UInt(e, "id") ?? 0).DefaultIfEmpty(0u).Max()) + 1;
        XElement entry = new(PptxNames.P + "sldId", new XAttribute("id", PptxNames.Text(id)), new XAttribute(PptxNames.R + "id", rid));
        if (index < Slides.Count)
        {
            Slides[index].IdElement.AddBeforeSelf(entry);
        }
        else if (Slides.Count > 0)
        {
            Slides[^1].IdElement.AddAfterSelf(entry);
        }
        else
        {
            list.Add(entry);
        }

        main.MarkChanged();
        Slide slide = new(this, Package.Xml(Package.GetPart(name)!), layout, entry);
        Slides.List.Insert(index, slide);
        Sections.SlideAdded(slide, index, lastSection);
        return slide;

        XElement AddList()
        {
            XElement made = new(PptxNames.P + "sldIdLst");
            InsertInOrder(made);
            return made;
        }
    }

    /// <summary>
    /// Tidies a slide just copied: a new creation id, the references to relationships left out gone, and its comments given
    /// new ids (and authors here, when they came from another presentation).
    /// </summary>
    private void AfterCopy(PartCopier copier, Slide slide, Presentation? from, HashSet<string> deferred)
    {
        XElement root = slide.Xml.Root;
        uint? creation = null;
        if (root.Descendants(PptxNames.P14 + "creationId").FirstOrDefault() is { } creationId)
        {
            creation = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            creationId.SetAttributeValue("val", PptxNames.Text(creation.Value));
        }

        foreach ((string part, List<string> ids) in copier.Dropped)
        {
            if (Package.GetPart(part) is { } dropped)
            {
                foreach (string id in ids.Where(i => !deferred.Contains(part + "|" + i)))
                {
                    RemoveReferences(Package.Xml(dropped), id);
                }
            }
        }

        copier.Dropped.Clear();
        foreach (OpcRelationship relationship in Package.Relationships(slide.PartName).ToList())
        {
            if (relationship.External || Package.GetPart(relationship.TargetName) is not { } part)
            {
                continue;
            }

            if (OpcRelationshipTypes.Same(relationship.Type, LegacyCommentsRelationship))
            {
                LegacyComments(Package.Xml(part), from);
            }
            else if (OpcRelationshipTypes.Same(relationship.Type, ModernCommentsRelationship))
            {
                ModernComments(Package.Xml(part), from, slide.SlideId, creation);
            }
        }

        slide.Xml.MarkChanged();
    }

    /// <summary>Takes out what used a relationship that is gone: hyperlinks (the text or shape stays) and a comments part's mention.</summary>
    private static bool RemoveReferences(XmlPart xml, string id)
    {
        bool removed = false;
        foreach (XElement element in xml.Root.Descendants().Where(e => e.Attributes().Any(a => a.Name.Namespace == PptxNames.R && a.Value == id)).ToList())
        {
            if (element.Name.LocalName.StartsWith("hlink", StringComparison.Ordinal) || element.Name.LocalName == "snd")
            {
                element.Remove();
            }
            else if (element.Name == Comments.P188 + "commentRel")
            {
                element.Parent?.Remove();
            }
            else
            {
                continue;
            }

            xml.MarkChanged();
            removed = true;
        }

        return removed;
    }

    /// <summary>Legacy comments copied: each takes its author here (made when missing) and the author's next number.</summary>
    private void LegacyComments(XmlPart part, Presentation? from)
    {
        // Each comment's old author and number, to point its replies at the new ones.
        Dictionary<(string?, string?), XElement> renumbered = [];
        foreach (XElement comment in part.Root.Elements(PptxNames.P + "cm"))
        {
            string? authorId = (string?)comment.Attribute("authorId");
            XElement? author = from is null ? LegacyAuthor(this, authorId) : LegacyAuthorLike(LegacyAuthor(from, authorId));
            if (author is null)
            {
                continue;
            }

            uint next = (PptxNames.UInt(author, "lastIdx") ?? 0) + 1;
            renumbered.TryAdd((authorId, (string?)comment.Attribute("idx")), comment);
            author.SetAttributeValue("lastIdx", PptxNames.Text(next));
            comment.SetAttributeValue("authorId", (string?)author.Attribute("id"));
            comment.SetAttributeValue("idx", PptxNames.Text(next));
            Package.Xml(Package.Related(main.Part.Name, LegacyAuthorsRelationship)!).MarkChanged();
        }

        foreach (XElement parent in part.Root.Descendants(PptxNames.P15 + "parentCm"))
        {
            if (renumbered.TryGetValue(((string?)parent.Attribute("authorId"), (string?)parent.Attribute("idx")), out XElement? comment))
            {
                parent.SetAttributeValue("authorId", (string?)comment.Attribute("authorId"));
                parent.SetAttributeValue("idx", (string?)comment.Attribute("idx"));
            }
        }

        part.MarkChanged();
    }

    /// <summary>Modern comments copied: new ids, the slide's id and creation id, and their authors added here when missing.</summary>
    private void ModernComments(XmlPart part, Presentation? from, uint slideId, uint? creation)
    {
        foreach (XElement element in part.Root.Descendants().Where(e => e.Name == Comments.P188 + "cm" || e.Name == Comments.P188 + "reply"))
        {
            element.SetAttributeValue("id", Comments.NewGuid());
            if (from is not null && (string?)element.Attribute("authorId") is { } authorId)
            {
                ModernAuthorFrom(from, authorId);
            }
        }

        foreach (XElement marker in part.Root.Descendants(Comments.Pc + "sldMk"))
        {
            if (marker.Attribute("sldId") is not null)
            {
                marker.SetAttributeValue("sldId", PptxNames.Text(slideId));
            }

            if (creation is uint value && marker.Attribute("creationId") is not null)
            {
                marker.SetAttributeValue("creationId", PptxNames.Text(value));
            }
        }

        part.MarkChanged();
    }

    private static XElement? LegacyAuthor(Presentation presentation, string? id) =>
        id is null ? null : Comments.LegacyAuthors(presentation)?.Root.Elements(PptxNames.P + "cmAuthor").FirstOrDefault(e => (string?)e.Attribute("id") == id);

    /// <summary>The legacy author here with the name of <paramref name="other"/>, added when there is none.</summary>
    private XElement? LegacyAuthorLike(XElement? other)
    {
        if (other is null)
        {
            return null;
        }

        string name = (string?)other.Attribute("name") ?? "";
        XmlPart authors = Comments.LegacyAuthors(this) ?? AddLegacyAuthors();
        if (authors.Root.Elements(PptxNames.P + "cmAuthor").FirstOrDefault(e => (string?)e.Attribute("name") == name) is { } found)
        {
            return found;
        }

        List<XElement> all = [.. authors.Root.Elements(PptxNames.P + "cmAuthor")];
        XElement made = new(PptxNames.P + "cmAuthor",
            new XAttribute("id", PptxNames.Text(all.Select(e => PptxNames.UInt(e, "id") ?? 0).DefaultIfEmpty(0u).Max() + 1)),
            new XAttribute("name", name), new XAttribute("initials", (string?)other.Attribute("initials") ?? ""), new XAttribute("lastIdx", "0"),
            new XAttribute("clrIdx", PptxNames.Text(all.Count)));
        authors.Root.Add(made);
        authors.MarkChanged();
        return made;
    }

    private XmlPart AddLegacyAuthors()
    {
        string name = Package.GetPart("/ppt/commentAuthors.xml") is null ? "/ppt/commentAuthors.xml" : Package.UniqueName("/ppt/commentAuthors", ".xml");
        PackagePart part = Package.AddXmlPart(name, DefaultTemplate.Ct + "commentAuthors+xml", DefaultTemplate.Parse($"<p:cmAuthorLst {DefaultTemplate.Namespaces}/>"));
        Package.AddRelationship(main.Part.Name, LegacyAuthorsRelationship, part.Name);
        return part.Xml!;
    }

    /// <summary>Copies the modern author <paramref name="id"/> of <paramref name="from"/> here, when this presentation does not have it.</summary>
    private void ModernAuthorFrom(Presentation from, string id)
    {
        XmlPart authors = Comments.ModernAuthors(this) ?? Comments.AddModernAuthors(this);
        if (authors.Root.Elements(Comments.P188 + "author").Any(e => (string?)e.Attribute("id") == id)
            || Comments.ModernAuthors(from)?.Root.Elements(Comments.P188 + "author").FirstOrDefault(e => (string?)e.Attribute("id") == id) is not { } author)
        {
            return;
        }

        authors.Root.Add(new XElement(author));
        authors.MarkChanged();
    }

    /// <summary>The next id for a master or layout: above every one the presentation has, from 2^31 as the schema asks.</summary>
    private uint NextMasterId()
    {
        uint highest = FirstMasterId - 1;
        foreach (XElement id in main.Root.Element(PptxNames.P + "sldMasterIdLst")?.Elements(PptxNames.P + "sldMasterId") ?? [])
        {
            highest = Math.Max(highest, PptxNames.UInt(id, "id") ?? 0);
        }

        foreach (SlideMaster master in masters)
        {
            foreach (XElement id in master.Xml.Root.Element(PptxNames.P + "sldLayoutIdLst")?.Elements(PptxNames.P + "sldLayoutId") ?? [])
            {
                highest = Math.Max(highest, PptxNames.UInt(id, "id") ?? 0);
            }
        }

        return highest + 1;
    }

    /// <summary>
    /// What a master or layout looks like, to tell whether two are the same: its XML (a master's without its list of layouts)
    /// and what its relationships point at, the layouts and master left out.
    /// </summary>
    private static string Fingerprint(SlideBase part, string skippedType)
    {
        PptxPackage package = part.Presentation.Package;
        XElement copy = new(part.Xml.Root);
        copy.Element(PptxNames.P + "sldLayoutIdLst")?.Remove();
        StringBuilder text = new(copy.ToString(SaveOptions.DisableFormatting));
        foreach (OpcRelationship relationship in package.Relationships(part.PartName).OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            string type = PartCopier.Transitional(relationship.Type);
            if (OpcRelationshipTypes.Same(type, skippedType))
            {
                continue;
            }

            text.Append('|').Append(relationship.Id).Append(' ').Append(type).Append(' ');
            if (relationship.External)
            {
                text.Append(relationship.Target);
            }
            else if (package.GetPart(relationship.TargetName) is { } target)
            {
                text.Append(PartCopier.IsXml(target)
                    ? package.Xml(target).Root.ToString(SaveOptions.DisableFormatting)
                    : Convert.ToHexString(SHA256.HashData(target.Data)));
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The state of one import from one presentation: the copier, and the masters and layouts matched or copied.</summary>
    private sealed class ImportState
    {
        private readonly Presentation target;
        private readonly Presentation source;
        private readonly SlideImportOptions options;
        private readonly Dictionary<SlideBase, string> fingerprints = [];
        private readonly HashSet<string> wantedLayouts = new(StringComparer.OrdinalIgnoreCase);
        private string? notesMaster;

        public ImportState(Presentation target, Presentation source, SlideImportOptions options, List<(string, OpcRelationship, ImportState)> links)
        {
            this.target = target;
            this.source = source;
            this.options = options;
            Copier = new PartCopier(source.Package, target.Package) { Redirect = Redirect };

            string? Redirect(string from, OpcRelationship relationship)
            {
                string type = PartCopier.Transitional(relationship.Type);
                if (OpcRelationshipTypes.Same(type, PptxNames.SlideLayoutRelationship))
                {
                    // A slide's layout is the one chosen; a master copied takes only the layouts asked for.
                    return Layout is not null && source.Slides.List.Any(s => s.PartName == from) ? Layout.PartName
                        : wantedLayouts.Contains(relationship.TargetName) ? null : "";
                }

                if (OpcRelationshipTypes.Same(type, PptxNames.SlideRelationship))
                {
                    links.Add((Copier!.Copies[from], relationship, this));
                    return "";
                }

                if (OpcRelationshipTypes.Same(type, PptxNames.NotesSlideRelationship))
                {
                    return options.IncludeNotes ? null : "";
                }

                if (OpcRelationshipTypes.Same(type, PptxNames.NotesMasterRelationship))
                {
                    return notesMaster ??= (target.NotesMasterPart ?? DefaultTemplate.AddNotesMaster(target)).Name;
                }

                if (OpcRelationshipTypes.Same(type, LegacyCommentsRelationship) || OpcRelationshipTypes.Same(type, ModernCommentsRelationship))
                {
                    return options.IncludeComments ? null : "";
                }

                return OpcRelationshipTypes.Same(type, PptxNames.HandoutMasterRelationship) ? "" : null;
            }
        }

        public PartCopier Copier { get; }

        /// <summary>The layout the slide being copied follows here.</summary>
        public SlideLayout? Layout { get; set; }

        /// <summary>The layout here a slide of the source follows: one that matches, or its own copied.</summary>
        public SlideLayout? LayoutFor(Slide slide)
        {
            if (slide.Layout is not { } layout)
            {
                return Fallback(null);
            }

            return options.Formatting == SlideFormatting.KeepSource ? Keep(layout) : Fallback(layout);
        }

        private SlideLayout? Fallback(SlideLayout? layout)
        {
            List<SlideLayout> all = [.. target.masters.SelectMany(m => m.LayoutList)];
            if (layout is not null)
            {
                bool typed = layout.LayoutType != SlideLayoutType.Custom;
                if ((all.Find(l => typed && l.LayoutType == layout.LayoutType && l.Name == layout.Name)
                    ?? all.Find(l => layout.Name.Length > 0 && l.Name == layout.Name)
                    ?? all.Find(l => typed && l.LayoutType == layout.LayoutType)) is { } match)
                {
                    return match;
                }
            }

            return all.Find(l => l.LayoutType == SlideLayoutType.TitleAndContent) ?? all.FirstOrDefault() ?? (layout is null ? null : Keep(layout));
        }

        private SlideLayout Keep(SlideLayout layout)
        {
            SlideMaster sourceMaster = layout.Master;
            string masterPrint = Print(sourceMaster, PptxNames.SlideLayoutRelationship);
            string layoutPrint = Print(layout, PptxNames.SlideMasterRelationship);
            foreach (SlideMaster master in target.masters)
            {
                if (Print(master, PptxNames.SlideLayoutRelationship) != masterPrint)
                {
                    continue;
                }

                if (master.LayoutList.Find(l => Print(l, PptxNames.SlideMasterRelationship) == layoutPrint) is { } same)
                {
                    return same;
                }

                // The master is here already: the layout joins it.
                Copier.Map(sourceMaster.PartName, master.PartName);
                return Join(master, layout);
            }

            // A master copied before whose copy no longer matches (a part it refers to left behind) takes the layout too.
            if (Copier.Copies.TryGetValue(sourceMaster.PartName, out string? earlier)
                && target.masters.Find(m => string.Equals(m.PartName, earlier, StringComparison.OrdinalIgnoreCase)) is { } copiedBefore)
            {
                return copiedBefore.LayoutList.Find(l => Copier.Copies.TryGetValue(layout.PartName, out string? name) && string.Equals(l.PartName, name, StringComparison.OrdinalIgnoreCase))
                    ?? Join(copiedBefore, layout);
            }

            return CopyMaster(sourceMaster, layout);
        }

        /// <summary>Copies a layout into a master here, its link to its own master pointing to that one.</summary>
        private SlideLayout Join(SlideMaster master, SlideLayout layout)
        {
            string name = Copier.Copies.TryGetValue(layout.PartName, out string? copied) ? copied : Copier.Copy(layout.PartName);
            string rid = target.Package.AddRelationship(master.PartName, PptxNames.SlideLayoutRelationship, name);
            XElement list = master.Xml.Root.Element(PptxNames.P + "sldLayoutIdLst") ?? AddLayoutList(master.Xml.Root);
            list.Add(new XElement(PptxNames.P + "sldLayoutId", new XAttribute("id", PptxNames.Text(target.NextMasterId())), new XAttribute(PptxNames.R + "id", rid)));
            master.Xml.MarkChanged();
            SlideLayout added = new(target, target.Package.Xml(target.Package.GetPart(name)!), master);
            master.LayoutList.Add(added);
            return added;
        }

        /// <summary>Copies a master with its theme and the one layout asked for; its other layouts stay behind.</summary>
        private SlideLayout CopyMaster(SlideMaster sourceMaster, SlideLayout layout)
        {
            wantedLayouts.Add(layout.PartName);
            string name = Copier.Copy(sourceMaster.PartName);
            wantedLayouts.Clear();
            XmlPart xml = target.Package.Xml(target.Package.GetPart(name)!);
            HashSet<string> dropped = Copier.Dropped.Remove(name, out List<string>? ids) ? [.. ids] : [];
            XElement? list = xml.Root.Element(PptxNames.P + "sldLayoutIdLst");
            foreach (XElement entry in list?.Elements(PptxNames.P + "sldLayoutId").ToList() ?? [])
            {
                if ((string?)entry.Attribute(PptxNames.R + "id") is not { } rid || dropped.Contains(rid) || target.Package.Target(name, rid) is null)
                {
                    entry.Remove();
                }
            }

            string masterRid = target.Package.AddRelationship(target.main.Part.Name, PptxNames.SlideMasterRelationship, name);
            XElement masters = target.main.Root.Element(PptxNames.P + "sldMasterIdLst") ?? AddMasterList();
            masters.Add(new XElement(PptxNames.P + "sldMasterId", new XAttribute("id", PptxNames.Text(target.NextMasterId())), new XAttribute(PptxNames.R + "id", masterRid)));
            SlideMaster master = new(target, xml);
            target.masters.Add(master);
            foreach (XElement entry in list?.Elements(PptxNames.P + "sldLayoutId") ?? [])
            {
                entry.SetAttributeValue("id", PptxNames.Text(target.NextMasterId()));
                if (target.IdTarget(name, entry, PptxNames.SlideLayoutRelationship) is { } part)
                {
                    master.LayoutList.Add(new SlideLayout(target, target.Package.Xml(part), master));
                }
            }

            xml.MarkChanged();
            target.main.MarkChanged();
            // A master that does not list the layout (a damaged deck) still gets it.
            return master.LayoutList.Find(l => Copier.Copies.TryGetValue(layout.PartName, out string? copied) && string.Equals(l.PartName, copied, StringComparison.OrdinalIgnoreCase))
                ?? Join(master, layout);

            XElement AddMasterList()
            {
                XElement made = new(PptxNames.P + "sldMasterIdLst");
                target.InsertInOrder(made);
                return made;
            }
        }

        private static XElement AddLayoutList(XElement master)
        {
            XElement made = new(PptxNames.P + "sldLayoutIdLst");
            if (master.Element(PptxNames.P + "clrMap") is { } map)
            {
                map.AddAfterSelf(made);
            }
            else
            {
                master.Add(made);
            }

            return made;
        }

        private string Print(SlideBase part, string skipped)
        {
            if (!fingerprints.TryGetValue(part, out string? print))
            {
                fingerprints[part] = print = Fingerprint(part, skipped);
            }

            return print;
        }
    }
}

/// <summary>Duplicating slides and importing them.</summary>
public sealed partial class SlideCollection
{
    /// <summary>
    /// Adds a copy of <paramref name="slide"/> just after it, as PowerPoint's Duplicate Slide does: its shapes, notes page,
    /// comments, charts, diagrams and embedded objects copied, its pictures and media shared with it, and its layout the same.
    /// </summary>
    /// <exception cref="ArgumentNullException">The slide is null.</exception>
    /// <exception cref="ArgumentException">The slide is not in this presentation.</exception>
    public Slide Duplicate(Slide slide)
    {
        int index = CheckOwn(slide);
        return presentation.DuplicateSlide(slide, index + 1);
    }

    /// <summary>Adds a copy of <paramref name="slide"/>, as <see cref="Duplicate(Slide)"/> does, at <paramref name="index"/>.</summary>
    /// <exception cref="ArgumentNullException">The slide is null.</exception>
    /// <exception cref="ArgumentException">The slide is not in this presentation.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative or past <see cref="Count"/>.</exception>
    public Slide Duplicate(Slide slide, int index)
    {
        CheckOwn(slide);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, Count);
        return presentation.DuplicateSlide(slide, index);
    }

    /// <summary>
    /// Adds at the end a copy of <paramref name="slide"/> from another presentation, with its pictures, media, charts,
    /// diagrams and embedded objects, and its notes and comments unless <paramref name="options"/> leave them out. Its layout
    /// is chosen by <see cref="SlideImportOptions.Formatting"/>; links to slides not imported with it are taken out. A slide
    /// of this presentation is duplicated.
    /// </summary>
    /// <exception cref="ArgumentNullException">The slide is null.</exception>
    public Slide Import(Slide slide, SlideImportOptions? options = null) => Import(slide, Count, options);

    /// <summary>Adds a copy of <paramref name="slide"/>, as <see cref="Import(Slide, SlideImportOptions?)"/> does, at <paramref name="index"/>.</summary>
    /// <exception cref="ArgumentNullException">The slide is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The index is negative or past <see cref="Count"/>.</exception>
    public Slide Import(Slide slide, int index, SlideImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(slide);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, Count);
        return presentation.ImportSlides([slide], index, options ?? new SlideImportOptions())[0];
    }

    /// <summary>
    /// Adds copies of <paramref name="slides"/> at the end, in order, as <see cref="Import(Slide, SlideImportOptions?)"/> does;
    /// links between them point at the copies.
    /// </summary>
    /// <returns>The copies, in order.</returns>
    /// <exception cref="ArgumentNullException">The list or a slide in it is null.</exception>
    public IReadOnlyList<Slide> ImportRange(IEnumerable<Slide> slides, SlideImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(slides);
        List<Slide> list = [.. slides];
        foreach (Slide slide in list)
        {
            ArgumentNullException.ThrowIfNull(slide, nameof(slides));
        }

        return presentation.ImportSlides(list, Count, options ?? new SlideImportOptions());
    }

    private int CheckOwn(Slide slide)
    {
        ArgumentNullException.ThrowIfNull(slide);
        int index = List.IndexOf(slide);
        if (index < 0)
        {
            throw new ArgumentException("The slide is not in this presentation.", nameof(slide));
        }

        return index;
    }
}
