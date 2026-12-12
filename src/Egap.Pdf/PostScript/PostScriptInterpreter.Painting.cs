namespace Egap.Pdf.PostScript;

/// <summary>Painting and device setup (PLRM 4.5, 6.1, 6.2; operators in 8.1, "Painting Operators" and "Device Setup and Output Operators").</summary>
internal sealed partial class PostScriptInterpreter
{
    private PsObject defaultBeginPage;
    private PsObject defaultEndPage;
    private PsDictionary? pageDevice;

    private void InstallPaintingOperators()
    {
        Define("fill", static ip => ip.FillOperator(evenOdd: false));
        Define("eofill", static ip => ip.FillOperator(evenOdd: true));
        Define("stroke", static ip => ip.StrokeOperator());
        Define("rectfill", static ip => ip.RectFill());
        Define("rectstroke", static ip => ip.RectStroke());
        Define("ufill", static ip => ip.UserPathPaint(fill: true, evenOdd: false));
        Define("ueofill", static ip => ip.UserPathPaint(fill: true, evenOdd: true));
        Define("ustroke", static ip => ip.UserPathPaint(fill: false, evenOdd: false));
        Define("ustrokepath", static ip => ip.UStrokePath());
        Define("erasepage", static ip =>
        {
            ip.Device?.ErasePage();
            return PsError.None;
        });
        Define("showpage", static ip => ip.ShowPage(erase: true));
        Define("copypage", static ip => ip.ShowPage(erase: false));
        Define("nulldevice", static ip => ip.NullDeviceOperator());
        Define("setpagedevice", static ip => ip.SetPageDevice());
        Define("currentpagedevice", static ip => ip.CurrentPageDevice());

        // Level 1 page size names (PLRM D.3.2), in statusdict and userdict: each sets PageSize with setpagedevice.
        foreach ((string name, int width, int height) in PaperSizes)
        {
            PsName n = Names.Get(name);
            (int w, int h) = (width, height);
            PsObject op = PsObject.Operator(new PsOperator(n, ip => ip.SetPaper(w, h)));
            StatusDict.Entries[PsObject.Name(n)] = op;
            UserDict.Entries[PsObject.Name(n)] = op;
        }

        StatusDict.Entries[NameObject("pagecount")] = PsObject.Operator(new PsOperator(Names.Get("pagecount"), static ip => ip.PushChecked(PsObject.Integer(ip.Device?.PageCount ?? 0))));
        // Level 1 printer settings in statusdict that a PDF has no place for: each takes its operand and does nothing.
        foreach (string name in (ReadOnlySpan<string>)["setresolution", "setjobtimeout", "setdostartpage", "setduplexmode", "settumble", "setpapertray", "setmanualfeed"])
        {
            StatusDict.Entries[NameObject(name)] = PsObject.Operator(new PsOperator(Names.Get(name), static ip =>
            {
                if (ip.operandCount < 1)
                {
                    return PsError.StackUnderflow;
                }

                ip.Pop(1);
                return PsError.None;
            }));
        }

        Define("cachestatus", static ip => ip.CacheStatus());

        defaultBeginPage = MakeProcedure([PsObject.Name(Names.Get("pop"), true)]);
        defaultEndPage = MakeProcedure([
            PsObject.Name(Names.Get("exch"), true), PsObject.Name(Names.Get("pop"), true), PsObject.Integer(2), PsObject.Name(Names.Get("ne"), true),
        ]);
    }

    /// <summary>The page size names of Level 1 printers, in points.</summary>
    private static readonly (string Name, int Width, int Height)[] PaperSizes =
    [
        ("letter", 612, 792), ("lettersmall", 612, 792), ("legal", 612, 1008), ("note", 612, 792), ("ledger", 1224, 792),
        ("11x17", 792, 1224), ("a3", 842, 1191), ("a4", 595, 842), ("a4small", 595, 842), ("a5", 420, 595), ("b5", 516, 729),
    ];

    /// <summary>A page size name: <c>&lt;&lt; /PageSize [width height] &gt;&gt; setpagedevice</c>.</summary>
    private PsError SetPaper(int width, int height)
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        PsObject size = MakeArray([PsObject.Integer(width), PsObject.Integer(height)]);
        PsObject request = NewDictionary(1);
        request.AsDictionary.Entries[NameObject("PageSize")] = size;
        Push(request);
        PsError error = SetPageDevice();
        if (error != PsError.None)
        {
            Pop(1);
        }

