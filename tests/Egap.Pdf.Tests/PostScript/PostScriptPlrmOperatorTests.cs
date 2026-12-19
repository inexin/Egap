using System.Text;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// Every operator and name against its entry in PLRM 3rd edition section 8.2, "Operator Details": operands and
/// results, each error the entry lists and the order of the checks, access, global and local VM and save and restore.
/// The cases are in files/postscript/plrm-operators.tsv, one line each: operator, PLRM page, program, data the program
/// reads with <c>currentfile</c>, and the result. Each case runs inside <c>stopped</c> and prints either the error's name
/// or the operand stack, as <c>P</c> below writes each object.
/// </summary>
/// <remarks>
/// Where the PLRM gives no order for two errors, the order is the one PostScript printers use. Where it leaves a result to
/// the implementation (32-bit integers, check order, product name), the file records ours.
/// </remarks>
public sealed class PostScriptPlrmOperatorTests
{
    /// <summary>The printer the cases share: a type tag, the value and the attributes that differ from the defaults.</summary>
    internal const string Prolog = """
        /P { dup type /integertype eq { (i:) print 30 string cvs print } { dup type /realtype eq { (r:) print 30 string cvs print } {
         dup type /booleantype eq { (b:) print 30 string cvs print } { dup type /nametype eq { dup xcheck { (x:) } { (n:) } ifelse print 100 string cvs print } {
         dup type /stringtype eq { dup rcheck { (s:) print dup print } { (s:?) print } ifelse
          dup xcheck { (/x) print } if dup rcheck not { (/na) print } { dup wcheck not { (/ro) print } if } ifelse pop } {
         dup type dup /arraytype eq exch /packedarraytype eq or { dup type 100 string cvs print dup rcheck { (:) print dup length 10 string cvs print } if
          dup xcheck { (/x) print } if dup rcheck not { (/na) print } { dup wcheck not { (/ro) print } if } ifelse pop } {
         dup type /dicttype eq { (dict) print dup rcheck { (:) print dup length 10 string cvs print } if dup wcheck not { (/ro) print } if pop } {
         type 100 string cvs print } ifelse } ifelse } ifelse } ifelse } ifelse } ifelse } ifelse ( ) print } bind def
        /CASE { exch print ( ) print $error /newerror false put stopped { (E:) print $error /errorname get 100 string cvs print }
         { (S:) print count array astore { P } forall } ifelse (\n) print clear } bind def

        """;

    private sealed record Case(string Operator, string Page, string Program, string Data, string Expected, bool Alone);

    private static readonly Lazy<Case[]> Cases = new(() =>
    {
        string path = Path.Combine(AppContext.BaseDirectory, "files", "postscript", "plrm-operators.tsv");
        List<Case> cases = [];
        bool alone = false;
        foreach (string line in File.ReadLines(path, Encoding.UTF8))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                alone |= line.StartsWith("# Stage D", StringComparison.Ordinal);
                continue;
            }

            string[] f = line.Split('\t');
            cases.Add(new Case(f[0], f[1], Unescape(f[2]), Unescape(f[3]), Unescape(f[4]), alone));
        }

