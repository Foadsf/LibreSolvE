using LibreSolvE.Core.Ast;

namespace LibreSolvE.Core.Evaluation;

/// <summary>
/// EES's CALL RealThermoProps(Fluid$, T=T, P=P : T, P, v, h, s, u, x) and CALL PsychProps(T=T, P=P, R=r : T, v, h, s, u, w, r, B, D):
/// shorthand for one property function per output.
/// </summary>
internal static class PropertyProcedures
{
    private static readonly (string Function, string Key)[] Real =
        { ("Temperature", "T"), ("Pressure", "P"), ("Volume", "V"), ("Enthalpy", "H"), ("Entropy", "S"), ("IntEnergy", "U"), ("Quality", "X") };

    private static readonly (string Function, string Key)[] Moist =
        { ("Temperature", "T"), ("Volume", "V"), ("Enthalpy", "H"), ("Entropy", "S"), ("IntEnergy", "U"), ("HumRat", "W"), ("RelHum", "R"), ("WetBulb", "B"), ("DewPoint", "D") };

    /// <summary>
    /// The outputs that are given and their property functions; null for any other procedure. As in EES an output that repeats the
    /// input of the same property is left alone.
    /// </summary>
    public static List<(ExpressionNode Output, FunctionCallNode Property)>? Expand(CallStatementNode call)
    {
        bool moist = call.TargetName.Equals("PsychProps", StringComparison.OrdinalIgnoreCase);
        if (!moist && !call.TargetName.Equals("RealThermoProps", StringComparison.OrdinalIgnoreCase)) return null;

        var inputs = call.Inputs.OfType<NamedArgNode>().ToList();
        var fluid = call.Inputs.FirstOrDefault(a => a is not NamedArgNode) ?? (moist ? new VariableNode("AirH2O") : null);
        if (fluid == null || call.Inputs.Count > inputs.Count + 1 || inputs.Count != (moist ? 3 : 2))
            throw new ArgumentException($"CALL {call.TargetName} needs {(moist ? "three inputs such as T=..., P=..., R=..." : "a fluid and two inputs such as T=..., P=...")} (line {call.Line}).");

        var outputs = moist ? Moist : Real;
        if (call.Outputs.Count > outputs.Length) throw new ArgumentException($"CALL {call.TargetName} has {outputs.Length} outputs, not {call.Outputs.Count} (line {call.Line}).");
        var result = new List<(ExpressionNode, FunctionCallNode)>();
        for (int i = 0; i < call.Outputs.Count; i++)
        {
            var (function, key) = outputs[i];
            var output = call.Outputs[i];
            if (output is EmptyArgNode) continue;
            if (output is not (VariableNode or ArrayAccessNode)) throw new ArgumentException($"Output {i + 1} of CALL {call.TargetName} must be a variable (line {call.Line}).");
            if (inputs.Any(a => a.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Value.ToString(), output.ToString(), StringComparison.OrdinalIgnoreCase))) continue;
            result.Add((output, new FunctionCallNode(function, call.Inputs.Contains(fluid) ? call.Inputs.OrderBy(a => a is NamedArgNode).ToList() : call.Inputs.Prepend(fluid).ToList()) { Line = call.Line }));
        }
        return result;
    }
}
