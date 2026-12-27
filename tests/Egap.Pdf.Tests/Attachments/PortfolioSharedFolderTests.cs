using System.Globalization;

using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Attachments;

/// <summary>Portfolio folders that several folders name as their children.</summary>
public sealed class PortfolioSharedFolderTests
{
    [Fact]
    public void EachFolderIsListedOnce()
    {
        const int Count = 300;
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /Collection << /Type /Collection /Folders 4 0 R >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>")
            .Object(4, "<< /Type /Folder /ID 0 /Name () /Child 5 0 R >>");
        for (int i = 0; i < Count; i++)
        {
            string links = i < Count - 1 ? string.Create(CultureInfo.InvariantCulture, $"/Next {6 + i} 0 R /Child {6 + i} 0 R") : "";
            file.Object(5 + i, string.Create(CultureInfo.InvariantCulture, $"<< /Type /Folder /ID {i + 1} /Name (f) {links} >>"));
        }

        using PdfDocument pdf = PdfDocument.Open(file.StartXref(file.XrefTable(string.Create(CultureInfo.InvariantCulture, $"/Size {5 + Count} /Root 1 0 R"))).ToArray());

        Assert.Equal(Enumerable.Range(0, Count + 1), pdf.Portfolio.AllFolders().Select(f => f.Id).Order());
    }
}
