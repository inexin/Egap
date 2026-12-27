using System.Globalization;

namespace Egap.Pdf.Signatures;

/// <summary>
/// Compares each revision after a signature with the one before it and judges every changed object against the
/// signature's permissions (Phase 5 design Q8; ISO 32000-2, 12.8.2.2 to 12.8.2.4): long-term validation data (a DSS, document
/// timestamps) always; form filling and signing from DocMDP 2; annotations from DocMDP 3; nothing that changes page content,
/// resources, the page tree or a locked field. An object's role comes from where the catalog reaches it in each revision, so
/// an object rewritten under page content is judged as page content wherever else it is used (the hide-and-replace attacks).
/// What an annotation or field holds in objects of its own, such as its appearance streams, is judged as that annotation or
/// field. Long-term validation data is what only the DSS reaches.
/// </summary>
internal static class ChangeAnalyzer
{
    private const int LongTerm = 0;
    private const int FormFilling = 2;
    private const int Annotating = 3;
    private const int Suspicious = 100;
    private const int Disallowed = 200;

    /// <summary>The most dictionaries, arrays and streams one revision's roles are read from.</summary>
    private const int MaxWalked = 2_000_000;

    /// <summary>Field keys whose change is filling the form or drawing its appearance.</summary>
    private static readonly HashSet<string> FillingKeys = ["V", "AS", "AP", "RV", "MK", "DA", "Q", "DS"];

    /// <summary>Form keys a filled or newly signed form may change.</summary>
    private static readonly HashSet<string> FormKeys = ["Fields", "SigFlags", "NeedAppearances", "DR", "DA"];

    [Flags]
    private enum Role
    {
        None = 0,
        Catalog = 1,
        Info = 1 << 1,
        Metadata = 1 << 2,
        Pages = 1 << 3,
        Page = 1 << 4,
        Content = 1 << 5,
        Resource = 1 << 6,
        Annotation = 1 << 7,
        Widget = 1 << 8,
        Field = 1 << 9,
        Appearance = 1 << 10,
        Form = 1 << 11,
        FormResource = 1 << 12,
        Signature = 1 << 13,
        Dss = 1 << 14,
        Other = 1 << 15,
        FieldData = 1 << 16,
    }

    /// <summary>What is judged at most this level for a signature: its DocMDP, or a certification's before it, else annotations.</summary>
    public static List<PdfSignatureChange> Analyze(PdfDocument document, PdfSignature signature, out bool complete, int maxWalked = MaxWalked)
    {
        List<PdfSignatureChange> changes = [];
        complete = true;
        if (signature.Revision is not { } signed || signed.IsLatest)
        {
            return changes;
        }

        int permission = Permission(document, signature);
        List<PdfFieldLock> locks = [];
        if (signature.FieldLock is { } own)
        {
            locks.Add(own);
        }

        IReadOnlyList<PdfRevision> revisions = document.Revisions;
        PdfDocument before;
        try
        {
            before = revisions[signed.Index].Open();
        }
        catch (PdfException e)
        {
            complete = false;
            changes.Add(new PdfSignatureChange(signed.Index, 0, PdfChangeVerdict.Suspicious, $"The signed revision could not be opened: {e.Message}"));
            return changes;
        }

        permission = Math.Min(permission, LockedPermission(before));

        // Each revision is compared with the one before it; the last is the document itself.
        for (int index = signed.Index + 1; index < revisions.Count; index++)
        {
            PdfDocument after;
            try
            {
                after = revisions[index].IsLatest ? document : revisions[index].Open();
            }
            catch (PdfException e)
            {
                complete = false;
                changes.Add(new PdfSignatureChange(index, 0, PdfChangeVerdict.Suspicious, $"The revision could not be opened: {e.Message}"));
                break;
            }

            try
            {
                if (!Compare(before, after, index, signature.Name, permission, locks, changes, maxWalked))
                {
                    complete = false;
                    changes.Add(new PdfSignatureChange(index, 0, PdfChangeVerdict.Suspicious, "The revision has too many objects to be compared in full."));
                }
            }
            catch (PdfException e)
            {
                complete = false;
                changes.Add(new PdfSignatureChange(index, 0, PdfChangeVerdict.Suspicious, $"The revision could not be compared: {e.Message}"));
            }

            if (!ReferenceEquals(before, document))
            {
                before.Dispose();
            }

            before = after;
        }

        if (!ReferenceEquals(before, document))
        {
            before.Dispose();
        }

        return changes;
    }

    /// <summary>The verdict for the changes: invalid for any disallowed, indeterminate for any suspicious, else valid.</summary>
    public static PdfVerdict Verdict(IReadOnlyList<PdfSignatureChange> changes)
    {
        return changes.Any(c => c.Verdict == PdfChangeVerdict.Disallowed) ? PdfVerdict.Invalid
            : changes.Any(c => c.Verdict == PdfChangeVerdict.Suspicious) ? PdfVerdict.Indeterminate
            : PdfVerdict.Valid;
    }

