// LibreSolvE.Core/Evaluation/VariableStore.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Evaluation;

/// <param name="Text">The value of a text constant, whose name ends with #$.</param>
public sealed record ConstantInfo(
    string Name,
    string Description,
    double SiValue,
    string SiUnit,
    double EngValue,
    string EngUnit,
    string? Text = null);

/// <summary>Where the value of one variable is kept. It stays the same object as long as its store exists.</summary>
public sealed class VariableSlot(string name)
{
    public string Name { get; } = name;
    public double Value { get; internal set; }
    internal bool HasValue, Explicit, Solved;
    /// <summary>True for a value that was given or solved, false for a guess.</summary>
    public bool IsKnown => HasValue && (Explicit || Solved);
}

public class VariableStore
{
    public UnitSystemConfig UnitSystem { get; set; } = new();

    /// <summary>Constants defined with $Constant; like the built-in ones they are visible in every function and procedure.</summary>
    public Dictionary<string, ConstantInfo> Constants { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An empty store for a function or procedure body.</summary>
    public VariableStore NewScope() => new() { UnitSystem = UnitSystem, Constants = Constants };

    // Complete unit-system-aware physical, thermochemical & EES built-in constants (49 constants, SI + Eng)
    private static readonly ConstantInfo[] BuiltInConstantList =
    {
        new("pi",           "Archimedes constant pi",                           Math.PI,          "-",                Math.PI,          "-"),
        new("pi#",          "Archimedes constant pi",                           Math.PI,          "-",                Math.PI,          "-"),
        new("e#",           "Elementary charge / electron charge",              1.602176634e-19,  "Coulomb",          1.602176634e-19,  "Coulomb"),
        new("g#",           "Standard gravitational acceleration (sea level)",  9.80665,          "m/s^2",            32.17405,         "ft/s^2"),
        new("gc#",          "Universal gravitational constant G",               6.67430e-11,      "N-m^2/kg^2",       3.3224e-11,       "lbf-ft^2/lbm^2"),
        new("g_c#",         "Gravitational conversion factor",                  1.0,              "kg-m/N-s^2",       32.17405,         "lbm-ft/lbf-s^2"),
        new("R#",           "Universal gas constant",                           8.314462618,      "kJ/kmol-K",        1.9858775,        "Btu/lbmol-R"),
        new("NA#",          "Avogadro's constant (per kmol / lbmol)",           6.02214076e26,    "1/kmol",           6.02214076e26,    "1/lbmol"),
        new("N_A#",         "Avogadro's constant (per mol)",                    6.02214076e23,    "1/mol",            6.02214076e23,    "1/mol"),
        new("F#",           "Faraday's constant",                               9.64853321e7,     "Coulomb/kmol",     4.37650e7,        "Coulomb/lbmol"),
        new("sigma#",       "Stefan-Boltzmann constant",                        5.670374419e-8,   "W/m^2-K^4",        1.71229479e-9,    "Btu/hr-ft^2-R^4"),
        new("h#",           "Planck's constant",                                6.62607015e-34,   "J-s",              6.2803013e-37,    "Btu-s"),
        new("C#",           "Speed of light in vacuum",                         299792458.0,      "m/s",              9.83571056e8,     "ft/s"),
        new("k#",           "Boltzmann's constant",                             1.380649e-23,     "J/K",              7.269872e-27,     "Btu/R"),
        new("Po#",          "Standard atmospheric pressure",                    101.325,          "kPa",              14.6959488,       "psia"),
        new("To#",          "Standard reference temperature (25 C)",            298.15,           "K",                536.67,           "R"),
        new("T_zero#",      "Absolute zero offset (C->K or F->R)",              273.15,           "K",                459.67,           "R"),
        new("Vo#",          "Molar volume of ideal gas at STP",                 22.41397,         "m^3/kmol",         359.037,          "ft^3/lbmol"),
        new("C1#",          "Blackbody first radiation constant",               3.74177185e8,     "W-um^4/m^2",       1.187e8,          "Btu-um^4/hr-ft^2"),
        new("C2#",          "Blackbody second radiation constant",              14387.76877,      "um-K",             25897.98,         "um-R"),
        new("C3#",          "Wien displacement constant",                       2897.771955,      "um-K",             5215.99,          "um-R"),
        new("G_sc#",        "Solar constant",                                   1367.0,           "W/m^2",            433.3,            "Btu/hr-ft^2"),
        new("SndSpeed#",    "Speed of sound in dry air at 0 C, 1 atm",          331.36,           "m/s",              1087.14,          "ft/s"),
        new("h_fg_water#",  "Water enthalpy of vaporization (25 C)",            2441.5,           "kJ/kg",            1049.656,         "Btu/lbm"),
        new("epsilon_o#",   "Vacuum permittivity",                              8.854187817e-12,  "Farad/m",          2.698756e-12,     "Farad/ft"),
        new("mu_o#",        "Vacuum permeability",                              1.256637062e-6,   "N/A^2",            2.825032e-7,      "lbf/A^2"),
        new("Me#",          "Electron rest mass",                               9.1093837e-31,    "kg",               2.008275e-30,     "lbm"),
        new("Mp#",          "Proton rest mass",                                 1.6726219e-27,    "kg",               3.68750e-27,      "lbm"),
        new("Mn#",          "Neutron rest mass",                                1.6749275e-27,    "kg",               3.69258e-27,      "lbm"),
        new("U#",           "Unified atomic mass unit",                         1.66053907e-27,   "kg",               3.66086e-27,      "lbm"),
        new("r_e#",         "Classical electron radius",                        2.8179403e-15,    "m",                9.24521e-15,      "ft"),
        new("e\\Me#",       "Electron charge-to-mass ratio",                    1.7588200e11,     "Coulomb/kg",       7.97787e10,       "Coulomb/lbm"),
        new("R_inf#",       "Rydberg constant",                                 1.09737316e7,     "1/m",              3.344793e6,       "1/ft"),
        new("h_NH3#",       "Ammonia (g) enthalpy of formation (25 C)",         -46190.0,         "kJ/kmol",          -19858.12,        "Btu/lbmol"),
        new("h_C2H4#",      "Ethylene (g) enthalpy of formation (25 C)",        52280.0,          "kJ/kmol",          22476.35,         "Btu/lbmol"),
        new("h_CH2#",       "Acetylene (g) enthalpy of formation (25 C)",       226730.0,         "kJ/kmol",          97476.35,         "Btu/lbmol"),
        new("h_C6H6#",      "Benzene (g) enthalpy of formation (25 C)",         82930.0,          "kJ/kmol",          35653.48,         "Btu/lbmol"),
        new("h_C2H5OH_g#",  "Ethanol (g) enthalpy of formation (25 C)",         -235310.0,        "kJ/kmol",          -101165.0,        "Btu/lbmol"),
        new("h_C2H5OH_l#",  "Ethanol (l) enthalpy of formation (25 C)",         -277690.0,        "kJ/kmol",          -119385.2,        "Btu/lbmol"),
        new("h_C8H18_l#",   "n-Octane (l) enthalpy of formation (25 C)",        -249950.0,        "kJ/kmol",          -107459.1,        "Btu/lbmol"),
        new("h_C8H18_g#",   "n-Octane (g) enthalpy of formation (25 C)",        -208450.0,        "kJ/kmol",          -89617.37,        "Btu/lbmol"),
        new("h_CH3OH_l#",   "Methanol (l) enthalpy of formation (25 C)",        -238660.0,        "kJ/kmol",          -102605.3,        "Btu/lbmol"),
        new("h_CH3OH_g#",   "Methanol (g) enthalpy of formation (25 C)",        -200670.0,        "kJ/kmol",          -86272.57,        "Btu/lbmol"),
        new("h_C3H6_g#",    "Propylene (g) enthalpy of formation (25 C)",       -20410.0,         "kJ/kmol",          -8774.72,         "Btu/lbmol"),
        new("h_H2O2#",      "Hydrogen peroxide (g) enthalpy of formation",      -136310.0,        "kJ/kmol",          -58602.75,        "Btu/lbmol"),
        new("true#",        "Boolean logical true",                             1.0,              "-",                1.0,              "-"),
        new("false#",       "Boolean logical false",                            0.0,              "-",                0.0,              "-"),
        new("Black#",       "Diagram RGB color Black",                          0.0,              "-",                0.0,              "-"),
        new("White#",       "Diagram RGB color White",                          16777215.0,       "-",                16777215.0,       "-"),
        new("Red#",         "Diagram RGB color Red",                            255.0,            "-",                255.0,            "-"),
        new("Green#",       "Diagram RGB color Green",                          65280.0,          "-",                65280.0,          "-"),
        new("Blue#",        "Diagram RGB color Blue",                           16711680.0,       "-",                16711680.0,       "-"),
        new("Yellow#",      "Diagram RGB color Yellow",                         65535.0,          "-",                65535.0,          "-")
    };

    private static readonly Dictionary<string, ConstantInfo> BuiltInConstants =
        BuiltInConstantList.ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);

