using System.Diagnostics;
using System.Text;

using Egap.Pdf.PostScript;

using static Egap.Pdf.Tests.PostScript.PostScriptTestRunner;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// Edge cases of the scanner (PLRM 3.2) and the interpreter (PLRM 3.5-3.7, 3.11): numbers at the ends of their ranges,
/// line ends, encoded strings, VM restore of dictionaries and programs written to run away.
/// </summary>
public sealed class PostScriptEdgeCaseTests
{
    private static string Tokens(string text, int maxStringLength = 64 << 20)
    {
        PostScriptScanner scanner = new(Encoding.Latin1.GetBytes(text)) { MaxStringLength = maxStringLength };
        List<string> tokens = [];
        while (scanner.Next() is not PostScriptTokenKind.EndOfData)
        {
            tokens.Add(scanner.Kind switch
            {
                PostScriptTokenKind.Integer => "i:" + scanner.Integer,
                PostScriptTokenKind.Real => "r:" + ((float)scanner.Real).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                PostScriptTokenKind.Name => "n:" + Encoding.Latin1.GetString(scanner.Bytes),
                PostScriptTokenKind.String => "s:" + Encoding.Latin1.GetString(scanner.Bytes),
                _ => "e:" + scanner.ErrorName,
            });
        }

        return string.Join(' ', tokens);
    }

    // ----- PLRM 3.2.2 numbers -----

    [Theory]
    [InlineData("16#ff 16#+ff 16#-ff", "i:255 n:16#+ff n:16#-ff")]
    [InlineData("16#FFFFFFFF 16#100000000 16#FFFFFFFFFFZ", "i:-1 e:limitcheck n:16#FFFFFFFFFFZ")]
    [InlineData("2147483648 -2147483649", "r:2.1474836E+09 r:-2.1474836E+09")]
    [InlineData("9223372036854775808 -9223372036854775809", "r:9.223372E+18 r:-9.223372E+18")]
    [InlineData("340000000000000000000000000000000000000 3.4e38", "r:3.4E+38 r:3.4E+38")]
    public void RadixAndLargeNumbers(string text, string expected)
    {
        Assert.Equal(expected, Tokens(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("+")]
    [InlineData("-")]
    public void NumbersPastTheRealRangeAreALimitCheck(string sign)
    {
        // An integer too large becomes a real; a real too large for single precision is a limitcheck, never an infinity.
        Assert.Equal("e:limitcheck", Tokens(sign + new string('9', 309)));
        Assert.Equal("e:limitcheck", Tokens(sign + new string('9', 308)));
        Assert.Equal("e:limitcheck", Tokens(sign + new string('9', 39)));
        Assert.Equal("e:limitcheck", Tokens(sign + "1e309"));
        Assert.Equal("e:limitcheck", Tokens(sign + "1e39"));
    }

    // ----- PLRM 3.2.2 strings -----

    [Theory]
    [InlineData("(a\rb\r\nc\nd)", "s:a\nb\nc\nd")]
    [InlineData("(a\\\rb\\\r\nc\\\nd)", "s:abcd")]
    [InlineData("(\\r\\015)", "s:\r\r")]
    [InlineData("<41 4\n1\r4>", "s:AA@")]
    [InlineData("<4> <414>", "s:@ s:A@")]
    [InlineData("<~ 9jqo ^\nBl ~>", "s:Man i")]
    [InlineData("<~~> <~z~> <~zz~>", "s: s:\0\0\0\0 s:\0\0\0\0\0\0\0\0")]
    [InlineData("<~!!!!!~> <~z!!~> <~!!!!~>", "s:\0\0\0\0 s:\0\0\0\0\0 s:\0\0\0")]
    public void LineEndsAndEncodedStrings(string text, string expected)
    {
        Assert.Equal(expected, Tokens(text));
    }

    [Theory]
    [InlineData("(xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx)")]
    [InlineData("<4444444444444444444444444444444444444444444444444444444444444444444444444444444444444444>")]
    [InlineData("<~zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz~>")]
    public void EncodedStringsAreLimitedAsTheyDecode(string text)
    {
        Assert.Equal("e:limitcheck", Tokens(text, maxStringLength: 20).Split(' ')[0]);
    }

    [Fact]
    public void ScanningResumesAfterAStrayParenthesis()
    {
        Assert.Equal("e:syntaxerror i:5 n:x", Tokens(") 5 x"));
        Assert.Equal("syntaxerror", Error(") 5").Error);
    }

    [Theory]
    [InlineData("currentfile 4 string readstring\r\nDATA", "(DATA) true")]
    [InlineData("currentfile 4 string readstring\rDATA", "(DATA) true")]
    [InlineData("currentfile 4 string readstring\nDATA", "(DATA) true")]
    [InlineData("currentfile 4 string readstring  DATA", "( DAT) true /A")]
    public void FileDataStartsAfterOneLineEnd(string program, string expected)
    {
        // Only the one space after readstring is the token's end, so the second space is data and "A" is left as code.
        Assert.Equal(expected, Stack("/A { /A } def " + program));
    }

    // ----- PLRM 3.6.2 arithmetic at the integer edge -----

    [Theory]
    [InlineData("-2147483648 -1 mod", "0")]
    [InlineData("-2147483648 -1 mul", "2.14748e+09")]
    [InlineData("-2147483648 neg", "2.14748e+09")]
    [InlineData("-2147483648 abs", "2.14748e+09")]
    public void IntegerEdge(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Fact]
    public void IntegerDivisionPastTheRangeIsUndefinedResult()
    {
        // The quotient 2^31 is no integer (PLRM B.1 limits), and idiv gives only integers.
        Assert.Equal(("undefinedresult", "--idiv--"), (Error("-2147483648 -1 idiv").Error, Error("-2147483648 -1 idiv").Command));
    }

    // ----- PLRM 3.7.3 save and restore -----

    [Fact]
    public void RestoreUndoesEveryDictionaryChange()
    {
        const string Program = "/a 1 def /d 2 dict def d /k 1 put save /a 2 def /b 3 def d /k 2 put d /k undef "
            + "1 dict dup /z 9 put d copy pop /a 4 store restore a /b where d /k get d /z known";
        Assert.Equal("1 false 1 false", Stack(Program));
    }

    [Fact]
    public void SaveAndRestoreInALoopStayBalanced()
    {
        // The counter is in global VM, which restore leaves alone; /t goes into local userdict and is undone each time.
        Assert.Equal("50 false 3", Stack("true setglobal /c 1 dict def false setglobal c /n 0 put "
            + "50 { save c /n c /n get 1 add put /t 1 def restore } repeat c /n get /t where countdictstack"));
    }

    [Theory]
    [InlineData("/P { save 67108864 string dup 0 (restore P) putinterval cvx exec } def P")]
    [InlineData("/P { save 1000000 string dup 0 (restore P) putinterval cvx exec } def P")]
    [InlineData("save 100 string dup 0 (currentfile) putinterval cvx exec exch restore")]
    [InlineData("/d 1 dict def save /s exch def d /k 100 string put d { pop pop s restore } forall")]
    public void RestoreRefusesWhileTheExecutionStackHoldsNewObjects(string program)
    {
        // PLRM 3.7.3: a string being run, a file reading a string and a dictionary forall's entries all hold local objects.
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxMemory = 256 << 20 });
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        Assert.Equal(("invalidrestore", "--restore--"), (result.ErrorName, result.Command));
        Assert.True(interpreter.MemoryUsed < 200 << 20, $"{interpreter.MemoryUsed:N0} bytes in use.");
    }

