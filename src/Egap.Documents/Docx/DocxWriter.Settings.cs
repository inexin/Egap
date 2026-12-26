using System.Globalization;
using System.Xml.Linq;

namespace Egap.Documents.Docx;

/// <summary>Settings, theme, document properties and embedded fonts.</summary>
internal sealed partial class DocxWriter
{
    private static readonly string[] SettingsOrder =
    [
        "writeProtection", "view", "zoom", "removePersonalInformation", "removeDateAndTime", "doNotDisplayPageBoundaries", "displayBackgroundShape",
        "printPostScriptOverText", "printFractionalCharacterWidth", "printFormsData", "embedTrueTypeFonts", "embedSystemFonts", "saveSubsetFonts",
        "saveFormsData", "mirrorMargins", "alignBordersAndEdges", "bordersDoNotSurroundHeader", "bordersDoNotSurroundFooter", "gutterAtTop",
        "hideSpellingErrors", "hideGrammaticalErrors", "activeWritingStyle", "proofState", "formsDesign", "attachedTemplate", "linkStyles",
        "stylePaneFormatFilter", "stylePaneSortMethod", "documentType", "mailMerge", "revisionView", "trackRevisions", "doNotTrackMoves",
        "doNotTrackFormatting", "documentProtection", "autoFormatOverride", "styleLockTheme", "styleLockQFSet", "defaultTabStop", "autoHyphenation",
        "consecutiveHyphenLimit", "hyphenationZone", "doNotHyphenateCaps", "showEnvelope", "summaryLength", "clickAndTypeStyle", "defaultTableStyle",
        "evenAndOddHeaders", "bookFoldRevPrinting", "bookFoldPrinting", "bookFoldPrintingSheets", "drawingGridHorizontalSpacing",
        "drawingGridVerticalSpacing", "displayHorizontalDrawingGridEvery", "displayVerticalDrawingGridEvery", "doNotUseMarginsForDrawingGridOrigin",
        "drawingGridHorizontalOrigin", "drawingGridVerticalOrigin", "doNotShadeFormData", "noPunctuationKerning", "characterSpacingControl",
        "printTwoOnOne", "strictFirstAndLastChars", "noLineBreaksAfter", "noLineBreaksBefore", "savePreviewPicture", "doNotValidateAgainstSchema",
        "saveInvalidXml", "ignoreMixedContent", "alwaysShowPlaceholderText", "doNotDemarcateInvalidXml", "saveXmlDataOnly", "useXSLTWhenSaving",
        "saveThroughXslt", "showXMLTags", "alwaysMergeEmptyNamespace", "updateFields", "hdrShapeDefaults", "footnotePr", "endnotePr", "compat",
        "docVars", "rsids", "mathPr", "attachedSchema", "themeFontLang", "clrSchemeMapping", "doNotIncludeSubdocsInStats",
        "doNotAutoCompressPictures", "forceUpgrade", "captions", "readModeInkLockDown", "smartTagType", "schemaLibrary", "shapeDefaults",
        "doNotEmbedSmartTags", "decimalSymbol", "listSeparator",
    ];

