namespace Egap.Pdf.Layers;

/// <summary>
/// Whether content marked with a group or a membership dictionary shows (8.11.2), given each group's state. A visibility
/// expression is evaluated once per array, so an array that names itself, or that many others share, costs no more than its
/// size; what cannot be read shows, as viewers do.
/// </summary>
internal static class OptionalContentExpression
{
    private const int MaxDepth = 32;

    /// <summary>Whether <paramref name="oc"/> shows with the groups in the states <paramref name="on"/> gives.</summary>
    public static bool IsVisible(PdfDictionary oc, Func<PdfDictionary, bool> on)
    {
        if (oc.GetName("Type")?.Value != "OCMD")
        {
            return on(oc);
        }

        if (oc.Get("VE") is PdfArray expression)
        {
            return Expression(expression, on, new Dictionary<PdfArray, bool>(ReferenceEqualityComparer.Instance), 0);
        }

        PdfDictionary[] members = Members(oc);
        if (members.Length == 0)
        {
            return true;
        }

        return oc.GetName("P")?.Value switch
        {
            "AllOn" => members.All(on),
            "AnyOff" => members.Any(m => !on(m)),
            "AllOff" => members.All(m => !on(m)),
            _ => members.Any(on),
        };
    }

    /// <summary>The groups a membership dictionary lists in <c>/OCGs</c>.</summary>
    public static PdfDictionary[] Members(PdfDictionary ocmd)
    {
        return ocmd.Get("OCGs") switch
        {
            PdfDictionary single => [single],
            PdfArray array => [.. Enumerable.Range(0, array.Count).Select(array.Get).OfType<PdfDictionary>()],
            _ => [],
        };
    }

    /// <summary><c>[/And …]</c>, <c>[/Or …]</c> or <c>[/Not x]</c>; an array still being evaluated counts as shown.</summary>
    private static bool Expression(PdfArray expression, Func<PdfDictionary, bool> on, Dictionary<PdfArray, bool> results, int depth)
    {
        if (depth > MaxDepth || expression.Count < 2 || expression.GetName(0)?.Value is not ("And" or "Or" or "Not") || expression.GetName(0)?.Value is not string op)
        {
            return true;
        }

        if (results.TryGetValue(expression, out bool known))
        {
            return known;
        }

        results[expression] = true;
        bool result = op != "Or";
        for (int i = 1; i < expression.Count; i++)
        {
            bool operand = expression.Get(i) switch
            {
                PdfArray nested => Expression(nested, on, results, depth + 1),
                PdfDictionary group => on(group),
                _ => true,
            };
            if (op == "Not")
            {
                result = !operand;
                break;
            }

            if (operand != (op == "And"))
            {
                result = operand;
                break;
            }
        }

        results[expression] = result;
        return result;
    }

