using System.Buffers.Binary;

namespace Egap.Documents.MacWord;

/// <summary>
/// Puts Word 4 and 5 for the Macintosh's property blocks in Word 97's form (sprms, [MS-DOC] 2.6), which the DOC reader's
/// shared property code applies to the model. A character block is a flags byte and a few fields, not sprms, and a
/// paragraph block's sprms are Word's earlier numbering, which shares most numbers with Word 6's; both go out as
/// grpprls of Word 97 sprms, with the Mac's big-endian numbers made little-endian.
/// </summary>
internal static class MacWordProperties
{
    // Word 97 sprms ([MS-DOC] 2.6.1, 2.6.2, 2.6.3) the translation writes.
    private const ushort CFBold = 0x0835, CFItalic = 0x0836, CFStrike = 0x0837, CFOutline = 0x0838, CFShadow = 0x0839,
        CFSmallCaps = 0x083A, CFCaps = 0x083B, CFVanish = 0x083C, CFSpec = 0x0855;
    private const ushort CKul = 0x2A3E, CIco = 0x2A42, CHps = 0x4A43, CHpsPos = 0x4845, CDxaSpace = 0x8840, CFtc = 0x4A4F, CFtcHighAnsi = 0x4A51, CPicLocation = 0x6A03;
    private const ushort PJc = 0x2403, PFKeep = 0x2405, PFKeepFollow = 0x2406, PFPageBreakBefore = 0x2407, PFInTable = 0x2416, PFTtp = 0x2417;
    private const ushort PDxaRight = 0x840E, PDxaLeft = 0x840F, PDxaLeft1 = 0x8411, PDyaLine = 0x6412, PDyaBefore = 0xA413, PDyaAfter = 0xA414;
    private const ushort PChgTabsPapx = 0xC60D, PChgTabs = 0xC615;
    private const ushort PShd80 = 0x442D;
    private const ushort PBrcTop = 0x6424, PBrcLeft = 0x6425, PBrcBottom = 0x6426, PBrcRight = 0x6427, PBrcBetween = 0x6428;
    private const ushort TDxaGapHalf = 0x9602, TDefTable = 0xD608;

    /// <summary>Word's eight colours, by the Mac's index (0 automatic, 1 blue to 7 white), as Word 97's Ico numbers them.</summary>
    private static readonly byte[] Icos = [0, 2, 3, 4, 5, 6, 7, 8];

    /// <summary>
    /// A character block (§1.4) as a grpprl. A flag Word set toggles the property against the style's, which Word 97's
    /// toggle operand $81 says. <paramref name="fontIndex"/> gives a font family ID's place in the font table; a block that
    /// holds a picture's place (12 bytes or more, with <paramref name="picture"/> set) names it by sprmCPicLocation.
    /// </summary>
    public static byte[] Character(ReadOnlySpan<byte> block, Func<short, int> fontIndex, bool picture)
    {
        if (block.IsEmpty)
        {
            return [];
        }

        List<byte> output = new(24);
        byte flags = block[0];
        byte what = block.Length > 1 ? block[1] : (byte)0;
        Toggle(output, CFBold, flags, 0x80);
        Toggle(output, CFItalic, flags, 0x40);
        Toggle(output, CFStrike, flags, 0x20);
        Toggle(output, CFOutline, flags, 0x10);
        Toggle(output, CFShadow, flags, 0x08);
        Toggle(output, CFSmallCaps, flags, 0x04);
        Toggle(output, CFCaps, flags, 0x02);
        Toggle(output, CFVanish, flags, 0x01);
        if ((what & 0x10) != 0 && block.Length >= 4)
        {
            // The Mac has one font for every character; Word 97 has one for each kind (ASCII, and the rest of Latin).
            ushort font = (ushort)fontIndex(BinaryPrimitives.ReadInt16BigEndian(block[2..]));
            Word(output, CFtc, font);
            Word(output, CFtcHighAnsi, font);
        }

        if ((what & 0x08) != 0 && block.Length >= 5 && block[4] > 0)
        {
            Word(output, CHps, block[4]);
        }

        if ((what & 0x04) != 0 && block.Length >= 8)
        {
            Byte(output, CKul, (byte)((block[7] >> 1) & 0x07));
        }

        if ((what & 0x20) != 0 && block.Length >= 8)
        {
            Byte(output, CIco, Icos[(block[7] >> 4) & 0x07]);
        }

        if ((what & 0x02) != 0 && block.Length >= 6)
        {
            Word(output, CHpsPos, (ushort)(short)(sbyte)block[5]);
        }

        if ((what & 0x01) != 0 && block.Length >= 7)
        {
            // The spacing is a signed byte of sixteenths of a point, which gives the whole and quarter points that Word's dialog
            // takes (16, 32, 48, 64 and 96 are 1, 2, 3, 4 and 6 points) and is 5/4 twips.
            Word(output, CDxaSpace, (ushort)(short)((sbyte)block[6] * 5 / 4));
        }

        if ((what & 0x40) != 0)
        {
            Byte(output, CFSpec, 1);
        }

        if (picture && block.Length >= 12)
        {
            Byte(output, CFSpec, 1);
            output.Add(CPicLocation & 0xFF);
            output.Add(CPicLocation >> 8);
            Four(output, (int)(BinaryPrimitives.ReadUInt32BigEndian(block[8..]) & 0xFFFFFF));
        }

        return [.. output];
    }