    /// <summary>
    /// Settings are patched: the original part keeps everything the model does not map, and only the values the model
    /// changed are set, in schema order. A new document gets Word 2013's defaults.
    /// </summary>
    private void WriteSettings()
    {
        OpcPart? original = OriginalPart(OpcRelationshipTypes.Settings);
        XElement root = original?.LoadXml().Root ?? NewSettings();
        if (original is null)
        {
            // A new part names the separator notes only when the notes part that holds them is written: Word refuses a file
            // whose settings point at notes it does not have.
            foreach ((NoteKind kind, string noteName) in (ReadOnlySpan<(NoteKind, string)>)[(NoteKind.Footnote, "footnote"), (NoteKind.Endnote, "endnote")])
            {
                if (!noteIds.Keys.Any(n => n.Kind == kind) && root.Element(Ns.W + noteName + "Pr") is { } properties)
                {
                    properties.Elements(Ns.W + noteName).Remove();
                    if (!properties.HasElements)
                    {
                        properties.Remove();
                    }
                }
            }
        }

        DocumentSettings settings = document.Settings;
        DocumentSettings? read = null;
        DocumentProtection? readProtection = null;
        if (original is not null || data is not null)
        {
            // What the reader found (a file without settings reads as the defaults), so only changes are written.
            Document scratch = new(blank: true);
            read = scratch.Settings;
            if (original is not null)
            {
                ReadSettingsInto(root, read);
                DocxProtection.Read(root, scratch.Protection);
            }

            readProtection = scratch.Protection;
        }

        bool changed = data is null;
        if (read is null || read.DefaultTabStop != settings.DefaultTabStop)
        {
            Set(root, DocxPropertyWriter.Val("defaultTabStop", DocxUnits.Twips(settings.DefaultTabStop)));
            changed = true;
        }

        if (read is null ? settings.EvenAndOddHeaders : read.EvenAndOddHeaders != settings.EvenAndOddHeaders)
        {
            SetFlag(root, "evenAndOddHeaders", settings.EvenAndOddHeaders);
            changed = true;
        }

        if (read is null ? settings.TrackRevisions : read.TrackRevisions != settings.TrackRevisions)
        {
            SetFlag(root, "trackRevisions", settings.TrackRevisions);
            changed = true;
        }

        if (read is null ? settings.MarkupVisibility != MarkupVisibility.All : read.MarkupVisibility != settings.MarkupVisibility)
        {
            root.Element(Ns.W + "revisionView")?.Remove();
            if (DocxRevisionView.Write(settings.MarkupVisibility) is { } view)
            {
                Set(root, view);
            }

            changed = true;
        }

        // Word writes this flag beside every page colour it saves.
        if (document.PageColor is not null && root.Element(Ns.W + "displayBackgroundShape") is null)
        {
            SetFlag(root, "displayBackgroundShape", true);
            changed = true;
        }

        if (read is null ? settings.MirrorMargins : read.MirrorMargins != settings.MirrorMargins)
        {
            SetFlag(root, "mirrorMargins", settings.MirrorMargins);
            changed = true;
        }

        if (read is null ? settings.GutterAtTop : read.GutterAtTop != settings.GutterAtTop)
        {
            SetFlag(root, "gutterAtTop", settings.GutterAtTop);
            changed = true;
        }

        if (read is null ? settings.AutoHyphenation : read.AutoHyphenation != settings.AutoHyphenation)
        {
            SetFlag(root, "autoHyphenation", settings.AutoHyphenation);
            changed = true;
        }

        if (read is null ? settings.ConsecutiveHyphenLimit != 0 : read.ConsecutiveHyphenLimit != settings.ConsecutiveHyphenLimit)
        {
            SetOrRemove(root, "consecutiveHyphenLimit", DocxHyphenation.Limit(settings.ConsecutiveHyphenLimit));
            changed = true;
        }

        if (read is null ? settings.HyphenationZone != DocxHyphenation.DefaultZone : read.HyphenationZone != settings.HyphenationZone)
        {
            SetOrRemove(root, "hyphenationZone", DocxHyphenation.Zone(settings.HyphenationZone));
            changed = true;
        }

        if (read is null ? !settings.HyphenateCapitals : read.HyphenateCapitals != settings.HyphenateCapitals)
        {
            SetFlag(root, "doNotHyphenateCaps", !settings.HyphenateCapitals);
            changed = true;
        }

        if (read is null ? settings.PunctuationCompression != PunctuationCompression.None : read.PunctuationCompression != settings.PunctuationCompression)
        {
            Set(root, DocxHyphenation.Compression(settings.PunctuationCompression));
            changed = true;
        }

        if (read is null ? settings.StrictFirstAndLastCharacters : read.StrictFirstAndLastCharacters != settings.StrictFirstAndLastCharacters)
        {
            SetFlag(root, "strictFirstAndLastChars", settings.StrictFirstAndLastCharacters);
            changed = true;
        }

        if (read is null ? settings.NoLineBreaksBefore is not null || settings.NoLineBreaksAfter is not null
            : read.NoLineBreaksBefore != settings.NoLineBreaksBefore || read.NoLineBreaksAfter != settings.NoLineBreaksAfter || read.NoLineBreaksLanguage != settings.NoLineBreaksLanguage)
        {
            SetOrRemove(root, "noLineBreaksAfter", DocxHyphenation.Kinsoku("noLineBreaksAfter", settings.NoLineBreaksAfter, settings.NoLineBreaksLanguage));
            SetOrRemove(root, "noLineBreaksBefore", DocxHyphenation.Kinsoku("noLineBreaksBefore", settings.NoLineBreaksBefore, settings.NoLineBreaksLanguage));
            changed = true;
        }

        if (read is null || read.FootnoteNumberStyle != settings.FootnoteNumberStyle || read.FootnoteStartAt != settings.FootnoteStartAt)
        {
            changed |= SetNoteProperties(root, "footnotePr", settings.FootnoteNumberStyle, settings.FootnoteStartAt, NumberStyle.Decimal);
        }

        if (read is null || read.EndnoteNumberStyle != settings.EndnoteNumberStyle || read.EndnoteStartAt != settings.EndnoteStartAt)
        {
            changed |= SetNoteProperties(root, "endnotePr", settings.EndnoteNumberStyle, settings.EndnoteStartAt, NumberStyle.LowerRoman);
        }

        if (read is null || read.CompatibilityMode != settings.CompatibilityMode)
        {
            XElement compat = root.Element(Ns.W + "compat") ?? Set(root, new XElement(Ns.W + "compat"));
            XElement? mode = compat.Elements(Ns.W + "compatSetting").FirstOrDefault(s => s.W("name") == "compatibilityMode");
            if (settings.CompatibilityMode == 0)
            {
                mode?.Remove();
            }
            else
            {
                if (mode is null)
                {
                    mode = DocxCompatibility.NewSetting("compatibilityMode");
                    compat.Add(mode);
                }

                mode.SetAttributeValue(Ns.W + "val", settings.CompatibilityMode);
            }

            changed = true;
        }

        if (readProtection is null ? document.Protection.Kind != ProtectionKind.None || document.Protection.IsEnforced || document.Protection.HasPassword
            : !readProtection.SameAs(document.Protection))
        {
            XElement? existing = root.Element(Ns.W + "documentProtection");
            if (DocxProtection.Element(document.Protection, existing) is { } protection)
            {
                Set(root, protection);
            }
            else
            {
                existing?.Remove();
            }

            changed = true;
        }

        // Variables are written when they differ from the part's, so an untouched w:docVars stays as Word wrote it.
        if (!document.Variables.SameAs(original is null ? [] : ReadVariables(root)))
        {
            SetOrRemove(root, "docVars", document.Variables.Count == 0 ? null
                : new XElement(Ns.W + "docVars", document.Variables.Select(v => new XElement(Ns.W + "docVar", new XAttribute(Ns.W + "name", v.Key), new XAttribute(Ns.W + "val", v.Value)))));
            changed = true;
        }

        // A new settings part gets every flag the model sets, and Word's other options the model holds.
        changed |= DocxCompatibility.Write(root, settings.WordCompatibility, original is null ? null : read?.WordCompatibility, () => Set(root, new XElement(Ns.W + "compat")));
        if (!changed)
        {
            if (original is not null)
            {
                writtenParts.Add(original.Name);
            }

            return;
        }

        string name = PartFor(OpcRelationshipTypes.Settings, original?.Name ?? "/word/settings.xml");
        package.AddXmlPart(name, WordType + "settings+xml", Xml(root));
        writtenParts.Add(name);
    }

