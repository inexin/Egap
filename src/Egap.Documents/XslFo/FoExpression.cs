using System.Globalization;
using System.Runtime.CompilerServices;

using Egami.Pixels;

namespace Egap.Documents.XslFo;

/// <summary>What an XSL expression evaluated to (XSL 1.1, 5.9.2).</summary>
internal enum FoValueKind
{
    /// <summary>A number with no unit.</summary>
    Number,

    /// <summary>A length: points, a percentage of a reference length, and table column units, added up.</summary>
    Length,

    /// <summary>A colour.</summary>
    Color,

    /// <summary>A name: an enumeration token such as <c>bold</c> or <c>auto</c>, or a property name an expression names.</summary>
    Name,

    /// <summary>A string literal, or the address inside <c>url(...)</c>.</summary>
    String,
}

/// <summary>
/// One value of an XSL property expression. A length keeps its percentage and its proportional column units apart from its
/// points, so <c>100% - 6pt</c> resolves once the length the percentage is of is known.
/// </summary>
internal readonly record struct FoValue(FoValueKind Kind, double Number = 0, double Percent = 0, double Proportional = 0, Rgba8 Color = default, string? Text = null)
{
    public static FoValue Points(double points) => new(FoValueKind.Length, points);

    public static FoValue Name(string name) => new(FoValueKind.Name, Text: name);

    public bool IsNumeric => Kind is FoValueKind.Number or FoValueKind.Length;

    /// <summary>Whether this is the enumeration token <paramref name="name"/>.</summary>
    public bool IsName(string name) => Kind == FoValueKind.Name && string.Equals(Text, name, StringComparison.Ordinal);

    /// <summary>A length in points with its percentage taken of <paramref name="basis"/>; a number as it is.</summary>
    public double Resolve(double basis) => Number + (Percent * basis / 100);

    public override string ToString() => Kind switch
    {
        FoValueKind.Number => Number.ToString(CultureInfo.InvariantCulture),
        FoValueKind.Length => $"{Number.ToString(CultureInfo.InvariantCulture)}pt+{Percent.ToString(CultureInfo.InvariantCulture)}%+{Proportional.ToString(CultureInfo.InvariantCulture)}*",
        FoValueKind.Color => $"#{Color.R:x2}{Color.G:x2}{Color.B:x2}",
        _ => Text ?? "",
    };
}

/// <summary>What an expression's functions and relative units need from the formatting object it is evaluated on.</summary>
internal interface IFoExpressionContext
{
    /// <summary>The font size an <c>em</c> is, in points.</summary>
    double EmSize(string property);

    /// <summary>Points per <c>px</c>.</summary>
    double PixelSize { get; }

    /// <summary>
    /// A property function's value (XSL 1.1, 5.10.4): <c>from-parent</c>, <c>inherited-property-value</c>,
    /// <c>from-nearest-specified-value</c>, <c>from-table-column</c>, <c>merge-property-values</c>, <c>body-start</c> and
    /// <c>label-end</c>; null when the function does not apply here.
    /// </summary>
    IReadOnlyList<FoValue>? Function(string function, string property);
}

/// <summary>
/// The XSL expression language (XSL 1.1, 5.9): numbers with units, percentages, colours, names, strings, the arithmetic
/// operators and the core, colour and property functions. A property's value is one or more expressions, separated by
/// white space or commas (a border's width, style and colour; a list of font families).
/// </summary>
internal sealed class FoExpression
{
    private readonly string text;
    private readonly IFoExpressionContext context;
    private readonly string property;
    private int pos;
    private int depth;

    /// <summary>
    /// The most brackets and function calls open at once, counting those of the expressions a property function makes
    /// Egap evaluate on the way.
    /// </summary>
    private const int MaxNesting = 128;

    /// <summary>The largest number or length an expression gives, in either direction: about 3.5 kilometres in points.</summary>
    private const double Largest = 1e7;

