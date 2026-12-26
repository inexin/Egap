using System.Xml.Linq;

using Egami.Fonts;
using Egami.Fonts.Substitutes;

using Egap.Documents.OfficeMath;
using Egap.Documents.Pdf;

namespace Egap.Documents.Tests;

/// <summary>
/// Equations of unusual size, shape or text: the work stays in proportion to the equation, nesting is limited, text is cleaned
/// where MathML cannot hold it, and nothing the equation shows is lost on the way.
/// </summary>
public sealed class OfficeMathShapeTests
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static readonly Typeface Stix = SubstituteFonts.Find("Cambria Math", FontStyle.Normal)!;

    private static readonly XNamespace Mml = "http://www.w3.org/1998/Math/MathML";

    private static string Run(string text) => $"<m:r><m:t>{text}</m:t></m:r>";

    private static MathNode Tree(string content) => Omml.Read(Zone(content));

    private static XElement Zone(string content) => XElement.Parse(
        $"<m:oMath xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" xmlns:w=\"{W}\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\">{content}</m:oMath>");

    private static MathNode MathML(string content) => MathMLReader.Read(XElement.Parse($"<math xmlns=\"{Mml}\">{content}</math>"));

    private static MathBox Layout(MathNode node, float maxWidth = float.PositiveInfinity) =>
        new MathLayout(Stix, Stix.Math!, MathSettings.Default, 10).Zone((MathZone)node, display: true, maxWidth);

    private static string Rtf(string math) => "{\\rtf1 {\\mmath{\\*\\moMath" + math + "}}\\par}";

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void Ends(Action action, int seconds) =>
        Assert.True(Task.Run(action).Wait(TimeSpan.FromSeconds(seconds)), "The work did not end in time.");

    [Fact]
    public void BreakingALineMeasuresItOnce()
    {
        MathNode zone = Tree(Run("a+" + string.Concat(Enumerable.Repeat("&amp;", 8000))) + Run(new string('b', 200)));
        Layout(Tree(Run("a+b")), 100);

        long allocated = Allocated(() => Layout(zone, 100));

        Assert.True(allocated < 30_000_000, $"{allocated:N0} bytes");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AnArgumentSizeOutsideItsRangeCountsAsTheNearestOne()
    {
        static string Fraction(int argSz) =>
            $"<m:f><m:num><m:argPr><m:argSz m:val=\"{argSz}\"/></m:argPr>{Run("a")}</m:num><m:den><m:argPr><m:argSz m:val=\"{argSz}\"/></m:argPr>{Run("b")}</m:den></m:f>";

        Ends(
            () =>
            {
                foreach ((int far, int near) in new[] { (int.MinValue, -2), (int.MaxValue, 2) })
                {
                    MathBox box = Layout(Tree(string.Concat(Enumerable.Repeat(Fraction(far), 10))));
                    MathBox expected = Layout(Tree(string.Concat(Enumerable.Repeat(Fraction(near), 10))));
                    Assert.Equal(expected.Width, box.Width);
                    Assert.Equal(expected.Height, box.Height);
                }
            },
            10);
    }

    [Theory]
    [InlineData("{\\md{\\mdPr{\\mbegChr \\u-10187?}}{\\me{\\mr a}}}")]
    [InlineData("{\\mnary{\\mnaryPr{\\mchr \\u-10187?}}{\\msub}{\\msup}{\\me{\\mr a}}}")]
    [InlineData("{\\macc{\\maccPr{\\mchr \\u-10187?}}{\\me{\\mr a}}}")]
    [InlineData("{\\mgroupChr{\\mgroupChrPr{\\mchr \\u-10187?}}{\\me{\\mr a}}}")]
    [InlineData("{\\mr \\u-10187?}")]
    [InlineData("{\\mr a\\'01}")]
    public void UnpairedSurrogatesAndControlCharactersDoNotStopLayoutOrSaving(string math)
    {
        Document document = RtfFormat.Parse(Rtf(math));

        Assert.NotEmpty(document.Layout().Pages);
        Assert.All(document.Descendants().OfType<Island>(), i => Assert.NotNull(MathMLWriter.ToText(MathIslands.Tree(i)!)));
        DocxFormat.Save(document, Stream.Null);
        PdfExport.SaveAsPdf(document, Stream.Null, new PdfExportOptions { Tagged = true });
    }

    [Theory]
    [InlineData("begChr", "Delimiter")]
    [InlineData("chr", "Nary")]
    [InlineData("chr", "Accent")]
    [InlineData("chr", "GroupCharacter")]
    public void AnUnpairedSurrogateAsAnObjectsCharacterLaysOutAndWrites(string property, string kind)
    {
        MathProperties properties = new();
        properties.Items.Add(new MathProperty(property, "\uD835"));
        MathObject obj = new(Enum.Parse<MathKind>(kind)) { Properties = properties };
        obj.Arguments.Add(("e", new MathRow()));
        MathZone zone = new(new MathRow([obj]));

        Assert.True(Layout(zone).Width >= 0);
        Assert.Contains("math", MathMLWriter.ToText(zone), StringComparison.Ordinal);
    }

    [Fact]
    public void ALongTextIsNotCutInsideASurrogatePair()
    {
        MathNode node = MathML($"<mtext>{new string('a', 1023)}\U0001D400b</mtext>");

        Assert.Contains(new string('a', 1023), MathMLWriter.ToText(node), StringComparison.Ordinal);
    }

    [Fact]
    public void TextMathMLCannotHoldIsCleaned()
    {
        MathRun run = new();
        run.Content.Add("a\u0001\uD835\U0001D465\uFFFF");

        string text = MathMLWriter.ToText(new MathZone(new MathRow([run])));

        Assert.Equal("a\uFFFD\U0001D465", string.Concat(XElement.Parse(text).Descendants().Where(e => !e.HasElements).Select(e => e.Value)));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AWideMatrixWithManyEmptyRowsLaysOutInProportionToItsCells()
    {
        MathObject matrix = new(MathKind.Matrix);
        matrix.Rows.Add([.. Enumerable.Range(0, 100_000).Select(_ => new MathRow())]);
        matrix.Rows.AddRange(Enumerable.Range(0, 100_000).Select(_ => new List<MathRow>()));

        Ends(() => Layout(new MathZone(new MathRow([matrix]))), 10);
    }

    [Fact]
    public void NestedFencesInOneRowStopAtTheNestingLimit()
    {
        MathZone zone = (MathZone)MathML(
            string.Concat(Enumerable.Repeat("<mo>(</mo>", 200)) + "<mi>x</mi>" + string.Concat(Enumerable.Repeat("<mo>)</mo>", 200)));

        static int Depth(MathRow row) => row.Items.OfType<MathObject>().Select(o => 1 + o.Arguments.Max(a => Depth(a.Row))).DefaultIfEmpty(0).Max();

        Assert.InRange(Depth(zone.Content), 32, 64);
        string text = UnicodeMath.Write(zone);
        Assert.Equal(200, text.Count(c => c == '('));
        Assert.Equal(200, text.Count(c => c == ')'));
        Assert.Contains("x", text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyFencesWithoutAPartnerReadInProportionToTheirNumber()
    {
        XElement math = XElement.Parse($"<math xmlns=\"{Mml}\">{string.Concat(Enumerable.Repeat("<mo>(</mo>", 60_000))}</math>");

        Ends(() => Assert.Equal(60_000, ((MathZone)MathMLReader.Read(math)).Content.Items.Count), 10);
    }

    [Fact]
    public void FencesStillPairInNestedAndAdjacentGroups()
    {
        Assert.Equal("(a[b]c)+{d}+(e", UnicodeMath.Write(MathML(
            "<mo>(</mo><mi>a</mi><mo>[</mo><mi>b</mi><mo>]</mo><mi>c</mi><mo>)</mo><mo>+</mo><mo>{</mo><mi>d</mi><mo>}</mo><mo>+</mo><mo>(</mo><mi>e</mi>")));
    }

    [Fact]
    public void ShortRowsOfAVeryRaggedTableStayShort()
    {
        string table = $"<mtable><mtr>{string.Concat(Enumerable.Repeat("<mtd/>", 100))}</mtr>{string.Concat(Enumerable.Repeat("<mtr/>", 999))}</mtable>";

        MathObject ragged = (MathObject)((MathZone)MathML(table)).Content.Items[0];
        MathObject small = (MathObject)((MathZone)MathML("<mtable><mtr><mtd/><mtd/></mtr><mtr><mtd/></mtr></mtable>")).Content.Items[0];

        Assert.Equal(1000, ragged.Rows.Count);
        Assert.Equal(100 + 999, ragged.Rows.Sum(r => r.Count));
        Assert.All(small.Rows, r => Assert.Equal(2, r.Count));
        // Office Math has no row without a cell.
        XElement omml = Omml.Write(new MathZone(new MathRow([ragged])));
        Assert.All(omml.Descendants().Where(e => e.Name.LocalName == "mr"), r => Assert.NotEmpty(r.Elements()));
    }

    [Theory]
    [InlineData("\U0001D7CF", "\U0001D7CF")]
    [InlineData("\U0001D7CF\U0001D7D0.5", "\U0001D7CF\U0001D7D0.5")]
    [InlineData("1.\U0001D7CF", "1.\U0001D7CF")]
    public void DigitsOutsideTheBasicPlaneWriteAsOneNumber(string text, string number)
    {
        MathRun run = new();
        run.Content.Add(text);

        XElement written = Assert.Single(MathMLWriter.Run(run).Take(10));

        Assert.Equal(Mml + "mn", written.Name);
        Assert.Equal(number, written.Value);
    }

    [Fact]
    public void AlignmentPointsAreNotWrittenAsAmpersandsAndReadBack()
    {
        MathNode zone = Tree($"<m:eqArr><m:e>{Run("x&amp;=1")}</m:e><m:e>{Run("y&amp;=2")}</m:e></m:eqArr>{Run("a&amp;b")}");

        XElement math = MathMLWriter.Write(zone);

        Assert.DoesNotContain(math.Descendants(), e => e.Value == "&");
        Assert.Equal(2, math.Descendants(Mml + "maligngroup").Count());
        Assert.Equal("\u2588(x&=1@y&=2)ab", UnicodeMath.Write(MathMLReader.Read(math)));
    }

    [Theory]
    [InlineData("<w:ins w:id=\"1\" w:author=\"A\">{0}</w:ins>")]
    [InlineData("<w:moveTo w:id=\"1\" w:author=\"A\">{0}</w:moveTo>")]
    [InlineData("<w:hyperlink w:anchor=\"q\">{0}</w:hyperlink>")]
    [InlineData("<w:smartTag w:element=\"x\">{0}</w:smartTag>")]
    [InlineData("<w:customXml w:element=\"x\">{0}</w:customXml>")]
    [InlineData("<w:sdt><w:sdtPr/><w:sdtContent>{0}</w:sdtContent></w:sdt>")]
    [InlineData("<mc:AlternateContent><mc:Choice Requires=\"w14\">{0}</mc:Choice><mc:Fallback><m:r><m:t>?</m:t></m:r></mc:Fallback></mc:AlternateContent>")]
    [InlineData("<w:ins w:id=\"1\" w:author=\"A\"><w:hyperlink w:anchor=\"q\">{0}</w:hyperlink></w:ins>")]
    public void ContentInsideAWrapperIsShownAndWrittenBack(string wrapper)
    {
        XElement source = Zone(Run("a") + string.Format(System.Globalization.CultureInfo.InvariantCulture, wrapper, Run("+b")));
        MathNode zone = Omml.Read(source);

        Assert.Equal("a+b", UnicodeMath.Write(zone));
        Assert.Equal(Layout(Tree(Run("a+b"))).Width, Layout(zone).Width, 0.01f);
        Assert.Equal(["a", "+", "b"], MathMLWriter.Write(zone).Descendants().Where(e => !e.HasElements).Select(e => e.Value.Replace("\U0001D44E", "a", StringComparison.Ordinal)));
        XElement written = Omml.Write(zone);
        Assert.Equal(source.Elements().Count(), written.Elements().Count());
        Assert.All(source.Elements().Zip(written.Elements()), pair => Assert.True(XNode.DeepEquals(pair.First, pair.Second), pair.Second.ToString()));
    }

    [Fact]
    public void DeletedContentStaysOutAndAnInsertedEquationStaysIn()
    {
        Assert.Equal("a", UnicodeMath.Write(Tree(Run("a") + $"<w:del w:id=\"1\" w:author=\"A\">{Run("+b")}</w:del>")));

        MathNode paragraph = Omml.Read(XElement.Parse(
            $"<m:oMathPara xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" xmlns:w=\"{W}\"><m:oMath>{Run("a=b")}</m:oMath><w:ins w:id=\"1\" w:author=\"A\"><m:oMath>{Run("c=d")}</m:oMath></w:ins></m:oMathPara>"));

        Assert.Equal("a=b\nc=d", UnicodeMath.Write(paragraph));
        Assert.Equal(2, new MathLayout(Stix, Stix.Math!, MathSettings.Default, 10).Lines((MathParagraph)paragraph).Count);
        Assert.Equal(2, MathMLWriter.Write(paragraph).Descendants(Mml + "mtr").Count());
    }

    [Theory]
    [InlineData("{\\mr ", "}")]
    [InlineData("{\\me ", "}")]
    [InlineData("{\\md{\\mdPr{\\mbegChr ", "}}{\\me{\\mr a}}}")]
    public void RtfMathTextInManyPiecesIsJoinedOnce(string before, string after)
    {
        string markup = "{\\mmath{\\*\\moMath" + before + string.Concat(Enumerable.Repeat("a\r\n", 20_000)) + after + "}}";
        RtfMath.ToOmml("{\\mmath{\\*\\moMath{\\mr a}}}");

        XElement? math = null;
        long allocated = Allocated(() => math = RtfMath.ToOmml(markup));

        Assert.True(allocated < 40_000_000, $"{allocated:N0} bytes");
        Assert.Contains(new string('a', 20_000), math!.ToString(), StringComparison.Ordinal);
    }

    private static string Fraction(string num, string den) => $"<m:f><m:num>{num}</m:num><m:den>{den}</m:den></m:f>";

    private static string Superscript(string e, string sup) => $"<m:sSup><m:e>{e}</m:e><m:sup>{sup}</m:sup></m:sSup>";

    public static TheoryData<string, string> NestedForms()
    {
        string half = Fraction(Run("1"), Run("2"));
        string root = $"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{Run("x")}</m:e></m:rad>";
        string subscript = $"<m:sSub><m:e>{Run("x")}</m:e><m:sub>{Run("i")}</m:sub></m:sSub>";
        string sum = $"<m:nary><m:naryPr><m:chr m:val=\"\u2211\"/></m:naryPr><m:sub/><m:sup/><m:e>{Run("i")}</m:e></m:nary>";
        string parentheses = $"<m:d><m:e>{Run("a+b")}</m:e></m:d>";
        return new()
        {
            { Superscript(Run("x"), half), "x^(1/2)" },
            { Fraction(Run("a"), Fraction(Run("b"), Run("c"))), "a/(b/c)" },
            { Fraction(Fraction(Run("a"), Run("b")), Run("c")), "(a/b)/c" },
            { Superscript(Superscript(Run("x"), Run("2")), Run("3")), "(x^2)^3" },
            { Superscript(subscript, Run("2")), "(x_i)^2" },
            { Fraction(sum, Run("2")), "(\u2211\u2592i)/2" },
            { Superscript(root, Run("2")), "(\u221Ax)^2" },
            { Fraction(Run("1"), root), "1/\u221Ax" },
            { Superscript(parentheses, Run("2")), "(a+b)^2" },
            { Superscript(Run("x"), $"<w:ins w:id=\"1\" w:author=\"A\">{half}</w:ins>"), "x^(1/2)" },
        };
    }

    [Theory]
    [MemberData(nameof(NestedForms))]
    public void LinearTextKeepsWhatIsNestedInWhat(string content, string expected)
    {
        Assert.Equal(expected, UnicodeMath.Write(Tree(content)));
    }
}
