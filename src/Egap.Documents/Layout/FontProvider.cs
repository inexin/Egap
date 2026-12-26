using System.Collections.Concurrent;

using Egami.Fonts;
using Egami.Fonts.Shaping;
using Egami.Fonts.Substitutes;

namespace Egap.Documents.Layout;

/// <summary>
/// The font chain of <see cref="FontSettings"/> for one document (Build Plan task 15): resolves a family and style to a face
/// with the synthesis it needs, builds the per-script fallback for glyphs a font lacks, and records each substitution once.
/// Thread-safe; results are cached per family and style.
/// </summary>
internal sealed class FontProvider
{
    private readonly FontSettings settings;

    /// <summary>The settings' substitutions, keys ignoring case.</summary>
    private readonly Dictionary<string, string> replacements = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FontCollection> chain = [];

    /// <summary>The embedded fonts whose name in the document is none of their faces' own, by that name.</summary>
    private readonly Dictionary<string, List<(bool Bold, bool Italic, FontCollection Faces, string Family)>> aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Typeface, FontFamily> aliasFamilies = [];
    private readonly ConcurrentDictionary<(string Family, FontStyle Style), FontMatch> cache = new();
    private readonly ConcurrentDictionary<FontSubstitution, byte> substitutions = new();
    private readonly ConcurrentDictionary<string, byte> lastResort = new(StringComparer.OrdinalIgnoreCase);
    private readonly Document document;
    private readonly Lazy<FontFallback> fallback;

    /// <summary>
    /// The fonts Office downloads on demand (Aptos, the default theme font since 2023, among them), which Word uses but Windows
    /// does not list as installed: %LOCALAPPDATA%\Microsoft\FontCache\4\CloudFonts. Null where there are none.
    /// </summary>
    private static readonly Lazy<FontCollection?> OfficeCloudFonts = new(() =>
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "FontCache", "4", "CloudFonts");
        if (!OperatingSystem.IsWindows() || !Directory.Exists(folder))
        {
            return null;
        }

