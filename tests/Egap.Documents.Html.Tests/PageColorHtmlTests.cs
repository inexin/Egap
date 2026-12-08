namespace Egap.Documents.Html.Tests;

/// <summary>The page colour in HTML exports: the body's background colour.</summary>
public sealed class PageColorHtmlTests
{
    [Fact]
    public void ThePageColourIsTheBodysBackground()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("Text");
        Assert.DoesNotContain("background-color", document.ToHtml(), StringComparison.Ordinal);

        document.PageColor = DocumentColor.FromTheme(ThemeColor.Accent6, tint: 0.6);
        string html = document.ToHtml();
        int body = html.IndexOf("body {", StringComparison.Ordinal);
        string rule = html[body..html.IndexOf('}', body)];
        Egami.Pixels.Rgba8 rgb = document.PageColor!.Value.Resolve(document.Theme, default);
        Assert.Contains($"background-color: #{rgb.R:x2}{rgb.G:x2}{rgb.B:x2}", rule, StringComparison.Ordinal);
    }
}
