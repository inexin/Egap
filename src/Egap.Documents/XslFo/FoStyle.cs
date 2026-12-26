using Egami.Pixels;

namespace Egap.Documents.XslFo;

/// <summary>Which edge of an area, relative to the writing mode (XSL 1.1, 7.3): before, after, start or end.</summary>
internal enum FoEdge
{
    Before,
    After,
    Start,
    End,
}

/// <summary>
/// The properties of one formatting object: the values its attributes specify, those it inherits from its parent, and the
/// initial values of the rest (XSL 1.1, 5.1). Expressions are evaluated where they are specified, so an <c>em</c>, a
/// <c>from-parent()</c> or a percentage of the containing reference area means what it means there.
/// </summary>
internal sealed class FoStyle : IFoExpressionContext
{
    private readonly Dictionary<string, string> specified;
    private readonly double pixelSize;
    private Dictionary<string, IReadOnlyList<FoValue>>? evaluated;
    private double? fontSize;
    private double? startIndent;
    private double? endIndent;
    private (double? Factor, double Points)? lineHeight;

    /// <summary>The properties of <paramref name="element"/> inside <paramref name="parent"/>.</summary>
    /// <param name="parent">The parent's properties; null for the root.</param>
    /// <param name="element">The formatting object.</param>
    /// <param name="referenceWidth">The width of the reference area the object is in, in points, which percentages of widths and indents are of.</param>
    /// <param name="pixelSize">Points per <c>px</c>.</param>
    /// <param name="unknown">Told the name of each attribute that is not an XSL property.</param>
    public FoStyle(FoStyle? parent, FoElement element, double referenceWidth, double pixelSize, Action<string>? unknown = null)
    {
        Parent = parent;
        Element = element;
        ReferenceWidth = referenceWidth;
        this.pixelSize = pixelSize;
        specified = FoProperties.Specified(element, unknown);
    }

    private FoStyle(FoStyle parent, Dictionary<string, string> specified, double referenceWidth)
    {
        Parent = parent;
        Element = parent.Element;
        ReferenceWidth = referenceWidth;
        pixelSize = parent.pixelSize;
        this.specified = specified;
    }

    public FoStyle? Parent { get; }

    /// <summary>For a table cell, the properties of the table-column it starts in, for from-table-column().</summary>
    public FoStyle? TableColumn { get; set; }

    public FoElement Element { get; }

    /// <summary>The width of the reference area the object is in, in points.</summary>
    public double ReferenceWidth { get; }

    /// <summary>The run format made for text with these properties, kept for the next run.</summary>
    public RunFormat? RunFormat { get; set; }

    public double PixelSize => pixelSize;

    /// <summary>
    /// Properties that inherit from these but specify nothing of their own and sit in a reference area of
    /// <paramref name="referenceWidth"/> (a table cell's content, say).
    /// </summary>
    public FoStyle Within(double referenceWidth) => new(this, new Dictionary<string, string>(StringComparer.Ordinal), referenceWidth);

    /// <summary>Whether the object's own attributes set the property.</summary>
    public bool Has(string name) => specified.ContainsKey(name);

