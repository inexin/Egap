using System.Buffers.Binary;
using System.Text;

using Egap.Documents.Office;

namespace Egap.Presentations.Tests;

/// <summary>
/// Writes small PowerPoint 97-2003 files for tests and fuzz seeds, from [MS-PPT]: a "PowerPoint Document" stream with a
/// DocumentContainer, a MainMasterContainer and a SlideContainer per slide (a title, a body and a filled rectangle drawn
/// with OfficeArt records), each user edit's PersistDirectoryAtom and UserEditAtom, and a "Current User" stream that names
/// the last edit.
/// </summary>
internal sealed class PptBuilder
{
    private const uint PlainToken = 0xE391C05F;
    private const uint EncryptedToken = 0xF3D1C4DF;
    private const int MasterId = unchecked((int)0x80000000);

    /// <summary>The slides: a title and a body text each; the body's lines end with a carriage return.</summary>
    public List<(string Title, string Body)> Slides { get; } = [];

    /// <summary>The slide size in master units (576 an inch): 10 by 7.5 inches by default.</summary>
    public (int Width, int Height) Size { get; set; } = (5760, 4320);

    /// <summary>The rectangle's fill as a COLORREF (0x00BBGGRR).</summary>
    public uint Fill { get; set; } = 0x0000FF;

    /// <summary>The rectangle's pVertices and pSegmentInfo arrays (IMsoArray, [MS-ODRAW] 2.3.6.1 and 2.3.6.2), as stored; null leaves them out.</summary>
    public (byte[] Vertices, byte[] Segments)? Freeform { get; set; }

    /// <summary>Whether the Current User stream says the file is encrypted.</summary>
    public bool Encrypted { get; set; }

    /// <summary>The title in the summary information; null writes no summary information.</summary>
    public string? Title { get; set; }

    /// <summary>Whether to leave the Current User stream out, so that the reader looks for the last user edit itself.</summary>
    public bool NoCurrentUser { get; set; }

    /// <summary>
    /// A second user edit, appended as PowerPoint appends a quick save: slide <c>Index</c> written again with a new title,
    /// its persist object pointed at the new record, the older edit kept.
    /// </summary>
    public (int Index, string Title)? Edit { get; set; }

    public byte[] Build()
    {
        using MemoryStream stream = new();
        Dictionary<int, int> offsets = [];
        int slides = Slides.Count;

        // Persist ids: 1 the document, 2 the main master, 3 on the slides.
        offsets[2] = (int)stream.Position;
        stream.Write(Master());
        for (int i = 0; i < slides; i++)
        {
            offsets[3 + i] = (int)stream.Position;
            stream.Write(Slide(Slides[i].Title, Slides[i].Body, i));
        }

        offsets[1] = (int)stream.Position;
        stream.Write(Document());
        int directory = (int)stream.Position;
        stream.Write(Directory(1, [.. Enumerable.Range(1, 2 + slides).Select(id => offsets[id])]));
        int edit = (int)stream.Position;
        stream.Write(UserEdit(lastEdit: 0, directory, seed: 3 + slides));

        if (Edit is { } change)
        {
            int at = (int)stream.Position;
            stream.Write(Slide(change.Title, Slides[change.Index].Body, change.Index));
            directory = (int)stream.Position;
            stream.Write(Directory(3 + change.Index, [at]));
            int newer = (int)stream.Position;
            stream.Write(UserEdit(edit, directory, seed: 3 + slides));
            edit = newer;
        }

        List<(string, byte[])> streams = [("PowerPoint Document", stream.ToArray())];
        if (!NoCurrentUser)
        {
            streams.Add(("Current User", CurrentUser(edit)));
        }

        if (Title is not null)
        {
            streams.Add(("\u0005SummaryInformation", Summary(Title)));
        }

        using MemoryStream file = new();
        CompoundFileWriter.Write(file, streams);
        return file.ToArray();
    }

