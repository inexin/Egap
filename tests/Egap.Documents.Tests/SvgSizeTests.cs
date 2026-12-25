using System.Text;

namespace Egap.Documents.Tests;

/// <summary>An SVG picture's own size.</summary>
public class SvgSizeTests
{
    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"400\" height=\"100\"/>", 300, 75)]
    [InlineData("<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 200 80\"/>", 150, 60)]
    public void AnSvgHasItsOwnSize(string svg, double width, double height)
    {
        ImageData image = ImageData.FromBytes(Encoding.UTF8.GetBytes(svg));

        Assert.Equal((width, height), ImageSize.Intrinsic(image));
        Assert.Equal((width, height), ImageSize.Intrinsic(image.Bytes));
    }
}
