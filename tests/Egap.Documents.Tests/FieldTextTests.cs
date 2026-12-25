using System.Diagnostics;

namespace Egap.Documents.Tests;

/// <summary>What Find and Replace, field updates and layout make of field codes and unusual switch values.</summary>
public sealed class FieldTextTests
{
    [Fact]
    public void FindAndReplaceLeaveFieldCodesAlone()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph paragraph = body.AddParagraph("Page date ");
        Field page = paragraph.AddField("PAGE \\* MERGEFORMAT", "page 1");
        Field date = paragraph.AddField("DATE", "today");

        Assert.Equal(["Page", "page"], document.Find("page").Select(m => m.Value));
        Assert.Equal(1, document.Replace("date", "day"));
        Assert.Equal(2, document.Replace("page", "Side"));
        Assert.Equal(0, document.Replace("MERGEFORMAT", "x"));
        Assert.Contains("PAGE", page.Start.GetField()!.Code, StringComparison.Ordinal);
        Assert.Equal("Side 1", page.Start.GetField()!.Result);
        Assert.Contains("DATE", date.Start.GetField()!.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void CodeThatRunsOnIntoTheNextParagraphIsLeftOut()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph("alpha ");
        first.Inlines.Add(new FieldStart(document));
        first.AddRun("IF alpha ");
        Paragraph second = body.AddParagraph("alpha");
        second.Inlines.Add(new FieldSeparator(document));
        second.AddRun("alpha");
        second.Inlines.Add(new FieldEnd(document));
        second.AddRun(" alpha");

        Assert.Equal(3, document.Find("alpha").Count);
        Assert.Equal(2, second.Replace("alpha", "beta"));
        Assert.Equal(1, first.Replace("alpha", "beta"));
        Assert.Equal(0, first.Replace("IF", "x"));
    }

    [Theory]
    [InlineData("DISPLAYBARCODE \"ABC\" CODE128 \\h 1e40")]
    [InlineData("DISPLAYBARCODE \"ABC\" QR \\h 1e40")]
    public void ABarcodeHeightIsHeldToAPage(string code)
    {
        BarcodeField.Symbol symbol = BarcodeField.Parse(FieldCode.Parse(code))!;
        (float width, float height) = BarcodeField.Size(symbol, null);
        Assert.InRange(width, 1, 100_000);
        Assert.InRange(height, 1, 1600);

        Document document = new();
        document.AddSection().Body.AddParagraph().AddField(code, "x");
        Assert.NotEmpty(document.Layout().Pages);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void AnIndexLanguageThatIsNoLanguageIsPassedOver(string language)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Apple").AddField("XE \"Apple\"", "");
        Field index = body.AddParagraph().AddField($"INDEX \\z \"{language}\"", "x");

        document.UpdateFields();

        Assert.Contains("Apple", string.Concat(document.Descendants<Run>().Select(r => r.Text).Skip(1)), StringComparison.Ordinal);
        Assert.NotEqual("x", index.Start.GetField()!.Result);
    }

    [Theory]
    [InlineData("= ROUND(10^30, 2)", "1000000000000000000000000000000")]
    [InlineData("= ROUND((0-8)^0.5, 1)", "NaN")]
    [InlineData("= SIGN((0-8)^0.5)", "NaN")]
    [InlineData("= ROUND(5, 0-400)", "0")]
    [InlineData("= --+-1%% * 10000", "-1")]
    [InlineData("= 2^1^1 + 10 - 4 - 3", "5")]
    public void AFormulaAtTheEdgeOfTheNumbersHasAResult(string code, string expected)
    {
        Assert.Equal(expected, Updated(code));
    }

    [Theory]
    [InlineData("(", ")")]
    [InlineData("-", "")]
    [InlineData("ABS(", ")")]
    [InlineData("1^", "")]
    public void AFormulaNestedTooDeepGivesAnError(string open, string close)
    {
        string Nested(int levels) => "= " + string.Concat(Enumerable.Repeat(open, levels)) + "1" + string.Concat(Enumerable.Repeat(close, levels));

        Assert.Equal("1", Updated(Nested(200)));
        Assert.StartsWith("!Syntax Error", Updated(Nested(1000)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AVeryLongChainIsWorkedOut()
    {
        // In a process of its own: running out of stack would end the whole test run.
        const string Child = "EGAP_TEST_CHILD";
        if (Environment.GetEnvironmentVariable(Child) is null)
        {
            ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                ArgumentList = { "exec", typeof(FieldTextTests).Assembly.Location, "-method", $"{typeof(FieldTextTests).FullName}.{nameof(AVeryLongChainIsWorkedOut)}" },
                Environment = { [Child] = "1" },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            _ = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            if (!process.WaitForExit(TimeSpan.FromMinutes(3)))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("The child process did not end.");
            }

            string text = await output;
            Assert.True(process.ExitCode == 0 && text.Contains("Total: 1", StringComparison.Ordinal), $"Exit code {process.ExitCode}: {text}");
            return;
        }

        Assert.Equal("100000", Updated("= " + string.Join('+', Enumerable.Repeat("1", 100_000))));
        Assert.Equal("0", Updated("= 1" + new string('%', 100_000)));
    }

    private static string Updated(string code)
    {
        Document document = new();
        Field field = document.AddSection().Body.AddParagraph().AddField(code, "x");
        document.UpdateFields();
        return field.Start.GetField()!.Result;
    }
}
