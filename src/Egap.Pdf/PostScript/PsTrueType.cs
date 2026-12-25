using System.Buffers.Binary;

using Egap.Pdf.Content;

namespace Egap.Pdf.PostScript;

/// <summary>The TrueType tables a PostScript font needs read or made: glyphs given in a GlyphDirectory, and vertical metrics.</summary>
internal sealed class PsTrueType
{
    private const uint Glyf = 0x676C7966, Loca = 0x6C6F6361, Gdir = 0x67646972, Head = 0x68656164, Maxp = 0x6D617870,
        Hhea = 0x68686561, Hmtx = 0x686D7478, Vhea = 0x76686561, Vmtx = 0x766D7478;

    private readonly byte[] data;
    private readonly List<(uint Tag, int Offset, int Length)> tables = [];

    public PsTrueType(byte[] data)
    {
        this.data = data;
        if (data.Length < 12)
        {
            return;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        for (int i = 0; i < count && 12 + ((i + 1) * 16) <= data.Length; i++)
        {
            ReadOnlySpan<byte> record = data.AsSpan(12 + (i * 16), 16);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]), length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if (offset <= data.Length)
            {
                // A table cut short keeps what there is of it.
                tables.Add((BinaryPrimitives.ReadUInt32BigEndian(record), (int)offset, (int)Math.Min(length, data.Length - offset)));
            }
        }
    }

    /// <summary>The document's embedded font for these tables, once a glyph is shown.</summary>
    public EmbeddedFont? Embedded { get; set; }

    /// <summary>The glyphs maxp counts.</summary>
    public int GlyphCount => Table(Maxp) is { Length: >= 6 } maxp ? BinaryPrimitives.ReadUInt16BigEndian(maxp[4..]) : 0;

    /// <summary>Whether the tables have no glyphs of their own, so they come from the font's GlyphDirectory (PLRM 5.9.4).</summary>
    public bool IsIncremental => Table(Glyf).IsEmpty;

    /// <summary>What <see cref="WithGlyphs"/> makes, at most, so it can be counted first.</summary>
    public long SizeWithGlyphs(long glyphBytes)
    {
        // The tables are copied one by one, and a directory may give the same bytes to many.
        long copied = 0;
        foreach ((uint _, int _, int length) in tables)
        {
            copied += length;
        }

        return Math.Max(data.Length, copied) + glyphBytes + (GlyphCount * 16L) + 1024;
    }

    /// <summary>
    /// The font with the glyph descriptions given: glyf and loca made from them, and with a <paramref name="metricsCount"/>
    /// of 2 or 4 the metrics in front of each description in hmtx and vmtx (supplement 3010 and 3011, 5.1.3).
    /// </summary>
    public byte[] WithGlyphs(Func<int, ReadOnlyMemory<byte>> glyph, int metricsCount)
    {
        int count = GlyphCount, prefix = metricsCount is 2 or 4 ? metricsCount * 2 : 0;
        ReadOnlyMemory<byte>[] glyphs = new ReadOnlyMemory<byte>[count];
        long size = 0;
        for (int i = 0; i < count; i++)
        {
            glyphs[i] = glyph(i);
            size += (Math.Max(0, glyphs[i].Length - prefix) + 3L) & ~3L;
        }

        byte[] glyf = new byte[Math.Max(4, size)];
        byte[] loca = new byte[(count + 1) * 4];
        byte[]? hmtx = prefix == 0 ? null : LongMetrics(Hhea, Hmtx, count), vmtx = prefix < 8 ? null : LongMetrics(Vhea, Vmtx, count);
        int at = 0;
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(i * 4), at);
            ReadOnlySpan<byte> given = glyphs[i].Span;
            if (given.Length < prefix)
            {
                continue;
            }

            if (hmtx is not null && prefix > 0)
            {
                // The horizontal metrics are the last four bytes of the two kinds.
                given.Slice(prefix - 4, 4).CopyTo(hmtx.AsSpan(i * 4));
            }

            if (vmtx is not null)
            {
                given[..4].CopyTo(vmtx.AsSpan(i * 4));
            }

            given[prefix..].CopyTo(glyf.AsSpan(at));
            at += (given.Length - prefix + 3) & ~3;
        }

        BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(count * 4), at);
        Dictionary<uint, byte[]> made = new() { [Glyf] = glyf, [Loca] = loca };
        foreach ((uint tag, int offset, int length) in tables)
        {
            if (tag is not (Glyf or Loca or Gdir))
            {
                made[tag] = data.AsSpan(offset, length).ToArray();
            }
        }

        if (made.TryGetValue(Head, out byte[]? head) && head.Length >= 54)
        {
            head[50] = 0;
            head[51] = 1;
        }

        if (hmtx is not null)
        {
            SetMetrics(made, Hhea, Hmtx, hmtx, count);
        }

        if (vmtx is not null)
        {
            SetMetrics(made, Vhea, Vmtx, vmtx, count);
        }

        return Write(made);
    }

    /// <summary>
    /// Whether a font made by <see cref="WithGlyphs"/> has every glyph of an older one unchanged, and the glyphs already
    /// <paramref name="shown"/> that were empty still are, so text shown with the older one stays as it was.
    /// </summary>
    public bool Keeps(PsTrueType older, IReadOnlyCollection<ushort> shown)
    {
        int count = GlyphCount;
        ReadOnlySpan<byte> loca = Table(Loca), oldLoca = older.Table(Loca), glyf = Table(Glyf), oldGlyf = older.Table(Glyf);
        if (older.GlyphCount != count || loca.Length != (count + 1) * 4 || oldLoca.Length != loca.Length || older.tables.Count != tables.Count)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> then = Description(oldLoca, oldGlyf, i);
            if (!then.IsEmpty && !(then.SequenceEqual(Description(loca, glyf, i)) && SameAdvance(older, i)))
            {
                return false;
            }
        }

        foreach (ushort glyph in shown)
        {
            if (glyph < count && Description(oldLoca, oldGlyf, glyph).IsEmpty && !(Description(loca, glyf, glyph).IsEmpty && SameAdvance(older, glyph)))
            {
                return false;
            }
        }

        foreach ((uint tag, int offset, int length) in tables)
        {
            if (tag is not (Glyf or Loca or Hmtx or Vmtx) && !data.AsSpan(offset, length).SequenceEqual(older.Table(tag)))
            {
                return false;
            }
        }

        return true;

        static ReadOnlySpan<byte> Description(ReadOnlySpan<byte> loca, ReadOnlySpan<byte> glyf, int glyph)
        {
            int start = BinaryPrimitives.ReadInt32BigEndian(loca[(glyph * 4)..]), end = BinaryPrimitives.ReadInt32BigEndian(loca[((glyph * 4) + 4)..]);
            return start >= 0 && end > start && end <= glyf.Length ? glyf[start..end] : [];
        }
    }

    private bool SameAdvance(PsTrueType older, int glyph)
    {
        bool has = TryMetrics(Hhea, Hmtx, glyph, out int advance, out int bearing);
        return older.TryMetrics(Hhea, Hmtx, glyph, out int oldAdvance, out int oldBearing) == has && advance == oldAdvance && bearing == oldBearing;
    }

    /// <summary>A glyph's vertical advance and top side bearing from vmtx, or false when the font has none.</summary>
    public bool TryVertical(int glyph, out int advance, out int topSideBearing) => TryMetrics(Vhea, Vmtx, glyph, out advance, out topSideBearing);

    private bool TryMetrics(uint header, uint table, int glyph, out int advance, out int sideBearing)
    {
        advance = sideBearing = 0;
        ReadOnlySpan<byte> metrics = Table(table);
        int longMetrics = LongMetricsCount(header);
        if (longMetrics == 0 || glyph < 0 || glyph >= GlyphCount || metrics.Length < longMetrics * 4)
        {
            return false;
        }

        int last = Math.Min(glyph, longMetrics - 1);
        advance = BinaryPrimitives.ReadUInt16BigEndian(metrics[(last * 4)..]);
        int bearing = glyph < longMetrics ? (glyph * 4) + 2 : (longMetrics * 4) + ((glyph - longMetrics) * 2);
        if (bearing + 2 <= metrics.Length)
        {
            sideBearing = BinaryPrimitives.ReadInt16BigEndian(metrics[bearing..]);
        }

        return true;
    }

    private ReadOnlySpan<byte> Table(uint tag)
    {
        foreach ((uint t, int offset, int length) in tables)
        {
            if (t == tag)
            {
                return data.AsSpan(offset, length);
            }
        }

        return [];
    }

    /// <summary>The metrics in hmtx or vmtx that hold an advance: the last field of hhea and vhea.</summary>
    private int LongMetricsCount(uint header) => Table(header) is { Length: >= 36 } h ? BinaryPrimitives.ReadUInt16BigEndian(h[34..]) : 0;

    /// <summary>The metrics of every glyph, an advance and a side bearing each, as the font's own tables have them.</summary>
    private byte[] LongMetrics(uint header, uint table, int count)
    {
        byte[] metrics = new byte[count * 4];
        ReadOnlySpan<byte> own = Table(table);
        int longMetrics = Math.Min(LongMetricsCount(header), own.Length / 4);
        own[..Math.Min(own.Length, Math.Min(longMetrics, count) * 4)].CopyTo(metrics);
        for (int i = longMetrics; i < count && longMetrics > 0; i++)
        {
            own.Slice((longMetrics - 1) * 4, 2).CopyTo(metrics.AsSpan(i * 4));
            int bearing = (longMetrics * 4) + ((i - longMetrics) * 2);
            if (bearing + 2 <= own.Length)
            {
                own.Slice(bearing, 2).CopyTo(metrics.AsSpan((i * 4) + 2));
            }
        }

        return metrics;
    }

    private static void SetMetrics(Dictionary<uint, byte[]> tables, uint header, uint table, byte[] metrics, int count)
    {
        if (!tables.TryGetValue(header, out byte[]? h) || h.Length < 36)
        {
            h = new byte[36];
            h[1] = 1;
            tables[header] = h;
        }

        BinaryPrimitives.WriteUInt16BigEndian(h.AsSpan(34), (ushort)count);
        tables[table] = metrics;
    }

    private static byte[] Write(Dictionary<uint, byte[]> tables)
    {
        uint[] tags = [.. tables.Keys.Order()];
        int at = 12 + (tags.Length * 16);
        long size = at;
        foreach (byte[] table in tables.Values)
        {
            size += (table.Length + 3L) & ~3L;
        }

        byte[] font = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(font, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)tags.Length);
        for (int i = 0; i < tags.Length; i++)
        {
            byte[] table = tables[tags[i]];
            Span<byte> record = font.AsSpan(12 + (i * 16), 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, tags[i]);
            BinaryPrimitives.WriteInt32BigEndian(record[8..], at);
            BinaryPrimitives.WriteInt32BigEndian(record[12..], table.Length);
            table.CopyTo(font, at);
            at += (table.Length + 3) & ~3;
        }

        return font;
    }
}
