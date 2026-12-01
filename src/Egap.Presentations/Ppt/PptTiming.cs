using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>
/// A slide's animations as PowerPoint 2002 and later store them ([MS-PPT] 2.8.15 ExtTimeNodeContainer and 2.8.4
/// BuildListContainer, in the slide's <c>___PPT10</c> binary tag, 2.5.24), made PresentationML's <c>p:timing</c>: the time
/// node tree with its conditions, iterations and behaviors (set, effect, animate, motion, rotation, scale, color, command,
/// media), and the paragraph and chart builds. Targets are the shapes' new ids by their spid; a behavior whose target is not
/// a shape of the slide is left out.
/// </summary>
internal sealed class PptTiming(PptPart part)
{
    private const int MaxDepth = 64;

    private const int ExtTimeNode = 0xF144;
    private const int SubEffect = 0xF145;
    private const int TimeNodeAtom = 0xF127;
    private const int ConditionContainer = 0xF125;
    private const int ConditionAtom = 0xF128;
    private const int ModifierAtom = 0xF129;
    private const int PropertyList = 0xF13D;
    private const int Variant = 0xF142;
    private const int VisualElement = 0xF13C;
    private const int IterateData = 0xF140;
    private const int SequenceData = 0xF141;
    private const int BehaviorContainer = 0xF12A;
    private const int StringList = 0xF13E;
    private const int ValueList = 0xF13F;
    private const int ValueAtom = 0xF143;
    private const int VisualPage = 0x2B01;
    private const int VisualShape = 0x2AFB;

    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace A = PptxNames.A;

    private int nodeId;

    /// <summary>The slide's <c>p:timing</c>, or null when it has no time node tree.</summary>
    public XElement? Timing(PptRecord slide)
    {
        PptRecord tag = Ppt10(slide);
        PptRecord root = tag.Child(ExtTimeNode);
        if (root.IsEmpty || Node(root, 0) is not { } node)
        {
            return null;
        }

        XElement timing = new(P + "timing", new XElement(P + "tnLst", node));
        if (Builds(tag.Child(0x2B02)) is { } builds)
        {
            timing.Add(builds);
        }

        return timing;
    }

    /// <summary>
    /// The data of the slide's <c>___PPT10</c> tag (SlideProgTagsContainer, SlideProgBinaryTagContainer, then a CString with
    /// the tag's name and the BinaryTagDataBlob), read as a container; empty when the slide has none.
    /// </summary>
    private static PptRecord Ppt10(PptRecord slide)
    {
        foreach (PptRecord tag in slide.Child(0x1388).All(0x138A))
        {
            if (tag.Child(PptTypes.CString) is { IsEmpty: false } name && name.Utf16().TrimEnd('\0') == "___PPT10"
                && tag.Child(0x138B) is { IsEmpty: false } blob)
            {
                return new PptRecord(blob.Data, blob.Start, 0xF, blob.Instance, blob.Type, blob.Length);
            }
        }

        return default;
    }

    /// <summary>A time node (ExtTimeNodeContainer or SubEffectContainer) as <c>p:par</c>, <c>p:seq</c>, a behavior or a media node.</summary>
    private XElement? Node(PptRecord container, int depth)
    {
        part.Reader.Count();
        PptRecord atom = container.Child(TimeNodeAtom);
        if (depth > MaxDepth || atom.IsEmpty)
        {
            return null;
        }

        Dictionary<int, PptRecord> properties = Properties(container.Child(PropertyList));
        XElement cTn = Common(container, atom, properties, depth);
        int type = atom.S32(8);
        switch (type)
        {
            case 0:
                return new XElement(P + "par", cTn);
            case 1:
                XElement seq = new(P + "seq");
                PptRecord sequence = container.Child(SequenceData);
                uint flags = sequence.U32(16);
                if ((flags & 0x1) != 0)
                {
                    seq.Add(new XAttribute("concurrent", sequence.S32(0) == 1 ? "1" : "0"));
                }

                if ((flags & 0x4) != 0)
                {
                    seq.Add(new XAttribute("prevAc", sequence.S32(8) == 1 ? "skipTimed" : "none"));
                }

                if ((flags & 0x2) != 0)
                {
                    seq.Add(new XAttribute("nextAc", sequence.S32(4) == 1 ? "seek" : "none"));
                }

                seq.Add(cTn, Conditions(container, "prevCondLst", 4), Conditions(container, "nextCondLst", 3));
                return seq;
            case 3:
                return Behavior(container, cTn);
            case 4:
                return Media(container, cTn, properties);
            default:
                return null;
        }
    }