    /// <summary>
    /// A Fast Save's property change (a <c>$01</c> block, or a property word that holds one sprm) as a grpprl of Word 97
    /// sprms. [Fitted to Word 5.0 files that Fast Save wrote; not verified against Word.] The block is a list of sprms, a code
    /// byte and its operand each, in the numbering Word 2 for Windows and Word 6 share with a shift of 25 for character sprms:
    /// <c>$3C</c> bold (one byte, <c>$81</c> toggles as in a style), <c>$44</c> the font (a big-endian family ID),
    /// <c>$45</c> underline (one byte), <c>$4A</c> the size (one byte, in half points); <c>$4F</c> has three bytes, which the
    /// files show as <c>02 00</c> and the size again, and is skipped. The other codes are paragraph sprms (§1.6).
    /// </summary>
    /// <param name="block">The sprms.</param>
    /// <param name="fontIndex">A font family ID's place in the font table.</param>
    /// <param name="unreadable">Whether a sprm this reader does not know, or one cut short, ended the list.</param>
    public static byte[] Change(ReadOnlySpan<byte> block, Func<short, int> fontIndex, out bool unreadable)
    {
        unreadable = false;
        List<byte> output = new(16);
        int i = 0;
        while (i < block.Length && block[i] != 0)
        {
            byte code = block[i];
            ReadOnlySpan<byte> rest = block[(i + 1)..];
            int size = code switch
            {
                0x3C or 0x45 or 0x4A => 1,
                0x44 => 2,
                0x4F => 3,
                _ => ArgumentSize(code, rest),
            };
            if (size < 0 || size > rest.Length)
            {
                unreadable = true;
                break;
            }

            ReadOnlySpan<byte> argument = rest[..size];
            i += 1 + size;
            switch (code)
            {
                case 0x3C:
                    Byte(output, CFBold, argument[0]);
                    break;
                case 0x44:
                    ushort font = (ushort)fontIndex(BinaryPrimitives.ReadInt16BigEndian(argument));
                    Word(output, CFtc, font);
                    Word(output, CFtcHighAnsi, font);
                    break;
                case 0x45:
                    Byte(output, CKul, argument[0]);
                    break;
                case 0x4A:
                    if (argument[0] > 0)
                    {
                        Word(output, CHps, argument[0]);
                    }

                    break;
                case 0x4F:
                    break;
                default:
                    output.AddRange(Paragraph(block.Slice(i - 1 - size, 1 + size), out int unknown));
                    unreadable |= unknown >= 0;
                    break;
            }
        }

        return [.. output];
    }

