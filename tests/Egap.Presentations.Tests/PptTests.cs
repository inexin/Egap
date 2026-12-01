using System.Buffers.Binary;
using System.Globalization;
using System.Xml.Linq;

using Egami;
using Egami.Pixels;

using Egap.Documents;
using Egap.Documents.DrawingML;
using Egap.Documents.Layout;
using Egap.Documents.Office;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>PowerPoint 97-2003 decks (PPT) read into the presentation model: files written here from [MS-PPT], and decks PowerPoint saved.</summary>
public sealed class PptTests
{
    private static readonly SlideRenderOptions Options = new() { Fonts = FontSettings.Portable, Date = new DateTime(2026, 11, 30, 9, 0, 0) };
    private static readonly byte[] Png = Convert.FromBase64String(PptxBuilder.PngBase64);

    private static PptBuilder TwoSlides()
    {
        PptBuilder builder = new();
        builder.Slides.Add(("First slide", "One\rTwo"));
        builder.Slides.Add(("Second slide", "Three"));
        return builder;
    }

    private static string Oracle(string name) => Path.Combine(AppContext.BaseDirectory, "Oracle", "ppt", name);

    private static List<string> Texts(Slide slide) =>
        [.. slide.Shapes.OfType<AutoShape>().Where(s => s.TextBody is { } body && body.Text.Length > 0).Select(s => s.TextBody!.Text)];

    [Fact]
    public void APptLoadsItsSlidesTextAndSize()
    {
        Presentation deck = Presentation.Load(new MemoryStream(TwoSlides().Build()));

        Assert.Equal(PresentationFormat.Pptx, deck.Format);
        Assert.Equal(SlideSize.FromPoints(720, 540), deck.SlideSize);
        Assert.Equal(2, deck.Slides.Count);
        Assert.Equal(["First slide", "One\rTwo"], Texts(deck.Slides[0]));
        Assert.Equal(["Second slide", "Three"], Texts(deck.Slides[1]));
    }

    [Fact]
    public void ShapesKeepTheirPlaceAndFill()
    {
        PptBuilder builder = TwoSlides();
        builder.Fill = 0x00FF00; // green, as a COLORREF
        Slide slide = Presentation.Load(new MemoryStream(builder.Build())).Slides[0];

        ShapeTransform title = slide.Shapes[0].Transform!.Value;
        Assert.Equal((457200, 457200, 9 * 914400), (title.X, title.Y, title.Width));

        // The rectangle from 7.5 to 9.5 inches across and 5.75 to 7 down, at 96 dots an inch.
        using Raster<Rgba8> raster = slide.Render(Options);
        Assert.Equal(new Rgba8(0, 255, 0, 255), raster.Row(610)[810]);
    }

