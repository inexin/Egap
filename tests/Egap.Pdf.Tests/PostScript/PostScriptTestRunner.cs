using System.Text;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>Runs small PostScript programs for the interpreter tests.</summary>
internal static class PostScriptTestRunner
{
    /// <summary>Runs <paramref name="program"/>, which must succeed, and returns its operand stack as <c>==</c> writes each object, bottom first.</summary>
    public static string Stack(string program, PostScriptLimits? limits = null)
    {
        PostScriptInterpreter interpreter = new(limits);
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        Assert.True(result.Succeeded, $"The program failed with {result.ErrorName} in {result.Command}.");
        return interpreter.DescribeStack();
    }

    /// <summary>Runs <paramref name="program"/>, which must end with an error, and returns the error's name and offending command.</summary>
    public static (string Error, string? Command, PostScriptInterpreter Interpreter) Error(string program, PostScriptLimits? limits = null)
    {
        PostScriptInterpreter interpreter = new(limits);
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        Assert.False(result.Succeeded, $"The program succeeded, leaving {interpreter.DescribeStack()}.");
        return (result.ErrorName!, result.Command, interpreter);
    }

    /// <summary>Runs <paramref name="program"/> and returns what it wrote with <c>print</c>, <c>=</c> and the like.</summary>
    public static string Output(string program)
    {
        PostScriptInterpreter interpreter = new();
        PostScriptJobResult result = interpreter.Run(Encoding.Latin1.GetBytes(program));
        Assert.True(result.Succeeded, $"The program failed with {result.ErrorName} in {result.Command}.");
        return interpreter.Output.ToString();
    }
}