    /// <summary>The node's <c>p:cTn</c>: its id, timing and preset attributes, conditions, iteration and children.</summary>
    private XElement Common(PptRecord container, PptRecord atom, Dictionary<int, PptRecord> properties, int depth)
    {
        XElement cTn = new(P + "cTn", new XAttribute("id", ++nodeId));
        if (Int(properties, 0x09) is int presetId)
        {
            cTn.Add(new XAttribute("presetID", presetId));
        }

        if (Int(properties, 0x0B) is int effectType && effectType switch
        {
            1 => "entr",
            2 => "exit",
            3 => "emph",
            4 => "path",
            5 => "verb",
            6 => "mediacall",
            _ => null,
        } is { } presetClass)
        {
            cTn.Add(new XAttribute("presetClass", presetClass));
        }

        if (Int(properties, 0x0A) is int direction)
        {
            cTn.Add(new XAttribute("presetSubtype", direction));
        }

        uint flags = atom.U32(28);
        if ((flags & 0x10) != 0)
        {
            int duration = atom.S32(24);
            cTn.Add(new XAttribute("dur", duration < 0 ? "indefinite" : duration.ToString(CultureInfo.InvariantCulture)));
        }

        foreach (PptRecord modifier in container.All(ModifierAtom))
        {
            float value = BitConverter.Int32BitsToSingle(modifier.S32(4));
            if (!float.IsFinite(value) || value < 0 || value > 1e6)
            {
                continue;
            }

            (string? name, long amount) = modifier.S32(0) switch
            {
                0 => ("repeatCount", (long)Math.Round(value * 1000)),
                1 => ("repeatDur", (long)Math.Round(value)),
                2 => ("spd", (long)Math.Round(value * 100000)),
                3 => ("accel", (long)Math.Round(Math.Min(value, 1) * 100000)),
                4 => ("decel", (long)Math.Round(Math.Min(value, 1) * 100000)),
                5 => ("autoRev", value != 0 ? 1 : 0),
                _ => (null, 0),
            };
            if (name is not null && cTn.Attribute(name) is null)
            {
                cTn.Add(new XAttribute(name, amount));
            }
        }

        if ((flags & 0x2) != 0 && atom.S32(4) switch { 1 => "always", 2 => "whenNotActive", 0 or 3 => "never", _ => null } is { } restart)
        {
            cTn.Add(new XAttribute("restart", restart));
        }

        if ((flags & 0x1) != 0 && atom.S32(12) switch { 0 => "hold", 3 => "freeze", 1 or 4 => "remove", 2 => "transition", _ => null } is { } fill)
        {
            cTn.Add(new XAttribute("fill", fill));
        }

        if (String(properties, 0x10) is { Length: > 0 } timeFilter)
        {
            cTn.Add(new XAttribute("tmFilter", timeFilter));
        }

        if (String(properties, 0x11) is { Length: > 0 } eventFilter)
        {
            cTn.Add(new XAttribute("evtFilter", eventFilter));
        }

        if (Int(properties, 0x02) == 1)
        {
            cTn.Add(new XAttribute("display", "0"));
        }

        if (Int(properties, 0x05) == 2)
        {
            cTn.Add(new XAttribute("masterRel", "sameClick"));
        }

        if (Int(properties, 0x13) is int group)
        {
            cTn.Add(new XAttribute("grpId", group));
        }

        if (Bool(properties, 0x0D) == true)
        {
            cTn.Add(new XAttribute("afterEffect", "1"));
        }

        if (Int(properties, 0x14) is int nodeType && nodeType switch
        {
            1 => "clickEffect",
            2 => "withEffect",
            3 => "afterEffect",
            4 => "mainSeq",
            5 => "interactiveSeq",
            6 => "clickPar",
            7 => "withGroup",
            8 => "afterGroup",
            9 => "tmRoot",
            _ => null,
        } is { } type)
        {
            cTn.Add(new XAttribute("nodeType", type));
        }

        if (Bool(properties, 0x15) == true)
        {
            cTn.Add(new XAttribute("nodePh", "1"));
        }

        // A sequence's next and previous conditions belong to its p:seq.
        cTn.Add(Conditions(container, "stCondLst", 1), Conditions(container, "endCondLst", 2));

        if (container.All(ConditionContainer).FirstOrDefault(c => c.Instance == 5) is { IsEmpty: false } endSync && Condition(endSync, "endSync") is { } sync)
        {
            cTn.Add(sync);
        }

        if (Iterate(container.Child(IterateData)) is { } iterate)
        {
            cTn.Add(iterate);
        }

        XElement children = new(P + "childTnLst");
        foreach (PptRecord child in container.All(ExtTimeNode))
        {
            children.Add(Node(child, depth + 1));
        }

        if (children.HasElements)
        {
            cTn.Add(children);
        }

        XElement subs = new(P + "subTnLst");
        foreach (PptRecord child in container.All(SubEffect))
        {
            subs.Add(Node(child, depth + 1));
        }

        if (subs.HasElements)
        {
            cTn.Add(subs);
        }

        return cTn;
    }