    /// <summary>The document variables in settings' <c>w:docVars</c> (ECMA-376 Part 1 17.15.1.31), in file order.</summary>
    internal static List<(string Name, string Value)> ReadVariables(XElement root)
    {
        List<(string, string)> variables = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (XElement variable in root.Element(Ns.W + "docVars")?.Elements(Ns.W + "docVar") ?? [])
        {
            if (variable.W("name") is { Length: > 0 } name && variable.W("val") is { } value && seen.Add(name))
            {
                variables.Add((name, value));
            }
        }

        return variables;
    }

    private static void ReadSettingsInto(XElement root, DocumentSettings settings)
    {
        if (DocxUnits.Points(root.Element(Ns.W + "defaultTabStop").Val()) is double tab && tab > 0)
        {
            settings.DefaultTabStop = tab;
        }

        settings.EvenAndOddHeaders = root.Element(Ns.W + "evenAndOddHeaders") is { } evenOdd && DocxUnits.OnOff(evenOdd);
        settings.TrackRevisions = root.Element(Ns.W + "trackRevisions") is { } track && DocxUnits.OnOff(track);
        settings.MirrorMargins = root.Element(Ns.W + "mirrorMargins") is { } mirror && DocxUnits.OnOff(mirror);
        settings.MarkupVisibility = DocxRevisionView.Read(root);
        settings.GutterAtTop = root.Element(Ns.W + "gutterAtTop") is { } gutterAtTop && DocxUnits.OnOff(gutterAtTop);
        DocxHyphenation.Read(root, settings);
        if (root.Element(Ns.W + "footnotePr") is { } footnotePr)
        {
            if (footnotePr.Element(Ns.W + "numFmt").Val() is { } format)
            {
                settings.FootnoteNumberStyle = DocxProperties.NumberFormat(format);
            }

            if (DocxUnits.Int(footnotePr.Element(Ns.W + "numStart").Val()) is int start && start >= 1)
            {
                settings.FootnoteStartAt = start;
            }
        }

        if (root.Element(Ns.W + "endnotePr") is { } endnotePr)
        {
            if (endnotePr.Element(Ns.W + "numFmt").Val() is { } format)
            {
                settings.EndnoteNumberStyle = DocxProperties.NumberFormat(format);
            }

            if (DocxUnits.Int(endnotePr.Element(Ns.W + "numStart").Val()) is int start && start >= 1)
            {
                settings.EndnoteStartAt = start;
            }
        }

        DocxCompatibility.Read(root, settings);
    }