    // ----- names prologs test for -----

    [Theory]
    [InlineData("systemdict /languagelevel get 2 ge languagelevel", "true 3")]
    [InlineData("statusdict /product get (Egap) anchorsearch exch pop exch pop", "true")]
    [InlineData("shareddict globaldict eq true setshared currentshared currentglobal false setshared", "true true true")]
    [InlineData("currentsystemparams /MaxPatternCache get type currentuserparams /MaxOpStack get", "integertype 100000")]
    [InlineData("<< /JobName (x) /Unknown 1 >> setuserparams currentuserparams dup /JobName get exch /Unknown known", "(x) false")]
    public void NamesPrologsTestFor(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("(abcdef) () search", "(abcdef) () () true")]
    [InlineData("(abcdef) (cd) search", "(ef) (cd) (ab) true")]
    [InlineData("(abcdef) (xy) search", "(abcdef) false")]
    [InlineData("(abcdef) () anchorsearch", "(abcdef) () true")]
    public void SearchEdges(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Fact]
    public void CopyPastTheOperandStackIsAStackOverflow()
    {
        // craft-ps can make this a no-op for compatibility; the PLRM (copy, 8.2) makes it an error, which we follow.
        string program = string.Concat(Enumerable.Repeat("0 ", 60_000)) + "60000 copy";
        Assert.Equal("stackoverflow", Error(program).Error);
    }

    [Fact]
    public void AKnownParameterKeepsItsType()
    {
        Assert.Equal("typecheck", Error("<< /MaxOpStack (big) >> setuserparams").Error);
    }

    // ----- PLRM 3.11 limits: work in proportion to the operands -----

    public static TheoryData<string> Runaways => new()
    {
        "/h 1000000 string def /n 500 string def { h n search pop pop } loop",
        "100000 { 0 } repeat { 100000 copy 100000 { pop } repeat } loop",
        "/a 4000000 string def /b 4000000 string def { a b eq pop } loop",
        "{ 4000000 string pop } loop",
        "/d 100000 dict def 0 1 99999 { d exch 0 put } for { d { pop pop } forall } loop",
        "mark 100000 { 0 } repeat { counttomark pop } loop",
        "{ } loop",
        "/f { f } def f",
        "/f { 1 f } def f",
        "1000000000 array",
        "0 1 1e9 { pop } for",
        "[ 1 2",
        "/x 10 dict def { x begin } loop",
        "{ { { { { { stop } exec } exec } exec } exec } exec } loop",
        "currentfile 100000000 string readstring",
        "mark { 0 } 1000000 { dup exec } repeat",
        "/n /m cvx def /m /n cvx def n",
        "/a 20 array def 0 1 19 { a exch a put } for a ==",
        "{ save restore 1 } loop",
    };

    [Theory]
    [MemberData(nameof(Runaways))]
    public void RunawayProgramsEnd(string program)
    {
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = 5_000_000, MaxMemory = 64 << 20 });
        try
        {
            interpreter.Run(Encoding.Latin1.GetBytes(program));
        }
        catch (PdfLimitException)
        {
        }

        Assert.True(interpreter.DictionaryCount >= 3);
    }

    [Theory]
    [MemberData(nameof(Runaways))]
    [Trait("Category", "Timing")]
    public void RunawayProgramsEndQuickly(string program)
    {
        Stopwatch watch = Stopwatch.StartNew();
        RunawayProgramsEnd(program);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"The program ran {watch.Elapsed}.");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SearchForALongRunIsNotQuadratic()
    {
        Stopwatch watch = Stopwatch.StartNew();
        Assert.Equal("false", Stack("/h 1000000 string def 0 1 999999 { h exch 97 put } for /n 500 string def 0 1 498 { n exch 97 put } for "
            + "n 499 98 put h n search exch pop"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"search took {watch.Elapsed}.");
    }
}