    /// <summary>The conditions of an instance (the record's instance: 1 begin, 2 end, 3 next, 4 previous, 5 end sync) as a list, or null when it has none.</summary>
    private XElement? Conditions(PptRecord container, string name, int instance)
    {
        XElement list = new(P + name);
        foreach (PptRecord condition in container.All(ConditionContainer))
        {
            if (condition.Instance == instance && Condition(condition, "cond") is { } cond)
            {
                list.Add(cond);
            }
        }

        return list.HasElements ? list : null;
    }

    /// <summary>A TimeConditionContainer as a condition: its event, delay and trigger (a shape or the slide, a time node, or all children).</summary>
    private XElement? Condition(PptRecord container, string name)
    {
        PptRecord atom = container.Child(ConditionAtom);
        if (atom.IsEmpty)
        {
            return null;
        }

        XElement cond = new(P + name);
        if (atom.S32(4) switch
        {
            1 => "onBegin",
            3 => "begin",
            4 => "end",
            5 => "onClick",
            7 => "onMouseOver",
            9 => "onNext",
            10 => "onPrev",
            11 => "onStopAudio",
            _ => null,
        } is { } trigger)
        {
            cond.Add(new XAttribute("evt", trigger));
        }

        int delay = atom.S32(12);
        cond.Add(new XAttribute("delay", delay < 0 ? "indefinite" : delay.ToString(CultureInfo.InvariantCulture)));
        switch (atom.S32(0))
        {
            case 1:
                if (Target(container.Child(VisualElement)) is not { } target)
                {
                    return null;
                }

                cond.Add(target);
                break;
            case 2:
                cond.Add(new XElement(P + "tn", new XAttribute("val", atom.U32(8))));
                break;
            case 3:
                cond.Add(new XElement(P + "rtn", new XAttribute("val", "all")));
                break;
        }

        return cond;
    }

    /// <summary>A TimeIterateDataAtom as <c>p:iterate</c>: by element, word or letter, with an absolute or relative interval.</summary>
    private static XElement? Iterate(PptRecord atom)
    {
        if (atom.IsEmpty)
        {
            return null;
        }

        uint flags = atom.U32(16);
        XElement iterate = new(P + "iterate");
        if ((flags & 0x2) != 0 && atom.S32(4) switch { 1 => "wd", 2 => "lt", _ => null } is { } type)
        {
            iterate.Add(new XAttribute("type", type));
        }

        if ((flags & 0x1) != 0 && atom.S32(8) == 0)
        {
            iterate.Add(new XAttribute("backwards", "1"));
        }

        long interval = atom.U32(0);
        iterate.Add((flags & 0x8) != 0 && atom.S32(12) == 1
            ? new XElement(P + "tmPct", new XAttribute("val", Math.Min(interval * 100, 100000)))
            : new XElement(P + "tmAbs", new XAttribute("val", interval)));
        return iterate;
    }

