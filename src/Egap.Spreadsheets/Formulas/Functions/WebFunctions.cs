using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Egap.Spreadsheets.Formulas;

/// <summary>
/// ENCODEURL and FILTERXML, Excel's web functions that need no network, and the other functions that came to Excel after
/// stage D: BAHTTEXT, PERCENTOF and ECMA.CEILING. Microsoft's function reference is the source for each.
/// </summary>
internal static partial class FormulaFunctions
{
    private static IEnumerable<FormulaFunction> WebFunctions() =>
    [
        Text1("ENCODEURL", (s, c) => EvalValue.FromText(EncodeUrl(s))),
        new("FILTERXML", 2, 2, Kinds.Value, FilterXml),
        new("BAHTTEXT", 1, 1, Kinds.Value, BahtText),
        new("PERCENTOF", 2, 2, Kinds.Any, PercentOf),
        new("ECMA.CEILING", 2, 2, Kinds.Value, (a, c) => Binary(a, c, Ceiling)),
    ];

    /// <summary>ENCODEURL: the UTF-8 bytes of the text, each as %XX except letters, digits, '-', '_' and '.'.</summary>
    private static string EncodeUrl(string text)
    {
        StringBuilder result = new(text.Length);
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            if (char.IsAsciiLetterOrDigit((char)b) || b is (byte)'-' or (byte)'_' or (byte)'.')
            {
                result.Append((char)b);
            }
            else
            {
                result.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return result.ToString();
    }

    /// <summary>
    /// FILTERXML: the nodes an XPath finds in XML, one per row. An element gives its own text (not its children's), an
    /// attribute its value, read as a number, TRUE or FALSE where it reads as one; empty text, another kind of node, an
    /// XPath that finds no nodes, a DTD, or XML that is not well formed give #VALUE!. Names without a prefix match elements
    /// whatever their default namespace, as in Excel; a prefix is the one the XML declares.
    /// </summary>
    private static EvalValue FilterXml(EvalValue[] arguments, EvalContext context)
    {
        if (arguments[0].IsError)
        {
            return arguments[0];
        }

        if (arguments[1].IsError)
        {
            return arguments[1];
        }

        if (arguments[0].Kind != EvalKind.Text || arguments[1].Kind != EvalKind.Text)
        {
            return Error(CellError.Value);
        }

        XDocument document;
        try
        {
            XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1 << 20 };
            using StringReader text = new(arguments[0].Text);
            using XmlReader reader = XmlReader.Create(text, settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return Error(CellError.Value);
        }

        XmlNamespaceManager namespaces = new(new NameTable());
        foreach (XElement element in document.Descendants().ToList())
        {
            foreach (XAttribute declaration in element.Attributes().Where(a => a.IsNamespaceDeclaration).ToList())
            {
                if (declaration.Name.Namespace == XNamespace.Xmlns)
                {
                    namespaces.AddNamespace(declaration.Name.LocalName, declaration.Value);
                }
                else
                {
                    declaration.Remove();
                }
            }
        }

        foreach (XElement element in document.Descendants().ToList())
        {
            if (element.Name.Namespace != XNamespace.None && namespaces.LookupPrefix(element.Name.NamespaceName) is null or "")
            {
                element.Name = element.Name.LocalName;
            }
        }

        List<EvalValue> values = [];
        try
        {
            // An expression may visit the document over and over, so the steps it takes through it are counted.
            if (new CountingNavigator(document.CreateNavigator(), new XPathWork()).Evaluate(arguments[1].Text, namespaces) is not XPathNodeIterator nodes)
            {
                return Error(CellError.Value);
            }

            foreach (XPathNavigator found in nodes)
            {
                string? text = found.UnderlyingObject switch
                {
                    XElement element => string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)),
                    XAttribute attribute => attribute.Value,
                    _ => null,
                };
                values.Add(text is null || text.Length == 0 ? Error(CellError.Value) : TypedValue(text, context));
                if (values.Count > EvalContext.MaxArrayCells)
                {
                    return Error(CellError.Number);
                }
            }
        }
        catch (Exception e) when (e is XPathException or ArgumentException or NotSupportedException or InvalidOperationException or OperationCanceledException)
        {
            // Not an expression, one the navigator can't run (id), or one that takes more steps than it may.
            return Error(CellError.Value);
        }