    [Fact]
    public void ADeckSavesAsPptxAndLoadsAgain()
    {
        Presentation deck = Presentation.Load(new MemoryStream(TwoSlides().Build()));
        using MemoryStream saved = new();
        deck.Save(saved);
        Presentation again = Presentation.Load(new MemoryStream(saved.ToArray()));

        Assert.Equal(PresentationFormat.Pptx, again.Format);
        Assert.Equal(["Second slide", "Three"], Texts(again.Slides[1]));
        ArgumentException error = Assert.Throws<ArgumentException>(() => deck.Save(Path.Combine(Path.GetTempPath(), "never.ppt")));
        Assert.Contains("save as .pptx or .odp", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMasterNoSlideUsesListsItsLayoutOnce()
    {
        // A deck without slides: its master gets one blank layout, related and listed once.
        Presentation deck = Presentation.Load(new MemoryStream(new PptBuilder().Build()));
        Assert.Empty(deck.Slides);
        using MemoryStream saved = new();
        deck.Save(saved);

        XDocument master = XDocument.Parse(PptxBuilder.Entry(saved.ToArray(), "ppt/slideMasters/slideMaster1.xml"));
        XNamespace p = "http://schemas.openxmlformats.org/presentationml/2006/main", r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        Assert.Single(master.Descendants(p + "sldLayoutId"));
        XDocument rels = XDocument.Parse(PptxBuilder.Entry(saved.ToArray(), "ppt/slideMasters/_rels/slideMaster1.xml.rels"));
        Assert.Single(rels.Root!.Elements(), e => ((string)e.Attribute("Type")!).EndsWith("/slideLayout", StringComparison.Ordinal));

        Presentation again = Presentation.Load(new MemoryStream(saved.ToArray()));
        Assert.Single(again.SlideMasters[0].Layouts);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(0xFFF0)]
    public void ASegmentArrayWithAnOddElementSizeLoads(int size)
    {
        // Three vertices of a triangle, then segment arrays whose element size is 1, 3 or the 16-bit default: the reader
        // reads what fits and stops at the array's end.
        byte[] vertices = [3, 0, 3, 0, 0xF0, 0xFF, 0, 0, 0, 0, 0x60, 0x54, 0, 0, 0, 0, 0x60, 0x54];
        byte[] segments = [5, 0, 5, 0, (byte)size, (byte)(size >> 8), 0, 0x40, 1, 0, 1, 0, 1, 0x60, 0, 0x80];
        PptBuilder builder = TwoSlides();
        builder.Freeform = (vertices, segments);
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));

        Assert.Equal(3, deck.Slides[0].Shapes.Count);
        using MemoryStream saved = new();
        deck.Save(saved);
        Assert.Equal(2, Presentation.Load(new MemoryStream(saved.ToArray())).Slides.Count);

        // Cut short anywhere, the arrays still load or throw DocumentException.
        for (int cut = 0; cut < segments.Length; cut++)
        {
            builder.Freeform = (vertices, segments[..cut]);
            Exception? error = Record.Exception(() => Presentation.Load(new MemoryStream(builder.Build())));
            Assert.True(error is null or DocumentException, error?.ToString());
        }
    }