    /// <summary>A behavior node: the one behavior container it holds, as the matching PresentationML element.</summary>
    private XElement? Behavior(PptRecord container, XElement cTn)
    {
        foreach (PptRecord child in container.Children())
        {
            switch (child.Type)
            {
                case 0xF12B:
                    return Animate(child, cTn);
                case 0xF12C:
                    return Color(child, cTn);
                case 0xF12D:
                    return Effect(child, cTn);
                case 0xF12E:
                    return Motion(child, cTn);
                case 0xF12F:
                    return Rotation(child, cTn);
                case 0xF130:
                    return Scale(child, cTn);
                case 0xF131:
                    return Set(child, cTn);
                case 0xF132:
                    return Command(child, cTn);
            }
        }

        return null;
    }

    /// <summary>A TimeBehaviorContainer as <c>p:cBhvr</c> (additive, the node, the target and the attribute names), or null without a target.</summary>
    private XElement? BehaviorOf(PptRecord behavior, XElement cTn)
    {
        PptRecord atom = behavior.Child(BehaviorContainer).Child(0xF133);
        PptRecord container = behavior.Child(BehaviorContainer);
        if (Target(container.Child(VisualElement)) is not { } target)
        {
            return null;
        }

        XElement cBhvr = new(P + "cBhvr");
        uint flags = atom.U32(0);
        if ((flags & 0x1) != 0)
        {
            cBhvr.Add(new XAttribute("additive", atom.S32(4) == 1 ? "sum" : "repl"));
        }

        cBhvr.Add(cTn, target);
        if ((flags & 0x4) != 0)
        {
            XElement names = new(P + "attrNameLst");
            foreach (PptRecord name in container.Child(StringList).All(Variant))
            {
                if (Text(name) is { Length: > 0 } text)
                {
                    names.Add(new XElement(P + "attrName", text));
                }
            }

            if (names.HasElements)
            {
                cBhvr.Add(names);
            }
        }

        return cBhvr;
    }

    private XElement? Set(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        XElement set = new(P + "set", cBhvr);
        if ((behavior.Child(0xF13A).U32(0) & 0x1) != 0 && Text(behavior.Child(Variant, 1)) is { } to)
        {
            set.Add(new XElement(P + "to", new XElement(P + "strVal", new XAttribute("val", to))));
        }

        return set;
    }

    private XElement? Effect(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        PptRecord atom = behavior.Child(0xF136);
        uint flags = atom.U32(0);
        XElement effect = new(P + "animEffect");
        if ((flags & 0x1) != 0)
        {
            effect.Add(new XAttribute("transition", atom.S32(4) == 1 ? "out" : "in"));
        }

        if ((flags & 0x2) != 0 && Text(behavior.Child(Variant, 1)) is { Length: > 0 } filter)
        {
            effect.Add(new XAttribute("filter", filter));
        }

        effect.Add(cBhvr);
        if ((flags & 0x4) != 0 && Number(behavior.Child(Variant, 2)) is float progress)
        {
            effect.Add(new XElement(P + "progress", new XElement(P + "fltVal", new XAttribute("val", progress))));
        }

        return effect;
    }

