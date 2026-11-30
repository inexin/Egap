using System.CommandLine;
using System.Globalization;

using Egap.Pdf;

namespace Egap.Cli.Host;

/// <summary>
/// The optimize settings <c>egap optimize</c> and <c>egap convert</c> share: a preset (lossless, print, ebook, screen) and
/// the switches that change it, each read the same way in both. <c>convert</c> names the preset <c>--optimize</c> and takes
/// only the preset, <c>--image-dpi</c> and <c>--jpeg-quality</c>.
/// </summary>
internal sealed class OptimizeOptions
{
    /// <summary>The options of <c>egap optimize</c>.</summary>
    public static OptimizeOptions ForOptimize() => new("--preset", "lossless (the default), print, ebook or screen.", "--image-resolution", "--image-dpi");

    /// <summary>The options of <c>egap convert</c>.</summary>
    public static OptimizeOptions ForConvert() => new(
        "--optimize", "To PDF: make the file smaller with an egap optimize preset, lossless, print (300 dpi), ebook (150 dpi) or screen (96 dpi); images are written once, at the size they are shown.",
        "--image-dpi", "--image-resolution");

    private OptimizeOptions(string preset, string presetDescription, string resolution, string resolutionAlias)
    {
        Preset = new(preset) { Description = presetDescription, HelpName = "preset" };
        Resolution = new(resolution, resolutionAlias) { Description = "Downsample images above this many pixels per inch.", HelpName = "ppi" };
    }

    public Option<string?> Preset { get; }

    public Option<double?> Resolution { get; }

    public Option<double?> Threshold { get; } = new("--downsample-threshold") { Description = "Downsample only images more than this many times the target resolution, such as 1.5.", HelpName = "factor" };

    public Option<int?> Quality { get; } = new("--jpeg-quality") { Description = "JPEG quality for recompressed images, 1 to 100.", HelpName = "quality" };

    public Option<bool?> Lossy { get; } = new("--lossy-images") { Description = "Allow lossy recompression of images (true or false)." };

    public Option<bool?> Images { get; } = new("--optimize-images") { Description = "Recompress and downsample images (true or false)." };

    public Option<bool?> Fonts { get; } = new("--subset-fonts") { Description = "Keep only the glyphs used of embedded fonts (true or false)." };

    public Option<bool?> Duplicates { get; } = new("--merge-duplicates") { Description = "Store identical images, fonts and other streams once (true or false)." };

    public Option<bool?> Thumbnails { get; } = new("--remove-thumbnails") { Description = "Remove page thumbnails (true or false)." };

    public Option<bool?> Private { get; } = new("--remove-private-data") { Description = "Remove private application data (true or false)." };

    public Option<bool?> Empty { get; } = new("--remove-empty-content") { Description = "Remove content streams that draw nothing (true or false)." };

    /// <summary>Adds every option, for <c>egap optimize</c>.</summary>
    public void AddAll(Command command)
    {
        foreach (Option option in (Option[])[Preset, Resolution, Threshold, Quality, Lossy, Images, Fonts, Duplicates, Thumbnails, Private, Empty])
        {
            command.Options.Add(option);
        }
    }

    /// <summary>Adds the preset, the resolution and the quality, for <c>egap convert</c>.</summary>
    public void AddPresetOnly(Command command)
    {
        foreach (Option option in (Option[])[Preset, Resolution, Quality])
        {
            command.Options.Add(option);
        }
    }

    /// <summary>
    /// The settings given; with <paramref name="presetRequired"/>, null when no preset was given, and a usage error when
    /// a setting was given without one.
    /// </summary>
    public PdfOptimizeOptions? Build(ParseResult result, bool presetRequired)
    {
        string? preset = result.GetValue(Preset);
        if (presetRequired && preset is null)
        {
            if (result.GetValue(Resolution) is not null || result.GetValue(Quality) is not null)
            {
                throw new UsageException($"{Resolution.Name} and {Quality.Name} go with {Preset.Name}, such as {Preset.Name} ebook {Resolution.Name} 120.");
            }

            return null;
        }

        PdfOptimizeOptions options = preset switch
        {
            null or "lossless" => PdfOptimizeOptions.Lossless,
            "print" => PdfOptimizeOptions.Print,
            "ebook" => PdfOptimizeOptions.Ebook,
            "screen" => PdfOptimizeOptions.Screen,
            string other => throw new UsageException($"{Preset.Name} '{other}' is not lossless, print, ebook or screen."),
        };
        if (result.GetValue(Quality) is int quality && quality is < 1 or > 100)
        {
            throw new UsageException($"{Quality.Name} runs from 1 to 100.");
        }

        if (result.GetValue(Resolution) is double resolution && !(resolution > 0 && double.IsFinite(resolution)))
        {
            throw new UsageException($"{Resolution.Name} must be above 0, such as 150.");
        }

        return options with
        {
            ImageResolution = result.GetValue(Resolution) ?? options.ImageResolution,
            DownsampleThreshold = result.GetValue(Threshold) ?? options.DownsampleThreshold,
            JpegQuality = result.GetValue(Quality) ?? options.JpegQuality,
            LossyImages = result.GetValue(Lossy) ?? options.LossyImages,
            OptimizeImages = result.GetValue(Images) ?? options.OptimizeImages,
            SubsetFonts = result.GetValue(Fonts) ?? options.SubsetFonts,
            MergeDuplicates = result.GetValue(Duplicates) ?? options.MergeDuplicates,
            RemoveThumbnails = result.GetValue(Thumbnails) ?? options.RemoveThumbnails,
            RemovePrivateData = result.GetValue(Private) ?? options.RemovePrivateData,
            RemoveEmptyContent = result.GetValue(Empty) ?? options.RemoveEmptyContent,
        };
    }

    /// <summary>The line egap prints for a report: bytes before and after, images and fonts.</summary>
    public static string Summary(string file, PdfOptimizeReport report)
    {
        return $"{file}: {report.BytesBefore.ToString(CultureInfo.InvariantCulture)} to {report.BytesAfter.ToString(CultureInfo.InvariantCulture)} bytes, {report.Images.Count} images recompressed, {report.Savings.FontsSubset} fonts subset";
    }
}