    [Fact]
    public void TheNewestUserEditWins()
    {
        PptBuilder builder = TwoSlides();
        builder.Edit = (1, "Second slide, saved again");
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));

        Assert.Equal("First slide", Texts(deck.Slides[0])[0]);
        Assert.Equal("Second slide, saved again", Texts(deck.Slides[1])[0]);

        // Without the Current User stream the last UserEditAtom of the stream leads.
        builder.NoCurrentUser = true;
        Assert.Equal("Second slide, saved again", Texts(Presentation.Load(new MemoryStream(builder.Build())).Slides[1])[0]);
    }

    [Fact]
    public void ATableGroupIsATable()
    {
        PptBuilder builder = TwoSlides();
        builder.Table = true;
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));

        SlideTable table = Assert.Single(deck.Slides[0].Shapes.OfType<GraphicFrame>()).Table!;
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(2, table.Columns.Count);
        Assert.Equal("Head", table.Cell(0, 0).Text);
        Assert.Equal(2, table.Cell(0, 0).ColumnSpan);
        Assert.True(table.Cell(0, 1).IsCoveredHorizontally);
        Assert.Equal(["A", "B"], table.Rows[1].Cells.Select(c => c.Text));

        // The line under the first row is the first row's bottom border and the second's top.
        XElement tcPr = table.Cell(0, 0).Element.Element(PptxNames.A + "tcPr")!;
        Assert.Null(tcPr.Element(PptxNames.A + "lnB")!.Element(PptxNames.A + "noFill"));
        Assert.NotNull(tcPr.Element(PptxNames.A + "lnT")!.Element(PptxNames.A + "noFill"));
        Assert.Null(table.Cell(1, 0).Element.Element(PptxNames.A + "tcPr")!.Element(PptxNames.A + "lnT")!.Element(PptxNames.A + "noFill"));

        // A table is 3000 by 1000 master units, at 288 by 2000.
        ShapeTransform frame = table.Frame.Transform!.Value;
        Assert.Equal((457200, 3175000, 4762500, 1587500), (frame.X, frame.Y, frame.Width, frame.Height));
    }

    [Fact]
    public void SoundsAndMoviesAreTheirPicturesMedia()
    {
        PptBuilder builder = TwoSlides();
        builder.Picture = Png;
        builder.Sound = [.. "RIFF"u8, 4, 0, 0, 0, .. "WAVE"u8];
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));

        // The sound is a part of the deck the picture's audioFile links to; the picture still draws.
        PictureShape picture = Assert.Single(deck.Slides[0].Shapes.OfType<PictureShape>());
        Assert.Equal(Png, picture.GetImageData());
        XElement audio = picture.Element.Descendants(PptxNames.A + "audioFile").Single();
        using MemoryStream saved = new();
        deck.Save(saved);
        using System.IO.Compression.ZipArchive zip = new(new MemoryStream(saved.ToArray()));
        Assert.NotNull(zip.GetEntry("ppt/media/media1.wav"));
        Assert.NotNull(audio.Attribute(PptxNames.R + "link"));

        builder.Sound = null;
        builder.Movie = @"C:\Movies\clip.wmv";
        picture = Assert.Single(Presentation.Load(new MemoryStream(builder.Build())).Slides[0].Shapes.OfType<PictureShape>());
        Assert.NotNull(picture.Element.Descendants(PptxNames.A + "videoFile").SingleOrDefault());
    }

    [Fact]
    public void TimeNodesAreTheSlidesAnimations()
    {
        PptBuilder builder = TwoSlides();
        builder.Animations = true;
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));

        Assert.Empty(deck.Slides[1].Timing.Effects);
        AnimationEffect[] effects = [.. deck.Slides[0].Timing.Effects];
        Assert.Equal(2, effects.Length);
        Assert.Equal(new AnimationEffect(3, AnimationClass.Entrance, 10, 0, AnimationTrigger.OnClick, 0, 500, null), effects[0]);
        Assert.Equal(new AnimationEffect(4, AnimationClass.Emphasis, 8, 0, AnimationTrigger.WithPrevious, 0, 2000, null), effects[1]);

        // The tree as PowerPoint writes it in a .pptx: the main sequence's conditions, the text range, the behaviours.
        XElement timing = deck.Slides[0].Xml.Root!.Element(PptxNames.P + "timing")!;
        XNamespace p = PptxNames.P;
        XElement seq = timing.Descendants(p + "seq").Single();
        Assert.Equal(("1", "seek"), ((string?)seq.Attribute("concurrent"), (string?)seq.Attribute("nextAc")));
        Assert.Equal("onNext", (string?)seq.Element(p + "nextCondLst")!.Element(p + "cond")!.Attribute("evt"));
        Assert.NotNull(seq.Element(p + "prevCondLst")!.Descendants(p + "sldTgt").SingleOrDefault());
        Assert.Equal("indefinite", (string?)seq.Descendants(p + "cond").First(c => c.Parent!.Name == p + "stCondLst").Attribute("delay"));
        Assert.Equal("visible", (string?)timing.Descendants(p + "set").Single().Descendants(p + "strVal").Single().Attribute("val"));
        Assert.Equal("style.visibility", timing.Descendants(p + "attrName").Single().Value);
        XElement range = timing.Descendants(p + "charRg").First();
        Assert.Equal(("0", "5"), ((string?)range.Attribute("st"), (string?)range.Attribute("end")));
        Assert.Equal(("in", "fade"), ((string?)timing.Descendants(p + "animEffect").Single().Attribute("transition"), (string?)timing.Descendants(p + "animEffect").Single().Attribute("filter")));
        Assert.Equal("21600000", (string?)timing.Descendants(p + "animRot").Single().Attribute("by"));
        Assert.Equal("50000", (string?)timing.Descendants(p + "cTn").Single(n => (string?)n.Attribute("presetID") == "8").Attribute("decel"));
        XElement build = timing.Element(p + "bldLst")!.Element(p + "bldP")!;
        Assert.Equal(("3", "p", "1"), ((string?)build.Attribute("spid"), (string?)build.Attribute("build"), (string?)build.Attribute("bldLvl")));
        Assert.Equal(Enumerable.Range(1, 9).Select(i => i.ToString(CultureInfo.InvariantCulture)), timing.Descendants(p + "cTn").Select(n => (string)n.Attribute("id")!));
    }

    [Fact]
    public void APictureAndTheSummaryInformationAreRead()
    {
        PptBuilder builder = TwoSlides();
        builder.Picture = Png;
        builder.Title = "Plain deck";
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));

        Assert.Equal(Png, Assert.Single(deck.Slides[0].Shapes.OfType<PictureShape>()).GetImageData());
        Assert.Equal("Plain deck", deck.Properties.Title);
    }

    [Theory]
    [InlineData(128, false)]
    [InlineData(40, false)]
    [InlineData(56, true)]
    public void AnEncryptedPptLoadsWithItsPassword(int keyBits, bool clearProperties)
    {
        PptBuilder builder = TwoSlides();
        builder.Password = "Locké 1";
        builder.KeyBits = keyBits;
        builder.ClearProperties = clearProperties;
        builder.Picture = Png;
        builder.Title = "Locked deck";
        byte[] file = builder.Build();

        Presentation deck = Presentation.Load(new MemoryStream(file), new PresentationLoadOptions { Password = "Locké 1" });
        Assert.Equal(["First slide", "One\rTwo"], Texts(deck.Slides[0]));
        Assert.Equal(["Second slide", "Three"], Texts(deck.Slides[1]));
        Assert.Equal(Png, Assert.Single(deck.Slides[0].Shapes.OfType<PictureShape>()).GetImageData());
        Assert.Equal("Locked deck", deck.Properties.Title);

        // Saved, the deck is a plain PPTX.
        using MemoryStream saved = new();
        deck.Save(saved);
        Assert.Equal(2, Presentation.Load(new MemoryStream(saved.ToArray())).Slides.Count);
    }

    [Fact]
    public void AnEncryptedPptNeedsTheRightPassword()
    {
        PptBuilder builder = TwoSlides();
        builder.Password = "secret";
        byte[] file = builder.Build();

        DocumentPasswordException missing = Assert.Throws<DocumentPasswordException>(() => Presentation.Load(new MemoryStream(file)));
        Assert.False(missing.WrongPassword);
        DocumentPasswordException wrong = Assert.Throws<DocumentPasswordException>(() => Presentation.Load(new MemoryStream(file), new PresentationLoadOptions { Password = "Secret" }));
        Assert.True(wrong.WrongPassword);

        Assert.Equal(DocumentFormatKind.Ppt, Document.Identify(new MemoryStream(file)));
        Assert.True(Document.IsEncrypted(new MemoryStream(file)));
        Assert.False(Document.IsEncrypted(new MemoryStream(TwoSlides().Build())));
    }

    [Fact]
    public void AnEncryptedTokenWithoutAnEncryptionHeaderIsDamage()
    {
        // The Current User stream says the file is encrypted, but no user edit names a CryptSession10Container.
        PptBuilder builder = TwoSlides();
        builder.Encrypted = true;
        DocumentException error = Assert.Throws<DocumentException>(() => Presentation.Load(new MemoryStream(builder.Build())));
        Assert.Contains("CryptSession10Container", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DamagedEncryptedFilesThrowOnlyDocumentExceptions()
    {
        PptBuilder builder = TwoSlides();
        builder.Password = "secret";
        builder.Picture = Png;
        builder.Title = "Locked deck";
        byte[] good = builder.Build();
        CompoundFile compound = CompoundFile.Read(new MemoryStream(good), new DocumentLimits());
        string[] names = ["PowerPoint Document", "Pictures", "EncryptedSummary"];
        byte[][] streams = [.. names.Select(name => compound.ReadStream(name)!)];
        Random random = new(7);
        for (int round = 0; round < 300; round++)
        {
            int which = round % streams.Length;
            byte[] damaged = [.. streams[which]];
            for (int n = 0; n < 1 + (round % 4); n++)
            {
                damaged[random.Next(damaged.Length)] ^= (byte)random.Next(1, 256);
            }

            List<(string, byte[])> entries = [.. names.Select((name, i) => (name, i == which ? damaged : streams[i])), ("Current User", compound.ReadStream("Current User")!)];
            using MemoryStream file = new();
            CompoundFileWriter.Write(file, entries);
            Exception? error = Record.Exception(() => Presentation.Load(new MemoryStream(file.ToArray()), new PresentationLoadOptions { Password = "secret" }));
            Assert.True(error is null or DocumentException, error?.ToString());
        }
    }

    [Fact]
    public void DamagedFilesThrowOnlyDocumentExceptions()
    {
        byte[] good = TwoSlides().Build();
        using MemoryStream compound = new(good);
        byte[] stream = CompoundFile.Read(compound, new DocumentLimits()).ReadStream("PowerPoint Document")!;
        Random random = new(17);
        for (int i = 0; i < 200; i++)
        {
            byte[] damaged = (byte[])stream.Clone();
            for (int j = 0; j < 8; j++)
            {
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            }

            byte[] cut = damaged[..random.Next(damaged.Length)];
            foreach (byte[] body in new[] { damaged, cut })
            {
                using MemoryStream file = new();
                CompoundFileWriter.Write(file, [("PowerPoint Document", body)]);
                try
                {
                    Presentation deck = Presentation.Load(new MemoryStream(file.ToArray()));
                    foreach (Slide slide in deck.Slides)
                    {
                        _ = Texts(slide);
                    }
                }
                catch (DocumentException)
                {
                }
            }
        }
    }

    [Fact]
    public void DocumentKnowsAPptAndLoadsIt()
    {
        byte[] bytes = TwoSlides().Build();
        Assert.Equal(DocumentFormatKind.Ppt, Document.Identify(new MemoryStream(bytes)));
        Assert.Equal(DocumentFormatKind.Ppt, Document.Identify(new MemoryStream(bytes), "talk.ppt"));

        PresentationDocument.Register();
        Document document = Document.Load(new MemoryStream(bytes));
        Assert.Equal(DocumentFormatKind.Ppt, document.SourceFormat);
        List<string> text = [.. document.Sections.SelectMany(s => s.Body.Paragraphs).Select(p => p.GetText())];
        Assert.Contains("First slide", text);
        Assert.Contains("Three", text);
    }

    [Fact]
    public void APowerPointDeckLoadsWithTitlesBodiesNumbersAndNotes()
    {
        Presentation deck = Presentation.Load(Oracle("d-text.ppt"));

        Assert.Equal(7, deck.Slides.Count);
        Assert.Equal(SlideSize.FromPoints(960, 540), deck.SlideSize);
        AutoShape title = Assert.IsType<AutoShape>(deck.Slides[0].Shapes[0]);
        Assert.Equal("Quarterly business review", title.TextBody!.Text);
        Assert.Equal(PlaceholderType.CenteredTitle, title.Placeholder!.Type);

        // Slide 3 numbers its points 1., 2., 3. (the PowerPoint 2000 extension's autonumber scheme).
        AutoShape steps = deck.Slides[2].Shapes.OfType<AutoShape>().Single(s => s.TextBody?.Text.StartsWith("Plan", StringComparison.Ordinal) == true);
        Assert.Equal("Plan the launch\rTrain the team\rShip the product", steps.TextBody!.Text);
        Assert.Contains("buAutoNum", steps.TextBody.Paragraphs[0].Element.ToString(), StringComparison.Ordinal);
        Assert.Contains("arabicPeriod", steps.TextBody.Paragraphs[0].Element.ToString(), StringComparison.Ordinal);

        Assert.Equal("Presentation", deck.Properties.Title);
        Assert.NotNull(deck.Slides[6].NotesText);
    }

    [Fact]
    public void HiddenSlidesNotesAndLinksComeThrough()
    {
        Presentation deck = Presentation.Load(Oracle("b4-notes.ppt"));

        Assert.Equal(6, deck.Slides.Count);
        Assert.True(deck.Slides[4].Hidden);
        Assert.False(deck.Slides[0].Hidden);
        Assert.False(string.IsNullOrEmpty(deck.Slides[0].NotesText));
    }

    [Fact]
    public void TheBinaryRecordsAloneGiveTheSameSlides()
    {
        Presentation withRoundTrip = Presentation.Load(Oracle("d-text.ppt"));
        Presentation binary;
        Ppt.PptShapes.UseRoundTrip = false;
        try
        {
            binary = Presentation.Load(Oracle("d-text.ppt"));
        }
        finally
        {
            Ppt.PptShapes.UseRoundTrip = true;
        }

        Assert.Equal(withRoundTrip.Slides.Count, binary.Slides.Count);
        for (int i = 0; i < binary.Slides.Count; i++)
        {
            Assert.Equal(Texts(withRoundTrip.Slides[i]).Where(t => !t.Contains('_', StringComparison.Ordinal)), Texts(binary.Slides[i]).Where(t => !t.Contains('_', StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void PropertySetsReadStringsNumbersAndTimes()
    {
        using FileStream file = File.OpenRead(Oracle("d-text.ppt"));
        CompoundFile compound = CompoundFile.Read(file, new DocumentLimits());
        Dictionary<int, object> properties = OlePropertySet.Read(compound.ReadStream("\u0005SummaryInformation"));

        Assert.Equal("Presentation", properties[OlePropertySet.Title]);
        Assert.Equal("Egap fixtures", properties[OlePropertySet.LastAuthor]);
        Assert.IsType<DateTime>(properties[OlePropertySet.Created]);
        Assert.Empty(OlePropertySet.Read([1, 2, 3]));
        Assert.Empty(OlePropertySet.Read(null));
    }

    [Fact]
    public void DamagedSummaryInformationLoadsWithoutIt()
    {
        PptBuilder builder = TwoSlides();
        builder.Title = "Summary";
        Assert.Equal("Summary", Presentation.Load(new MemoryStream(builder.Build())).Properties.Title);

        // The property set's offset (byte 44) and a property's offset far past the stream, up to where adding to them
        // would wrap: the deck loads, without the properties they lead to.
        byte[] good = PptBuilder.Summary("Summary");
        foreach ((int at, uint value) in (ReadOnlySpan<(int, uint)>)[(44, 0xFFFFFFFF), (44, 0x7FFFFFFF), (44, 0x7FFFFFF9), (48 + 20, 0x7FFFFFFD), (48 + 20, 0xFFFFFFFF), (48 + 12, 0x7FFFFFFE), (48 + 36, 0x7FFFFFFF)])
        {
            byte[] damaged = [.. good];
            BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(at), value);
            Assert.True(Presentation.Load(new MemoryStream(WithSummary(damaged))).Properties.Title is null or "Summary");
        }

        // Every byte changed in turn: the deck loads or throws DocumentException.
        for (int i = 0; i < good.Length; i++)
        {
            byte[] damaged = [.. good];
            damaged[i] ^= 0xFF;
            Exception? error = Record.Exception(() => Presentation.Load(new MemoryStream(WithSummary(damaged))));
            Assert.True(error is null or DocumentException, error?.ToString());
        }

        static byte[] WithSummary(byte[] summary)
        {
            CompoundFile compound = CompoundFile.Read(new MemoryStream(TwoSlides().Build()), new DocumentLimits());
            using MemoryStream file = new();
            CompoundFileWriter.Write(file, [("PowerPoint Document", compound.ReadStream("PowerPoint Document")!), ("Current User", compound.ReadStream("Current User")!), ("\u0005SummaryInformation", summary)]);
            return file.ToArray();
        }
    }

    [Fact]
    public void PatternBitsFindTheirPreset()
    {
        byte[] percent50 = [0b10101010, 0b01010101, 0b10101010, 0b01010101, 0b10101010, 0b01010101, 0b10101010, 0b01010101];
        Assert.Equal("pct50", DrawingPatterns.Find(percent50));

        // Shifted by a row and a column, and with a bit wrong, it is still found.
        byte[] cross = [0b00010000, 0b00010000, 0b00010000, 0b11111111, 0b00010000, 0b00010000, 0b00010000, 0b00010001];
        Assert.NotNull(DrawingPatterns.Find(cross));
        Assert.Null(DrawingPatterns.Find([1, 2]));
    }
}
