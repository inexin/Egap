using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Egap.Spreadsheets;

/// <summary>A workbook's worksheets in tab order; names are unique, case ignored, as in Excel.</summary>
public sealed class WorksheetCollection : IReadOnlyList<Worksheet>
{
    private static readonly System.Buffers.SearchValues<char> ForbiddenInNames = System.Buffers.SearchValues.Create(@":\/?*[]");

    private readonly Workbook workbook;
    private readonly List<Worksheet> sheets = [];

    internal WorksheetCollection(Workbook workbook)
    {
        this.workbook = workbook;
    }

    /// <summary>How many sheets there are.</summary>
    public int Count => sheets.Count;

    /// <summary>The sheet at a zero-based tab position.</summary>
    /// <exception cref="ArgumentOutOfRangeException">There is no sheet at that position.</exception>
    public Worksheet this[int index] => sheets[index];

    /// <summary>The sheet with a name, case ignored.</summary>
    /// <exception cref="KeyNotFoundException">No sheet has that name.</exception>
    public Worksheet this[string name] =>
        TryGet(name, out Worksheet? sheet) ? sheet : throw new KeyNotFoundException($"The workbook has no sheet named '{name}'.");

    /// <summary>Adds a sheet at the end.</summary>
    /// <param name="name">The sheet's name, or null for the next free <c>SheetN</c>.</param>
    /// <exception cref="ArgumentException">The name is not one Excel allows, or another sheet has it.</exception>
    public Worksheet Add(string? name = null) => Insert(sheets.Count, name);