    private XElement? Animate(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        PptRecord atom = behavior.Child(0xF134);
        uint flags = atom.U32(4);
        XElement anim = new(P + "anim");
        if ((flags & 0x8) != 0 && atom.S32(0) switch { 0 => "discrete", 1 => "lin", 2 => "fmla", _ => null } is { } mode)
        {
            anim.Add(new XAttribute("calcmode", mode));
        }

        if ((flags & 0x20) != 0 && atom.S32(8) switch { 0 => "str", 1 => "num", 2 => "clr", _ => null } is { } valueType)
        {
            anim.Add(new XAttribute("valueType", valueType));
        }

        foreach ((uint flag, int instance, string name) in (ReadOnlySpan<(uint, int, string)>)[(0x1, 1, "by"), (0x2, 2, "from"), (0x4, 3, "to")])
        {
            if ((flags & flag) != 0 && Text(behavior.Child(Variant, instance)) is { } value)
            {
                anim.Add(new XAttribute(name, value));
            }
        }

        anim.Add(cBhvr);
        if ((flags & 0x10) != 0)
        {
            XElement list = new(P + "tavLst");
            XElement? current = null;
            foreach (PptRecord entry in behavior.Child(ValueList).Children())
            {
                if (entry.Type == ValueAtom)
                {
                    int time = entry.S32(0);
                    current = new XElement(P + "tav", time is >= 0 and <= 1000 ? new XAttribute("tm", time * 100) : null);
                    list.Add(current);
                }
                else if (entry.Type == Variant && current is not null)
                {
                    if (entry.Instance == 1 && Text(entry) is { } formula)
                    {
                        current.Add(new XAttribute("fmla", formula));
                    }
                    else if (entry.Instance == 0 && Value(entry) is { } value)
                    {
                        current.Add(new XElement(P + "val", value));
                    }
                }
            }

            if (list.HasElements)
            {
                anim.Add(list);
            }
        }

        return anim;
    }

    private XElement? Motion(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        PptRecord atom = behavior.Child(0xF137);
        uint flags = atom.U32(0);
        XElement motion = new(P + "animMotion");
        if ((flags & 0x8) != 0 && atom.S32(28) is 0 or 1)
        {
            motion.Add(new XAttribute("origin", "layout"));
        }

        if ((flags & 0x10) != 0 && Text(behavior.Child(Variant, 1)) is { Length: > 0 } path)
        {
            motion.Add(new XAttribute("path", path));
        }

        motion.Add(new XAttribute("pathEditMode", "relative"));
        Dictionary<int, PptRecord> properties = Properties(behavior.Child(BehaviorContainer).Child(PropertyList));
        if (Number(properties.GetValueOrDefault(0x07)) is float angle && float.IsFinite(angle))
        {
            motion.Add(new XAttribute("rAng", (long)Math.Round(angle * 60000)));
        }

        if (String(properties, 0x0A) is { Length: > 0 } points)
        {
            motion.Add(new XAttribute("ptsTypes", points));
        }

        motion.Add(cBhvr);
        foreach ((uint flag, int at, string name) in (ReadOnlySpan<(uint, int, string)>)[(0x1, 4, "by"), (0x2, 12, "from"), (0x4, 20, "to")])
        {
            if ((flags & flag) != 0 && Point(atom, at, 100000) is { } point)
            {
                motion.Add(new XElement(P + name, point));
            }
        }

        return motion;
    }

    private XElement? Rotation(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        PptRecord atom = behavior.Child(0xF138);
        uint flags = atom.U32(0);
        XElement rotation = new(P + "animRot");
        foreach ((uint flag, int at, string name) in (ReadOnlySpan<(uint, int, string)>)[(0x1, 4, "by"), (0x2, 8, "from"), (0x4, 12, "to")])
        {
            float degrees = Float(atom, at);
            if ((flags & flag) != 0 && float.IsFinite(degrees) && Math.Abs(degrees) < 1e7)
            {
                rotation.Add(new XAttribute(name, (long)Math.Round(degrees * 60000)));
            }
        }

        rotation.Add(cBhvr);
        return rotation;
    }