    /// <summary>Whether the membership dictionary names the group, in <c>/OCGs</c> or anywhere in its expression.</summary>
    public static bool Names(PdfDictionary ocmd, PdfDictionary group)
    {
        if (Members(ocmd).Any(m => ReferenceEquals(m, group)))
        {
            return true;
        }

        HashSet<PdfArray> seen = new(ReferenceEqualityComparer.Instance);
        Stack<PdfArray> pending = new();
        if (ocmd.Get("VE") is PdfArray expression)
        {
            pending.Push(expression);
        }

        while (pending.TryPop(out PdfArray? next))
        {
            if (!seen.Add(next))
            {
                continue;
            }

            for (int i = 0; i < next.Count; i++)
            {
                PdfObject item = next.Get(i);
                if (ReferenceEquals(item, group))
                {
                    return true;
                }

                if (item is PdfArray nested)
                {
                    pending.Push(nested);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Rewrites a membership dictionary that names a group so that it no longer does, showing what it showed with the group
    /// off. Returns false when that is never anything, whatever the other groups' states: its content then never shows and
    /// the dictionary is left as it is.
    /// </summary>
    public static bool Drop(PdfDictionary ocmd, PdfDictionary group, bool apply, Rewritten? rewritten = null)
    {
        if (ocmd.Get("VE") is PdfArray expression)
        {
            // An expression held by reference and rewritten for another dictionary is that rewrite for this one too.
            bool indirect = ocmd["VE"] is PdfReference;
            if (apply && indirect && rewritten is not null && rewritten.Expressions.TryGetValue(expression, out PdfReference? done))
            {
                ocmd["VE"] = done;
                RemoveMember(ocmd, group);
                return true;
            }

            // Settled first without building anything, which is all that is asked for when nothing is applied.
            if (Settle(expression, group, rewritten?.Settled ?? new Dictionary<PdfArray, bool?>(ReferenceEqualityComparer.Instance), 0) is false)
            {
                return false;
            }

            if (apply)
            {
                // Arrays the expression reaches by reference stay indirect objects, so one used many times is written once.
                PdfObjectTable? objects = PdfObjectTable.OwnerOf(ocmd)?.Reference.Resolver as PdfObjectTable;
                object simplified = Simplify(expression, group, objects, rewritten?.Simplified ?? new Dictionary<PdfArray, object>(ReferenceEqualityComparer.Instance), 0);
                if (ReferenceEquals(simplified, Unchanged))
                {
                    RemoveMember(ocmd, group);
                }
                else if (simplified is PdfObject other)
                {
                    PdfArray value = other is PdfArray rest && rest.GetName(0) is not null ? rest : new PdfArray([PdfName.Get("And"), other]);
                    if (indirect && rewritten is not null && objects is not null)
                    {
                        PdfReference shared = objects.Add(value);
                        rewritten.Expressions[expression] = shared;
                        ocmd["VE"] = shared;
                    }
                    else
                    {
                        ocmd["VE"] = value;
                    }

                    RemoveMember(ocmd, group);
                }
                else
                {
                    Always(ocmd);
                }
            }

            return true;
        }

        PdfDictionary[] members = Members(ocmd);
        bool others = members.Any(m => !ReferenceEquals(m, group));
        switch (ocmd.GetName("P")?.Value)
        {
            case "AllOn":
                return false;
            case "AnyOff":
                if (apply)
                {
                    Always(ocmd);
                }

                return true;
            case "AllOff":
                if (apply)
                {
                    RemoveMember(ocmd, group);
                }

                return true;
            default:
                if (others && apply)
                {
                    RemoveMember(ocmd, group);
                }

                return others;
        }
    }

    /// <summary>What one pass dropping a group has worked out of the expressions, which many dictionaries may share.</summary>
    internal sealed class Rewritten
    {
        public Dictionary<PdfArray, bool?> Settled { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<PdfArray, object> Simplified { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>By a rewritten expression that dictionaries held by reference: the object that now holds it.</summary>
        public Dictionary<PdfArray, PdfReference> Expressions { get; } = new(ReferenceEqualityComparer.Instance);
    }

    private static void Always(PdfDictionary ocmd)
    {
        ocmd.Remove("VE");
        ocmd.Remove("OCGs");
        ocmd.Remove("P");
    }

    private static void RemoveMember(PdfDictionary ocmd, PdfDictionary group)
    {
        PdfArray rest = [];
        if (ocmd.Get("OCGs") is PdfArray list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (!ReferenceEquals(list.Get(i), group))
                {
                    rest.Add(list[i] is PdfReference reference ? reference : list.Get(i) is PdfDictionary direct ? direct.Clone() : list.Get(i));
                }
            }
        }

        if (rest.Count > 0)
        {
            ocmd["OCGs"] = rest;
        }
        else
        {
            ocmd.Remove("OCGs");
        }
    }

    /// <summary>Whether the expression is true or false with the group off, whatever the others' states; null when not.</summary>
    private static bool? Settle(PdfArray expression, PdfDictionary group, Dictionary<PdfArray, bool?> results, int depth)
    {
        if (depth > MaxDepth || expression.Count < 2 || expression.GetName(0)?.Value is not ("And" or "Or" or "Not") || expression.GetName(0)?.Value is not string op)
        {
            return true;
        }

        if (results.TryGetValue(expression, out bool? known))
        {
            return known;
        }

        results[expression] = true;
        bool open = false;
        bool? result = null;
        for (int i = 1; i < expression.Count && result is null; i++)
        {
            bool? operand = expression.Get(i) switch
            {
                PdfArray nested => Settle(nested, group, results, depth + 1),
                PdfDictionary g when ReferenceEquals(g, group) => false,
                PdfDictionary => null,
                _ => true,
            };
            if (op == "Not")
            {
                open = operand is null;
                result = !operand;
                break;
            }

            if (operand is bool settled)
            {
                result = settled == (op == "And") ? null : settled;
            }
            else
            {
                open = true;
            }
        }

        result ??= open ? null : op == "And";
        results[expression] = result;
        return result;
    }

    /// <summary>What <see cref="Simplify"/> returns for an expression the group is not part of.</summary>
    private static readonly object Unchanged = new();

    /// <summary>
    /// The expression with the group off: true or false when that settles it, <see cref="Unchanged"/>, else an operand (a
    /// reference or a new array). Each array is simplified once, as in evaluation, and one reached by reference becomes an
    /// indirect object of its own.
    /// </summary>
    private static object Simplify(PdfArray expression, PdfDictionary group, PdfObjectTable? objects, Dictionary<PdfArray, object> results, int depth)
    {
        if (depth > MaxDepth || expression.Count < 2 || expression.GetName(0)?.Value is not ("And" or "Or" or "Not") || expression.GetName(0)?.Value is not string op)
        {
            return true;
        }

        if (results.TryGetValue(expression, out object? known))
        {
            return known is PdfArray direct ? direct.Clone() : known;
        }

        results[expression] = true;
        List<PdfObject> kept = [];
        object? result = null;
        bool changed = false;
        for (int i = 1; i < expression.Count && result is null; i++)
        {
            object operand;
            switch (expression.Get(i))
            {
                case PdfArray nested:
                    operand = Simplify(nested, group, objects, results, depth + 1);
                    if (ReferenceEquals(operand, Unchanged))
                    {
                        operand = expression[i] is PdfReference same ? same : nested.Clone();
                    }
                    else
                    {
                        changed = true;
                        if (expression[i] is PdfReference && operand is PdfArray or PdfDictionary && objects is not null)
                        {
                            results[nested] = operand = objects.Add((PdfObject)operand);
                        }
                    }

                    break;
                case PdfDictionary g when ReferenceEquals(g, group):
                    operand = false;
                    changed = true;
                    break;
                case PdfDictionary g:
                    operand = expression[i] is PdfReference reference ? reference : g.Clone();
                    break;
                default:
                    operand = true;
                    changed = true;
                    break;
            }

            if (op == "Not")
            {
                result = operand is bool value ? !value : changed ? new PdfArray([PdfName.Get("Not"), (PdfObject)operand]) : Unchanged;
                break;
            }

            if (operand is bool settled)
            {
                // True drops out of And and settles Or; false the other way round.
                result = settled == (op == "And") ? null : settled;
            }
            else
            {
                kept.Add((PdfObject)operand);
            }
        }

        result ??= !changed ? Unchanged : kept.Count switch
        {
            0 => op == "And",
            1 => kept[0],
            _ => new PdfArray([PdfName.Get(op), .. kept]),
        };
        results[expression] = result;
        return result;
    }
}