    /// <summary>Adds a sheet at a tab position.</summary>
    /// <param name="index">The position, from 0 to <see cref="Count"/>.</param>
    /// <param name="name">The sheet's name, or null for the next free <c>SheetN</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The position is past the end.</exception>
    /// <exception cref="ArgumentException">The name is not one Excel allows, or another sheet has it.</exception>
    public Worksheet Insert(int index, string? name = null)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)sheets.Count, nameof(index));
        name ??= FreeName();
        CheckName(name, null);
        return Place(index, name);
    }

    /// <summary>
    /// Adds a sheet a file holds, at the end. The file's other sheets, such as chart sheets, do not take its name from it, as
    /// a file that gives two sheets one name still loads.
    /// </summary>
    internal Worksheet AddRead(string? name)
    {
        name ??= FreeName();
        CheckName(name, null, others: false);
        return Place(sheets.Count, name);
    }

    /// <summary>
    /// As <see cref="AddRead(string?)"/>, for a reader that adds its sheets before their cells and holds in
    /// <paramref name="taken"/> the names they have, so that a workbook of many sheets loads in linear time.
    /// </summary>
    internal Worksheet AddRead(string? name, HashSet<string> taken)
    {
        if (string.IsNullOrEmpty(name) || !taken.Add(name))
        {
            int n = sheets.Count + 1;
            while (!taken.Add(name = "Sheet" + n.ToString(CultureInfo.InvariantCulture)))
            {
                n++;
            }
        }

        CheckName(name, null, others: false, unique: true);
        return Place(sheets.Count, name, reading: true);
    }

    private Worksheet Place(int index, string name, bool reading = false)
    {
        Worksheet sheet = new(workbook, name);
        sheets.Insert(index, sheet);

        // A sheet may come into a 3-D reference's span, or bear a name a formula was waiting for.
        if (!reading && sheets.Any(s => s.Formulas.Count > 0))
        {
            workbook.Recompile();
        }

        return sheet;
    }

    /// <summary>Removes a sheet from the workbook; the sheet can no longer be used. What referred to it reads <c>#REF!</c>.</summary>
    /// <returns>Whether the sheet was in this workbook.</returns>
    public bool Remove(Worksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        int at = sheets.IndexOf(sheet);
        if (at < 0)
        {
            return false;
        }

        string[] order = [.. sheets.Select(s => s.Name)];
        sheets.RemoveAt(at);
        foreach (SheetDrawing drawing in sheet.Drawings)
        {
            drawing.ForgetFilledCells(workbook);
        }

        workbook.Names.RemoveLocalTo(sheet);
        HashSet<string> tables = new(sheet.Tables.Select(t => t.Name), StringComparer.OrdinalIgnoreCase);
        sheet.Detach();
        workbook.SheetRemoved(sheet.Name, order, tables);
        workbook.Recompile();
        return true;
    }

    /// <summary>Moves a sheet to another tab position.</summary>
    /// <exception cref="ArgumentException">The sheet is not in this workbook.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The position is not that of a sheet.</exception>
    public void Move(Worksheet sheet, int index)
    {
        int from = IndexOf(sheet);
        if (from < 0)
        {
            throw new ArgumentException("The sheet is not in this workbook.", nameof(sheet));
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)sheets.Count, nameof(index));
        sheets.RemoveAt(from);
        sheets.Insert(index, sheet);

        // Which sheets a 3-D reference such as Sheet1:Sheet3!A1 spans follows their order.
        if (from != index)
        {
            workbook.Recompile();
        }
    }

    /// <summary>The tab position of a sheet, or -1 when it is not in this workbook.</summary>
    public int IndexOf(Worksheet sheet) => sheets.IndexOf(sheet);

    /// <summary>Whether a sheet has a name, case ignored.</summary>
    public bool Contains(string name) => TryGet(name, out _);

    /// <summary>Finds the sheet with a name, case ignored.</summary>
    public bool TryGet(string name, [NotNullWhen(true)] out Worksheet? sheet)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (Worksheet candidate in sheets)
        {
            if (string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                sheet = candidate;
                return true;
            }
        }

        sheet = null;
        return false;
    }

    /// <inheritdoc/>
    public IEnumerator<Worksheet> GetEnumerator() => sheets.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// Checks that a sheet may take a name: 1 to 31 characters, none of <c>: \ / ? * [ ]</c> or those a file cannot hold, no
    /// apostrophe at either end, and not another sheet's, a chart sheet's among them unless <paramref name="others"/> is false.
    /// </summary>
    internal void CheckName(string name, Worksheet? renamed, bool others = true, bool unique = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is 0 or > 31 || name.AsSpan().IndexOfAny(ForbiddenInNames) >= 0 || name[0] == '\'' || name[^1] == '\''
            || !ReferenceEquals(XmlChars.Clean(name), name))
        {
            throw new ArgumentException(
                $"'{name}' is not a sheet name Excel allows: 1 to 31 characters, none of : \\ / ? * [ ] or control characters, and no apostrophe at either end.",
                nameof(name));
        }

        if (!unique && TryGet(name, out Worksheet? other) && other != renamed)
        {
            throw new ArgumentException($"The workbook already has a sheet named '{other.Name}'.", nameof(name));
        }

        // A sheet keeping its own name, in another case, takes it from no one.
        if (others && !name.Equals(renamed?.Name, StringComparison.OrdinalIgnoreCase) && TakenByOtherSheet(name))
        {
            throw new ArgumentException($"The workbook already has a sheet named '{name}'.", nameof(name));
        }
    }

    /// <summary>Whether a chart sheet, or another sheet of the file that is kept as it is, has a name.</summary>
    private bool TakenByOtherSheet(string name) =>
        workbook.ChartSheets.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        || workbook.Source?.KeptSheets.Any(s => name.Equals((string?)s.Element.Attribute("name"), StringComparison.OrdinalIgnoreCase)) == true;

    private string FreeName()
    {
        for (int n = sheets.Count + 1; ; n++)
        {
            string name = "Sheet" + n.ToString(CultureInfo.InvariantCulture);
            if (!Contains(name) && !TakenByOtherSheet(name))
            {
                return name;
            }
        }
    }
}