    private XElement? Scale(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        PptRecord atom = behavior.Child(0xF139);
        uint flags = atom.U32(0);
        XElement scale = new(P + "animScale");
        if ((flags & 0x8) != 0)
        {
            scale.Add(new XAttribute("zoomContents", atom.U8(28) != 0 ? "1" : "0"));
        }

        scale.Add(cBhvr);
        foreach ((uint flag, int at, string name) in (ReadOnlySpan<(uint, int, string)>)[(0x1, 4, "by"), (0x2, 12, "from"), (0x4, 20, "to")])
        {
            if ((flags & flag) != 0 && Point(atom, at, 1000) is { } point)
            {
                scale.Add(new XElement(P + name, point));
            }
        }

        return scale;
    }

    private XElement? Color(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        PptRecord atom = behavior.Child(0xF135);
        uint flags = atom.U32(0);
        Dictionary<int, PptRecord> properties = Properties(behavior.Child(BehaviorContainer).Child(PropertyList));
        XElement color = new(P + "animClr");
        if ((flags & 0x8) != 0 && Int(properties, 0x04) is int model and (0 or 1))
        {
            color.Add(new XAttribute("clrSpc", model == 1 ? "hsl" : "rgb"));
        }

        if ((flags & 0x10) != 0 && Int(properties, 0x05) is int direction)
        {
            color.Add(new XAttribute("dir", direction == 1 ? "ccw" : "cw"));
        }

        color.Add(cBhvr);
        if ((flags & 0x1) != 0)
        {
            // An offset: red, green and blue (or hue, saturation and luminance) from -255 to 255.
            int Part(int at) => (int)Math.Round(Math.Clamp(atom.S32(at), -255, 255) * 100000.0 / 255);
            XElement? by = atom.S32(4) switch
            {
                0 => new XElement(P + "rgb", new XAttribute("r", Part(8)), new XAttribute("g", Part(12)), new XAttribute("b", Part(16))),
                1 => new XElement(P + "hsl", new XAttribute("h", (long)Math.Round(Math.Clamp(atom.S32(8), -255, 255) * 21600000.0 / 255)), new XAttribute("s", Part(12)), new XAttribute("l", Part(16))),
                _ => null,
            };
            if (by is not null)
            {
                color.Add(new XElement(P + "by", by));
            }
        }

        foreach ((uint flag, int at, string name) in (ReadOnlySpan<(uint, int, string)>)[(0x2, 20, "from"), (0x4, 36, "to")])
        {
            if ((flags & flag) != 0 && SchemeOrRgb(atom, at) is { } value)
            {
                color.Add(new XElement(P + name, value));
            }
        }

        return color;
    }

    private XElement? Command(PptRecord behavior, XElement cTn)
    {
        if (BehaviorOf(behavior, cTn) is not { } cBhvr)
        {
            return null;
        }

        PptRecord atom = behavior.Child(0xF13B);
        uint flags = atom.U32(0);
        XElement command = new(P + "cmd");
        if ((flags & 0x1) != 0)
        {
            command.Add(new XAttribute("type", atom.S32(4) switch { 0 => "evt", 2 => "verb", _ => "call" }));
        }

        if ((flags & 0x2) != 0 && Text(behavior.Child(Variant, 1)) is { } text)
        {
            command.Add(new XAttribute("cmd", text));
        }

        command.Add(cBhvr);
        return command;
    }

    /// <summary>A media node: <c>p:audio</c> or <c>p:video</c> for the movie or sound shape it plays.</summary>
    private XElement? Media(PptRecord container, XElement cTn, Dictionary<int, PptRecord> properties)
    {
        PptRecord visual = container.Child(VisualElement);
        if (Target(visual) is not { } target)
        {
            return null;
        }

        XElement node = new(P + "cMediaNode");
        if (Number(properties.GetValueOrDefault(0x16)) is float volume && float.IsFinite(volume))
        {
            node.Add(new XAttribute("vol", (int)Math.Clamp(Math.Round(volume <= 1 ? volume * 100000 : volume), 0, 100000)));
        }

        if (Bool(properties, 0x17) == true)
        {
            node.Add(new XAttribute("mute", "1"));
        }

        if (Bool(properties, 0x12) == true)
        {
            node.Add(new XAttribute("showWhenStopped", "0"));
        }

        node.Add(cTn, target);
        bool video = visual.Children().FirstOrDefault().S32(0) == 4;
        XElement media = new(P + (video ? "video" : "audio"));
        if (video && Bool(properties, 0x1A) == true)
        {
            media.Add(new XAttribute("fullScrn", "1"));
        }

        media.Add(node);
        return media;
    }