    /// <summary>
    /// The DocMDP level later revisions are held to: the signature's own, its lock's (PDF 2.0), and that of a certification
    /// signature at or before it, the strictest winning; an approval signature in a document without one allows annotations.
    /// </summary>
    private static int Permission(PdfDocument document, PdfSignature signature)
    {
        int permission = Annotating;
        foreach (PdfSignature other in document.Signatures)
        {
            bool atOrBefore = other.Revision is { } r && signature.Revision is { } s && r.Index <= s.Index;
            if (ReferenceEquals(other.Dictionary, signature.Dictionary) || (atOrBefore && other.Kind == PdfSignatureKind.Certification))
            {
                if (other.Certification is { } level)
                {
                    permission = Math.Min(permission, (int)level);
                }
            }
        }

        if (signature.FieldLock?.Certification is { } locked)
        {
            permission = Math.Min(permission, (int)locked);
        }

        return permission;
    }

    /// <summary>
    /// The level the signed fields' <c>/Lock</c> dictionaries hold later revisions to (their <c>/P</c>, PDF 2.0), as the signed
    /// revision has them.
    /// </summary>
    private static int LockedPermission(PdfDocument signed)
    {
        int permission = Annotating;
        try
        {
            foreach (PdfSignatureField field in signed.Form.GetAllFields().OfType<PdfSignatureField>())
            {
                if (field.Dictionary.Get("V") is PdfDictionary && field.Lock?.Certification is { } level)
                {
                    permission = Math.Min(permission, (int)level);
                }
            }
        }
        catch (PdfException)
        {
            // A form that cannot be walked locks nothing more than the signature's own references say.
        }

        return permission;
    }

    /// <summary>Judges one revision's changes; false when a revision was too large to read every object's roles.</summary>
    private static bool Compare(PdfDocument before, PdfDocument after, int revision, string signedField, int permission, List<PdfFieldLock> locks, List<PdfSignatureChange> changes, int maxWalked)
    {
        Graph old = Walk(before, signedField, locks, maxWalked);
        Graph now = Walk(after, signedField, locks, maxWalked);
        Func<int, bool> existed = number => before.Xref.TryGet(number, out Parsing.XrefEntry entry) && entry.Kind != Parsing.XrefEntryKind.Free;
        HashSet<int> numbers = [.. before.Xref.Entries.Select(e => e.Key), .. after.Xref.Entries.Select(e => e.Key)];
        foreach (int number in numbers.Order())
        {
            bool hadEntry = before.Xref.TryGet(number, out Parsing.XrefEntry oldEntry) && oldEntry.Kind != Parsing.XrefEntryKind.Free;
            bool hasEntry = after.Xref.TryGet(number, out Parsing.XrefEntry newEntry) && newEntry.Kind != Parsing.XrefEntryKind.Free;
            if (!hadEntry && !hasEntry)
            {
                continue;
            }

            Role roles = old.Roles.GetValueOrDefault(number) | now.Roles.GetValueOrDefault(number);

            // The same entry does not make the same object: the object stream holding it may have been replaced, or the offset
            // may point past the end of the older revision. An object changed in memory is left to the save that writes it.
            if (hadEntry && hasEntry && oldEntry == newEntry
                && (roles == Role.None || after.Objects.IsModified(number) || SameStored(before.Objects.Get(number), after.Objects.Get(number))))
            {
                continue;
            }

            // Under another generation every reference to the old object reads as null: it is removed and another added.
            if (hadEntry && hasEntry && Generation(oldEntry) != Generation(newEntry))
            {
                if (old.Roles.GetValueOrDefault(number) != Role.None)
                {
                    Add(number, before.Objects.Get(number), PdfNull.Instance, had: true, has: false);
                }

                hadEntry = false;
            }

            PdfObject oldValue = hadEntry ? before.Objects.Get(number) : PdfNull.Instance;
            PdfObject newValue = hasEntry ? after.Objects.Get(number) : PdfNull.Instance;
            if (hadEntry && hasEntry && Same(oldValue, newValue, 0))
            {
                continue;
            }

            // Object streams and cross-reference streams hold the file together; one the document itself uses is judged.
            if (roles == Role.None && (IsStructural(newValue) || IsStructural(oldValue)))
            {
                continue;
            }

            Add(number, oldValue, newValue, hadEntry, hasEntry);
        }

        void Add(int number, PdfObject oldValue, PdfObject newValue, bool had, bool has)
        {
            Role roles = old.Roles.GetValueOrDefault(number) | now.Roles.GetValueOrDefault(number);
            int owned = had ? old.Owned.GetValueOrDefault(number) : 0;

            // A resource dictionary the form shares may gain entries as fields are filled.
            if (owned != 0 && (roles & Role.FormResource) != 0 && oldValue is PdfDictionary resources && newValue is PdfDictionary grown && Grown(resources, grown, 0))
            {
                owned = 0;
            }

            bool list = old.Lists.Contains(number) || now.Lists.Contains(number);
            (int level, string description) = Judge(number, roles, oldValue, newValue, had, has, after, existed, signedField, locks, list ? 0 : owned);
            if (owned > level)
            {
                (level, description) = (owned, string.Create(CultureInfo.InvariantCulture, $"Object {number}, part of an annotation or of a locked or signed field, was {(has ? "changed" : "removed")}."));
            }

            changes.Add(new PdfSignatureChange(revision, number, Verdict(level, permission), description));
        }

        // The trailer's own entries: /Info replaced, /Root replaced, /Encrypt added or removed.
        foreach (string key in (string[])["Root", "Info", "Encrypt"])
        {
            if (!Same(before.Trailer[key] ?? PdfNull.Instance, after.Trailer[key] ?? PdfNull.Instance, 0))
            {
                int level = key == "Info" ? FormFilling : Disallowed;
                changes.Add(new PdfSignatureChange(revision, 0, Verdict(level, permission), $"The trailer's /{key} changed."));
            }
        }

        return old.Complete && now.Complete;
    }

