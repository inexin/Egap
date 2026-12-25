using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf.Geometry;

/// <summary>What a font's name says about its face.</summary>
public sealed class FontTraitsTests
{
    [Theory]
    [InlineData("ABCDEF+ArialUnicodeMS", false)]
    [InlineData("LucidaSansUnicode", false)]
    [InlineData("ABCDEF+SourceCodePro-Regular", true)]
    [InlineData("UnicodeMonoSans", true)]
    public void TheWordUnicodeDoesNotMakeAFontMonospaced(string name, bool monospace)
    {
        Assert.Equal(monospace, FontTraits.IsMonospace(PdfFont.FromDictionary(RawPdf.Font(name))));
    }
}
