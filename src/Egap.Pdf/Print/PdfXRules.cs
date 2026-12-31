using System.Globalization;

using Egami.Colors;

using Egap.Pdf.PdfA;

namespace Egap.Pdf.Print;

/// <summary>
/// The PDF/X rules Egap enforces (Phase 8 design Q9, Build Plan tasks 15 to 19), a second standard on Phase 5's rule
/// engine: run in checking mode, which changes nothing and says which issues conversion could fix, or fixing mode, which
/// puts each fixable issue right as it is found. The rules come from ISO 15930-4, -6, -7, -8 and -9 as Egap reads them:
/// output intent, trim and bleed boxes, identification and metadata, trapping, embedded fonts, colour spaces against the
/// output intent, transparency for PDF/X-1a and X-3, encryption, external content, transfer functions and halftones,
/// annotations in the print area, actions and optional content. No open validator exists to judge them: Acrobat Preflight
/// or PackzView is the full judge.
/// </summary>
internal sealed class PdfXRules
{
    private readonly PdfDocument document;
    private readonly PdfXConformance conformance;
    private readonly PdfXConvertOptions options;
    private readonly bool fixing;

    /// <summary>The resource dictionaries of the file, as the font rules found them.</summary>
    private List<PdfDictionary> walked = [];

    /// <summary>The content streams found with them.</summary>
    private List<PdfStream>? drawn;
    private const long MaxRewalked = 1_000_000;

    private ActionChains? chains;
    private long rewalked;
    private readonly List<PdfAIssue> issues = [];

    private bool groupsRemoved;

    /// <summary>The actions reported already, so a dictionary reached twice is reported once.</summary>
    private readonly HashSet<(PdfDictionary Holder, string Key)> reported = [];

    /// <summary>Where what colour conversion could not do is noted, when the caller wants it.</summary>
    private List<PdfWarning>? conversionWarnings;

    private PdfXRules(PdfDocument document, PdfXConformance conformance, PdfXConvertOptions options, bool fixing)
    {
        this.document = document;
        this.conformance = conformance;
        this.options = options;
        this.fixing = fixing;
    }

    /// <summary>Runs every rule; in fixing mode puts right what it can.</summary>
    public static List<PdfAIssue> Run(PdfDocument document, PdfXConformance conformance, PdfXConvertOptions options, bool fixing, CancellationToken cancellationToken,
        List<PdfWarning>? conversionWarnings = null)
    {
        PdfXRules rules = new(document, conformance, options, fixing) { conversionWarnings = conversionWarnings };
        rules.RunAll(cancellationToken);
        return rules.issues;
    }

    /// <summary>The version string the file identifies itself with: <c>PDF/X-1a:2003</c>, <c>PDF/X-4</c> and so on.</summary>
    public static string VersionName(PdfXConformance conformance) => conformance switch
    {
        PdfXConformance.PdfX1a => "PDF/X-1a:2003",
        PdfXConformance.PdfX3 => "PDF/X-3:2003",
        PdfXConformance.PdfX4 => "PDF/X-4",
        PdfXConformance.PdfX4p => "PDF/X-4p",
        PdfXConformance.PdfX5g => "PDF/X-5g",
        PdfXConformance.PdfX5pg => "PDF/X-5pg",
        PdfXConformance.PdfX5n => "PDF/X-5n",
        PdfXConformance.PdfX6 => "PDF/X-6",
        PdfXConformance.PdfX6p => "PDF/X-6p",
        PdfXConformance.PdfX6n => "PDF/X-6n",
        _ => "plain PDF",
    };

    /// <summary>The PDF version a conformance is written as: 1.4 for X-1a and X-3, 2.0 for X-6, 1.6 otherwise.</summary>
    public static string Version(PdfXConformance conformance) => conformance switch
    {
        PdfXConformance.PdfX1a or PdfXConformance.PdfX3 => "1.4",
        PdfXConformance.PdfX6 or PdfXConformance.PdfX6p or PdfXConformance.PdfX6n => "2.0",
        _ => "1.6",
    };

    /// <summary>The standard's part, for report headings: <c>ISO 15930-7</c>.</summary>
    public static string Standard(PdfXConformance conformance) => conformance switch
    {
        PdfXConformance.PdfX1a => "ISO 15930-4",
        PdfXConformance.PdfX3 => "ISO 15930-6",
        PdfXConformance.PdfX4 or PdfXConformance.PdfX4p => "ISO 15930-7",
        PdfXConformance.PdfX5g or PdfXConformance.PdfX5pg or PdfXConformance.PdfX5n => "ISO 15930-8",
        _ => "ISO 15930-9",
    };

    private bool OldStyle => conformance is PdfXConformance.PdfX1a or PdfXConformance.PdfX3;

    private bool ProfileByReference => conformance is PdfXConformance.PdfX4p or PdfXConformance.PdfX5pg or PdfXConformance.PdfX6p;

    private bool NColor => conformance is PdfXConformance.PdfX5n or PdfXConformance.PdfX6n;

    private bool ExternalAllowed => conformance is PdfXConformance.PdfX5g or PdfXConformance.PdfX5pg;

    private bool PdfTwo => conformance is PdfXConformance.PdfX6 or PdfXConformance.PdfX6p or PdfXConformance.PdfX6n;

    private void Issue(string rule, string description, Action? fix = null, int? page = null)
    {
        bool fixable = fix is not null;
        if (fixable && fixing)
        {
            fix!();
        }

        issues.Add(new PdfAIssue(rule, description, page, fixable, fixable && fixing));
    }