    [ThreadStatic]
    private static int nesting;

    private FoExpression(string text, IFoExpressionContext context, string property)
    {
        this.text = text;
        this.context = context;
        this.property = property;
    }

    /// <summary>The values of <paramref name="text"/>, the specified value of <paramref name="property"/>.</summary>
    public static List<FoValue> Evaluate(string text, IFoExpressionContext context, string property)
    {
        FoExpression parser = new(text, context, property);
        int outside = nesting;
        try
        {
            return parser.List();
        }
        finally
        {
            nesting = outside;
        }
    }

    /// <summary>One numeric value in points, from text in a length's own syntax (no functions), or null.</summary>
    public static double? ParseLength(string text, double em = 12, double pixel = 1)
    {
        List<FoValue> values = Evaluate(text, new FixedContext(em, pixel), "");
        return values is [{ IsNumeric: true } value] && value.Percent == 0 ? value.Number : null;
    }

    private sealed class FixedContext(double em, double pixel) : IFoExpressionContext
    {
        public double PixelSize => pixel;

        public double EmSize(string property) => em;

        public IReadOnlyList<FoValue>? Function(string function, string property) => null;
    }

    private List<FoValue> List()
    {
        List<FoValue> values = [];
        SkipSpace();
        while (pos < text.Length)
        {
            if (text[pos] == ',')
            {
                pos++;
                SkipSpace();
                continue;
            }

            int start = pos;
            if (Additive() is { } value)
            {
                values.Add(value);
            }

            if (pos == start)
            {
                // Nothing an expression can start with: kept as a name of its own, so a reader can still see it.
                values.Add(FoValue.Name(text[pos].ToString()));
                pos++;
            }

            SkipSpace();
        }

        return values;
    }

