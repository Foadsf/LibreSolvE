using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Session;
using LibreSolvE.Core.Units;
using Terminal.Gui;

namespace LibreSolvE.TUI;

/// <summary>The Edit and Options menus, recent files and reports.</summary>
internal sealed partial class WorkbenchWindow
{
    private void EditorKey(Key key)
    {
        ShowEquations();
        _editor.ProcessKey(new KeyEvent(key, new KeyModifiers { Ctrl = true }));
    }

    private void OpenRecent()
    {
        var files = RecentFiles.All();
        if (files.Count == 0) { Banner("No recent files yet."); return; }
        if (Choose("Recent files", files) is int i) LoadFile(files[i]);
    }

    /// <summary>Lets the user pick one line; null when none was chosen.</summary>
    private static int? Choose(string title, IReadOnlyList<string> lines, string button = "Open", int selected = 0)
    {
        int? chosen = null;
        var dialog = new Dialog(title, 76, Math.Min(lines.Count, 14) + 5);
        var list = new ListView(lines.ToList()) { X = 1, Y = 0, Width = Dim.Fill(1), Height = Dim.Fill(2) };
        if (selected > 0) list.SelectedItem = selected;
        list.OpenSelectedItem += e => { chosen = e.Item; Application.RequestStop(); };
        var open = new Button(button, true);
        open.Clicked += () => { chosen = list.SelectedItem; Application.RequestStop(); };
        var cancel = new Button("Cancel");
        cancel.Clicked += () => Application.RequestStop();
        dialog.Add(list);
        dialog.AddButton(open);
        dialog.AddButton(cancel);
        dialog.Loaded += list.SetFocus;
        Application.Run(dialog);
        return chosen;
    }

    private void ChooseUnitSystem()
    {
        var units = (_lastResult?.UnitSystem ?? _doc.UnitSystem).Copy();
        var fields = new (string Label, string Value, string[] Options)[]
        {
            ("System (SI, Eng)", units.IsSI ? "SI" : "Eng", new[] { "SI", "Eng" }),
            ("Specific to (mass, molar)", units.MassBasis, new[] { "mass", "molar" }),
            ("Temperature (C, K, F, R)", units.TemperatureUnit, new[] { "C", "K", "F", "R" }),
            ("Pressure (kPa, bar, Pa, MPa, psia, atm)", units.PressureUnit, new[] { "kPa", "bar", "Pa", "MPa", "psia", "atm" }),
            ("Energy (kJ, J, MJ, Btu)", units.EnergyUnit, new[] { "kJ", "J", "MJ", "Btu" }),
            ("Angles (Deg, Rad)", units.TrigInDegrees ? "Deg" : "Rad", new[] { "Deg", "Rad" }),
        };
        Ask("Unit System", fields.Select(f => (f.Label, f.Value)).ToArray(), given =>
        {
            var v = given.Zip(fields, (text, f) => f.Options.FirstOrDefault(o => o.Equals(text, StringComparison.OrdinalIgnoreCase)) ?? throw new FormatException($"{f.Label}: '{text}' is none of these.")).ToArray();
            var chosen = new UnitSystemConfig { IsSI = v[0] == "SI", MassBasis = v[1], TemperatureUnit = v[2], PressureUnit = v[3], EnergyUnit = v[4], TrigInDegrees = v[5] == "Deg" };
            if (chosen.ToString() == units.ToString()) return;
            // A $UnitSystem line counts more than the setting of the file, and a text file has only that line.
            if (!_doc.IsBinarySource || UnitSystemConfig.IsChosenIn(Source)) _editor.Text = chosen.WriteInto(Source);
            _doc.UnitSystem = chosen;
            SolveCurrent();
        });
    }

