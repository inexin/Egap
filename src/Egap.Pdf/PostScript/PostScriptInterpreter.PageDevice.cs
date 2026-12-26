namespace Egap.Pdf.PostScript;

/// <summary>
/// A page device (PLRM 6.1): its parameters and the geometry they give the page. <c>setpagedevice</c> makes a new one, part
/// of the graphics state, so <c>grestore</c> and <c>restore</c> bring back the one before.
/// </summary>
internal sealed class PsPageDevice(PsDictionary entries)
{
    public PsDictionary Entries { get; } = entries;

    /// <summary>The page in points and where it starts in default user space.</summary>
    public double Width { get; set; } = 612;

    public double Height { get; set; } = 792;

    public double OriginX { get; set; }

    public double OriginY { get; set; }

    /// <summary>The default matrix: the parameters', then as the Install procedure left it (PLRM 6.2.6).</summary>
    public PsMatrix Matrix { get; set; }

    /// <summary>The <c>showpage</c>s since the device was activated, which EndPage and BeginPage get.</summary>
    public int ShowPageCount { get; set; }

    public bool SameGeometry(PsPageDevice other)
    {
        return Width == other.Width && Height == other.Height && OriginX == other.OriginX && OriginY == other.OriginY;
    }
}

/// <summary>A page device being left for another: whether its last page was transmitted, and whether either side is the null device.</summary>
internal sealed record PsLeftDevice(PsPageDevice Device, bool Transmitted, bool Null);

/// <summary>Page devices (PLRM 6.1 and 6.2).</summary>
internal sealed partial class PostScriptInterpreter
{
    private PsObject defaultBeginPage;
    private PsObject defaultEndPage;

    /// <summary>The page device of the job's start, made when something first asks for it.</summary>
    private PsPageDevice? firstPageDevice;

    /// <summary>Whether a BeginPage or EndPage procedure runs: neither may end the page itself (PLRM 8.2, copypage).</summary>
    private bool inPageProcedure;

    /// <summary>Whether the page has marks of a <c>showpage</c> whose EndPage procedure said not to transmit it.</summary>
    private bool pageHeldBack;

    /// <summary>The <c>errorinfo</c> of the error about to be raised (PLRM 6.2.7).</summary>
    private PsObject pendingErrorInfo = PsObject.Null;

    /// <summary>
    /// The page device parameters a PDF has a place for, and what each takes (PLRM 6.2): b a boolean, i an integer, n a number,
    /// s a string, N a name or string, 2 and 4 so many numbers, a an array, d a dictionary, p a procedure; after it, ? allows
    /// null. A request for any other is one the device cannot satisfy, which Policies decides about (6.2.7).
    /// </summary>
    private static readonly Dictionary<string, string> PageDeviceParameters = new(StringComparer.Ordinal)
    {
        ["PageSize"] = "2",
        ["HWResolution"] = "2",
        ["ImagingBBox"] = "4?",
        ["Margins"] = "2",
        ["PageOffset"] = "2",
        ["Orientation"] = "i?",
        ["MediaColor"] = "s?",
        ["MediaType"] = "s?",
        ["MediaWeight"] = "n?",
        ["ManualFeed"] = "b",
        ["Duplex"] = "b",
        ["Tumble"] = "b",
        ["Collate"] = "b",
        ["NumCopies"] = "i?",
        ["ProcessColorModel"] = "N",
        ["SeparationColorNames"] = "a",
        ["SeparationOrder"] = "a",
        ["Separations"] = "b",
        ["BeginPage"] = "p?",
        ["EndPage"] = "p?",
        ["Install"] = "p?",
        ["OutputDevice"] = "N",
        ["InputAttributes"] = "d",
        ["OutputAttributes"] = "d",
        ["Policies"] = "d",
        ["PageCount"] = "i",
    };

    /// <summary>The default matrix of the page: what <c>initgraphics</c>, <c>initmatrix</c> and <c>defaultmatrix</c> give.</summary>
    public PsMatrix DefaultMatrix => graphics.NullDevice ? PsMatrix.Identity
        : graphics.PageDevice?.Matrix ?? Device?.DefaultMatrix ?? new PsMatrix(DeviceScale, 0, 0, DeviceScale, 0, 0);

