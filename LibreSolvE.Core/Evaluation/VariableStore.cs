// LibreSolvE.Core/Evaluation/VariableStore.cs
using System;
using System.Collections.Generic;
using System.Linq;

namespace LibreSolvE.Core.Evaluation;

public class VariableStore
{
    // Standard EES built-in constants (can be shadowed if user assigns them, e.g., `pi = 3.14159`)
    private static readonly Dictionary<string, (double Value, string Unit)> BuiltInConstants =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["pi"] = (Math.PI, ""),
            ["pi#"] = (Math.PI, ""),
            ["e#"] = (Math.E, ""),
            ["g#"] = (9.80665, "m/s^2"),
            ["R#"] = (8.314462618, "kJ/kmol-K"),
            ["sigma#"] = (5.670374419e-8, "W/m^2-K^4"),
            ["h#"] = (6.62607015e-34, "J-s"),
            ["c#"] = (299792458.0, "m/s"),
            ["k#"] = (1.380649e-23, "J/K"),
            ["N_A#"] = (6.02214076e23, "1/mol"),
            ["Po#"] = (101.325, "kPa"),
            ["To#"] = (298.15, "K"),
            ["C1#"] = (3.74177185e8, "W-um^4/m^2"),
            ["C2#"] = (14387.76877, "um-K"),
            ["g_c#"] = (32.17404856, "lbm-ft/lbf-s^2")
        };

    private readonly Dictionary<string, double> _variables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _stringVariables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _explicitVariables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _solvedVariables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _guessValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _units = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsBuiltInConstant(string name) => BuiltInConstants.ContainsKey(name);

    public void SetVariable(string name, double value)
    {
        _variables[name] = value;
        _explicitVariables.Add(name);
        _solvedVariables.Remove(name);
    }

    public void SetSolvedVariable(string name, double value)
    {
        _variables[name] = value;
        _explicitVariables.Remove(name);
        _solvedVariables.Add(name);
    }

    public void SetStringVariable(string name, string value)
    {
        _stringVariables[name] = value;
        _explicitVariables.Add(name);
    }

    public bool HasStringVariable(string name) => _stringVariables.ContainsKey(name);

    public string GetStringVariable(string name)
        => _stringVariables.TryGetValue(name, out var val) ? val : string.Empty;

    public IReadOnlyDictionary<string, string> GetAllStringVariables() => _stringVariables;

    public bool IsSolvedSet(string name) => _solvedVariables.Contains(name);

    public bool TryGetVariable(string name, out double value)
    {
        if (_variables.TryGetValue(name, out value)) return true;
        if (BuiltInConstants.TryGetValue(name, out var c)) { value = c.Value; return true; }
        value = 0.0;
        return false;
    }

    public double GetVariable(string name)
    {
        if (_variables.TryGetValue(name, out double value)) return value;
        if (BuiltInConstants.TryGetValue(name, out var c)) return c.Value;
        if (_guessValues.TryGetValue(name, out double guessValue))
        {
            _variables[name] = guessValue;
            return guessValue;
        }
        _variables[name] = 1.0;
        return 1.0;
    }

    public bool IsExplicitlySet(string name) => _explicitVariables.Contains(name) || BuiltInConstants.ContainsKey(name);
    public bool IsUserExplicitlySet(string name) => _explicitVariables.Contains(name);
    public bool HasVariable(string name) => _variables.ContainsKey(name);
    public IEnumerable<string> GetAllVariableNames() => _variables.Keys;
    public IEnumerable<string> GetImplicitVariableNames() => _variables.Keys.Where(name => !_explicitVariables.Contains(name));

    public void RemoveVariable(string name)
    {
        _variables.Remove(name);
        _explicitVariables.Remove(name);
        _solvedVariables.Remove(name);
    }

    public void SetGuessValue(string name, double value) => _guessValues[name] = value;
    public bool HasGuessValue(string name) => _guessValues.ContainsKey(name);
    public double GetGuessValue(string name, double defaultValue = 1.0)
        => _guessValues.TryGetValue(name, out double value) ? value : defaultValue;

    public void SetUnit(string name, string? unit)
    {
        if (!string.IsNullOrWhiteSpace(unit))
            _units[name] = unit.Trim();
    }

    public bool HasUnit(string name) => _units.ContainsKey(name);
    public string GetUnit(string name) => _units.TryGetValue(name, out string? unit) ? unit : string.Empty;
    public IReadOnlyDictionary<string, string> GetAllUnits() => _units;

    public VariableStore Clone()
    {
        var copy = new VariableStore();
        foreach (var kvp in _variables) copy._variables[kvp.Key] = kvp.Value;
        foreach (var kvp in _stringVariables) copy._stringVariables[kvp.Key] = kvp.Value;
        foreach (var v in _explicitVariables) copy._explicitVariables.Add(v);
        foreach (var v in _solvedVariables) copy._solvedVariables.Add(v);
        foreach (var kvp in _guessValues) copy._guessValues[kvp.Key] = kvp.Value;
        foreach (var kvp in _units) copy._units[kvp.Key] = kvp.Value;
        return copy;
    }

    public void PrintVariables()
    {
        Console.WriteLine("--- Variable Store ---");
        if (_variables.Count == 0 && _stringVariables.Count == 0)
        {
            Console.WriteLine("(empty)");
            return;
        }
        foreach (var varName in _variables.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            double value = _variables[varName];
            string unitStr = GetUnit(varName);
            string unitDisplay = string.IsNullOrEmpty(unitStr) ? "" : $" [{unitStr}]";
            string source = _explicitVariables.Contains(varName) ? "Explicit"
                : IsSolvedSet(varName) ? "Solved"
                : HasGuessValue(varName) ? "Guess"
                : "Default";
            Console.WriteLine($"  {varName,-18} = {value,-20:G10}{unitDisplay} ({source})");
        }
        foreach (var kvp in _stringVariables.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"  {kvp.Key,-18} = '{kvp.Value}' (String)");
        }
        Console.WriteLine("----------------------");
    }
}
