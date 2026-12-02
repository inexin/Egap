using System.Buffers.Binary;
using System.Text;

namespace Egap.Documents.Email.Tests;

/// <summary>
/// Writes TNEF streams (winmail.dat) for tests, from [MS-OXTNEF]: the signature and key, then attributes of the message and of
/// each attachment, each with its level, id and type, length, data and checksum. MAPI properties go in attMsgProps and
/// attAttachment as a property list (2.1.3.5).
/// </summary>
internal sealed class TestTnef
{
    private const byte LevelMessage = 1, LevelAttachment = 2;

    // Attribute ids with their types in the high word ([MS-OXTNEF] 2.1.3.3).
    private const uint AttTnefVersion = 0x00089006, AttOemCodepage = 0x00069007, AttMessageClass = 0x00078008, AttSubject = 0x00018004;
    private const uint AttBody = 0x0002800C, AttMsgProps = 0x00069003, AttAttachRendData = 0x00069002, AttAttachTitle = 0x00018010;
    private const uint AttAttachData = 0x0006800F, AttAttachment = 0x00069005;

    private readonly List<(ushort Id, ushort Type, object Value)> properties = [];
    private readonly List<(string Name, byte[] Data, string? Type, List<(ushort, ushort, object)> More)> attachments = [];

    public string Subject { get; set; } = "TNEF test";

    public string MessageClass { get; set; } = "IPM.Microsoft Mail.Note";

    public string? PlainBody { get; set; }

    /// <summary>A MAPI property of the message: a string (PT_UNICODE), a byte array (PT_BINARY) or an int (PT_LONG).</summary>
    public TestTnef Set(ushort id, object value)
    {
        properties.Add((id, Type(value), value));
        return this;
    }

    public TestTnef Attach(string name, byte[] data, string? type = null, params (ushort Id, object Value)[] more)
    {
        attachments.Add((name, data, type, [.. more.Select(p => (p.Id, Type(p.Value), p.Value))]));
        return this;
    }

    private static ushort Type(object value) => value switch
    {
        string => 0x001F,
        byte[] => 0x0102,
        int => 0x0003,
        _ => throw new ArgumentException("No such property type here.", nameof(value)),
    };

    public byte[] Build()
    {
        using MemoryStream stream = new();
        Span<byte> head = stackalloc byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(head, 0x223E9F78);
        BinaryPrimitives.WriteUInt16LittleEndian(head[4..], 0x1234);
        stream.Write(head);
        Attribute(stream, LevelMessage, AttTnefVersion, [0x00, 0x00, 0x01, 0x00]);
        Attribute(stream, LevelMessage, AttOemCodepage, [0xE4, 0x04, 0, 0, 0, 0, 0, 0]);
        Attribute(stream, LevelMessage, AttMessageClass, Ascii(MessageClass));
        Attribute(stream, LevelMessage, AttSubject, Ascii(Subject));
        if (PlainBody is { } plain)
        {
            Attribute(stream, LevelMessage, AttBody, Encoding.Latin1.GetBytes(plain));
        }

        if (properties.Count > 0)
        {
            Attribute(stream, LevelMessage, AttMsgProps, PropertyList(properties));
        }

        foreach ((string name, byte[] data, string? type, List<(ushort, ushort, object)> more) in attachments)
        {
            // attAttachRendData starts an attachment: by value (1), at no position, with no size.
            byte[] rend = new byte[14];
            BinaryPrimitives.WriteUInt16LittleEndian(rend, 1);
            BinaryPrimitives.WriteUInt32LittleEndian(rend.AsSpan(2), 0xFFFFFFFF);
            Attribute(stream, LevelAttachment, AttAttachRendData, rend);
            Attribute(stream, LevelAttachment, AttAttachTitle, Ascii(name));
            Attribute(stream, LevelAttachment, AttAttachData, data);
            List<(ushort, ushort, object)> props = [(0x3707, 0x001F, name), (0x3705, 0x0003, 1), .. more];
            if (type is not null)
            {
                props.Add((0x370E, 0x001F, type));
            }

            Attribute(stream, LevelAttachment, AttAttachment, PropertyList(props));
        }

        return stream.ToArray();
    }

    private static byte[] Ascii(string text) => [.. Encoding.ASCII.GetBytes(text), 0];

    private static void Attribute(Stream stream, byte level, uint id, byte[] data)
    {
        byte[] head = new byte[9];
        head[0] = level;
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(1), id);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(5), (uint)data.Length);
        stream.Write(head);
        stream.Write(data);
        ushort sum = 0;
        foreach (byte b in data)
        {
            sum += b;
        }

        stream.Write(BitConverter.GetBytes(sum));
    }

    /// <summary>A property list: the count, then each property's type, id and value, variable values counted and padded to 4.</summary>
    private static byte[] PropertyList(List<(ushort Id, ushort Type, object Value)> list)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);
        writer.Write((uint)list.Count);
        foreach ((ushort id, ushort type, object value) in list)
        {
            writer.Write(type);
            writer.Write(id);
            switch (value)
            {
                case int number:
                    writer.Write(number);
                    break;
                case string text:
                    Counted(writer, Encoding.Unicode.GetBytes(text + "\0"));
                    break;
                case byte[] bytes:
                    Counted(writer, bytes);
                    break;
            }
        }

        writer.Flush();
        return stream.ToArray();

        static void Counted(BinaryWriter writer, byte[] bytes)
        {
            writer.Write(1u);
            writer.Write((uint)bytes.Length);
            writer.Write(bytes);
            writer.Write(new byte[(4 - bytes.Length % 4) % 4]);
        }
    }
}
