namespace Egap.Pdf;

/// <summary>
/// An optional content group (8.11.2), a layer: a thin view over its dictionary. Its visibility and lock are read from and
/// written to the document's default configuration (<c>/OCProperties /D</c>). Two views are equal when they wrap the same
/// dictionary.
/// </summary>
public sealed class PdfLayer : IEquatable<PdfLayer>
{
    private readonly PdfDocument document;

    internal PdfLayer(PdfDocument document, PdfDictionary dictionary, PdfReference reference)
    {
        this.document = document;
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>The group's dictionary.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The reference to the group, which content and configurations use to name it.</summary>
    public PdfReference Reference { get; }

    /// <summary>The name shown in a viewer's layer panel (<c>/Name</c>).</summary>
    public string Name
    {
        get => Dictionary.GetText("Name") ?? "";
        set => Dictionary["Name"] = PdfString.FromText(value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>The intents (<c>/Intent</c>): <c>View</c> when missing, as the spec says, or <c>Design</c> and others.</summary>
    public IReadOnlyList<string> Intents => Dictionary.Get("Intent") switch
    {
        PdfName name => [name.Value],
        PdfArray array => [.. Enumerable.Range(0, array.Count).Select(array.GetName).OfType<PdfName>().Select(n => n.Value)],
        _ => ["View"],
    };

    /// <summary>
    /// Whether the layer is shown when the document opens (8.11.4.3): listed in the default configuration's <c>/ON</c> or
    /// <c>/OFF</c>, else its <c>/BaseState</c> (on unless <c>/OFF</c>). Setting it moves the layer between the two lists.
    /// </summary>
    public bool IsVisible
    {
        get
        {
            PdfDictionary? config = DefaultConfiguration(create: false);
            if (Contains(config?.Get<PdfArray>("OFF")))
            {
                return false;
            }

            return Contains(config?.Get<PdfArray>("ON")) || config?.GetName("BaseState")?.Value != "OFF";
        }

        set
        {
            PdfDictionary config = DefaultConfiguration(create: true)!;
            RemoveFrom(config.Get<PdfArray>("ON"));
            RemoveFrom(config.Get<PdfArray>("OFF"));
            bool baseOn = config.GetName("BaseState")?.Value != "OFF";
            if (value != baseOn)
            {
                Array(config, value ? "ON" : "OFF").Add(Reference);
            }
        }
    }

    /// <summary>Whether a viewer lets the reader change the layer's visibility: locked when in <c>/Locked</c>.</summary>
    public bool IsLocked
    {
        get => Contains(DefaultConfiguration(create: false)?.Get<PdfArray>("Locked"));
        set
        {
            PdfDictionary config = DefaultConfiguration(create: true)!;
            RemoveFrom(config.Get<PdfArray>("Locked"));
            if (value)
            {
                Array(config, "Locked").Add(Reference);
            }
        }
    }

    /// <summary>
    /// Removes what the layer shows from every page and every form XObject the pages draw: content marked with the layer
    /// (<c>/OC … BDC</c> to <c>EMC</c>) and XObjects whose <c>/OC</c> names it, membership dictionaries that depend on it
    /// included (content shown with the layer on and hidden with it off), and annotations whose <c>/OC</c> does the same.
    /// Appearance streams, patterns and Type 3 glyphs are covered too, and what is no longer drawn leaves the resources. With the layer then hidden, the pages render as
    /// they did with it hidden before; content shown only while the layer is off (a membership dictionary with <c>/Not</c>)
    /// is kept. The layer itself stays; remove it with <see cref="PdfLayerCollection.Remove(PdfLayer, bool)"/>.
    /// </summary>
    /// <returns>How many marked sequences and XObject draws were removed.</returns>
    /// <remarks>
    /// Hidden content still sets the graphics state, so a sequence whose state changes outlive it keeps them: its painting
    /// is taken out instead, and its text gives way to displacements, so it cannot be extracted afterwards. Only page content
    /// streams that change are rewritten (Phase 3 design Q4).
    /// </remarks>
    public int RemoveContent()
    {
        return Layers.LayerContentRemover.Remove(document, Dictionary);
    }

    /// <summary>Whether both views wrap the same group dictionary.</summary>
    public bool Equals(PdfLayer? other)
    {
        return other is not null && ReferenceEquals(Dictionary, other.Dictionary);
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        return Equals(obj as PdfLayer);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Dictionary);
    }

    /// <summary>The name, for debugging.</summary>
    public override string ToString()
    {
        return Name;
    }

    /// <summary>Whether an array lists this group.</summary>
    internal bool Contains(PdfArray? array)
    {
        if (array is null)
        {
            return false;
        }

        for (int i = 0; i < array.Count; i++)
        {
            if (ReferenceEquals(array.Get(i), Dictionary))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Removes every mention of this group from an array, and from arrays nested in it (as in /Order).</summary>
    internal void RemoveFrom(PdfArray? array)
    {
        if (array is null)
        {
            return;
        }

        // Each array once, however often it is nested, itself included.
        HashSet<PdfArray> seen = new(ReferenceEqualityComparer.Instance) { array };
        Stack<(PdfArray Array, int Depth)> pending = new([(array, 0)]);
        while (pending.TryPop(out (PdfArray Array, int Depth) next))
        {
            for (int i = next.Array.Count - 1; i >= 0; i--)
            {
                PdfObject item = next.Array.Get(i);
                if (ReferenceEquals(item, Dictionary))
                {
                    next.Array.RemoveAt(i);
                }
                else if (item is PdfArray nested && next.Depth < 64 && seen.Add(nested))
                {
                    pending.Push((nested, next.Depth + 1));
                }
            }
        }
    }

    private PdfDictionary? DefaultConfiguration(bool create)
    {
        PdfDictionary? properties = document.Catalog.Get<PdfDictionary>("OCProperties");
        if (properties?.Get<PdfDictionary>("D") is PdfDictionary config)
        {
            return config;
        }

        if (!create || properties is null)
        {
            return null;
        }

        config = [];
        properties["D"] = config;
        return config;
    }

    private static PdfArray Array(PdfDictionary config, string key)
    {
        if (config.Get<PdfArray>(key) is PdfArray array)
        {
            return array;
        }

        array = [];
        config[key] = array;
        return array;
    }
}