    private void RunAll(CancellationToken cancellationToken)
    {
        FileStructure();
        OutputIntent();
        Metadata();
        Boxes();
        cancellationToken.ThrowIfCancellationRequested();
        Fonts();
        cancellationToken.ThrowIfCancellationRequested();
        Content(cancellationToken);
        GraphicsStates();
        Annotations();
        Actions();
        OptionalContent();
    }

    /// <summary>Encryption and the PDF version.</summary>
    private void FileStructure()
    {
        bool settled = document.WriterPdfX == conformance;
        if (document.IsEncrypted && !settled)
        {
            Issue("Encryption", "the file is encrypted; it is written without encryption", () => { });
        }

        string target = Version(conformance);
        bool fits = PdfTwo ? document.Version == "2.0" : string.CompareOrdinal(document.Version, target) <= 0;
        if (!fits && !settled)
        {
            Issue("Version", $"the file is PDF {document.Version}; it is written as PDF {target}", () => document.Catalog.Remove("Version"));
        }
    }

    /// <summary>One GTS_PDFX output intent naming a condition, with its profile embedded (or referenced for the p versions).</summary>
    private void OutputIntent()
    {
        PdfDictionary[] intents = [.. (document.Catalog.Get<PdfArray>("OutputIntents") ?? []).Select(i => i.Resolve()).OfType<PdfDictionary>()
            .Where(i => i.GetName("S")?.Value == "GTS_PDFX")];
        PdfOutputCondition? wanted = options.OutputCondition;

        // Without a condition asked for, an intent that already serves is kept as it is, whatever it names.
        PdfDictionary? serves = wanted is null && (intents.Length > 1 || (intents.Length == 1 && !intents[0].ContainsKey("OutputConditionIdentifier")))
            ? intents.FirstOrDefault(Serves) : null;
        Action? replace = WriteIntent(wanted ?? Existing(intents.FirstOrDefault()) ?? PdfOutputCondition.Fogra39);
        if (intents.Length == 0)
        {
            Issue("OutputIntent", replace is null ? "the file has no PDF/X output intent, and the output condition has no profile to embed"
                : "the file has no PDF/X output intent; one is added", replace);
            return;
        }

        if (intents.Length > 1)
        {
            Issue("OutputIntent", "the file has more than one PDF/X output intent; one is kept", serves is null ? replace : () => Keep(serves));
            return;
        }

        PdfDictionary intent = intents[0];
        if (wanted is not null && intent.Get<PdfString>("OutputConditionIdentifier")?.ToText() != wanted.Identifier)
        {
            Issue("OutputIntent", $"the output intent is not {wanted.Identifier}; it is replaced", replace);
            return;
        }

        if (intent.Get<PdfString>("OutputConditionIdentifier") is null)
        {
            Issue("OutputIntent", "the output intent names no output condition identifier", serves is null ? replace : () => Keep(serves));
        }

        if (ProfileByReference)
        {
            if (intent.Get<PdfDictionary>("DestOutputProfileRef") is null)
            {
                Issue("OutputIntent", $"{VersionName(conformance)} references its output profile (/DestOutputProfileRef), and the intent does not");
            }

            return;
        }

        if (intent.Get<PdfStream>("DestOutputProfile") is not PdfStream profile)
        {
            Issue("OutputIntent", "the output intent embeds no profile", replace);
            return;
        }

        byte[] data;
        try
        {
            data = profile.GetDecodedBytes();
        }
        catch (PdfException e) when (e is not PdfLimitException)
        {
            Issue("OutputIntent", $"the output intent's profile cannot be read: {e.Message}", replace);
            return;
        }

        string space = ColorScan.ProfileSpace(data);
        string deviceClass = data.Length >= 16 ? System.Text.Encoding.ASCII.GetString(data, 12, 4) : "";
        if (!SpaceFits(space))
        {
            Issue("OutputIntent", $"the output profile is {space}, which {VersionName(conformance)} does not print to", NColor ? null : replace);
        }

        if (deviceClass != "prtr")
        {
            Issue("OutputIntent", $"the output profile is a '{deviceClass.Trim()}' profile, not an output ('prtr') profile", replace);
        }
    }

    private bool SpaceFits(string space) => NColor ? space.EndsWith("CLR", StringComparison.Ordinal) && space != "3CLR" && space != "4CLR"
        : conformance == PdfXConformance.PdfX1a ? space is "CMYK" or "GRAY" : space is "CMYK" or "GRAY" or "RGB";

    /// <summary>Whether an intent embeds an output profile this version can print to.</summary>
    private bool Serves(PdfDictionary intent)
    {
        if (ProfileByReference || intent.Get<PdfStream>("DestOutputProfile") is not PdfStream profile)
        {
            return false;
        }

        try
        {
            byte[] data = profile.GetDecodedBytes();
            if (data.Length < 20 || System.Text.Encoding.ASCII.GetString(data, 12, 4) != "prtr" || !SpaceFits(ColorScan.ProfileSpace(data)))
            {
                return false;
            }

            _ = ColorProfile.FromIcc(data);
            return true;
        }
        catch (Exception e) when (e is Egami.EgamiException or ArgumentException or InvalidDataException or PdfException and not PdfLimitException)
        {
            return false;
        }
    }