    private static PdfChangeVerdict Verdict(int level, int permission)
    {
        return level switch
        {
            Disallowed => PdfChangeVerdict.Disallowed,
            Suspicious => PdfChangeVerdict.Suspicious,
            _ when level == LongTerm || level <= permission => PdfChangeVerdict.Allowed,
            _ => PdfChangeVerdict.Disallowed,
        };
    }

    /// <summary>The level one changed object needs, by the roles it plays in either revision, and a sentence on it.</summary>
    private static (int Level, string Description) Judge(int number, Role roles, PdfObject oldValue, PdfObject newValue, bool hadEntry, bool hasEntry, PdfDocument after, Func<int, bool> existed, string signedField, List<PdfFieldLock> locks, int owned)
    {
        string what = string.Create(CultureInfo.InvariantCulture, $"Object {number}");
        if (roles == Role.None)
        {
            return hadEntry ? (Suspicious, $"{what}, used by neither revision, was changed.") : (Suspicious, $"{what} was added, but nothing uses it.");
        }

        // A field's value, lock or seed value held in an object of its own is no field: the field it belongs to says what
        // changing it needs (the value of a locked or signed field, and any other entry that exists, may not change).
        const Role Itself = Role.Catalog | Role.Form | Role.Page | Role.Pages | Role.Content | Role.Resource | Role.Annotation | Role.Widget | Role.Field | Role.Signature | Role.Other;
        if ((roles & Role.FieldData) != 0 && (roles & Itself) == 0 && !(newValue is PdfDictionary held && IsAnnotationOrField(held)))
        {
            return (owned != 0 ? owned : FormFilling, $"{what}, a field's value or settings, was {(!hasEntry ? "removed" : hadEntry ? "changed" : "added")}.");
        }

        if (!hasEntry)
        {
            return roles is Role.Annotation or Role.Appearance ? (Annotating, $"{what}, an annotation, was removed.") : (Disallowed, $"{what} ({roles}) was removed.");
        }

        // Anything that draws the page: its content, resources and tree, and the catalog's other parts.
        const Role Drawing = Role.Pages | Role.Content | Role.Resource | Role.Other;
        if ((roles & Drawing) != 0)
        {
            return (Disallowed, $"{what} ({roles & Drawing}) changed: it is part of what the signed pages show.");
        }

        if (newValue is PdfArray list && (roles & (Role.Annotation | Role.Widget | Role.Field)) != 0)
        {
            // An annotation or field list held in an object of its own is judged by what was added and removed; any other
            // array, such as a value or a rectangle, is the data of its annotation or field.
            return owned != 0
                ? (owned, $"{what}, part of an annotation or field, was changed.")
                : JudgeList(what, oldValue as PdfArray ?? [], list, after);
        }

        if ((roles & Role.Page) != 0)
        {
            return JudgePage(what, oldValue, newValue, after);
        }

        if ((roles & Role.Catalog) != 0)
        {
            return JudgeCatalog(what, oldValue, newValue);
        }

        if ((roles & (Role.Widget | Role.Field)) != 0)
        {
            return JudgeField(what, oldValue, newValue, hadEntry, existed, signedField, locks);
        }

        if ((roles & Role.Form) != 0)
        {
            return JudgeForm(what, oldValue, newValue);
        }

        if ((roles & Role.Signature) != 0)
        {
            return hadEntry ? (Disallowed, $"{what}, a signature dictionary, was changed after signing.")
                : (IsDocumentTimestamp(newValue) ? LongTerm : FormFilling, $"{what}, a new signature, was added.");
        }

        if (roles == Role.Dss)
        {
            return (LongTerm, $"{what}, long-term validation data, was added or updated.");
        }

        if ((roles & Role.Annotation) != 0)
        {
            return (Annotating, hadEntry ? $"{what}, an annotation, was changed." : $"{what}, an annotation, was added.");
        }

        if ((roles & (Role.Appearance | Role.FormResource)) != 0)
        {
            return (FormFilling, $"{what}, a field's appearance or the form's resources, was {(hadEntry ? "changed" : "added")}.");
        }

        if ((roles & (Role.Info | Role.Metadata)) != 0)
        {
            return (FormFilling, $"{what}, the document's metadata, was changed.");
        }

        return (Suspicious, $"{what} ({roles}) changed.");
    }

    private static (int Level, string Description) JudgePage(string what, PdfObject oldValue, PdfObject newValue, PdfDocument after)
    {
        if (oldValue is not PdfDictionary oldPage || newValue is not PdfDictionary newPage)
        {
            return (Disallowed, $"{what}, a page, was replaced.");
        }

        List<string> keys = ChangedKeys(oldPage, newPage);
        if (keys.Any(k => k != "Annots"))
        {
            return (Disallowed, $"{what}, a page, changed its {string.Join(", ", keys.Select(k => "/" + k))}.");
        }

        // Only /Annots: judged by what was added and removed.
        (int level, _) = JudgeList(what, Items(oldPage["Annots"]), Items(newPage["Annots"]), after);
        return (level, $"{what}, a page, changed its annotations.");
    }

