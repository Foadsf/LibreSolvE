using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Properties;

namespace LibreSolvE.Core.Session;

/// <param name="Usage">What to write in the equations; empty for a topic that is only read.</param>
/// <param name="File">A help file that says more; null without one.</param>
public sealed record HelpTopic(string Name, string Group, string Usage, string Text, string? File = null);

/// <summary>The Help Index: every function, directive, statement and constant with what it does, and how the program works.</summary>
public static class HelpTopics
{
    private static readonly (string Usage, string Text)[] Directives =
    {
        ("$UnitSystem SI C kPa kJ mass deg", "The units that functions of properties and angles work with: SI or ENG, a temperature (C K F R), a pressure (Pa kPa bar MPa psia atm), an energy (J kJ MJ Btu), mass or molar, and deg or rad."),
        ("$VarInfo T_1 guess=300 lower=0 upper=1000 units=K", "The guess, limits and units of a variable in the text itself, in place of the Variable Info window."),
        ("$Bookmark name", "Marks a place in the equations. The Search menu lists the bookmarks."),
        ("$CheckUnits On", "Turns the unit check on or off."),
        ("$Warnings Off", "Turns the warnings after a calculation on or off."),
        ("$Complex On i", "All variables of the main program are complex numbers, with i or j as the unit."),
        ("$Constant k#=1.2 [W/m-K]", "A constant of your own, which all functions and procedures know. Its name ends with #, or with #$ for text."),
        ("$Include file.lib", "Takes the text of a file in, such as a library of functions."),
        ("$Common P_1, T_1", "Lets a function or procedure use variables of the main program without passing them as arguments."),
        ("$Input x", "Asks for the value of a variable when the model is solved."),
        ("$Import 'file.csv' X[1..10]", "Reads values from a file into variables or arrays."),
        ("$ImportText 'file.txt' text$", "Reads a text file into a string variable."),
        ("$Export 'file.csv' X, Y[1..10]", "Writes variables into a file after the calculation. /A adds to the file rather than replacing it, /H writes the names above the values."),
        ("$ExportText 'file.txt' text$", "Writes a string into a file after the calculation."),
        ("$ExportPlot 'file.png' 'Plot 1'", "Saves a plot as a picture after the calculation."),
        ("$SaveTable Parametric 'file.csv'", "Saves a table after the calculation."),
        ("$SaveLookup 'Lookup 1' 'file.csv'", "Saves a Lookup table after the calculation."),
        ("$OpenLookup 'file.lkt' /Rename='Lookup 2'", "Opens a table from a file before the calculation, for Lookup, Interpolate and the like. /Rename gives it another name. A string variable after the file gets the name of the table."),
        ("$CopyToLookup /T /C /R 'Lookup 1' 'x' 1 X[1..10]", "Copies values into a column of a Lookup table after the calculation, from the row that is given. /T makes the table, /C the column and /R the rows that are missing."),
        ("$ClearLookup 'Lookup 1'", "Empties cells of a Lookup table before the calculation."),
        ("$ClearParametric 'Table 1'", "Empties the calculated cells of a Parametric Table."),
        ("$SumRow On", "Shows a row with sums under the tables."),
        ("$IntegralTable t:0.1 x, y", "Keeps x and y at every 0.1 of the integration variable t in the Integral Table, which can be plotted."),
        ("$IntegralAutoStep Vary=1 Min=5 Max=2000 Reduce=1e-3 Increase=1e-5", "How an integral without a step size chooses its steps."),
        ("$StopCriteria Iterations=250 Residuals=1e-6 Variables=1e-9 Time=3600", "When the solver stops."),
        ("$UpdateGuesses", "Takes the solution as guess values for the next calculation."),
        ("$MaxCalls 1000", "How often a function or procedure may be called."),
        ("$DoLast ... $EndDoLast", "Equations that are worked out once, after all others are solved."),
        ("$If / $IfNot / $Else / $EndIf", "Equations that are used only when a condition holds, such as $If ParametricTable or $If UnitSystem('SI')=1."),
        ("$RunMacroAfter ... $EndMacro", "Macro commands that are carried out after the calculation. /A does so after every run of a table."),
        ("$ShowWindow Solution", "Which window is in front after the calculation."),
        ("$HideWindow Warnings", "Keeps the remarks about a calculation from being shown. The other windows stay in the row above the results."),
        ("$Arrays Off", "Whether arrays stand in the Arrays window, the Solution window, or both."),
        ("$Reference R134a ASH", "The reference state of a substance: DFT, IIR, ASH, NBP, or a temperature, pressure, enthalpy and entropy."),
        ("$Trace /1000 X, Y", "Writes the values that the solver tries for X and Y into a Lookup table."),
        ("$Private", "Keeps a function out of the function lists."),
        ("$Real / $Local On", "How variables inside procedures are treated."),
        ("$TabStops 0.5 1 in", "Tab stops of the Equations window. LibreSolvE reads and ignores them."),
        ("$AutoUnits", "LibreSolvE: converts mixed units into SI before solving and back afterwards."),
        ("{$PDE ...}", "LibreSolvE: a partial differential equation with its grid and boundary conditions. EES takes the braces for a comment."),
        ("{$PI rho, V, D, mu}", "LibreSolvE: dimensionless groups of these variables by Buckingham's theorem."),
        ("{$PARAMETRIC T = 300..500:20}", "LibreSolvE: solves the model for a range of one variable, here at 20 values."),
        ("{$PLOT x, y}", "LibreSolvE: a plot of the Integral Table."),
        ("{$PROPPLOT T-s, Water}", "LibreSolvE: a property plot with the states of the model.")
    };