        return error;
    }

    /// <summary><c>cachestatus</c> (PLRM 8.2): there is no glyph cache, so it reports an empty one of a fixed size.</summary>
    private PsError CacheStatus()
    {
        if (!HasRoom(7))
        {
            return PsError.StackOverflow;
        }

        foreach (int value in (ReadOnlySpan<int>)[0, 1_000_000, 0, 1_000, 0, 10_000, 12_500])
        {
            Push(PsObject.Integer(value));
        }

        return PsError.None;
    }

    /// <summary>Whether marks go anywhere: a device, and not <c>nulldevice</c>.</summary>
    private bool Painting => Device is not null && !graphics.NullDevice;

    private PsError FillOperator(bool evenOdd)
    {
        if (charPathTarget is not null)
        {
            PsError error = Gather(graphics.Path, graphics, stroke: false);
            return error == PsError.None ? NewPath() : error;
        }

        if (Painting)
        {
            PsError error = PreparePattern(graphics);
            if (error != PsError.None)
            {
                return error;
            }

            Device!.Fill(this, graphics, graphics.Path, evenOdd);
        }

        return NewPath();
    }

    private PsError StrokeOperator()
    {
        if (charPathTarget is not null)
        {
            PsError error = Gather(graphics.Path, graphics, stroke: true);
            return error == PsError.None ? NewPath() : error;
        }

        if (Painting)
        {
            PsError error = PreparePattern(graphics);
            if (error != PsError.None)
            {
                return error;
            }

            Device!.Stroke(this, graphics, graphics.Path);
        }

        return NewPath();
    }

    private PsError RectFill()
    {
        PsError error = ReadRectangles(out List<(double X, double Y, double W, double H)>? rectangles, out int used);
        if (error != PsError.None)
        {
            return error;
        }

        PsPath path = new();
        foreach ((double x, double y, double w, double h) in rectangles!)
        {
            if (AppendRectangle(path, x, y, w, h) is var e and not PsError.None)
            {
                return e;
            }
        }

        Pop(used);
        if (charPathTarget is not null)
        {
            return Gather(path, graphics, stroke: false);
        }

        PsError prepared = PreparePattern(graphics);
        if (prepared == PsError.None && Painting)
        {
            Device!.Fill(this, graphics, path, evenOdd: false);
        }

        return prepared;
    }

    /// <summary>
    /// In charpath of a Type 3 glyph, what the glyph's procedure paints is gathered into the glyph's outline instead: a
    /// filled path as it is, a stroked one as it is or, when charpath's operand is true, as its outline (PLRM 8.2, charpath).
    /// </summary>
    private PsError Gather(PsPath path, PsGraphicsState state, bool stroke)
    {
        PsPath? gathered = stroke && charPathStroke ? StrokeOutline(path, state) : path;
        if (gathered is null)
        {
            return PsError.None;
        }

        // Counted before the copy: a procedure can paint the same long path again and again.
        Charge(gathered.PointCount);
        if (charPathTarget!.PointCount + gathered.PointCount > limits.MaxPathPoints)
        {
            return PsError.LimitCheck;
        }

        charPathTarget.Append(gathered);
        return PsError.None;
    }

    private PsError RectStroke()
    {
        // x y w h [matrix], or numarray or numstring [matrix]: the rectangles in the CTM, the pen in the matrix and CTM.
        PsMatrix? matrix = null;
        int above = 0;
        if (operandCount >= 2 && Peek().Type is PsType.Array or PsType.PackedArray && Peek().Length == 6
            && (Peek(1).Type is PsType.Array or PsType.PackedArray or PsType.String || Peek(1).IsNumber))
        {
            bool numbers = true;
            foreach (PsObject o in Peek().ArraySpan)
            {
                numbers &= o.IsNumber;
            }

            if (numbers && !(Peek(1).IsNumber && operandCount < 5))
            {
                PsError m = ReadMatrix(Peek(), out PsMatrix read);
                if (m != PsError.None)
                {
                    return m;
                }

                matrix = read;
                above = 1;
            }
        }

        PsError error = ReadRectangles(out List<(double X, double Y, double W, double H)>? rectangles, out int used, above);
        if (error != PsError.None)
        {
            return error;
        }

        PsPath path = new();
        foreach ((double x, double y, double w, double h) in rectangles!)
        {
            if (AppendRectangle(path, x, y, w, h) is var e and not PsError.None)
            {
                return e;
            }
        }

        Pop(used + above);
        if (Painting || charPathTarget is not null)
        {
            PsGraphicsState state = graphics;
            if (matrix is { } m)
            {
                state = graphics.Copy();
                state.Matrix = m.Multiply(graphics.Matrix);
            }

            if (charPathTarget is not null)
            {
                return Gather(path, state, stroke: true);
            }

            PsError prepared = PreparePattern(state);
            if (prepared != PsError.None)
            {
                return prepared;
            }

            Device!.Stroke(this, state, path);
        }

        return PsError.None;
    }

    /// <summary>
    /// Builds a user path into a fresh path in a copy of the graphics state (PLRM 4.6.3: <c>ufill</c> is like
    /// <c>gsave newpath uappend fill grestore</c>), with a matrix operand for the stroking operators concatenated after.
    /// </summary>
    private PsError BuildUserPath(bool allowMatrix, out PsGraphicsState state, out int used)
    {
        state = graphics;
        used = 0;
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsMatrix? matrix = null;
        int above = 0;
        if (allowMatrix && operandCount >= 2 && Peek().Type is PsType.Array or PsType.PackedArray && Peek().Length == 6
            && Peek(1).Type is PsType.Array or PsType.PackedArray)
        {
            bool numbers = true;
            foreach (PsObject o in Peek().ArraySpan)
            {
                numbers &= o.IsNumber;
            }

            if (numbers)
            {
                PsError m = ReadMatrix(Peek(), out PsMatrix read);
                if (m != PsError.None)
                {
                    return m;
                }

                matrix = read;
                above = 1;
            }
        }

        PsObject userPath = Peek(above);
        PsGraphicsState saved = graphics;
        graphics = graphics.Copy();
        NewPath();
        PsError error = AppendUserPath(userPath);
        state = graphics;
        graphics = saved;
        if (error != PsError.None)
        {
            return error;
        }

        if (matrix is { } mm)
        {
            state.Matrix = mm.Multiply(state.Matrix);
        }

        used = above + 1;
        return PsError.None;
    }

    private PsError UserPathPaint(bool fill, bool evenOdd)
    {
        PsError error = BuildUserPath(allowMatrix: !fill, out PsGraphicsState state, out int used);
        if (error != PsError.None)
        {
            return error;
        }

        Pop(used);
        if (charPathTarget is not null)
        {
            return Gather(state.Path, state, stroke: !fill);
        }

        if (Painting)
        {
            error = PreparePattern(state);
            if (error != PsError.None)
            {
                return error;
            }

            if (fill)
            {
                Device!.Fill(this, state, state.Path, evenOdd);
            }
            else
            {
                Device!.Stroke(this, state, state.Path);
            }
        }

        return PsError.None;
    }

    private PsError UStrokePath()
    {
        PsError error = BuildUserPath(allowMatrix: true, out PsGraphicsState state, out int used);
        if (error != PsError.None)
        {
            return error;
        }

        PsPath outline = StrokeOutline(state.Path, state) ?? new PsPath();
        error = ReplacePath(outline);
        if (error == PsError.None)
        {
            Pop(used);
        }

        return error;
    }

    // ----- device setup -----

    private PsError NullDeviceOperator()
    {
        graphics.NullDevice = true;
        graphics.Matrix = PsMatrix.Identity;
        graphics.Clip = null;
        return NewPath();
    }

    /// <summary>
    /// <c>showpage</c> and <c>copypage</c> (PLRM 6.2.6): <c>EndPage</c> decides whether the page is transmitted; then for
    /// <c>showpage</c> the page is erased and the graphics state reset; then <c>BeginPage</c> runs.
    /// </summary>
    private PsError ShowPage(bool erase)
    {
        if (Device is null || graphics.NullDevice)
        {
            if (erase && Device is null)
            {
                InitGraphics();
            }

            return PsError.None;
        }

        PostScriptDevice device = Device;
        bool transmit = true;
        PsObject endPage = PageDeviceValue("EndPage");
        if (IsProcedure(endPage) && !ReferenceEquals(endPage.Reference, defaultEndPage.Reference))
        {
            if (!HasRoom(2))
            {
                return PsError.StackOverflow;
            }

            int floor = operandCount;
            Push(PsObject.Integer(showPageCount));
            Push(PsObject.Integer(erase ? 0 : 1));
            PsError error = Call(endPage);
            if (error != PsError.None)
            {
                return error;
            }

            if (operandCount <= floor - 0 || Peek().Type != PsType.Boolean)
            {
                return operandCount <= floor ? PsError.StackUnderflow : PsError.TypeCheck;
            }

            transmit = Peek().BooleanValue;
            Pop(1);
        }

        if (transmit)
        {
            device.TransmitPage();
            Charge(1000);
        }

        if (erase)
        {
            // EndPage and BeginPage count every showpage since the device was set up, transmitted or not (PLRM 6.2.6).
            showPageCount++;
            device.ErasePage();
            InitGraphics();
        }

        return BeginPage();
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

        Push(PsObject.Integer(showPageCount));
        return Call(beginPage);
    }

    /// <summary>The <c>showpage</c>s since the last <c>setpagedevice</c>, which EndPage and BeginPage get.</summary>
    private int showPageCount;

    private PsObject PageDeviceValue(string key)
    {
        return pageDevice is not null && GetDictionaryValue(pageDevice, key) is { } value ? value : PsObject.Null;
    }

    /// <summary>Makes the page device dictionary with its defaults, as <c>currentpagedevice</c> first gives it.</summary>
    private PsDictionary NewPageDevice()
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
        return d;
    }

    private PsError CurrentPageDevice()
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        pageDevice ??= NewPageDevice();

        // A copy, so the program cannot change the device's own (PLRM 8.2: the dictionary is read-only).
        PsObject copy = NewDictionary(pageDevice.Count + 2);
        foreach (KeyValuePair<PsObject, PsObject> entry in pageDevice.Entries)
        {
            copy.AsDictionary.Entries[entry.Key] = entry.Value;
        }

        copy.AsDictionary.Entries[NameObject("PageCount")] = PsObject.Integer(showPageCount);
        copy.AsDictionary.Access = PsAccess.ReadOnly;
        Push(copy);
        return PsError.None;
    }

    /// <summary>
    /// <c>setpagedevice</c> (PLRM 6.1.1): the entries are merged into the page device; a new <c>PageSize</c> sizes the next
    /// pages; media, duplex and other printer requests are kept but change nothing. The page is erased, the graphics state
    /// reset, and <c>BeginPage</c> runs, as for a newly installed device.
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

        (double Width, double Height)? size = null;
        if (GetDictionaryValue(request, "PageSize") is { } pageSize)
        {
            if (pageSize.Type is not (PsType.Array or PsType.PackedArray))
            {
                return PsError.TypeCheck;
            }

            if (pageSize.Length is not (2 or 4))
            {
                return PsError.RangeCheck;
            }

            ReadOnlySpan<PsObject> v = pageSize.ArraySpan;
            foreach (PsObject o in v)
            {
                if (!o.IsNumber)
                {
                    return PsError.TypeCheck;
                }
            }

            double w = v[0].NumberValue, h = v[1].NumberValue;
            if (!(w > 0 && h > 0 && w <= 1e6 && h <= 1e6))
            {
                return PsError.RangeCheck;
            }

            size = (w, h);
        }

        foreach (string key in (ReadOnlySpan<string>)["BeginPage", "EndPage", "Install"])
        {
            if (GetDictionaryValue(request, key) is { } procedure && !IsProcedure(procedure) && procedure.Type != PsType.Null)
            {
                return PsError.TypeCheck;
            }
        }

        pageDevice ??= NewPageDevice();
        foreach (KeyValuePair<PsObject, PsObject> entry in request.Entries)
        {
            if (!(entry.Key.Type == PsType.Name && entry.Key.AsName.ToString() == "PageCount"))
            {
                pageDevice.Entries[entry.Key] = entry.Value;
            }
        }

        Pop(1);
        showPageCount = 0;
        if (Device is { } device)
        {
            if (size is { } s && !device.FixedSize)
            {
                // currentpagedevice gives PageSize back as it was set, integers staying integers.
                device.SetPageSize(s.Width, s.Height);
            }
            else if (device.FixedSize)
            {
                pageDevice.Entries[NameObject("PageSize")] = MakeArray([PsObject.Real(device.PageWidth), PsObject.Real(device.PageHeight)]);
            }

            device.ErasePage();
        }

        graphics.NullDevice = false;
        InitGraphics();
        PsObject install = PageDeviceValue("Install");
        if (IsProcedure(install) && install.Length > 0)
        {
            PsError error = Call(install);
            if (error != PsError.None)
            {
                return error;
            }
        }

        return BeginPage();
    }
}