    /// <summary>
    /// A list of annotations or fields: each added item is judged by what it is (a document timestamp's widget is long-term
    /// data, a new signature's is signing, any other is an annotation); removing a widget or field is never allowed, any other
    /// annotation from DocMDP 3.
    /// </summary>
    private static (int Level, string Description) JudgeList(string what, PdfArray older, PdfArray newer, PdfDocument after)
    {
        HashSet<(int, int)> before = [.. older.OfType<PdfReference>().Select(r => (r.ObjectNumber, r.Generation))];
        HashSet<(int, int)> now = [.. newer.OfType<PdfReference>().Select(r => (r.ObjectNumber, r.Generation))];
        int level = LongTerm;
        foreach (PdfReference added in newer.OfType<PdfReference>().Where(r => !before.Contains((r.ObjectNumber, r.Generation))))
        {
            PdfDictionary? item = added.Resolve() as PdfDictionary;
            level = Math.Max(level, item is null || !IsSigning(item, added, after, out PdfObject value) ? Annotating
                : IsDocumentTimestamp(value) && ShowsNothing(item) ? LongTerm
                : FormFilling);
        }

        foreach (PdfReference removed in older.OfType<PdfReference>().Where(r => !now.Contains((r.ObjectNumber, r.Generation))))
        {
            PdfObject gone = removed.Resolve() ?? PdfNull.Instance;
            level = Math.Max(level, IsWidgetOrField(gone) ? Disallowed : Annotating);
        }

        // Direct items cannot be told apart by reference: any change among them is judged as an annotation's, and a widget
        // gone from among them as a widget removed.
        List<PdfObject> oldDirect = [.. older.Where(i => i is not PdfReference)], newDirect = [.. newer.Where(i => i is not PdfReference)];
        if (oldDirect.Count != newDirect.Count || oldDirect.Zip(newDirect).Any(p => !Same(p.First, p.Second, 0)))
        {
            bool widgetGone = oldDirect.Count(IsWidgetOrField) > newDirect.Count(IsWidgetOrField);
            level = Math.Max(level, widgetGone ? Disallowed : Annotating);
        }

        return (level, $"{what}, a list of annotations or fields, changed.");
    }

    /// <summary>
    /// Whether an item added to a list is a new signature: a signature field or its widget, in the form, whose value is a
    /// signature dictionary. The value comes back in <paramref name="value"/>.
    /// </summary>
    private static bool IsSigning(PdfDictionary item, PdfReference reference, PdfDocument after, out PdfObject value)
    {
        value = PdfNull.Instance;
        if (item.GetName("Subtype")?.Value is not (null or "Widget"))
        {
            return false;
        }

        // Up to the field's root, which the form lists.
        PdfDictionary root = item;
        PdfReference rootReference = reference;
        PdfDictionary? field = item.ContainsKey("FT") ? item : null;
        value = item.Get("V") ?? PdfNull.Instance;
        for (int depth = 0; depth < 64 && root["Parent"] is PdfReference parent && parent.Resolve() is PdfDictionary up; depth++)
        {
            (root, rootReference) = (up, parent);
            field ??= up.ContainsKey("FT") ? up : null;
            value = value is PdfNull ? up.Get("V") ?? PdfNull.Instance : value;
        }

        return field?.GetName("FT")?.Value == "Sig" && IsSignature(value)
            && after.Catalog.Get<PdfDictionary>("AcroForm")?.Get<PdfArray>("Fields") is { } fields && fields.Contains(rootReference);
    }

    private static bool IsWidgetOrField(PdfObject value) => value is PdfDictionary dictionary && (dictionary.GetName("Subtype")?.Value == "Widget" || IsBareField(dictionary));

