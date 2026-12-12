namespace Egap.Pdf.PostScript;

/// <summary>
/// The names LanguageLevel 1 jobs use in statusdict and userdict to set up a printer (PLRM D.3.2; PostScript Language
/// Reference Supplement for versions 3010 and 3011, chapter 6), in terms of page device and interpreter parameters as the
/// supplement gives them. A name whose parameter a PDF has no place for is left out where the supplement says it then is
/// undefined: appletalktype, doprinterrors, dostartpage, emulate, mirrorprint, pagestackorder and ramsize.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The page size names of Level 1 printers, in points; with "tray" added, the names that ask for a tray of that paper.</summary>
    private static readonly (string Name, int Width, int Height)[] PaperSizes =
    [
        ("letter", 612, 792), ("legal", 612, 1008), ("ledger", 1224, 792), ("11x17", 792, 1224),
        ("a3", 842, 1191), ("a4", 595, 842), ("a5", 420, 595), ("b5", 499, 709),
    ];

    private void InstallStatusDict()
    {
        foreach ((string name, int width, int height) in PaperSizes)
        {
            (int w, int h) = (width, height);
            PaperName(name, ip => ip.SetPaper(w, h, margin: false));
            if (name != "a5")
            {
                Status(name + "tray", "", ip => ip.SetPaper(w, h, margin: false, tray: true));
            }
        }

        PaperName("lettersmall", static ip => ip.SetPaper(612, 792, margin: true));
        PaperName("a4small", static ip => ip.SetPaper(595, 842, margin: true));
        PaperName("note", static ip =>
        {
            PsObject size = ip.PageDeviceEntry("PageSize");
            return ip.SetPaper(size.ArraySpan[0].NumberValue, size.ArraySpan[1].NumberValue, margin: true);
        });

        // Values, not operators: a job may read them with get, and set some with def (jobname, waittimeout, manualfeed).
        StatusDict.Entries[NameObject("product")] = MakeString("Egap").WithAccess(PsAccess.ReadOnly);
        StatusDict.Entries[NameObject("revision")] = PsObject.Integer((int)SystemParameterDefaults["Revision"]);
        StatusDict.Entries[NameObject("buildtime")] = PsObject.Integer((int)SystemParameterDefaults["BuildTime"]);
        StatusDict.Entries[NameObject("byteorder")] = PsObject.Boolean((bool)SystemParameterDefaults["ByteOrder"]);
        StatusDict.Entries[NameObject("realformat")] = MakeString((string)SystemParameterDefaults["RealFormat"]).WithAccess(PsAccess.ReadOnly);
        StatusDict.Entries[NameObject("jobname")] = MakeString("");
        StatusDict.Entries[NameObject("waittimeout")] = PsObject.Integer(0);
        StatusDict.Entries[NameObject("manualfeed")] = PsObject.Boolean(false);

        // The page device (PLRM 6.2).
        Status("duplexmode", "", static ip => ip.PushChecked(ip.PageDeviceEntry("Duplex")));
        Status("setduplexmode", "b", static ip => ip.SetDevice(1, "Duplex", ip.Peek()));
        Status("tumble", "", static ip => ip.PushChecked(ip.PageDeviceEntry("Tumble")));
        Status("settumble", "b", static ip => ip.SetDevice(1, "Tumble", ip.Peek()));
        Status("setmirrorprint", "b", static ip => ip.SetDevice(1, "MirrorPrint", ip.Peek()));
        Status("setpagestackorder", "b", static ip => ip.SetDevice(1, "OutputFaceUp", PsObject.Boolean(!ip.Peek().BooleanValue)));
        Status("margins", "", static ip => ip.PushAll(ip.Component("Margins", 1), ip.Component("Margins", 0)));
        Status("setmargins", "nn", static ip => ip.SetDevice(2, "Margins", ip.MakeArray([ip.Peek(), ip.Peek(1)])));
        Status("pagemargin", "", static ip => ip.PushChecked(ip.Component("PageOffset", 0)));
        Status("setpagemargin", "n", static ip => ip.SetDevice(1, "PageOffset", ip.MakeArray([ip.Peek(), PsObject.Integer(0)])));
        Status("resolution", "", static ip => ip.PushChecked(ip.Component("HWResolution", 0)));
        Status("setresolution", "n", static ip => ip.SetDevice(1, "HWResolution", ip.MakeArray([ip.Peek(), ip.Peek()])));
        Status("setpage", "nni", static ip => ip.Peek().IntegerValue is not (0 or 1) ? PsError.RangeCheck
            : ip.SetDevice(3, "PageSize", ip.SheetSize(ip.Peek(2), ip.Peek(1), ip.Peek())));
        Status("setpageparams", "nnni", static ip => ip.Peek().IntegerValue is not (0 or 1) ? PsError.RangeCheck
            : ip.SetDevice(4, "PageSize", ip.SheetSize(ip.Peek(3), ip.Peek(2), ip.Peek()), "PageOffset", ip.MakeArray([ip.Peek(1), PsObject.Integer(0)])));
        Status("pageparams", "", static ip => ip.PushAll(ip.Component("PageSize", 0), ip.Component("PageSize", 1), ip.Component("PageOffset", 0), PsObject.Integer(1)));
        Status("processcolors", "", static ip => ip.PushChecked(PsObject.Integer(Describe(ip.PageDeviceValue("ProcessColorModel")).TrimStart('/').Trim('(', ')') switch
        {
            "DeviceGray" => 1,
            "DeviceRGB" or "DeviceCMY" => 3,
            "DeviceN" => ip.PageDeviceValue("SeparationColorNames") is { Type: PsType.Array or PsType.PackedArray } names ? names.Length : 4,
            _ => 4,
        })));
        Status("firstside", "", static ip => ip.PushChecked(PsObject.Boolean(ip.OnFront())));
        Status("newsheet", "", static ip => ip.OnFront() ? PsError.None : ip.ShowPage(erase: true));
        Status("pagecount", "", static ip => ip.PushChecked(PsObject.Integer(ip.Device?.PageCount ?? 0)));
        Status("checkscreen", "nn", static ip =>
        {
            // Nothing is screened in a PDF, so the screen asked for is the one there would be, at any distance.
            return ip.PushChecked(PsObject.Real(10_000));
        });

        // Interpreter parameters (PLRM appendix C; supplement 3.1 and 3.2).
        Status("accuratescreens", "", static ip => ip.PushUserParameter("AccurateScreens"));
        Status("setaccuratescreens", "b", static ip => ip.TakeParameter(ip.userParameters, "AccurateScreens"));
        Status("jobtimeout", "", static ip => ip.PushUserParameter("JobTimeout"));
        Status("setjobtimeout", "i", static ip => ip.Peek().IntegerValue < 0 ? PsError.RangeCheck : ip.TakeParameter(ip.userParameters, "JobTimeout"));
        Status("defaulttimeouts", "", static ip => ip.PushAll(ip.SystemParameter("JobTimeout"), PsObject.Integer(0), ip.SystemParameter("WaitTimeout")));
        Status("setdefaulttimeouts", "iii", static ip =>
        {
            if (ip.Peek().IntegerValue < 0 || ip.Peek(1).IntegerValue < 0 || ip.Peek(2).IntegerValue < 0)
            {
                return PsError.RangeCheck;
            }

            ip.systemParameters["WaitTimeout"] = ip.Peek();
            ip.systemParameters["JobTimeout"] = ip.Peek(2);
            ip.Pop(3);
            return PsError.None;
        });
        Status("dosysstart", "", static ip => ip.PushChecked(PsObject.Boolean(ip.SystemParameter("StartupMode").IntegerValue != 0)));
        Status("setdosysstart", "b", static ip =>
        {
            ip.systemParameters["StartupMode"] = PsObject.Integer(ip.Peek().BooleanValue ? 1 : 0);
            ip.Pop(1);
            return PsError.None;
        });
        Status("printername", "s", static ip => ip.PrinterName());
        Status("setprintername", "s", static ip =>
        {
            ip.systemParameters["PrinterName"] = ip.MakeString(ip.Peek().StringSpan);
            ip.Pop(1);
            return PsError.None;
        });

        // No password is set, so any will do.
        Status("checkpassword", "*", static ip => ip.Peek().Type is PsType.String or PsType.Integer ? ip.ReplaceOne(PsObject.Boolean(true)) : PsError.TypeCheck);

        // Settings of parameters a PDF has no place for: the supplement says such an operator takes its operands and does nothing.
        Takes("setdoprinterrors", "b");
        Takes("setdostartpage", "b");
        Takes("setmanualfeed", "b");
        Takes("setpapertray", "i");
        Takes("setuserdiskpercent", "i");
        Takes("setsccinteractive", "iii");
        Takes("setsccbatch", "iii");
        Takes("initializedisk", "ii");
        Takes("setsoftwareiomode", "i");
        Takes("sethardwareiomode", "i");
        Status("userdiskpercent", "", static ip => ip.PushChecked(PsObject.Integer(0)));
        Status("hardwareiomode", "", static ip => ip.PushChecked(PsObject.Integer(0)));
        Status("softwareiomode", "", static ip => ip.PushChecked(PsObject.Integer(0)));
        Status("diskonline", "", static ip => ip.PushChecked(PsObject.Boolean(false)));
        Status("diskstatus", "", static ip => ip.PushAll(PsObject.Integer(0), PsObject.Integer(0)));
        Status("sccinteractive", "i", static ip =>
        {
            ip.Pop(1);
            return ip.PushAll(PsObject.Integer(0), PsObject.Integer(0));
        });
        Status("sccbatch", "i", static ip =>
        {
            if (ip.Peek().IntegerValue is not (9 or 25))
            {
                return PsError.RangeCheck;
            }

            ip.Pop(1);
            return ip.PushAll(PsObject.Integer(9600), PsObject.Integer(0));
        });

        // Storage devices, in systemdict: there are none.
        Define("devstatus", static ip => ip.Takes("s") is var e and not PsError.None ? e : ip.ReplaceOne(PsObject.Boolean(false)));
        Define("devmount", static ip => ip.Takes("s") is var e and not PsError.None ? e : PsError.UndefinedFileName);
        Define("devdismount", static ip => ip.Takes("s") is var e and not PsError.None ? e : PsError.UndefinedFileName);
        Define("devformat", static ip => ip.Takes("sii") is var e and not PsError.None ? e : PsError.UndefinedFileName);
        Define("devforall", static ip =>
        {
            PsError e = ip.Takes("ps");
            if (e == PsError.None)
            {
                ip.Pop(2);
            }

            return e;
        });

        // PLRM 8.2, showpage: the number of copies when NumCopies is null. A PDF holds one of each page.
        UserDict.Entries[NameObject("#copies")] = PsObject.Integer(1);
    }

    private void Status(string name, string takes, Func<PostScriptInterpreter, PsError> run)
    {
        StatusDict.Entries[NameObject(name)] = PsObject.Operator(new PsOperator(Names.Get(name), takes.Length == 0 ? run : ip =>
        {
            PsError error = ip.Takes(takes);
            return error != PsError.None ? error : run(ip);
        }));
    }

    private void Takes(string name, string takes)
    {
        int count = takes.Length;
        Status(name, takes, ip =>
        {
            ip.Pop(count);
            return PsError.None;
        });
    }

    private void PaperName(string name, Func<PostScriptInterpreter, PsError> run)
    {
        Status(name, "", run);
        UserDict.Entries[NameObject(name)] = StatusDict.Entries[NameObject(name)];
    }

    /// <summary>Checks the operands, given bottom to top: b a boolean, i an integer, n a number, s a string, p a procedure, * anything.</summary>
    private PsError Takes(string kinds)
    {
        if (operandCount < kinds.Length)
        {
            return PsError.StackUnderflow;
        }

        for (int i = 0; i < kinds.Length; i++)
        {
            PsObject o = Peek(i);
            bool fits = kinds[^(i + 1)] switch
            {
                'b' => o.Type == PsType.Boolean,
                'i' => o.Type == PsType.Integer,
                'n' => o.IsNumber,
                's' => o.Type == PsType.String,
                'p' => IsProcedure(o),
                _ => true,
            };
            if (!fits)
            {
                return PsError.TypeCheck;
            }

            if (o.Type == PsType.String && o.Access >= PsAccess.ExecuteOnly)
            {
                return PsError.InvalidAccess;
            }
        }

        return PsError.None;
    }

    private PsError PushAll(params ReadOnlySpan<PsObject> values)
    {
        if (!HasRoom(values.Length))
        {
            return PsError.StackOverflow;
        }

        foreach (PsObject value in values)
        {
            Push(value);
        }

        return PsError.None;
    }

    private PsObject PageDeviceEntry(string key) => PageDeviceOf(graphics).Entries.Entries[NameObject(key)];

    private PsObject Component(string key, int index) => PageDeviceEntry(key).ArraySpan[index];

    /// <summary>The sheet of <c>setpage</c> and <c>setpageparams</c>: the width and height change places at orientation 0, where they are across and along the film.</summary>
    private PsObject SheetSize(in PsObject width, in PsObject height, in PsObject orientation)
    {
        return orientation.IntegerValue == 0 ? MakeArray([height, width]) : MakeArray([width, height]);
    }

    /// <summary>Whether the page is the front of a sheet: each is, unless the job prints on both sides.</summary>
    private bool OnFront()
    {
        return PageDeviceValue("Duplex") is not { Type: PsType.Boolean, BooleanValue: true } || PageDeviceOf(graphics).ShowPageCount % 2 == 0;
    }

    /// <summary><c>setpagedevice</c> with one or two parameters, in place of <paramref name="operands"/> operands.</summary>
    private PsError SetDevice(int operands, string key, PsObject value, string? key2 = null, PsObject value2 = default)
    {
        PsObject[] taken = new PsObject[operands];
        for (int i = 0; i < operands; i++)
        {
            taken[i] = Peek(operands - 1 - i);
        }

        PsObject request = NewDictionary(2);
        request.AsDictionary.Entries[NameObject(key)] = value;
        if (key2 is not null)
        {
            request.AsDictionary.Entries[NameObject(key2)] = value2;
        }

        Pop(operands);
        return Request(request, taken);
    }

    private PsError Request(in PsObject request, ReadOnlySpan<PsObject> taken)
    {
        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        int depth = operandCount;
        Push(request);
        PsError error = SetPageDevice();
        if (error != PsError.None && operandCount == depth + 1 && Peek().Reference == request.Reference && HasRoom(taken.Length))
        {
            // The operands are back for the error handler, as for an operator that did nothing.
            Pop(1);
            foreach (PsObject o in taken)
            {
                Push(o);
            }
        }

        return error;
    }

    /// <summary>A page size name: PageSize, the box it may paint, and the policy the supplement gives (7 takes any size, 0 asks for the tray).</summary>
    private PsError SetPaper(double width, double height, bool margin, bool tray = false)
    {
        PsObject request = NewDictionary(3), policies = NewDictionary(1);
        policies.AsDictionary.Entries[NameObject("PageSize")] = PsObject.Integer(tray ? 0 : 7);
        PsDictionary d = request.AsDictionary;
        d.Entries[NameObject("PageSize")] = MakeArray([Number(width), Number(height)]);
        d.Entries[NameObject("ImagingBBox")] = margin ? MakeArray([PsObject.Integer(25), PsObject.Integer(25), Number(width - 25), Number(height - 25)]) : PsObject.Null;
        d.Entries[NameObject("Policies")] = policies;
        return Request(request, []);

        static PsObject Number(double value) => value == Math.Floor(value) ? PsObject.Integer((int)value) : PsObject.Real(value);
    }

    private PsObject SystemParameter(string key)
    {
        return systemParameters.TryGetValue(key, out PsObject given) ? given : PsObject.Integer((int)SystemParameterDefaults[key]);
    }

    private PsError PushUserParameter(string key)
    {
        return PushChecked(GetDictionaryValue(Parameters(userParameters, UserParameterDefaults(limits)).AsDictionary, key)!.Value);
    }

    private PsError TakeParameter(Dictionary<string, PsObject> parameters, string key)
    {
        parameters[key] = Peek();
        Pop(1);
        return PsError.None;
    }

    private PsError PrinterName()
    {
        PsObject into = Peek();
        if (into.Access >= PsAccess.ReadOnly)
        {
            return PsError.InvalidAccess;
        }

        ReadOnlySpan<byte> name = systemParameters.TryGetValue("PrinterName", out PsObject given) && given.Type == PsType.String && given.Length > 0 ? given.StringSpan : "Egap"u8;
        if (name.Length > into.Length)
        {
            return PsError.RangeCheck;
        }

        name.CopyTo(into.StringSpan);
        return ReplaceOne(into.Interval(0, name.Length));
    }

    /// <summary>The names in statusdict that are user parameters under another name: each shows what was last set as the other.</summary>
    private void TakeJobNames()
    {
        if (GetDictionaryValue(StatusDict, "jobname") is { Type: PsType.String, Access: < PsAccess.ExecuteOnly } name)
        {
            userParameters["JobName"] = name;
        }

        if (GetDictionaryValue(StatusDict, "waittimeout") is { Type: PsType.Integer } wait)
        {
            userParameters["WaitTimeout"] = wait;
        }
    }

    private PsError SetUserParameters()
    {
        TakeJobNames();
        PsError error = SetParameters(userParameters, UserParameterDefaults(limits));
        if (error == PsError.None)
        {
            PutDictionaryValue(StatusDict, "jobname", userParameters.TryGetValue("JobName", out PsObject name) ? name : MakeString(""));
            PutDictionaryValue(StatusDict, "waittimeout", userParameters.TryGetValue("WaitTimeout", out PsObject wait) ? wait : PsObject.Integer(0));
        }

        return error;
    }
}
