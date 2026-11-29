namespace Egap.Documents.Tests;

/// <summary>
/// INCLUDETEXT fields: nothing is read without <see cref="FieldUpdateOptions.IncludeResolver"/>,
/// <see cref="FieldIncludes.FromFolder"/> keeps to its folder, and included text, bookmarks, styles, lists, nested
/// includes and loops. The fixtures in tests/files/fields hold each field's result by Word's documented rules; once
/// tools/update-field-fixtures.ps1 has run, includetext.word.docx and includetext-loop.word.docx hold Word's own.
/// </summary>
public sealed class IncludeTextFieldTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static string Folder => Path.Combine(AppContext.BaseDirectory, "files", "fields");

    [Theory]
    [InlineData("includetext", 7)]
    [InlineData("includetext-loop", 1)]
    public void FixtureFieldsGiveWordsResults(string name, int fields)
    {
        string word = Path.Combine(Folder, name + ".word.docx");
        Document document = Document.Load(File.Exists(word) ? word : Path.Combine(Folder, name + ".docx"));
        List<(FieldStart Start, string Code, string Expected)> expected =
            [.. document.GetFields().Where(f => f.Kind == FieldKind.Include).Select(f => (f.Start, f.Code, Normalize(Shown(f))))];
        Assert.True(expected.Count >= fields, $"{expected.Count} fields");

        // Clearing an outer result takes the fields nested in it along, so only the document's own fields are cleared;
        // an include the resolver cannot find would then show an empty result, not Word's.
        foreach ((FieldStart start, _, _) in expected)
        {
            if (document.GetFields().Any(f => f.Start == start))
            {
                FieldUpdater.SetResult(start.GetField()!, "");
            }
        }

        document.UpdateFields(new FieldUpdateOptions { Now = Now, IncludeResolver = FieldIncludes.FromFolder(Folder) });

        // Fields nested in the old results went with them; the document's own fields are still there.
        HashSet<FieldStart> live = [.. document.GetFields().Select(f => f.Start)];
        List<string> failures = [];
        int compared = 0;
        foreach ((FieldStart start, string code, string result) in expected.Where(e => live.Contains(e.Start)))
        {
            compared++;
            string actual = Normalize(Shown(start.GetField()!));
            if (actual != result)
            {
                failures.Add($"{{{code.Trim()}}}: Word \"{result}\", Egap \"{actual}\"");
            }
        }

        Assert.Equal(fields, compared);
        Assert.True(failures.Count == 0, $"{failures.Count} of {compared} fields differ:\n" + string.Join('\n', failures));
    }

    [Fact]
    public void WithoutAResolverNothingIsRead()
    {
        Document document = Document.Load(Path.Combine(Folder, "includetext.docx"));
        string before = string.Join('|', document.GetFields().Select(f => Shown(f)));

        document.UpdateFields(Now);
        document.UpdateFields(new FieldUpdateOptions { Now = Now });
        foreach (Field field in document.GetFields().ToList())
        {
            field.Update(new FieldUpdateOptions { Now = Now });
        }

        Assert.Equal(before, string.Join('|', document.GetFields().Select(f => Shown(f))));
    }

    [Fact]
    public void TheResolverGetsWhatTheFieldAsks()
    {
        List<FieldInclude> calls = [];
        Document document = OneField(@"INCLUDETEXT ""C:\\docs\\part.docx"" Mark \c MSWord8 \* MERGEFORMAT", "kept");

        document.UpdateFields(new FieldUpdateOptions { IncludeResolver = include => { calls.Add(include); return null; } });

        FieldInclude call = Assert.Single(calls);
        Assert.Equal(@"C:\docs\part.docx", call.Path);
        Assert.Equal("Mark", call.Bookmark);
        Assert.Null(call.Including);
        Assert.Equal(0, call.Depth);
        Assert.Equal("kept", Shown(document.GetFields().Single()));
    }

    [Fact]
    public void OtherFieldsUpdateWithOptions()
    {
        Document document = OneField("DATE \\@ \"yyyy-MM-dd\"", "");
        int calls = 0;

        Assert.Equal(1, document.UpdateFields(new FieldUpdateOptions { Now = Now, IncludeResolver = _ => { calls++; return null; } }));

        Assert.Equal("2026-11-28", Shown(document.GetFields().Single()));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void WholeDocumentKeepsParagraphsStylesAndLists()
    {
        Document part = new();
        Body body = part.AddSection().Body;
        ParagraphStyle note = part.Styles.AddParagraphStyle("Note", "Note");
        note.RunFormat.Italic = true;
        body.AddParagraph().AddRun("first");
        Paragraph styled = body.AddParagraph();
        styled.Style = note;
        styled.AddRun("noted");
        List list = part.Lists.AddNumbered();
        Paragraph item = body.AddParagraph();
        item.SetList(list);
        item.AddRun("item");
        body.AddParagraph().AddRun("last");

        Document document = new();
        Paragraph host = document.AddSection().Body.AddParagraph();
        host.AddRun("before ");
        host.AddField("INCLUDETEXT part.docx", "old");
        host.AddRun(" after");

        Assert.Equal(1, document.UpdateFields(new FieldUpdateOptions { IncludeResolver = _ => part }));

        List<Paragraph> paragraphs = [.. document.Sections[0].Body.Blocks.OfType<Paragraph>()];
        // The document's last paragraph mark comes along, as in Word, so the rest of the field's paragraph starts a new one.
        Assert.Equal(["before first", "noted", "item", "last", " after"], paragraphs.Select(VisibleText));
        Assert.Equal("Note", paragraphs[1].Style?.Name);
        Assert.NotSame(note, paragraphs[1].Style);
        Assert.True(document.Styles.GetByName("Note") is ParagraphStyle copied && copied.RunFormat.Italic == true);
        Assert.NotNull(paragraphs[2].GetEffectiveFormat().List);
        Assert.Equal("first\nnoted\nitem\nlast\n", Shown(document.GetFields().Single()).Replace("\r", "\n", StringComparison.Ordinal));
        Assert.Equal("first", VisibleText(part.Sections[0].Body.Blocks.OfType<Paragraph>().First()));
    }

    [Fact]
    public void ExistingStyleIsUsedByName()
    {
        Document part = new();
        Paragraph source = part.AddSection().Body.AddParagraph();
        source.Style = part.Styles.AddParagraphStyle("Note", "Note");
        source.AddRun("one");
        part.Sections[0].Body.AddParagraph().AddRun("two");

        Document document = new();
        ParagraphStyle mine = document.Styles.AddParagraphStyle("Note", "Note");
        document.AddSection().Body.AddParagraph().AddField("INCLUDETEXT part.docx", "");

        document.UpdateFields(new FieldUpdateOptions { IncludeResolver = _ => part });

        Assert.Same(mine, document.Sections[0].Body.Blocks.OfType<Paragraph>().First().Style);
    }

    [Fact]
    public void BookmarkIncludesItsRangeOnly()
    {
        Document part = new();
        Paragraph paragraph = part.AddSection().Body.AddParagraph();
        paragraph.AddRun("skip ");
        BookmarkStart start = new(part, "Mark");
        paragraph.Inlines.Add(start);
        paragraph.AddRun("this");
        paragraph.Inlines.Add(new BookmarkEnd(part, "Mark"));
        paragraph.AddRun(" skip");

        Document document = OneField("INCLUDETEXT part.docx Mark", "");
        Document missing = OneField("INCLUDETEXT part.docx Other", "");
        FieldUpdateOptions options = new() { IncludeResolver = _ => part };

        document.UpdateFields(options);
        missing.UpdateFields(options);

        Assert.Equal("this", Shown(document.GetFields().Single()));
        Assert.Equal("Error! Bookmark not defined.", Shown(missing.GetFields().Single()));
    }

    [Fact]
    public void IncludedFieldsUpdateHereUnlessKept()
    {
        Document part = new();
        part.Properties.Title = "Part";
        part.AddSection().Body.AddParagraph().AddField("TITLE", "Part");

        Document updated = OneField("INCLUDETEXT part.docx", "");
        Document kept = OneField(@"INCLUDETEXT part.docx \!", "");
        updated.Properties.Title = kept.Properties.Title = "Main";
        FieldUpdateOptions options = new() { IncludeResolver = _ => part };

        updated.UpdateFields(options);
        kept.UpdateFields(options);

        Assert.Equal("Main\r", Shown(updated.GetFields().First()));
        Assert.Equal("Part\r", Shown(kept.GetFields().First()));
    }

    [Fact]
    public void NullFromTheResolverKeepsTheResult()
    {
        Document document = OneField("INCLUDETEXT gone.docx", "stored");
        Field field = document.GetFields().Single();

        Assert.False(field.Update(new FieldUpdateOptions { IncludeResolver = _ => null }));
        Assert.Equal("stored", Shown(field));
    }

    [Fact]
    public void LoopsStopAtWordsDepth()
    {
        // a includes b, b includes a: as in Word, the includes nest twenty deep and the twenty-first field keeps the result
        // it had in the file.
        Dictionary<string, Document> files = new()
        {
            ["a.docx"] = OneField("INCLUDETEXT b.docx", "B", "A "),
            ["b.docx"] = OneField("INCLUDETEXT a.docx", "A", "B "),
        };
        Document document = OneField("INCLUDETEXT a.docx", "");
        List<int> depths = [];

        document.UpdateFields(new FieldUpdateOptions { IncludeResolver = i => { depths.Add(i.Depth); return files[i.Path]; } });

        Assert.Equal(Enumerable.Range(0, FieldUpdater.MaxIncludeDepth), depths);
        Assert.Equal(string.Join(' ', Enumerable.Range(0, 21).Select(i => i % 2 == 0 ? "A" : "B")), Flat(Shown(document.GetFields().First())));
    }

    [Fact]
    public void SelfIncludeKeepsTheResult()
    {
        Document document = OneField("INCLUDETEXT me.docx", "stored");

        Assert.False(document.GetFields().Single().Update(new FieldUpdateOptions { IncludeResolver = _ => document }));
        Assert.Equal("stored", Shown(document.GetFields().Single()));
    }

    [Fact]
    public void IncludesPerUpdateAreLimited()
    {
        // Each included document includes two more, which would double the work at every level.
        int calls = 0;
        Document document = OneField("INCLUDETEXT x.docx", "");

        document.UpdateFields(new FieldUpdateOptions
        {
            IncludeResolver = _ =>
            {
                calls++;
                Document part = OneField("INCLUDETEXT x.docx", "kept", "x ");
                part.Sections[0].Body.Blocks.OfType<Paragraph>().First().AddField("INCLUDETEXT x.docx", "kept");
                return part;
            },
        });

        Assert.Equal(FieldUpdater.MaxIncludes, calls);
    }

    /// <summary>The text with paragraph breaks and runs of spaces as single spaces.</summary>
    private static string Flat(string text)
    {
        return string.Join(' ', text.Split([' ', '\r'], StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void FromFolderReadsFilesUnderTheFolder()
    {
        Func<FieldInclude, Document?> resolver = FieldIncludes.FromFolder(Folder);

        Assert.NotNull(resolver(new FieldInclude("include/plain.docx", null, null)));
        Assert.NotNull(resolver(new FieldInclude(@"include\plain.docx", null, null)));
        Assert.NotNull(resolver(new FieldInclude(Path.Combine(Folder, "include", "plain.docx"), null, null)));
        Assert.NotNull(resolver(new FieldInclude("include/../include/plain.docx", null, null)));
        Assert.Null(resolver(new FieldInclude("include/missing.docx", null, null)));
    }

    [Theory]
    [InlineData("../formulas.docx")]
    [InlineData("include/../../fields/../../files/fields/formulas.docx")]
    [InlineData(@"..\fields\formulas.docx")]
    [InlineData(@"\\server\share\a.docx")]
    [InlineData("//server/share/a.docx")]
    [InlineData("https://example.com/a.docx")]
    [InlineData("file:///C:/a.docx")]
    [InlineData("file:include/plain.docx")]
    [InlineData("include/plain.docx:stream")]
    [InlineData(":include/plain.docx")]
    [InlineData("include/plain.exe")]
    [InlineData("include/plain")]
    [InlineData("include")]
    [InlineData("")]
    [InlineData(" ")]
    public void FromFolderRefusesEscapes(string path)
    {
        string root = Path.Combine(Folder, "include");
        Assert.Null(FieldIncludes.PathUnder(Path.GetFullPath(root), path));
        Assert.Null(FieldIncludes.FromFolder(root)(new FieldInclude(path, null, null)));
    }

    [Fact]
    public void FromFolderRefusesOtherRootedPaths()
    {
        string root = Path.Combine(Folder, "include");
        string outside = Path.GetFullPath(Path.Combine(Folder, "formulas.docx"));
        Assert.True(File.Exists(outside));

        Assert.Null(FieldIncludes.PathUnder(root, outside));
        Assert.Null(FieldIncludes.PathUnder(root, Path.GetPathRoot(outside)! + "formulas.docx"));

        // A folder whose name starts with the root's is not under it.
        Assert.Null(FieldIncludes.PathUnder(Path.Combine(Folder, "incl"), "../include/plain.docx"));
    }

    [Fact]
    public void FromFolderRefusesLinks()
    {
        string root = Directory.CreateTempSubdirectory("egap-include-").FullName;
        string folderLink = Path.Combine(root, "out");
        string fileLink = Path.Combine(root, "link.docx");
        try
        {
            File.Copy(Path.Combine(Folder, "include", "plain.docx"), Path.Combine(root, "plain.docx"));
            Assert.NotNull(FieldIncludes.PathUnder(root, "plain.docx"));
            bool fileLinked = true;
            try
            {
                Directory.CreateSymbolicLink(folderLink, Folder);
                File.CreateSymbolicLink(fileLink, Path.Combine(Folder, "formulas.docx"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Symbolic links need Developer Mode or an administrator on Windows; a junction needs neither.
                fileLinked = false;
                if (!OperatingSystem.IsWindows() || !MakeJunction(folderLink, Folder))
                {
                    Assert.Skip("No symbolic link or junction can be made here: " + e.Message);
                }
            }

            Assert.True(Directory.Exists(Path.Combine(folderLink, "include")));
            Assert.Null(FieldIncludes.PathUnder(root, "out/formulas.docx"));
            Assert.Null(FieldIncludes.FromFolder(root)(new FieldInclude("out/include/plain.docx", null, null)));
            if (fileLinked)
            {
                Assert.Null(FieldIncludes.PathUnder(root, "link.docx"));
            }
        }
        finally
        {
            // The links themselves go first, so nothing they lead to is deleted.
            if (File.Exists(fileLink))
            {
                File.Delete(fileLink);
            }

            if (Directory.Exists(folderLink))
            {
                Directory.Delete(folderLink);
            }

            Directory.Delete(root, recursive: true);
        }
    }

    private static bool MakeJunction(string link, string target)
    {
        using System.Diagnostics.Process? process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", link, target },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        });
        process?.WaitForExit();
        return process?.ExitCode == 0 && Directory.Exists(link);
    }

    [Fact]
    public void IncludeTextSwitchesAreParsed()
    {
        FieldCode code = FieldCode.Parse(@" INCLUDETEXT ""a b.docx"" Mark \c MSWord8 \t ""x.xsl"" \x ""/r"" \n ""ns"" \! \* MERGEFORMAT ");

        Assert.Equal(["a b.docx", "Mark"], code.Arguments);
        Assert.True(code.Has("\\!"));
        Assert.Equal("MSWord8", code.Switch(@"\C"));
        Assert.Equal("x.xsl", code.Switch(@"\T"));
        Assert.Equal(FieldKind.Include, Field.KindOf(code.Instruction));
    }

    private static Document OneField(string code, string result, string before = "")
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        if (before.Length > 0)
        {
            paragraph.AddRun(before);
        }

        paragraph.AddField(code, result);
        return document;
    }

    /// <summary>A field's result as shown: the results of fields nested in it, not their codes.</summary>
    private static string Shown(Field field)
    {
        System.Text.StringBuilder text = new();
        Stack<bool> codes = new();
        foreach (Node node in field.ResultNodes)
        {
            switch (node)
            {
                case FieldStart:
                    codes.Push(true);
                    break;
                case FieldSeparator when codes.Count > 0:
                    codes.Pop();
                    codes.Push(false);
                    break;
                case FieldEnd when codes.Count > 0:
                    codes.Pop();
                    break;
                case Run run when !codes.Contains(true):
                    text.Append(run.Text);
                    break;
                case Paragraph when !codes.Contains(true):
                    text.Append(ControlChar.ParagraphBreak);
                    break;
            }
        }

        return text.ToString();
    }

    /// <summary>The paragraph's text without field codes.</summary>
    private static string VisibleText(Paragraph paragraph)
    {
        System.Text.StringBuilder text = new();
        bool code = false;
        foreach (Inline inline in paragraph.Descendants().OfType<Inline>())
        {
            switch (inline)
            {
                case FieldStart:
                    code = true;
                    break;
                case FieldSeparator or FieldEnd:
                    code = false;
                    break;
                case Run run when !code:
                    text.Append(run.Text);
                    break;
            }
        }

        return text.ToString();
    }

    /// <summary>The result with each paragraph break shown as a pilcrow, so the paragraphs compare too.</summary>
    private static string Normalize(string text)
    {
        return text.Replace('\r', '¶');
    }
}