    /// <summary>Whether the object's own attributes set any property whose name starts with <paramref name="prefix"/>.</summary>
    public bool HasAny(string prefix)
    {
        foreach (string name in specified.Keys)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The property's specified text on this object, or null.</summary>
    public string? Raw(string name) => specified.GetValueOrDefault(name);

    /// <summary>
    /// The property's value: as specified here, else inherited from the parent when the property is inherited, else its
    /// initial value; empty when it has none.
    /// </summary>
    public IReadOnlyList<FoValue> Get(string name)
    {
        if (specified.TryGetValue(name, out string? raw))
        {
            if (raw == "inherit")
            {
                return Parent?.Get(name) ?? Initial(name);
            }

            evaluated ??= new(StringComparer.Ordinal);
            if (!evaluated.TryGetValue(name, out IReadOnlyList<FoValue>? values))
            {
                values = FoExpression.Evaluate(raw, this, name);
                evaluated[name] = values;
            }

            return values;
        }

        if (Parent is not null && FoProperties.IsInherited(name))
        {
            return Parent.Get(name);
        }

        return Initial(name);
    }

    private List<FoValue> Initial(string name)
    {
        return FoProperties.Initial(name) is { } initial ? FoExpression.Evaluate(initial, this, name) : [];
    }

    /// <summary>The value of a compound property's component (XSL 1.1, 5.11): the component, else the whole value, else the fallback component.</summary>
    public IReadOnlyList<FoValue> Component(string name, string component, string? fallback = null)
    {
        if (Has($"{name}.{component}"))
        {
            return Get($"{name}.{component}");
        }

        if (Has(name))
        {
            return Get(name);
        }

        if (fallback is not null && Has($"{name}.{fallback}"))
        {
            return Get($"{name}.{fallback}");
        }

        return Parent is not null && FoProperties.IsInherited(name) ? Parent.Component(name, component, fallback) : Get($"{name}.{component}");
    }

    /// <summary>The first value's enumeration token or string, or null.</summary>
    public string? Keyword(string name)
    {
        return Get(name) is [{ Kind: FoValueKind.Name or FoValueKind.String } first, ..] ? first.Text : null;
    }

    /// <summary>
    /// A length property in points, a percentage taken of <paramref name="basis"/> (the reference area's width when null);
    /// null when it is not a length (auto, none) or not set. An inherited length is the parent's, resolved there.
    /// </summary>
    public double? Length(string name, double? basis = null)
    {
        if (!specified.ContainsKey(name) && Parent is not null && FoProperties.IsInherited(name))
        {
            return Parent.Length(name, basis);
        }

        return Get(name) is [{ IsNumeric: true } value, ..] ? value.Resolve(basis ?? ReferenceWidth) : null;
    }

    /// <summary>A length from a list of values, as <see cref="Length(string, double?)"/> resolves one.</summary>
    public double? Length(IReadOnlyList<FoValue> values, double? basis = null)
    {
        return values is [{ IsNumeric: true } value, ..] ? value.Resolve(basis ?? ReferenceWidth) : null;
    }

    /// <summary>A number property, or null.</summary>
    public double? Number(string name)
    {
        return Get(name) is [{ Kind: FoValueKind.Number } value, ..] ? value.Number : null;
    }

    /// <summary>A colour property, or null when it is not set, is <c>transparent</c> or is not a colour.</summary>
    public Rgba8? Color(string name)
    {
        Rgba8? color = Get(name) switch
        {
            [{ Kind: FoValueKind.Color } value, ..] => value.Color,
            [{ Kind: FoValueKind.Name, Text: { } named }, ..] => FoColors.Named(named),
            _ => null,
        };
        return color is { A: 0 } ? null : color;
    }

    /// <summary>The computed font size in points (XSL 1.1, 7.9.4).</summary>
    public double FontSize => fontSize ??= ComputeFontSize();

    private double ParentFontSize => Parent?.FontSize ?? 12;

    private double ComputeFontSize()
    {
        if (!specified.TryGetValue("font-size", out string? raw) || raw == "inherit")
        {
            return ParentFontSize;
        }

        double size = Get("font-size") switch
        {
            [{ Kind: FoValueKind.Name, Text: { } name }, ..] => name switch
            {
                "xx-small" => 12 / 1.728,
                "x-small" => 12 / 1.44,
                "small" => 10,
                "medium" => 12,
                "large" => 14.4,
                "x-large" => 17.28,
                "xx-large" => 20.736,
                "larger" => ParentFontSize * 1.2,
                "smaller" => ParentFontSize / 1.2,
                _ => ParentFontSize,
            },
            [{ Kind: FoValueKind.Length } value, ..] => value.Resolve(ParentFontSize),
            _ => ParentFontSize,
        };
        // Text of size 0 is not seen: the smallest size the model holds stands for it.
        if (size == 0)
        {
            return 0.5;
        }

        return double.IsFinite(size) && size > 0 ? Math.Min(size, 1638) : ParentFontSize;
    }

    /// <summary>
    /// The line height in points for this object's font size: <c>normal</c> is 1.2 times the font size, a number multiplies
    /// the font size where it is used, and a length or percentage is fixed where it is specified (XSL 1.1, 7.16.4).
    /// </summary>
    public double LineHeight
    {
        get
        {
            (double? factor, double points) = LineHeightSpec();
            return factor is { } f ? f * FontSize : points;
        }
    }

    private (double? Factor, double Points) LineHeightSpec()
    {
        if (lineHeight is { } known)
        {
            return known;
        }

        (double? Factor, double Points) spec;
        if (Has("line-height") || Has("line-height.optimum") || Has("line-height.minimum"))
        {
            spec = Component("line-height", "optimum", "minimum") switch
            {
                [{ Kind: FoValueKind.Number } number, ..] when number.Number >= 0 => (number.Number, 0),
                [{ Kind: FoValueKind.Length } length, ..] => (null, Math.Max(0, length.Resolve(FontSize))),
                [{ Kind: FoValueKind.Name, Text: "inherit" }, ..] => Parent?.LineHeightSpec() ?? (1.2, 0),
                _ => (1.2, 0),
            };
        }
        else
        {
            spec = Parent?.LineHeightSpec() ?? (1.2, 0);
        }

        lineHeight = spec;
        return spec;
    }

    /// <summary>Whether the writing mode runs right to left (rl-tb).</summary>
    public bool RightToLeft => Keyword("writing-mode") is { } mode && mode.StartsWith("rl", StringComparison.Ordinal)
        || (Keyword("direction") == "rtl" && Element.Is("bidi-override"));

    /// <summary>The absolute side an edge is on: before is top, after is bottom, start and end are left and right in the writing mode.</summary>
    public string Absolute(FoEdge edge) => edge switch
    {
        FoEdge.Before => "top",
        FoEdge.After => "bottom",
        FoEdge.Start => RightToLeft ? "right" : "left",
        _ => RightToLeft ? "left" : "right",
    };

    private static string Relative(FoEdge edge) => edge switch
    {
        FoEdge.Before => "before",
        FoEdge.After => "after",
        FoEdge.Start => "start",
        _ => "end",
    };

    /// <summary>
    /// The name of the property that sets an edge's padding or border aspect here: the relative one when it is given, else
    /// the absolute one it corresponds to (XSL 1.1, 5.3.1).
    /// </summary>
    private string Corresponding(string prefix, FoEdge edge, string suffix)
    {
        string relative = $"{prefix}-{Relative(edge)}{suffix}";
        return Has(relative) ? relative : $"{prefix}-{Absolute(edge)}{suffix}";
    }

    /// <summary>The padding on an edge, in points.</summary>
    public double Padding(FoEdge edge)
    {
        string name = Corresponding("padding", edge, "");
        IReadOnlyList<FoValue> values = Has(name) ? Get(name) : Component(name, "length");
        return Math.Max(0, Length(values) ?? 0);
    }

    /// <summary>The border on an edge, or null when there is none.</summary>
    public Border? Border(FoEdge edge) => BorderLine(edge, out bool transparent) is { } border && !transparent ? border : null;

    private bool IsTransparent(string name) => Get(name) switch
    {
        [{ Kind: FoValueKind.Color } value, ..] => value.Color is { A: 0 },
        [{ Kind: FoValueKind.Name, Text: { } named }, ..] => FoColors.Named(named) is { A: 0 },
        _ => false,
    };

    private Border? BorderLine(FoEdge edge, out bool transparent)
    {
        transparent = false;
        string style = Keyword(Corresponding("border", edge, "-style")) ?? "none";
        if (style is "none" or "hidden")
        {
            return null;
        }

        IReadOnlyList<FoValue> widthValues = Get(Corresponding("border", edge, "-width"));
        string widthName = Corresponding("border", edge, "-width");
        if (widthValues.Count == 0 && Has(widthName + ".length"))
        {
            widthValues = Get(widthName + ".length");
        }

        double width = widthValues switch
        {
            [{ Kind: FoValueKind.Name, Text: "thin" }, ..] => 0.5,
            [{ Kind: FoValueKind.Name, Text: "thick" }, ..] => 2,
            [{ IsNumeric: true } value, ..] => value.Resolve(ReferenceWidth),
            _ => 1,
        };
        if (!(width > 0))
        {
            return null;
        }

        string colorName = Corresponding("border", edge, "-color");
        Rgba8? own = Color(colorName);
        transparent = own is null && IsTransparent(colorName);
        Rgba8 color = own ?? Color("color") ?? new Rgba8(0, 0, 0, 255);
        BorderStyle line = style switch
        {
            "dotted" => BorderStyle.Dotted,
            "dashed" => BorderStyle.Dashed,
            "double" => BorderStyle.Double,
            "groove" => BorderStyle.ThreeDEngrave,
            "ridge" => BorderStyle.ThreeDEmboss,
            "inset" => BorderStyle.Inset,
            "outset" => BorderStyle.Outset,
            _ => BorderStyle.Single,
        };
        return new Border(line, width, DocumentColor.FromRgb(color));
    }

    /// <summary>The width a border takes on an edge, 0 when there is none.</summary>
    public double BorderWidth(FoEdge edge) => BorderLine(edge, out _) is { } border ? border.Width : 0;

    /// <summary>The room a border that is not drawn takes on an edge.</summary>
    public double UnseenBorderWidth(FoEdge edge) => BorderLine(edge, out bool transparent) is { } border && transparent ? border.Width : 0;

    /// <summary>Whether the margin corresponding to an edge is set here.</summary>
    private bool HasMargin(FoEdge edge) => Has("margin-" + Absolute(edge));

    /// <summary>
    /// Whether the space on one edge comes from a margin above 0, with no space-before or space-after given: XSL 1.1, 5.3.2
    /// gives such space conditionality retain, so it stays at the top of a page.
    /// </summary>
    public bool SpaceFromMargin(FoEdge edge)
    {
        string name = edge == FoEdge.Before ? "space-before" : "space-after";
        return !Has(name) && !Has(name + ".optimum") && !Has(name + ".minimum") && HasMargin(edge) && Margin(edge) > 0;
    }

    private double Margin(FoEdge edge) => Length("margin-" + Absolute(edge)) ?? 0;

    /// <summary>Whether the object makes a reference area of its own, whose start-indent the margins set alone (XSL 1.1, 5.3.2).</summary>
    private bool MakesReferenceArea => Element.IsFo && Element.LocalName is "block-container" or "table" or "table-cell" or "inline-container";

    /// <summary>
    /// The start-indent in points: the distance from the start edge of the content rectangle of the reference area to the
    /// start edge of this object's content rectangle (XSL 1.1, 7.11.4), from start-indent when given, else from the margin
    /// that corresponds to it, else inherited.
    /// </summary>
    public double StartIndent => startIndent ??= ComputeIndent(FoEdge.Start);

    /// <summary>The end-indent in points, as <see cref="StartIndent"/> on the end edge.</summary>
    public double EndIndent => endIndent ??= ComputeIndent(FoEdge.End);

    private double ComputeIndent(FoEdge edge)
    {
        string name = edge == FoEdge.Start ? "start-indent" : "end-indent";
        double inherited = edge == FoEdge.Start ? Parent?.StartIndent ?? 0 : Parent?.EndIndent ?? 0;
        if (specified.TryGetValue(name, out string? raw) && raw != "inherit")
        {
            return Get(name) is [{ IsNumeric: true } value, ..] ? value.Resolve(ReferenceWidth) : inherited;
        }

        if (HasMargin(edge))
        {
            double own = Margin(edge) + Padding(edge) + BorderWidth(edge);
            return MakesReferenceArea ? own : inherited + own;
        }

        return inherited;
    }

    /// <summary>The space before (or after) the object's areas, in points: the space property's optimum, else the margin that corresponds to it (XSL 1.1, 5.3.2).</summary>
    public double Space(FoEdge edge)
    {
        string name = edge == FoEdge.Before ? "space-before" : "space-after";
        if (Has(name) || Has(name + ".optimum") || Has(name + ".minimum"))
        {
            return Length(Component(name, "optimum", "minimum")) ?? 0;
        }

        return HasMargin(edge) ? Margin(edge) : 0;
    }

    /// <summary>Whether a keep property (keep-together, keep-with-next, keep-with-previous) asks to keep in any context.</summary>
    public bool Keeps(string name)
    {
        foreach (string component in (ReadOnlySpan<string>)["within-page", "within-column", "within-line"])
        {
            if (Has($"{name}.{component}") ? Get($"{name}.{component}") is [var v, ..] && !v.IsName("auto") : false)
            {
                return component != "within-line";
            }
        }

        if (Has(name))
        {
            return Get(name) is [var whole, ..] && !whole.IsName("auto");
        }

        return name == "keep-together" && Parent is not null && Parent.Keeps(name) && Parent.Element.IsFo
            && Parent.Element.LocalName is not ("flow" or "static-content" or "page-sequence" or "root");
    }

    // ---- IFoExpressionContext ---------------------------------------------------------------------------------------

    double IFoExpressionContext.EmSize(string property) => property == "font-size" ? ParentFontSize : FontSize;

    IReadOnlyList<FoValue>? IFoExpressionContext.Function(string function, string property)
    {
        if (function == "from-table-column")
        {
            for (FoStyle? style = this; style is not null && !style.Element.Is("table"); style = style.Parent)
            {
                if (style.TableColumn is { } column)
                {
                    column.Prime(property);
                    return column.Computed(property);
                }
            }
        }

        switch (function)
        {
            case "from-parent" or "inherited-property-value" or "from-table-column" or "merge-property-values":
                Prime(property);
                return Parent?.Computed(property);
            case "from-nearest-specified-value":
                Prime(property);
                for (FoStyle? style = Parent; style is not null; style = style.Parent)
                {
                    if (style.Has(property))
                    {
                        return style.Computed(property);
                    }
                }

                return Parent?.Computed(property);
            case "body-start":
                return ListBlock() is { } list ? [FoValue.Points(list.StartIndent + (list.Length("provisional-distance-between-starts") ?? 24))] : null;
            case "label-end":
                if (ListBlock() is { } block)
                {
                    double distance = block.Length("provisional-distance-between-starts") ?? 24;
                    double separation = block.Length("provisional-label-separation") ?? 6;
                    return [FoValue.Points(block.ReferenceWidth - (block.StartIndent + distance - separation))];
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Computes the property on the ancestors that have not yet, the outermost first, so that a chain of
    /// <c>from-parent()</c> as long as the file is deep does not recurse through every one of them.
    /// </summary>
    private void Prime(string property)
    {
        Stack<FoStyle>? pending = null;
        for (FoStyle? style = Parent; style is not null && !style.Knows(property); style = style.Parent)
        {
            (pending ??= new()).Push(style);
        }

        while (pending is not null && pending.TryPop(out FoStyle? style))
        {
            switch (property)
            {
                case "start-indent":
                    _ = style.StartIndent;
                    break;
                case "end-indent":
                    _ = style.EndIndent;
                    break;
                case "font-size":
                    _ = style.FontSize;
                    break;
                case "line-height":
                    _ = style.LineHeight;
                    break;
                default:
                    if (style.Has(property))
                    {
                        _ = style.Get(property);
                    }

                    break;
            }
        }
    }

    /// <summary>Whether the property's computed value is already kept here.</summary>
    private bool Knows(string property) => property switch
    {
        "start-indent" => startIndent is not null,
        "end-indent" => endIndent is not null,
        "font-size" => fontSize is not null,
        "line-height" => lineHeight is not null,
        _ => evaluated?.ContainsKey(property) == true,
    };

    /// <summary>The nearest list-block, from the parent up.</summary>
    private FoStyle? ListBlock()
    {
        for (FoStyle? style = Parent; style is not null; style = style.Parent)
        {
            if (style.Element.Is("list-block"))
            {
                return style;
            }
        }

        return null;
    }

    /// <summary>A property's computed value here, lengths in points, for the property functions.</summary>
    private IReadOnlyList<FoValue> Computed(string property)
    {
        return property switch
        {
            "start-indent" => [FoValue.Points(StartIndent)],
            "end-indent" => [FoValue.Points(EndIndent)],
            "font-size" => [FoValue.Points(FontSize)],
            "line-height" => [FoValue.Points(LineHeight)],
            _ => [.. Get(property).Select(v => v.Kind == FoValueKind.Length && v.Percent != 0 ? FoValue.Points(v.Resolve(ReferenceWidth)) with { Proportional = v.Proportional } : v)],
        };
    }
}
