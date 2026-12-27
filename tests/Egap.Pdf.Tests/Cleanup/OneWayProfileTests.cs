using System.Text;

using Egami.Colors;

namespace Egap.Pdf.Tests.Cleanup;

/// <summary>That colours in a profile that converts one way only are converted.</summary>
public sealed class OneWayProfileTests
{
    [Fact]
    public void ColoursOfAProfileWithoutTheWayBackConvert()
    {
        // The tables towards the device are renamed away, as an input profile has none.
        byte[] icc = ColorProfile.Fogra39.ToIcc();
        for (int i = 128; i + 4 <= icc.Length && i < 1024; i++)
        {
            if (icc.AsSpan(i, 3).SequenceEqual("B2A"u8))
            {
                "zzz"u8.CopyTo(icc.AsSpan(i));
            }
        }

        using PdfDocument pdf = PdfDocument.Create();
        PdfStream profile = new(new PdfDictionary { ["N"] = new PdfInteger(4) });
        profile.SetDecodedBytes(icc);
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["ColorSpace"] = new PdfDictionary { ["CS0"] = new PdfArray { PdfName.Get("ICCBased"), pdf.Objects.Add(profile) } } };
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes("/CS0 cs 0.1 0.2 0.3 0.4 sc 0 0 10 10 re f")));

        PdfColorConverter.Convert(pdf);

        Assert.DoesNotContain("CS0", Encoding.ASCII.GetString(page.GetContent().ToBytes()), StringComparison.Ordinal);
    }
}
