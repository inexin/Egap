using System.Globalization;
using System.Text.Json;

using Egap.Cli.Host;
using Egap.Presentations;

namespace Egap.Cli.Commands;

/// <summary>What <c>egap info</c> shows about a deck: its slides, size, layouts, masters, hidden slides and fonts.</summary>
internal static class PresentationInfo
{
    /// <summary>One deck. The size is in points.</summary>
    public sealed record Report(
        string Path,
        string Format,
        int Slides,
        double Width,
        double Height,
        IReadOnlyList<int> Hidden,
        IReadOnlyList<MasterReport> Masters,
        IReadOnlyList<string> Fonts,
        IReadOnlyList<string> EmbeddedFonts,
        IReadOnlyList<string> SlideLayouts);

    /// <summary>One master with its layouts' names and how many slides use each.</summary>
    public sealed record MasterReport(string Name, IReadOnlyList<(string Name, int Slides)> Layouts);

    public static Report Read(InputFile file, string? password)
    {
        Presentation deck = PresentationFiles.Load(file, password);
        Dictionary<SlideLayout, int> uses = [];
        List<int> hidden = [];
        List<string> slideLayouts = [];
        for (int i = 0; i < deck.Slides.Count; i++)
        {
            Slide slide = deck.Slides[i];
            if (slide.Hidden)
            {
                hidden.Add(i + 1);
            }

            if (slide.Layout is { } layout)
            {
                uses[layout] = uses.GetValueOrDefault(layout) + 1;
            }

            slideLayouts.Add(slide.Layout?.Name ?? "");
        }

        List<MasterReport> masters = [.. deck.SlideMasters.Select(m => new MasterReport(m.Name, [.. m.Layouts.Select(l => (l.Name, uses.GetValueOrDefault(l)))]))];
        string format = System.IO.Path.GetExtension(file.Path!).TrimStart('.').ToLowerInvariant();
        return new Report(file.Display, format, deck.Slides.Count, deck.SlideSize.WidthPoints, deck.SlideSize.HeightPoints, hidden, masters, deck.GetFontNames(), deck.EmbeddedFontNames, slideLayouts);
    }

    public static void WriteText(TextWriter output, Report report)
    {
        string hidden = report.Hidden.Count == 0 ? "" : $", {report.Hidden.Count} hidden ({string.Join(", ", report.Hidden)})";
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{report.Path}: {report.Format.ToUpperInvariant()} deck, {report.Slides} slide{(report.Slides == 1 ? "" : "s")}{hidden}, {Size(report.Width, report.Height)}"));
        foreach (MasterReport master in report.Masters)
        {
            output.WriteLine($"  Master {master.Name}: {master.Layouts.Count} layout{(master.Layouts.Count == 1 ? "" : "s")}");
            foreach ((string name, int slides) in master.Layouts)
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"    {name}: {slides} slide{(slides == 1 ? "" : "s")}"));
            }
        }

        output.WriteLine("  Fonts: " + (report.Fonts.Count == 0 ? "none" : string.Join(", ", report.Fonts.Select(f => report.EmbeddedFonts.Contains(f, StringComparer.OrdinalIgnoreCase) ? f + " (embedded)" : f))));
    }

    public static void WriteJson(Utf8JsonWriter json, Report report)
    {
        json.WriteStartObject();
        json.WriteString("path", report.Path);
        json.WriteString("format", report.Format);
        json.WriteNumber("slides", report.Slides);
        json.WriteStartArray("slideSize");
        json.WriteNumberValue(Math.Round(report.Width, 2));
        json.WriteNumberValue(Math.Round(report.Height, 2));
        json.WriteEndArray();
        json.WriteStartArray("hiddenSlides");
        foreach (int number in report.Hidden)
        {
            json.WriteNumberValue(number);
        }

        json.WriteEndArray();
        json.WriteStartArray("slideLayouts");
        foreach (string name in report.SlideLayouts)
        {
            json.WriteStringValue(name);
        }

        json.WriteEndArray();
        json.WriteStartArray("masters");
        foreach (MasterReport master in report.Masters)
        {
            json.WriteStartObject();
            json.WriteString("name", master.Name);
            json.WriteStartArray("layouts");
            foreach ((string name, int slides) in master.Layouts)
            {
                json.WriteStartObject();
                json.WriteString("name", name);
                json.WriteNumber("slides", slides);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteStartArray("fonts");
        foreach (string font in report.Fonts)
        {
            json.WriteStringValue(font);
        }

        json.WriteEndArray();
        json.WriteStartArray("embeddedFonts");
        foreach (string font in report.EmbeddedFonts)
        {
            json.WriteStringValue(font);
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>The slide size in inches and its name when PowerPoint has one, such as 13.33 x 7.5 in (Widescreen).</summary>
    private static string Size(double width, double height)
    {
        string name = (Math.Round(width), Math.Round(height)) switch
        {
            (960, 540) => " (Widescreen)",
            (720, 540) => " (Standard 4:3)",
            (720, 405) => " (16:9)",
            (720, 450) => " (16:10)",
            (540, 720) => " (Standard 4:3, portrait)",
            _ => "",
        };
        return string.Create(CultureInfo.InvariantCulture, $"{width / 72:0.##} x {height / 72:0.##} in{name}");
    }
}
