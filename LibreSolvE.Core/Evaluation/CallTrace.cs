using System.Collections;
using System.Text.RegularExpressions;
using LibreSolvE.Core.Ast;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// EES's TraceBack: where in a FUNCTION, PROCEDURE or SUBPROGRAM an error happened, and from where that was called.
/// The places are noted in exception filters, which run before anything is undone and cost nothing as long as all goes well.
/// </summary>
internal static class CallTrace
{
    private const string Key = "LibreSolvE.CallTrace";
    private const int Longest = 12;

    /// <summary>Adds a place to the error. Always false, so that the filter lets the error pass.</summary>
    public static bool Note(Exception error, string kind, string routine, StatementNode? at)
    {
        if (error is OperationCanceledException || routine.StartsWith("__", StringComparison.Ordinal)) return false;
        try
        {
            if (error.Data[Key] is not List<string> places) error.Data[Key] = places = new List<string>();
            if (places.Count > Longest) return false;
            string statement = at switch { AssignmentNode a => $"{a.Target} := {a.RightHandSide}", CallStatementNode c => $"CALL {c.TargetName}", _ => "" };
            places.Add(places.Count == Longest ? "and so on" : $"{kind} {routine}{(at is { Line: > 0 } ? $", line {at.Line}" : "")}{(statement.Length is > 0 and <= 80 ? $" ({Readable(statement)})" : "")}");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { } // an exception that takes no data
        return false;
    }

    /// <summary>The message of an error with its trace.</summary>
    public static string Describe(Exception error)
    {
        string message = Regex.Replace(error.Message, @" \(Parameter '[^']*'\)", "").TrimEnd(); // which .NET adds
        for (Exception? e = error; e != null; e = e.InnerException)
            if (e.Data[Key] is List<string> { Count: > 0 } places)
                return $"{message}{(message.EndsWith('.') ? "" : ".")} In {string.Join(", called from ", places)}.";
        return message;
    }

    /// <summary>An equation as the user knows it: every output of a CALL is an equation of its own, with a made-up function.</summary>
    public static string Readable(string equation) => equation.Contains("__proc_", StringComparison.Ordinal) ? Regex.Replace(equation, @"__proc_(.+?)_\d+_(?:arr_\d+_)?\d+\$?\(", "CALL $1(") : equation;
}
