using System.Diagnostics;
using System.Text;

using Egap.Pdf.PostScript;

using static Egap.Pdf.Tests.PostScript.PostScriptTestRunner;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>PostScript errors (PLRM 3.11) and the limits that keep a hostile program from running away.</summary>
public sealed class PostScriptErrorTests
{
    [Theory]
    [InlineData("1 (a) add", "typecheck", "--add--")]
    [InlineData("pop", "stackunderflow", "--pop--")]
    [InlineData("foo", "undefined", "foo")]
    [InlineData("{ foo } exec", "undefined", "foo")]
    [InlineData("//foo", "undefined", "foo")]
    [InlineData("[1 2] 5 get", "rangecheck", "--get--")]
    [InlineData("-1 array", "rangecheck", "--array--")]
    [InlineData("save 1 array exch restore", "invalidrestore", "--restore--")]
    [InlineData("save dup restore restore", "invalidrestore", "--restore--")]
    [InlineData("save save exch restore", "invalidrestore", "--restore--")]
    [InlineData("exit", "invalidexit", "--exit--")]
    [InlineData("(abc", "syntaxerror", "-file-")]
    [InlineData("}", "syntaxerror", "-file-")]
    [InlineData("{ 1 2", "syntaxerror", "-file-")]
    [InlineData("<12x>", "syntaxerror", "-file-")]
    [InlineData("1 0 div", "undefinedresult", "--div--")]
    [InlineData("-1 sqrt", "rangecheck", "--sqrt--")]
    [InlineData("cleartomark", "unmatchedmark", "--cleartomark--")]
    [InlineData("1 2 ]", "unmatchedmark", "--]--")]
    [InlineData("end", "dictstackunderflow", "--end--")]
    [InlineData("(abc) readonly 0 65 put", "invalidaccess", "--put--")]
    [InlineData("[1] executeonly 0 get", "invalidaccess", "--get--")]
    [InlineData("1 2 3 packedarray 0 1 put", "stackunderflow", "--packedarray--")]
    [InlineData("1 2 2 packedarray 0 1 put", "invalidaccess", "--put--")]
    [InlineData("systemdict /x 1 put", "invalidaccess", "--put--")]
    [InlineData("true setglobal /g 1 array def false setglobal g 0 1 array put", "invalidaccess", "--put--")]
    [InlineData("1 2 /x << /a >>", "rangecheck", "-->>--")]
    [InlineData("(x) (r) file", "invalidfileaccess", "--file--")]
    [InlineData("(x) (y) file", "invalidfileaccess", "--file--")]
    [InlineData("(/etc/passwd) (r) file", "invalidfileaccess", "--file--")]
    [InlineData("(x) run", "invalidfileaccess", "--run--")]
    [InlineData("16#100000000", "limitcheck", "-file-")]
    [InlineData("1 2 3 4 5 { } { } for", "typecheck", "--for--")]
    [InlineData("1 { } stop", "stop", null)]
    public void ErrorEndsTheJob(string program, string error, string? command)
    {
        (string name, string? offending, _) = Error(program);
        Assert.Equal(error, name);
        if (command is not null)
        {
            Assert.Equal(command, offending);
        }
    }

    [Theory]
    [InlineData("{ 1 (a) add } stopped", "1 (a) true")]
    [InlineData("{ 1 (a) add } stopped pop pop pop $error /command get", "--add--")]
    [InlineData("{ 1 (a) add } stopped pop pop pop $error /ostack get", "[1 (a)]")]
    [InlineData("{ 1 (a) add } stopped pop pop pop $error /newerror get", "true")]
    [InlineData("{ 1 (a) add } stopped pop pop pop $error /errorname get", "/typecheck")]
    [InlineData("errordict /undefined { pop 42 } put foo 1", "42 1")]
    [InlineData("1 dict begin /typecheck { pop (caught) } def end { (a) 1 add } stopped", "(a) 1 true")]
    [InlineData("{ { foo } stopped } stopped", "true false")]
    [InlineData("{ { 1 0 div } stopped { stop } if } stopped", "1 0 true")]
    public void StoppedCatchesErrors(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Fact]
    public void OperandStackOverflowIsAnError()
    {
        PostScriptLimits limits = new() { MaxOperandStack = 1000 };
        Assert.Equal("stackoverflow", Error("{ 1 } loop", limits).Error);
        Assert.Equal("true", Stack("{ { 1 } loop } stopped", limits));
        Assert.Equal("1000", Stack("{ { 1 } loop } stopped pop $error /ostack get length", limits));
    }

    [Fact]
    public void ExecutionStackOverflowIsAnError()
    {
        PostScriptLimits limits = new() { MaxExecutionStack = 1000 };
        Assert.Equal("execstackoverflow", Error("/f { f 1 } def f", limits).Error);

        // Caught by the innermost stopped, whose operand stays; each stopped outside it then ends normally.
        Assert.StartsWith("{f} true false false", Stack("/f { { f } stopped } def f", limits), StringComparison.Ordinal);
    }

    [Fact]
    public void DictionaryStackOverflowIsAnError()
    {
        Assert.Equal("dictstackoverflow", Error("{ 1 dict begin } loop", new PostScriptLimits { MaxDictionaryStack = 100 }).Error);
    }

    [Fact]
    public void LoopThatNeverEndsHitsTheStepLimit()
    {
        PdfLimitException e = Assert.Throws<PdfLimitException>(() => Stack("{ } loop", new PostScriptLimits { MaxSteps = 100_000 }));
        Assert.Equal("MaxSteps", e.Limit);
    }

