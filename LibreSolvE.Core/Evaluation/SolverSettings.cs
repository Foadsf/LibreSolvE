// LibreSolvE.Core/Evaluation/SolverSettings.cs
using System;
using System.Collections.Generic;

namespace LibreSolvE.Core.Evaluation;

public enum SolverType
{
    HybridNewton,       // Default: Tarjan SCC block decomposition + Sparse/Dense Damped Newton-Raphson / LM
    LevenbergMarquardt, // Gradient-based LM
    NelderMead          // Derivative-free simplex method
}

public enum OdeIntegrationMethod
{
    Auto,   // Explicit RK45 with automatic stiffness detection -> L-stable Implicit BDF2
    Rk45,   // Adaptive Dormand-Prince RK45
    Rk4,    // Fixed-step classic RK4
    Bdf2    // L-stable Implicit BDF1/BDF2 with sparse Newton-Raphson (ideal for stiff PDEs)
}

public class SolverSettings
{
    public SolverType SolverType { get; set; } = SolverType.HybridNewton;
    public OdeIntegrationMethod OdeMethod { get; set; } = OdeIntegrationMethod.Auto;
    public double Tolerance { get; set; } = 1e-9;
    public int MaxIterations { get; set; } = 1000;

    private readonly Dictionary<string, VariableSettings> _variableSettings =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, VariableSettings> AllVariableSettings => _variableSettings;

    public VariableSettings GetVariableSettings(string variableName)
    {
        if (!_variableSettings.TryGetValue(variableName, out var settings))
        {
            settings = new VariableSettings();
            _variableSettings[variableName] = settings;
        }
        return settings;
    }

    public void SetGuessValue(string variableName, double guessValue)
    {
        var settings = GetVariableSettings(variableName);
        settings.GuessValue = guessValue;
        settings.HasGuessValue = true;
    }

    public void SetBounds(string variableName, double? lowerBound, double? upperBound)
    {
        var settings = GetVariableSettings(variableName);
        if (lowerBound.HasValue) { settings.LowerBound = lowerBound.Value; settings.HasLowerBound = true; }
        if (upperBound.HasValue) { settings.UpperBound = upperBound.Value; settings.HasUpperBound = true; }
    }

    public bool HasGuessValue(string variableName)
        => _variableSettings.TryGetValue(variableName, out var s) && s.HasGuessValue;

    public double GetGuessValue(string variableName, double defaultValue = 1.0)
        => _variableSettings.TryGetValue(variableName, out var s) && s.HasGuessValue ? s.GuessValue : defaultValue;

    public SolverSettings Clone()
    {
        var copy = new SolverSettings
        {
            SolverType = SolverType,
            OdeMethod = OdeMethod,
            Tolerance = Tolerance,
            MaxIterations = MaxIterations
        };
        foreach (var kvp in _variableSettings)
        {
            copy._variableSettings[kvp.Key] = new VariableSettings
            {
                GuessValue = kvp.Value.GuessValue,
                HasGuessValue = kvp.Value.HasGuessValue,
                LowerBound = kvp.Value.LowerBound,
                HasLowerBound = kvp.Value.HasLowerBound,
                UpperBound = kvp.Value.UpperBound,
                HasUpperBound = kvp.Value.HasUpperBound
            };
        }
        return copy;
    }
}

public class VariableSettings
{
    public double GuessValue { get; set; } = 1.0;
    public bool HasGuessValue { get; set; }
    public double LowerBound { get; set; } = double.MinValue;
    public bool HasLowerBound { get; set; }
    public double UpperBound { get; set; } = double.MaxValue;
    public bool HasUpperBound { get; set; }
}
