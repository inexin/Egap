using System.Buffers.Binary;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Layout stays bounded in time and memory, and skips what it cannot use.</summary>
public sealed class LayoutLimitTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    [Fact]
    public void AnEmbeddedFontPastTheSizeLimitIsSkipped()
    {
        Document document = new();
        document.EmbeddedFonts.Add(new EmbeddedFont("Big", false, false, Woff(declaredSize: 0xF000_0000)));
        document.AddSection().Body.AddParagraph("Text in a fallback font").Runs.First().Format.FontAscii = "Big";

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Single(layout.Pages);
    }

    /// <summary>A WOFF header and one table whose sizes declare <paramref name="declaredSize"/> bytes.</summary>
    private static byte[] Woff(uint declaredSize)
    {
        byte[] data = new byte[68];
        "wOFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 0x0001_0000);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)data.Length);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), declaredSize);
        "glyf"u8.CopyTo(data.AsSpan(44));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(48), 64);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(52), 4);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(56), declaredSize);
        return data;
    }
}
