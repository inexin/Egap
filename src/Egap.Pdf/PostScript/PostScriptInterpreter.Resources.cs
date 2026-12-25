namespace Egap.Pdf.PostScript;

/// <summary>
/// Named resources (PLRM 3.9 and 8.2 <c>defineresource</c>, <c>undefineresource</c>, <c>findresource</c>,
/// <c>resourcestatus</c>, <c>resourceforall</c>): instances live in VM, local and global apart, in a dictionary per
/// category under two roots, so <c>save</c> and <c>restore</c> treat local definitions as they treat any other local
/// object. There is no external storage: a resource is one the program defined, a font <c>findfont</c> stands in for,
/// one of the standard encodings, or an instance of an implicit category (PLRM table 3.9).
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The regular categories (PLRM table 3.8) and the type their instances must have; null for any.</summary>
    private static readonly Dictionary<string, PsType[]?> RegularCategories = new(StringComparer.Ordinal)
    {
        ["Category"] = [PsType.Dictionary],
        ["Generic"] = null,
        ["Font"] = [PsType.Dictionary],
        ["CIDFont"] = [PsType.Dictionary],
        ["CMap"] = [PsType.Dictionary],
        ["FontSet"] = [PsType.Dictionary],
        ["Encoding"] = [PsType.Array, PsType.PackedArray],
        ["Form"] = [PsType.Dictionary],
        ["Pattern"] = [PsType.Dictionary],
        ["ProcSet"] = [PsType.Dictionary],
        ["ColorSpace"] = [PsType.Array, PsType.PackedArray],
        ["Halftone"] = [PsType.Dictionary],
        ["ColorRendering"] = [PsType.Dictionary],
        ["IdiomSet"] = [PsType.Dictionary],
        ["InkParams"] = [PsType.Dictionary],
        ["TrapParams"] = [PsType.Dictionary],
        ["OutputDevice"] = [PsType.Dictionary],
        ["ControlLanguage"] = [PsType.Dictionary],
        ["Localization"] = [PsType.Dictionary],
        ["PDL"] = [PsType.Dictionary],
        ["HWOptions"] = [PsType.Dictionary],
    };

    /// <summary>The implicit categories (PLRM table 3.9) and the instances this interpreter has.</summary>
    private static readonly Dictionary<string, string[]> ImplicitCategories = new(StringComparer.Ordinal)
    {
        ["Filter"] = [.. Filters.Names.Keys],
        ["ColorSpaceFamily"] = ["DeviceGray", "DeviceRGB", "DeviceCMYK", "CIEBasedA", "CIEBasedABC", "CIEBasedDEF", "CIEBasedDEFG", "Indexed", "Separation", "DeviceN", "Pattern"],
        ["Emulator"] = [],
        ["IODevice"] = ["%stdin", "%stdout", "%stderr", "%lineedit", "%statementedit"],
        ["ColorRenderingType"] = ["1"],
        ["FMapType"] = ["2", "3", "4", "5", "6", "7", "8", "9"],
        ["FontType"] = ["0", "1", "2", "3", "9", "10", "11", "32", "42"],
        ["FormType"] = ["1"],
        ["HalftoneType"] = ["1", "2", "3", "4", "5", "6", "10", "16"],
        ["ImageType"] = ["1", "3", "4"],
        ["PatternType"] = ["1", "2"],
        ["FunctionType"] = ["0", "2", "3", "4"],
        ["ShadingType"] = ["1", "2", "3", "4", "5", "6", "7"],
        ["TrappingType"] = [],
    };

    private static readonly string[] StandardEncodingNames = ["StandardEncoding", "ISOLatin1Encoding"];

    /// <summary>Category name to instance dictionary, in global VM and in local VM.</summary>
    private PsDictionary resourcesGlobal = null!, resourcesLocal = null!;

    private void InstallResourceOperators()
    {
        bool global = GlobalAllocation;
        GlobalAllocation = true;
        resourcesGlobal = NewDictionary(64).AsDictionary;
        GlobalAllocation = false;
        resourcesLocal = NewDictionary(64).AsDictionary;
        GlobalAllocation = global;

        Define("defineresource", static ip => ip.DefineResource());
        Define("undefineresource", static ip => ip.UndefineResource());
        Define("findresource", static ip => ip.FindResource());
        Define("resourcestatus", static ip => ip.ResourceStatus());
        Define("resourceforall", static ip => ip.ResourceForAll());
    }

    /// <summary>The checks the resource operators share: the category operand is a name of a category that exists.</summary>
    private PsError CheckCategory(in PsObject category, out string name)
    {
        name = "";
        if (category.Type != PsType.Name)
        {
            return PsError.TypeCheck;
        }

        name = category.AsName.ToString();
        return CategoryExists(name) ? PsError.None : PsError.Undefined;
    }

    private bool CategoryExists(string name)
    {
        return RegularCategories.ContainsKey(name) || ImplicitCategories.ContainsKey(name) || DefinedInstance("Category", NameObject(name), out _);
    }

    /// <summary>The instance dictionary of a category under a root, made in that root's VM when <paramref name="create"/>.</summary>
    private PsDictionary? Instances(bool global, string category, bool create)
    {
        PsDictionary root = global ? resourcesGlobal : resourcesLocal;
        PsObject key = NameObject(category);
        if (root.Entries.TryGetValue(key, out PsObject found))
        {
            return found.AsDictionary;
        }

        if (!create)
        {
            return null;
        }

        bool mode = GlobalAllocation;
        GlobalAllocation = global;
        PsObject made = NewDictionary(16);
        GlobalAllocation = mode;
        Store(root, key, made);
        return made.AsDictionary;
    }

    /// <summary>
    /// An instance defined in VM: local first, then global, in local allocation mode; only global in global mode (PLRM 8.2,
    /// <c>findresource</c>).
    /// </summary>
    private bool DefinedInstance(string category, in PsObject key, out PsObject instance)
    {
        PsObject k = Key(key);
        if (!GlobalAllocation && Instances(false, category, false) is { } local && local.Entries.TryGetValue(k, out instance))
        {
            return true;
        }

        if (Instances(true, category, false) is { } global && global.Entries.TryGetValue(k, out instance))
        {
            return true;
        }

        instance = PsObject.Null;
        return false;
    }

    /// <summary>The instance types a category takes, or null for any; a category the program defined takes any.</summary>
    private static PsType[]? InstanceTypes(string category)
    {
        return RegularCategories.TryGetValue(category, out PsType[]? types) ? types : null;
    }

    private PsError DefineResource()
    {
        if (operandCount < 3)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckCategory(Peek(), out string category);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject key = Peek(2), instance = Peek(1);
        error = CheckKey(key);
        if (error != PsError.None)
        {
            return error;
        }

        if (ImplicitCategories.ContainsKey(category))
        {
            // Implicit categories hold what the interpreter has; programs cannot add to them.
            return PsError.InvalidAccess;
        }

        if (InstanceTypes(category) is { } types && Array.IndexOf(types, instance.Type) < 0)
        {
            return PsError.TypeCheck;
        }

        if (GlobalAllocation && IsLocal(instance))
        {
            return PsError.InvalidAccess;
        }

        if (category is "Font" or "CIDFont")
        {
            error = PrepareFont(instance.AsDictionary, category == "CIDFont");
            if (error != PsError.None)
            {
                return error;
            }
        }

        // The instance is made read-only unless its access is already restricted (PLRM 8.2, defineresource).
        instance = ReadOnlyInstance(instance);
        if (GlobalAllocation)
        {
            if (Instances(false, category, false) is { } local)
            {
                Undefine(local, key);
            }
        }

        error = Store(Instances(GlobalAllocation, category, true)!, key, instance);
        if (error != PsError.None)
        {
            return error;
        }

        if (category == "Font")
        {
            RegisterFont(key, instance);
        }

        Pop(3);
        Push(instance);
        return PsError.None;
    }

    private PsObject ReadOnlyInstance(PsObject instance)
    {
        switch (instance.Type)
        {
            case PsType.Dictionary:
                if (instance.AsDictionary.Access == PsAccess.Unlimited)
                {
                    BeforeWrite(instance.AsDictionary);
                    instance.AsDictionary.Access = PsAccess.ReadOnly;
                }

                return instance;
            case PsType.Array or PsType.PackedArray or PsType.String:
                return instance.Access == PsAccess.Unlimited ? instance.WithAccess(PsAccess.ReadOnly) : instance;
            default:
                return instance;
        }
    }

    private PsError UndefineResource()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckCategory(Peek(), out string category);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject key = Peek(1);
        error = CheckKey(key);
        if (error != PsError.None)
        {
            return error;
        }

        if (Instances(false, category, false) is { } local)
        {
            Undefine(local, key);
        }

        if (GlobalAllocation && Instances(true, category, false) is { } global)
        {
            Undefine(global, key);
        }

        if (category == "Font")
        {
            UnregisterFont(key);
        }

        Pop(2);
        return PsError.None;
    }

    private PsError FindResource()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckCategory(Peek(), out string category);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject key = Peek(1);
        error = CheckKey(key);
        if (error != PsError.None)
        {
            return error;
        }

        if (DefinedInstance(category, key, out PsObject instance) || ExternalInstance(category, key, out instance))
        {
            Pop(2);
            Push(instance);
            return PsError.None;
        }

        if (category == "Font")
        {
            Pop(1);
            return FindFont();
        }

        return PsError.UndefinedResource;
    }

    /// <summary>A resource this interpreter has without a definition: a standard encoding, a category, an implicit instance.</summary>
    private bool ExternalInstance(string category, in PsObject key, out PsObject instance)
    {
        instance = PsObject.Null;
        if (key.Type is not (PsType.Name or PsType.String or PsType.Integer))
        {
            return false;
        }

        string name = key.Type switch
        {
            PsType.Name => key.AsName.ToString(),
            PsType.Integer => key.IntegerValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => System.Text.Encoding.Latin1.GetString(key.StringSpan),
        };
        switch (category)
        {
            case "Encoding" when name is "StandardEncoding" or "ISOLatin1Encoding":
                instance = name == "StandardEncoding" ? standardEncoding : isoLatin1Encoding;
                return true;
            case "ProcSet" when FontProcSet(name, out instance):
                return true;
            case "ColorRendering" when name == "DefaultColorRendering":
                instance = DefaultColorRendering();
                return true;
            case "CMap" when Egap.Pdf.Fonts.PredefinedCMaps.Get(name) is { } predefined:
                instance = PredefinedCMapDictionary(name, predefined);
                return true;
            case "Category" when RegularCategories.ContainsKey(name) || ImplicitCategories.ContainsKey(name):
                instance = CategoryDictionary(name);
                return true;
        }

        if (ImplicitCategories.TryGetValue(category, out string[]? names) && Array.IndexOf(names, name) >= 0 && (key.Type == PsType.Integer) == char.IsAsciiDigit(name[0]))
        {
            // An implicit instance is the key itself (PLRM 3.9.2): a number for the numbered categories.
            instance = int.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n)
                ? PsObject.Integer(n) : NameObject(name);
            return true;
        }

        return false;
    }

    /// <summary>A built-in category's implementation dictionary: its Category name and, for regular ones, InstanceType.</summary>
    private PsObject CategoryDictionary(string name)
    {
        bool mode = GlobalAllocation;
        GlobalAllocation = true;
        PsObject made = NewDictionary(4);
        GlobalAllocation = mode;
        made.AsDictionary.Entries[NameObject("Category")] = NameObject(name);
        if (InstanceTypes(name) is { Length: > 0 } types)
        {
            made.AsDictionary.Entries[NameObject("InstanceType")] = NameObject(TypeNames[(int)types[0]]);
        }

        made.AsDictionary.Access = PsAccess.ReadOnly;
        return made;
    }

    private PsError ResourceStatus()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckCategory(Peek(), out string category);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject key = Peek(1);
        error = CheckKey(key);
        if (error != PsError.None)
        {
            return error;
        }

        if (!HasRoom(1))
        {
            return PsError.StackOverflow;
        }

        Pop(2);
        if (DefinedInstance(category, key, out _))
        {
            Push(PsObject.Integer(0));
            Push(PsObject.Integer(-1));
            Push(PsObject.Boolean(true));
        }
        else if (ExternalInstance(category, key, out _))
        {
            // Built-in categories and implicit instances are in VM already (status 0); encodings would be loaded (2).
            bool resident = category == "Category" || ImplicitCategories.ContainsKey(category);
            Push(PsObject.Integer(resident ? 0 : 2));
            Push(PsObject.Integer(resident ? -1 : 0));
            Push(PsObject.Boolean(true));
        }
        else
        {
            Push(PsObject.Boolean(false));
        }

        return PsError.None;
    }

    /// <summary>
    /// <c>resourceforall</c>: the matching keys, each copied into the scratch string by <c>cvs</c>, then the procedure, run as
    /// the body of a loop that runs once, so <c>exit</c> ends the enumeration.
    /// </summary>
    private PsError ResourceForAll()
    {
        if (operandCount < 4)
        {
            return PsError.StackUnderflow;
        }

        PsError error = CheckCategory(Peek(), out string category);
        if (error != PsError.None)
        {
            return error;
        }

        PsObject template = Peek(3), procedure = Peek(2), scratch = Peek(1);
        if (template.Type != PsType.String || scratch.Type != PsType.String || !IsProcedure(procedure))
        {
            return PsError.TypeCheck;
        }

        if (template.Access >= PsAccess.ExecuteOnly || scratch.Access != PsAccess.Unlimited)
        {
            return PsError.InvalidAccess;
        }

        string pattern = System.Text.Encoding.Latin1.GetString(template.StringSpan);
        List<PsObject> keys = [];
        HashSet<PsObject> seen = new(PsKeyComparer.Instance);
        foreach (bool global in GlobalAllocation ? [true] : new[] { false, true })
        {
            if (Instances(global, category, false) is { } instances)
            {
                foreach (PsObject key in instances.Entries.Keys)
                {
                    if (seen.Add(key))
                    {
                        keys.Add(key);
                    }
                }
            }
        }

        if (ImplicitCategories.TryGetValue(category, out string[]? implicitNames))
        {
            // The numbered categories' instances are integers, which resourceforall passes as they are.
            keys.AddRange(implicitNames.Select(n => int.TryParse(n, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int i)
                ? PsObject.Integer(i) : NameObject(n)).Where(seen.Add));
        }
        else if (category == "Category")
        {
            keys.AddRange(RegularCategories.Keys.Concat(ImplicitCategories.Keys).Select(n => NameObject(n)).Where(seen.Add));
        }
        else if (category == "Encoding")
        {
            keys.AddRange(StandardEncodingNames.Select(n => NameObject(n)).Where(seen.Add));
        }
        else if (category is "ProcSet" or "ColorRendering")
        {
            string[] own = category == "ProcSet" ? ["BitmapFontInit", "CIDInit", "ColorRendering", "FontSetInit", "Trapping"] : ["DefaultColorRendering"];
            keys.AddRange(own.Select(n => NameObject(n)).Where(seen.Add));
        }

        PsObject cvs = SystemOperator("cvs"), exec = SystemOperator("exec");
        // The template is read once; each key is then matched against it.
        Charge(pattern.Length);
        if (CheckRoom(pattern.Length * 8L) != PsError.None)
        {
            return PsError.LimitCheck;
        }

        List<(char C, bool Literal)> tokens = Tokens(pattern);
        List<PsObject> body = [];
        foreach (PsObject key in keys)
        {
            if (key.Type is PsType.Name or PsType.String)
            {
                string text = key.Type == PsType.Name ? key.AsName.ToString() : System.Text.Encoding.Latin1.GetString(key.StringSpan);
                Charge((long)text.Length * Math.Min(tokens.Count, text.Length) / 256);
                if (!Matches(tokens, text))
                {
                    continue;
                }

                body.Add(key.Type == PsType.Name ? key.WithExecutable(false) : key);
                body.Add(scratch);
                body.Add(cvs);
            }
            else if (pattern == "*")
            {
                body.Add(key);
            }
            else
            {
                continue;
            }

            body.Add(procedure);
            body.Add(exec);
        }

        body.Add(SystemOperator("exit"));
        Allocate(body.Count * 24L);
        Charge(body.Count);
        PsObject loop = MakeArray(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(body)).WithExecutable(true);
        error = PushFrame(new ExecFrame { Kind = FrameKind.Loop, Proc = loop });
        if (error == PsError.None)
        {
            Pop(4);
        }

        return error;
    }

    private static List<(char C, bool Literal)> Tokens(string pattern)
    {
        List<(char C, bool Literal)> tokens = new(pattern.Length);
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '\\' && i + 1 < pattern.Length)
            {
                tokens.Add((pattern[++i], true));
            }
            else
            {
                tokens.Add((pattern[i], false));
            }
        }

        return tokens;
    }

    /// <summary>
    /// The template match of <c>resourceforall</c>: <c>*</c> any run, <c>?</c> one character, <c>\</c> a literal. Greedy
    /// with one backtrack point, so it takes time in proportion to the lengths' product at worst.
    /// </summary>
    private static bool Matches(List<(char C, bool Literal)> tokens, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < tokens.Count && !tokens[p].Literal && tokens[p].C == '*')
            {
                star = p++;
                mark = t;
            }
            else if (p < tokens.Count && ((!tokens[p].Literal && tokens[p].C == '?') || tokens[p].C == text[t]))
            {
                p++;
                t++;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < tokens.Count && !tokens[p].Literal && tokens[p].C == '*')
        {
            p++;
        }

        return p == tokens.Count;
    }
}