        FontCollection cloud = new();
        foreach (string file in Directory.EnumerateFiles(folder, "*.ttf", SearchOption.AllDirectories))
        {
            try
            {
                cloud.AddFile(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Egami.EgamiException)
            {
                // A file still downloading or damaged is left out.
            }
        }

        return cloud.Count > 0 ? cloud : null;
    });

    public FontProvider(Document document, FontSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        this.document = document;
        this.settings = settings ?? FontSettings.Default;
        foreach (KeyValuePair<string, string> substitution in this.settings.Substitutions)
        {
            replacements.TryAdd(substitution.Key, substitution.Value);
        }

        if (document.EmbeddedFonts.Count > 0)
        {
            FontCollection embedded = new();
            List<(EmbeddedFont Font, List<Typeface> Faces)> loaded = [];
            foreach (EmbeddedFont font in document.EmbeddedFonts)
            {
                try
                {
                    List<Typeface> faces = [];
                    loaded.Add((font, faces));
                    foreach (Typeface face in FontLoader.LoadAll(font.Data))
                    {
                        embedded.Add(face);
                        faces.Add(face);
                    }
                }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or NotSupportedException or IndexOutOfRangeException or Egami.EgamiException)
                {
                    // A damaged or oversized embedded font is skipped; the chain goes on to the next source.
                }
            }

            chain.Add(embedded);
            foreach ((EmbeddedFont font, List<Typeface> faces) in loaded)
            {
                if (faces.Count > 0 && !string.IsNullOrWhiteSpace(font.Family) && !embedded.TryGetFamily(font.Family.Trim(), out _))
                {
                    AddAlias(font, faces);
                }
            }
        }

        chain.AddRange(this.settings.Collections);
        if (this.settings.UseSystemFonts)
        {
            chain.Add(FontCollection.System);
            if (OfficeCloudFonts.Value is { } cloud)
            {
                chain.Add(cloud);
            }
        }

        fallback = new Lazy<FontFallback>(() =>
        {
            List<FontFamily> families = [.. chain.SelectMany(c => c.Families)];
            if (this.settings.UseStandardSubstitutes)
            {
                families.AddRange(SubstituteFonts.Collection.Families);
            }

            return new FontFallback(families, this.settings.UseSystemFonts ? SystemFontFallback.Instance : null);
        });
    }

    /// <summary>The fonts used in place of the ones asked so far, each once, in the order first met.</summary>
    public IReadOnlyList<FontSubstitution> Substitutions => [.. substitutions.Keys];

    /// <summary>The families nothing in the chain could stand in for, so the last resort was used.</summary>
    public IReadOnlyCollection<string> LastResortFamilies => [.. lastResort.Keys];

    /// <summary>The fallback for characters the chosen font has no glyph for, searched by script.</summary>
    public FontFallback Fallback => fallback.Value;

    /// <summary>The face for <paramref name="family"/> in <paramref name="style"/>, with any synthesis it needs.</summary>
    public FontMatch Resolve(string? family, FontStyle style)
    {
        string name = string.IsNullOrWhiteSpace(family) ? "" : family.Trim();
        return cache.GetOrAdd((name, style), key => Find(key.Family, key.Style));
    }

    /// <summary>The font family the chain gives for <paramref name="family"/>, for Egami's text styles; null for an empty name.</summary>
    public FontFamily? ResolveFamily(string? family, FontStyle style)
    {
        if (string.IsNullOrWhiteSpace(family))
        {
            return null;
        }

        Typeface face = Resolve(family, style).Typeface;
        if (aliasFamilies.TryGetValue(face, out FontFamily? alias))
        {
            return alias;
        }

        string used = face.FamilyName;
        foreach (FontCollection collection in chain)
        {
            if (collection.TryGetFamily(used, out FontFamily found))
            {
                return found;
            }
        }

        return SubstituteFonts.Collection.TryGetFamily(used, out FontFamily standard) ? standard : null;
    }

    /// <summary>Whether the document, the settings' collections or the system have <paramref name="family"/> itself.</summary>
    public bool Has(string family) => Search(family.Trim(), new FontStyle(Weight: 400)) is not null;

    /// <summary>The face <see cref="Has"/> found, or null.</summary>
    public Typeface? FaceOf(string family) => Search(family.Trim(), new FontStyle(Weight: 400))?.Typeface;

    /// <summary>Records that <paramref name="requested"/> was missing and <paramref name="used"/> stood in for it.</summary>
    public void NoteMissing(string requested, FontStyle style, string used) => Note(requested, style, used, FontSubstitutionReason.Missing);

    /// <summary>Records that characters of <paramref name="requested"/> came from <paramref name="used"/>.</summary>
    public void NoteGlyphFallback(string requested, FontStyle style, string used)
    {
        substitutions.TryAdd(new FontSubstitution(requested, style, used, FontSubstitutionReason.GlyphFallback), 0);
    }

    private FontMatch Find(string family, FontStyle style)
    {
        if (family.Length > 0)
        {
            if (Search(family, style) is { } direct)
            {
                if (direct.Synthesis != FontSynthesis.None)
                {
                    Note(family, style, direct.Typeface.FamilyName, FontSubstitutionReason.Synthesized);
                }

                return direct;
            }

            if (replacements.TryGetValue(family, out string? alternative) && Stand(alternative, style) is { } substituted)
            {
                Note(family, style, substituted.Typeface.FamilyName, FontSubstitutionReason.Missing);
                return substituted;
            }

            if (settings.UseStandardSubstitutes && SubstituteFonts.Find(family, style) is { } standard)
            {
                Note(family, style, standard.FamilyName, FontSubstitutionReason.Missing);
                return SubstituteFonts.Collection.Match(standard.FamilyName, style) ?? new FontMatch(standard, FontSynthesis.None);
            }

            // Word's own substitution from the font table: the alternative name, then a face of the font's kind.
            if (document.FontHints.TryGetValue(family, out (string? AltName, string? Kind) hint))
            {
                string? kind = hint.Kind switch
                {
                    "roman" => "Times New Roman",
                    "swiss" => "Arial",
                    "modern" => "Courier New",
                    _ => null,
                };
                foreach (string? candidate in (ReadOnlySpan<string?>)[hint.AltName, kind])
                {
                    if (string.IsNullOrWhiteSpace(candidate) || string.Equals(candidate, family, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (Stand(candidate, style) is { } alternate)
                    {
                        Note(family, style, alternate.Typeface.FamilyName, FontSubstitutionReason.Missing);
                        return alternate;
                    }
                }
            }
        }

        FontMatch last = LastResort(style);
        if (family.Length > 0)
        {
            Note(family, style, last.Typeface.FamilyName, FontSubstitutionReason.Missing);
            lastResort.TryAdd(family, 0);
        }

        return last;
    }

    private void AddAlias(EmbeddedFont font, List<Typeface> faces)
    {
        FontCollection own = new();
        foreach (Typeface face in faces)
        {
            own.Add(face);
        }

        string family = faces[0].FamilyName;
        if (own.TryGetFamily(family, out FontFamily found))
        {
            foreach (Typeface face in faces)
            {
                aliasFamilies.TryAdd(face, found);
            }
        }

        string name = font.Family.Trim();
        if (!aliases.TryGetValue(name, out List<(bool Bold, bool Italic, FontCollection Faces, string Family)>? entries))
        {
            aliases[name] = entries = [];
        }

        entries.Add((font.Bold, font.Italic, own, family));
    }

    /// <summary>A named stand-in: the chain's own font of that name, else the standard substitute for it or by that name.</summary>
    private FontMatch? Stand(string family, FontStyle style)
    {
        if (Search(family, style) is { } own)
        {
            return own;
        }

        if (!settings.UseStandardSubstitutes)
        {
            return null;
        }

        if (SubstituteFonts.Collection.Match(family, style) is { } named)
        {
            return named;
        }

        return SubstituteFonts.Find(family, style) is { } twin
            ? SubstituteFonts.Collection.Match(twin.FamilyName, style) ?? new FontMatch(twin, FontSynthesis.None)
            : null;
    }

    private FontMatch? Search(string family, FontStyle style)
    {
        if (aliases.TryGetValue(family, out List<(bool Bold, bool Italic, FontCollection Faces, string Family)>? entries))
        {
            bool bold = style.Weight >= 600, italic = style.Slant != FontSlant.Upright;
            (bool Bold, bool Italic, FontCollection Faces, string Family) best = entries.MinBy(e => (e.Italic != italic ? 2 : 0) + (e.Bold != bold ? 1 : 0));
            if (best.Faces.Match(best.Family, style) is { } aliased)
            {
                return aliased;
            }
        }

        foreach (FontCollection collection in chain)
        {
            if (collection.Match(family, style) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    private FontMatch LastResort(FontStyle style)
    {
        if (settings.LastResortFamily is { } family && Stand(family, style) is { } chosen)
        {
            return chosen;
        }

        // Liberation Sans ships with Egami.Fonts.Substitutes, so there is always a face, whatever the settings and the machine.
        return SubstituteFonts.Collection.Match("Liberation Sans", style)
            ?? new FontMatch(SubstituteFonts.Find("Arial", style)!, FontSynthesis.None);
    }

    private void Note(string requested, FontStyle style, string used, FontSubstitutionReason reason)
    {
        substitutions.TryAdd(new FontSubstitution(requested, style, used, reason), 0);
    }
}
