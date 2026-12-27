using LibreSolvE.Core;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Conformance;

public sealed record LseRunResult(
    bool ParseSucceeded,
    bool SolveSucceeded,
    string? FailureMessage,
    VariableStore? Store,
    LseExecutionResult? FullResult = null)
{
    public bool Succeeded => ParseSucceeded && SolveSucceeded;
}

public static class LseRunner
{
    public static EesFileNode ParseToAst(string sourceText) => LseEngine.ParseToAst(sourceText);

    public static LseRunResult Run(string sourceText, LseRunOptions? options = null)
    {
        var full = LseEngine.Run(sourceText, options);
        return new LseRunResult(full.ParseSucceeded, full.SolveSucceeded, full.FailureMessage, full.Store, full);
    }
}
