// LibreSolvE.Conformance/PreferencesTests.cs
using System;
using System.IO;
using LibreSolvE.Core;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

public class PreferencesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-prefs-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Preferences_ComeBackAsTheyWereSaved()
    {
        string file = Path.Combine(_folder, "new", "preferences.json");
        var given = new Preferences { LibraryFolders = { "/a b" }, UnitSystem = "SI K bar kJ mass", AutosaveMinutes = 0, FontSize = 17, DarkTheme = true, Letters = Preferences.ParseLetters("t guess=300 lower=0 units=K\nP* units='bar' upper=1e5\n\nx") };
        given.Save(file);
        var read = Preferences.Load(file);
        Assert.Equal((given.LibraryFolders[0], given.UnitSystem, 0, 17.0, true), (read.LibraryFolders[0], read.UnitSystem, read.AutosaveMinutes, read.FontSize, read.DarkTheme));
        Assert.Equal("P upper=100000 units=bar\nT guess=300 lower=0 units=K", read.LettersText());
        Assert.Equal("$UnitSystem SI K bar kJ mass\n\n", read.NewModelText());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"LibraryFolders\":null,\"Letters\":{\"T\":null},\"FontSize\":-5}")]
    public void ADamagedFile_IsNoReasonNotToStart(string text)
    {
        string file = Path.Combine(_folder, "p.json");
        File.WriteAllText(file, text);
        var read = Preferences.Load(file);
        Assert.Empty(read.LibraryFolders);
        Assert.Empty(read.Letters);
        Assert.InRange(read.FontSize, 8, 40);
    }

    [Theory]
    [InlineData("Temp guess=3", "one letter")]
    [InlineData("T guess=warm", "needs a number")]
    [InlineData("T gess=3", "none of")]
    [InlineData("T lower=5 upper=1", "above")]
    [InlineData("T guess=0 lower=5", "outside")]
    public void AWrongLine_IsExplained(string line, string reason)
        => Assert.Contains(reason, Assert.Throws<FormatException>(() => Preferences.ParseLetters(line)).Message);

    [Fact]
    public void AUnitSystem_IsChecked()
    {
        Assert.Equal("SI C kPa", Preferences.CheckedUnitSystem(" $UnitSystem  SI  C kPa "));
        Assert.Throws<FormatException>(() => Preferences.CheckedUnitSystem("SI furlong"));
    }

    [Fact]
    public void AnAutosavedCopy_StaysUntilItIsDealtWith_AndIsNotOfferedWhileItsAppRuns()
    {
        string model = Path.Combine(_folder, "m.lse");
        File.WriteAllText(model, "x=1");
        Assert.Null(Autosave.LeftBy(model));
        // What an app left that stopped long ago.
        using var app = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet", "--version") { RedirectStandardOutput = true })!;
        app.WaitForExit();
        string left = Autosave.CopyOf(model, app.Id);
        EesBinaryCodec.WriteFile(new EesDocument { EquationsText = "x=2" }, left);
        Assert.Equal(left, Autosave.LeftBy(model));
        // "Decide later": what this app writes, saves and discards is another file.
        Assert.True(Autosave.Write(new EesDocument { EquationsText = "x=3" }, model));
        Assert.Equal(left, Autosave.LeftBy(model));
        Autosave.Discard(model);
        File.SetLastWriteTimeUtc(model, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("x=2", EesBinaryCodec.ReadFile(Autosave.LeftBy(model)!).EquationsText.Trim());
        File.Delete(left);
        // The copy of an app that runs is still in use, unless that number belonged to another app before the computer was restarted.
        using var running = System.Diagnostics.Process.GetProcesses().First(p => p.Id != Environment.ProcessId && Started(p) is { } t && t < DateTime.UtcNow.AddMinutes(-1));
        string used = Autosave.CopyOf(model, running.Id);
        File.WriteAllText(used, "");
        Assert.Null(Autosave.LeftBy(model));
        File.SetLastWriteTimeUtc(used, Started(running)!.Value.AddDays(-1));
        Assert.Equal(used, Autosave.LeftBy(model));
        File.Delete(used);
        Assert.Equal(new[] { model }, Directory.GetFiles(_folder));

        static DateTime? Started(System.Diagnostics.Process p)
        {
            try { return p.StartTime.ToUniversalTime(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
        }
    }

    [Fact]
    public void ALoadedFolder_CountsInEveryModel()
    {
        Assert.Throws<InvalidDataException>(() => UserlibLoader.LoadFolder(_folder));
        Directory.CreateDirectory(Path.Combine(_folder, "deep"));
        File.WriteAllText(Path.Combine(_folder, "deep", "mine.lib"), "function thriceloaded(q)\n thriceloaded=3*q\nend\n");
        Assert.False(LseEngine.Run("y=thriceloaded(4)").SolveSucceeded);
        Assert.Equal("thriceloaded", Assert.Single(UserlibLoader.LoadFolder(_folder).Names), ignoreCase: true);
        Assert.Equal(12, LseEngine.Run("y=thriceloaded(4)").Store!.GetVariable("y"));
    }

    [Fact]
    public void AFolderThatVanishesOrCannotBeRead_StopsNoModel()
    {
        string lib = Path.Combine(_folder, "stick"), closed = Path.Combine(lib, "closed");
        Directory.CreateDirectory(closed);
        File.WriteAllText(Path.Combine(lib, "v.lib"), "function vanishing(q)\n vanishing=q\nend\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(closed, UnixFileMode.None);
        UserlibLoader.LoadFolder(lib);
        Assert.Equal(7, LseEngine.Run("y=vanishing(7)").Store!.GetVariable("y"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(lib, recursive: true);
        Assert.True(LseEngine.Run("y=7").SolveSucceeded);
        Assert.Contains("Load Library", LseEngine.Run("y=vanishing(7)").FailureMessage);
    }

    [Fact]
    public void DefaultInfo_ChoosesTheRootAndTheUnits_UnlessTheModelSaysMore()
    {
        LseExecutionResult Solve(string text) => LseEngine.Run(text, new LseRunOptions { SolverSettings = new SolverSettings { LetterDefaults = Preferences.ParseLetters("x guess=-5 upper=0\nT units=K") } });
        var result = Solve("x_1^2=4\nT_a=2*x_1\nT_b=20 [C]\n");
        Assert.Equal(-2, result.Store!.GetVariable("x_1"), 9);
        Assert.Equal(("K", "C"), (result.Store.GetUnit("T_a"), result.Store.GetUnit("T_b")));
        Assert.Equal(2, Solve("$VarInfo x_1 guess=3 lower=0 upper=10\nx_1^2=4\n").Store!.GetVariable("x_1"), 9);
        Assert.Equal(2, LseEngine.Run("x_1^2=4").Store!.GetVariable("x_1"), 9);
    }

    [Fact]
    public void AnUntitledCopy_IsOfferedOnceItsAppIsGone()
    {
        string folder = Path.Combine(_folder, "data");
        Assert.Null(Autosave.LeftUntitled(folder));
        Directory.CreateDirectory(folder);
        using var app = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet", "--version") { RedirectStandardOutput = true })!;
        app.WaitForExit();
        string left = Path.Combine(folder, $"~untitled-{app.Id}.ees");
        File.WriteAllText(Path.Combine(folder, $"~untitled-{Environment.ProcessId}.ees"), ""); // of an app that runs
        File.WriteAllText(Path.Combine(folder, "~untitled-notes.ees"), "");
        Assert.Null(Autosave.LeftUntitled(folder));
        File.WriteAllText(left, "");
        Assert.Equal(left, Autosave.LeftUntitled(folder));
    }

    [Theory]
    [InlineData("Solve\nT=20 {°C}\n", new byte[] { 0x7B, 0xB0, 0x43, 0x7D, 0x0D, 0x0A })]
    [InlineData("Solve\n{η}\n", new byte[] { 0x7B, 0xCE, 0xB7, 0x7D, 0x0D, 0x0A })]
    public void AMacro_IsReadAsItWasWritten(string text, byte[] end)
    {
        string file = Path.Combine(_folder, "m.emf");
        MacroRunner.WriteFile(file, text);
        Assert.Equal(end, File.ReadAllBytes(file)[^6..]);
        Assert.Equal(text, MacroRunner.ReadFile(file).Replace("\r", ""));
    }
}