    /// <summary>
    /// A paragraph block's sprms (§1.6, after its style number and 6 bytes of line-height data) as a grpprl; a sprm it does not
    /// know ends the list (<paramref name="unknown"/> says so).
    /// </summary>
    /// <param name="sprms">The sprms, a code byte and its argument each, to the padding zero.</param>
    /// <param name="unknown">The first sprm code this reader does not know, or -1.</param>
    public static byte[] Paragraph(ReadOnlySpan<byte> sprms, out int unknown)
    {
        unknown = -1;
        List<byte> output = new(24);
        for (int i = 0; i < sprms.Length;)
        {
            byte sprm = sprms[i++];
            if (sprm == 0)
            {
                break;
            }

            int size = ArgumentSize(sprm, sprms[i..]);
            if (size < 0 || i + size > sprms.Length)
            {
                unknown = sprm;
                break;
            }

            ReadOnlySpan<byte> arg = sprms.Slice(i, size);
            i += size;
            switch (sprm)
            {
                case 0x05:
                    Byte(output, PJc, arg[0]);
                    break;
                case 0x07:
                    Byte(output, PFKeep, arg[0] != 0 ? (byte)1 : (byte)0);
                    break;
                case 0x08:
                    Byte(output, PFKeepFollow, arg[0] != 0 ? (byte)1 : (byte)0);
                    break;
                case 0x09:
                    Byte(output, PFPageBreakBefore, arg[0] != 0 ? (byte)1 : (byte)0);
                    break;
                case 0x10:
                    Word(output, PDxaRight, (ushort)BinaryPrimitives.ReadInt16BigEndian(arg));
                    break;
                case 0x11:
                    Word(output, PDxaLeft, (ushort)BinaryPrimitives.ReadInt16BigEndian(arg));
                    break;
                case 0x13:
                    Word(output, PDxaLeft1, (ushort)BinaryPrimitives.ReadInt16BigEndian(arg));
                    break;
                case 0x14:
                    LineSpacing(output, BinaryPrimitives.ReadInt16BigEndian(arg));
                    break;
                case 0x15:
                    Word(output, PDyaBefore, (ushort)Math.Max((short)0, BinaryPrimitives.ReadInt16BigEndian(arg)));
                    break;
                case 0x16:
                    Word(output, PDyaAfter, (ushort)Math.Max((short)0, BinaryPrimitives.ReadInt16BigEndian(arg)));
                    break;
                case 0x18:
                    Byte(output, PFInTable, arg[0] != 0 ? (byte)1 : (byte)0);
                    break;
                case 0x19:
                    Byte(output, PFTtp, arg[0] != 0 ? (byte)1 : (byte)0);
                    break;
                case 0x0F or 0x17:
                    Tabs(output, sprm == 0x17 ? PChgTabs : PChgTabsPapx, arg, close: sprm == 0x17);
                    break;
                case >= 0x1E and <= 0x22:
                    Border(output, (ushort)(PBrcTop + (sprm - 0x1E)), BinaryPrimitives.ReadUInt16BigEndian(arg));
                    break;
                case 0x38:
                    Shading(output, arg);
                    break;
                case 0x94:
                    Word(output, TDxaGapHalf, (ushort)BinaryPrimitives.ReadInt16BigEndian(arg));
                    break;
                case 0x98:
                    Cells(output, arg);
                    break;
            }
        }

        return [.. output];
    }

    /// <summary>The page-break-before sprm, for the paragraph a page or section break ends the one before.</summary>
    public static byte[] WithPageBreakBefore(byte[] grpprl)
    {
        byte[] more = new byte[grpprl.Length + 3];
        grpprl.CopyTo(more, 0);
        more[^3] = PFPageBreakBefore & 0xFF;
        more[^2] = PFPageBreakBefore >> 8;
        more[^1] = 1;
        return more;
    }

