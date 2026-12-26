using Egami;
using Egami.Metafiles;

namespace Egap.Documents;

/// <summary>The Egami context Egap decodes pictures with.</summary>
internal static class Imaging
{
    // One reference to both, so that a reader on another thread never sees one without the other.
    private static volatile Cache? cached;

    /// <summary>
    /// <see cref="EgamiContext.Default"/> with Egami.Metafiles' format registered, so that an EPS picture whose only preview
    /// is a Windows metafile loads (Egami reads EPS, and a metafile preview through whatever format reads it).
    /// </summary>
    public static EgamiContext Context
    {
        get
        {
            EgamiContext current = EgamiContext.Default;
            Cache? known = cached;
            if (known is null || !ReferenceEquals(known.Default, current))
            {
                cached = known = new Cache(current, current.WithFormat(MetafileFormat.Info));
            }

            return known.Context;
        }
    }

    private sealed record Cache(EgamiContext Default, EgamiContext Context);
}