    private static readonly (string Name, string Usage, string Text)[] Statements =
    {
        ("Equations", "", "Write equations in any order and in any form: x^2 + y = 3. LibreSolvE finds which can be solved first. Several equations on a line are separated by ; and names do not depend on capitals."),
        ("Comments", "", "Text in \" \" or { } or after // is a comment. \"! ...\" stands out in another colour. Comments in quotes appear among the Formatted Equations, those in braces do not."),
        ("Units", "", "Write the units of a number in brackets: P = 100 [kPa]. Others are set in Variable Info (F9). Check Units (F8) finds equations whose sides do not agree; Convert(ft, m) gives a conversion factor."),
        ("Arrays", "X[1..3] = 0", "X[1], X[2,3] are separate variables. X[1..3] stands for a range, as in Sum(X[1..3])."),
        ("DUPLICATE", "DUPLICATE i=1,10\n  X[i] = i^2\nEND", "Repeats equations with another index."),
        ("FUNCTION", "FUNCTION f(x)\n  f := x^2\nEND", "A function of your own. Statements in it are assignments with := that are carried out in order."),
        ("PROCEDURE", "PROCEDURE p(x : y, z)\n  y := x^2\n  z := x^3\nEND", "Like a function, with several outputs. Use it with CALL p(x : y, z)."),
        ("SUBPROGRAM", "SUBPROGRAM s(x : y)\n  y^3 + y = x\nEND", "Holds equations rather than assignments and solves them at every CALL."),
        ("MODULE", "MODULE m(x : y)\n  y^3 + y = x\nEND", "Holds equations that become part of the model at every CALL."),
        ("CALL", "CALL p(x : y, z)", "Uses a procedure, module or subprogram. Inputs stand before the colon, outputs behind it."),
        ("IF THEN ELSE", "IF (x > 1) THEN\n  y := 1\nELSE\n  y := 2\nENDIF", "Inside functions and procedures. Among equations use the function If(A, B, X, Y, Z)."),
        ("REPEAT UNTIL", "REPEAT\n  i := i + 1\nUNTIL (i > 10)", "A loop inside functions and procedures."),
        ("Differential equations", "y = y_0 + Integral(dydt, t, 0, 10)", "An ordinary differential equation is an integral of its derivative. Second and higher orders are integrals of integrals. $IntegralTable keeps the values along the way."),
        ("Parametric Table", "", "Solves the model for many values. Choose New Parametric Table in the Tables menu, type the values that are given and press F3."),
        ("Guess values", "", "Equations that depend on each other are solved by iteration from the guess values in Variable Info (F9). When a solution is not found, better guesses or narrower limits help. Ctrl+G takes the last solution as guesses."),
        ("Debug", "", "Press Ctrl+B to see which variables the equations leave open, which equations are too many and which names stand in only one equation."),
        ("Windows", "", "The row above the results has the windows of EES. The button at its right end opens the one in front on its own; Tile and Cascade in the Windows menu arrange them."),
        ("Variable information files", "$Include 'inputs.var'", "Save and Open above the Variable Info window keep guesses, limits, units and formats in a .VAR file for other models, or as another set of guesses. $Include reads such a file too."),
        ("Display format", "", "In the Format column of Variable Info (F9), F2 shows two decimals, N5 five figures, E3 a power of ten with three decimals, G4 a power of a thousand with four figures. T1 shows hours as hours and minutes, T2 with seconds. D1 to D9 show a number of days since 30 December 1899 as a date. H hides the variable. An empty field chooses by itself."),
        ("Sensitivity of an optimum", "", "Give a percentage in the Min/Max window (F4). Each variable is then moved by that part of its range to both sides of the optimum, which shows which of them matters most."),
        ("Libraries", "", "Files in a Userlib folder next to the model or the program, and in the folders of Preferences, are there for every model. The Library Manager in the Options menu lists them and switches single files off."),
        ("Constants of your own", "k_steel#", "Add New Constant in the Constants window (Options menu) keeps a value with units for SI and for English models. It counts in all models on this computer; $Constant puts it in one model, which then means the same everywhere."),
        ("Paste Special", "", "In the menu of a Lookup table. It takes the names and units of the columns from the first lines of the clipboard, such as T [C], and reads commas, semicolons or spaces between columns."),
        ("Some runs of a table", "SolveTable 'Table 1' /Rows=3..8 /R", "Solve Table with Options (Shift+F3) solves some runs, backwards, with the last solution as guess, or until the first error. A macro says /R, /U and /S for these."),
        ("Axes of a plot", "", "Modify Axes shows the numbers divided by a power of ten or at a slope, grid lines at the small ticks and a line through zero. Modify Plot shows a symbol at every point or at every second, third..."),
        ("Textbook menu", "", "Load Textbook in the File menu reads a .TXB index and shows its problems in a menu of their own. An index in a library folder is loaded at the start."),
        ("Macros", "Solve\nSolveTable 'Table 1'", "A list of commands that LibreSolvE carries out by itself. In the Macro window (Ctrl+M), Record writes down what you do; Play (F2) does it again."),
        ("Distributable programs", "", "Make Distributable Program in the File menu puts models and LibreSolvE itself in a folder that runs on a computer where nothing is installed."),
        ("Files", "", "LibreSolvE opens and saves .EES files as they are, with tables, plots and the Diagram window, and its own .lse text files. It reads .LIB, .LKT, .CSV, .EMF macros and .RIS references.")
    };

