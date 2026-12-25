namespace Egap.Pdf;

/// <summary>
/// Form field values outside a PDF: read from or written as FDF (ISO 32000-2, 12.7.8), XFDF (ISO 19444-1), Acrobat's XML
/// form data or Acrobat's tab-delimited text. <see cref="Read(ReadOnlyMemory{byte})"/> needs no PDF, so a server can read a
/// form a viewer submitted; <see cref="PdfForm.ImportData(PdfFormData, PdfFormImportOptions?)"/> fills a form from it and
/// <see cref="PdfForm.ExportData(IEnumerable{PdfField}?)"/> takes the values out of one. FDF and XFDF also carry comments
/// (<see cref="Comments"/>), which <see cref="PdfDocument.ImportComments(PdfFormData)"/> adds to a PDF and
/// <see cref="PdfDocument.ExportComments(IEnumerable{int}?)"/> takes out of one.
/// </summary>
/// <remarks>
/// Names are fully qualified, such as <c>customer.name</c>: the nested fields of FDF (<c>/Kids</c>), XFDF (nested
/// <c>&lt;field&gt;</c>) and XML (nested elements) are joined with periods. Rich text values are kept as plain text. Tab-delimited
/// text holds one record per line after the line of names; the other formats hold one record.
/// </remarks>
public sealed class PdfFormData
{
    /// <summary>The most fields read from one file, against files built to exhaust memory.</summary>
    internal const int MaxFields = 1_000_000;

    /// <summary>How deep nested fields are followed.</summary>
    internal const int MaxDepth = 64;

    /// <summary>The most comments read from one file.</summary>
    internal const int MaxComments = 100_000;

    /// <summary>The longest fully qualified name of a nested field.</summary>
    internal const int MaxNameLength = 8192;

    /// <summary>
    /// How many characters of names and values are taken from one file, over one for each of its bytes: a value many fields
    /// share counts for each of them.
    /// </summary>
    private const long MaxSharedCharacters = 64 << 20;

    private readonly List<List<PdfFormValue>> records = [[]];
    private readonly List<PdfWarning> warnings = [];
    private int read;
    private long characters = MaxSharedCharacters;
    private bool longNameWarned;

    /// <summary>An empty set of values, with one record.</summary>
    public PdfFormData()
    {
    }

    /// <summary>The format the values were read from, or <see langword="null"/> for values built in code.</summary>
    public PdfFormDataFormat? Format { get; private set; }

    /// <summary>
    /// The PDF the values belong to: FDF's <c>/F</c> and XFDF's <c>&lt;f href&gt;</c>; <see langword="null"/> when none is
    /// named. XML and text have no place for it.
    /// </summary>
    public string? FileName { get; set; }

    /// <summary>The values of the first record: the field names and their values, in file order.</summary>
    public IList<PdfFormValue> Fields => records[0];

    /// <summary>Every record, the first being <see cref="Fields"/>. Only tab-delimited text holds more than one.</summary>
    public IReadOnlyList<IReadOnlyList<PdfFormValue>> Records => records;

    /// <summary>
    /// The comments: markup annotations with their pages, read from FDF's <c>/Annots</c> or XFDF's <c>&lt;annots&gt;</c> and
    /// written to them; XML and tab-delimited text have no place for them.
    /// </summary>
    public IList<PdfFormComment> Comments { get; } = new List<PdfFormComment>();

    /// <summary>What was skipped or repaired while reading, such as FDF JavaScript, which is not run.</summary>
    public IReadOnlyList<PdfWarning> Warnings => warnings;