    private static bool SetNoteProperties(XElement root, string name, NumberStyle style, int start, NumberStyle defaultStyle)
    {
        XElement? properties = root.Element(Ns.W + name);
        if (properties is null && style == defaultStyle && start == 1)
        {
            return false;
        }

        properties ??= Set(root, new XElement(Ns.W + name));
        XElement? read = properties.Element(Ns.W + "numFmt");
        read?.Remove();
        properties.Element(Ns.W + "numStart")?.Remove();
        List<XElement> notes = [.. properties.Elements(Ns.W + "footnote").Concat(properties.Elements(Ns.W + "endnote"))];
        foreach (XElement note in notes)
        {
            note.Remove();
        }

        // CT_FtnDocProps: pos, numFmt, numStart, numRestart, then the separator notes.
        XElement? position = properties.Element(Ns.W + "pos");
        XElement format = read is not null && DocxProperties.NumberFormat(read.Val()) == style
            ? read
            : DocxPropertyWriter.Val("numFmt", DocxPropertyWriter.NumberFormatName(style));
        if (position is not null)
        {
            position.AddAfterSelf(format);
        }
        else
        {
            properties.AddFirst(format);
        }

        if (start != 1)
        {
            format.AddAfterSelf(DocxPropertyWriter.Val("numStart", start.ToString(CultureInfo.InvariantCulture)));
        }

        properties.Add(notes);
        return true;
    }

    /// <summary>Puts <paramref name="element"/> into settings in schema order, replacing one of the same name.</summary>
    private static XElement Set(XElement root, XElement element)
    {
        if (root.Element(element.Name) is { } existing)
        {
            existing.ReplaceWith(element);
            return element;
        }

        int rank = Array.IndexOf(SettingsOrder, element.Name.LocalName);
        XElement? after = root.Elements().LastOrDefault(e => e.Name.Namespace == Ns.W && Array.IndexOf(SettingsOrder, e.Name.LocalName) is int r && r >= 0 && r < rank);
        if (after is not null)
        {
            after.AddAfterSelf(element);
        }
        else
        {
            root.AddFirst(element);
        }

        return element;
    }

    private static void SetOrRemove(XElement root, string name, XElement? element)
    {
        if (element is not null)
        {
            Set(root, element);
        }
        else
        {
            root.Element(Ns.W + name)?.Remove();
        }
    }

    private static void SetFlag(XElement root, string name, bool on)
    {
        if (on)
        {
            Set(root, new XElement(Ns.W + name));
        }
        else
        {
            root.Element(Ns.W + name)?.Remove();
        }
    }

