using Egap.Presentations.Tests;

/// <summary>
/// The seed PowerPoint 97-2003 files, written by the tests' writer from [MS-PPT]: two slides with text and a filled
/// rectangle, the same with a second user edit, without the Current User stream, and with summary information; and
/// encrypted ones (RC4 CryptoAPI, 128 and 40-bit keys) with a picture and the summary information, encrypted or in clear.
/// </summary>
internal static class PptSeeds
{
    public static void Write(string folder, string password)
    {
        string ppt = Path.Combine(folder, "ppt");
        Directory.CreateDirectory(ppt);
        File.WriteAllBytes(Path.Combine(ppt, "own-two-slides.ppt"), Deck().Build());

        PptBuilder edited = Deck();
        edited.Edit = (1, "Saved again");
        File.WriteAllBytes(Path.Combine(ppt, "own-edited.ppt"), edited.Build());

        PptBuilder noUser = Deck();
        noUser.NoCurrentUser = true;
        File.WriteAllBytes(Path.Combine(ppt, "own-no-current-user.ppt"), noUser.Build());

        PptBuilder summary = Deck();
        summary.Title = "Seed";
        File.WriteAllBytes(Path.Combine(ppt, "own-summary.ppt"), summary.Build());

        PptBuilder features = Deck();
        features.Animations = true;
        features.Table = true;
        File.WriteAllBytes(Path.Combine(ppt, "own-animations-table.ppt"), features.Build());

        string encrypted = Path.Combine(folder, "ppt-encrypted");
        Directory.CreateDirectory(encrypted);
        foreach ((string name, int keyBits, bool clear) in (ReadOnlySpan<(string, int, bool)>)[("own-rc4-128.ppt", 128, false), ("own-rc4-40.ppt", 40, false), ("own-rc4-clear-properties.ppt", 128, true)])
        {
            PptBuilder locked = Deck();
            locked.Password = password;
            locked.KeyBits = keyBits;
            locked.ClearProperties = clear;
            locked.Picture = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
            locked.Title = "Seed";
            File.WriteAllBytes(Path.Combine(encrypted, name), locked.Build());
        }
    }

    private static PptBuilder Deck()
    {
        PptBuilder builder = new();
        builder.Slides.Add(("First slide", "One\rTwo"));
        builder.Slides.Add(("Second slide", "Three"));
        return builder;
    }
}
