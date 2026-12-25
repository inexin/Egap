using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Docx;
using Egap.Documents.Odf;
using Egap.Documents.Office;

namespace Egap.Documents.Tests;

/// <summary>
/// Limits and checks on ZIP and compound file packages: nesting depth, totals over all of a package's files, and damaged
/// input reported as <see cref="DocumentException"/>.
/// </summary>
public class PackageLimitTests
{
    private const string TextType = "application/vnd.oasis.opendocument.text";
    private const string OfficeUri = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace M = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";

    // Bytes a fuzz run found: .NET's XML reader throws ArgumentOutOfRangeException on them, not XmlException.
    private static readonly byte[] BadDeclaration = [.. "<?xml version=\"1.0U"u8, 0xEC, .. "F-8\" standalone=\"yes\"?>"u8];

    [Fact]
    public void AnAttributeNamedInBothNamespaceSpellingsKeepsTheTransitionalOne()
    {
        const string strict = "http://purl.oclc.org/ooxml/officeDocument/relationships";
        const string transitional = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        foreach (string attributes in (string[])["a:id=\"rId1\" b:id=\"rId2\"", "b:id=\"rId2\" a:id=\"rId1\""])
        {
            XDocument xml = XDocument.Parse($"<d xmlns:a=\"{strict}\" xmlns:b=\"{transitional}\" {attributes}/>");

            StrictNamespaces.ToTransitional(xml, 256);

            Assert.Equal("rId2", xml.Root!.Attribute(XName.Get("id", transitional))!.Value);
        }
    }

    [Theory]
    [InlineData("content.xml")]
    [InlineData("settings.xml")]
    public void OpenDocumentXmlNestedTooDeeplyIsRefused(string part)
    {
        byte[] deep = Encoding.UTF8.GetBytes(Nested(2000));
        byte[] package = part == "content.xml" ? Package(("content.xml", deep)) : Package(("content.xml", Content()), (part, deep));

        Assert.Throws<DocumentLimitException>(() => OdfPackage.Read(package, new DocumentLimits()));
    }

    [Fact]
    public void AFlatOpenDocumentNestedTooDeeplyIsRefused()
    {
        string flat = $"<office:document xmlns:office=\"{OfficeUri}\" office:mimetype=\"{TextType}\">{Nested(2000)}</office:document>";

        Assert.Throws<DocumentLimitException>(() => OdfPackage.Read(Encoding.UTF8.GetBytes(flat), new DocumentLimits()));
    }

    [Fact]
    public void NestingUpToTheDepthLimitLoads()
    {
        // The root and 1,023 elements in it: four times the default MaxDepth.
        byte[] package = Package(("content.xml", Encoding.UTF8.GetBytes(Nested(1024))));

        Assert.NotNull(OdfPackage.Read(package, new DocumentLimits()).Content);
    }

    [Theory]
    [InlineData("content.xml")]
    [InlineData("META-INF/manifest.xml")]
    public void ABadXmlDeclarationInAnOpenDocumentIsADocumentException(string part)
    {
        byte[] package = part == "content.xml" ? Package((part, BadDeclaration)) : Package(("content.xml", Content()), (part, BadDeclaration));

        Assert.Throws<DocumentException>(() => OdfPackage.Read(package, new DocumentLimits()));
        Assert.False(OdfPackage.IsEncryptedZip(new MemoryStream(package)));
    }

