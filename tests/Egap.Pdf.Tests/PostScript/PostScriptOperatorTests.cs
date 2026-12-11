using static Egap.Pdf.Tests.PostScript.PostScriptTestRunner;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// One small program per operator group, with the operand stack it must leave (PLRM 8.2), written bottom first as <c>==</c>
/// writes each object.
/// </summary>
public sealed class PostScriptOperatorTests
{
    [Theory]
    [InlineData("1 2 3 pop", "1 2")]
    [InlineData("1 2 exch", "2 1")]
    [InlineData("1 dup", "1 1")]
    [InlineData("1 2 3 2 copy", "1 2 3 2 3")]
    [InlineData("1 2 3 0 copy", "1 2 3")]
    [InlineData("(a) (b) (c) 1 index", "(a) (b) (c) (b)")]
    [InlineData("1 2 3 4 5 3 1 roll", "1 2 5 3 4")]
    [InlineData("1 2 3 4 5 3 -1 roll", "1 2 4 5 3")]
    [InlineData("1 2 3 3 0 roll", "1 2 3")]
    [InlineData("1 2 3 3 7 roll", "3 1 2")]
    [InlineData("1 2 clear 3", "3")]
    [InlineData("1 2 3 count", "1 2 3 3")]
    [InlineData("1 mark 2 3 counttomark", "1 -mark- 2 3 2")]
    [InlineData("1 mark 2 3 cleartomark", "1")]
    [InlineData("[1 2 3]", "[1 2 3]")]
    [InlineData("[1 [2 3] (s) /n]", "[1 [2 3] (s) /n]")]
    public void StackOperators(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("3 4 add", "7")]
    [InlineData("3 4.5 add", "7.5")]
    [InlineData("2147483647 1 add type", "realtype")]
    [InlineData("-2147483648 1 sub type", "realtype")]
    [InlineData("65536 65536 mul type", "realtype")]
    [InlineData("10 3 sub", "7")]
    [InlineData("6 7 mul", "42")]
    [InlineData("1 2 div", "0.5")]
    [InlineData("6 2 div", "3.0")]
    [InlineData("7 2 idiv", "3")]
    [InlineData("-7 2 idiv", "-3")]
    [InlineData("-7 2 mod", "-1")]
    [InlineData("7 -2 mod", "1")]
    [InlineData("5 neg", "-5")]
    [InlineData("-2147483648 neg type", "realtype")]
    [InlineData("-2.5 abs", "2.5")]
    [InlineData("3.2 ceiling", "4.0")]
    [InlineData("5 ceiling", "5")]
    [InlineData("-3.2 floor", "-4.0")]
    [InlineData("6.5 round", "7.0")]
    [InlineData("-6.5 round", "-6.0")]
    [InlineData("-3.7 truncate", "-3.0")]
    [InlineData("4 sqrt", "2.0")]
    [InlineData("0 1 atan", "0.0")]
    [InlineData("1 0 atan", "90.0")]
    [InlineData("-100 0 atan", "270.0")]
    [InlineData("90 sin", "1.0")]
    [InlineData("0 cos", "1.0")]
    [InlineData("180 cos", "-1.0")]
    [InlineData("2 8 exp", "256.0")]
    [InlineData("100 log", "2.0")]
    [InlineData("1 ln", "0.0")]
    [InlineData("1 2 add 3 mul", "9")]
    [InlineData("16#FF 8#777 2#1010 36#Z", "255 511 10 35")]
    [InlineData("16#FFFFFFFF", "-1")]
    [InlineData("-.002 1.0E3 +5 -0", "-0.002 1000.0 5 0")]
    [InlineData("1 srand rand 1 srand rand eq", "true")]
    [InlineData("7 srand rrand", "7")]
    [InlineData("rand 0 ge", "true")]
    public void Arithmetic(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("1 1.0 eq", "true")]
    [InlineData("(abc) (abc) eq", "true")]
    [InlineData("/abc (abc) eq", "true")]
    [InlineData("[1] [1] eq", "false")]
    [InlineData("[1] dup eq", "true")]
    [InlineData("1 2 ne", "true")]
    [InlineData("1 2 lt 2 1 gt 1 1 ge 2 1 le", "true true true false")]
    [InlineData("(abc) (abd) lt (b) (abc) gt", "true true")]
    [InlineData("true false and true false or true false xor true not", "false true true false")]
    [InlineData("12 10 and 12 10 or 12 10 xor 0 not", "8 14 6 -1")]
    [InlineData("1 3 bitshift 8 -2 bitshift -1 -28 bitshift", "8 2 15")]
    [InlineData("true false null", "true false null")]
    public void RelationalBooleanAndBitwise(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("true {1} if false {2} if", "1")]
    [InlineData("false {1} {2} ifelse", "2")]
    [InlineData("0 1 1 4 {add} for", "10")]
    [InlineData("1 2 6 { } for", "1 3 5")]
    [InlineData("0 0.5 1 { } for", "0.0 0.5 1.0")]
    [InlineData("3 -1 1 { } for", "3 2 1")]
    [InlineData("1 1 0 { } for", "")]
    [InlineData("0 3 {1 add} repeat", "3")]
    [InlineData("0 0 {1 add} repeat", "0")]
    [InlineData("0 {1 add dup 5 eq {exit} if} loop", "5")]
    [InlineData("0 [1 2 3] {add} forall", "6")]
    [InlineData("0 (ab) {add} forall", "195")]
    [InlineData("<< /a 1 >> {} forall", "/a 1")]
    [InlineData("0 [1 2 3] {add dup 3 ge {exit} if} forall", "3")]
    [InlineData("{1 2 add} exec", "3")]
    [InlineData("(1 2 add) cvx exec", "3")]
    [InlineData("1 2 /add load exec", "3")]
    [InlineData("/x 5 def /x cvx exec", "5")]
    [InlineData("5 exec", "5")]
    [InlineData("{ 1 stop 2 } stopped", "1 true")]
    [InlineData("{ 1 } stopped", "1 false")]
    [InlineData("{ 1 0 idiv } stopped $error /errorname get", "1 0 true /undefinedresult")]
    [InlineData("{ exit } stopped", "true")]
    [InlineData("1 { quit } exec 2", "1")]
    [InlineData("10 array execstack length 0 gt", "true")]
    [InlineData("countexecstack type", "integertype")]
    [InlineData("/f { dup 0 gt { 1 sub f } if } def 100000 f", "0")]
    public void Control(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("1 type 1.0 type (a) type /a type [1] type << >> type mark type null type true type /add load type",
        "integertype realtype stringtype nametype arraytype dicttype marktype nulltype booleantype operatortype")]
    [InlineData("{1} cvlit xcheck /a cvx xcheck 1 xcheck", "false true false")]
    [InlineData("(abc) readonly wcheck (abc) rcheck", "false true")]
    [InlineData("(abc) noaccess rcheck [1] executeonly rcheck", "false false")]
    [InlineData("<< >> readonly wcheck << >> rcheck", "false true")]
    [InlineData("(3.7) cvi 3.7 cvi -3.7 cvi", "3 3 -3")]
    [InlineData("(10) cvr 5 cvr", "10.0 5.0")]
    [InlineData("(abc) cvn (abc) cvx cvn xcheck", "/abc true")]
    [InlineData("123 10 string cvs", "(123)")]
    [InlineData("/name 10 string cvs", "(name)")]
    [InlineData("true 5 string cvs", "(true)")]
    [InlineData("/add load 5 string cvs", "(add)")]
    [InlineData("[1] 20 string cvs", "(--nostringval--)")]
    [InlineData("1.5 10 string cvs", "(1.5)")]
    [InlineData("255 16 10 string cvrs", "(FF)")]
    [InlineData("-123 16 10 string cvrs 123.4 16 10 string cvrs 123.4 10 10 string cvrs", "(FFFFFF85) (7B) (123.4)")]
    [InlineData("10 2 10 string cvrs", "(1010)")]
    [InlineData("-12 10 10 string cvrs", "(-12)")]
    [InlineData("/f {add} bind def /f load 0 get type", "operatortype")]
    [InlineData("/g {1 2 add} bind def userdict /add {sub} put g", "3")]
    [InlineData("/h {{add}} bind def /h load 0 get dup wcheck exch 0 get type", "false operatortype")]
    public void TypesAttributesAndConversions(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("3 array", "[null null null]")]
    [InlineData("[1 2 3] length (abcd) length /name length", "3 4 4")]
    [InlineData("[1 2 3] 1 get", "2")]
    [InlineData("[1 2 3] dup 1 (x) put", "[1 (x) 3]")]
    [InlineData("(abc) 0 get", "97")]
    [InlineData("(abc) dup 0 65 put", "(Abc)")]
    [InlineData("[1 2 3 4] 1 2 getinterval", "[2 3]")]
    [InlineData("[1 2 3] dup 1 1 getinterval 0 9 put", "[1 9 3]")]
    [InlineData("[1 2 3 4] dup 1 [8 9] putinterval", "[1 8 9 4]")]
    [InlineData("(abcd) dup 1 (XY) putinterval", "(aXYd)")]
    [InlineData("[1 2] aload", "1 2 [1 2]")]
    [InlineData("1 2 2 array astore", "[1 2]")]
    [InlineData("[1 2] 3 array copy", "[1 2]")]
    [InlineData("(ab) 4 string copy", "(ab)")]
    [InlineData("3 string", "(\\000\\000\\000)")]
    [InlineData("(abcde) (cd) search", "(e) (cd) (ab) true")]
    [InlineData("(abc) (x) search", "(abc) false")]
    [InlineData("(abcde) (ab) anchorsearch", "(cde) (ab) true")]
    [InlineData("(abc) (bc) anchorsearch", "(abc) false")]
    [InlineData("1 2 3 3 packedarray", "[1 2 3]")]
    [InlineData("true setpacking {1 2} type false setpacking {1} type currentpacking", "packedarraytype arraytype false")]
    [InlineData("(a\\(b\\)c) length", "5")]
    [InlineData("<414243> <41 4>", "(ABC) (A@)")]
    [InlineData("<~87cURD]i,\"Ebo80~> <~87cURD]i,\"Ebo7~>", "(Hello World!) (Hello World)")]
    [InlineData("(\\101\\102) (a\\\nb) (x\\qy) (\\0611)", "(AB) (ab) (xqy) (11)")]
    [InlineData("(a\r\nb) length", "3")]
    [InlineData("(1 (nested) 2)", "(1 \\(nested\\) 2)")]
    public void ArraysAndStrings(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("<< /a 1 /b 2 >> length", "2")]
    [InlineData("5 dict maxlength", "5")]
    [InlineData("<< /a 1 >> /a get", "1")]
    [InlineData("<< >> dup /x 3 put /x get", "3")]
    [InlineData("/d 2 dict def d begin /k 9 def end d /k known d /z known", "true false")]
    [InlineData("/q 5 def /q load", "5")]
    [InlineData("/q 5 def 1 dict begin /q 6 store end q", "6")]
    [InlineData("<< /a 1 >> dup /a undef length", "0")]
    [InlineData("/zz where", "false")]
    [InlineData("/add where exch pop", "true")]
    [InlineData("currentdict userdict eq", "true")]
    [InlineData("countdictstack", "3")]
    [InlineData("<<>> begin countdictstack end countdictstack", "4 3")]
    [InlineData("<<>> begin <<>> begin cleardictstack countdictstack", "3")]
    [InlineData("<< 1 (one) 2.0 (two) >> dup 1.0 get exch 2 get", "(one) (two)")]
    [InlineData("<< (k) 1 >> /k get", "1")]
    [InlineData("<< /a 1 >> 5 dict copy /a get", "1")]
    [InlineData("3 array dictstack length", "3")]
    [InlineData("systemdict /add known errordict /typecheck known $error type", "true true dicttype")]
    public void Dictionaries(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("currentfile 3 string readstring xyz\n pop", "(xyz)")]
    [InlineData("currentfile 4 string readhexstring 41 42\n43 44\npop", "(ABCD)")]
    [InlineData("currentfile 20 string readline hello world\npop", "(hello world)")]
    [InlineData("currentfile read A pop", "65")]
    [InlineData("(1 2 add) token", "(2 add) 1 true")]
    [InlineData("({1 2} rest) token", "( rest) {1 2} true")]
    [InlineData("() token", "false")]
    [InlineData("currentfile token 42 pop", "42")]
    [InlineData("currentfile bytesavailable 0 gt", "true")]
    [InlineData("1 currentfile flushfile 2 3", "1")]
    [InlineData("(%stdout) (w) file type", "filetype")]
    public void Files(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }

    [Theory]
    [InlineData("(abc) print", "abc")]
    [InlineData("1 = (a) =", "1\na\n")]
    [InlineData("(a) == [1 /a (s)] == {dup add} == /add load ==", "(a)\n[1 /a (s)]\n{dup add}\n--add--\n")]
    [InlineData("1 2 stack", "2\n1\n")]
    [InlineData("1 (x) pstack", "(x)\n1\n")]
    [InlineData("(%stdout) (w) file dup (hi) writestring dup 33 write <0aff> writehexstring", "hi!0aff")]
    [InlineData("{ foo } stopped pop handleerror", "%%[ Error: undefined; OffendingCommand: foo ]%%\n")]
    public void OutputOperators(string program, string expected)
    {
        Assert.Equal(expected, Output(program));
    }

    [Theory]
    [InlineData("/a [1 2] def save a 0 9 put restore a", "[1 2]")]
    [InlineData("/s (ab) def save s 0 88 put restore s", "(Xb)")]
    [InlineData("/d 1 dict def save d /k 1 put restore d /k known", "false")]
    [InlineData("save /x 1 def restore /x where", "false")]
    [InlineData("/a [1] def save a 0 2 put save a 0 3 put restore a 0 get exch restore a 0 get", "2 1")]
    [InlineData("/a [1] def save /s exch def save pop a 0 3 put s restore a", "[1]")]
    [InlineData("true setglobal /g 1 array def false setglobal save g 0 5 put restore g", "[5]")]
    [InlineData("currentglobal true setglobal currentglobal false setglobal", "false true")]
    [InlineData("true setglobal 1 array false setglobal gcheck 1 array gcheck 1 gcheck", "true false true")]
    [InlineData("save true setglobal restore currentglobal", "false")]
    [InlineData("vmstatus pop pop save vmstatus pop pop exch pop", "0 1")]
    [InlineData("/a [1 2 3] def save a 0 9 put a 1 8 put restore a", "[1 2 3]")]
    public void SaveAndRestore(string program, string expected)
    {
        Assert.Equal(expected, Stack(program));
    }
}