    // A sprm's argument size: a length (the length byte counting after itself for tabs, a length word for the cell
    // definitions, which counts itself), or fixed. -1 when the code is not one of the paragraph codes known here.
    private static int ArgumentSize(byte sprm, ReadOnlySpan<byte> rest) => sprm switch
    {
        0x02 or 0x05 or 0x07 or 0x08 or 0x09 or 0x0A or 0x0B or 0x18 or 0x19 => 1,
        0x10 or 0x11 or 0x13 or 0x14 or 0x15 or 0x16 or >= 0x1E and <= 0x22 or 0x94 or 0x99 => 2,
        0x0F or 0x17 or 0x38 => rest.Length >= 1 ? 1 + rest[0] : -1,
        // The cell definitions' length is even and counts a pad byte, which the block may end before.
        0x98 => rest.Length >= 2 ? Math.Min(2 + BinaryPrimitives.ReadUInt16BigEndian(rest), Math.Max(rest.Length, 3)) : -1,
        _ => -1,
    };

    // Line spacing, a signed word of twips: 0 is Auto, a positive value is At Least that many twips (240 is 12 points), a negative
    // one Exactly. Word 4 and 5 have no multiples of a line: the dialogs show a single, double or one and a half line spacing
    // of the RTF as At Least 12, 24 or 18 points. [Verified: b-spacing-borders in Word 4.0 and 5.1a.]
    private static void LineSpacing(List<byte> output, short value)
    {
        if (value == 0)
        {
            return;
        }

        output.Add(PDyaLine & 0xFF);
        output.Add(PDyaLine >> 8);
        output.Add((byte)value);
        output.Add((byte)(value >> 8));
        output.Add(0);
        output.Add(0);
    }

    // The tab sprm: a size byte, the deleted tabs' positions (and, for sprmPChgTabs, each one's range), then the added tabs'
    // positions and their descriptors, as Word 6 lays them out, with each position a signed word.
    private static void Tabs(List<byte> output, ushort sprm, ReadOnlySpan<byte> arg, bool close)
    {
        if (arg.Length < 2)
        {
            return;
        }

        ReadOnlySpan<byte> body = arg[1..];
        int deleted = body[0];
        int width = close ? 4 : 2;
        int at = 1 + (width * deleted);
        if (at >= body.Length)
        {
            return;
        }

        int added = body[at];
        if (at + 1 + (3 * added) > body.Length)
        {
            return;
        }

        List<byte> operand = [(byte)deleted];
        for (int i = 0; i < deleted; i++)
        {
            for (int k = 0; k < width / 2; k++)
            {
                SwapWord(operand, body[(1 + (width * i) + (2 * k))..]);
            }
        }

        operand.Add((byte)added);
        for (int i = 0; i < added; i++)
        {
            SwapWord(operand, body[(at + 1 + (2 * i))..]);
        }

        // A tab's descriptor holds its alignment in bits 5-7 (left, centre, right, decimal, bar) and its leader in bits 2-4
        // (none, dot, hyphen, underscore), which Word 6 has the other way round. [Verified: t-tabs in Word 4.0 and 5.1a.]
        for (int i = 0; i < added; i++)
        {
            byte descriptor = body[at + 1 + (2 * added) + i];
            operand.Add((byte)(((descriptor >> 5) & 7) | (((descriptor >> 2) & 7) << 3)));
        }

        output.Add((byte)(sprm & 0xFF));
        output.Add((byte)(sprm >> 8));
        output.Add((byte)operand.Count);
        output.AddRange(operand);
    }