    [Fact]
    public void ABadXmlDeclarationInOfficeEncryptionInfoIsADocumentException()
    {
        byte[] file = Compound([4, 0, 4, 0, 0x40, 0, 0, 0, .. BadDeclaration]);

        Assert.Throws<DocumentException>(() => DocxFormat.Load(new MemoryStream(file), new DocxLoadOptions { Password = "x" }));
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MaxValue - 7)]
    [InlineData(100)]
    public void AStandardEncryptionHeaderLongerThanItsStreamIsADocumentException(int headerSize)
    {
        byte[] info = new byte[64];
        info[0] = 4;
        info[2] = 2;
        info[4] = 0x24;
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(8), headerSize);

        Assert.Throws<DocumentException>(() => DocxFormat.Load(new MemoryStream(Compound(info)), new DocxLoadOptions { Password = "x" }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void AnArgon2idKeyOfUnderFourBytesIsADocumentException(int keySize)
    {
        XElement data = Argon2Data(64, 1, "Blowfish CFB", keySize);
        byte[] package = Package(("content.xml", new byte[64]), ("META-INF/manifest.xml", Manifest(("content.xml", data))));

        Assert.Throws<DocumentException>(() => OdfPackage.Read(package, new DocumentLimits(), "x", null, OdfKind.Text));
    }

    [Fact]
    public void ArgonWorkIsLimitedOverAllOfAPackagesFiles()
    {
        // Five files of 1 GiB of work each (little memory, many passes), and a small one the password is tried on.
        List<(string, byte[])> files = [("content.xml", new byte[64])];
        List<(string, XElement)> entries = [("content.xml", Argon2Data(64, 1))];
        for (int i = 0; i < 5; i++)
        {
            files.Add(($"part{i}.bin", new byte[128]));
            entries.Add(($"part{i}.bin", Argon2Data(1024, 1024)));
        }

        files.Add(("META-INF/manifest.xml", Manifest([.. entries])));
        byte[] package = Package([.. files]);

        Assert.Throws<DocumentLimitException>(() => OdfPackage.Read(package, new DocumentLimits(), "x", null, OdfKind.Text));
    }

    [Fact]
    public void AFileNamedTwiceInTheManifestIsDecryptedOnce()
    {
        byte[] file = Encrypted(Package(("content.xml", Content())), "pw");
        byte[] repeated = Rewrite(file, "META-INF/manifest.xml", bytes =>
        {
            XElement manifest = XElement.Load(new MemoryStream(bytes));
            XElement entry = manifest.Elements(M + "file-entry").Single(e => (string?)e.Attribute(M + "full-path") == "content.xml");
            for (int i = 0; i < 250; i++)
            {
                manifest.Add(new XElement(entry));
            }

            return Encoding.UTF8.GetBytes(manifest.ToString());
        });

        Assert.NotNull(OdfPackage.Read(repeated, new DocumentLimits(), "pw", null, OdfKind.Text).Content);
    }

    [Fact]
    public void DecryptedFilesCountTowardThePackagesTotalSize()
    {
        byte[] file = Encrypted(Package(("content.xml", Content()), ("Pictures/a.bin", new byte[600_000]), ("Pictures/b.bin", new byte[600_000])), "pw");

        Assert.Throws<DocumentLimitException>(() => OdfPackage.Read(file, new DocumentLimits { MaxTotalSize = 1_000_000 }, "pw", null, OdfKind.Text));
        Assert.NotNull(OdfPackage.Read(file, new DocumentLimits { MaxTotalSize = 1_300_000 }, "pw", null, OdfKind.Text).Content);
    }

    [Fact]
    public void DecryptedFilesAreHeldToTheCompressionRatio()
    {
        byte[] file = Encrypted(Package(("content.xml", Content()), ("Pictures/a.bin", new byte[2_000_000])), "pw");

        Assert.Throws<DocumentLimitException>(() => OdfPackage.Read(file, new DocumentLimits { MaxCompressionRatio = 100 }, "pw", null, OdfKind.Text));
        Assert.NotNull(OdfPackage.Read(file, new DocumentLimits { MaxCompressionRatio = 2000 }, "pw", null, OdfKind.Text).Content);
    }

    [Fact]
    public void PropertiesSharingOneLongStringAreNotEachDecoded()
    {
        // 400 entries, ids 2 to 401 and then 2 again and again, all pointing at one string of 200,000 bytes.
        byte[] stream = PropertySet([.. Enumerable.Range(0, 400).Select(i => i < 200 ? i + 2 : 2)], 200_000);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Dictionary<int, object> properties = OlePropertySet.Read(stream);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(200_000, ((string)properties[OlePropertySet.Title]).Length);
        Assert.True(allocated < 2_000_000, $"{allocated} bytes allocated");
    }

    private static byte[] PropertySet(int[] ids, int length)
    {
        const int set = 48;
        int header = 8 + (ids.Length * 8);
        byte[] stream = new byte[set + header + 8 + length];
        BinaryPrimitives.WriteUInt16LittleEndian(stream, 0xFFFE);
        BinaryPrimitives.WriteInt32LittleEndian(stream.AsSpan(44), set);
        Span<byte> data = stream.AsSpan(set);
        BinaryPrimitives.WriteInt32LittleEndian(data, data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data[4..], ids.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data[(8 + (i * 8))..], ids[i]);
            BinaryPrimitives.WriteInt32LittleEndian(data[(12 + (i * 8))..], header);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(data[header..], 0x1E);
        BinaryPrimitives.WriteInt32LittleEndian(data[(header + 4)..], length);
        data[(header + 8)..].Fill((byte)'a');
        return stream;
    }

    private static byte[] Compound(byte[] encryptionInfo)
    {
        using MemoryStream stream = new();
        CompoundFileWriter.Write(stream, [("EncryptionInfo", encryptionInfo), ("EncryptedPackage", new byte[64])]);
        return stream.ToArray();
    }

    /// <summary>A content document whose elements nest <paramref name="depth"/> deep, its root included.</summary>
    private static string Nested(int depth)
    {
        StringBuilder xml = new($"<office:document-content xmlns:office=\"{OfficeUri}\">");
        xml.Insert(xml.Length, "<a>", depth - 1);
        xml.Insert(xml.Length, "</a>", depth - 1);
        return xml.Append("</office:document-content>").ToString();
    }

    private static byte[] Content() => Encoding.UTF8.GetBytes($"<office:document-content xmlns:office=\"{OfficeUri}\"/>");

    private static byte[] Package(params (string Name, byte[] Data)[] files)
    {
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (Stream mimetype = zip.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            {
                mimetype.Write(Encoding.ASCII.GetBytes(TextType));
            }

            foreach ((string name, byte[] data) in files)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return stream.ToArray();
    }

    private static byte[] Encrypted(byte[] package, string password)
    {
        using MemoryStream output = new();
        OdfEncryption.Encrypt(package, password, OdfEncryptionMethod.AesCbc, output);
        return output.ToArray();
    }

    private static byte[] Rewrite(byte[] package, string name, Func<byte[], byte[]> change)
    {
        using MemoryStream output = new();
        using (ZipArchive source = new(new MemoryStream(package), ZipArchiveMode.Read))
        using (ZipArchive target = new(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry entry in source.Entries)
            {
                using MemoryStream data = new();
                using (Stream input = entry.Open())
                {
                    input.CopyTo(data);
                }

                using Stream copy = target.CreateEntry(entry.FullName, CompressionLevel.NoCompression).Open();
                copy.Write(entry.FullName == name ? change(data.ToArray()) : data.ToArray());
            }
        }

        return output.ToArray();
    }

    private static byte[] Manifest(params (string Name, XElement Encryption)[] entries)
    {
        XElement manifest = new(M + "manifest", new XAttribute(XNamespace.Xmlns + "manifest", M.NamespaceName));
        foreach ((string name, XElement encryption) in entries)
        {
            manifest.Add(new XElement(M + "file-entry", new XAttribute(M + "full-path", name), encryption));
        }

        return Encoding.UTF8.GetBytes(manifest.ToString());
    }

    private static XElement Argon2Data(int memoryKib, int passes, string algorithm = "http://www.w3.org/2009/xmlenc11#aes256-gcm", int keySize = 32)
    {
        XNamespace loext = "urn:org:documentfoundation:names:experimental:office:xmlns:loext:1.0";
        return new XElement(
            M + "encryption-data",
            new XElement(M + "algorithm", new XAttribute(M + "algorithm-name", algorithm), new XAttribute(M + "initialisation-vector", "AAAAAAAAAAA=")),
            new XElement(
                M + "key-derivation",
                new XAttribute(M + "key-derivation-name", "urn:org:documentfoundation:names:experimental:office:manifest:argon2id"),
                new XAttribute(loext + "argon2-iterations", passes),
                new XAttribute(loext + "argon2-memory", memoryKib),
                new XAttribute(loext + "argon2-lanes", 1),
                new XAttribute(M + "salt", "AAAAAAAAAAAAAAAAAAAAAA=="),
                new XAttribute(M + "key-size", keySize)));
    }
}