    private static volatile Dictionary<string, ConstantInfo> _userConstants = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The constants that the user keeps for all models. They count more than the built-in ones, as an edited Constants.txt does in EES.</summary>
    public static IReadOnlyCollection<ConstantInfo> UserConstants
    {
        get => _userConstants.Values;
        set => _userConstants = value.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The built-in constants and the user's own.</summary>
    public static IReadOnlyList<ConstantInfo> AllConstants()
        => _userConstants is { Count: > 0 } own ? BuiltInConstantList.Where(c => !own.ContainsKey(c.Name)).Concat(own.Values).ToList() : BuiltInConstantList;

    private static bool TryGetConstant(string name, out ConstantInfo constant) => _userConstants.TryGetValue(name, out constant!) || BuiltInConstants.TryGetValue(name, out constant!);

    /// <summary>A text constant such as Steel#$: of this model, of the user, or null.</summary>
    private string? TextConstant(string name)
        => name.EndsWith("#$", StringComparison.Ordinal) ? Constants.TryGetValue(name, out var c) || TryGetConstant(name, out c) ? c.Text : null : null;

    /// <summary>The units of a constant in the unit system that counts; empty for a name that is no constant.</summary>
    private string UnitOfConstant(string name)
    {
        if (!name.EndsWith('#') || !Constants.TryGetValue(name, out var c) && !TryGetConstant(name, out c)) return string.Empty;
        return UnitOf(c);
    }

    /// <summary>One of LibreSolvE's own; a constant of the model or the user can have the same name and counts as it is written.</summary>
    private static bool IsOwn(ConstantInfo c) => BuiltInConstants.TryGetValue(c.Name, out var own) && ReferenceEquals(own, c);

    private string UnitOf(ConstantInfo c) => !IsOwn(c) ? UnitSystem.IsSI ? c.SiUnit : c.EngUnit : c.Name.ToUpperInvariant() switch
    {
        "R#" when UnitSystem.IsSI && UnitSystem.EnergyUnit.Equals("J", StringComparison.OrdinalIgnoreCase) => "J/kmol-K",
        "PO#" when ResolveConstantValue(c) != (UnitSystem.IsSI ? c.SiValue : c.EngValue) => UnitSystem.PressureUnit,
        _ => UnitSystem.IsSI ? c.SiUnit : c.EngUnit
    };

    /// <summary>Every constant that equations can have, with its units.</summary>
    public IEnumerable<(string Name, string Unit)> ConstantUnits() => AllConstants().Where(c => !Constants.ContainsKey(c.Name)).Concat(Constants.Values).Where(c => c.Text == null).Select(c => (c.Name, UnitOf(c)));

    /// <summary>The built-in constants as a table.</summary>
    public static string ListConstants(bool si) => string.Join("\n", AllConstants().Select(c =>
        c.Text != null ? $"{c.Name,-12} {c.Text}  {c.Description}" : $"{c.Name,-12} {(si ? c.SiValue : c.EngValue).ToString("G10", System.Globalization.CultureInfo.InvariantCulture),16} {(si ? c.SiUnit : c.EngUnit),-18} {c.Description}"));

    private double ResolveConstantValue(ConstantInfo c)
    {
        double v = UnitSystem.IsSI ? c.SiValue : c.EngValue;
        if (!IsOwn(c)) return v;
        // Adjust energy- and pressure-dependent EES constants dynamically to active $UnitSystem
        if (string.Equals(c.Name, "R#", StringComparison.OrdinalIgnoreCase) && UnitSystem.IsSI &&
            UnitSystem.EnergyUnit.Equals("J", StringComparison.OrdinalIgnoreCase))
            return v * 1000.0;
        if (string.Equals(c.Name, "Po#", StringComparison.OrdinalIgnoreCase))
        {
            return UnitSystem.PressureUnit.ToUpperInvariant() switch
            {
                "PA" => 101325.0,
                "KPA" => 101.325,
                "BAR" => 1.01325,
                "MPA" => 0.101325,
                "ATM" => 1.0,
                "PSIA" => 14.6959488,
                _ => v
            };
        }
        return v;
    }

    private readonly Dictionary<string, VariableSlot> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VariableSlot> _variables = new(StringComparer.OrdinalIgnoreCase);     // the slots with a value, in order of appearance
    private readonly Dictionary<string, string> _stringVariables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _guessValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _units = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether every model knows a constant of this name.</summary>
    public static bool IsBuiltInConstant(string name) => TryGetConstant(name, out _);
    /// <summary>Whether it is one of LibreSolvE's own.</summary>
    public static bool IsStandardConstant(string name) => BuiltInConstants.ContainsKey(name);

    public VariableSlot Slot(string name)
    {
        if (!_slots.TryGetValue(name, out var slot)) _slots[name] = slot = new VariableSlot(name);
        return slot;
    }

    private void Put(VariableSlot slot, double value)
    {
        slot.Value = value;
        if (slot.HasValue) return;
        slot.HasValue = true;
        _variables[slot.Name] = slot;
    }

    public void SetVariable(string name, double value) => SetGiven(Slot(name), value);

    public void SetGiven(VariableSlot slot, double value)
    {
        Put(slot, value);
        slot.Explicit = true;
        slot.Solved = false;
    }

    public void SetSolvedVariable(string name, double value) => SetSolved(Slot(name), value);

    public void SetSolved(VariableSlot slot, double value)
    {
        Put(slot, value);
        slot.Explicit = false;
        slot.Solved = true;
    }

    public void SetStringVariable(string name, string value)
    {
        _stringVariables[name] = value;
        Slot(name).Explicit = true;
    }

    public bool HasStringVariable(string name) => _stringVariables.ContainsKey(name) || TextConstant(name) != null;

    public string GetStringVariable(string name)
        => _stringVariables.TryGetValue(name, out var val) ? val : TextConstant(name) ?? string.Empty;

    public IReadOnlyDictionary<string, string> GetAllStringVariables() => _stringVariables;

    public bool IsSolvedSet(string name) => _slots.TryGetValue(name, out var slot) && slot.Solved;

    public bool TryGetVariable(string name, out double value)
    {
        if (_variables.TryGetValue(name, out var slot)) { value = slot.Value; return true; }
        if (Constants.TryGetValue(name, out var c) || TryGetConstant(name, out c)) { value = ResolveConstantValue(c); return true; }
        value = 0.0;
        return false;
    }

    public double GetVariable(string name)
    {
        if (_variables.TryGetValue(name, out var slot)) return slot.Value;
        if (Constants.TryGetValue(name, out var c) || TryGetConstant(name, out c)) return ResolveConstantValue(c);
        if (_guessValues.TryGetValue(name, out double guessValue))
        {
            Put(Slot(name), guessValue);
            return guessValue;
        }
        Put(Slot(name), 1.0);
        return 1.0;
    }

    public bool IsExplicitlySet(string name) => IsUserExplicitlySet(name) || Constants.ContainsKey(name) || IsBuiltInConstant(name);
    public bool IsUserExplicitlySet(string name) => _slots.TryGetValue(name, out var slot) && slot.Explicit;
    public bool HasVariable(string name) => _variables.ContainsKey(name);
    public IEnumerable<string> GetAllVariableNames() => _variables.Keys;
    public IEnumerable<string> GetImplicitVariableNames() => _variables.Values.Where(slot => !slot.Explicit).Select(slot => slot.Name);

    public void RemoveVariable(string name)
    {
        _variables.Remove(name);
        if (_slots.TryGetValue(name, out var slot)) slot.HasValue = slot.Explicit = slot.Solved = false;
    }

    /// <summary>Forgets all values, for the next call of the same function. The slots stay valid.</summary>
    internal void Clear()
    {
        foreach (var slot in _variables.Values) slot.HasValue = slot.Explicit = slot.Solved = false;
        foreach (string name in _stringVariables.Keys) Slot(name).Explicit = false;
        _variables.Clear();
        _stringVariables.Clear();
        _guessValues.Clear();
        _units.Clear();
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
    public string GetUnit(string name) => _units.TryGetValue(name, out string? unit) ? unit : UnitOfConstant(name);
    public IReadOnlyDictionary<string, string> GetAllUnits() => _units;

    public VariableStore Clone()
    {
        var copy = NewScope();
        foreach (var slot in _variables.Values) copy.Put(copy.Slot(slot.Name), slot.Value);
        foreach (var slot in _slots.Values)
        {
            var twin = copy.Slot(slot.Name);
            (twin.Explicit, twin.Solved) = (slot.Explicit, slot.Solved);
        }
        foreach (var kvp in _stringVariables) copy._stringVariables[kvp.Key] = kvp.Value;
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
        foreach (var varName in _variables.Keys.OrderBy(k => k, VariableNameOrder.Instance))
        {
            double value = _variables[varName].Value;
            string unitStr = GetUnit(varName);
            string unitDisplay = string.IsNullOrEmpty(unitStr) ? "" : $" [{unitStr}]";
            string source = IsUserExplicitlySet(varName) ? "Explicit"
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
