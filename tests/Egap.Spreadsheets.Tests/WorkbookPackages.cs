using System.IO.Compression;
using System.Text;

namespace Egap.Spreadsheets.Tests;

/// <summary>Builds small XLSX and XLSB packages part by part, for tests that need a file shaped a certain way.</summary>
internal static class WorkbookPackages
{
    public const string Main = XlsxSeed.Main;
    public const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string Ml = "application/vnd.openxmlformats-officedocument.spreadsheetml.";

    /// <summary>A relationships part: (id, type after the officeDocument relationships namespace, target).</summary>
    public static string Relationships(params (string Id, string Type, string Target)[] items) =>
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + string.Concat(items.Select(i => $"<Relationship Id=\"{i.Id}\" Type=\"{Rel}{i.Type}\" Target=\"{i.Target}\"/>"))
        + "</Relationships>";

    /// <summary>A workbook of one sheet: what follows its sheetData, its relationships and the parts they name.</summary>
    public static MemoryStream XlsxFile(string sheetData = "", string after = "", (string Id, string Type, string Target)[]? sheetRels = null,
        (string Name, string Xml)[]? parts = null, string? sheets = null,
        string before = "", (string Id, string Type, string Target)[]? workbookRels = null)
    {
        List<(string, byte[])> files =
        [
            ("[Content_Types].xml", Bytes("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + $"<Override PartName=\"/xl/workbook.xml\" ContentType=\"{Ml}sheet.main+xml\"/></Types>")),
            ("_rels/.rels", Bytes(Relationships(("rId1", "officeDocument", "xl/workbook.xml")))),
            ("xl/workbook.xml", Bytes($"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel.TrimEnd('/')}\"><sheets>"
                + (sheets ?? "<sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/>") + "</sheets></workbook>")),
            ("xl/_rels/workbook.xml.rels", Bytes(Relationships([("rId1", "worksheet", "worksheets/sheet1.xml"), .. workbookRels ?? []]))),
            ("xl/worksheets/sheet1.xml", Bytes($"<worksheet xmlns=\"{Main}\" xmlns:r=\"{Rel.TrimEnd('/')}\">{before}<sheetData>{sheetData}</sheetData>{after}</worksheet>")),
        ];
        if (sheetRels is not null)
        {
            files.Add(("xl/worksheets/_rels/sheet1.xml.rels", Bytes(Relationships(sheetRels))));
        }

        files.AddRange((parts ?? []).Select(p => (p.Name, Bytes(p.Xml))));
        return Zip(files);
    }

    /// <summary>An XLSB record: its type, its length and its fields, a string as a wide string.</summary>
    public static byte[] Record(int type, params object[] fields)
    {
        byte[] body = Join(fields);
        MemoryStream made = new();
        if (type >= 128)
        {
            made.WriteByte((byte)(type | 0x80));
            made.WriteByte((byte)(type >> 7));
        }
        else
        {
            made.WriteByte((byte)type);
        }

        int length = body.Length;
        do
        {
            made.WriteByte((byte)((length & 0x7F) | (length > 0x7F ? 0x80 : 0)));
            length >>= 7;
        }
        while (length > 0);

        made.Write(body);
        return made.ToArray();
    }

    public static byte[] Join(params object[] fields)
    {
        MemoryStream made = new();
        foreach (object field in fields)
        {
            made.Write(field switch
            {
                byte b => [b],
                ushort u => BitConverter.GetBytes(u),
                int i => BitConverter.GetBytes(i),
                uint i => BitConverter.GetBytes(i),
                double d => BitConverter.GetBytes(d),
                string s => [.. BitConverter.GetBytes(s.Length), .. Encoding.Unicode.GetBytes(s)],
                byte[] b => b,
                _ => throw new ArgumentException(field.GetType().Name),
            });
        }

        return made.ToArray();
    }

    /// <summary>A formula's tokens and extra data as a record holds them.</summary>
    public static byte[] Formula(byte[] tokens, byte[]? extra = null) => Join(tokens.Length, tokens, (extra ?? []).Length, extra ?? []);

    public static byte[] Row(int row) => Record(0, row, 0, (ushort)300, (byte)0, (byte)0, (byte)0, 0);

    public static byte[] NumberCell(int column, double value) => Record(5, column, 0, value);

    public static byte[] FormulaCell(int column, double value, byte[] tokens, byte[]? extra = null) =>
        Record(9, column, 0, value, (ushort)0, Formula(tokens, extra));

    public static byte[] Sheet(string relationshipId, string name) => Record(156, 0, 1, relationshipId, name);

    /// <summary>
    /// An XLSB workbook of one sheet: the records of its sheet data, those after it, those of the workbook part, the sheet's
    /// relationships, the workbook's further ones and the further parts.
    /// </summary>
    public static MemoryStream XlsbFile(byte[]? data = null, byte[]? after = null, byte[]? workbook = null, byte[]? sheets = null,
        (string Id, string Type, string Target)[]? sheetRels = null, (string Id, string Type, string Target)[]? workbookRels = null,
        (string Name, byte[] Data)[]? parts = null, byte[]? before = null)
    {
        List<(string, byte[])> files =
        [
            ("[Content_Types].xml", Bytes("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Default Extension=\"png\" ContentType=\"image/png\"/>"
                + "<Default Extension=\"bin\" ContentType=\"application/vnd.ms-excel.worksheet\"/>"
                + "<Override PartName=\"/xl/workbook.bin\" ContentType=\"application/vnd.ms-excel.sheet.binary.macroEnabled.main\"/></Types>")),
            ("_rels/.rels", Bytes(Relationships(("rId1", "officeDocument", "xl/workbook.bin")))),
            ("xl/_rels/workbook.bin.rels", Bytes(Relationships([("rId1", "worksheet", "worksheets/sheet1.bin"), .. workbookRels ?? []]))),
            ("xl/workbook.bin", Join(Record(131), sheets ?? Sheet("rId1", "Sheet1"), workbook ?? [], Record(132))),
            ("xl/worksheets/sheet1.bin", Join(Record(129), before ?? [], Record(145), data ?? [], Record(146), after ?? [], Record(130))),
        ];
        if (sheetRels is not null)
        {
            files.Add(("xl/worksheets/_rels/sheet1.bin.rels", Bytes(Relationships(sheetRels))));
        }

        files.AddRange(parts ?? []);
        return Zip(files);
    }

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static MemoryStream Zip(List<(string Name, byte[] Data)> files)
    {
        MemoryStream made = new();
        using (ZipArchive zip = new(made, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in files)
            {
                using Stream part = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                part.Write(data);
            }
        }

        made.Position = 0;
        return made;
    }
}
