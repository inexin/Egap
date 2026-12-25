namespace Egap.Pdf.PostScript;

/// <summary>
/// Where the painting operators of a <see cref="PostScriptInterpreter"/> go (PLRM 6): the page's size and default matrix, the
/// marks made on it, and the finished pages.
/// </summary>
internal abstract class PostScriptDevice
{
    /// <summary>The page size in points.</summary>
    public double PageWidth { get; private set; } = 612;

    public double PageHeight { get; private set; } = 792;

    /// <summary>Where the page starts in default user space (an EPS file's bounding box starts at its lower left corner).</summary>
    public double OriginX { get; private set; }

    public double OriginY { get; private set; }

    /// <summary>Whether the size is fixed, as an EPS file's box: <c>setpagedevice</c> then leaves it.</summary>
    public bool FixedSize { get; set; }

    /// <summary>The default matrix: a tenth of a point to a device unit, from <see cref="OriginX"/> and <see cref="OriginY"/>.</summary>
    public PsMatrix DefaultMatrix => new(
        PostScriptInterpreter.DeviceScale, 0, 0, PostScriptInterpreter.DeviceScale,
        -OriginX * PostScriptInterpreter.DeviceScale, -OriginY * PostScriptInterpreter.DeviceScale);

    /// <summary>The page in device units.</summary>
    public (double Width, double Height) PageSizeInDeviceUnits => (PageWidth * PostScriptInterpreter.DeviceScale, PageHeight * PostScriptInterpreter.DeviceScale);

    /// <summary>How many pages were transmitted.</summary>
    public int PageCount { get; protected set; }

    public void SetPageSize(double width, double height, double originX = 0, double originY = 0)
    {
        PageWidth = width;
        PageHeight = height;
        OriginX = originX;
        OriginY = originY;
    }

    /// <summary>Whether anything was painted since the page was last erased.</summary>
    public abstract bool HasMarks { get; }

    /// <summary>Whether what was painted since then shows: white paint on an erased page leaves it as it was (PLRM 8.2, <c>erasepage</c>).</summary>
    public abstract bool HasVisibleMarks { get; }

    public abstract void Fill(PostScriptInterpreter interpreter, PsGraphicsState state, PsPath path, bool evenOdd);

    public abstract void Stroke(PostScriptInterpreter interpreter, PsGraphicsState state, PsPath path);

    /// <summary>Clears the page (<c>erasepage</c>).</summary>
    public abstract void ErasePage();

    /// <summary>Transmits the page as it is (<c>showpage</c> and <c>copypage</c> after <c>EndPage</c> says to).</summary>
    /// <returns>The bytes the transmitted page keeps.</returns>
    public abstract long TransmitPage();
}