    private void ChooseStopCriteria() => Ask("Stop Criteria", new[]
    {
        ("Relative residuals <", TextGrid.Number(_doc.ResidualTolerance)),
        ("Change in variables <", TextGrid.Number(_doc.ChangeTolerance)),
        ("Iterations", TextGrid.Number(_doc.MaxIterations))
    }, v =>
    {
        double residual = Parse(v[0]), change = Parse(v[1]), iterations = Parse(v[2]);
        if (residual is <= 0 or >= 1 || change is <= 0 or >= 1) throw new FormatException("Residuals and change must lie between 0 and 1.");
        if (iterations is < 10 or > 65000 || iterations % 1 != 0) throw new FormatException("Iterations must be a whole number from 10 to 65000.");
        (_doc.ResidualTolerance, _doc.ChangeTolerance, _doc.MaxIterations) = (residual, change, (int)iterations);
        Banner("Stop criteria set.");
    });

    private void ShowConstants()
    {
        _referenceView.Text = VariableStore.ListConstants((_lastResult?.UnitSystem ?? _doc.UnitSystem).IsSI);
        ShowTab(_referenceView);
    }

    /// <summary>EES's Add New Constant window. The constant counts in all models on this computer.</summary>
    private void AddConstant()
    {
        Field name = Field.Typed("Name, such as k_steel# or fluid#$"), about = Field.Typed("Description"), si = Field.Typed("SI value, or text"), siUnit = Field.Typed("SI units"), english = Field.Typed("English value (empty: the same)"), englishUnit = Field.Typed("English units");
        Form("Add New Constant", "Add", new[] { name, about, si, siUnit, english, englishUnit }, () =>
        {
            string n = name.Text.Trim();
            bool same = english.Text.Trim().Length == 0;
            var made = n.EndsWith('$') ? new ConstantInfo(n, about.Text.Trim(), double.NaN, "", double.NaN, "", si.Text.Trim().Trim('\''))
                : new ConstantInfo(n, about.Text.Trim(), Parse(si.Text), siUnit.Text.Trim(), Parse(same ? si.Text : english.Text), (same ? siUnit : englishUnit).Text.Trim());
            UserConstants.Add(made);
            ShowConstants();
            Banner($"{made.Name} is kept for all models.");
            return true;
        });
    }

    private void ShowFunctions()
    {
        _referenceView.Text = BuildReferenceText();
        ShowTab(_referenceView);
    }

    private string[] _conversion = { "1", "kPa", "psia" };

    private void ConvertUnits() => Ask("Unit Conversion", new[] { ("Value", _conversion[0]), ("From", _conversion[1]), ("To", _conversion[2]) }, v =>
    {
        double value = Parse(v[0]);
        bool temperature = v.Skip(1).All(u => u.ToUpperInvariant() is "C" or "K" or "F" or "R");
        double result;
        try { result = temperature ? DimensionalUnits.ConvertTemperature(v[1], v[2], value) : value * DimensionalUnits.ConvertFactor(v[1], v[2]); }
        catch (Exception ex) when (ex is not FormatException) { throw new FormatException(ex.Message); }
        _conversion = v;
        MessageBox.Query("Unit Conversion", $"{TextGrid.Number(value)} {v[1]} = {TextGrid.Number(result)} {v[2]}", "OK");
    });

    private void ResetGuesses()
    {
        foreach (var info in _doc.Variables) info.ResetGuess();
        Banner("All guess values are 1 again.");
    }

    private void ResetLimits()
    {
        foreach (var info in _doc.Variables) info.ResetLimits();
        Banner("All limits are removed.");
    }

    private void SaveReport(string extension)
    {
        if (_lastResult is not { Succeeded: true } solved) { Banner("Solve the model first (F2)."); return; }
        string title = Path.GetFileName(ModelPath);
        var dialog = new SaveDialog("Report", $"Where to save the {extension} report") { DirectoryPath = _currentDir, FilePath = Path.ChangeExtension(ModelPath, extension) };
        Application.Run(dialog);
        if (dialog.Canceled || dialog.FilePath?.ToString() is not { Length: > 0 } path) return;
        if (File.Exists(path) && MessageBox.Query("Report", $"Replace {Path.GetFileName(path)}?", "Replace", "Cancel") != 0) return;
        try
        {
            File.WriteAllText(path, extension == ".html" ? EngineeringReportGenerator.GenerateHtmlReport(title, Source, solved) : EngineeringReportGenerator.GenerateLatexSummary(title, solved));
            Banner($"Saved {Path.GetFileName(path)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.ErrorQuery("Report", ex.Message, "OK"); }
    }
}
