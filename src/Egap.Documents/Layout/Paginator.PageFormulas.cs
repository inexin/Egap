using System.Globalization;

using Egap.Documents.Odf;

namespace Egap.Documents.Layout;

internal sealed partial class Paginator
{
    /// <summary>Whether the layout gives a field's text on each page, in place of its stored result.</summary>
    internal static bool ShowsPageText(Field field)
    {
        FieldKind kind = field.Kind;
        return kind is FieldKind.Page or FieldKind.NumPages or FieldKind.SectionPages or FieldKind.PageRef
            || (kind == FieldKind.Formula && PageFormula.Parse(field) is not null)
            || (kind == FieldKind.Unknown && IsMarker(field));
    }

    /// <summary>A formula that needs the page count: it may name a page after the last one.</summary>
    private static bool LooksAhead(Field field) => SelectedPage(field) is { } selected && PageFormula.Parse(field) is { } formula && (selected > 0 || formula.Offset > 0);

    /// <summary>
    /// For a formula read from an ODF page number field, the page it selects (-1, 0 or 1); null for any other field. ODF shows
    /// no number when the page does not exist (ODF 1.3 Part 3, 19.851), where Word's formula goes on counting.
    /// </summary>
    private static int? SelectedPage(Field field) =>
        field.Start.HasExtensions ? field.Start.Extensions.Get<OdtExtension>(OdtExtension.Format)?.SelectedPage : null;

    /// <summary>A page formula's text on the page being filled, numbered as a PAGE field there; null for other formulas.</summary>
    private string? PageFormulaText(Field field)
    {
        if (PageFormula.Parse(field) is not (int offset, string switches))
        {
            return null;
        }

        if (SelectedPage(field) is { } selected)
        {
            int current = pages.Count;
            if (current + selected < 1 || current + offset < 1 || (totalPages > 0 && (current + selected > totalPages || current + offset > totalPages)))
            {
                return "";
            }
        }

        int value = pageNumber + offset;
        NumberStyle style = section?.PageSetup.PageNumberStyle ?? NumberStyle.Decimal;
        string plain = value > 0 ? Numbering.Format(value, style) : value.ToString(CultureInfo.InvariantCulture);
        if (switches.Length == 0)
        {
            return plain;
        }

        FieldCode code = FieldCode.Parse("= " + switches);
        string text = code.Switch("\\#") is { Length: > 0 } picture ? FieldCode.FormatNumber(value, picture) : plain;
        return code.ApplyGeneralFormat(text);
    }
}
