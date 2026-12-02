using System.Text;

using MimeKit;

namespace Egap.Documents.Html.Tests;

/// <summary>
/// How MHTML and e-mail read MIME through MimeKit.Core: headers, encoded words, boundaries, base64, quoted-printable and
/// limits, and the quoted-printable Egap writes.
/// </summary>
public class MimeTests
{
    [Theory]
    [InlineData("caf=C3=A9", "café")]
    [InlineData("soft=\r\nbreak", "softbreak")]
    [InlineData("soft=\nbreak", "softbreak")]
    [InlineData("a=3Db", "a=b")]
    [InlineData("bad =ZZ kept", "bad =ZZ kept")]
    public void QuotedPrintableDecodes(string encoded, string expected)
    {
        Assert.Equal(expected, Encoding.UTF8.GetString(Body("Content-Transfer-Encoding: quoted-printable\r\n\r\n" + encoded)));
    }

    [Fact]
    public void QuotedPrintableRoundTripsWithShortLines()
    {
        string text = "<p class=\"x\">" + string.Concat(Enumerable.Repeat("Ærlig talt = ", 30)) + "</p>\n<p>tab\tend \n</p>";

        string encoded = QuotedPrintable.Encode(Encoding.UTF8.GetBytes(text));

        Assert.All(encoded.Split("\r\n"), line => Assert.True(line.Length <= 76, line));
        Assert.DoesNotContain(" \r\n", encoded, StringComparison.Ordinal);
        byte[] decoded = Body("Content-Transfer-Encoding: quoted-printable\r\n\r\n" + encoded);
        Assert.Equal(text.Replace("\n", "\r\n", StringComparison.Ordinal), Encoding.UTF8.GetString(decoded));
    }

    [Theory]
    [InlineData("=?utf-8?Q?Caf=C3=A9_au_lait?=", "Café au lait")]
    [InlineData("=?UTF-8?B?w6ZyZQ==?= and =?iso-8859-1?q?=E6re?=", "ære and ære")]
    [InlineData("=?utf-8?q?a?= =?utf-8?q?b?=", "ab")]
    public void EncodedWordsAreDecoded(string value, string expected)
    {
        using MimeMessage message = Parse("Subject: " + value + "\r\n\r\nbody");

        Assert.Equal(expected, message.Subject);
    }

    [Fact]
    public void ParametersAreRead()
    {
        using MimeMessage message = Parse(
            "Content-Type: multipart/related;\ttype=\"text/html\"; boundary=\"----=_Part \\\"1\\\"\"; start=\"<a@b>\"\r\n\r\n");
        ContentType type = message.Body!.ContentType;

        Assert.Equal("multipart/related", type.MimeType);
        Assert.Equal("text/html", type.Parameters["type"]);
        Assert.Equal("----=_Part \"1\"", type.Parameters["BOUNDARY"]);
        Assert.Equal("<a@b>", type.Parameters["start"]);
        Assert.False(type.Parameters.Contains("charset"));
    }

    [Fact]
    public void MultipartIsSplitAtItsBoundaries()
    {
        using MimeMessage message = Parse("MIME-Version: 1.0\r\nContent-Type: multipart/related;\r\n boundary=\"b1\"\r\n\r\npreamble\r\n" +
            "--b1\r\nContent-Type: text/plain\r\n\r\nfirst\r\n--b1 \r\nContent-Type: application/octet-stream\r\nContent-Transfer-Encoding: base64\r\n\r\nAAEC\r\nAw==\r\n" +
            "--b1--\r\nepilogue");

        List<MimePart> parts = [.. MimeInput.Leaves(message.Body).OfType<MimePart>()];

        Assert.IsType<Multipart>(message.Body, exactMatch: false);
        Assert.Equal(2, parts.Count);
        Assert.Equal("first", Encoding.ASCII.GetString(MimeInput.Body(parts[0], new DocumentLimits())));
        Assert.Equal(new byte[] { 0, 1, 2, 3 }, MimeInput.Body(parts[1], new DocumentLimits()));
    }

    [Fact]
    public void FoldedHeadersAreUnfolded()
    {
        using MimeMessage message = Parse("Subject: one\r\n two\r\n\r\nbody");

        Assert.Equal("one two", message.Subject);
        Assert.Equal("body", Encoding.ASCII.GetString(MimeInput.Body((MimePart)message.Body!, new DocumentLimits())));
    }

    [Fact]
    public void Base64IsReadLeniently()
    {
        // Word sets the spare bits of a last group and pads it oddly; line breaks and stray characters are skipped.
        Assert.Equal(new byte[] { 0, 1, 2, 3 }, Body("Content-Transfer-Encoding: base64\r\n\r\nAAEC\r\nA*w"));
        Assert.Equal("ABCD"u8.ToArray(), Body("Content-Transfer-Encoding: base64\r\n\r\nQUJDRB=="));
    }

    [Fact]
    public void CharsetsNetTurnsOffAreUnknown()
    {
        Assert.Null(MimeInput.Charset("utf-7"));
        Assert.Equal(1252, MimeInput.Charset("windows-1252")!.CodePage);
        Assert.Equal("ISO-8859-1", MimeInput.Charset("\"iso-8859-1\"")!.WebName, ignoreCase: true);
        Assert.Null(MimeInput.Charset("x-no-such-charset"));
    }

    [Fact]
    public void LimitsHold()
    {
        StringBuilder many = new("Content-Type: multipart/mixed; boundary=x\r\n\r\n");
        for (int i = 0; i < 20; i++)
        {
            many.Append("--x\r\n\r\npart\r\n");
        }

        many.Append("--x--\r\n");
        Assert.Throws<DocumentLimitException>(() => Parse(many.ToString(), new DocumentLimits { MaxEntries = 10 }));

        StringBuilder deep = new();
        for (int i = 0; i < 20; i++)
        {
            deep.Append(System.Globalization.CultureInfo.InvariantCulture, $"Content-Type: multipart/mixed; boundary=b{i}\r\n\r\n--b{i}\r\n");
        }

        Assert.Throws<DocumentLimitException>(() => Parse(deep.ToString(), new DocumentLimits { MaxDepth = 8 }));
        Assert.Throws<DocumentLimitException>(() => Body("Content-Type: text/plain\r\n\r\n0123456789", new DocumentLimits { MaxPartSize = 4 }));
        Assert.Throws<DocumentLimitException>(() => Parse("Subject: x\r\n\r\n0123456789", new DocumentLimits { MaxTotalSize = 8 }));
        Assert.Throws<DocumentException>(() => Parse("\r\nno headers"));
    }

    private static MimeMessage Parse(string message, DocumentLimits? limits = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        return MimeInput.Parse(bytes, 0, bytes.Length, limits ?? new DocumentLimits());
    }

    private static byte[] Body(string message, DocumentLimits? limits = null)
    {
        using MimeMessage parsed = Parse(message);
        return MimeInput.Body((MimePart)parsed.Body!, limits ?? new DocumentLimits());
    }
}