    /// <summary>What the terminal app does in another way.</summary>
    private static readonly (string Name, string Usage, string Text)[] InTerminal =
    {
        ("Windows", "", "The row above the results has the windows of EES. The Windows menu shows one of them; Full Height there gives it the whole screen."),
        ("Macros", "Solve\nSolveTable 'Table 1'", "A list of commands that LibreSolvE carries out by itself. Open or Create Macro in the File menu writes one and plays it; Play Macro plays a file.")
    };

    /// <summary>The word that finds all of <see cref="OfLibraries"/>.</summary>
    public const string ExternalLibraries = "External library";

    /// <summary>What the libraries of the user and of the model define.</summary>
    public static IReadOnlyList<HelpTopic> OfLibraries(string? modelFolder) => IO.UserlibLoader.Definitions(modelFolder).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
        .Select(d => new HelpTopic(d.Name, $"{ExternalLibraries} {Path.GetFileName(d.File)}", d.Usage, (d.Comment.Length > 0 ? d.Comment + "\n\n" : "") + d.File, d.Help)).ToList();

    /// <param name="modelFolder">The folder of the model, which can have libraries of its own.</param>
    /// <param name="inTerminal">For the terminal app, which has no windows to arrange and records no macros.</param>
    public static IReadOnlyList<HelpTopic> All(string? modelFolder = null, bool inTerminal = false)
    {
        var topics = new List<HelpTopic>();
        topics.AddRange((inTerminal ? Statements.Where(s => s.Name != "Distributable programs").Select(s => InTerminal.FirstOrDefault(t => t.Name == s.Name) is { Name: not null } other ? other : s) : Statements).Select(s => new HelpTopic(s.Name, "How to", s.Usage, s.Text)));
        topics.AddRange(new FunctionRegistry().GetAllFunctions().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => new HelpTopic(f.Name, f.Category, f.Signature, f.Description)));
        topics.AddRange(ThermophysicalProperties.PropertyFunctionNames.OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Where(p => !topics.Any(t => t.Name.Equals(p, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new HelpTopic(p, "Properties of substances", $"{p}(Water, T=T_1, P=P_1)", "A property of a substance from two independent properties. An ideal gas needs one for its enthalpy or specific heat. Function Info (Ctrl+Alt+F) puts the call together.")));
        topics.AddRange(Directives.Select(d => new HelpTopic(d.Usage.TrimStart('{').Split(' ', '}')[0], "Directives", d.Usage.Contains("...") || d.Usage.Contains(" / ") ? "" : d.Usage, d.Usage + "\n\n" + d.Text)));
        topics.AddRange(VariableStore.AllConstants().Select(c => new HelpTopic(c.Name, "Constants", c.Name, FormattableString.Invariant($"{c.Description}\n\n{c.SiValue:G8} [{c.SiUnit}]\n{c.EngValue:G8} [{c.EngUnit}]"))));
        // A substance can be in several lists, such as those that are used most and the refrigerants.
        topics.AddRange(ThermophysicalProperties.FluidCatalog.SelectMany(c => c.Value.Select(f => (Fluid: f, List: c.Key))).GroupBy(f => f.Fluid, StringComparer.OrdinalIgnoreCase)
            .Select(g => new HelpTopic(g.Key, "Substances", g.Key.Split(' ')[0], string.Join("\n", g.Select(f => f.List).Distinct()))));
        topics.AddRange(OfLibraries(modelFolder));
        return topics;
    }

    /// <summary>The topics with a word in them, those whose name begins with it first.</summary>
    public static IEnumerable<HelpTopic> Find(IReadOnlyList<HelpTopic> topics, string word)
    {
        word = word.Trim();
        if (word.Length == 0) return topics;
        int Rank(HelpTopic t) => t.Name.Equals(word, StringComparison.OrdinalIgnoreCase) ? 0 : t.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? 1
            : t.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ? 2 : t.Text.Contains(word, StringComparison.OrdinalIgnoreCase) || t.Group.Contains(word, StringComparison.OrdinalIgnoreCase) ? 3 : 4;
        return topics.Select(t => (t, Rank(t))).Where(r => r.Item2 < 4).OrderBy(r => r.Item2).Select(r => r.t);
    }
}