    /// <summary>Reads values from a file, detecting its format from its bytes.</summary>
    /// <exception cref="PdfException">The file is not FDF, XFDF, XML form data or tab-delimited text, or is damaged past reading.</exception>
    public static PdfFormData Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Read(File.ReadAllBytes(path));
    }

    /// <summary>Reads values from a stream, to its end, detecting the format from the bytes.</summary>
    /// <exception cref="PdfException">The data is not FDF, XFDF, XML form data or tab-delimited text, or is damaged past reading.</exception>
    public static PdfFormData Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return Read(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
    }

    /// <summary>Reads values from bytes, detecting the format from them (<see cref="DetectFormat"/>).</summary>
    /// <exception cref="PdfException">The data is not FDF, XFDF, XML form data or tab-delimited text, or is damaged past reading.</exception>
    public static PdfFormData Read(ReadOnlyMemory<byte> bytes)
    {
        PdfFormDataFormat format = DetectFormat(bytes.Span);
        PdfFormData data = new() { Format = format };
        data.characters += bytes.Length;
        switch (format)
        {
            case PdfFormDataFormat.Fdf:
                Forms.FdfFormat.Read(bytes, data);
                break;
            case PdfFormDataFormat.Xfdf:
                Forms.XmlFormData.ReadXfdf(bytes, data);
                break;
            case PdfFormDataFormat.Xml:
                Forms.XmlFormData.ReadXml(bytes, data);
                break;
            default:
                Forms.TextFormData.Read(bytes.Span, data);
                break;
        }

        return data;
    }

    /// <summary>
    /// The format of form data, from its first bytes: FDF starts with <c>%FDF-</c>, XFDF and XML start with an XML
    /// declaration or element (XFDF's root element is <c>xfdf</c>), and anything else is read as tab-delimited text. A byte
    /// order mark and white space before them are skipped.
    /// </summary>
    public static PdfFormDataFormat DetectFormat(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> start = bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes[3..] : bytes;
        if (start.TrimStart(" \t\r\n\f\0"u8).StartsWith("%FDF-"u8))
        {
            return PdfFormDataFormat.Fdf;
        }

        if (Forms.XmlFormData.RootName(bytes) is string root)
        {
            return root == "xfdf" ? PdfFormDataFormat.Xfdf : PdfFormDataFormat.Xml;
        }

        return PdfFormDataFormat.Text;
    }

    /// <summary>Adds an empty record after the others, for tab-delimited text of several records, and returns it.</summary>
    public IList<PdfFormValue> AddRecord()
    {
        List<PdfFormValue> record = [];
        records.Add(record);
        return record;
    }

    /// <summary>The first value with a fully qualified name in <see cref="Fields"/>; false when there is none.</summary>
    public bool TryGetValue(string name, out PdfFormValue value)
    {
        ArgumentNullException.ThrowIfNull(name);
        value = Fields.FirstOrDefault(v => v.Name == name)!;
        return value is not null;
    }

    /// <summary>
    /// Writes the values in a format: FDF and XFDF with <see cref="FileName"/> and <see cref="Comments"/>; tab-delimited text with every record,
    /// as UTF-8 with a byte order mark; the others with the first record.
    /// </summary>
    public void Write(Stream stream, PdfFormDataFormat format)
    {
        ArgumentNullException.ThrowIfNull(stream);
        switch (format)
        {
            case PdfFormDataFormat.Fdf:
                Forms.FdfFormat.Write(this, stream);
                break;
            case PdfFormDataFormat.Xfdf:
                Forms.XmlFormData.WriteXfdf(this, stream);
                break;
            case PdfFormDataFormat.Xml:
                Forms.XmlFormData.WriteXml(this, stream);
                break;
            case PdfFormDataFormat.Text:
                Forms.TextFormData.Write(this, stream);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Not a form data format.");
        }
    }

    /// <summary>Writes the values to a file in a format; see <see cref="Write(Stream, PdfFormDataFormat)"/>.</summary>
    public void Save(string path, PdfFormDataFormat format)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using FileStream file = new(path, FileMode.Create, FileAccess.Write);
        Write(file, format);
    }

    /// <summary>The values in a format as bytes; see <see cref="Write(Stream, PdfFormDataFormat)"/>.</summary>
    public byte[] ToBytes(PdfFormDataFormat format)
    {
        using MemoryStream output = new();
        Write(output, format);
        return output.ToArray();
    }

    /// <summary>Notes something skipped while reading.</summary>
    internal void Warn(PdfWarningCode code, string message)
    {
        if (warnings.Count < IO.WarningLog.MaxWarnings)
        {
            warnings.Add(new PdfWarning(code, message));
        }
    }

    internal void AddWarnings(IEnumerable<PdfWarning> found)
    {
        foreach (PdfWarning warning in found)
        {
            if (warnings.Count < IO.WarningLog.MaxWarnings)
            {
                warnings.Add(warning);
            }
        }
    }

    /// <summary>Whether a value was refused by <see cref="Add"/>, so reading is over.</summary>
    internal bool IsFull { get; private set; }

    /// <summary>
    /// Adds a value to the last record, unless the file already gave too many, or too much text: each of its values counts,
    /// and a field without one counts once. A refusal is warned about.
    /// </summary>
    internal bool Add(PdfFormValue value)
    {
        int count = Math.Max(1, value.Values.Count);
        long length = value.Name.Length;
        for (int i = 0; i < value.Values.Count; i++)
        {
            length += value.Values[i].Length;
        }

        if (IsFull || count > MaxFields - read || length > characters)
        {
            if (!IsFull)
            {
                IsFull = true;
                Warn(PdfWarningCode.FormDataIgnored, count > MaxFields - read
                    ? $"Only the first {MaxFields} values were read."
                    : $"Only the first {read} values were read: the file gives more text than is taken from one file.");
            }

            return false;
        }

        read += count;
        characters -= length;
        records[^1].Add(value);
        return true;
    }

    /// <summary>
    /// The fully qualified name of a field below <paramref name="prefix"/>; null when it would be longer than
    /// <see cref="MaxNameLength"/>.
    /// </summary>
    internal static string? FullName(string prefix, string partial)
    {
        if ((long)prefix.Length + partial.Length + 1 > MaxNameLength)
        {
            return null;
        }

        return prefix.Length == 0 ? partial : partial.Length == 0 ? prefix : $"{prefix}.{partial}";
    }

    /// <summary>Notes once that fields were skipped for their names' length.</summary>
    internal void WarnLongName()
    {
        if (!longNameWarned)
        {
            longNameWarned = true;
            Warn(PdfWarningCode.FormDataIgnored, $"Fields with names longer than {MaxNameLength} characters were not read.");
        }
    }
}