    /// <summary>Leaves <paramref name="intent"/> as the only PDF/X output intent, naming its condition when it does not.</summary>
    private void Keep(PdfDictionary intent)
    {
        if (document.Catalog.Get<PdfArray>("OutputIntents") is PdfArray all)
        {
            for (int i = all.Count - 1; i >= 0; i--)
            {
                if (all.Get(i) is PdfDictionary other && other.GetName("S")?.Value == "GTS_PDFX" && !ReferenceEquals(other, intent))
                {
                    all.RemoveAt(i);
                }
            }
        }

        if (intent.Get<PdfString>("OutputConditionIdentifier") is null)
        {
            intent["OutputConditionIdentifier"] = PdfString.FromText("Custom");
            intent["Info"] ??= PdfString.FromText("Custom");
        }

        document.ResetRenderCache();
    }

    /// <summary>The condition an existing intent names, when Egap knows it and can embed its profile.</summary>
    private static PdfOutputCondition? Existing(PdfDictionary? intent)
    {
        string? identifier = intent?.Get<PdfString>("OutputConditionIdentifier")?.ToText();
        if (identifier is null || PdfOutputCondition.Find(identifier) is not PdfOutputCondition known)
        {
            return null;
        }

        if (known.Profile is null && intent!.Get<PdfStream>("DestOutputProfile") is PdfStream stream)
        {
            try
            {
                return known.WithProfile(ColorProfile.FromIcc(stream.GetDecodedBytes()));
            }
            catch (Exception e) when (e is Egami.EgamiException or ArgumentException or InvalidDataException or PdfException)
            {
                return null;
            }
        }

        return known.Profile is null ? null : known;
    }

    /// <summary>The fix that writes the one PDF/X output intent, keeping a PDF/A one; null when the condition has no profile.</summary>
    private Action? WriteIntent(PdfOutputCondition condition)
    {
        if (condition.Profile is not ColorProfile profile)
        {
            return null;
        }

        return () =>
        {
            byte[] icc = profile.ToIcc();
            PdfStream stream = new(new PdfDictionary
            {
                ["N"] = new PdfInteger(profile.ChannelCount),
            });
            stream.SetDecodedBytes(icc);
            stream.Dictionary["Filter"] = PdfName.Get("FlateDecode");
            PdfDictionary intent = new()
            {
                ["Type"] = PdfName.Get("OutputIntent"),
                ["S"] = PdfName.Get("GTS_PDFX"),
                ["OutputConditionIdentifier"] = PdfString.FromText(condition.Identifier),
                ["OutputCondition"] = PdfString.FromText(condition.Description),
                ["Info"] = PdfString.FromText(condition.Description),
                ["RegistryName"] = PdfString.FromText(PdfOutputCondition.Registry),
                ["DestOutputProfile"] = document.Objects.Add(stream),
            };
            PdfArray kept = [.. (document.Catalog.Get<PdfArray>("OutputIntents") ?? []).Where(i => i.Resolve() is PdfDictionary d && d.GetName("S")?.Value != "GTS_PDFX")
                .Select(i => i is PdfReference ? i : ((PdfDictionary)i.Resolve()).Clone())];
            kept.Add(document.Objects.Add(intent));
            document.Catalog["OutputIntents"] = kept;
            document.ResetRenderCache();
        };
    }

    /// <summary>Identification, title, dates, trapping and, from PDF/X-4, the XMP packet.</summary>
    private void Metadata()
    {
        PdfMetadata metadata = document.Metadata;
        string version = VersionName(conformance);
        if (OldStyle)
        {
            string? claimed = metadata.Info?.GetText(PdfName.Get("GTS_PDFXVersion"));
            if (claimed != version)
            {
                Issue("Identification", $"the document information does not say {version} (/GTS_PDFXVersion); it is written", () => Info()["GTS_PDFXVersion"] = PdfString.FromText(version));
            }
        }
        else
        {
            if (!metadata.HasXmp)
            {
                Issue("Metadata", $"{version} needs an XMP metadata packet; one is written from the document information", metadata.CreateXmp);
            }

            if (metadata.GetPdfXId() != version)
            {
                Issue("Identification", $"the XMP metadata does not say {version} (pdfxid:GTS_PDFXVersion); it is written", () => metadata.SetPdfXId(version));
            }
        }

        if (string.IsNullOrWhiteSpace(metadata.Title))
        {
            Issue("Metadata", "the document has no title; \"Untitled\" is written", () => metadata.Title = "Untitled");
        }

        if (metadata.CreationDate is null)
        {
            Issue("Metadata", "the document has no creation date; the time of conversion is written", () => metadata.CreationDate = document.Clock.GetLocalNow());
        }

        if (metadata.ModificationDate is null)
        {
            Issue("Metadata", "the document has no modification date; the time of conversion is written", () => metadata.ModificationDate = document.Clock.GetLocalNow());
        }

        string? trapped = metadata.Info?.GetName("Trapped")?.Value;
        if (trapped is not ("True" or "False"))
        {
            string value = options.Trapped ? "True" : "False";
            Issue("Trapped", $"the document does not say whether it is trapped (/Trapped {trapped ?? "missing"}); /Trapped /{value} is written", () =>
            {
                Info()["Trapped"] = PdfName.Get(value);
                if (!OldStyle)
                {
                    metadata.EditXmp(packet => packet.SetText(Egap.Pdf.Metadata.XmpPacket.Pdf + "Trapped", value));
                }
            });
        }
    }

    private PdfDictionary Info()
    {
        if (document.Trailer.Get<PdfDictionary>("Info") is PdfDictionary info)
        {
            return info;
        }

        PdfDictionary created = [];
        document.Trailer["Info"] = document.Objects.Add(created);
        return created;
    }