    // A border as a 2-byte BRC: its line in bits 0-8 and the space to the text in points in bits 9-13. The lines that Word 4.0
    // and 5.1a wrote are $40 single, $80 thick and $49 double, and the space of a box of 3 points is $600. Files made by Word 5.0
    // also have $1C0 and others; any other line is read as a thin single line, and the colour is left out.
    // [Single, thick, double and the space are verified: b-spacing-borders in Word 4.0 and 5.1a.]
    // Word 97's BRC80 is the width in eighths of a point, the type, the colour, and the space (bits 0-4) with the shadow (5).
    private static void Border(List<byte> output, ushort sprm, ushort brc)
    {
        int line = brc & 0x1FF;
        if (line == 0)
        {
            return;
        }

        (int type, int width) = line switch
        {
            0x80 => (2, 18),
            0x49 => (3, 6),
            _ => (1, 6),
        };
        int space = Math.Min(31, (brc >> 9) & 0x1F);
        output.Add((byte)(sprm & 0xFF));
        output.Add((byte)(sprm >> 8));
        output.Add((byte)width);
        output.Add((byte)type);
        output.Add(0);
        output.Add((byte)space);
    }

    // A paragraph's shading: a length byte and a word, the percentage of the pattern in hundredths of a percent (2000 is 20%).
    // [Verified: b-spacing-borders in Word 5.1a, which has 20% as $07D0; Word 4.0 has no paragraph shading.]
    private static void Shading(List<byte> output, ReadOnlySpan<byte> arg)
    {
        if (arg.Length < 3)
        {
            return;
        }

        int percent = BinaryPrimitives.ReadUInt16BigEndian(arg[1..]) / 100;
        int pattern = percent switch
        {
            <= 0 => 0,
            <= 7 => 2,
            <= 15 => 3,
            <= 22 => 4,
            <= 27 => 5,
            <= 35 => 6,
            <= 45 => 7,
            <= 55 => 8,
            <= 65 => 9,
            <= 72 => 10,
            <= 77 => 11,
            <= 85 => 12,
            <= 95 => 13,
            _ => 1,
        };
        if (pattern == 0)
        {
            return;
        }

        // Black on the automatic background.
        Word(output, PShd80, (ushort)(1 | (pattern << 10)));
    }

    // The row's cell definitions: a length word (even), the cell count, then the row's left edge and each cell's right edge, as
    // signed twips: Word 97's sprmTDefTable with no TCs (its size word is one more than the bytes after it).
    private static void Cells(List<byte> output, ReadOnlySpan<byte> arg)
    {
        if (arg.Length < 3)
        {
            return;
        }

        int count = arg[2];
        int edges = Math.Min(count + 1, (arg.Length - 3) / 2);
        if (edges < 2)
        {
            return;
        }

        count = edges - 1;
        int after = 1 + (2 * edges);
        output.Add(TDefTable & 0xFF);
        output.Add(TDefTable >> 8);
        output.Add((byte)((after + 1) & 0xFF));
        output.Add((byte)((after + 1) >> 8));
        output.Add((byte)count);
        for (int i = 0; i < edges; i++)
        {
            SwapWord(output, arg[(3 + (2 * i))..]);
        }
    }

    private static void SwapWord(List<byte> output, ReadOnlySpan<byte> bigEndian)
    {
        output.Add(bigEndian[1]);
        output.Add(bigEndian[0]);
    }

    private static void Toggle(List<byte> output, ushort sprm, byte flags, int bit)
    {
        if ((flags & bit) != 0)
        {
            Byte(output, sprm, 0x81);
        }
    }

    private static void Byte(List<byte> output, ushort sprm, byte value)
    {
        output.Add((byte)(sprm & 0xFF));
        output.Add((byte)(sprm >> 8));
        output.Add(value);
    }

    private static void Word(List<byte> output, ushort sprm, ushort value)
    {
        output.Add((byte)(sprm & 0xFF));
        output.Add((byte)(sprm >> 8));
        output.Add((byte)(value & 0xFF));
        output.Add((byte)(value >> 8));
    }

    private static void Four(List<byte> output, int value)
    {
        output.Add((byte)value);
        output.Add((byte)(value >> 8));
        output.Add((byte)(value >> 16));
        output.Add((byte)(value >> 24));
    }
}