    /// <summary>
    /// A ClientVisualElementContainer as <c>p:tgtEl</c>: the slide, or a shape (its text range, or its background only); null
    /// for a sound or a shape the slide does not hold.
    /// </summary>
    private XElement? Target(PptRecord visual)
    {
        PptRecord atom = visual.Children().FirstOrDefault();
        if (atom.Type == VisualPage)
        {
            return new XElement(P + "tgtEl", new XElement(P + "sldTgt"));
        }

        if (atom.Type != VisualShape || atom.S32(4) != 1 || !part.ShapeIds.TryGetValue(atom.S32(8), out int id))
        {
            return null;
        }

        XElement shape = new(P + "spTgt", new XAttribute("spid", id));
        int type = atom.S32(0);
        if (type == 2 && atom.S32(12) is int start and >= 0 && atom.S32(16) is int end && end >= start)
        {
            shape.Add(new XElement(P + "txEl", new XElement(P + "charRg", new XAttribute("st", start), new XAttribute("end", end))));
        }
        else if (type == 6)
        {
            shape.Add(new XElement(P + "bg"));
        }

        return new XElement(P + "tgtEl", shape);
    }

    /// <summary>The build list (BuildListContainer) as <c>p:bldLst</c>: paragraph builds and chart builds; null when empty.</summary>
    private XElement? Builds(PptRecord list)
    {
        XElement builds = new(P + "bldLst");
        foreach (PptRecord entry in list.Children())
        {
            part.Reader.Count();
            PptRecord build = entry.Child(0x2B03);
            if (build.IsEmpty || !part.ShapeIds.TryGetValue(build.S32(8), out int id))
            {
                continue;
            }

            int group = build.S32(4);
            if (entry.Type == 0x2B08 && entry.Child(0x2B09) is { IsEmpty: false } paragraph)
            {
                XElement element = new(P + "bldP", new XAttribute("spid", id), new XAttribute("grpId", group));
                if (build.U8(13) != 0)
                {
                    element.Add(new XAttribute("uiExpand", "1"));
                }

                int kind = paragraph.S32(0);
                element.Add(new XAttribute("build", kind switch { 0 => "allAtOnce", 2 => "cust", 3 => "whole", _ => "p" }));
                if (kind == 1)
                {
                    element.Add(new XAttribute("bldLvl", Math.Clamp(paragraph.S32(4), 1, 9)));
                }

                if (paragraph.U8(8) != 0)
                {
                    element.Add(new XAttribute("animBg", "1"));
                }

                if (paragraph.U8(9) != 0)
                {
                    element.Add(new XAttribute("rev", "1"));
                }

                if (paragraph.U8(11) != 0 && paragraph.S32(12) >= 0)
                {
                    element.Add(new XAttribute("advAuto", paragraph.S32(12)));
                }

                builds.Add(element);
            }
            else if (entry.Type == 0x2B04 && entry.Child(0x2B05) is { IsEmpty: false } chart)
            {
                XElement element = new(P + "bldOleChart", new XAttribute("spid", id), new XAttribute("grpId", group),
                    new XAttribute("bld", chart.S32(0) switch { 1 => "series", 2 => "category", 3 => "seriesEl", 4 => "categoryEl", _ => "allAtOnce" }));
                if (chart.S32(0) != 0 && chart.U8(4) == 0)
                {
                    element.Add(new XAttribute("animBg", "0"));
                }

                builds.Add(element);
            }
        }

        return builds.HasElements ? builds : null;
    }

    /// <summary>A TimePropertyList's values by their property id (the records' instance), the first of each.</summary>
    private static Dictionary<int, PptRecord> Properties(PptRecord list)
    {
        Dictionary<int, PptRecord> properties = [];
        foreach (PptRecord value in list.All(Variant))
        {
            properties.TryAdd(value.Instance, value);
        }

        return properties;
    }