    /// <summary>A record header ([MS-PPT] 2.3.1): version and instance, type and length, then the body.</summary>
    public static byte[] Record(int type, byte[] body, int instance = 0, int version = 0)
    {
        byte[] record = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(record, (ushort)((instance << 4) | version));
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), (ushort)type);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), body.Length);
        body.CopyTo(record, 8);
        return record;
    }

    public static byte[] Container(int type, params byte[][] children) => Container(type, 0, children);

    public static byte[] Container(int type, int instance, params byte[][] children) => Record(type, [.. children.SelectMany(c => c)], instance, 0xF);

    private static byte[] Ints(params int[] values)
    {
        byte[] bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
        }

        return bytes;
    }

    /// <summary>A summary information property set ([MS-OLEPS] 2.21): the code page (1252) and the title as an 8-bit string.</summary>
    public static byte[] Summary(string title)
    {
        byte[] text = [.. Encoding.Latin1.GetBytes(title), 0];
        int padded = (text.Length + 3) & ~3;
        byte[] set = new byte[8 + 16 + 8 + 8 + padded];
        BinaryPrimitives.WriteInt32LittleEndian(set, set.Length);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(8), 1);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(12), 24);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(16), 2);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(20), 32);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(24), 2);
        BinaryPrimitives.WriteInt16LittleEndian(set.AsSpan(28), 1252);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(32), 0x1E);
        BinaryPrimitives.WriteInt32LittleEndian(set.AsSpan(36), text.Length);
        text.CopyTo(set, 40);

        byte[] head = new byte[48];
        BinaryPrimitives.WriteUInt16LittleEndian(head, 0xFFFE);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(24), 1);
        new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9").ToByteArray().CopyTo(head, 28);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(44), 48);
        return [.. head, .. set];
    }

    private byte[] Document()
    {
        // DocumentAtom ([MS-PPT] 2.4.2): slide size, notes size, zoom, notes and handout master ids, first slide number,
        // slide size type and four flags.
        byte[] atom = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(atom, Size.Width);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(4), Size.Height);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(8), 4320);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(12), 5760);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(16), 1);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(20), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(32), 1);
        List<byte[]> slideList = [];
        for (int i = 0; i < Slides.Count; i++)
        {
            slideList.Add(Record(0x03F3, Ints(3 + i, 0, 0, 256 + i, 0)));
        }

        return Container(
            0x03E8,
            Record(0x03E9, atom, version: 1),
            Container(0x0FF0, 1, Record(0x03F3, Ints(2, 0, 0, MasterId, 0))),
            Container(0x0FF0, 0, [.. slideList]),
            Record(0x03EA, []));
    }

    private static byte[] Master()
    {
        byte[] scheme = Ints(0xFFFFFF, 0x000000, 0x808080, 0x000000, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00);
        return Container(0x03F8, SlideAtom(0, 0), Record(0x07F0, scheme, 6), Drawing(1, []));
    }

    private byte[] Slide(string title, string body, int index)
    {
        // Rectangles in master units: top, left, right, bottom.
        byte[][] shapes =
        [
            TextShape(2 + (index * 16), 202, (288, 288, 5472, 1008), 0, title),
            TextShape(3 + (index * 16), 202, (1296, 288, 5472, 3168), 4, body),
            Rectangle(4 + (index * 16), (3312, 4320, 5472, 4032)),
        ];
        return Container(0x03EE, SlideAtom(MasterId, 0), Drawing(2 + index, shapes), Record(0x07F0, Ints(0xFFFFFF, 0x000000, 0x808080, 0x000000, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00), 6));
    }

    /// <summary>A SlideAtom ([MS-PPT] 2.5.10): layout, placeholder types, master and notes ids, flags.</summary>
    private static byte[] SlideAtom(int master, int notes)
    {
        byte[] atom = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(12), master);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(16), notes);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(20), 0x0001);
        return Record(0x03EF, atom, version: 2);
    }

    /// <summary>A DrawingContainer with its OfficeArtDgContainer: the drawing, the patriarch group and the shapes.</summary>
    private static byte[] Drawing(int id, byte[][] shapes)
    {
        byte[] patriarch = Container(
            0xF004,
            Record(0xF009, new byte[16], version: 1),
            Record(0xF00A, Ints(id << 10, 0x5), 0, 2));
        byte[] group = Container(0xF003, [patriarch, .. shapes]);
        byte[] dg = Container(0xF002, Record(0xF008, Ints(shapes.Length + 1, (id << 10) + shapes.Length), id), group);
        return Container(0x040C, dg);
    }

    private static byte[] Anchor((int Top, int Left, int Right, int Bottom) box)
    {
        byte[] anchor = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(anchor, (short)box.Top);
        BinaryPrimitives.WriteInt16LittleEndian(anchor.AsSpan(2), (short)box.Left);
        BinaryPrimitives.WriteInt16LittleEndian(anchor.AsSpan(4), (short)box.Right);
        BinaryPrimitives.WriteInt16LittleEndian(anchor.AsSpan(6), (short)box.Bottom);
        return Record(0xF010, anchor);
    }

    /// <summary>A text box: FSP, anchor and a ClientTextbox with its TextHeaderAtom (text type) and TextCharsAtom.</summary>
    private static byte[] TextShape(int spid, int shapeType, (int, int, int, int) box, int textType, string text) => Container(
        0xF004,
        Record(0xF00A, Ints(spid, 0xA00), shapeType, 2),
        Anchor(box),
        Container(0xF00D, Record(0x0F9F, Ints(textType)), Record(0x0FA0, Encoding.Unicode.GetBytes(text))));

    /// <summary>A rectangle filled with <see cref="Fill"/> (fillColor and fFilled in its FOPT, [MS-ODRAW] 2.3.7).</summary>
    private byte[] Rectangle(int spid, (int, int, int, int) box)
    {
        int count = Freeform is null ? 2 : 4;
        byte[] options = new byte[count * 6];
        BinaryPrimitives.WriteUInt16LittleEndian(options, 0x0181);
        BinaryPrimitives.WriteUInt32LittleEndian(options.AsSpan(2), Fill);
        BinaryPrimitives.WriteUInt16LittleEndian(options.AsSpan(6), 0x01BF);
        BinaryPrimitives.WriteUInt32LittleEndian(options.AsSpan(8), 0x00100010);
        if (Freeform is { } freeform)
        {
            // Complex properties: the id with fComplex, the data's length, the data after the fixed entries.
            BinaryPrimitives.WriteUInt16LittleEndian(options.AsSpan(12), 0x8145);
            BinaryPrimitives.WriteInt32LittleEndian(options.AsSpan(14), freeform.Vertices.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(options.AsSpan(18), 0x8146);
            BinaryPrimitives.WriteInt32LittleEndian(options.AsSpan(20), freeform.Segments.Length);
            options = [.. options, .. freeform.Vertices, .. freeform.Segments];
        }

        return Container(
            0xF004,
            Record(0xF00A, Ints(spid, 0xA00), 1, 2),
            Record(0xF00B, options, count, 3),
            Anchor(box));
    }

    /// <summary>A PersistDirectoryAtom ([MS-PPT] 2.3.4): one run of offsets from <paramref name="first"/>.</summary>
    private static byte[] Directory(int first, int[] offsets) => Record(0x1772, Ints([first | (offsets.Length << 20), .. offsets]));

    /// <summary>A UserEditAtom ([MS-PPT] 2.3.3): last slide, versions, the older edit, the directory, the document's id and the seed.</summary>
    private static byte[] UserEdit(int lastEdit, int directory, int seed)
    {
        byte[] atom = new byte[28];
        BinaryPrimitives.WriteInt32LittleEndian(atom, 256);
        atom[6] = 3;
        atom[7] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(8), lastEdit);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(12), directory);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(16), 1);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(20), seed);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(24), 1);
        return Record(0x0FF5, atom);
    }

    /// <summary>A CurrentUserAtom ([MS-PPT] 2.3.2): size, token, the current edit, the user name and versions.</summary>
    private byte[] CurrentUser(int edit)
    {
        byte[] name = "Egap"u8.ToArray();
        byte[] atom = new byte[20 + name.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(atom, 20);
        BinaryPrimitives.WriteUInt32LittleEndian(atom.AsSpan(4), Encrypted ? EncryptedToken : PlainToken);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(8), edit);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(12), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(14), 0x03F4);
        atom[16] = 3;
        name.CopyTo(atom, 20);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(20 + name.Length), 8);
        return Record(0x0FF6, atom);
    }
}
