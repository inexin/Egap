using System.Runtime.CompilerServices;

using Egap.Pdf.Layers;

namespace Egap.Pdf.Rendering;

/// <summary>
/// Which optional content shows in a render (8.11, design Q13): the default configuration (or one chosen by name) with its
/// base state and ON and OFF lists, then its /AS usage rules for the render's event (View or Print) applied through each
/// group's /Usage, then the caller's overrides. Membership dictionaries combine groups by their policy or visibility
/// expression. Anything that cannot be read shows, as viewers do.
/// </summary>
internal sealed class OptionalContent
{
    private readonly ConditionalWeakTable<PdfDictionary, StrongBox<bool>> groups = [];
    private readonly ConditionalWeakTable<PdfDictionary, StrongBox<bool>> memberships = [];
    private readonly bool defaultOn = true;

    public OptionalContent(PdfDocument document, PdfRenderIntent intent, IReadOnlyDictionary<PdfLayer, bool>? overrides, string? configuration)
    {
        PdfDictionary? properties = document.Catalog.Get<PdfDictionary>("OCProperties");
        PdfDictionary? config = properties?.Get<PdfDictionary>("D");
        if (configuration is not null && properties?.Get<PdfArray>("Configs") is PdfArray configs)
        {
            config = configs.Select(c => c.Resolve()).OfType<PdfDictionary>().FirstOrDefault(c => c.GetText("Name") == configuration) ?? config;
        }

        if (config is null)
        {
            Apply(overrides);
            return;
        }

        // The base state, then ON and OFF (8.11.4.3).
        defaultOn = config.GetName("BaseState")?.Value != "OFF";
        if (config.GetName("BaseState")?.Value == "Unchanged" && properties?.Get<PdfDictionary>("D") is PdfDictionary standard && !ReferenceEquals(standard, config))
        {
            defaultOn = standard.GetName("BaseState")?.Value != "OFF";
            Set(standard.Get<PdfArray>("ON"), true);
            Set(standard.Get<PdfArray>("OFF"), false);
        }

        Set(config.Get<PdfArray>("ON"), true);
        Set(config.Get<PdfArray>("OFF"), false);

        // Usage rules for this event (8.11.4.4): each listed group takes the state its usage gives for the categories named.
        string happening = intent == PdfRenderIntent.Print ? "Print" : "View";
        foreach (PdfDictionary rule in (config.Get<PdfArray>("AS") ?? []).Select(r => r.Resolve()).OfType<PdfDictionary>())
        {
            if (rule.GetName("Event")?.Value != happening)
            {
                continue;
            }

            string[] categories = [.. Names(rule.Get("Category"))];
            foreach (PdfDictionary group in (rule.Get<PdfArray>("OCGs") ?? []).Select(g => g.Resolve()).OfType<PdfDictionary>())
            {
                PdfDictionary? usage = group.Get<PdfDictionary>("Usage");
                foreach (string category in categories)
                {
                    string? state = category switch
                    {
                        "View" => usage?.Get<PdfDictionary>("View")?.GetName("ViewState")?.Value,
                        "Print" => usage?.Get<PdfDictionary>("Print")?.GetName("PrintState")?.Value,
                        "Export" => usage?.Get<PdfDictionary>("Export")?.GetName("ExportState")?.Value,
                        _ => null,
                    };
                    if (state is "ON" or "OFF")
                    {
                        groups.AddOrUpdate(group, new StrongBox<bool>(state == "ON"));
                    }
                }
            }
        }

        Apply(overrides);
    }

    /// <summary>Whether content marked with this group or membership dictionary shows; true for anything else.</summary>
    public bool IsVisible(PdfDictionary? optionalContent)
    {
        if (optionalContent is null)
        {
            return true;
        }

        if (optionalContent.GetName("Type")?.Value != "OCMD")
        {
            return Group(optionalContent);
        }

        // Once for each dictionary: content may be marked with one many times over.
        if (!memberships.TryGetValue(optionalContent, out StrongBox<bool>? known))
        {
            known = new StrongBox<bool>(OptionalContentExpression.IsVisible(optionalContent, Group));
            memberships.AddOrUpdate(optionalContent, known);
        }

        return known.Value;
    }

    private bool Group(PdfDictionary group)
    {
        return groups.TryGetValue(group, out StrongBox<bool>? state) ? state.Value : defaultOn;
    }

    private void Set(PdfArray? list, bool on)
    {
        foreach (PdfDictionary group in (list ?? []).Select(g => g.Resolve()).OfType<PdfDictionary>())
        {
            groups.AddOrUpdate(group, new StrongBox<bool>(on));
        }
    }

    private void Apply(IReadOnlyDictionary<PdfLayer, bool>? overrides)
    {
        foreach ((PdfLayer layer, bool on) in overrides ?? new Dictionary<PdfLayer, bool>())
        {
            groups.AddOrUpdate(layer.Dictionary, new StrongBox<bool>(on));
        }
    }

    private static IEnumerable<string> Names(PdfObject? value)
    {
        return value?.Resolve() switch
        {
            PdfName name => [name.Value],
            PdfArray array => array.Select(v => v.Resolve()).OfType<PdfName>().Select(n => n.Value),
            _ => [],
        };
    }
}
