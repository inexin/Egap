using System.Globalization;
using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Forms;

/// <summary>That an array many FDF fields share is read once.</summary>
public sealed class FdfSharedArrayTests
{
    [Theory]
    [InlineData("V")]
    [InlineData("Kids")]
    [Trait("Category", "Timing")]
    public void AnArrayManyFieldsShareIsReadOnce(string entry)
    {
        byte[] file = Fdf(4_000, entry, $"[{string.Concat(Enumerable.Repeat("0 ", 500_000))}]");

        Ends(() => PdfFormData.Read(file));
    }

    [Fact]
    public void FieldsSharingAnArrayEachGetItsValues()
    {
        PdfFormData data = PdfFormData.Read(Fdf(3, "V", "[(x) (y)]"));

        Assert.Equal(3, data.Fields.Count);
        Assert.All(data.Fields, v => Assert.Equal(["x", "y"], v.Values));
    }

    private static byte[] Fdf(int fields, string entry, string shared)
    {
        StringBuilder file = new("%FDF-1.2\n1 0 obj\n<< /FDF << /Fields [");
        for (int i = 0; i < fields; i++)
        {
            file.Append(CultureInfo.InvariantCulture, $"<< /T (f{i}) /{entry} 2 0 R >>");
        }

        file.Append(CultureInfo.InvariantCulture, $"] >> >>\nendobj\n2 0 obj\n{shared}\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n");
        return Encoding.Latin1.GetBytes(file.ToString());
    }
}
