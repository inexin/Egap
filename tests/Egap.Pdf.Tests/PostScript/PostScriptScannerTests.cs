using System.Text;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>The PostScript scanner (PLRM 3.2), token by token.</summary>
public sealed class PostScriptScannerTests
{
    private static List<string> Tokens(string text, bool comments = false)
    {
        PostScriptScanner scanner = new(Encoding.Latin1.GetBytes(text)) { ReportComments = comments };
        List<string> tokens = [];
        while (scanner.Next() is not PostScriptTokenKind.EndOfData)
        {
            tokens.Add(scanner.Kind switch
            {
                PostScriptTokenKind.Integer => "i:" + scanner.Integer,
                PostScriptTokenKind.Real => "r:" + ((float)scanner.Real).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                PostScriptTokenKind.Name => "n:" + Encoding.Latin1.GetString(scanner.Bytes),
                PostScriptTokenKind.LiteralName => "/" + Encoding.Latin1.GetString(scanner.Bytes),
                PostScriptTokenKind.ImmediateName => "//" + Encoding.Latin1.GetString(scanner.Bytes),
                PostScriptTokenKind.String => "s:" + Encoding.Latin1.GetString(scanner.Bytes),
                PostScriptTokenKind.ProcedureBegin => "{",
                PostScriptTokenKind.ProcedureEnd => "}",
                PostScriptTokenKind.Comment => "c:" + Encoding.Latin1.GetString(scanner.Bytes),
                _ => "e:" + scanner.ErrorName,
            });
        }

        return tokens;
    }

    [Theory]
    [InlineData("123 -98 +17 0", "i:123 i:-98 i:17 i:0")]
    [InlineData("-.002 34.5 -3.62 123.6e10 1.0E-5 1E6 -1. 0.0", "r:-0.002 r:34.5 r:-3.62 r:1.236E+12 r:1E-05 r:1000000 r:-1 r:0")]
    [InlineData("8#1777 16#FFFE 2#1000 36#zz", "i:1023 i:65534 i:8 i:1295")]
    [InlineData("2147483647 2147483648 -2147483648 -2147483649", "i:2147483647 r:2.1474836E+09 i:-2147483648 r:-2.1474836E+09")]
    [InlineData("1e 1.2.3 --5 +- 16#G 37#1 1#0 # .", "n:1e n:1.2.3 n:--5 n:+- n:16#G n:37#1 n:1#0 n:# n:.")]
    [InlineData("abc Offset $$ 23A 13-456 a.b $MyDict @pattern", "n:abc n:Offset n:$$ n:23A n:13-456 n:a.b n:$MyDict n:@pattern")]
    [InlineData("/lit //imm / [ ] << >> { }", "/lit //imm / n:[ n:] n:<< n:>> { }")]
    [InlineData("a[b]c{d}e/f(g)h", "n:a n:[ n:b n:] n:c { n:d } n:e /f s:g n:h")]
    public void NumbersAndNames(string text, string expected)
    {
        Assert.Equal(expected, string.Join(' ', Tokens(text)));
    }

    [Theory]
    [InlineData("(This is a string)", "This is a string")]
    [InlineData("(Strings may contain (balanced) parentheses ( ) and * ! &)", "Strings may contain (balanced) parentheses ( ) and * ! &")]
    [InlineData(@"(\n\r\t\b\f\\\(\)\101\60\0601\7777)", "\n\r\t\b\f\\()A001\u00ff7")]
    [InlineData("(a\\\r\nb\\\nc)", "abc")]
    [InlineData("(a\rb\r\nc\nd)", "a\nb\nc\nd")]
    [InlineData("<901fa3> <901fa> < 9 0 1 F A >", "\u0090\u001f\u00a3 \u0090\u001f\u00a0 \u0090\u001f\u00a0")]
    [InlineData("<~9jqo^BlbD-BleB1DJ+*+F(f,q~> <~z~> <~~>", "Man is distinguished \0\0\0\0 ")]
    public void Strings(string text, string expected)
    {
        Assert.Equal(expected, string.Join(' ', Tokens(text).Select(t => t[2..])));
    }

    [Fact]
    public void Ascii85PartialGroups()
    {
        Assert.Equal(["s:\0\0\0\0", "s:A", "s:AB", "s:ABC"], Tokens("<~z~> <~5l~> <~5sb~> <~5sdp~>"));
    }

    [Theory]
    [InlineData("(abc", "e:syntaxerror")]
    [InlineData(")", "e:syntaxerror")]
    [InlineData(">", "e:syntaxerror")]
    [InlineData("<12g>", "e:syntaxerror")]
    [InlineData("<12", "e:syntaxerror")]
    [InlineData("<~ab~", "e:syntaxerror")]
    [InlineData("<~a~>", "e:syntaxerror")]
    [InlineData("<~{~>", "e:syntaxerror")]
    [InlineData("16#100000000", "e:limitcheck")]
    [InlineData("1e39", "e:limitcheck")]
    public void Errors(string text, string expected)
    {
        Assert.Equal(expected, Tokens(text)[0]);
    }

    [Fact]
    public void CommentsAreSkippedOrReported()
    {
        const string Text = "%!PS-Adobe-3.0\n%%Pages: 2\n% plain comment\n1 % trailing\n%%EOF";
        Assert.Equal(["i:1"], Tokens(Text));
        Assert.Equal(["c:%!PS-Adobe-3.0", "c:%%Pages: 2", "i:1", "c:%%EOF"], Tokens(Text, comments: true));
    }

    [Theory]
    [InlineData("abc def", 4)]
    [InlineData("abc\r\ndef", 5)]
    [InlineData("abc\rdef", 4)]
    [InlineData("abc  def", 4)]
    [InlineData("abc(def)", 3)]
    [InlineData("123\ndef", 4)]
    public void OneWhitespaceAfterATokenIsConsumed(string text, int position)
    {
        PostScriptScanner scanner = new(Encoding.Latin1.GetBytes(text));
        scanner.Next();
        Assert.Equal(position, scanner.Position);
    }

    [Fact]
    public void NothingIsConsumedAfterSelfDelimitedTokens()
    {
        PostScriptScanner scanner = new("(a) x"u8.ToArray());
        scanner.Next();
        Assert.Equal(3, scanner.Position);
        Assert.Equal(0, scanner.TokenStart);
    }

    [Fact]
    public void ScannerNeverThrowsOnAnyByte()
    {
        Random random = new(42);
        byte[] data = new byte[4096];
        for (int round = 0; round < 200; round++)
        {
            random.NextBytes(data);
            PostScriptScanner scanner = new(data) { ReportComments = true };
            int last = -1;
            while (scanner.Next() != PostScriptTokenKind.EndOfData)
            {
                Assert.True(scanner.Position > last, "The scanner did not move on.");
                last = scanner.Position;
            }
        }
    }
}