    private static XElement NewSettings()
    {
        return new XElement(
            Ns.W + "settings",
            new XAttribute(XNamespace.Xmlns + "w", Ns.W.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "m", Ns.M.NamespaceName),
            new XElement(Ns.W + "zoom", new XAttribute(Ns.W + "percent", 100)),
            DocxPropertyWriter.Val("defaultTabStop", "720"),
            DocxPropertyWriter.Val("characterSpacingControl", "doNotCompress"),
            new XElement(Ns.W + "footnotePr", new XElement(Ns.W + "footnote", new XAttribute(Ns.W + "id", -1)), new XElement(Ns.W + "footnote", new XAttribute(Ns.W + "id", 0))),
            new XElement(Ns.W + "endnotePr", new XElement(Ns.W + "endnote", new XAttribute(Ns.W + "id", -1)), new XElement(Ns.W + "endnote", new XAttribute(Ns.W + "id", 0))),
            new XElement(Ns.W + "compat", new XElement(Ns.W + "compatSetting", new XAttribute(Ns.W + "name", "compatibilityMode"), new XAttribute(Ns.W + "uri", "http://schemas.microsoft.com/office/word"), new XAttribute(Ns.W + "val", 15))),
            DocxPropertyWriter.Val("decimalSymbol", "."),
            DocxPropertyWriter.Val("listSeparator", ","));
    }

