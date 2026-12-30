// LibreSolvE.Core/Evaluation/SolverSettings.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace LibreSolvE.Core.Evaluation;

public enum SolverType
{
    HybridNewton,       // Default: Tarjan SCC block decomposition + Sparse/Dense Damped Newton-Raphson / Broyden / LM
    LevenbergMarquardt, // Gradient-based LM
    NelderMead          // Derivative-free simplex method
}

public enum OdeIntegrationMethod
{
    Auto,                 // Explicit RK45 with automatic stiffness detection -> L-stable SDIRK4
    Rk45,                 // Adaptive Dormand-Prince RK45
    Rk4,                  // Fixed-step classic RK4
    Stiff,                // L-stable implicit SDIRK4 with sparse Newton iteration, for stiff systems and PDEs (the name is kept for existing files)
    TrapezoidalRichardson // EES-faithful adaptive trapezoidal rule with 4th-order Richardson extrapolation (fn_c06370)
}

public class SolverSettings
{
    public SolverType SolverType { get; set; } = SolverType.HybridNewton;
    public OdeIntegrationMethod OdeMethod { get; set; } = OdeIntegrationMethod.Auto;
    public double Tolerance { get; set; } = 1e-9;
    /// <summary>Whether to say so when a solved group of equations leaves some of its variables free. Costs about one step of the solver.</summary>
    public bool LooksForFreeVariables { get; set; }
    public double ChangeTolerance { get; set; } = 1e-9;
    public int MaxIterations { get; set; } = 1000;
    public double MaxTimeSeconds { get; set; } = 60.0;
    public bool EnableFallbackRetry { get; set; } = true;
    public bool EnableBroydenUpdates { get; set; } = true;

    private readonly Dictionary<string, VariableSettings> _variableSettings =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, VariableSettings> AllVariableSettings => _variableSettings;

    public VariableSettings GetVariableSettings(string variableName)
    {
        if (!_variableSettings.TryGetValue(variableName, out var settings))
        {
            settings = new VariableSettings();
            if (DefaultFor(variableName) is { } start)
            {
                if (start.Guess is { } guess) (settings.GuessValue, settings.HasGuessValue) = (guess, true);
                if (start.Lower is { } lower) (settings.LowerBound, settings.HasLowerBound) = (lower, true);
                if (start.Upper is { } upper) (settings.UpperBound, settings.HasUpperBound) = (upper, true);
            }
            _variableSettings[variableName] = settings;
        }
        return settings;
    }

    public void SetGuessValue(string variableName, double guessValue)
    {
        var settings = GetVariableSettings(variableName);
        settings.GuessValue = guessValue;
        settings.HasGuessValue = true;
        settings.GuessFrom = null;
    }

    /// <summary>True when a guess or a limit comes from another variable.</summary>
    internal bool HasSources { get; private set; }

    /// <summary>Takes the guess or a limit from another variable, as EES does when its Variable Info window has a name there; null changes nothing.</summary>
    public void SetSources(string variableName, string? guess, string? lower, string? upper)
    {
        if (guess == null && lower == null && upper == null) return;
        var settings = GetVariableSettings(variableName);
        (settings.GuessFrom, settings.LowerFrom, settings.UpperFrom) = (guess ?? settings.GuessFrom, lower ?? settings.LowerFrom, upper ?? settings.UpperFrom);
        HasSources = true;
    }

    public void SetBounds(string variableName, double? lowerBound, double? upperBound)
    {
        var settings = GetVariableSettings(variableName);
        if (lowerBound.HasValue) { settings.LowerBound = lowerBound.Value; settings.HasLowerBound = true; settings.LowerFrom = null; }
        if (upperBound.HasValue) { settings.UpperBound = upperBound.Value; settings.HasUpperBound = true; settings.UpperFrom = null; }
    }

    public bool HasGuessValue(string variableName)
        => _variableSettings.TryGetValue(variableName, out var s) ? s.HasGuessValue : DefaultFor(variableName)?.Guess != null;

    /// <summary>EES's Default Info by first letter, in capitals: it counts for a variable that has no information of its own.</summary>
    public IReadOnlyDictionary<char, LetterDefault>? LetterDefaults { get; set; } = PreferredDefaults;