        return [.. cases];
    });

    /// <summary>One row per operator: its name and the PLRM 8.2 page its entry is on.</summary>
    public static TheoryData<string, string> Operators()
    {
        TheoryData<string, string> data = [];
        foreach (Case c in Cases.Value.DistinctBy(c => c.Operator))
        {
            data.Add(c.Operator, c.Page);
        }

        return data;
    }

    /// <summary>PLRM 8.2: the operator's cases give the results its entry describes.</summary>
    [Theory]
    [MemberData(nameof(Operators))]
    public void Operator(string name, string plrmPage)
    {
        Case[] cases = [.. Cases.Value.Where(c => c.Operator == name)];
        Assert.NotEmpty(cases);
        string[] actual = Run(cases);
        List<string> wrong = [];
        for (int i = 0; i < cases.Length; i++)
        {
            if (actual[i] != cases[i].Expected)
            {
                wrong.Add($"{{ {cases[i].Program} }}: expected [{cases[i].Expected}], got [{actual[i]}]");
            }
        }

        Assert.True(wrong.Count == 0, $"{name} (PLRM 8.2, {plrmPage}):\n" + string.Join('\n', wrong));
    }

    /// <summary>PLRM 8.2 p.637, <c>quit</c>: the job ends there, and <c>stopped</c> does not catch it. It has no row in the file, as it would end the run.</summary>
    [Fact]
    public void QuitEndsTheJob()
    {
        Assert.Equal("1", PostScriptTestRunner.Stack("1 { quit } stopped 2"));
    }

    /// <summary>Every name in systemdict, serverdict, statusdict and the procsets has cases (quit has its own test), so none is left unchecked.</summary>
    [Fact]
    public void EveryOperatorHasCases()
    {
        HashSet<string> covered = [.. Cases.Value.Select(c => c.Operator)];
        string names = PostScriptTestRunner.Output("systemdict serverdict statusdict /CIDInit /BitmapFontInit /Trapping 3 { /ProcSet findresource 3 1 roll } repeat 6 { { pop 100 string cvs print (\\n) print } forall } repeat");
        string[] missing = [.. names.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(n => n != "quit" && !covered.Contains(n)).Order(StringComparer.Ordinal)];
        Assert.True(missing.Length == 0, "No PLRM cases for: " + string.Join(' ', missing));
    }

    private static string[] Run(Case[] cases)
    {
        string[] actual = new string[cases.Length];
        StringBuilder program = new(Prolog);
        for (int i = 0; i < cases.Length; i++)
        {
            // Each case starts from the initial graphics state on a fresh path, whatever the case before it left.
            string one = "grestoreall initgraphics newpath\n(\u0001" + i + ") { " + cases[i].Program + " } CASE\n";
            if (!cases[i].Alone)
            {
                program.Append(one).Append(cases[i].Data).Append('\n');
                continue;
            }

            // The later cases leave data of a filter or an image, which is then run as a program, or dictionaries on the stack:
            // each is a job of its own.
            Read(RunProgram(Prolog + one + cases[i].Data + "\n", out _), actual);
        }

        string output = RunProgram(program.ToString(), out PostScriptJobResult result);
        Assert.True(result.Succeeded, $"The cases stopped with {result.ErrorName} in {result.Command}.");
        Read(output, actual);
        return actual;
    }

    private static void Read(string output, string[] actual)
    {
        string[] parts = output.Split('\u0001');
        for (int p = 1; p < parts.Length; p++)
        {
            int space = parts[p].IndexOf(' ', StringComparison.Ordinal);
            int index = int.Parse(parts[p].AsSpan(0, space), System.Globalization.CultureInfo.InvariantCulture);
            actual[index] = parts[p][(space + 1)..].TrimEnd('\n', ' ');
        }
    }

    /// <summary>
    /// Runs a program as the cases run: on the PDF device with a US Letter page, the way a converted file runs, and gives
    /// what it printed.
    /// </summary>
    internal static string RunProgram(string program, out PostScriptJobResult result)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PostScriptPdfDevice device = new(pdf);
        device.SetPageSize(612, 792);
        PostScriptInterpreter interpreter = new(new PostScriptLimits { MaxSteps = 50_000_000, MaxMemory = 256 << 20 }) { Device = device };
        interpreter.InitGraphics();
        result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        return interpreter.Output.ToString();
    }

    /// <summary>The file's escapes: \\n a line end, \\t a tab and \\\\ a backslash.</summary>
    private static string Unescape(string text)
    {
        StringBuilder result = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i++;
                result.Append(text[i] switch { 'n' => '\n', 't' => '\t', '0' => '\0', _ => text[i] });
            }
            else
            {
                result.Append(text[i]);
            }
        }

        return result.ToString();
    }
}