    private void WriteTheme()
    {
        OpcPart? original = OriginalPart(OpcRelationshipTypes.Theme);
        if (KeepAbsent(original))
        {
            return;
        }

        if (original is not null && FormattingUnchanged)
        {
            writtenParts.Add(original.Name);
            return;
        }

        XElement root = original?.LoadXml().Root ?? XElement.Parse(DefaultTheme);
        Theme theme = document.Theme;
        root.SetAttributeValue("name", theme.Name);
        XElement? elements = root.Element(Ns.A + "themeElements");
        if (elements?.Element(Ns.A + "clrScheme") is { } scheme)
        {
            foreach ((string slot, ThemeColor color) in (ReadOnlySpan<(string, ThemeColor)>)
            [
                ("dk1", ThemeColor.Dark1), ("lt1", ThemeColor.Light1), ("dk2", ThemeColor.Dark2), ("lt2", ThemeColor.Light2),
                ("accent1", ThemeColor.Accent1), ("accent2", ThemeColor.Accent2), ("accent3", ThemeColor.Accent3),
                ("accent4", ThemeColor.Accent4), ("accent5", ThemeColor.Accent5), ("accent6", ThemeColor.Accent6),
                ("hlink", ThemeColor.Hyperlink), ("folHlink", ThemeColor.FollowedHyperlink),
            ])
            {
                if (scheme.Element(Ns.A + slot) is not { } entry)
                {
                    continue;
                }

                string hex = DocxPropertyWriter.Hex(theme.Colors[color]);
                XElement? value = entry.Elements().FirstOrDefault();
                if (value?.Name == Ns.A + "sysClr")
                {
                    if (!string.Equals((string?)value.Attribute("lastClr"), hex, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.ReplaceNodes(new XElement(Ns.A + "srgbClr", new XAttribute("val", hex)));
                    }
                }
                else if (!string.Equals((string?)value?.Attribute("val"), hex, StringComparison.OrdinalIgnoreCase))
                {
                    entry.ReplaceNodes(new XElement(Ns.A + "srgbClr", new XAttribute("val", hex)));
                }
            }
        }

        if (elements?.Element(Ns.A + "fontScheme") is { } fonts)
        {
            SetTypeface(fonts.Element(Ns.A + "majorFont"), "latin", theme.MajorLatinFont);
            SetTypeface(fonts.Element(Ns.A + "minorFont"), "latin", theme.MinorLatinFont);
            SetTypeface(fonts.Element(Ns.A + "majorFont"), "ea", theme.MajorEastAsiaFont);
            SetTypeface(fonts.Element(Ns.A + "minorFont"), "ea", theme.MinorEastAsiaFont);
            SetTypeface(fonts.Element(Ns.A + "majorFont"), "cs", theme.MajorComplexScriptFont);
            SetTypeface(fonts.Element(Ns.A + "minorFont"), "cs", theme.MinorComplexScriptFont);
        }

        string name = PartFor(OpcRelationshipTypes.Theme, original?.Name ?? "/word/theme/theme1.xml");
        package.AddXmlPart(name, "application/vnd.openxmlformats-officedocument.theme+xml", Xml(root));
        writtenParts.Add(name);

        static void SetTypeface(XElement? font, string script, string typeface)
        {
            if (font?.Element(Ns.A + script) is { } element)
            {
                element.SetAttributeValue("typeface", typeface);
            }
        }
    }

    private void WriteProperties()
    {
        DocumentProperties properties = document.Properties;
        OpcPart? core = data?.Package.GetRelatedPart(data.Package.Relationships, OpcRelationshipTypes.CoreProperties);
        XElement root = core?.LoadXml().Root ?? new XElement(
            Ns.Cp + "coreProperties",
            new XAttribute(XNamespace.Xmlns + "cp", Ns.Cp.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dc", Ns.Dc.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dcterms", Ns.DcTerms.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dcmitype", "http://purl.org/dc/dcmitype/"),
            new XAttribute(XNamespace.Xmlns + "xsi", Ns.Xsi.NamespaceName));
        bool changed = core is null && data is null;
        changed |= SetText(root, Ns.Dc + "title", properties.Title);
        changed |= SetText(root, Ns.Dc + "subject", properties.Subject);
        changed |= SetText(root, Ns.Dc + "creator", properties.Author);
        changed |= SetText(root, Ns.Cp + "keywords", properties.Keywords);
        changed |= SetText(root, Ns.Dc + "description", properties.Comments);
        changed |= SetText(root, Ns.Cp + "lastModifiedBy", properties.LastSavedBy);
        changed |= SetDate(root, Ns.Cp + "lastPrinted", properties.Printed);
        changed |= SetDate(root, Ns.DcTerms + "created", properties.Created);
        changed |= SetDate(root, Ns.DcTerms + "modified", properties.Saved);
        changed |= SetText(root, Ns.Cp + "category", properties.Category);
        if (changed)
        {
            string name = core?.Name ?? "/docProps/core.xml";
            if (core is null)
            {
                package.AddRelationship("/", package.NextRelationshipId("/"), OpcRelationshipTypes.CoreProperties, name[1..]);
            }

            package.AddXmlPart(name, "application/vnd.openxmlformats-package.core-properties+xml", Xml(root));
            writtenParts.Add(name);
        }

        WriteCustomProperties();
    }

    private static bool SetText(XElement root, XName name, string? value)
    {
        XElement? element = root.Element(name);
        string? current = element is null || element.Value.Length == 0 ? null : element.Value;
        if (current == value)
        {
            return false;
        }

        if (value is null)
        {
            element?.Remove();
        }
        else if (element is not null)
        {
            element.Value = value;
        }
        else
        {
            root.Add(new XElement(name, value));
        }

        return true;
    }

    private static bool SetDate(XElement root, XName name, DateTimeOffset? value)
    {
        XElement? element = root.Element(name);
        DateTimeOffset? current = element is not null && DateTimeOffset.TryParse(element.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed) ? parsed : null;
        if (current == value)
        {
            return false;
        }

        element?.Remove();
        if (value is { } date)
        {
            XElement e = new(name, date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            if (name.Namespace == Ns.DcTerms)
            {
                e.Add(new XAttribute(Ns.Xsi + "type", "dcterms:W3CDTF"));
            }

            root.Add(e);
        }

        return true;
    }

    private void WriteCustomProperties()
    {
        DocumentProperties properties = document.Properties;
        OpcPart? custom = data?.Package.GetRelatedPart(data.Package.Relationships, OpcRelationshipTypes.CustomProperties);
        XElement? originalRoot = custom?.LoadXml().Root;
        Dictionary<string, string> current = new(StringComparer.Ordinal);
        foreach (string name in properties.CustomNames)
        {
            current[name] = properties.GetCustom(name)!;
        }

        Dictionary<string, string> read = new(StringComparer.Ordinal);
        foreach (XElement property in originalRoot?.Elements() ?? [])
        {
            if ((string?)property.Attribute("name") is { Length: > 0 } name && property.Elements().FirstOrDefault() is { } value)
            {
                read.TryAdd(name, value.Value);
            }
        }

        if (current.Count == read.Count && current.All(c => read.TryGetValue(c.Key, out string? v) && v == c.Value))
        {
            return;
        }

        XNamespace ns = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
        XNamespace vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
        XElement root = originalRoot is not null ? new XElement(originalRoot.Name, originalRoot.Attributes())
            : new XElement(ns + "Properties", new XAttribute(XNamespace.Xmlns + "vt", vt.NamespaceName));
        int pid = 2;
        foreach ((string name, string value) in current)
        {
            XElement? kept = originalRoot?.Elements().FirstOrDefault(p => (string?)p.Attribute("name") == name);
            if (kept is not null && read.GetValueOrDefault(name) == value)
            {
                root.Add(new XElement(kept));
            }
            else
            {
                root.Add(new XElement(root.Name.Namespace + "property", new XAttribute("fmtid", "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}"), new XAttribute("pid", pid), new XAttribute("name", name),
                    new XElement(vt + "lpwstr", value)));
            }

            pid++;
        }

        // pids must be unique and start at 2.
        int next = 2;
        foreach (XElement property in root.Elements())
        {
            property.SetAttributeValue("pid", next++);
        }

        string partName = custom?.Name ?? "/docProps/custom.xml";
        if (custom is null)
        {
            package.AddRelationship("/", package.NextRelationshipId("/"), OpcRelationshipTypes.CustomProperties, partName[1..]);
        }

        package.AddXmlPart(partName, "application/vnd.openxmlformats-officedocument.custom-properties+xml", Xml(root));
        writtenParts.Add(partName);
    }

    /// <summary>
    /// Embedded fonts go into a font table, obfuscated as ECMA-376 Part 1 section 17.8.1 says. A font table that was read is
    /// kept, and only the faces added or removed since change in it.
    /// </summary>
    private void WriteFonts()
    {
        OpcPart? original = OriginalPart(OpcRelationshipTypes.FontTable);
        EmbeddedFont[] read = original is null ? [] : data!.EmbeddedFonts;
        if (original is null ? document.EmbeddedFonts.Count == 0 : read.SequenceEqual(document.EmbeddedFonts))
        {
            return;
        }

        string name = PartFor(OpcRelationshipTypes.FontTable, "/word/fontTable.xml");
        XElement root = original?.LoadXml().Root
            ?? new XElement(Ns.W + "fonts", new XAttribute(XNamespace.Xmlns + "w", Ns.W.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", Ns.R.NamespaceName));
        Dictionary<string, XElement> fonts = new(StringComparer.Ordinal);
        foreach (XElement font in root.Elements(Ns.W + "font"))
        {
            fonts.TryAdd(font.W("name") ?? "", font);
        }

        HashSet<EmbeddedFont> present = new(document.EmbeddedFonts, ReferenceEqualityComparer.Instance);
        HashSet<EmbeddedFont> before = new(read, ReferenceEqualityComparer.Instance);
        RemoveFonts(name, fonts, read.Where(f => !present.Contains(f)));

        // Faces with the same data, as fonts that named one part were read, share a part and its key.
        Dictionary<ReadOnlyMemory<byte>, (string Id, string Key)> written = [];
        foreach (EmbeddedFont face in document.EmbeddedFonts.Where(f => !before.Contains(f)))
        {
            if (!fonts.TryGetValue(face.Family, out XElement? font))
            {
                font = new XElement(Ns.W + "font", new XAttribute(Ns.W + "name", face.Family));
                fonts.Add(face.Family, font);
                root.Add(font);
            }

            int rank = FaceRank(face);
            XName element = Ns.W + FaceElements[rank];
            if (font.Element(element) is { } taken)
            {
                if (read.Any(f => present.Contains(f) && f.Family == face.Family && FaceRank(f) == rank) || taken.Annotation<EmbeddedFont>() is not null)
                {
                    warnings.Add(ConversionWarningKind.FormattingDropped, "A family embeds one font for each face; a second one was left out.");
                    continue;
                }

                taken.Remove();
            }

            if (!written.TryGetValue(face.Data, out (string Id, string Key) part))
            {
                part.Key = Guid.NewGuid().ToString("B").ToUpperInvariant();
                byte[] bytes = face.Data.ToArray();
                DocxReader.Deobfuscate(bytes, part.Key);
                string partName = UniquePartName("/word/fonts/font", ".odttf");
                package.AddPart(partName, "application/vnd.openxmlformats-officedocument.obfuscatedFont", bytes);
                writtenParts.Add(partName);
                part.Id = package.NextRelationshipId(name);
                package.AddRelationship(name, part.Id, OpcRelationshipTypes.Font, RelationshipTarget(name, partName));
                written[face.Data] = part;
            }

            XElement embed = new(element, new XAttribute(Ns.R + "id", part.Id), new XAttribute(Ns.W + "fontKey", part.Key));
            embed.AddAnnotation(face);

            // CT_Font is a sequence (17.8.3.10): the face goes before those that follow it.
            if (font.Elements().FirstOrDefault(e => e.Name.Namespace == Ns.W && Array.IndexOf(FaceElements, e.Name.LocalName) > rank) is { } later)
            {
                later.AddBeforeSelf(embed);
            }
            else
            {
                font.Add(embed);
            }
        }

        package.AddXmlPart(name, original?.ContentType ?? WordType + "fontTable+xml", Xml(root));
        writtenParts.Add(name);
    }

    private static readonly string[] FaceElements = ["embedRegular", "embedBold", "embedItalic", "embedBoldItalic"];

    private static int FaceRank(EmbeddedFont face) => (face.Bold ? 1 : 0) + (face.Italic ? 2 : 0);

    /// <summary>Takes removed faces out of a font table that was read, with the parts only they used.</summary>
    private void RemoveFonts(string name, Dictionary<string, XElement> fonts, IEnumerable<EmbeddedFont> removed)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (EmbeddedFont face in removed)
        {
            if (fonts.GetValueOrDefault(face.Family)?.Element(Ns.W + FaceElements[FaceRank(face)]) is { } embed)
            {
                if ((string?)embed.Attribute(Ns.R + "id") is { } id)
                {
                    ids.Add(id);
                }

                embed.Remove();
            }
        }

        if (ids.Count == 0)
        {
            return;
        }

        foreach (XElement font in fonts.Values)
        {
            foreach (XElement element in font.Elements())
            {
                ids.Remove((string?)element.Attribute(Ns.R + "id") ?? "");
            }
        }

        foreach (OpcRelationship relationship in package.RelationshipsOf(name))
        {
            if (ids.Contains(relationship.Id))
            {
                Note(name, relationship);
            }
        }

        package.RemoveRelationships(name, r => ids.Contains(r.Id));
    }

    private const string DefaultTheme = """
        <a:theme xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" name="Office Theme"><a:themeElements>
        <a:clrScheme name="Office"><a:dk1><a:sysClr val="windowText" lastClr="000000"/></a:dk1><a:lt1><a:sysClr val="window" lastClr="FFFFFF"/></a:lt1><a:dk2><a:srgbClr val="44546A"/></a:dk2><a:lt2><a:srgbClr val="E7E6E6"/></a:lt2><a:accent1><a:srgbClr val="4472C4"/></a:accent1><a:accent2><a:srgbClr val="ED7D31"/></a:accent2><a:accent3><a:srgbClr val="A5A5A5"/></a:accent3><a:accent4><a:srgbClr val="FFC000"/></a:accent4><a:accent5><a:srgbClr val="5B9BD5"/></a:accent5><a:accent6><a:srgbClr val="70AD47"/></a:accent6><a:hlink><a:srgbClr val="0563C1"/></a:hlink><a:folHlink><a:srgbClr val="954F72"/></a:folHlink></a:clrScheme>
        <a:fontScheme name="Office"><a:majorFont><a:latin typeface="Calibri Light"/><a:ea typeface=""/><a:cs typeface=""/></a:majorFont><a:minorFont><a:latin typeface="Calibri"/><a:ea typeface=""/><a:cs typeface=""/></a:minorFont></a:fontScheme>
        <a:fmtScheme name="Office"><a:fillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:fillStyleLst>
        <a:lnStyleLst><a:ln w="6350"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="12700"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln><a:ln w="19050"><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:ln></a:lnStyleLst>
        <a:effectStyleLst><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle><a:effectStyle><a:effectLst/></a:effectStyle></a:effectStyleLst>
        <a:bgFillStyleLst><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill><a:solidFill><a:schemeClr val="phClr"/></a:solidFill></a:bgFillStyleLst></a:fmtScheme>
        </a:themeElements></a:theme>
        """;
}
