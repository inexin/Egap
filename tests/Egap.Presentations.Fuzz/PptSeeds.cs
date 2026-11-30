using Egap.Presentations.Tests;

/// <summary>
/// The seed PowerPoint 97-2003 files, written by the tests' writer from [MS-PPT]: two slides with text and a filled
/// rectangle, the same with a second user edit, without the Current User stream, and with summary information.
/// </summary>
internal static class PptSeeds
{
    public static void Write(string folder)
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
    }

    private static PptBuilder Deck()
    {
        PptBuilder builder = new();
        builder.Slides.Add(("First slide", "One\rTwo"));
        builder.Slides.Add(("Second slide", "Three"));
        return builder;
    }
}