    private void SkipSpace()
    {
        while (pos < text.Length && IsSpace(text[pos]))
        {
            pos++;
        }
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

    private FoValue? Additive()
    {
        FoValue? left = Multiplicative();
        while (left is { } value)
        {
            int operandEnd = pos;
            SkipSpace();
            if (pos >= text.Length || text[pos] is not ('+' or '-'))
            {
                pos = operandEnd;
                return left;
            }

            char op = text[pos];

            // "1pt -2pt" is two values; "1pt - 2pt", "1pt-2pt" and "1pt+2pt" are sums.
            bool spaceBefore = pos > operandEnd;
            bool spaceAfter = pos + 1 < text.Length && IsSpace(text[pos + 1]);
            if (op == '-' && spaceBefore && !spaceAfter)
            {
                pos = operandEnd;
                return left;
            }

            pos++;
            SkipSpace();
            if (Multiplicative() is not { } right)
            {
                return left;
            }

            left = Add(value, right, op == '-' ? -1 : 1);
        }

        return left;
    }

    private FoValue? Multiplicative()
    {
        FoValue? left = Unary();
        while (left is { } value)
        {
            int operandEnd = pos;
            SkipSpace();
            int op = pos < text.Length && text[pos] == '*' ? 1
                : Word("div") ? 2
                : Word("mod") ? 3
                : 0;
            if (op == 0)
            {
                pos = operandEnd;
                return left;
            }

            pos += op == 1 ? 1 : 3;
            SkipSpace();
            if (Unary() is not { } right)
            {
                return left;
            }

            left = op switch
            {
                1 => Multiply(value, right),
                2 => Divide(value, right),
                _ => Modulo(value, right),
            };
        }

        return left;
    }

    /// <summary>Whether the operator word <paramref name="word"/> stands at the position, followed by space or a bracket.</summary>
    private bool Word(string word)
    {
        return pos + word.Length < text.Length && string.CompareOrdinal(text, pos, word, 0, word.Length) == 0
            && (IsSpace(text[pos + word.Length]) || text[pos + word.Length] == '(');
    }

    private FoValue? Unary()
    {
        // Leading signs are counted, not recursed into, so a value of a million minus signs cannot exhaust the stack.
        int signs = 0;
        while (pos < text.Length && text[pos] == '-' && pos + 1 < text.Length && !IsSpace(text[pos + 1]))
        {
            pos++;
            signs++;
        }

        FoValue? value = Primary();
        return value is { } primary && signs % 2 == 1 ? Negate(primary) : value;
    }

    private FoValue? Primary()
    {
        if (pos >= text.Length)
        {
            return null;
        }

        char c = text[pos];
        if (c == '(')
        {
            if (++depth > 64)
            {
                return null;
            }

            Enter();
            pos++;
            SkipSpace();
            FoValue? inner = Additive();
            SkipSpace();
            if (pos < text.Length && text[pos] == ')')
            {
                pos++;
            }

            depth--;
            nesting--;
            return inner;
        }

        if (char.IsAsciiDigit(c) || (c == '.' && pos + 1 < text.Length && char.IsAsciiDigit(text[pos + 1])))
        {
            return Numeric();
        }

        if (c == '#')
        {
            return HexColor();
        }

        if (c is '\'' or '"')
        {
            int end = text.IndexOf(c, pos + 1);
            string literal = end < 0 ? text[(pos + 1)..] : text[(pos + 1)..end];
            pos = end < 0 ? text.Length : end + 1;
            return new FoValue(FoValueKind.String, Text: literal);
        }

        if (IsNameStart(c))
        {
            int start = pos;
            while (pos < text.Length && IsNameChar(text[pos]))
            {
                pos++;
            }

            string name = text[start..pos];
            if (pos < text.Length && text[pos] == '(')
            {
                return Call(name);
            }

            return FoValue.Name(name);
        }

        return null;
    }

    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ':';

    private FoValue? Numeric()
    {
        int start = pos;
        while (pos < text.Length && (char.IsAsciiDigit(text[pos]) || text[pos] == '.'))
        {
            pos++;
        }

        if (!double.TryParse(text.AsSpan(start, pos - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double number))
        {
            return null;
        }

        number = Held(number);
        if (pos < text.Length && text[pos] == '%')
        {
            pos++;
            return new FoValue(FoValueKind.Length, Percent: number);
        }

        int unitStart = pos;
        while (pos < text.Length && char.IsAsciiLetter(text[pos]))
        {
            pos++;
        }

        if (pos == unitStart)
        {
            return new FoValue(FoValueKind.Number, number);
        }

        double? scale = text.AsSpan(unitStart, pos - unitStart) switch
        {
            "pt" => 1,
            "in" => 72,
            "cm" => 72 / 2.54,
            "mm" => 72 / 25.4,
            "pc" => 12,
            "px" => context.PixelSize,
            "em" => context.EmSize(property),
            "ex" => context.EmSize(property) / 2,
            "q" or "Q" => 72 / 101.6,
            _ => null,
        };
        if (scale is null)
        {
            pos = unitStart;
            return new FoValue(FoValueKind.Number, number);
        }

        return FoValue.Points(Held(number * scale.Value));
    }

    private FoValue? HexColor()
    {
        int start = ++pos;
        while (pos < text.Length && char.IsAsciiHexDigit(text[pos]))
        {
            pos++;
        }

        return FoColors.FromHex(text.AsSpan(start, pos - start)) is { } color ? new FoValue(FoValueKind.Color, Color: color) : FoValue.Name("#");
    }

    private FoValue? Call(string name)
    {
        // The open bracket.
        pos++;
        if (name == "url")
        {
            // url(...) holds an address, quoted or not, which is not an expression.
            int close = text.IndexOf(')', pos);
            string inner = (close < 0 ? text[pos..] : text[pos..close]).Trim();
            pos = close < 0 ? text.Length : close + 1;
            if (inner.Length >= 2 && inner[0] is '\'' or '"' && inner[^1] == inner[0])
            {
                inner = inner[1..^1];
            }

            return new FoValue(FoValueKind.String, Text: inner);
        }

        if (++depth > 64)
        {
            return null;
        }

        Enter();
        List<FoValue> arguments = [];
        SkipSpace();
        while (pos < text.Length && text[pos] != ')')
        {
            int start = pos;
            if (Additive() is { } argument)
            {
                arguments.Add(argument);
            }

            SkipSpace();
            if (pos < text.Length && text[pos] == ',')
            {
                pos++;
                SkipSpace();
            }
            else if (pos == start)
            {
                pos++;
            }
        }

        if (pos < text.Length)
        {
            pos++;
        }

        depth--;
        FoValue? value = Function(name, arguments);
        nesting--;
        return value;
    }

    /// <summary>Counts an opened bracket or call, refusing what would nest past the limit or the thread's stack.</summary>
    private static void Enter()
    {
        if (++nesting > MaxNesting || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new DocumentLimitException($"Property expressions nest deeper than the limit of {MaxNesting}.");
        }
    }

    /// <summary>A number kept finite and within <see cref="Largest"/>, so no length can grow past what the model holds.</summary>
    private static double Held(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, -Largest, Largest);

    private static FoValue Held(FoValue value) => value with { Number = Held(value.Number), Percent = Held(value.Percent), Proportional = Held(value.Proportional) };

    private FoValue? Function(string name, List<FoValue> arguments)
    {
        switch (name)
        {
            case "abs" when arguments is [{ IsNumeric: true } a]:
                return a with { Number = Math.Abs(a.Number), Percent = Math.Abs(a.Percent) };
            case "floor" when arguments is [{ Kind: FoValueKind.Number } a]:
                return a with { Number = Math.Floor(a.Number) };
            case "ceiling" when arguments is [{ Kind: FoValueKind.Number } a]:
                return a with { Number = Math.Ceiling(a.Number) };
            case "round" when arguments is [{ Kind: FoValueKind.Number } a]:
                return a with { Number = Math.Floor(a.Number + 0.5) };
            case "min" when arguments is [{ IsNumeric: true } a, { IsNumeric: true } b]:
                return a.Number + a.Percent <= b.Number + b.Percent ? a : b;
            case "max" when arguments is [{ IsNumeric: true } a, { IsNumeric: true } b]:
                return a.Number + a.Percent >= b.Number + b.Percent ? a : b;
            case "rgb" or "rgb-icc" or "fop-rgb-icc" when arguments.Count >= 3:
                // rgb-icc's ICC profile and its colour values are not used: its sRGB fallback is (XSL 1.1, 5.10.2).
                return new FoValue(FoValueKind.Color, Color: new Rgba8(Channel(arguments[0]), Channel(arguments[1]), Channel(arguments[2]), 255));
            case "cmyk" when arguments.Count >= 4:
                {
                    double k = Fraction(arguments[3]);
                    byte Rgb(FoValue v) => (byte)Math.Round(255 * (1 - Fraction(v)) * (1 - k));
                    return new FoValue(FoValueKind.Color, Color: new Rgba8(Rgb(arguments[0]), Rgb(arguments[1]), Rgb(arguments[2]), 255));
                }

            case "system-color":
                return new FoValue(FoValueKind.Color, Color: arguments is [{ Text: { } system }] && FoColors.Named(system) is { } named ? named : new Rgba8(0, 0, 0, 255));
            case "proportional-column-width" when arguments is [{ Kind: FoValueKind.Number } units]:
                return new FoValue(FoValueKind.Length, Proportional: units.Number);
            case "from-parent" or "inherited-property-value" or "from-nearest-specified-value" or "from-table-column" or "merge-property-values" or "body-start" or "label-end":
                {
                    string target = arguments is [{ Kind: FoValueKind.Name, Text: { } propertyName }] ? propertyName : property;
                    IReadOnlyList<FoValue>? values = context.Function(name, target);
                    return values is [var first, ..] ? first : null;
                }

            default:
                return null;
        }

        static byte Channel(FoValue value) => (byte)Math.Clamp(Math.Round(value.Kind == FoValueKind.Length && value.Percent != 0 ? value.Percent * 2.55 : value.Number), 0, 255);

        static double Fraction(FoValue value) => Math.Clamp(value.Kind == FoValueKind.Length && value.Percent != 0 ? value.Percent / 100 : value.Number, 0, 1);
    }

    private static FoValue? Add(FoValue a, FoValue b, int sign)
    {
        if (a.Kind == FoValueKind.Number && b.Kind == FoValueKind.Number)
        {
            return Held(a with { Number = a.Number + (sign * b.Number) });
        }

        if (a.IsNumeric && b.IsNumeric)
        {
            // A bare 0 stands for a length (XSL 1.1, 5.9.11, where a unitless zero is accepted as a length).
            return Held(new FoValue(FoValueKind.Length, a.Number + (sign * b.Number), a.Percent + (sign * b.Percent), a.Proportional + (sign * b.Proportional)));
        }

        return a;
    }

    private static FoValue? Multiply(FoValue a, FoValue b)
    {
        if (a.Kind == FoValueKind.Number)
        {
            (a, b) = (b, a);
        }

        if (b.Kind != FoValueKind.Number || !a.IsNumeric)
        {
            return a;
        }

        return Held(a with { Number = a.Number * b.Number, Percent = a.Percent * b.Number, Proportional = a.Proportional * b.Number });
    }

    private static FoValue? Divide(FoValue a, FoValue b)
    {
        if (!a.IsNumeric || !b.IsNumeric || b.Number == 0)
        {
            return a;
        }

        if (b.Kind == FoValueKind.Number)
        {
            return Held(a with { Number = a.Number / b.Number, Percent = a.Percent / b.Number, Proportional = a.Proportional / b.Number });
        }

        // A length divided by a length is a number.
        return a.Kind == FoValueKind.Length ? Held(new FoValue(FoValueKind.Number, a.Number / b.Number)) : a;
    }

    private static FoValue? Modulo(FoValue a, FoValue b)
    {
        return a.IsNumeric && b.IsNumeric && b.Number != 0 ? a with { Number = a.Number % b.Number } : a;
    }

    private static FoValue Negate(FoValue value)
    {
        return value.IsNumeric ? value with { Number = -value.Number, Percent = -value.Percent, Proportional = -value.Proportional } : value;
    }
}

/// <summary>Colour names and hexadecimal colours.</summary>
internal static class FoColors
{
    /// <summary>A <c>#rgb</c> or <c>#rrggbb</c> colour (with an alpha digit or two, as CSS allows), or null.</summary>
    public static Rgba8? FromHex(ReadOnlySpan<char> hex)
    {
        static int Digit(char c) => char.IsAsciiDigit(c) ? c - '0' : (char.ToLowerInvariant(c) - 'a') + 10;
        switch (hex.Length)
        {
            case 3 or 4:
                return new Rgba8((byte)(Digit(hex[0]) * 17), (byte)(Digit(hex[1]) * 17), (byte)(Digit(hex[2]) * 17), hex.Length == 4 ? (byte)(Digit(hex[3]) * 17) : (byte)255);
            case 6 or 8:
                return new Rgba8(
                    (byte)((Digit(hex[0]) * 16) + Digit(hex[1])),
                    (byte)((Digit(hex[2]) * 16) + Digit(hex[3])),
                    (byte)((Digit(hex[4]) * 16) + Digit(hex[5])),
                    hex.Length == 8 ? (byte)((Digit(hex[6]) * 16) + Digit(hex[7])) : (byte)255);
            default:
                return null;
        }
    }

    /// <summary>
    /// A named colour: the sixteen XSL names (XSL 1.1, 5.11) and the other CSS colour names, as formatters accept them; null
    /// for another name. <c>transparent</c> is a colour with no alpha.
    /// </summary>
    public static Rgba8? Named(string name)
    {
        return Names.TryGetValue(name, out uint rgb)
            ? rgb == 0xFFFFFFFF ? new Rgba8(0, 0, 0, 0) : new Rgba8((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255)
            : null;
    }

    private static readonly Dictionary<string, uint> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["transparent"] = 0xFFFFFFFF,
        ["black"] = 0x000000,
        ["silver"] = 0xC0C0C0,
        ["gray"] = 0x808080,
        ["grey"] = 0x808080,
        ["white"] = 0xFFFFFF,
        ["maroon"] = 0x800000,
        ["red"] = 0xFF0000,
        ["purple"] = 0x800080,
        ["fuchsia"] = 0xFF00FF,
        ["green"] = 0x008000,
        ["lime"] = 0x00FF00,
        ["olive"] = 0x808000,
        ["yellow"] = 0xFFFF00,
        ["navy"] = 0x000080,
        ["blue"] = 0x0000FF,
        ["teal"] = 0x008080,
        ["aqua"] = 0x00FFFF,
        ["orange"] = 0xFFA500,
        ["aliceblue"] = 0xF0F8FF,
        ["antiquewhite"] = 0xFAEBD7,
        ["aquamarine"] = 0x7FFFD4,
        ["azure"] = 0xF0FFFF,
        ["beige"] = 0xF5F5DC,
        ["bisque"] = 0xFFE4C4,
        ["blanchedalmond"] = 0xFFEBCD,
        ["blueviolet"] = 0x8A2BE2,
        ["brown"] = 0xA52A2A,
        ["burlywood"] = 0xDEB887,
        ["cadetblue"] = 0x5F9EA0,
        ["chartreuse"] = 0x7FFF00,
        ["chocolate"] = 0xD2691E,
        ["coral"] = 0xFF7F50,
        ["cornflowerblue"] = 0x6495ED,
        ["cornsilk"] = 0xFFF8DC,
        ["crimson"] = 0xDC143C,
        ["cyan"] = 0x00FFFF,
        ["darkblue"] = 0x00008B,
        ["darkcyan"] = 0x008B8B,
        ["darkgoldenrod"] = 0xB8860B,
        ["darkgray"] = 0xA9A9A9,
        ["darkgreen"] = 0x006400,
        ["darkgrey"] = 0xA9A9A9,
        ["darkkhaki"] = 0xBDB76B,
        ["darkmagenta"] = 0x8B008B,
        ["darkolivegreen"] = 0x556B2F,
        ["darkorange"] = 0xFF8C00,
        ["darkorchid"] = 0x9932CC,
        ["darkred"] = 0x8B0000,
        ["darksalmon"] = 0xE9967A,
        ["darkseagreen"] = 0x8FBC8F,
        ["darkslateblue"] = 0x483D8B,
        ["darkslategray"] = 0x2F4F4F,
        ["darkslategrey"] = 0x2F4F4F,
        ["darkturquoise"] = 0x00CED1,
        ["darkviolet"] = 0x9400D3,
        ["deeppink"] = 0xFF1493,
        ["deepskyblue"] = 0x00BFFF,
        ["dimgray"] = 0x696969,
        ["dimgrey"] = 0x696969,
        ["dodgerblue"] = 0x1E90FF,
        ["firebrick"] = 0xB22222,
        ["floralwhite"] = 0xFFFAF0,
        ["forestgreen"] = 0x228B22,
        ["gainsboro"] = 0xDCDCDC,
        ["ghostwhite"] = 0xF8F8FF,
        ["gold"] = 0xFFD700,
        ["goldenrod"] = 0xDAA520,
        ["greenyellow"] = 0xADFF2F,
        ["honeydew"] = 0xF0FFF0,
        ["hotpink"] = 0xFF69B4,
        ["indianred"] = 0xCD5C5C,
        ["indigo"] = 0x4B0082,
        ["ivory"] = 0xFFFFF0,
        ["khaki"] = 0xF0E68C,
        ["lavender"] = 0xE6E6FA,
        ["lavenderblush"] = 0xFFF0F5,
        ["lawngreen"] = 0x7CFC00,
        ["lemonchiffon"] = 0xFFFACD,
        ["lightblue"] = 0xADD8E6,
        ["lightcoral"] = 0xF08080,
        ["lightcyan"] = 0xE0FFFF,
        ["lightgoldenrodyellow"] = 0xFAFAD2,
        ["lightgray"] = 0xD3D3D3,
        ["lightgreen"] = 0x90EE90,
        ["lightgrey"] = 0xD3D3D3,
        ["lightpink"] = 0xFFB6C1,
        ["lightsalmon"] = 0xFFA07A,
        ["lightseagreen"] = 0x20B2AA,
        ["lightskyblue"] = 0x87CEFA,
        ["lightslategray"] = 0x778899,
        ["lightslategrey"] = 0x778899,
        ["lightsteelblue"] = 0xB0C4DE,
        ["lightyellow"] = 0xFFFFE0,
        ["limegreen"] = 0x32CD32,
        ["linen"] = 0xFAF0E6,
        ["magenta"] = 0xFF00FF,
        ["mediumaquamarine"] = 0x66CDAA,
        ["mediumblue"] = 0x0000CD,
        ["mediumorchid"] = 0xBA55D3,
        ["mediumpurple"] = 0x9370DB,
        ["mediumseagreen"] = 0x3CB371,
        ["mediumslateblue"] = 0x7B68EE,
        ["mediumspringgreen"] = 0x00FA9A,
        ["mediumturquoise"] = 0x48D1CC,
        ["mediumvioletred"] = 0xC71585,
        ["midnightblue"] = 0x191970,
        ["mintcream"] = 0xF5FFFA,
        ["mistyrose"] = 0xFFE4E1,
        ["moccasin"] = 0xFFE4B5,
        ["navajowhite"] = 0xFFDEAD,
        ["oldlace"] = 0xFDF5E6,
        ["olivedrab"] = 0x6B8E23,
        ["orangered"] = 0xFF4500,
        ["orchid"] = 0xDA70D6,
        ["palegoldenrod"] = 0xEEE8AA,
        ["palegreen"] = 0x98FB98,
        ["paleturquoise"] = 0xAFEEEE,
        ["palevioletred"] = 0xDB7093,
        ["papayawhip"] = 0xFFEFD5,
        ["peachpuff"] = 0xFFDAB9,
        ["peru"] = 0xCD853F,
        ["pink"] = 0xFFC0CB,
        ["plum"] = 0xDDA0DD,
        ["powderblue"] = 0xB0E0E6,
        ["rebeccapurple"] = 0x663399,
        ["rosybrown"] = 0xBC8F8F,
        ["royalblue"] = 0x4169E1,
        ["saddlebrown"] = 0x8B4513,
        ["salmon"] = 0xFA8072,
        ["sandybrown"] = 0xF4A460,
        ["seagreen"] = 0x2E8B57,
        ["seashell"] = 0xFFF5EE,
        ["sienna"] = 0xA0522D,
        ["skyblue"] = 0x87CEEB,
        ["slateblue"] = 0x6A5ACD,
        ["slategray"] = 0x708090,
        ["slategrey"] = 0x708090,
        ["snow"] = 0xFFFAFA,
        ["springgreen"] = 0x00FF7F,
        ["steelblue"] = 0x4682B4,
        ["tan"] = 0xD2B48C,
        ["thistle"] = 0xD8BFD8,
        ["tomato"] = 0xFF6347,
        ["turquoise"] = 0x40E0D0,
        ["violet"] = 0xEE82EE,
        ["wheat"] = 0xF5DEB3,
        ["whitesmoke"] = 0xF5F5F5,
        ["yellowgreen"] = 0x9ACD32,
    };
}