    private PsPageDevice PageDeviceOf(PsGraphicsState state)
    {
        return state.PageDevice ?? (firstPageDevice ??= NewPageDevice());
    }

    private PsObject PageDeviceValue(string key)
    {
        return (graphics.PageDevice ?? firstPageDevice) is { } device && GetDictionaryValue(device.Entries, key) is { } value ? value : PsObject.Null;
    }

    /// <summary>Makes the job's first page device, with the size the page has.</summary>
    private PsPageDevice NewPageDevice()
    {
        bool global = GlobalAllocation;
        GlobalAllocation = true;
        PsDictionary d = NewDictionaryStorage(32);
        (double width, double height) = Device is { } device ? (device.PageWidth, device.PageHeight) : (612, 792);
        d.Entries[NameObject("PageSize")] = MakeArray([PsObject.Real(width), PsObject.Real(height)]);
        d.Entries[NameObject("HWResolution")] = MakeArray([PsObject.Real(DeviceResolution), PsObject.Real(DeviceResolution)]);
        d.Entries[NameObject("ImagingBBox")] = PsObject.Null;
        d.Entries[NameObject("Margins")] = MakeArray([PsObject.Integer(0), PsObject.Integer(0)]);
        d.Entries[NameObject("PageOffset")] = MakeArray([PsObject.Integer(0), PsObject.Integer(0)]);
        d.Entries[NameObject("Orientation")] = PsObject.Integer(0);
        d.Entries[NameObject("MediaColor")] = PsObject.Null;
        d.Entries[NameObject("MediaType")] = PsObject.Null;
        d.Entries[NameObject("MediaWeight")] = PsObject.Null;
        d.Entries[NameObject("ManualFeed")] = PsObject.Boolean(false);
        d.Entries[NameObject("Duplex")] = PsObject.Boolean(false);
        d.Entries[NameObject("Tumble")] = PsObject.Boolean(false);
        d.Entries[NameObject("Collate")] = PsObject.Boolean(false);
        d.Entries[NameObject("NumCopies")] = PsObject.Null;
        d.Entries[NameObject("ProcessColorModel")] = NameObject("DeviceCMYK");
        d.Entries[NameObject("SeparationColorNames")] = MakeArray([]);
        d.Entries[NameObject("SeparationOrder")] = MakeArray([]);
        d.Entries[NameObject("Separations")] = PsObject.Boolean(false);
        d.Entries[NameObject("BeginPage")] = defaultBeginPage;
        d.Entries[NameObject("EndPage")] = defaultEndPage;
        d.Entries[NameObject("Install")] = MakeProcedure([]);
        d.Entries[NameObject("OutputDevice")] = NameObject("pdfwrite");
        PsDictionary input = NewDictionaryStorage(2);
        PsDictionary tray = NewDictionaryStorage(2);
        tray.Entries[NameObject("PageSize")] = MakeArray([PsObject.Real(width), PsObject.Real(height)]);
        input.Entries[PsObject.Integer(0)] = PsObject.Dictionary(tray);
        d.Entries[NameObject("InputAttributes")] = PsObject.Dictionary(input);
        PsDictionary output = NewDictionaryStorage(2);
        output.Entries[PsObject.Integer(0)] = PsObject.Dictionary(NewDictionaryStorage(1));
        d.Entries[NameObject("OutputAttributes")] = PsObject.Dictionary(output);
        PsDictionary policies = NewDictionaryStorage(4);
        policies.Entries[NameObject("PolicyNotFound")] = PsObject.Integer(1);
        policies.Entries[NameObject("PageSize")] = PsObject.Integer(0);
        policies.Entries[NameObject("PolicyReport")] = MakeProcedure([PsObject.Name(Names.Get("pop"), true)]);
        d.Entries[NameObject("Policies")] = PsObject.Dictionary(policies);
        GlobalAllocation = global;
        return new PsPageDevice(d)
        {
            Width = width,
            Height = height,
            OriginX = Device?.OriginX ?? 0,
            OriginY = Device?.OriginY ?? 0,
            Matrix = Device?.DefaultMatrix ?? new PsMatrix(DeviceScale, 0, 0, DeviceScale, 0, 0),
        };
    }

    private PsError CurrentPageDevice()
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        PsPageDevice device = PageDeviceOf(graphics);