    /// <summary>A field's entry, its own or the nearest parent's (12.7.4.1); null when none has it.</summary>
    private static PdfObject? Inherited(PdfDictionary field, string key)
    {
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        for (PdfDictionary? node = field; node is not null && seen.Add(node); node = node.Get("Parent") as PdfDictionary)
        {
            if (node.Get(key) is PdfObject value and not PdfNull)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>A field dictionary that is no widget of its own.</summary>
    private static bool IsBareField(PdfDictionary dictionary) =>
        dictionary.GetName("Subtype") is null && (dictionary.ContainsKey("FT") || dictionary.ContainsKey("T") || dictionary.ContainsKey("Kids"));

    /// <summary>The form, held in an object of its own or in the catalog: its fields may be added to, filled or signed.</summary>
    private static (int Level, string Description) JudgeForm(string what, PdfObject oldForm, PdfObject newForm)
    {
        return JudgeKeys(what, "the form", oldForm, newForm, FormKeys, OnlyTimestampFieldsAdded(oldForm, newForm) ? LongTerm : FormFilling);
    }

    private static (int Level, string Description) JudgeCatalog(string what, PdfObject oldValue, PdfObject newValue)
    {
        if (oldValue is not PdfDictionary oldCatalog || newValue is not PdfDictionary newCatalog)
        {
            return (Disallowed, $"{what}, the catalog, was replaced.");
        }

        int level = LongTerm;
        List<string> keys = ChangedKeys(oldCatalog, newCatalog);
        foreach (string key in keys)
        {
            level = Math.Max(level, key switch
            {
                "DSS" or "Extensions" or "Version" => LongTerm,
                "AcroForm" => JudgeForm(what, oldCatalog.Get("AcroForm") ?? PdfNull.Instance, newCatalog.Get("AcroForm") ?? PdfNull.Instance).Level,
                "Metadata" => FormFilling,
                _ => Disallowed,
            });
        }

        return (level, $"{what}, the catalog, changed its {string.Join(", ", keys.Select(k => "/" + k))}.");
    }

    private static (int Level, string Description) JudgeField(string what, PdfObject oldValue, PdfObject newValue, bool hadEntry, Func<int, bool> existed, string signedField, List<PdfFieldLock> locks)
    {
        if (newValue is not PdfDictionary field)
        {
            return (Disallowed, $"{what}, a form field, was replaced by something else.");
        }

        string name = FullName(field);
        if (!hadEntry)
        {
            // A new field: a new signature field (with its widget) is signing, other fields need form filling at least. A new
            // widget of a new field takes the value from it; a widget added to a field that was there before does not.
            PdfObject value = field.Get("V") ?? PdfNull.Instance;
            PdfDictionary node = field;
            for (int depth = 0; depth < 64 && value is PdfNull && node["Parent"] is PdfReference parent && !existed(parent.ObjectNumber) && parent.Resolve() is PdfDictionary up; depth++)
            {
                (node, value) = (up, up.Get("V") ?? PdfNull.Instance);
            }

            bool signature = Inherited(field, "FT") is PdfName { Value: "Sig" } && IsSignature(value);
            int level = signature && IsDocumentTimestamp(value) && ShowsNothing(field) ? LongTerm : FormFilling;
            return (signature ? level : Annotating, $"{what}, the new field '{name}', was added.");
        }

        if (oldValue is not PdfDictionary old)
        {
            return (Disallowed, $"{what}, the field '{name}', was replaced.");
        }

        List<string> keys = ChangedKeys(old, field);
        if (name == signedField || (keys.Contains("V") && Inherited(old, "FT") is PdfName { Value: "Sig" } && Inherited(old, "V") is not null))
        {
            return (Disallowed, $"{what}, the signed field '{name}', was changed after signing.");
        }

        if (keys.Any(k => FillingKeys.Contains(k)) && locks.Any(l => l.Covers(name)))
        {
            return (Disallowed, $"{what}, the field '{name}', is locked by the signature but was filled.");
        }

        // Kids may grow by new widgets; any other key (its name, type, flags, place) is not filling.
        List<string> other = [.. keys.Where(k => !FillingKeys.Contains(k) && !(k == "Kids" && Appended(old["Kids"], field["Kids"])))];
        if (other.Count > 0)
        {
            return (Disallowed, $"{what}, the field '{name}', changed its {string.Join(", ", other.Select(k => "/" + k))}.");
        }

        return (FormFilling, $"{what}, the field '{name}', was filled.");
    }

    /// <summary>A dictionary whose changed keys are all in <paramref name="allowed"/> needs <paramref name="level"/>; any other key is disallowed.</summary>
    private static (int Level, string Description) JudgeKeys(string what, string role, PdfObject oldValue, PdfObject newValue, HashSet<string> allowed, int level)
    {
        if (oldValue is not PdfDictionary old || newValue is not PdfDictionary now)
        {
            return (newValue is PdfDictionary ? level : Disallowed, $"{what}, {role}, was {(oldValue is PdfNull ? "added" : "replaced")}.");
        }

        List<string> keys = ChangedKeys(old, now);
        List<string> other = [.. keys.Where(k => !allowed.Contains(k) || (k == "Fields" && !Appended(old["Fields"], now["Fields"])))];
        return other.Count > 0 ? (Disallowed, $"{what}, {role}, changed its {string.Join(", ", other.Select(k => "/" + k))}.") : (level, $"{what}, {role}, changed its {string.Join(", ", keys.Select(k => "/" + k))}.");
    }

    /// <summary>Whether the form only gained fields that are document timestamps (B-LTA's update), or nothing that matters.</summary>
    private static bool OnlyTimestampFieldsAdded(PdfObject oldForm, PdfObject newForm)
    {
        HashSet<PdfObject> before = [.. Items((oldForm as PdfDictionary)?["Fields"])];
        HashSet<PdfObject> after = [.. Items((newForm as PdfDictionary)?["Fields"])];
        if (!before.IsSubsetOf(after))
        {
            return false;
        }

        List<PdfObject> added = [.. after.Where(f => !before.Contains(f))];
        if (oldForm is PdfDictionary old && newForm is PdfDictionary now && ChangedKeys(old, now).Any(k => k is not ("Fields" or "SigFlags")))
        {
            return false;
        }

        return added.All(f => f.Resolve() is PdfDictionary field && IsDocumentTimestamp(field.Get("V")?.Resolve() ?? PdfNull.Instance) && ShowsNothing(field));
    }

    /// <summary>Whether a field's value is a signature dictionary: one with the byte range it covers and its contents.</summary>
    private static bool IsSignature(PdfObject value)
    {
        return value.Resolve() is PdfDictionary dictionary && dictionary.Get("ByteRange") is PdfArray && dictionary.Get("Contents") is PdfString;
    }

    private static bool IsDocumentTimestamp(PdfObject value)
    {
        return IsSignature(value) && value.Resolve() is PdfDictionary dictionary && (dictionary.GetName("Type")?.Value == "DocTimeStamp" || dictionary.GetName("SubFilter")?.Value == "ETSI.RFC3161");
    }

    /// <summary>
    /// Whether a new timestamp field, with the widgets below it, is only data: it runs no action, and each widget is hidden or
    /// has an empty rectangle, as Egap and others write them. One that shows on a page or can be clicked is judged as any new
    /// signature.
    /// </summary>
    private static bool ShowsNothing(PdfDictionary field)
    {
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        Stack<PdfDictionary> pending = new();
        pending.Push(field);
        while (pending.TryPop(out PdfDictionary? next))
        {
            if (!seen.Add(next))
            {
                continue;
            }

            if (next.ContainsKey("A") || next.ContainsKey("AA"))
            {
                return false;
            }

            bool widget = next.GetName("Subtype") is not null || next.ContainsKey("Rect");
            bool hidden = ((next.GetInt("F") ?? 0) & (long)PdfAnnotationFlags.Hidden) != 0;
            if (widget && !hidden && !(PdfRectangle.FromArray(next.Get<PdfArray>("Rect")) is PdfRectangle box && (box.Width == 0 || box.Height == 0)))
            {
                return false;
            }

            foreach (PdfObject kid in next.Get<PdfArray>("Kids") ?? [])
            {
                if (kid.Resolve() is PdfDictionary below)
                {
                    pending.Push(below);
                }
            }
        }

        return true;
    }

    private static bool IsStructural(PdfObject value)
    {
        return value is PdfStream stream && stream.Dictionary.GetName("Type")?.Value is "XRef" or "ObjStm";
    }

    /// <summary>Whether <paramref name="newer"/> is <paramref name="older"/> with items added at the end.</summary>
    private static bool Appended(PdfObject? older, PdfObject? newer)
    {
        List<PdfObject> a = [.. Items(older)], b = [.. Items(newer)];
        return b.Count >= a.Count && a.Zip(b).All(p => Same(p.First, p.Second, 0));
    }

    private static PdfArray Items(PdfObject? value)
    {
        return value?.Resolve() as PdfArray ?? [];
    }

    private static List<string> ChangedKeys(PdfDictionary a, PdfDictionary b)
    {
        HashSet<string> keys = [.. a.Entries.Select(e => e.Key.Value), .. b.Entries.Select(e => e.Key.Value)];
        return [.. keys.Where(k => !Same(a[k] ?? PdfNull.Instance, b[k] ?? PdfNull.Instance, 0)).Order(StringComparer.Ordinal)];
    }

    private static string FullName(PdfDictionary field)
    {
        List<string> names = [];
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        for (PdfDictionary? node = field; node is not null && seen.Add(node); node = node.Get("Parent")?.Resolve() as PdfDictionary)
        {
            if (node.GetText("T") is { Length: > 0 } name)
            {
                names.Add(name);
            }
        }

        names.Reverse();
        return string.Join('.', names);
    }

    /// <summary>Whether two values are the same as written: references by number, streams by dictionary and data.</summary>
    private static bool Same(PdfObject a, PdfObject b, int depth)
    {
        if (depth > 64)
        {
            return false;
        }

        switch (a, b)
        {
            case (PdfReference x, PdfReference y):
                return x.ObjectNumber == y.ObjectNumber && x.Generation == y.Generation;
            case (PdfDictionary x, PdfDictionary y):
                {
                    HashSet<string> keys = [.. x.Entries.Select(e => e.Key.Value), .. y.Entries.Select(e => e.Key.Value)];
                    return keys.All(k => Same(x[k] ?? PdfNull.Instance, y[k] ?? PdfNull.Instance, depth + 1));
                }

            case (PdfArray x, PdfArray y):
                return x.Count == y.Count && x.Zip(y).All(p => Same(p.First, p.Second, depth + 1));
            case (PdfStream x, PdfStream y):
                {
                    if (!Same(Without(x.Dictionary, "Length"), Without(y.Dictionary, "Length"), depth + 1))
                    {
                        return false;
                    }

                    try
                    {
                        return x.GetDecodedBytes().AsSpan().SequenceEqual(y.GetDecodedBytes());
                    }
                    catch (PdfException)
                    {
                        return false;
                    }
                }

            default:
                return a.GetType() == b.GetType() && a.Equals(b);
        }
    }

    /// <summary>
    /// Whether two revisions read an object the same without decoding anything: equal values, and stream data at the same
    /// place in the file, which the later revision has byte for byte as the earlier one.
    /// </summary>
    private static bool SameStored(PdfObject a, PdfObject b)
    {
        switch (a, b)
        {
            case (PdfReference x, PdfReference y):
                return x.ObjectNumber == y.ObjectNumber && x.Generation == y.Generation;
            case (PdfDictionary x, PdfDictionary y):
                if (x.Count != y.Count)
                {
                    return false;
                }

                foreach ((PdfName key, PdfObject value) in x.Entries)
                {
                    if (y[key.Value] is not { } other || !SameStored(value, other))
                    {
                        return false;
                    }
                }

                return true;
            case (PdfArray x, PdfArray y):
                if (x.Count != y.Count)
                {
                    return false;
                }

                for (int i = 0; i < x.Count; i++)
                {
                    if (!SameStored(x[i], y[i]))
                    {
                        return false;
                    }
                }

                return true;
            case (PdfStream x, PdfStream y):
                return SameStored(x.Dictionary, y.Dictionary) && SameData(x.Data, y.Data);
            default:
                return a.GetType() == b.GetType() && a.Equals(b);
        }
    }

    private static bool SameData(StreamData a, StreamData b)
    {
        return (a, b) switch
        {
            (Security.DecryptedData x, Security.DecryptedData y) => SameData(x.Encrypted, y.Encrypted),
            (Parsing.SourceData x, Parsing.SourceData y) => x.Offset == y.Offset && x.Length == y.Length,
            (BytesData x, BytesData y) => x.Span.SequenceEqual(y.Span),
            _ => false,
        };
    }

    /// <summary>Whether <paramref name="newer"/> holds every entry of <paramref name="older"/> unchanged, dictionaries in it grown the same way.</summary>
    private static bool Grown(PdfDictionary older, PdfDictionary newer, int depth)
    {
        foreach ((PdfName key, PdfObject value) in older.Entries)
        {
            if (newer[key.Value] is not { } now
                || !(Same(value, now, 0) || (depth < 4 && value is PdfDictionary a && now is PdfDictionary b && Grown(a, b, depth + 1))))
            {
                return false;
            }
        }

        return true;
    }

    private static int Generation(Parsing.XrefEntry entry) => entry.Kind == Parsing.XrefEntryKind.InFile ? entry.Generation : 0;

    private static PdfDictionary Without(PdfDictionary dictionary, string key)
    {
        PdfDictionary copy = dictionary.Clone();
        copy.Remove(key);
        return copy;
    }

    /// <summary>
    /// What the catalog and trailer reach in a revision: each indirect object's roles; which are lists of annotations or
    /// fields; and, for what an annotation or field holds in objects of its own, the level changing it needs.
    /// </summary>
    private sealed record Graph(Dictionary<int, Role> Roles, Dictionary<int, int> Owned, HashSet<int> Lists, bool Complete);

    private static Graph Walk(PdfDocument document, string signedField, List<PdfFieldLock> locks, int maxWalked)
    {
        Dictionary<int, Role> roles = [];
        Dictionary<int, int> levels = [];
        HashSet<int> lists = [];
        Queue<(PdfObject Value, Role Role, int Owned)> queue = [];
        Visit(document.Trailer["Root"], Role.Catalog, 0);
        Visit(document.Trailer["Info"], Role.Info, 0);
        int steps = 0;
        while (queue.Count > 0 && steps++ < maxWalked)
        {
            (PdfObject value, Role role, int owned) = queue.Dequeue();
            switch (value)
            {
                case PdfDictionary dictionary:
                    // At an annotation or field itself, each entry says what changing it needs; below, the level passes down.
                    bool owner = owned == 0 && role is Role.Annotation or Role.Widget or Role.Field;
                    (int filling, int other) = owner ? OwnerLevels(dictionary, signedField, locks) : (owned, owned);
                    foreach ((PdfName key, PdfObject child) in dictionary.Entries)
                    {
                        if (ChildRole(role, key.Value, dictionary, child) is not (Role childRole and not Role.None))
                        {
                            continue;
                        }

                        if (child is PdfReference list && key.Value is "Annots" or "Fields" or "Kids")
                        {
                            lists.Add(list.ObjectNumber);
                        }

                        int level = childRole == Role.Signature || (owner && key.Value is "Kids" or "Parent" or "Popup") ? 0
                            : FillingKeys.Contains(key.Value) ? filling
                            : other;
                        Visit(child, childRole, level);
                    }

                    break;
                case PdfArray array:
                    foreach (PdfObject item in array)
                    {
                        Visit(item, ItemRole(role, item), owned);
                    }

                    break;
                case PdfStream stream:
                    queue.Enqueue((stream.Dictionary, role, owned));
                    break;
            }
        }

        return new Graph(roles, levels, lists, queue.Count == 0);

        // Only what can hold other objects waits its turn: numbers and strings have nothing under them.
        void Enqueue(PdfObject value, Role role, int owned)
        {
            if (value is PdfDictionary or PdfArray or PdfStream)
            {
                queue.Enqueue((value, role, owned));
            }
        }

        void Visit(PdfObject? value, Role role, int owned)
        {
            if (value is null)
            {
                return;
            }

            if (value is PdfReference reference)
            {
                int number = reference.ObjectNumber;
                Role had = roles.GetValueOrDefault(number);
                if ((had & role) == role && owned <= levels.GetValueOrDefault(number))
                {
                    return;
                }

                PdfObject resolved;
                try
                {
                    resolved = document.Objects[reference];
                }
                catch (PdfException)
                {
                    return;
                }

                // Outlines, structure elements and actions point at pages and annotations, which keep the roles the page tree
                // gives them, and a signature reference's /Data points back at the catalog.
                if (role is Role.Other or Role.Signature && resolved is PdfDictionary target
                    && (target.GetName("Type")?.Value is "Page" or "Pages" or "Annot" or "Catalog" || (target.ContainsKey("Subtype") && target.ContainsKey("Rect"))))
                {
                    return;
                }

                // Another annotation or field, however it was reached, is judged as itself.
                if (owned != 0 && resolved is PdfDictionary next && IsAnnotationOrField(next))
                {
                    owned = 0;

                    // At no level it may have been visited already, as when an annotation's action names the annotation.
                    if ((had & role) == role && owned <= levels.GetValueOrDefault(number))
                    {
                        return;
                    }
                }

                roles[number] = had | role;
                if (owned > levels.GetValueOrDefault(number))
                {
                    levels[number] = owned;
                }

                Enqueue(resolved, role, owned);
                return;
            }

            Enqueue(value, role, owned);
        }
    }

    private static bool IsAnnotationOrField(PdfDictionary dictionary)
    {
        return (dictionary.ContainsKey("Subtype") && dictionary.ContainsKey("Rect")) || dictionary.ContainsKey("FT")
            || (dictionary.ContainsKey("T") && (dictionary.ContainsKey("Parent") || dictionary.ContainsKey("Kids")));
    }

    /// <summary>
    /// The levels that changing what an annotation or field holds needs: for the keys filling a form changes, and for any
    /// other. An annotation's needs DocMDP 3; a signed field's is never allowed; a field's only filling, unless it is locked.
    /// </summary>
    private static (int Filling, int Other) OwnerLevels(PdfDictionary dictionary, string signedField, List<PdfFieldLock> locks)
    {
        string? subtype = dictionary.GetName("Subtype")?.Value;
        bool field = subtype == "Widget" || (subtype is null && (dictionary.ContainsKey("FT") || dictionary.ContainsKey("T") || dictionary.ContainsKey("Kids")));
        if (!field)
        {
            return (Annotating, Annotating);
        }

        string? type = null;
        bool valued = false;
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        for (PdfDictionary? node = dictionary; node is not null && seen.Add(node); node = node.Get("Parent") as PdfDictionary)
        {
            type ??= node.GetName("FT")?.Value;
            valued |= node.Get("V") is PdfDictionary;
        }

        string name = FullName(dictionary);
        if (name == signedField || (type == "Sig" && valued))
        {
            return (Disallowed, Disallowed);
        }

        return (locks.Any(l => l.Covers(name)) ? Disallowed : FormFilling, Disallowed);
    }

    /// <summary>The role of an array item: the kids of a page tree node and the annotations of a page are told apart by type.</summary>
    private static Role ItemRole(Role role, PdfObject item)
    {
        if (role is Role.Pages)
        {
            return (item.Resolve() as PdfDictionary)?.GetName("Type")?.Value == "Pages" ? Role.Pages : Role.Page;
        }

        if (role is Role.Annotation or Role.Widget or Role.Field)
        {
            PdfDictionary? dictionary = item.Resolve() as PdfDictionary;
            string? subtype = dictionary?.GetName("Subtype")?.Value;
            return subtype == "Widget" ? Role.Widget
                : subtype is not null ? Role.Annotation
                : dictionary?.ContainsKey("FT") == true || dictionary?.ContainsKey("T") == true || dictionary?.ContainsKey("Kids") == true ? Role.Field
                : Role.Annotation;
        }

        return role;
    }

    /// <summary>The role a dictionary entry gives the value it holds; <see cref="Role.None"/> for links back up, which are not followed.</summary>
    private static Role ChildRole(Role role, string key, PdfDictionary owner, PdfObject child)
    {
        if (key is "Parent" && role is not (Role.Widget or Role.Field))
        {
            return Role.None;
        }

        if (key is "P" or "IRT" or "Dest" or "D" && role is Role.Annotation or Role.Widget or Role.Field)
        {
            return Role.None;
        }

        // A signature reference's /Data points back at the catalog it signs.
        if (key is "Data" && role is Role.Signature)
        {
            return Role.None;
        }

        return role switch
        {
            Role.Catalog => key switch
            {
                "Pages" => Role.Pages,
                "AcroForm" => Role.Form,
                "Metadata" => Role.Metadata,
                "DSS" => Role.Dss,
                "Extensions" => Role.Dss,
                "Perms" => Role.Signature,
                _ => Role.Other,
            },
            Role.Pages => key switch
            {
                "Kids" => Role.Pages,
                _ => Role.Resource,
            },
            Role.Page => key switch
            {
                "Contents" => Role.Content,
                "Annots" => Role.Annotation,
                "Metadata" => Role.Metadata,
                _ => Role.Resource,
            },
            Role.Annotation or Role.Widget or Role.Field => key switch
            {
                "AP" => Role.Appearance,
                "Kids" => Role.Field,
                "Parent" => Role.Field,
                "Popup" => Role.Annotation,
                "V" when (owner.GetName("FT")?.Value ?? "") == "Sig" || child.Resolve() is PdfDictionary { } v && v.ContainsKey("ByteRange") => Role.Signature,
                "V" or "RV" or "Lock" or "SV" when role != Role.Annotation => Role.FieldData,
                _ => role == Role.Annotation ? Role.Annotation : Role.Field,
            },
            Role.Form => key switch
            {
                "Fields" => Role.Field,
                "DR" => Role.FormResource,
                _ => Role.Form,
            },
            _ => role,
        };
    }
}
