using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Office;

namespace Egap.Spreadsheets.Tests;

/// <summary>What is reported for an encrypted workbook that holds no integrity record.</summary>
public sealed class IntegrityRecordTests
{
    private const string Password = "pw";

    private static string Oracle(string folder, string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Oracle", folder, name);

    [Theory]
    [InlineData(WorkbookFormat.Xlsx)]
    [InlineData(WorkbookFormat.Xlsm)]
    public void TellsWhenThereIsNoIntegrityRecord(WorkbookFormat format)
    {
        byte[] file = WithoutRecord(Saved(Password, format: format));
        WorkbookLoadOptions options = new() { Password = Password };

        Workbook book = Workbook.Load(new MemoryStream(file), options);

        Assert.True(book.IntegrityNotChecked);
        Assert.Equal("x", book.Worksheets[0]["A1"].Text);

        // It tells how the workbook was loaded: a save keeps it, and the saved file has a record again.
        using MemoryStream saved = new();
        book.Save(saved, new WorkbookSaveOptions { Password = Password });
        Assert.True(book.IntegrityNotChecked);
        saved.Position = 0;
        Assert.False(Workbook.Load(saved, options).IntegrityNotChecked);
    }

    [Fact]
    public void TellsWhenLoadedByPathOrFromAStreamThatCannotSeek()
    {
        byte[] file = WithoutRecord(Saved(Password));
        WorkbookLoadOptions options = new() { Password = Password };
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName() + ".xlsx");
        File.WriteAllBytes(path, file);
        try
        {
            Assert.True(Workbook.Load(path, options).IntegrityNotChecked);
            using SheetReader reader = SheetReader.Open(path, new SheetReaderOptions { Password = Password });
            Assert.True(reader.IntegrityNotChecked);
        }
        finally
        {
            File.Delete(path);
        }

        using (ForwardOnlyStream stream = new(file))
        {
            Assert.True(Workbook.Load(stream, options).IntegrityNotChecked);
        }

        using (ForwardOnlyStream stream = new(file))
        {
            using SheetReader reader = SheetReader.Open(stream, new SheetReaderOptions { Password = Password });
            Assert.True(reader.IntegrityNotChecked);
            Assert.True(reader.Read());
            Assert.Equal("x", reader.GetText(0));
        }
    }

    [Fact]
    public void TellsForAnXlsb()
    {
        byte[] file = WithoutRecord(File.ReadAllBytes(Oracle("xlsb", "encrypted.xlsb")));
        WorkbookLoadOptions options = new() { Password = "Egap xlsb 1" };

        Assert.True(Workbook.Load(new MemoryStream(file), options).IntegrityNotChecked);
        Assert.False(Workbook.Load(Oracle("xlsb", "encrypted.xlsb"), options).IntegrityNotChecked);
    }

    [Theory]
    [InlineData("agile.xlsx")]
    [InlineData("cryptoapi.xls")]
    [InlineData("rc4.xls")]
    public void IsFalseForExcelsAndLibreOfficesEncryptedFiles(string name)
    {
        Assert.False(Workbook.Load(Oracle("encrypted", name), new WorkbookLoadOptions { Password = "Egap pässword 1" }).IntegrityNotChecked);
    }

    [Theory]
    [InlineData(null, WorkbookEncryption.Agile)]
    [InlineData(Password, WorkbookEncryption.Agile)]
    [InlineData(Password, WorkbookEncryption.Standard)]
    public void IsFalseForASavedFile(string? password, WorkbookEncryption encryption)
    {
        byte[] file = Saved(password, encryption);

        Assert.False(Workbook.Load(new MemoryStream(file), new WorkbookLoadOptions { Password = password }).IntegrityNotChecked);
        using SheetReader reader = SheetReader.Open(new MemoryStream(file), new SheetReaderOptions { Password = password });
        Assert.False(reader.IntegrityNotChecked);
    }

    [Fact]
    public void ADocumentAndAPdfWarn()
    {
        foreach ((byte[] file, bool warns) in new[] { (WithoutRecord(Saved(Password)), true), (Saved(Password), false) })
        {
            Workbook book = Workbook.Load(new MemoryStream(file), new WorkbookLoadOptions { Password = Password });
            book.ToDocument(out IReadOnlyList<ConversionWarning> document);
            List<ConversionWarning> pdf = [];
            using MemoryStream saved = new();
            book.SaveAsPdf(saved, new SheetPdfOptions { OnWarning = pdf.Add });
            List<ConversionWarning> sheet = [];
            using MemoryStream one = new();
            book.Worksheets[0].SaveAsPdf(one, new SheetPdfOptions { OnWarning = sheet.Add });

            Assert.All([document, pdf, sheet], w => Assert.Equal(warns ? 1 : 0, w.Count(x => x.Kind == ConversionWarningKind.IntegrityNotChecked)));
        }
    }

    [Fact]
    public void DocumentLoadWarns()
    {
        // Excel's default password, which needs none given.
        SpreadsheetFormat.Register();
        foreach ((byte[] file, bool warns) in new[] { (WithoutRecord(Saved("VelvetSweatshop")), true), (Saved("VelvetSweatshop"), false) })
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName() + ".xlsx");
            File.WriteAllBytes(path, file);
            try
            {
                Document.Load(path, out IReadOnlyList<ConversionWarning> warnings);
                Assert.Equal(warns, warnings.Any(w => w.Kind == ConversionWarningKind.IntegrityNotChecked));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    private static byte[] Saved(string? password, WorkbookEncryption encryption = WorkbookEncryption.Agile, WorkbookFormat format = WorkbookFormat.Xlsx)
    {
        Workbook book = Workbook.Create();
        book.Worksheets[0]["A1"].Value = "x";
        using MemoryStream saved = new();
        book.Save(saved, new WorkbookSaveOptions { Password = password, Encryption = encryption, Format = format });
        return saved.ToArray();
    }

    /// <summary>The agile-encrypted file without the optional integrity element of its EncryptionInfo.</summary>
    private static byte[] WithoutRecord(byte[] encrypted)
    {
        CompoundFile file = CompoundFile.Read(encrypted, new DocumentLimits());
        byte[] info = file.ReadStream("EncryptionInfo")!;
        XDocument xml = XDocument.Parse(Encoding.UTF8.GetString(info.AsSpan(8)));
        xml.Descendants().Single(e => e.Name.LocalName == "dataIntegrity").Remove();
        using MemoryStream changed = new();
        CompoundFileWriter.Write(changed, [("EncryptionInfo", [.. info[..8], .. Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting))]),
            ("EncryptedPackage", file.ReadStream("EncryptedPackage")!)]);
        return changed.ToArray();
    }

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }
}
