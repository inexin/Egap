using System.Text;

namespace Egap.Documents.Html.Tests;

/// <summary>Deeply nested pages: what counts as nesting, in every way HTML and its encodings write it.</summary>
public class HtmlNestingTests
{
    private const int Many = 10_000;

    private static string Repeat(string tag) => string.Concat(Enumerable.Repeat(tag, Many));

    public static TheoryData<string> Nested => new()
    {
        "<div/>",
        "<!--><div>",
        "<!---><div>",
        "<!-- a --!><div>",
        "<a b=c=\"><div>",
        "<a b = 'x>y' ><div>",
    };

    [Theory]
    [MemberData(nameof(Nested))]
    public void NestingPastTheLimitIsSeen(string tag)
    {
        string page = Repeat(tag);

        Assert.NotEqual(page, HtmlNestingGuard.Limit(page));
    }

    [Theory]
    [InlineData("<svg><title>")]
    [InlineData("<svg><desc><div/>")]
    [InlineData("<svg>")]
    [InlineData("<math><mtext><svg><foreignObject>")]
    public void NestingInDrawingsAndEquationsIsSeen(string start)
    {
        string page = start + Repeat(start.EndsWith("<svg>", StringComparison.Ordinal) ? "<div/>" : "<div>");

        Assert.NotEqual(page, HtmlNestingGuard.Limit(page));
    }

    [Fact]
    public void ElementsOfADrawingThatLookVoidOrRawNest()
    {
        Assert.NotEqual("<svg>" + Repeat("<input>"), HtmlNestingGuard.Limit("<svg>" + Repeat("<input>")));
        Assert.NotEqual("<svg>" + Repeat("<style>"), HtmlNestingGuard.Limit("<svg>" + Repeat("<style>")));
    }

    [Theory]
    [InlineData("<div></div>")]
    [InlineData("<br>")]
    [InlineData("<svg><path/></svg>")]
    [InlineData("<svg><style>a</style><title>b</title></svg>")]
    [InlineData("<!--> x <!-- <div> -->")]
    [InlineData("<a href=x/></a>")]
    [InlineData("<script><div></script>")]
    [InlineData("<svg><![CDATA[<g><g>]]></svg>")]
    [InlineData("<p><b>x</b></p>")]
    public void FlatPagesStayAsTheyAre(string tag)
    {
        string page = Repeat(tag);

        Assert.Same(page, HtmlNestingGuard.Limit(page));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Utf16PagesAreLimitedToo(bool bigEndian)
    {
        Encoding encoding = new UnicodeEncoding(bigEndian, byteOrderMark: true);
        byte[] page = [.. encoding.GetPreamble(), .. encoding.GetBytes(Repeat("<div>") + "end")];

        byte[] limited = HtmlNestingGuard.Limit(page);

        Assert.True(limited.Length < page.Length);
        Assert.Contains("end", HtmlFormat.Load(page.AsSpan(), out _).GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Utf16PagesNamedByTheEncodingOptionAreLimited()
    {
        byte[] page = Encoding.Unicode.GetBytes(Repeat("<div>") + "end");

        Assert.True(HtmlNestingGuard.Limit(page, Encoding.Unicode).Length < page.Length);
    }

    [Fact]
    public void EndTagsTakeFormattingLeftOutBeforeFormattingKept()
    {
        string open = string.Concat(Enumerable.Range(0, 16).Select(n => $"<b id=b{n}>"));

        Assert.Equal(open + "x</b>y<b c>z</b>", HtmlNestingGuard.Limit(open + "<b c><b c>x</b></b></b>y<b c>z</b>"));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyFormattingTagsPastTheLimitAreReadInLinearTime()
    {
        string page = string.Concat(Enumerable.Range(0, 16).Select(n => $"<b a{n}>")) + string.Concat(Enumerable.Repeat("<b>", 60_000));
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.NotEqual(page, HtmlNestingGuard.Limit(page));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
    }

    [Fact]
    public void NestingTheCountMissesIsStillBounded()
    {
        // The end tag of a span does not reach past the open div, so each pair leaves a div open.
        HtmlDocument parsed = HtmlParsing.Parse(Repeat("<span><div></span>") + "end");

        int depth = 0, deepest = 0;
        Stack<(HtmlNode Node, int Depth)> work = new([(parsed, 0)]);
        while (work.Count > 0)
        {
            (HtmlNode node, depth) = work.Pop();
            deepest = Math.Max(deepest, depth);
            foreach (HtmlNode child in node.Children)
            {
                work.Push((child, depth + 1));
            }
        }

        Assert.True(deepest <= (2 * HtmlNestingGuard.MaxDepth) + 8, $"{deepest}");
    }
}
