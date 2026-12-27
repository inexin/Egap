using System.Buffers.Binary;
using System.Text;

using Egap.Documents.Office;

namespace Egap.Presentations.Tests;

/// <summary>
/// Writes small PowerPoint 97-2003 files for tests and fuzz seeds, from [MS-PPT]: a "PowerPoint Document" stream with a
/// DocumentContainer, a MainMasterContainer and a SlideContainer per slide (a title, a body and a filled rectangle drawn
/// with OfficeArt records), each user edit's PersistDirectoryAtom and UserEditAtom, and a "Current User" stream that names
/// the last edit; a picture in the "Pictures" stream, the summary information, and with a password the file is encrypted
/// as [MS-PPT] 2.3.7 says (<see cref="PptEncryptor"/>).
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

    /// <summary>Whether the Current User stream says the file is encrypted (without a <see cref="Password"/>, nothing else is).</summary>
    public bool Encrypted { get; set; }

    /// <summary>The password to encrypt the file with (RC4 CryptoAPI); null writes it in clear.</summary>
    public string? Password { get; set; }

    /// <summary>The key size of the encryption in bits: 40 to 128.</summary>
    public int KeyBits { get; set; } = 128;

    /// <summary>Whether an encrypted file keeps its summary information in clear (fDocProps) rather than in "EncryptedSummary".</summary>
    public bool ClearProperties { get; set; }

    /// <summary>A PNG picture for the first slide, in the Pictures stream; null for none.</summary>
    public byte[]? Picture { get; set; }

    /// <summary>The picture's blip record, in place of the one made from <see cref="Picture"/>.</summary>
    public byte[]? PictureRecord { get; set; }

    /// <summary>A WAV sound the picture plays (an ExWAVAudioEmbeddedContainer and the SoundCollectionContainer); needs <see cref="Picture"/>.</summary>
    public byte[]? Sound { get; set; }

    /// <summary>A movie's path the picture plays (an ExMCIMovieContainer); needs <see cref="Picture"/>.</summary>
    public string? Movie { get; set; }

    /// <summary>
    /// Whether the first slide gets a table as PowerPoint 97-2003 stores one: a group with tableProperties' fIsTable whose
    /// cells are text rectangles ("Head" across both columns, then "A" and "B") and whose border is a line under the first row.
    /// </summary>
    public bool Table { get; set; }

    /// <summary>
    /// Whether the first slide gets animations as PowerPoint 2002 and later store them (an ExtTimeNodeContainer tree and a
    /// BuildListContainer in its ___PPT10 tag): the main sequence's first click fades the body's first five characters in,
    /// and the rectangle spins with it, slowing down at the end; the body builds by first-level paragraphs.
    /// </summary>
    public bool Animations { get; set; }

    /// <summary>The title in the summary information; null writes no summary information.</summary>
    public string? Title { get; set; }

    /// <summary>Whether to leave the Current User stream out, so that the reader looks for the last user edit itself.</summary>
    public bool NoCurrentUser { get; set; }

    /// <summary>
    /// A second user edit, appended as PowerPoint appends a quick save: slide <c>Index</c> written again with a new title,
    /// its persist object pointed at the new record, the older edit kept.
    /// </summary>
    public (int Index, string Title)? Edit { get; set; }

    /// <summary>How many times each slide, and the master, is named in its list.</summary>
    public int Entries { get; set; } = 1;

    /// <summary>Records added to the main master's container.</summary>
    public byte[] MasterRecords { get; set; } = [];

    /// <summary>Shape records added to the main master's drawing.</summary>
    public List<byte[]> MasterShapes { get; } = [];

    /// <summary>A second main master with its own colour scheme and records, listed after the first; null for none.</summary>
    public (int[] Scheme, byte[] Records)? SecondMaster { get; set; }

    /// <summary>
    /// A title master of the last main master, which the first slide follows: its colour scheme and its background's COLORREF
    /// (null follows the main master's); null for no title master.
    /// </summary>
    public (int[] Scheme, uint? Background)? TitleMaster { get; set; }

    /// <summary>Whether the title master's SlideAtom says it uses its main master's scheme (0x2).</summary>
    public bool TitleMasterFollowsScheme { get; set; }

    /// <summary>The first slide's colour scheme, which its SlideAtom flags (0x1) make it use; null writes the master's.</summary>
    public int[]? SlideScheme { get; set; }

    /// <summary>The slides' SlideAtom flags: 0x1 follows the master's objects, 0x2 its scheme, 0x4 its background.</summary>
    public int SlideFlags { get; set; } = 0x0001;

    /// <summary>Records added to the document's container, and to the first slide's.</summary>
    public (byte[] Document, byte[] Slide) Records { get; set; } = ([], []);

    /// <summary>Text records after the first slide's entry in the slide list, which an OutlineTextRefAtom names.</summary>
    public byte[] Outline { get; set; } = [];

    /// <summary>Shape records added to the first slide's drawing.</summary>
    public List<byte[]> Shapes { get; } = [];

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
        stream.Write(Document(TitleMaster is null ? 0 : 3 + slides + (SecondMaster is null ? 0 : 1)));

        if (SecondMaster is { } second)
        {
            // Persist id 3 + slides: an encrypted file of two masters is not written.
            offsets[3 + slides] = (int)stream.Position;
            stream.Write(Container(0x03F8, SlideAtom(0, 0), Record(0x07F0, Ints(second.Scheme), 1), Drawing(1, []), second.Records));
        }

        int titleMaster = 0;
        if (TitleMaster is { } title)
        {
            titleMaster = offsets.Count + 1;
            offsets[titleMaster] = (int)stream.Position;
            stream.Write(TitleMasterContainer(title.Scheme, title.Background));
        }

        // An encrypted file's CryptSession10Container is the persist object after the slides.
        PptEncryptor? encryptor = Password is null ? null : new(Password, KeyBits, [.. Enumerable.Range(0, 16).Select(i => (byte)(200 - i))]);
        int crypt = 0;
        if (encryptor is not null)
        {
            crypt = offsets.Count + 1;
            offsets[crypt] = (int)stream.Position;
            stream.Write(Record(0x2F14, encryptor.Info(ClearProperties), 0, 0xF));
        }

        int count = offsets.Count;
        int directory = (int)stream.Position;
        stream.Write(Directory(1, [.. Enumerable.Range(1, count).Select(id => offsets[id])]));
        int edit = (int)stream.Position;
        stream.Write(UserEdit(lastEdit: 0, directory, seed: 1 + count, crypt));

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

        byte[] document = stream.ToArray();
        byte[]? pictures = Picture is null ? null : PictureRecord ?? Blip(Picture);
        if (encryptor is not null)
        {
            // Each persist object, its record header too, is one run of the key of its id; the user edit and the
            // persist directory stay in clear.
            foreach ((int id, int at) in offsets)
            {
                if (id != crypt)
                {
                    encryptor.Encrypt(document.AsSpan(at, 8 + BinaryPrimitives.ReadInt32LittleEndian(document.AsSpan(at + 4))), (uint)id);
                }
            }

            if (pictures is not null)
            {
                // The picture's fields, each with a fresh run of the key of block 0: header, UID, tag, data.
                foreach ((int at, int length) in (ReadOnlySpan<(int, int)>)[(0, 8), (8, 16), (24, 1), (25, pictures.Length - 25)])
                {
                    encryptor.Encrypt(pictures.AsSpan(at, length), 0);
                }
            }
        }

        List<(string, byte[])> streams = [("PowerPoint Document", document)];
        if (!NoCurrentUser)
        {
            streams.Add(("Current User", CurrentUser(edit)));
        }

        if (pictures is not null)
        {
            streams.Add(("Pictures", pictures));
        }

        if (Title is not null)
        {
            byte[] summary = Summary(Title);
            if (encryptor is null || ClearProperties)
            {
                streams.Add(("\u0005SummaryInformation", summary));
            }
            else
            {
                streams.Add(("EncryptedSummary", EncryptedSummary(summary, encryptor)));
                streams.Add(("\u0005DocumentSummaryInformation", []));
            }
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

    /// <summary>An OfficeArtBlipPNG ([MS-ODRAW] 2.2.28): an MD4-sized UID, the tag, the PNG.</summary>
    private static byte[] Blip(byte[] png) => Record(0xF01E, [.. new byte[16], 0xFF, .. png], 0x6E0);

    /// <summary>
    /// The drawing group: an OfficeArtDggContainer with its FDGG and a blip store of one OfficeArtFBSE ([MS-ODRAW] 2.2.32)
    /// whose foDelay points at the picture in the Pictures stream.
    /// </summary>
    private byte[] DrawingGroup()
    {
        byte[] fbse = new byte[36];
        fbse[0] = 6;
        fbse[1] = 6;
        BinaryPrimitives.WriteInt32LittleEndian(fbse.AsSpan(20), PictureRecord?.Length ?? (8 + 17 + Picture!.Length));
        BinaryPrimitives.WriteInt32LittleEndian(fbse.AsSpan(24), 1);
        BinaryPrimitives.WriteInt32LittleEndian(fbse.AsSpan(28), 0);
        byte[] dgg = Container(0xF000, Record(0xF006, Ints(2048, 2, 1, 1), 0), Container(0xF001, 1, Record(0xF007, fbse, 6, 2)));
        return Container(0x040B, dgg);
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

    /// <summary>
    /// The "EncryptedSummary" stream ([MS-OFFCRYPTO] 2.3.5.4): the descriptors' offset and size, the summary information
    /// with the key of block 0, then the descriptor count and the one EncryptedStreamDescriptor in one run of the key of
    /// block 0. The offset and size are encrypted too.
    /// </summary>
    private static byte[] EncryptedSummary(byte[] summary, PptEncryptor encryptor)
    {
        byte[] data = [.. summary];
        encryptor.Encrypt(data, 0);
        byte[] name = Encoding.Unicode.GetBytes("\u0005SummaryInformation");
        byte[] descriptors = new byte[4 + 16 + name.Length + 2];
        BinaryPrimitives.WriteInt32LittleEndian(descriptors, 1);
        BinaryPrimitives.WriteInt32LittleEndian(descriptors.AsSpan(4), 8);
        BinaryPrimitives.WriteInt32LittleEndian(descriptors.AsSpan(8), data.Length);
        descriptors[14] = (byte)(name.Length / 2);
        descriptors[15] = 1;
        name.CopyTo(descriptors, 20);
        encryptor.Encrypt(descriptors, 0);
        byte[] head = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(head, 8 + data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), descriptors.Length);
        encryptor.Encrypt(head, 0);
        return [.. head, .. data, .. descriptors];
    }

    private byte[] TitleMasterContainer(int[] scheme, uint? background)
    {
        // The background is a shape of the drawing outside its groups, with fBackground (FSP) and its fill colour.
        byte[] drawing = Container(0x040C, Container(0xF002, Record(0xF008, Ints(1, 0x2800), 10), Container(0xF003, Container(
            0xF004, Record(0xF009, new byte[16], version: 1), Record(0xF00A, Ints(0x2800, 0x5), 0, 2))),
            background is { } color ? Container(0xF004, Record(0xF00A, Ints(0x2801, 0x400), 1, 2),
                Record(0xF00B, [0x81, 0x01, .. BitConverter.GetBytes(color), 0xBF, 0x01, 0x10, 0x00, 0x10, 0x00], 2, 3)) : []));
        return Container(0x03EE, SlideAtom(SecondMaster is null ? MasterId : MasterId + 1, 0, (background is null ? 0x5 : 0x1) | (TitleMasterFollowsScheme ? 0x2 : 0)), drawing, Record(0x07F0, Ints(scheme), 1));
    }

    private byte[] Document(int titleMaster)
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
            for (int entry = 0; entry < Entries; entry++)
            {
                slideList.Add(Record(0x03F3, Ints(3 + i, 0, 0, 256 + i, 0)));
            }

            if (i == 0)
            {
                slideList.Add(Outline);
            }
        }

        return Container(
            0x03E8,
            Record(0x03E9, atom, version: 1),
            Container(0x0FF0, 1, [.. Enumerable.Repeat(Record(0x03F3, Ints(2, 0, 0, MasterId, 0)), Entries),
                SecondMaster is null ? [] : Record(0x03F3, Ints(3 + Slides.Count, 0, 0, MasterId + 1, 0)),
                titleMaster == 0 ? [] : Record(0x03F3, Ints(titleMaster, 0, 0, MasterId + 2, 0))]),
            Container(0x0FF0, 0, [.. slideList]),
            Picture is null ? [] : DrawingGroup(),
            Sound is null && Movie is null ? [] : Container(0x0409, [Record(0x040A, Ints(2)), .. MediaObjects()]),
            Sound is null ? [] : Container(0x07E4, Record(0x07E5, Ints(1)), Container(0x07E6,
                Record(0x0FBA, Encoding.Unicode.GetBytes("tone.wav"), 0), Record(0x0FBA, Encoding.Unicode.GetBytes(".WAV"), 1),
                Record(0x0FBA, Encoding.Unicode.GetBytes("7"), 2), Record(0x07E7, Sound))),
            Records.Document,
            Record(0x03EA, []));
    }

    private byte[] Master()
    {
        byte[] scheme = Ints(0xFFFFFF, 0x000000, 0x808080, 0x000000, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00);
        return Container(0x03F8, SlideAtom(0, 0), Record(0x07F0, scheme, 6), Drawing(1, [.. MasterShapes]), MasterRecords);
    }

    private byte[] Slide(string title, string body, int index)
    {
        // Rectangles in master units: top, left, right, bottom.
        byte[][] shapes =
        [
            TextShape(2 + (index * 16), 202, (288, 288, 5472, 1008), 0, title),
            TextShape(3 + (index * 16), 202, (1296, 288, 5472, 3168), 4, body),
            Rectangle(4 + (index * 16), (3312, 4320, 5472, 4032)),
            .. Picture is not null && index == 0 ? [PictureShape(5, (3312, 288, 1440, 4032), Sound is not null ? 1 : Movie is not null ? 2 : 0)] : (byte[][])[],
            .. Table && index == 0 ? [TableGroup(6)] : (byte[][])[],
            .. index == 0 ? Shapes : [],
        ];
        return Container(
            0x03EE,
            SlideAtom(TitleMaster is not null && index == 0 ? MasterId + 2 : MasterId, 0, SlideFlags),
            Drawing(2 + index, shapes),
            Record(0x07F0, Ints((index == 0 ? SlideScheme : null) ?? [0xFFFFFF, 0x000000, 0x808080, 0x000000, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00]), index == 0 && SlideScheme is not null ? 1 : 6),
            Animations && index == 0 ? Container(0x1388, Container(0x138A, Record(0x0FBA, Encoding.Unicode.GetBytes("___PPT10")), Record(0x138B, [.. TimeTree(3, 4), .. BuildList(3)]))) : [],
            index == 0 ? Records.Slide : []);
    }

    /// <summary>
    /// A slide's time node tree ([MS-PPT] 2.8.15): the root, the main sequence (next on onNext, previous on onPrev), a click
    /// group, then the fade entrance of the text shape's first characters (a set of style.visibility and a fade effect) and
    /// the spin emphasis of the other shape (a rotation by 360 degrees, decelerating over its last half).
    /// </summary>
    private static byte[] TimeTree(int text, int shape)
    {
        byte[] fade = TimeNode(0, null, [Property(0x0B, 1), Property(0x09, 10), Property(0x0A, 0), Property(0x14, 1), Property(0x13, 0)],
            [Condition(1, 0, 0, 0, null)],
            TimeNode(3, 1, [], [], Container(0xF131, Record(0xF13A, Ints(1, 0)), Variant(1, "visible"), Behavior(text, 2, "style.visibility"))),
            TimeNode(3, 500, [], [], Container(0xF12D, Record(0xF136, Ints(3, 0)), Variant(1, "fade"), Behavior(text, 2, null))));
        byte[] spinBehavior = Container(0xF12F, Record(0xF138, [.. Ints(1), .. Single(360), .. Single(0), .. Single(0), .. Ints(0)]), Behavior(shape, 0, null));
        byte[] spin = TimeNode(0, null, [Property(0x0B, 3), Property(0x09, 8), Property(0x14, 2), Property(0x13, 0)],
            [Condition(1, 0, 0, 0, null), Record(0xF129, [.. Ints(4), .. Single(0.5f)])],
            TimeNode(3, 2000, [], [], spinBehavior));
        byte[] click = TimeNode(0, null, [], [Condition(1, 0, 0, -1, null)], TimeNode(0, null, [], [Condition(1, 0, 0, 0, null)], fade, spin));
        byte[] sequence = Record(0xF141, Ints(1, 1, 0, 0, 0x3));
        byte[] main = TimeNode(1, null, [Property(0x14, 4)],
            [sequence, Condition(3, 1, 9, 0, Container(0xF13C, Record(0x2B01, []))), Condition(4, 1, 10, 0, Container(0xF13C, Record(0x2B01, [])))],
            click);
        return TimeNode(0, -1, [Property(0x14, 9)], [], main);

        // A TimeVariant4TimeNode holding an integer ([MS-PPT] 2.8.80), its instance the property id.
        static byte[] Property(int id, int value) => Record(0xF142, [0x01, .. Ints(value)], id);

        // A TimeConditionContainer: its instance (1 begin ... 4 previous), the TimeConditionAtom and the trigger's element.
        static byte[] Condition(int instance, int trigger, int evt, int delay, byte[]? visual) =>
            Container(0xF125, instance, Record(0xF128, Ints(trigger, evt, 0, delay)), visual ?? []);
    }

    /// <summary>
    /// An ExtTimeNodeContainer: a TimeNodeAtom of the type (0 parallel, 1 sequential, 3 behavior) with its duration when
    /// given (and fill hold), its property list, then the other records and the children.
    /// </summary>
    internal static byte[] TimeNode(int type, int? duration, byte[][] properties, byte[][] records, params byte[][] children)
    {
        byte[] atom = Ints(0, 0, type, 0, 0, 0, duration ?? 0, duration is null ? 0x1 : 0x11);
        byte[] list = properties.Length == 0 ? [] : Container(0xF13D, properties);
        byte[][] behaviors = records.Where(r => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(2)) is >= 0xF12B and <= 0xF132).ToArray();
        byte[][] rest = records.Except(behaviors).ToArray();
        return Container(0xF144, 1, [Record(0xF127, atom), list, .. behaviors, .. rest, .. children]);
    }

    /// <summary>A TimeBehaviorContainer: its atom (attribute names used when given), the names and the target shape's text range or the shape.</summary>
    internal static byte[] Behavior(int spid, int visual, string? name)
    {
        byte[] names = name is null ? [] : Container(0xF13E, 1, Variant(1, name));
        byte[] target = Container(0xF13C, Record(0x2AFB, Ints(visual, 1, spid, visual == 2 ? 0 : -1, visual == 2 ? 5 : -1)));
        return Container(0xF12A, Record(0xF133, Ints(name is null ? 0 : 0x4, 0, 0, 0)), names, target);
    }

    /// <summary>A TimeVariantString ([MS-PPT] 2.8.82).</summary>
    internal static byte[] Variant(int instance, string text) => Record(0xF142, [0x03, .. Encoding.Unicode.GetBytes(text)], instance);

    private static byte[] Single(float value) => BitConverter.GetBytes(value);

    /// <summary>A BuildListContainer with the text shape's ParaBuildContainer: by first-level paragraphs, build id 0.</summary>
    private static byte[] BuildList(int spid) => Container(
        0x2B02,
        Container(0x2B08, Record(0x2B03, [.. Ints(1, 0, spid), 1, 1, 0, 0]), Record(0x2B09, [.. Ints(1, 1), 0, 0, 0, 0, .. Ints(0)], version: 1)));

    /// <summary>A SlideAtom ([MS-PPT] 2.5.10): layout, placeholder types, master and notes ids, flags.</summary>
    private static byte[] SlideAtom(int master, int notes, int flags = 0x0001)
    {
        byte[] atom = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(12), master);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(16), notes);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(20), (ushort)flags);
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

    /// <summary>A picture frame (msosptPictureFrame) showing the blip store's first picture (pib, [MS-ODRAW] 2.3.23.1).</summary>
    private static byte[] PictureShape(int spid, (int, int, int, int) box, int media)
    {
        byte[] options = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(options, 0x4104);
        BinaryPrimitives.WriteUInt32LittleEndian(options.AsSpan(2), 1);

        // A shape that plays a sound or a movie names it by its ExObjRefAtom ([MS-PPT] 2.7.7).
        byte[] data = media == 0 ? [] : Container(0xF011, Record(0x0BC1, Ints(media)));
        return Container(0xF004, Record(0xF00A, Ints(spid, 0xA00), 75, 2), Record(0xF00B, options, 1, 3), Anchor(box), data);
    }

    /// <summary>
    /// The ExObjList's media: the embedded sound as object 1 (ExMediaAtom, then ExWAVAudioEmbeddedAtom with sound id 7),
    /// the movie as object 2 (an ExMCIMovieContainer's ExVideoContainer: ExMediaAtom and the path).
    /// </summary>
    private IEnumerable<byte[]> MediaObjects()
    {
        if (Sound is not null)
        {
            yield return Container(0x100F, Record(0x1004, Ints(1, 0)), Record(0x1013, Ints(7, 1000), 1, 1));
        }

        if (Movie is not null)
        {
            yield return Container(0x1007, Container(0x1005, Record(0x1004, Ints(2, 0)), Record(0x0FBA, Encoding.Unicode.GetBytes(Movie))));
        }
    }

    /// <summary>
    /// A table group ([MS-ODRAW] 2.3.4.36 tableProperties): the group shape (FSPGR space 0-3000 by 0-1000, anchored at 2000 to
    /// 3000 down and 288 to 3288 across), three cells with child anchors and a line under the first row.
    /// </summary>
    private static byte[] TableGroup(int spid)
    {
        byte[] tableFlags = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(tableFlags, 0x039F);
        BinaryPrimitives.WriteUInt32LittleEndian(tableFlags.AsSpan(2), 1);
        byte[] self = Container(
            0xF004,
            Record(0xF009, Ints(0, 0, 3000, 1000), version: 1),
            Record(0xF00A, Ints(spid, 0x201), 0, 2),
            Record(0xF00B, tableFlags, 1, 3),
            Anchor((2000, 288, 3288, 3000)));
        return Container(
            0xF003,
            self,
            Cell(spid + 1, (0, 0, 3000, 500), "Head"),
            Cell(spid + 2, (0, 500, 1500, 1000), "A"),
            Cell(spid + 3, (1500, 500, 3000, 1000), "B"),
            Container(0xF004, Record(0xF00A, Ints(spid + 4, 0xA02), 20, 2), Record(0xF00F, Ints(0, 500, 3000, 500))));

        // A cell: a rectangle with its child anchor (left, top, right, bottom) and its text.
        static byte[] Cell(int id, (int Left, int Top, int Right, int Bottom) box, string text) => Container(
            0xF004,
            Record(0xF00A, Ints(id, 0xA02), 1, 2),
            Record(0xF00F, Ints(box.Left, box.Top, box.Right, box.Bottom)),
            Container(0xF00D, Record(0x0F9F, Ints(4)), Record(0x0FA0, Encoding.Unicode.GetBytes(text))));
    }

    /// <summary>A PersistDirectoryAtom ([MS-PPT] 2.3.4): one run of offsets from <paramref name="first"/>.</summary>
    private static byte[] Directory(int first, int[] offsets) => Record(0x1772, Ints([first | (offsets.Length << 20), .. offsets]));

    /// <summary>
    /// A UserEditAtom ([MS-PPT] 2.3.3): last slide, versions, the older edit, the directory, the document's id and the seed,
    /// then, for an encrypted file, the CryptSession10Container's persist id.
    /// </summary>
    private static byte[] UserEdit(int lastEdit, int directory, int seed, int crypt = 0)
    {
        byte[] atom = new byte[crypt > 0 ? 32 : 28];
        if (crypt > 0)
        {
            BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(28), crypt);
        }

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
        BinaryPrimitives.WriteUInt32LittleEndian(atom.AsSpan(4), Encrypted || Password is not null ? EncryptedToken : PlainToken);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(8), edit);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(12), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(atom.AsSpan(14), 0x03F4);
        atom[16] = 3;
        name.CopyTo(atom, 20);
        BinaryPrimitives.WriteInt32LittleEndian(atom.AsSpan(20 + name.Length), 8);
        return Record(0x0FF6, atom);
    }
}
