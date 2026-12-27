using System.Diagnostics;
using System.Globalization;
using System.Text;

using Egami.Fonts;
using Egami.Fonts.Substitutes;


namespace Egap.Pdf.Tests.Text;

/// <summary>Reading, searching and replacing text: right-to-left and vertical lines, ligatures, marks and graphics state.</summary>
public sealed class TextFidelityTests
{
    private const string Hebrew = "אבגדהוזחטיכלמנסעפצקרשתםךןףץ ";

    [Fact]
    public void ReplacingRightToLeftTextKeepsItsOrderAndPlace()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, Hebrew);

        // Shown left to right, as content writes a right-to-left line: "עולם" then "שלום".
        PdfPage page = Page(pdf, font, $"BT /F1 10 Tf 100 700 Td {font.Show(Reverse("שלום עולם"))} Tj ET");
        PdfRectangle before = Word(page, "שלום").Box;

        Assert.Single(pdf.ReplaceText("שלום", "אבגד").Replaced);

        Assert.Equal("אבגד עולם", page.ExtractText().Trim());
        Assert.Equal(before.Left, Word(page, "אבגד").Box.Left, 2);
        Assert.Equal(before.Right, Word(page, "אבגד").Box.Right, 2);
    }

    [Fact]
    public void RightToLeftWordsSetApartByGapsStayApart()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, Hebrew);
        PdfPage page = Page(pdf, font, $"BT /F1 10 Tf 100 700 Td [{font.Show(Reverse("עולם"))} -500 {font.Show(Reverse("שלום"))}] TJ ET");

        Assert.Equal(["שלום", "עולם"], page.GetText().Lines.Single().Words.Select(w => w.Text));
    }

    [Theory]
    [InlineData("of", "in", "infice")]
    [InlineData("fic", "X", "ofXe")]
    public void ReplacingPartOfALigatureKeepsItsOtherLetters(string find, string replacement, string expected)
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "oficenX", "\uFB03");
        PdfPage page = Page(pdf, font, $"BT /F1 10 Tf 100 700 Td {font.Show("o\uFB03ce")} Tj ET");

        Assert.Single(pdf.ReplaceText(find, replacement).Replaced);

        Assert.Equal(expected, page.ExtractText().Trim());
    }

    [Theory]
    [InlineData("a\u0301", "x", "xb")]
    [InlineData("b", "y", "a\u0301y")]
    public void ReplacingNextToAMarkOfNoWidthTakesOnlyWhatMatched(string find, string replacement, string expected)
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "abxy\u0301", zeroWidth: "\u0301");
        PdfPage page = Page(pdf, font, $"BT /F1 10 Tf 100 700 Td {font.Show("a\u0301b")} Tj ET");

        Assert.Single(pdf.ReplaceText(find, replacement).Replaced);

        Assert.Equal(expected, page.ExtractText().Trim());
    }

    [Fact]
    public void ARightToLeftPatternReplacesEveryMatchInABlock()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "abcd 20256");
        PdfPage page = Page(pdf, font, $"BT /F1 10 Tf 100 700 Td {font.Show("ab 2025 cd 2025")} Tj ET");

        Assert.Equal(2, pdf.ReplaceText(new System.Text.RegularExpressions.Regex("2025", System.Text.RegularExpressions.RegexOptions.RightToLeft), "2026").Replaced.Count);

        Assert.Equal("ab 2026 cd 2026", page.ExtractText().Trim());
    }

    [Fact]
    public void ReplacingSlantedTextLeavesItsNeighbours()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "Ilinos", width: 250);
        PdfPage page = Page(pdf, font, $"BT /F1 40 Tf 0.707 0.707 -0.707 0.707 100 100 Tm {font.Show("Illinois")} Tj ET");

        Assert.Single(pdf.ReplaceText("no", "in", new PdfFindOptions { MatchCase = true }).Replaced);

        Assert.Equal("Illiinis", page.ExtractText().Trim());
    }

    [Fact]
    public void ZeroWidthMarksGoWithTheirWord()
    {
        using PdfDocument redacted = PdfDocument.Create();
        Characters font = new(redacted, "กินดู", zeroWidth: "ิู");
        PdfPage page = Page(redacted, font, $"BT /F1 10 Tf 100 700 Td {font.Show("นกิ")} Tj 100 0 Td {font.Show("นกิน")} Tj ET");

        redacted.RedactText("นกิ");

        Assert.DoesNotContain('ิ', page.ExtractText());

        using PdfDocument replaced = PdfDocument.Create();
        Characters other = new(replaced, "กินดู", zeroWidth: "ิู");
        PdfPage second = Page(replaced, other, $"BT /F1 10 Tf 100 700 Td {other.Show("กิน")} Tj ET");

        Assert.Single(replaced.ReplaceText("กิน", "นด").Replaced);

        Assert.DoesNotContain('ิ', second.ExtractText());
        Assert.Contains("นด", second.ExtractText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacedTextKeepsItsGraphicsStateAndPlace(bool inForm)
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "DRAFTINL");
        string text = $"q /G1 gs 1 0 0 RG BT /F1 40 Tf 2 Tr 100 100 Td {font.Show("A DRAFT A")} Tj ET Q";
        PdfPage page = Page(pdf, font, inForm ? "q /Fm Do Q" : text);
        PdfDictionary resources = page.Resources!;
        resources["ExtGState"] = new PdfDictionary { ["G1"] = new PdfDictionary { ["ca"] = new PdfReal(0.25) } };
        if (inForm)
        {
            PdfStream form = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Form"),
                ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(612), new PdfInteger(792) },
                ["Matrix"] = new PdfArray { new PdfInteger(1), new PdfInteger(0), new PdfInteger(0), new PdfInteger(1), new PdfReal(7.3), new PdfReal(11.1) },
                ["Resources"] = resources.Clone(),
            });
            form.SetDecodedBytes(Encoding.ASCII.GetBytes(text));
            resources["XObject"] = new PdfDictionary { ["Fm"] = pdf.Objects.Add(form) };
        }

        double before = page.GetText().Glyphs[^1].Origin.X;

        Assert.Single(pdf.ReplaceText("DRAFT", "FINAL").Replaced);

        PdfTextPage after = page.GetText();
        Assert.Equal("A FINAL A", page.ExtractText().Trim());
        Assert.Equal(before, after.Lines.Single().Words[^1].Glyphs[0].Origin.X, 2);
        States states = new();
        states.Walk(page);
        Assert.All(states.Seen, state => Assert.Equal((0.25, 2), state));
    }

    [Fact]
    public void ReplacementInAFallbackFontKeepsASpotColour()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "AB");
        PdfPage page = Page(pdf, font, $"/CS1 cs 1 scn BT /F1 10 Tf 100 700 Td {font.Show("AB")} Tj ET");
        PdfDictionary tint = new()
        {
            ["FunctionType"] = new PdfInteger(2),
            ["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) },
            ["C0"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(0), new PdfInteger(0) },
            ["C1"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(0), new PdfInteger(1) },
            ["N"] = new PdfInteger(1),
        };
        page.Resources!["ColorSpace"] = new PdfDictionary { ["CS1"] = new PdfArray { PdfName.Get("Separation"), PdfName.Get("Black"), PdfName.Get("DeviceCMYK"), tint } };

        Typeface fallback = SubstituteFonts.Find("Helvetica", FontStyle.Normal)!;
        Assert.Single(pdf.ReplaceText("AB", "XY", options: new PdfReplaceOptions { FallbackFont = fallback }).Replaced);

        using MemoryStream saved = new();
        pdf.Save(saved);
        PdfTextGlyph written = page.GetText().Glyphs.Single(g => g.Text == "X");
        Assert.All(written.Color.Components, c => Assert.True(c < 0.3, c.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void AVerticalColumnIsOneLine()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "日本語", encoding: "Identity-V");
        PdfPage page = Page(pdf, font, $"BT /F1 20 Tf 300 700 Td {font.Show("日本語")} Tj ET");

        Assert.Equal("日本語", page.ExtractText().Trim());
        Assert.Single(pdf.FindText("本語"));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void WholeWordSearchSegmentsATextOnce()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Characters font = new(pdf, "กินข้าว", zeroWidth: "ิ้");
        PdfPage page = Page(pdf, font, $"BT /F1 0.1 Tf 1 700 Td {font.Show(string.Concat(Enumerable.Repeat("กินข้าว", 6000)))} Tj ET");

        Stopwatch watch = Stopwatch.StartNew();
        IReadOnlyList<PdfTextMatch> found = pdf.FindText("กิน", new PdfFindOptions { WholeWord = true });

        Assert.Equal(6000, found.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    /// <summary>The fill opacity and rendering mode of every glyph.</summary>
    private sealed class States : PdfContentWalker
    {
        public List<(double Alpha, int Mode)> Seen { get; } = [];

        protected override void OnGlyph(PdfGlyph glyph) => Seen.Add((State.FillAlpha, State.TextRenderMode));
    }

    private static PdfPage Page(PdfDocument pdf, Characters font, string content)
    {
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font.Reference } };
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        return page;
    }

    private static PdfTextWord Word(PdfPage page, string text)
    {
        return page.GetText().Lines.SelectMany(l => l.Words).Single(w => w.Text == text);
    }

    private static string Reverse(string text) => new([.. text.Reverse()]);

    /// <summary>A two-byte Identity font without a program: a code for each character, its text in the ToUnicode map.</summary>
    private sealed class Characters
    {
        private readonly List<string> texts;

        public Characters(PdfDocument pdf, string characters, string? ligature = null, int width = 500, string zeroWidth = "", string encoding = "Identity-H")
        {
            texts = [.. characters.Distinct().Select(c => c.ToString())];
            if (!texts.Contains(" "))
            {
                texts.Add(" ");
            }

            if (ligature is not null)
            {
                texts.Add(ligature);
            }

            StringBuilder map = new("/CIDInit /ProcSet findresource begin 12 dict begin begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
            map.Append(CultureInfo.InvariantCulture, $"{texts.Count} beginbfchar\n");
            PdfArray widths = [];
            for (int i = 0; i < texts.Count; i++)
            {
                map.Append(CultureInfo.InvariantCulture, $"<{i + 1:X4}> <{string.Concat(texts[i].Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)))}>\n");
                widths.Add(new PdfInteger(zeroWidth.Contains(texts[i], StringComparison.Ordinal) ? 0 : width));
            }

            map.Append("endbfchar endcmap end end\n");
            PdfStream toUnicode = new();
            toUnicode.SetDecodedBytes(Encoding.ASCII.GetBytes(map.ToString()));
            PdfDictionary descendant = new()
            {
                ["Type"] = PdfName.Get("Font"),
                ["Subtype"] = PdfName.Get("CIDFontType0"),
                ["BaseFont"] = PdfName.Get("Characters"),
                ["W"] = new PdfArray { new PdfInteger(1), widths },
            };
            Reference = pdf.Objects.Add(new PdfDictionary
            {
                ["Type"] = PdfName.Get("Font"),
                ["Subtype"] = PdfName.Get("Type0"),
                ["BaseFont"] = PdfName.Get("Characters"),
                ["Encoding"] = PdfName.Get(encoding),
                ["DescendantFonts"] = new PdfArray { pdf.Objects.Add(descendant) },
                ["ToUnicode"] = pdf.Objects.Add(toUnicode),
            });
        }

        public PdfReference Reference { get; }

        public string Show(string text)
        {
            StringBuilder hex = new("<");
            foreach (char c in text)
            {
                hex.Append(CultureInfo.InvariantCulture, $"{texts.IndexOf(c.ToString()) + 1:X4}");
            }

            return hex.Append('>').ToString();
        }
    }
}
