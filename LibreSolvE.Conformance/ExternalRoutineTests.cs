using System.Diagnostics;
using LibreSolvE.Core.Connections;
using LibreSolvE.Core;
using LibreSolvE.Core.External;
using LibreSolvE.Core.Units;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Functions and procedures in Windows DLLs. The DLLs are made here from Data/external-routines.c, in both sizes.</summary>
public sealed class ExternalRoutineTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-external-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Null where the DLL cannot be made or used; GitHub's machine has all that is needed.</summary>
    private string? Library(int bits, string name = "tools.dll", params string[] options)
    {
        string? compiler = OctaveSession.OnPath(bits == 32 ? "i686-w64-mingw32-gcc" : "x86_64-w64-mingw32-gcc");
        if (compiler == null || !OperatingSystem.IsWindows() && OctaveSession.OnPath("wine") == null)
        {
            Assert.True(Environment.GetEnvironmentVariable("LSE_TEST_DLL") != "1", "MinGW-w64 and Wine are needed");
            return null;
        }
        string file = Path.Combine(_folder, name);
        // Compilers leave the @ of stdcall on the names; -Wl,-kill-at takes it off. The DLL has the raw ones.
        using var run = Process.Start(new ProcessStartInfo(compiler, new[] { "-shared", "-O1", "-static-libgcc", "-o", file, Path.Combine(AppContext.BaseDirectory, "Data", "external-routines.c") }.Concat(options)))!;
        run.WaitForExit();
        Assert.Equal(0, run.ExitCode);
        return file;
    }

    private LseExecutionResult Solve(string source) => LseEngine.Run(source, new LseRunOptions { BaseDirectory = _folder });

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    public void Functions_and_procedures(int bits)
    {
        if (Library(bits) == null) return;
        var s = Solve("""
            FUNCTION Twice(x)
              CALL MDAS(x, 2 : a, b, c, d)
              Twice := a + HeatLoss(0, 1, 1)
            END
            $Include tools.dll
            CALL MDAS(x, y : a, b, c, d)
            x + y = 9
            a = 20
            q = 2*HeatLoss(10, 300, T)
            q = 400
            CALL Sorted(3, 1, x[1..2] : z[1..3])
            x[1] = 7; x[2] = -4
            t2 = Twice(21)
            n = Echo('four', 0)
            """);
        Assert.True(s.Succeeded, s.FailureMessage);
        double x = s.Store!.GetVariable("x"), y = s.Store!.GetVariable("y");
        Assert.Equal(20, x * y, 1e-6);
        Assert.Equal(x / y, s.Store!.GetVariable("b"), 1e-9);
        Assert.Equal(x - y, s.Store!.GetVariable("d"), 1e-9);
        Assert.Equal(280, s.Store!.GetVariable("T"), 1e-6);
        Assert.Equal(new[] { -4.0, 1, 3 }, new[] { s.Store!.GetVariable("z[1]"), s.Store!.GetVariable("z[2]"), s.Store!.GetVariable("z[3]") });
        Assert.Equal(42, s.Store!.GetVariable("t2"));
        Assert.Equal(4, s.Store!.GetVariable("n"));
    }

    [Fact]
    public void A_file_with_one_routine_is_named_after_it()
    {
        if (Library(32, "product.dlf", "-DEXTERNAL_ONE") is not { } file) return;
        Assert.Equal(24, Solve("$Include 'product.dlf'\np = Product(2, 3, 4)").Store!.GetVariable("p"));
        var routine = Assert.Single(ExternalRoutine.ListedIn(file));
        File.Copy(Library(64, "product.dlf64", "-DEXTERNAL_ONE")!, Path.Combine(_folder, "volume.dlf64"));
        Assert.Equal(24, Solve("$Include product.dlf64\np = Product(2, 3, 4)").Store!.GetVariable("p"));
        Assert.Contains("no such routine", Solve("$Include volume.dlf64\np = Volume(2, 3, 4)").FailureMessage); // the names must agree
        Assert.Equal((ExternalKind.Function, "P = Product(a, b, ...)"), (routine.Kind, routine.Example()));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    public void What_goes_wrong_in_a_routine_is_reported(int bits)
    {
        if (Library(bits) == null) return;
        string Says(string call) => Solve("$Include tools.dll\n" + call).FailureMessage ?? "";
        Assert.Contains("the first input is wrong", Says("a = Trouble(1)"));
        Assert.Contains("memory", Says("a = Trouble(3)"));
        Assert.Contains("division by zero", Says("a = Trouble(4)"));
        Assert.Contains("ended the program", Says("a = Trouble(5)"));
        Assert.Contains("4 outputs", Says("CALL MDAS(1, 2 : a, b)"));
        var warned = Solve("$Include tools.dll\na = Trouble(2)");
        Assert.True(warned.Succeeded);
        Assert.Contains(warned.Notes, w => w.Contains("outside the range"));
        Assert.Equal(6, Solve("$Include tools.dll\na = Trouble(6)").Store!.GetVariable("a")); // it still works after all that
    }

    [Fact]
    public void The_units_that_a_routine_tells_are_checked()
    {
        if (Library(32) == null) return;
        const string Call = "$Include tools.dll\nU = 5 [W/m^2-K]\nT_1 = 300 [K]\nq = HeatLoss(U, T_1, T_2)\n";
        var right = Solve(Call + "T_2 = 280 [K]");
        Assert.Empty(right.UnitReport!.Issues);
        Assert.True(DimensionalUnits.Parse(right.Store!.GetUnit("q")!).HasSameDimensions(DimensionalUnits.Parse("W/m^2")));
        Assert.Contains("T_2 in [K]", Assert.Single(Solve(Call + "T_2 = 280 [kPa]").UnitReport!.Issues).Message);
        Assert.Single(Solve(Call + "T_2 = 20 [C]").UnitReport!.Issues);
    }

    [Fact]
    public void A_file_that_is_no_DLL_is_refused()
    {
        File.WriteAllText(Path.Combine(_folder, "text.dll"), "MZ this is a text");
        Assert.Contains("text.dll", Solve("$Include text.dll\nx = 1").FailureMessage);
    }

    // ------------------------------------------------------------------ EES's own DLLs

    /// <summary>What LSE has built in, against the DLL that EES has it from. @ stands for an output.</summary>
    public static TheoryData<string, double, string[]> Own() => new()
    {
        { "EES_System/pwf.dlf", 1e-9, new[] { "PWF(20, 0.03, 0.08)", "PWF(10, 0, 0.05)", "PWF(15, 0.05, 0.05)" } },
        { "EES_System/GEN_EOS.dll", 1e-6, new[] { "1.2, 0.8, 0.1", "2, 5, 0.2", "0.8, 0.05, 0", "0.7, 0.3, 0.3", "1.05, 3" }
            .SelectMany(a => new[] { "Compress", "EnthDep", "EntrDep", "FugCoef" }.Select(f => $"{f}({a})")).ToArray() },
        // EES rounds the square root of 2 and the gas constant.
        { "EES_System/Peng_Robinson.dll", 1.5e-4, new[]
        {
            "CALL AB_PR(0.85, 0.5, 0.05 : @, @)", "CALL AB_PR(1.1, 2, 0.1 : @, @)", "Z_G_PR(0.3391, 0.04576)", "Z_L_PR(0.3391, 0.04576)", "Z_G_PR(0.5, 0.08)", "Z_L_PR(0.5, 0.08)",
            "H_DEP_PR(0.85, 0.05, 0.5748, 0.04576)", "S_DEP_PR(0.85, 0.05, 0.5748, 0.04576)", "PHI_PR(0.5748, 0.3391, 0.04576)",
            "CALL AB_MIX_PR(2, 0.3, 0.7, 0.4, 0.2, 0.05, 0.03, 0, 0.1, 0.1, 0 : @, @)", "CALL AB_MIX_PR(3, y[1..3], A[1..3], B[1..3], k[1..3,1..3] : @, @)",
            "PHI_I_PR(3, 1, 0.8, y[1..3], A[1..3], B[1..3], k[1..3,1..3])", "PHI_I_PR(3, 3, 0.8, y[1..3], A[1..3], B[1..3], k[1..3,1..3])",
            "DADT_MIX_PR(2, 300, 190.6, 305.3, 4.6e6, 4.87e6, 0.011, 0.1, 0.4, 0.6, 0, 0.02, 0.02, 0)"
        } },
        { "Libr/LIBR.dll", 4e-4, new[] { "'SI', 30, 50", "'SI', 90, 60", "'SI', 120, 64.5", "'Eng', 140, 50", "'ENG', 194, 60" }
            .SelectMany(a => new[] { "P", "H", "V", "Visc", "Cond" }.Select(f => $"{f}_LiBr({a})"))
            .Concat(new[] { "T_LiBr('SI', 5, 55)", "X_LiBr('SI', 60, 5)", "T_LiBr('Eng', 0.7, 55)", "X_LiBr('Eng', 140, 0.7)", "CALL Q_LiBr('SI', 300, 5, 55 : @, @, @, @, @)", "CALL Q_LiBr('Eng', 200, 0.7, 55 : @, @, @, @, @)", "CALL Q_LiBr('SI', 100, 5, 55 : @, @, @, @, @)" }).ToArray() },
        { "NASA/NASA.dlp", 4e-4, new[] { "CO2", "H2O", "N2", "O2", "CH4", "Ar", "OH", "C(gr)", "H2O(L)", "C8H18,isooctane", "NH3", "e-", "Fe(a)", "C" }
            .SelectMany(n => new[] { 300, n is "H2O(L)" ? 400 : n is "Fe(a)" ? 1000 : 1500 }.Select(t => $"CALL NASA('{n}', {t} : @, @, @)")).ToArray() },
        // One phase only: EES's phase equilibrium does not follow from its own Gibbs energy.
        { "EES_System/nh3h2o.dlp", 1e-3, new[] { "300, 20, 0.5", "250, 20, 0.2", "400, 20, 0.1", "300, 100, 0.8", "250, 110, 0.2", "300, 90, 0.95", "400, 1, 0.5", "500, 10, 0.9", "450, 40, 0.98", "300, 1, 0.999" }
            .Select(a => $"CALL NH3H2O(123, {a} : @, @, @, @, @, @, @, @)").ToArray() },
    };

    [Theory]
    [MemberData(nameof(Own))]
    public void The_same_as_in_EES(string dll, double tolerance, string[] calls)
    {
        if (CorpusFactAttribute.Folder is not { } examples || !OperatingSystem.IsWindows() && OctaveSession.OnPath("wine") == null) return;
        int outputs = 0;
        string model = "y[1..3] = [0.2, 0.3, 0.5]\nA[1..3] = [0.4, 0.3, 0.1]\nB[1..3] = [0.05, 0.04, 0.02]\nk[1,1..3] = [0, 0.1, 0.05]\nk[2,1..3] = [0.1, 0, 0.02]\nk[3,1..3] = [0.05, 0.02, 0]\n"
            + string.Join("\n", calls.Select(c => c.StartsWith("CALL") ? System.Text.RegularExpressions.Regex.Replace(c, "@", _ => $"r_{++outputs}") : $"r_{++outputs} = {c}"));
        LseExecutionResult built = Solve(model), ees = Solve($"$Include '{Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(examples))!, dll)}'\n" + model);
        Assert.True(built.Succeeded, built.FailureMessage);
        Assert.True(ees.Succeeded, ees.FailureMessage);
        var wrong = Enumerable.Range(1, outputs).Select(i => (i, Ours: built.Store!.GetVariable($"r_{i}"), Theirs: ees.Store!.GetVariable($"r_{i}")))
            .Where(r => Math.Abs(r.Ours - r.Theirs) > tolerance * Math.Max(Math.Abs(r.Theirs), 1e-3)).Select(r => $"r_{r.i}: LSE {r.Ours}, EES {r.Theirs}").ToList();
        Assert.True(wrong.Count == 0, string.Join("\n", wrong) + "\n" + model);
    }
}