    [Fact]
    public void WorkInOperatorsCountsAsSteps()
    {
        // Each copy of a 50,000-element array is charged by its length, not as one step.
        PdfLimitException e = Assert.Throws<PdfLimitException>(() =>
            Stack("/a 50000 array def /b 50000 array def { a b copy pop } loop", new PostScriptLimits { MaxSteps = 1_000_000 }));
        Assert.Equal("MaxSteps", e.Limit);
    }

    [Fact]
    public void MemoryLimitStopsAllocation()
    {
        PdfLimitException e = Assert.Throws<PdfLimitException>(() => Stack("{ 1000 string pop } loop", new PostScriptLimits { MaxMemory = 1 << 20 }));
        Assert.Equal("MaxMemory", e.Limit);
    }

    [Fact]
    public void RestoreGivesMemoryBack()
    {
        // Each page-like save and restore frees what it made, so only the step limit ends this loop.
        PdfLimitException e = Assert.Throws<PdfLimitException>(() =>
            Stack("/a [1 2 3] def { save 1000 string pop a 0 5 put restore } loop", new PostScriptLimits { MaxSteps = 200_000, MaxMemory = 1 << 20 }));
        Assert.Equal("MaxSteps", e.Limit);
    }

    [Fact]
    public void DeepNestingIsALimitCheck()
    {
        Assert.Equal("limitcheck", Error(new string('{', 2000)).Error);
        Assert.Equal("limitcheck", Error("{ save } loop", new PostScriptLimits { MaxNesting = 50 }).Error);
    }

    [Fact]
    public void LongStringsAreALimitCheck()
    {
        PostScriptLimits limits = new() { MaxStringLength = 10 };
        Assert.Equal("limitcheck", Error("100 string", limits).Error);
        Assert.Equal("limitcheck", Error("(0123456789abc)", limits).Error);
    }

    [Fact]
    public void CancellationStopsTheJob()
    {
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        PostScriptInterpreter interpreter = new(null, cancel.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => interpreter.Run("{ } loop"u8.ToArray()));
    }

    [Fact]
    public void NameChainsDoNotRecurse()
    {
        // Names bound to each other resolve one step at a time, so the step limit ends the loop, not the C# stack.
        PdfLimitException e = Assert.Throws<PdfLimitException>(() => Stack("/a /b cvx def /b /a cvx def a", new PostScriptLimits { MaxSteps = 100_000 }));
        Assert.Equal("MaxSteps", e.Limit);
    }

    [Fact]
    public void ExecOfOperatorsDoesNotRecurse()
    {
        // 50,000 exec operators each executing the next: one frame at a time.
        StringBuilder program = new("{ 1 } ");
        program.Append(string.Concat(Enumerable.Repeat("/exec load ", 50_000)));
        program.Append(string.Concat(Enumerable.Repeat("exec ", 1)));
        Assert.Equal("1", Stack(program.ToString()));
    }

    // An array holding itself 20 times: written out to depth 8 it would be 20^9 objects.
    private const string SelfReferentialArray = "/a 20 array def 0 1 19 { a exch a put } for ";

    [Theory]
    [InlineData("a ==")]
    [InlineData("a pstack")]
    public void WritingASelfReferentialArrayHitsALimit(string write)
    {
        PdfLimitException e = Assert.Throws<PdfLimitException>(() => Stack(SelfReferentialArray + write, new PostScriptLimits { MaxStringLength = 1 << 20 }));
        Assert.Equal("MaxStringLength", e.Limit);
    }

    [Fact]
    public void WritingASelfReferentialArrayCountsSteps()
    {
        PdfLimitException e = Assert.Throws<PdfLimitException>(() => Stack(SelfReferentialArray + "a ==", new PostScriptLimits { MaxSteps = 10_000 }));
        Assert.Equal("MaxSteps", e.Limit);
    }

    [Fact]
    public void WritingASelfReferentialArrayCanBeCancelled()
    {
        // The program before == takes fewer steps than the interval between checks, so the check inside == sees it.
        using CancellationTokenSource cancel = new();
        cancel.Cancel();
        PostScriptInterpreter interpreter = new(null, cancel.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => interpreter.Run(Encoding.Latin1.GetBytes(SelfReferentialArray + "a ==")));
    }

    [Fact]
    public void ASelfReferentialOffendingCommandIsDescribedShort()
    {
        (string error, string? command, PostScriptInterpreter _) = Error(SelfReferentialArray + "$error /command a put $error /newerror true put $error /errorname /typecheck put stop");
        Assert.Equal("typecheck", error);
        Assert.NotNull(command);
        Assert.Equal(PostScriptInterpreter.MaxDescriptionLength, command.Length);
        Assert.StartsWith("[[[[[[[[[-array- -array-", command, StringComparison.Ordinal);
        Assert.EndsWith("...", command, StringComparison.Ordinal);
    }

    [Fact]
    public void HandleErrorDescribesASelfReferentialCommandShort()
    {
        string output = Output(SelfReferentialArray + "$error /command a put $error /newerror true put $error /errorname /typecheck put handleerror");
        Assert.StartsWith("%%[ Error: typecheck; OffendingCommand: [[[", output, StringComparison.Ordinal);
        Assert.True(output.Length < 300, $"handleerror wrote {output.Length} characters.");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void WritingASelfReferentialArrayEndsQuicklyWithDefaultLimits()
    {
        Stopwatch watch = Stopwatch.StartNew();
        Assert.Throws<PdfLimitException>(() => Stack(SelfReferentialArray + "a =="));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"The limit took {watch.Elapsed} to stop ==.");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LoopingProgramEndsQuicklyWithDefaultLimits()
    {
        Stopwatch watch = Stopwatch.StartNew();
        PdfLimitException e = Assert.Throws<PdfLimitException>(() => Stack("{ 1 pop } loop"));
        Assert.Equal("MaxSteps", e.Limit);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"The step limit took {watch.Elapsed} to stop the loop.");
    }
}