    /// <summary>Each page has a trim box (or art box, not both), and the bleed box holds it inside the media box.</summary>
    private void Boxes()
    {
        double bleed = options.Bleed * 72 / 25.4;
        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfPage page = document.Pages[i];
            PdfRectangle media = page.MediaBox.Normalize();
            bool trim = page.Dictionary.ContainsKey("TrimBox"), art = page.Dictionary.ContainsKey("ArtBox");
            if (!trim && !art)
            {
                Issue("TrimBox", "the page has no trim box; its crop box becomes the trim box", () => page.Dictionary["TrimBox"] = page.CropBox.Normalize().Intersect(media).ToArray(), i + 1);
            }
            else if (trim && art)
            {
                Issue("TrimBox", "the page has both a trim box and an art box; the art box is removed", () => page.Dictionary.Remove("ArtBox"), i + 1);
            }

            PdfRectangle trimBox = (trim || !art ? (PdfRectangle.FromArray(page.Dictionary.Get<PdfArray>("TrimBox")) ?? page.CropBox) : page.ArtBox).Normalize();
            if (trimBox.Left < media.Left - 0.01 || trimBox.Bottom < media.Bottom - 0.01 || trimBox.Right > media.Right + 0.01 || trimBox.Top > media.Top + 0.01)
            {
                Issue("TrimBox", "the trim box reaches past the media box; it is cut to it", () => page.Dictionary["TrimBox"] = trimBox.Intersect(media).ToArray(), i + 1);
                trimBox = trimBox.Intersect(media);
            }

            PdfRectangle? bleedBox = PdfRectangle.FromArray(page.Dictionary.Get<PdfArray>("BleedBox"))?.Normalize();
            PdfRectangle wantedBleed = new PdfRectangle(trimBox.Left - bleed, trimBox.Bottom - bleed, trimBox.Right + bleed, trimBox.Top + bleed).Intersect(media);
            if (bleedBox is PdfRectangle b && (b.Left > trimBox.Left + 0.01 || b.Bottom > trimBox.Bottom + 0.01 || b.Right < trimBox.Right - 0.01 || b.Top < trimBox.Top - 0.01))
            {
                Issue("BleedBox", "the bleed box does not hold the trim box; it is set from the trim box and the bleed", () => page.Dictionary["BleedBox"] = wantedBleed.ToArray(), i + 1);
            }
            else if (bleedBox is PdfRectangle outside && (outside.Left < media.Left - 0.01 || outside.Bottom < media.Bottom - 0.01 || outside.Right > media.Right + 0.01 || outside.Top > media.Top + 0.01))
            {
                Issue("BleedBox", "the bleed box reaches past the media box; it is cut to it", () => page.Dictionary["BleedBox"] = outside.Intersect(media).ToArray(), i + 1);
            }
            else if (bleedBox is null && bleed > 0 && fixing)
            {
                // Not a rule: the bleed the caller asked for, set where the page has none.
                page.Dictionary["BleedBox"] = wantedBleed.ToArray();
            }
        }
    }

    /// <summary>Every font that shows text is embedded, from this machine or a bundled substitute when allowed.</summary>
    private void Fonts()
    {
        (List<PdfDictionary> resources, List<PdfStream> forms) = ResourceWalker.Walk(document);
        walked = resources;
        drawn = forms;
        Dictionary<PdfDictionary, HashSet<int>> used = TextUse.Scan(document, forms);
        PdfAConvertOptions fonts = new() { UseSystemFonts = options.UseSystemFonts, AllowFontSubstitution = options.AllowFontSubstitution };
        foreach (PdfDictionary font in ResourceWalker.Fonts(resources))
        {
            string name = font.GetName("BaseFont")?.Value ?? "(unnamed)";
            if (font.GetName("Subtype")?.Value == "Type3" || StandardFontEmbedder.IsEmbedded(font) || used.GetValueOrDefault(font) is not { Count: > 0 } codes)
            {
                continue;
            }

            if (StandardFontEmbedder.PlanFor(font, fonts) is not StandardFontEmbedder.Plan plan)
            {
                Issue("Fonts", $"the font {name} is not embedded and no program for it was found" + (options.AllowFontSubstitution ? "" : " (AllowFontSubstitution would use a bundled substitute)"));
            }
            else if (codes.Except(StandardFontEmbedder.Codes(font, plan).Keys).Any())
            {
                Issue("Fonts", $"the font {name} is not embedded and {plan.Face.FullName}, its stand-in, lacks characters it shows");
            }
            else
            {
                Issue("Fonts", $"the font {name} is not embedded; it is embedded", () => StandardFontEmbedder.TryEmbed(document, font, fonts));
            }
        }
    }

    /// <summary>
    /// What the pages paint, from the preflight inventory: colour spaces against the output intent (converted through 8.3
    /// when they break it), transparency for PDF/X-1a and X-3, and external or PostScript content.
    /// </summary>
    private void Content(CancellationToken cancellationToken)
    {
        Inventory inventory = new(document, 0);
        List<PdfPreflightItem> items = inventory.Run(cancellationToken);
        string intentSpace = IntentSpace();
        PdfColorSpaceKinds allowed = conformance switch
        {
            PdfXConformance.PdfX1a => PdfColorSpaceKinds.DeviceCmyk | PdfColorSpaceKinds.DeviceGray | PdfColorSpaceKinds.Spot,
            _ => PdfColorSpaceKinds.All & ~(intentSpace == "RGB" ? PdfColorSpaceKinds.DeviceCmyk : PdfColorSpaceKinds.DeviceRgb),
        };
        if (intentSpace == "GRAY")
        {
            allowed &= ~(PdfColorSpaceKinds.DeviceRgb | PdfColorSpaceKinds.DeviceCmyk);
        }

        // Separation /All, and spaces naming process inks alone, are legal whatever the intent: what they paint with where those
        // inks are not the device's is their alternate, which is judged below.
        PdfPreflightItem[] wrong = [.. items.Where(i => i.Kind is PdfPreflightItemKind.ColorSpace or PdfPreflightItemKind.Image && !i.ProcessTint && (i.ColorSpace & ~allowed) != 0)];
        (PdfColorSpaceKinds Kind, int Page, string Name)[] alternates = [.. inventory.Alternates.Where(a => (a.Kind & ~allowed) != 0).OrderBy(a => a.Page)];
        if (wrong.Length > 0 || alternates.Length > 0)
        {
            string spaces = string.Join(", ", wrong.Select(w => w.ColorSpaceName!).Concat(alternates.Select(a => $"{a.Name} as a spot colour's alternate")).Distinct(StringComparer.Ordinal).Take(6));
            int?[] pages = [.. wrong.Select(w => w.Page).Concat(alternates.Select(a => (int?)a.Page)).Distinct()];
            // An n-colorant intent takes content already in its inks: conversion into one is not part of Egap.
            Issue("ColorSpace", $"content paints in {spaces}, which {VersionName(conformance)} with a {intentSpace} output intent does not allow"
                + (NColor ? "" : "; it is converted into the output intent's profile"), NColor ? null : ConvertColors, pages.Length == 1 ? pages[0] : null);
        }

        if (OldStyle)
        {
            foreach (IGrouping<int?, PdfPreflightItem> page in items.Where(i => i.Kind == PdfPreflightItemKind.Transparency).GroupBy(i => i.Page))
            {
                bool groupsOnly = page.All(i => i.Description.Contains("transparency group", StringComparison.Ordinal));
                Issue("Transparency", $"{VersionName(conformance)} does not allow transparency: {string.Join(", ", page.Select(i => i.Description))}"
                    + (groupsOnly ? "; the groups are removed" : "; flattening it is not part of conversion"), groupsOnly ? () => RemoveGroups(page.Key) : null, page.Key);
            }
        }

        foreach ((PdfStream form, int? page) in Forms())
        {
            if (form.Dictionary.GetName("Subtype")?.Value == "PS")
            {
                // Left as a form that draws nothing: its text is not page content, and viewers never drew it.
                Issue("PostScript", "a PostScript XObject draws on the page; it is removed", () =>
                {
                    form.SetDecodedBytes([], compress: false);
                    form.Dictionary.Remove("Level1");
                    form.Dictionary["Subtype"] = PdfName.Get("Form");
                    form.Dictionary["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(0), new PdfInteger(0) };
                }, page);
            }

            if (form.Dictionary.ContainsKey("Ref") && !ExternalAllowed)
            {
                Issue("ExternalContent", $"a reference XObject points at external content, which {VersionName(conformance)} does not allow; its own content stays",
                    () => form.Dictionary.Remove("Ref"), page);
            }

            if (form.Dictionary.ContainsKey("OPI"))
            {
                Issue("OPI", "an XObject carries OPI comments; they are removed", () => form.Dictionary.Remove("OPI"), page);
            }

            if (form.Dictionary.ContainsKey("Alternates"))
            {
                Issue("Images", "an image has alternate images; they are removed", () => form.Dictionary.Remove("Alternates"), page);
            }

            if (OldStyle && form.Dictionary.GetName("Filter")?.Value == "JPXDecode")
            {
                Issue("Images", $"a JPEG 2000 image is newer than {VersionName(conformance)}'s PDF 1.4", null, page);
            }
        }
    }

    /// <summary>The output intent's colour space: <c>CMYK</c>, <c>RGB</c>, <c>GRAY</c>, or the one conversion will add.</summary>
    private string IntentSpace()
    {
        if (UsedIntent()?.Get<PdfStream>("DestOutputProfile") is PdfStream stream)
        {
            try
            {
                return ColorScan.ProfileSpace(stream.GetDecodedBytes());
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                // As without an intent.
            }
        }

        return (options.OutputCondition?.Profile?.Model ?? ColorModel.Cmyk) switch
        {
            ColorModel.Gray => "GRAY",
            ColorModel.Rgb => "RGB",
            _ => "CMYK",
        };
    }

    /// <summary>Colours converted into the output intent's profile through Phase 8's conversion; for X-1a every colour-managed space to device.</summary>
    private void ConvertColors()
    {
        ColorProfile target = PdfPage.PressProfile(document);
        if (IntentProfile() is ColorProfile intent)
        {
            target = intent;
        }

        PdfColorConversionOptions conversion = options.ColorConversion with { Target = target };
        PdfColorConversionResult result = PdfColorConverter.Convert(document, conversion, forceDevice: conformance == PdfXConformance.PdfX1a, hardMasks: OldStyle);
        conversionWarnings?.AddRange(result.Warnings);
    }

    private ColorProfile? IntentProfile()
    {
        if (UsedIntent()?.Get<PdfStream>("DestOutputProfile") is PdfStream stream)
        {
            try
            {
                return ColorProfile.FromIcc(stream.GetDecodedBytes());
            }
            catch (Exception e) when (e is Egami.EgamiException or ArgumentException or InvalidDataException or PdfException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The PDF/X output intent colours go to: the one that serves, else the first with a profile.</summary>
    private PdfDictionary? UsedIntent()
    {
        PdfDictionary[] intents = [.. (document.Catalog.Get<PdfArray>("OutputIntents") ?? []).Select(i => i.Resolve()).OfType<PdfDictionary>()
            .Where(i => i.GetName("S")?.Value == "GTS_PDFX" && i.Get<PdfStream>("DestOutputProfile") is not null)];
        return intents.Length > 1 ? intents.FirstOrDefault(Serves) ?? intents[0] : intents.FirstOrDefault();
    }

    private void RemoveGroups(int? page)
    {
        if (page is not int number)
        {
            return;
        }

        PdfPage pdfPage = document.Pages[number - 1];
        if (pdfPage.Dictionary.Get<PdfDictionary>("Group")?.GetName("S")?.Value == "Transparency")
        {
            pdfPage.Dictionary.Remove("Group");
        }

        // Every form, once: one can be drawn by a page other than the first whose resources list it, or from inside a pattern.
        if (groupsRemoved)
        {
            return;
        }

        groupsRemoved = true;
        foreach (PdfStream form in ResourceWalker.Walk(document).Forms)
        {
            if (form.Dictionary.Get<PdfDictionary>("Group")?.GetName("S")?.Value == "Transparency")
            {
                form.Dictionary.Remove("Group");
            }
        }
    }

    /// <summary>
    /// Every XObject of the file's resources: those the pages' own reach with the page that first does, then those of patterns,
    /// appearances and Type 3 fonts, the appearances and soft mask groups themselves included, without one.
    /// </summary>
    private IEnumerable<(PdfStream XObject, int? Page)> Forms()
    {
        HashSet<PdfObject> seen = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < document.Pages.Count; i++)
        {
            Stack<(PdfDictionary? Resources, int Depth)> stack = new([(document.Pages[i].Resources, 0)]);
            while (stack.TryPop(out (PdfDictionary? Resources, int Depth) next))
            {
                if (next.Resources is null || next.Depth > 16 || !seen.Add(next.Resources))
                {
                    continue;
                }

                foreach (PdfObject value in ResourceWalker.Values(next.Resources.Get<PdfDictionary>("XObject")))
                {
                    if (value is PdfStream xobject && seen.Add(xobject))
                    {
                        yield return (xobject, i + 1);
                        stack.Push((xobject.Dictionary.Get<PdfDictionary>("Resources"), next.Depth + 1));
                    }
                }
            }
        }

        foreach (PdfDictionary resources in walked)
        {
            foreach (PdfObject value in ResourceWalker.Values(resources.Get<PdfDictionary>("XObject")))
            {
                if (value is PdfStream xobject && seen.Add(xobject))
                {
                    yield return (xobject, null);
                }
            }
        }

        // Forms no /XObject entry names: annotation appearances and soft mask groups.
        foreach (PdfStream form in drawn ?? ResourceWalker.Walk(document).Forms)
        {
            if (seen.Add(form))
            {
                yield return (form, null);
            }
        }
    }

    /// <summary>Transfer functions, halftones with them, and black generation are left to the printer.</summary>
    private void GraphicsStates()
    {
        (List<PdfDictionary> resources, _) = ResourceWalker.Walk(document);
        foreach (PdfDictionary state in resources.SelectMany(r => ResourceWalker.Values(r.Get<PdfDictionary>("ExtGState"))).OfType<PdfDictionary>().Distinct(ReferenceEqualityComparer.Instance).Cast<PdfDictionary>())
        {
            foreach (string key in new[] { "TR", "TR2" })
            {
                if (state.Get(key)?.Resolve() is PdfObject tr && tr is not PdfName { Value: "Identity" or "Default" })
                {
                    Issue("TransferFunction", $"a graphics state sets a transfer function (/{key}), which PDF/X leaves to the printer; it is removed", () => state.Remove(key));
                }
            }

            if (state.ContainsKey("HTP"))
            {
                Issue("Halftone", "a graphics state sets a halftone phase (/HTP); it is removed", () => state.Remove("HTP"));
            }

            if (state.Get("HT")?.Resolve() is PdfDictionary halftone && halftone.ContainsKey("TransferFunction"))
            {
                Issue("Halftone", "a halftone has a transfer function; it is removed", () => halftone.Remove("TransferFunction"));
            }
        }
    }

    /// <summary>Annotations that print inside the bleed box are flattened into the page, as only printer marks and trap networks may be annotations there.</summary>
    private void Annotations()
    {
        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfPage page = document.Pages[i];
            PdfRectangle bleed = page.BleedBox.Normalize();
            List<PdfAnnotation> inside = [.. page.Annotations.Where(a => a.Subtype is not ("PrinterMark" or "TrapNet" or "Popup" or "Link") && (a.Flags & PdfAnnotationFlags.Print) != 0
                && (a.Flags & PdfAnnotationFlags.Hidden) == 0 && !a.Rectangle.Normalize().Intersect(bleed).IsEmpty)];
            if (inside.Count > 0)
            {
                Issue("Annotations", string.Create(CultureInfo.InvariantCulture, $"{inside.Count} annotations print inside the bleed box; their appearances are flattened into the page"),
                    () => Flatten(page, inside), i + 1);
            }
        }
    }

    /// <summary>Draws these annotations into the page and removes them, widgets and the fields left without one included.</summary>
    private void Flatten(PdfPage page, List<PdfAnnotation> annotations)
    {
        HashSet<PdfDictionary> widgets = new(annotations.OfType<PdfWidgetAnnotation>().Select(w => w.Dictionary), ReferenceEqualityComparer.Instance);
        if (widgets.Count > 0)
        {
            // A widget without an appearance, or whose value viewers are asked to redraw, is drawn first.
            bool redraw = document.Form.NeedAppearances;
            HashSet<PdfArray> listed = new(ReferenceEqualityComparer.Instance);
            foreach (PdfField field in document.Form.GetTerminalFields())
            {
                // Only the widgets flattened here are drawn, and those that fields share only once.
                bool text = field is PdfTextField or PdfChoiceField;
                List<PdfWidgetAnnotation> own = [.. field.WidgetsNotListed(listed).Where(w => widgets.Contains(w.Dictionary))];
                if (!own.Exists(w => w.GetAppearance() is null || (redraw && text)))
                {
                    continue;
                }

                try
                {
                    if (text)
                    {
                        Egap.Pdf.Forms.FieldAppearance.Redraw(field, onlyMissing: !redraw, own);
                    }
                    else
                    {
                        field.UpdateWidgets(own);
                    }
                }
                catch (PdfException e) when (e is not PdfLimitException)
                {
                    conversionWarnings?.Add(new PdfWarning(PdfWarningCode.AppearanceNotDrawn, $"Field {field.FullName}'s appearance was not drawn: {e.Message}"));
                }
            }
        }

        // The page's annotations are read again: a redrawn widget has a new appearance.
        HashSet<PdfDictionary> chosen = new(annotations.Select(a => a.Dictionary), ReferenceEqualityComparer.Instance);
        Egap.Pdf.Annotations.Flattener.Flatten(page, [.. page.Annotations.Where(a => chosen.Contains(a.Dictionary))], PdfFlattenFilter.Print);
        if (widgets.Count > 0 && document.Catalog.Get<PdfDictionary>("AcroForm") is PdfDictionary form && form.Get<PdfArray>("Fields") is PdfArray fields)
        {
            Prune(fields, widgets, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);
            if (fields.Count == 0)
            {
                document.Catalog.Remove("AcroForm");
            }
        }
    }

    /// <summary>Takes the removed widgets out of the field tree, and each field that has no kid left.</summary>
    private static void Prune(PdfArray fields, HashSet<PdfDictionary> removed, HashSet<object> seen, int depth)
    {
        for (int i = fields.Count - 1; i >= 0; i--)
        {
            if (fields.Get(i) is not PdfDictionary field)
            {
                continue;
            }

            if (removed.Contains(field))
            {
                fields.RemoveAt(i);
            }
            else if (depth < PdfForm.MaxDepth && seen.Add(field) && field.Get<PdfArray>("Kids") is { Count: > 0 } kids)
            {
                // A long array that several fields share is pruned once.
                if (kids.Count <= PdfField.LongKidsCount || seen.Add(kids))
                {
                    Prune(kids, removed, seen, depth + 1);
                }

                if (kids.Count == 0)
                {
                    fields.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>The actions of the outline items, each item once however the file links them.</summary>
    private void OutlineActions()
    {
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        Stack<PdfDictionary?> pending = new([document.Catalog.Get<PdfDictionary>("Outlines")?.Get<PdfDictionary>("First")]);
        while (pending.TryPop(out PdfDictionary? item))
        {
            if (item is null || !seen.Add(item))
            {
                continue;
            }

            Action(item, "A", "an outline item runs a script or starts a program", null);
            pending.Push(item.Get<PdfDictionary>("Next"));
            pending.Push(item.Get<PdfDictionary>("First"));
        }
    }

    /// <summary>JavaScript and actions that run on opening or events have no place in a print file.</summary>
    private void Actions()
    {
        PdfDictionary catalog = document.Catalog;
        if (catalog.Get<PdfDictionary>("Names") is PdfDictionary names && names.ContainsKey("JavaScript"))
        {
            Issue("Actions", "the document has JavaScript; it is removed", () => names.Remove("JavaScript"));
        }

        if (catalog.ContainsKey("AA"))
        {
            Issue("Actions", "the document has additional actions; they are removed", () => catalog.Remove("AA"));
        }

        Action(catalog, "OpenAction", "the document runs an action when it opens", null);
        OutlineActions();
        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfPage page = document.Pages[i];
            if (page.Dictionary.ContainsKey("AA"))
            {
                Issue("Actions", "the page has additional actions; they are removed", () => page.Dictionary.Remove("AA"), i + 1);
            }

            foreach (PdfAnnotation annotation in page.Annotations)
            {
                EventActions(annotation.Dictionary, "an annotation", i + 1);
            }
        }

        if (catalog.Get<PdfDictionary>("AcroForm")?.Get<PdfArray>("Fields") is not PdfArray fields)
        {
            return;
        }

        Stack<PdfDictionary> pending = new(Enumerable.Range(0, fields.Count).Select(fields.Get<PdfDictionary>).OfType<PdfDictionary>());
        HashSet<PdfDictionary> seen = new(ReferenceEqualityComparer.Instance);
        HashSet<PdfArray>? followed = null;
        while (pending.TryPop(out PdfDictionary? field))
        {
            if (!seen.Add(field))
            {
                continue;
            }

            EventActions(field, "a form field", null);
            PdfArray? kids = field.Get<PdfArray>("Kids");
            if (kids?.Count > PdfField.LongKidsCount && !(followed ??= new(ReferenceEqualityComparer.Instance)).Add(kids))
            {
                continue;
            }

            for (int k = 0; k < kids?.Count; k++)
            {
                if (kids.Get(k) is PdfDictionary kid)
                {
                    pending.Push(kid);
                }
            }
        }
    }

    /// <summary>The additional actions of an annotation or field, and the scripts and launches of its action.</summary>
    private void EventActions(PdfDictionary holder, string what, int? page)
    {
        // A widget that is its own field is come across twice, and reported once: the first look removes, the check does not repeat.
        if (holder.ContainsKey("AA") && reported.Add((holder, "AA")))
        {
            Issue("Actions", $"{what} has additional actions; they are removed", () => holder.Remove("AA"), page);
        }

        Action(holder, "A", $"{what} runs a script or starts a program", page);
    }

    /// <summary>
    /// The action under <paramref name="key"/> and those chained to it by /Next: a script or launch first removes the entry,
    /// one further down the chain removes the chain after the first action.
    /// </summary>
    private void Action(PdfDictionary holder, string key, string what, int? page)
    {
        if (holder.Get(key)?.Resolve() is not PdfDictionary first || reported.Contains((holder, key)))
        {
            return;
        }

        static bool Forbidden(PdfDictionary action) => action.GetName("S")?.Value is "JavaScript" or "Launch";
        if (Forbidden(first))
        {
            reported.Add((holder, key));
            Issue("Actions", $"{what}; it is removed", () => holder.Remove(key), page);
            return;
        }

        if (first.Get("Next")?.Resolve() is PdfObject next && (chains ??= new()).Reaches(next, Forbidden))
        {
            reported.Add((holder, key));
            Issue("Actions", $"{what} after another action; the actions chained to the first are removed", () =>
            {
                first.Remove("Next");

                // What was walked may have led through there, so it is walked again, unless that has been done so often that
                // holders go on being judged by the chains as they were.
                if (chains is { } known && (rewalked += known.Looked) <= MaxRewalked)
                {
                    chains = null;
                }
            }, page);
        }
    }

    /// <summary>
    /// The actions and /Next arrays chained to the actions looked at so far, each walked once however many holders share it,
    /// with those that reach a forbidden action.
    /// </summary>
    private sealed class ActionChains
    {
        private readonly HashSet<PdfObject> walked = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<PdfObject> reaching = new(ReferenceEqualityComparer.Instance);

        /// <summary>By action or array: those whose next it is.</summary>
        private readonly Dictionary<PdfObject, List<PdfObject>> before = new(ReferenceEqualityComparer.Instance);

        /// <summary>The actions and arrays walked, and the entries of them looked at.</summary>
        public int Looked { get; private set; }

        public bool Reaches(PdfObject start, Func<PdfDictionary, bool> forbidden)
        {
            Stack<PdfObject> pending = new([start]);
            while (pending.TryPop(out PdfObject? node))
            {
                if (!walked.Add(node))
                {
                    continue;
                }

                if (node is PdfArray several)
                {
                    for (int i = 0; i < several.Count; i++)
                    {
                        Follow(node, several[i], pending);
                    }
                }
                else if (node is PdfDictionary action)
                {
                    if (forbidden(action))
                    {
                        Mark(node);
                    }

                    Follow(node, action.Get("Next"), pending);
                }
            }

            return reaching.Contains(start);
        }

        private void Follow(PdfObject from, PdfObject? value, Stack<PdfObject> pending)
        {
            Looked++;
            if (value?.Resolve() is not PdfObject to || to is not (PdfDictionary or PdfArray))
            {
                return;
            }

            if (!before.TryGetValue(to, out List<PdfObject>? list))
            {
                before[to] = list = [];
            }

            list.Add(from);
            if (reaching.Contains(to))
            {
                Mark(from);
            }

            pending.Push(to);
        }

        private void Mark(PdfObject node)
        {
            Stack<PdfObject> pending = new([node]);
            while (pending.TryPop(out PdfObject? next))
            {
                if (reaching.Add(next) && before.TryGetValue(next, out List<PdfObject>? list))
                {
                    foreach (PdfObject earlier in list)
                    {
                        pending.Push(earlier);
                    }
                }
            }
        }
    }

    /// <summary>Every optional content configuration has a name, and none sets the automatic states (/AS) PDF/X leaves out.</summary>
    private void OptionalContent()
    {
        if (OldStyle || document.Catalog.Get<PdfDictionary>("OCProperties") is not PdfDictionary properties)
        {
            return;
        }

        List<PdfDictionary> configurations = [];
        if (properties.Get<PdfDictionary>("D") is PdfDictionary defaults)
        {
            configurations.Add(defaults);
        }

        configurations.AddRange((properties.Get<PdfArray>("Configs") ?? []).Select(c => c.Resolve()).OfType<PdfDictionary>());
        foreach (PdfDictionary configuration in configurations)
        {
            if (configuration.Get<PdfString>("Name") is null)
            {
                Issue("OptionalContent", "an optional content configuration has no name; one is written", () => configuration["Name"] = PdfString.FromText("Default"));
            }

            if (configuration.ContainsKey("AS"))
            {
                Issue("OptionalContent", "an optional content configuration sets automatic states (/AS); they are removed", () => configuration.Remove("AS"));
            }
        }
    }
}