    /// <summary>What new settings start with, from the user's Preferences.</summary>
    public static IReadOnlyDictionary<char, LetterDefault>? PreferredDefaults { get; set; }

    internal LetterDefault? DefaultFor(string variableName)
        => LetterDefaults is { } all && variableName.Length > 0 && all.TryGetValue(char.ToUpperInvariant(variableName[0]), out var start) ? start : null;

    public double GetGuessValue(string variableName, double defaultValue = 1.0)
        => _variableSettings.TryGetValue(variableName, out var s) && s.HasGuessValue ? s.GuessValue : s == null && DefaultFor(variableName)?.Guess is { } start ? start : defaultValue;

    /// <summary>Records the iterations of the main program; not copied, so that functions and subprograms leave no trace.</summary>
    internal SolverTrace? Trace { get; set; }

    /// <summary>Stops a running solve; the result then reports that it was cancelled.</summary>
    public System.Threading.CancellationToken Cancellation { get; set; }

    public SolverSettings Clone()
    {
        var copy = new SolverSettings
        {
            SolverType = SolverType,
            OdeMethod = OdeMethod,
            Tolerance = Tolerance,
            ChangeTolerance = ChangeTolerance,
            MaxIterations = MaxIterations,
            MaxTimeSeconds = MaxTimeSeconds,
            Cancellation = Cancellation,
            EnableFallbackRetry = EnableFallbackRetry,
            EnableBroydenUpdates = EnableBroydenUpdates,
            HasSources = HasSources,
            LetterDefaults = LetterDefaults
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
                HasUpperBound = kvp.Value.HasUpperBound,
                GuessFrom = kvp.Value.GuessFrom,
                LowerFrom = kvp.Value.LowerFrom,
                UpperFrom = kvp.Value.UpperFrom
            };
        }
        return copy;
    }
}

/// <summary>What variables that begin with a letter have as long as nothing else is said about them.</summary>
public sealed record LetterDefault(double? Guess = null, double? Lower = null, double? Upper = null, string Units = "")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Guess == null && Lower == null && Upper == null && string.IsNullOrEmpty(Units);

    public override string ToString()
    {
        static string N(double v) => v.ToString("G10", System.Globalization.CultureInfo.InvariantCulture);
        return string.Join(' ', new[] { Guess is { } g ? "guess=" + N(g) : null, Lower is { } l ? "lower=" + N(l) : null, Upper is { } u ? "upper=" + N(u) : null, string.IsNullOrEmpty(Units) ? null : "units=" + Units }.OfType<string>());
    }
}

public partial class VariableSettings
{
    public double GuessValue { get; set; } = 1.0;
    public bool HasGuessValue { get; set; }
    public double LowerBound { get; set; } = double.MinValue;
    public bool HasLowerBound { get; set; }
    public double UpperBound { get; set; } = double.MaxValue;
    public bool HasUpperBound { get; set; }
    /// <summary>Variables, or expressions of variables, that give the guess and the limits; the numbers above count until those have values.</summary>
    public string? GuessFrom { get; set; }
    public string? LowerFrom { get; set; }
    public string? UpperFrom { get; set; }
    /// <summary>The variables that the guess and the limits need.</summary>
    internal IEnumerable<string> Sources => new[] { GuessFrom, LowerFrom, UpperFrom }.OfType<string>().SelectMany(VariablesOf);
    internal static IReadOnlyList<string> VariablesOf(string source) => NameIn(source) is { } name ? new[] { name } : Formula.Of(source)?.Variables ?? Array.Empty<string>();

    /// <summary>The text as the name of a variable or an array element, or null when it cannot be one.</summary>
    internal static string? NameIn(string text)
        => Name().IsMatch(text = text.Trim()) && text.ToUpperInvariant() is not ("INF" or "INFINITY" or "NAN") ? text : null;

    [GeneratedRegex(@"^[A-Za-z][^\s=,;:'""()+\-*/^{}\[\]]*(?:\[[^\[\]]+\])?$")]
    private static partial Regex Name();
}