/// <summary>A field's value in <see cref="PdfFormData"/>: its fully qualified name and one value, or several for a list box.</summary>
public sealed class PdfFormValue
{
    /// <summary>A field with one value; <see langword="null"/> gives a field without a value.</summary>
    public PdfFormValue(string name, string? value)
        : this(name, value is null ? [] : [value])
    {
    }

    /// <summary>A field with several values, as a list box where several options are selected.</summary>
    public PdfFormValue(string name, IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(values);
        Name = name;
        Values = [.. values];
        if (Values.Any(v => v is null))
        {
            throw new ArgumentException("A value may not be null.", nameof(values));
        }
    }

    /// <summary>The fully qualified field name, such as <c>customer.name</c>.</summary>
    public string Name { get; }

    /// <summary>The values: one for most fields, several for a list box with several selected, none for a field without a value.</summary>
    public IReadOnlyList<string> Values { get; }

    /// <summary>The first value, or <see langword="null"/> when there is none.</summary>
    public string? Value => Values.Count > 0 ? Values[0] : null;

    /// <summary>Whether FDF holds the value as a name (a button's state) rather than a string.</summary>
    internal bool IsName { get; init; }

    /// <summary>The name and values, for debugging.</summary>
    public override string ToString()
    {
        return $"{Name} = {string.Join(" | ", Values)}";
    }
}

/// <summary>The formats <see cref="PdfFormData"/> reads and writes.</summary>
public enum PdfFormDataFormat
{
    /// <summary>Forms Data Format (ISO 32000-2, 12.7.8): PDF syntax, as a submit-form action sends by default.</summary>
    Fdf,

    /// <summary>XML Forms Data Format (ISO 19444-1).</summary>
    Xfdf,

    /// <summary>Acrobat's XML form data: one element per field, named after it, nested as the fields are.</summary>
    Xml,

    /// <summary>Acrobat's tab-delimited text: a line of field names, then one line per record.</summary>
    Text,
}
