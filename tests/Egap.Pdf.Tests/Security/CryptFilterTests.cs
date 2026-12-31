using System.Security.Cryptography;
using System.Text;

using Egap.Pdf.Filters;
using Egap.Pdf.IO;
using Egap.Pdf.Objects;
using Egap.Pdf.Security;
using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Security;

/// <summary>Crypt filters: the one for embedded files, the ones a stream names, and key lengths.</summary>
public sealed class CryptFilterTests
{
    private const string Password = "user";

    private static readonly byte[] Id = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];

    // Random bytes: Flate stores them as they are, so a file that holds them in the clear is seen to.
    private static readonly byte[] Secret = [.. Enumerable.Range(0, 2000).Select(i => (byte)((i * 7919) ^ (i >> 3)))];

    [Fact]
    public void EmbeddedFilesUseTheirOwnCryptFilter()
    {
        byte[] file = Aes256File(dictionary =>
        {
            dictionary["StmF"] = PdfName.Get("Identity");
            dictionary["StrF"] = PdfName.Get("Identity");
            dictionary["EFF"] = PdfName.Get("StdCF");
        }, "/Type /EmbeddedFile", "StdCF");

        byte[] added = [.. Secret.Select(b => (byte)~b)];
        using MemoryStream saved = new();
        using (PdfDocument pdf = PdfDocument.Open(file, new PdfReadOptions { Password = Password }))
        {
            Assert.Equal(Secret, Attachment(pdf, "a.bin").GetBytes());
            pdf.Attachments.Add("b.bin", added);
            pdf.Save(saved);
        }

        Assert.Equal(-1, saved.ToArray().AsSpan().IndexOf(added.AsSpan(0, 64)));
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { Password = Password, Strict = true });
        Assert.Equal(added, Attachment(reopened, "b.bin").GetBytes());
        Assert.Equal(Secret, Attachment(reopened, "a.bin").GetBytes());
    }

    [Fact]
    public void AnObjectPastAReadLimitDoesNotStopOtherStreamsBeingRead()
    {
        byte[] file = Aes256File(dictionary =>
        {
            dictionary["StmF"] = PdfName.Get("Identity");
            dictionary["StrF"] = PdfName.Get("Identity");
            dictionary["EFF"] = PdfName.Get("StdCF");
        }, "", "StdCF", new string('[', 40) + new string(']', 40));

        using PdfDocument pdf = PdfDocument.Open(file, new PdfReadOptions { Password = Password, MaxNestingDepth = 20 });

        Assert.Equal(Secret, Attachment(pdf, "a.bin").Stream!.GetDecodedBytes());
    }

    [Fact]
    public void AFileSpecificationThatNamesAnUnreadableObjectDoesNotStopOtherStreamsBeingRead()
    {
        byte[] file = Aes256File(dictionary =>
        {
            dictionary["StmF"] = PdfName.Get("Identity");
            dictionary["StrF"] = PdfName.Get("Identity");
            dictionary["EFF"] = PdfName.Get("StdCF");
        }, "", "StdCF", new string('[', 40) + new string(']', 40), "<< /Type /Filespec /EF << /F 7 0 R >> >>");

        using PdfDocument pdf = PdfDocument.Open(file, new PdfReadOptions { Password = Password, MaxNestingDepth = 20 });

        Assert.Equal(Secret, Attachment(pdf, "a.bin").Stream!.GetDecodedBytes());
    }

    [Theory]
    [InlineData(PdfSaveMode.Incremental)]
    [InlineData(PdfSaveMode.Rewrite)]
    public void AnEmbeddedFileWithoutATypeUsesTheFilesCryptFilter(PdfSaveMode mode)
    {
        byte[] file = Aes256File(dictionary =>
        {
            dictionary["StmF"] = PdfName.Get("Identity");
            dictionary["StrF"] = PdfName.Get("Identity");
            dictionary["EFF"] = PdfName.Get("StdCF");
        }, "", "StdCF");

        using MemoryStream saved = new();
        using (PdfDocument pdf = PdfDocument.Open(file, new PdfReadOptions { Password = Password }))
        {
            PdfStream stream = Attachment(pdf, "a.bin").Stream!;
            Assert.Equal(Secret, stream.GetDecodedBytes());
            stream.Dictionary["Subtype"] = PdfName.Get("application/octet-stream");
            pdf.Save(saved, new PdfSaveOptions { Mode = mode });
        }

        Assert.Equal(-1, saved.ToArray().AsSpan(mode == PdfSaveMode.Incremental ? file.Length : 0).IndexOf(Secret.AsSpan(0, 64)));
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { Password = Password, Strict = true });
        Assert.Equal(Secret, Attachment(reopened, "a.bin").GetBytes());
    }

    [Theory]
    [InlineData("DocCF")]
    [InlineData("Identity")]
    public void NewEncryptionEncryptsStreamsThatNamedACryptFilter(string name)
    {
        byte[] file = Aes256File(
            dictionary =>
            {
                PdfDictionary filters = dictionary.Get<PdfDictionary>("CF")!;
                filters["DocCF"] = filters.Get<PdfDictionary>("StdCF")!.Clone();
            },
            $"/Type /EmbeddedFile /Filter [/Crypt /FlateDecode] /DecodeParms [<< /Name /{name} >> null]",
            name);

        using MemoryStream saved = new();
        using (PdfDocument pdf = PdfDocument.Open(file, new PdfReadOptions { Password = Password }))
        {
            Assert.Equal(Secret, Attachment(pdf, "a.bin").GetBytes());
            pdf.Save(saved, new PdfSaveOptions { Encryption = PdfEncryption.Aes256("new", "owner") });
        }

        Assert.Equal(-1, saved.ToArray().AsSpan().IndexOf(Secret.AsSpan(0, 64)));
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { Password = "new", Strict = true });
        PdfAttachment attachment = Attachment(reopened, "a.bin");
        Assert.Equal(Secret, attachment.GetBytes());
        PdfStream stream = attachment.Stream!;
        Assert.Equal(["FlateDecode"], stream.Filters.Select(f => f.Value));
    }

    [Fact]
    public void AVersion4KeyIs128BitsWhenNoLengthIsGiven()
    {
        using PdfDocument opened = PdfDocument.Open(Version4File("V2", null, keyBytes: 16));

        Assert.Single(opened.Pages);
    }

    [Fact]
    public void AesKeysAre128BitsWhateverTheLengthSays()
    {
        byte[] file = Version4File("AESV2", 5, keyBytes: 5);

        Assert.ThrowsAny<PdfException>(() =>
        {
            using PdfDocument pdf = PdfDocument.Open(file);
            return pdf.Catalog.Get<PdfStream>("Metadata")!.GetDecodedBytes();
        });

        // The same length over a key of 128 bits opens.
        using PdfDocument opened = PdfDocument.Open(Version4File("AESV2", 5, keyBytes: 16));
        Assert.NotNull(opened.Catalog.Get<PdfStream>("Metadata")!.GetDecodedBytes());
    }

    [Fact]
    public void Aes256NeedsRevisionFive()
    {
        Assert.Throws<PdfException>(() => PdfDocument.Open(Version4File("AESV3", 16, keyBytes: 16)));
    }

    [Fact]
    public void AnAesFilterAStreamNamesNeedsAKeyOfItsSize()
    {
        byte[] file = Version4File("V2", 5, keyBytes: 5, streamFilter: "/Filter /Crypt /DecodeParms << /Name /Other >>");

        using PdfDocument pdf = PdfDocument.Open(file);

        Assert.Throws<PdfException>(() => pdf.Catalog.Get<PdfStream>("Metadata")!.GetDecodedBytes());
    }

    private static PdfAttachment Attachment(PdfDocument pdf, string name)
    {
        Assert.True(pdf.Attachments.TryGet(name, out PdfAttachment attachment));
        return attachment;
    }

    /// <summary>A one-page file with an attachment, <c>a.bin</c>, in an AES-256 encryption changed by <paramref name="change"/>.</summary>
    private static byte[] Aes256File(Action<PdfDictionary> change, string streamEntries, string cryptFilter, string extra = "null", string another = "null")
    {
        (StandardSecurityHandler _, PdfDictionary dictionary) = StandardSecurityHandler.CreateAes256(Password, "owner", PdfPermissions.All, new WarningLog(strict: false));
        change(dictionary);
        StandardSecurityHandler handler = StandardSecurityHandler.Open(dictionary, Id, Password, new WarningLog(strict: false));
        byte[] data = streamEntries.Contains("FlateDecode", StringComparison.Ordinal) ? FlateFilter.Encode(Secret) : Secret;

        ByteWriter encryption = new();
        ObjectWriter.Write(dictionary, encryption);
        FileBuilder file = new("%PDF-2.0\n%âãÏÓ\n");
        file.Object(1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [<612E62696E> 4 0 R] >> >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Object(4, "<< /Type /Filespec /EF << /F 5 0 R >> >>")
            .Stream(5, streamEntries, handler.EncryptStream(data, 5, 0, cryptFilter, deterministic: true))
            .Object(6, Encoding.Latin1.GetString(encryption.WrittenSpan))
            .Object(7, extra)
            .Object(8, another);
        long xref = file.XrefTable($"/Root 1 0 R /Encrypt 6 0 R /Size 9 /ID [<{Convert.ToHexString(Id)}> <{Convert.ToHexString(Id)}>]");
        return file.StartXref(xref).ToArray();
    }

    /// <summary>
    /// A file of /V 4 /R 4 encryption with an empty user password whose <c>/U</c> is made for a key of
    /// <paramref name="keyBytes"/> bytes, with <paramref name="method"/> and /Length <paramref name="length"/>, and one
    /// stream, the metadata.
    /// </summary>
    private static byte[] Version4File(string method, int? length, int keyBytes, string streamFilter = "")
    {
        byte[] padding = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
        byte[] owner = new byte[32];
        const int permissions = -4;

#pragma warning disable CA5351 // the format's own hash
        // Algorithm 2: the file key; Algorithm 5: /U.
        byte[] hash = MD5.HashData([.. padding, .. owner, .. BitConverter.GetBytes(permissions), .. Id]);
        for (int i = 0; i < 50; i++)
        {
            hash = MD5.HashData(hash.AsSpan(0, keyBytes));
        }

        byte[] key = hash[..keyBytes];
        byte[] user = Rc4.Apply(key, MD5.HashData([.. padding, .. Id]));
#pragma warning restore CA5351
        for (int i = 1; i <= 19; i++)
        {
            user = Rc4.Apply([.. key.Select(b => (byte)(b ^ i))], user);
        }

        string extra = method == "V2" && streamFilter.Length > 0 ? " /Other << /CFM /AESV2 >>" : "";
        FileBuilder file = new();
        file.Object(1, "<< /Type /Catalog /Pages 2 0 R /Metadata 4 0 R >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Stream(4, streamFilter, new byte[32])
            .Object(5, $"<< /Filter /Standard /V 4 /R 4 {(length is null ? "" : "/Length 40")} /CF << /StdCF << /CFM /{method} {(length is null ? "" : $"/Length {length}")} >>{extra} >> "
                + $"/StmF /StdCF /StrF /StdCF /P {permissions} /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(user)}{new string('0', 32)}> >>");
        long xref = file.XrefTable($"/Root 1 0 R /Encrypt 5 0 R /Size 6 /ID [<{Convert.ToHexString(Id)}> <{Convert.ToHexString(Id)}>]");
        return file.StartXref(xref).ToArray();
    }
}
