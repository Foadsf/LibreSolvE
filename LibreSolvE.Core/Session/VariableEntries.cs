using LibreSolvE.Core.IO;
using LibreSolvE.Core.Evaluation;

namespace LibreSolvE.Core.Session;

/// <summary>What stands in the row of one variable in a Variable Info window, as it was typed.</summary>
/// <param name="InitialGuess">The guess as it was shown first. While it is unchanged the solver uses the one it has, with all its figures.</param>
public sealed record VariableEntries(string Name, string Guess, string InitialGuess, string Lower, string Upper, string Display, int KeyOrder = 0, string KeyComment = "")
{
    /// <summary>Puts the entries in a document. A lenient one takes each by itself and leaves out the wrong ones.</summary>
    /// <exception cref="FormatException">An entry is wrong; the message names the variable.</exception>
    public void GiveTo(EesVariableInfo to, bool lenient) => GiveTo(to, lenient, mindsGuess: true);

    private void GiveTo(EesVariableInfo to, bool lenient, bool mindsGuess)
    {
        (to.KeyOrder, to.KeyComment) = (KeyOrder, KeyComment);
        try { to.SetEntries(Guess, Lower, Upper, mindsGuess); to.Display = Display; }
        catch (FormatException wrong)
        {
            if (!lenient) throw new FormatException($"Variable Info of {Name}: {wrong.Message}", wrong);
            if (Display.Trim().Length > 0) try { to.Display = Display; } catch (FormatException) { }
            void Try(string g, string l, string u, bool minds = false) { try { to.SetEntries(g, l, u, minds); } catch (FormatException) { } }
            Try(to.Entries("", "").Guess, Lower, to.Entries("", "").Upper);
            Try(to.Entries("", "").Guess, to.Entries("", "").Lower, Upper);
            Try(Guess, to.Entries("", "").Lower, to.Entries("", "").Upper, mindsGuess);
        }
    }

    /// <summary>Puts the entries in the settings of a solver.</summary>
    /// <exception cref="FormatException">An entry is wrong; the message names the variable.</exception>
    public void GiveTo(SolverSettings settings, bool lenient)
    {
        var entered = new EesVariableInfo { Name = Name };
        bool changed = Guess != InitialGuess;
        GiveTo(entered, lenient, mindsGuess: changed);
        if (changed && entered.HasNonDefaultGuess && entered.GuessFrom == null) settings.SetGuessValue(Name, entered.GuessValue);
        settings.SetBounds(Name, entered.LowerBound, entered.UpperBound);
        settings.SetSources(Name, changed ? entered.GuessFrom : null, entered.LowerFrom, entered.UpperFrom);
    }
}