    private static int? Int(Dictionary<int, PptRecord> properties, int id) =>
        properties.TryGetValue(id, out PptRecord value) && value.U8(0) == 1 && value.Length >= 5 ? value.S32(1) : null;

    private static bool? Bool(Dictionary<int, PptRecord> properties, int id) =>
        properties.TryGetValue(id, out PptRecord value) && value.U8(0) == 0 && value.Length >= 2 ? value.U8(1) != 0 : null;

    private static string? String(Dictionary<int, PptRecord> properties, int id) =>
        properties.TryGetValue(id, out PptRecord value) ? Text(value) : null;

    /// <summary>A TimeVariantString's text (UTF-16 after the type byte), or null for any other variant.</summary>
    private static string? Text(PptRecord value) =>
        value.IsEmpty || value.Length < 1 || value.U8(0) != 3 ? null : Encoding.Unicode.GetString(value.Data, value.Body + 1, (value.Length - 1) & ~1).TrimEnd('\0');

    /// <summary>A TimeVariantFloat's (or TimeVariantInt's) value, or null.</summary>
    private static float? Number(PptRecord value) => value.IsEmpty || value.Length < 5 ? null : value.U8(0) switch
    {
        1 => value.S32(1),
        2 => BitConverter.Int32BitsToSingle(value.S32(1)),
        _ => null,
    };

    /// <summary>A TimeVariant as a <c>p:val</c>'s content (boolVal, intVal, fltVal or strVal).</summary>
    private static XElement? Value(PptRecord value) => value.U8(0) switch
    {
        0 when value.Length >= 2 => new XElement(P + "boolVal", new XAttribute("val", value.U8(1) != 0 ? "1" : "0")),
        1 when value.Length >= 5 => new XElement(P + "intVal", new XAttribute("val", value.S32(1))),
        2 when value.Length >= 5 && float.IsFinite(BitConverter.Int32BitsToSingle(value.S32(1))) => new XElement(P + "fltVal", new XAttribute("val", BitConverter.Int32BitsToSingle(value.S32(1)))),
        3 => new XElement(P + "strVal", new XAttribute("val", Text(value) ?? "")),
        _ => null,
    };

    private static float Float(PptRecord atom, int at) => BitConverter.Int32BitsToSingle(atom.S32(at));

    /// <summary>Two floats as a point's x and y attributes, scaled; null when either is not a number of a sane size.</summary>
    private static XAttribute[]? Point(PptRecord atom, int at, double scale)
    {
        float x = Float(atom, at), y = Float(atom, at + 4);
        if (!float.IsFinite(x) || !float.IsFinite(y) || Math.Abs(x) > 1e5 || Math.Abs(y) > 1e5)
        {
            return null;
        }

        return [new XAttribute("x", (long)Math.Round(x * scale)), new XAttribute("y", (long)Math.Round(y * scale))];
    }

    /// <summary>A TimeAnimateColor: an RGB color or an index into the slide's color scheme.</summary>
    private static XElement? SchemeOrRgb(PptRecord atom, int at)
    {
        switch (atom.S32(at))
        {
            case 0:
                int red = (int)Math.Min(atom.U32(at + 4), 255), green = (int)Math.Min(atom.U32(at + 8), 255), blue = (int)Math.Min(atom.U32(at + 12), 255);
                return new XElement(A + "srgbClr", new XAttribute("val", ((red << 16) | (green << 8) | blue).ToString("X6", CultureInfo.InvariantCulture)));
            case 2:
                // The scheme's eight colors: background, text, shadow, title text, fill, accent, accent and hyperlink, accent and followed hyperlink.
                string[] names = ["bg1", "tx1", "bg2", "tx2", "accent1", "accent2", "hlink", "folHlink"];
                return new XElement(A + "schemeClr", new XAttribute("val", names[(int)Math.Min(atom.U32(at + 4), 7)]));
            default:
                return null;
        }
    }
}