        // A copy, so the program cannot change the device's own (PLRM 8.2: the dictionary is read-only).
        PsObject copy = NewDictionary(device.Entries.Count + 2);
        foreach (KeyValuePair<PsObject, PsObject> entry in device.Entries.Entries)
        {
            copy.AsDictionary.Entries[entry.Key] = OwnArray(entry.Value);
        }

        copy.AsDictionary.Entries[NameObject("PageCount")] = PsObject.Integer(device.ShowPageCount);
        copy.AsDictionary.Access = PsAccess.ReadOnly;
        Push(copy);
        return PsError.None;
    }

    /// <summary>
    /// <c>setpagedevice</c> (PLRM 6.1.1 and 8.2): a new page device with the request's entries merged in. The page of the old
    /// one ends; the graphics state is reset, device-dependent parameters too and all but the font; the Install procedure
    /// sets up the new one; and <c>BeginPage</c> starts its first page.
    /// </summary>
    private PsError SetPageDevice()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Dictionary)
        {
            return PsError.TypeCheck;
        }

        PsDictionary request = Peek().AsDictionary;
        if (request.Access >= PsAccess.ExecuteOnly)
        {
            return PsError.InvalidAccess;
        }

        if (inPageProcedure)
        {
            return PsError.Undefined;
        }

        PsError error = Merge(request, out PsPageDevice? made, out PsObject ignored);
        if (error != PsError.None)
        {
            return error;
        }

        // The page that ends is still the old device's (PLRM 6.2.6, step 1).
        PsObject operand = Peek();
        Pop(1);
        error = EndDevicePage(out _);
        if (error != PsError.None)
        {
            return HasRoom(1) ? Returned(operand, error) : error;
        }

        PsObject font = graphics.Font;
        graphics = new PsGraphicsState { PageDevice = made };
        InitGraphics();
        SetDeviceDefaults();
        graphics.Font = font;
        SizeDevice(made!);
        ErasePage();

        PsObject install = PageDeviceValue("Install");
        if (IsProcedure(install) && install.Length > 0)
        {
            error = Call(install);
            if (error != PsError.None)
            {
                return error;
            }

            // A matrix Install leaves is the device's default matrix from then on (PLRM 6.2.6).
            if (ReferenceEquals(graphics.PageDevice, made) && !graphics.NullDevice)
            {
                made!.Matrix = graphics.Matrix;
            }

            InitGraphics();
        }

        error = BeginPage();
        return error != PsError.None || ignored.Type != PsType.Dictionary ? error : ReportPolicies(ignored);
    }

    /// <summary>Puts an operand back for the error handler.</summary>
    private PsError Returned(in PsObject operand, PsError error)
    {
        Push(operand);
        return error;
    }

    /// <summary>Checks a request and makes the page device it asks for; <paramref name="ignored"/> has the requests Policies said to ignore.</summary>
    private PsError Merge(PsDictionary request, out PsPageDevice? made, out PsObject ignored)
    {
        made = null;
        ignored = PsObject.Null;
        PsPageDevice old = PageDeviceOf(graphics);
        Charge(request.Count / 4);
        foreach ((PsObject key, PsObject value) in request.Entries)
        {
            if (key.Type == PsType.Name && PageDeviceParameters.TryGetValue(key.AsName.ToString(), out string? takes))
            {
                PsError error = CheckParameter(key.AsName.ToString(), takes, value);
                if (error != PsError.None)
                {
                    return error;
                }
            }
        }

        bool global = GlobalAllocation;
        GlobalAllocation = true;
        PsDictionary d = NewDictionaryStorage(old.Entries.Count + 4);
        foreach (KeyValuePair<PsObject, PsObject> entry in old.Entries.Entries)
        {
            d.Entries[entry.Key] = entry.Value;
        }

        // Policies, and the attributes of trays and bins, add up; and Policies decide about the other requests of the same call.
        foreach (string key in (ReadOnlySpan<string>)["Policies", "InputAttributes", "OutputAttributes"])
        {
            if (GetDictionaryValue(request, key) is { Type: PsType.Dictionary } changes && GetDictionaryValue(d, key) is { Type: PsType.Dictionary } current)
            {
                // Each request makes the sum anew, and every saved state can keep its own: all its entries are counted.
                int entries = current.AsDictionary.Count + changes.AsDictionary.Count;
                Allocate(64L * Math.Max(0, entries - 1024));
                Charge(entries / 4);
                PsDictionary sum = NewDictionaryStorage(entries);
                foreach (KeyValuePair<PsObject, PsObject> entry in current.AsDictionary.Entries.Concat(changes.AsDictionary.Entries))
                {
                    sum.Entries[entry.Key] = entry.Value;
                }

                d.Entries[NameObject(key)] = PsObject.Dictionary(sum);
            }
        }

        GlobalAllocation = global;
        foreach ((PsObject key, PsObject value) in request.Entries)
        {
            string? name = key.Type == PsType.Name ? key.AsName.ToString() : null;
            if (name is "Policies" or "InputAttributes" or "OutputAttributes" or "PageCount")
            {
                continue;
            }

            if (name is not null && PageDeviceParameters.ContainsKey(name) && (name != "OutputDevice" || Describe(value) == Describe(d.Entries[key])))
            {
                GlobalAllocation = true;
                d.Entries[key] = OwnArray(value);
                GlobalAllocation = global;
                continue;
            }

            int policy = PolicyOf(d, key);
            if (policy == 0)
            {
                pendingErrorInfo = MakeArray([key, value]);
                return PsError.ConfigurationError;
            }

            if (ignored.Type != PsType.Dictionary)
            {
                ignored = NewDictionary(4);
            }

            ignored.AsDictionary.Entries[key] = PsObject.Integer(policy);
        }

        made = new PsPageDevice(d);
        Place(made);
        return PsError.None;
    }

    // The arrays the device keeps and hands out are copies, so writing into one changes nothing here.
    private PsObject OwnArray(in PsObject value) =>
        value.Type is PsType.Array or PsType.PackedArray && !value.IsExecutable ? MakeArray(value.ArraySpan) : value;

    private int PolicyOf(PsDictionary parameters, in PsObject key)
    {
        if (GetDictionaryValue(parameters, "Policies") is not { Type: PsType.Dictionary } policies)
        {
            return 1;
        }

        return policies.AsDictionary.Entries.TryGetValue(key, out PsObject own) && own.Type == PsType.Integer ? own.IntegerValue
            : GetDictionaryValue(policies.AsDictionary, "PolicyNotFound") is { Type: PsType.Integer } rest ? rest.IntegerValue : 1;
    }

    private static PsError CheckParameter(string key, string takes, in PsObject value)
    {
        if (value.Type == PsType.Null)
        {
            return takes.EndsWith('?') ? PsError.None : PsError.TypeCheck;
        }

        bool fits = takes[0] switch
        {
            'b' => value.Type == PsType.Boolean,
            'i' => value.Type == PsType.Integer,
            'n' => value.IsNumber,
            's' => value.Type == PsType.String,
            'N' => value.Type is PsType.Name or PsType.String,
            'd' => value.Type == PsType.Dictionary,
            'p' => IsProcedure(value),
            'a' => value.Type is PsType.Array or PsType.PackedArray,
            _ => value.Type is PsType.Array or PsType.PackedArray && AllNumbers(value),
        };
        if (!fits)
        {
            return PsError.TypeCheck;
        }

        if (key == "PageSize")
        {
            // Four numbers are the sizes a roll-fed device may choose between; the first two are a page that will do.
            return value.Length is 2 or 4 && value.ArraySpan[0].NumberValue is > 0 and <= 1e6 && value.ArraySpan[1].NumberValue is > 0 and <= 1e6
                ? PsError.None : PsError.RangeCheck;
        }

        bool inRange = takes[0] switch
        {
            '2' => value.Length == 2 && InRange(value) && (key != "HWResolution" || (value.ArraySpan[0].NumberValue > 0 && value.ArraySpan[1].NumberValue > 0)),
            '4' => value.Length == 4 && InRange(value),
            'i' when key == "Orientation" => value.IntegerValue is >= 0 and <= 3,
            'i' when key == "NumCopies" => value.IntegerValue >= 0,
            _ => true,
        };
        return inRange ? PsError.None : PsError.RangeCheck;

        static bool InRange(in PsObject numbers)
        {
            foreach (PsObject n in numbers.ArraySpan)
            {
                if (!(Math.Abs(n.NumberValue) <= 1e6))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>The page's size and default matrix from PageSize, Orientation and PageOffset (PLRM 6.2.1 to 6.2.3); an EPS file's page keeps its box.</summary>
    private void Place(PsPageDevice made)
    {
        if (Device is { FixedSize: true } box)
        {
            (made.Width, made.Height, made.OriginX, made.OriginY) = (box.PageWidth, box.PageHeight, box.OriginX, box.OriginY);
            made.Matrix = box.DefaultMatrix;
            made.Entries.Entries[NameObject("PageSize")] = MakeArray([PsObject.Real(box.PageWidth), PsObject.Real(box.PageHeight)]);
            return;
        }

        PsObject size = made.Entries.Entries[NameObject("PageSize")], offset = made.Entries.Entries[NameObject("PageOffset")];
        double w = size.ArraySpan[0].NumberValue, h = size.ArraySpan[1].NumberValue;
        int turn = GetDictionaryValue(made.Entries, "Orientation") is { Type: PsType.Integer } o ? o.IntegerValue : 0;
        PsMatrix turned = turn switch
        {
            1 => new PsMatrix(0, 1, -1, 0, h, 0),
            2 => new PsMatrix(-1, 0, 0, -1, w, h),
            3 => new PsMatrix(0, -1, 1, 0, 0, w),
            _ => PsMatrix.Identity,
        };
        (made.Width, made.Height) = turn % 2 == 1 ? (h, w) : (w, h);
        made.Matrix = turned.Multiply(new PsMatrix(
            DeviceScale, 0, 0, DeviceScale, offset.ArraySpan[0].NumberValue * DeviceScale, offset.ArraySpan[1].NumberValue * DeviceScale));
    }

    private PsError ReportPolicies(in PsObject ignored)
    {
        if (PageDeviceValue("Policies") is not { Type: PsType.Dictionary } policies
            || GetDictionaryValue(policies.AsDictionary, "PolicyReport") is not { } report || !IsProcedure(report))
        {
            return PsError.None;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        Push(ignored);
        return Call(report);
    }

    private void SizeDevice(PsPageDevice made)
    {
        if (Device is { FixedSize: false } device)
        {
            device.SetPageSize(made.Width, made.Height, made.OriginX, made.OriginY);
        }
    }

    /// <summary>
    /// What a device being left does (PLRM 6.2.6): its EndPage runs with reason code 2, and when that says so the page it has
    /// is transmitted, as the last of several on one sheet is. A page with nothing on it is not made.
    /// </summary>
    private PsError EndDevicePage(out bool transmitted)
    {
        transmitted = false;
        if (Device is not { } device || graphics.NullDevice)
        {
            return PsError.None;
        }

        PsError error = EndPage(2, out bool transmit);
        if (error == PsError.None && transmit && device.HasMarks)
        {
            Transmit(device);
            transmitted = true;
        }

        return error;
    }

    /// <summary>Transmits the page; every page transmitted is kept, so its bytes count against MaxMemory.</summary>
    private void Transmit(PostScriptDevice device)
    {
        long kept = device.TransmitPage();
        try
        {
            Charge(1000);
            Allocate(kept, global: true);
        }
        catch (PdfLimitException)
        {
            // The page is made: its marks must not be there to be transmitted again.
            ErasePage();
            throw;
        }
    }

    private void ErasePage()
    {
        Device?.ErasePage();
        pageHeldBack = false;
    }

    /// <summary>At the end of the job its last page ends as one whose device is left.</summary>
    public void EndJob()
    {
        if (!quit && EndDevicePage(out bool transmitted) == PsError.None && (transmitted || pageHeldBack))
        {
            ErasePage();
        }
    }

    /// <summary>
    /// Before <c>grestore</c>, <c>grestoreall</c>, <c>restore</c> or <c>setgstate</c> puts back a graphics state with another page
    /// device: ends the page of this one. <paramref name="left"/> is the device being left, or null when it stays.
    /// </summary>
    private PsError LeaveDevice(PsGraphicsState next, out PsLeftDevice? left)
    {
        left = null;
        if (ReferenceEquals(next.PageDevice, graphics.PageDevice))
        {
            return PsError.None;
        }

        PsPageDevice device = PageDeviceOf(graphics);
        bool transmitted = false, isNull = graphics.NullDevice || next.NullDevice;
        if (!isNull)
        {
            PsError error = EndDevicePage(out transmitted);
            if (error != PsError.None)
            {
                return error;
            }
        }

        left = new PsLeftDevice(device, transmitted, isNull);
        return PsError.None;
    }

    /// <summary>After it: the page has the size of the device that is back, and its BeginPage starts a page.</summary>
    private PsError ReturnToDevice(PsLeftDevice? left)
    {
        if (left is null)
        {
            return PsError.None;
        }

        PsPageDevice device = PageDeviceOf(graphics);
        SizeDevice(device);
        if (left.Transmitted || !device.SameGeometry(left.Device))
        {
            // Marks stay on a page of the same size: a job that changes only how a sheet is fed loses nothing.
            ErasePage();
        }

        device.ShowPageCount = 0;
        return left.Null ? PsError.None : BeginPage();
    }

    // ----- pages -----

    private PsError NullDeviceOperator()
    {
        graphics.NullDevice = true;
        graphics.Matrix = PsMatrix.Identity;
        graphics.Clip = null;
        return NewPath();
    }

    /// <summary>
    /// <c>showpage</c> and <c>copypage</c> (PLRM 6.2.6): <c>EndPage</c> decides whether the page is transmitted; then for
    /// <c>showpage</c> a transmitted page is erased and the graphics state reset; then <c>BeginPage</c> runs. <c>copypage</c> is as in
    /// LanguageLevel 1 and 2, which the files that use it were written for: the marks stay, and EndPage gets reason code 1.
    /// </summary>
    private PsError ShowPage(bool erase)
    {
        if (inPageProcedure)
        {
            return PsError.Undefined;
        }

        if (Device is not { } device || graphics.NullDevice)
        {
            if (erase && Device is null)
            {
                InitGraphics();
            }

            return PsError.None;
        }

        PsError error = EndPage(erase ? 0 : 1, out bool transmit);
        if (error != PsError.None)
        {
            return error;
        }

        if (transmit)
        {
            Transmit(device);
        }

        if (erase)
        {
            // EndPage and BeginPage count every showpage since the device was set up, transmitted or not (PLRM 6.2.6).
            PageDeviceOf(graphics).ShowPageCount++;
            if (transmit)
            {
                ErasePage();
            }
            else
            {
                // It keeps its marks, and the next one adds to them: several pages to a sheet.
                pageHeldBack = true;
            }

            InitGraphics();
        }

        return BeginPage();
    }

    /// <summary>Runs the EndPage procedure with the count of pages and a reason code; the default's answer is known.</summary>
    private PsError EndPage(int reason, out bool transmit)
    {
        transmit = reason != 2;
        PsObject endPage = PageDeviceValue("EndPage");
        if (!IsProcedure(endPage) || ReferenceEquals(endPage.Reference, defaultEndPage.Reference))
        {
            return PsError.None;
        }

        if (!HasRoom(2))
        {
            return PsError.StackOverflow;
        }

        int floor = operandCount, depth = graphicsStack.Count;
        Push(PsObject.Integer(PageDeviceOf(graphics).ShowPageCount));
        Push(PsObject.Integer(reason));
        PsError error = CallPageProcedure(endPage);
        if (error != PsError.None || quit)
        {
            return error;
        }

        if (operandCount <= floor || Peek().Type != PsType.Boolean)
        {
            return operandCount <= floor ? PsError.StackUnderflow : PsError.TypeCheck;
        }

        // A gsave it left open would be what the next grestore finds.
        while (graphicsStack.Count > depth && graphicsStack[^1].SaveLevel == 0)
        {
            graphicsStack.RemoveAt(graphicsStack.Count - 1);
        }

        transmit = Peek().BooleanValue;
        Pop(1);
        return PsError.None;
    }

    private PsError BeginPage()
    {
        PsObject beginPage = PageDeviceValue("BeginPage");
        if (Device is null || !IsProcedure(beginPage) || ReferenceEquals(beginPage.Reference, defaultBeginPage.Reference))
        {
            return PsError.None;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        Push(PsObject.Integer(PageDeviceOf(graphics).ShowPageCount));
        return CallPageProcedure(beginPage);
    }

    private PsError CallPageProcedure(in PsObject procedure)
    {
        bool outer = inPageProcedure;
        inPageProcedure = true;
        try
        {
            return Call(procedure);
        }
        finally
        {
            inPageProcedure = outer;
        }
    }
}