        return values.Count switch
        {
            0 => Error(CellError.Value),
            1 => values[0],
            _ => Result(values.Count, 1, [.. values]),
        };
    }

    /// <summary>Text as Excel reads it typed into a cell: a number, a date, TRUE or FALSE where it reads as one, otherwise the text.</summary>
    private static EvalValue TypedValue(string text, EvalContext context)
    {
        string trimmed = text.Trim();
        if (trimmed.Equals("TRUE", StringComparison.OrdinalIgnoreCase))
        {
            return EvalValue.True;
        }

        if (trimmed.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
        {
            return EvalValue.False;
        }

        return ExcelValues.TryParse(trimmed, context, out double number) ? Number(number) : EvalValue.FromText(text);
    }

    /// <summary>PERCENTOF: the sum of a subset over the sum of all, as SUM adds each; an error in the values gives #NUM!.</summary>
    private static EvalValue PercentOf(EvalValue[] arguments, EvalContext context)
    {
        if (!PercentSum(arguments[0], context, out double part, out EvalValue error) || !PercentSum(arguments[1], context, out double whole, out error))
        {
            return error;
        }

        return whole == 0 ? Error(CellError.DivisionByZero) : Number(part / whole);
    }

    private static bool PercentSum(in EvalValue argument, EvalContext context, out double total, out EvalValue error)
    {
        total = 0;
        error = default;
        foreach ((EvalValue value, bool direct) in Scalars(argument))
        {
            switch (value.Kind)
            {
                case EvalKind.Error:
                    error = Error(CellError.Number);
                    return false;
                case EvalKind.Number:
                case EvalKind.Boolean when direct:
                    total += value.Number;
                    break;
                case EvalKind.Text when direct:
                    if (!Num(value, context, out double number, out error))
                    {
                        return false;
                    }

                    total += number;
                    break;
            }
        }

        return true;
    }

    private static readonly string[] ThaiDigits = ["ศูนย์", "หนึ่ง", "สอง", "สาม", "สี่", "ห้า", "หก", "เจ็ด", "แปด", "เก้า"];
    private static readonly string[] ThaiPlaces = ["", "สิบ", "ร้อย", "พัน", "หมื่น", "แสน"];

    /// <summary>
    /// BAHTTEXT: a number as Thai text in baht and satang, rounded to the satang from its 15 significant digits: "ลบ" before
    /// a negative amount, "ถ้วน" when there are no satang.
    /// </summary>
    private static EvalValue BahtText(EvalValue[] arguments, EvalContext context)
    {
        if (!Num(arguments[0], context, out double x, out EvalValue error))
        {
            return error;
        }

        // The amount in satang, from the number's 15 significant digits, half a satang up.
        string scientific = Math.Abs(x).ToString("E14", CultureInfo.InvariantCulture);
        BigInteger digits = BigInteger.Parse(scientific[..1] + scientific[2..16], CultureInfo.InvariantCulture);
        int exponent = int.Parse(scientific[17..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) - 12;
        BigInteger satang;
        if (exponent >= 0)
        {
            satang = digits * BigInteger.Pow(10, exponent);
        }
        else if (exponent < -16)
        {
            satang = 0;
        }
        else
        {
            BigInteger scale = BigInteger.Pow(10, -exponent);
            satang = BigInteger.DivRem(digits, scale, out BigInteger rest);
            if (rest * 2 >= scale)
            {
                satang++;
            }
        }

        BigInteger baht = BigInteger.DivRem(satang, 100, out BigInteger cents);
        StringBuilder text = new();
        if (x < 0 && satang > 0)
        {
            text.Append("ลบ");
        }

        if (baht > 0)
        {
            ThaiNumber(baht, text);
            text.Append("บาท");
        }

        if (cents == 0)
        {
            text.Append(baht == 0 ? "ศูนย์บาทถ้วน" : "ถ้วน");
        }
        else
        {
            ThaiGroup((int)cents, higher: false, text);
            text.Append("สตางค์");
        }

        return EvalValue.FromText(text.ToString());
    }

    /// <summary>A whole number in Thai: groups of six digits joined by "ล้าน" (a million).</summary>
    private static void ThaiNumber(BigInteger number, StringBuilder text)
    {
        BigInteger million = 1_000_000;
        BigInteger high = BigInteger.DivRem(number, million, out BigInteger low);
        if (high > 0)
        {
            ThaiNumber(high, text);
            text.Append("ล้าน");
        }

        ThaiGroup((int)low, higher: high > 0, text);
    }

    /// <summary>
    /// Up to six digits in Thai: ten is "สิบ", twenty "ยี่สิบ", and a one in the units after anything higher is "เอ็ด".
    /// </summary>
    private static void ThaiGroup(int group, bool higher, StringBuilder text)
    {
        for (int place = 5; place >= 2; place--)
        {
            int digit = group / (int)Math.Pow(10, place) % 10;
            if (digit > 0)
            {
                text.Append(ThaiDigits[digit]).Append(ThaiPlaces[place]);
            }
        }

        int tens = group / 10 % 10, units = group % 10;
        text.Append(tens switch
        {
            0 => "",
            1 => "สิบ",
            2 => "ยี่สิบ",
            _ => ThaiDigits[tens] + "สิบ",
        });
        if (units == 1)
        {
            text.Append(group >= 10 || higher ? "เอ็ด" : "หนึ่ง");
        }
        else if (units > 0)
        {
            text.Append(ThaiDigits[units]);
        }
    }
    /// <summary>The steps one FILTERXML expression has taken through its document.</summary>
    private sealed class XPathWork
    {
        private const long MaxSteps = 50_000_000;

        private long steps;
        private Dictionary<XNode, int>? places;
        private Dictionary<XElement, long>? heights;

        public void Take(long count)
        {
            if ((steps += count) > MaxSteps)
            {
                throw new OperationCanceledException();
            }
        }

        /// <summary>
        /// Takes the steps up through an element's ancestors and their attributes, as LINQ to XML goes to find a namespace
        /// or the prefix of one.
        /// </summary>
        public void TakeAncestors(object? node)
        {
            XElement? element = node switch
            {
                XElement itself => itself,
                XObject child => child.Parent,
                _ => null,
            };
            heights ??= [];
            long above = 0;
            Stack<XElement>? unknown = null;
            for (; element is not null && !heights.TryGetValue(element, out above); element = element.Parent)
            {
                (unknown ??= []).Push(element);
            }

            while (unknown is { Count: > 0 })
            {
                XElement next = unknown.Pop();
                above += 1 + next.Attributes().Count();
                heights[next] = above;
                Take(1);
            }

            Take(1 + above);
        }

        /// <summary>Takes the steps to a node from its first sibling, as LINQ to XML goes to find the one before it.</summary>
        public void TakeSiblings(object? node)
        {
            if (node is not XNode { Parent: { } parent } child)
            {
                Take(1);
                return;
            }

            places ??= [];
            if (!places.TryGetValue(child, out int place))
            {
                int i = 0;
                foreach (XNode sibling in parent.Nodes())
                {
                    places[sibling] = i++;
                }

                place = places.GetValueOrDefault(child);
            }

            Take(1 + place);
        }
    }

    /// <summary>A navigator that counts the steps an expression takes and stops it when they are too many.</summary>
    private sealed class CountingNavigator(XPathNavigator inner, XPathWork work) : XPathNavigator
    {
        private readonly XPathNavigator inner = inner;

        public override XmlNameTable NameTable => inner.NameTable;

        public override string BaseURI => inner.BaseURI;

        public override XPathNodeType NodeType => inner.NodeType;

        public override string LocalName => inner.LocalName;

        public override string Name
        {
            get
            {
                TakeNamespaceLookup();
                return inner.Name;
            }
        }

        public override string NamespaceURI => inner.NamespaceURI;

        public override string Prefix
        {
            get
            {
                TakeNamespaceLookup();
                return inner.Prefix;
            }
        }

        public override bool IsEmptyElement => inner.IsEmptyElement;

        public override object? UnderlyingObject => inner.UnderlyingObject;

        public override string Value
        {
            get
            {
                // An element's value is all the text under it, however many nodes that is.
                if (inner.UnderlyingObject is not XContainer container)
                {
                    string value = inner.Value;
                    work.Take(1 + (value.Length / 64));
                    return value;
                }

                // One text node is the value as it stands.
                if (container is XElement { FirstNode: XText only } element && only == element.LastNode)
                {
                    work.Take(1 + (only.Value.Length / 64));
                    return only.Value;
                }

                StringBuilder text = new();
                foreach (XNode node in container.DescendantNodes())
                {
                    work.Take(1);
                    if (node is XText part)
                    {
                        work.Take(part.Value.Length / 64);
                        text.Append(part.Value);
                    }
                }

                return text.ToString();
            }
        }

        public override XPathNavigator Clone()
        {
            work.Take(1);
            return new CountingNavigator(inner.Clone(), work);
        }

        public override bool IsSamePosition(XPathNavigator other) => other is CountingNavigator counting && inner.IsSamePosition(counting.inner);

        public override bool MoveTo(XPathNavigator other)
        {
            work.Take(1);
            return other is CountingNavigator counting && inner.MoveTo(counting.inner);
        }

        public override bool MoveToFirstAttribute() => Step(inner.MoveToFirstAttribute());

        public override bool MoveToNextAttribute() => Step(inner.MoveToNextAttribute());

        public override bool MoveToFirstNamespace(XPathNamespaceScope namespaceScope)
        {
            work.TakeAncestors(inner.UnderlyingObject);
            return inner.MoveToFirstNamespace(namespaceScope);
        }

        public override bool MoveToNextNamespace(XPathNamespaceScope namespaceScope)
        {
            work.TakeAncestors(inner.UnderlyingObject);
            return inner.MoveToNextNamespace(namespaceScope);
        }

        public override bool MoveToParent() => Step(inner.MoveToParent());

        public override bool MoveToFirstChild() => Step(inner.MoveToFirstChild());

        public override bool MoveToNext() => Step(inner.MoveToNext());

        public override bool MoveToPrevious()
        {
            work.TakeSiblings(inner.UnderlyingObject);
            return inner.MoveToPrevious();
        }

        public override bool MoveToId(string id) => inner.MoveToId(id);

        // ComparePosition is left to the base class, which climbs and walks through the moves above, so each is counted.

        /// <summary>A name with a namespace has a prefix, which is looked for up the document.</summary>
        private void TakeNamespaceLookup()
        {
            if (inner.NamespaceURI.Length > 0)
            {
                work.TakeAncestors(inner.UnderlyingObject);
            }
        }

        private bool Step(bool moved)
        {
            work.Take(1);
            return moved;
        }
    }
}
