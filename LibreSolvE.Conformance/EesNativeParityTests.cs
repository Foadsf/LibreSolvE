// LibreSolvE.Conformance/EesNativeParityTests.cs
// Conformance tests for native binary .EES codec, EES preprocessor directives,
// binspec-recovered solver/ODE algorithms, all 6 Minmaxu optimizers, curve fitting,
// and real F-Chart EES v10.561 binary validation.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Properties;
using LibreSolvE.Core.Units;
using Xunit;

namespace LibreSolvE.Conformance;

public class EesNativeParityTests
{
    private static readonly string? OfficialEesExamplesDir =
        Environment.GetEnvironmentVariable("EES_CORPUS_DIR");

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(-1.0)]
    [InlineData(1e-6)]
    [InlineData(1e-9)]
    [InlineData(Math.PI)]
    [InlineData(647.13)]
    [InlineData(-9999.0)]
    [InlineData(1.234567890123e18)]
    public void Float80_RoundTrip_ExactPrecision(double value)
    {
        byte[] buf = new byte[10];
        EesBinaryCodec.WriteFloat80(value, buf, 0);
        double decoded = EesBinaryCodec.ReadFloat80(buf, 0);
        if (value == 0.0)
            Assert.Equal(0.0, decoded);
        else
            Assert.InRange(Math.Abs(decoded - value) / Math.Abs(value), 0.0, 1e-14);
    }

    [Fact]
    public void EesBinaryCodec_WriteRead_RoundTripPreservesMetadata()
    {
        var doc = new EesDocument
        {
            VersionTag = "X10.561",
            EquationsText = "{ Test model }\nx^2 + y = 10\ny - x = 2\n",
            UnitSystem = new UnitSystemConfig
            {
                IsSI = true,
                MassBasis = "molar",
                TemperatureUnit = "K",
                PressureUnit = "bar",
                EnergyUnit = "kJ",
                TrigInDegrees = true
            },
            ResidualTolerance = 1e-7,
            ChangeTolerance = 1e-10,
            MaxIterations = 250
        };
        doc.Variables.Add(new EesVariableInfo
        {
            Name = "x",
            SolvedValue = 2.372281323,
            GuessValue = 2.0,
            LowerBound = 0.0,
            UpperBound = 10.0,
            Units = "m"
        });
        doc.Variables.Add(new EesVariableInfo
        {
            Name = "y",
            SolvedValue = 4.372281323,
            GuessValue = 4.0,
            Units = "m^2"
        });

        byte[] bin = EesBinaryCodec.WriteBinary(doc);
        Assert.True(EesBinaryCodec.IsBinaryEes(bin));

        var parsed = EesBinaryCodec.ReadBinary(bin);
        Assert.Equal("X10.561", parsed.VersionTag);
        Assert.True(parsed.IsBinarySource);
        Assert.Contains("x^2 + y = 10", parsed.EquationsText);
        Assert.True(parsed.UnitSystem.IsSI);
        Assert.Equal("molar", parsed.UnitSystem.MassBasis);
        Assert.Equal("K", parsed.UnitSystem.TemperatureUnit);
        Assert.Equal("bar", parsed.UnitSystem.PressureUnit);
        Assert.True(parsed.UnitSystem.TrigInDegrees);
        Assert.InRange(parsed.ResidualTolerance, 9e-8, 1.1e-7);
        Assert.InRange(parsed.ChangeTolerance, 9e-11, 1.1e-10);
        Assert.Equal(250, parsed.MaxIterations);
        Assert.Equal(2, parsed.Variables.Count);
        Assert.Equal("x", parsed.Variables[0].Name);
        Assert.Equal(0.0, parsed.Variables[0].LowerBound);
        Assert.Equal(10.0, parsed.Variables[0].UpperBound);
        Assert.Equal("m", parsed.Variables[0].Units);
        Assert.Null(parsed.Variables[1].LowerBound);
        Assert.Null(parsed.Variables[1].UpperBound);
    }

    [Fact]
    public void RtfStripper_DecodesEscapedEesCommentsAndEquations()
    {
        string rtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 MS Sans Serif;}}{\colortbl ;\red0\green0\blue255;}\cf1 \{!Comment\}\par x = 5\par y = x^2\par}";
        string clean = EesBinaryCodec.StripRtfToEesText(rtf);
        Assert.Contains("{!Comment}", clean);
        Assert.Contains("x = 5", clean);
        Assert.Contains("y = x^2", clean);
        Assert.DoesNotContain("fonttbl", clean);
        Assert.DoesNotContain("MS Sans Serif", clean);
    }

    [Fact]
    public void Preprocessor_IfIfNotDoLastAndRunMacroAfter_WorkCanonically()
    {
        string code = @"
$UnitSystem SI C kPa kJ mass
Fluid$ = 'Water'
$IFNOT ParametricTable
  x = 4
$ENDIF
$IF UnitSystem('SI')
  scale = 2
$ELSE
  scale = 10
$ENDIF
$IF Fluid$ = 'Water'
  y = x * scale
$ENDIF
$DoLast
  z = y + 100
$EndDoLast
$RunMacroAfter
  Solve
  Export 'out.txt'
$EndMacro
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal(4.0, res.Store!.GetVariable("x"), 6);
        Assert.Equal(8.0, res.Store.GetVariable("y"), 6);
        Assert.Equal(108.0, res.Store.GetVariable("z"), 6);
    }

    [Fact]
    public void StringFunctions_And_BrineFluidType_WorkCanonically()
    {
        string code = @"
s$ = 'LibreSolvE'
u$ = UpperCase$(s$)
l$ = LowerCase$(s$)
c$ = Copy$(s$, 6, 5)
n_len = StringLen(s$)
n_pos = StringPos('Solv', s$)
n_val = StringVal('42.5')
ft_water$ = FluidType$(Water)
ft_libr$ = FluidType$(LiBr_50)
rho_libr = Density(LiBr_50, T=25)
cp_licl = Cp(LiCl_30, T=25)
g_steam = Gibbs(Water, T=200, P=100)
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal("LIBRESOLVE", res.Store!.GetStringVariable("u$"));
        Assert.Equal("libresolve", res.Store.GetStringVariable("l$"));
        Assert.Equal("SolvE", res.Store.GetStringVariable("c$"));
        Assert.Equal(10.0, res.Store.GetVariable("n_len"), 6);
        Assert.Equal(6.0, res.Store.GetVariable("n_pos"), 6);
        Assert.Equal(42.5, res.Store.GetVariable("n_val"), 6);
        Assert.Equal("real", res.Store.GetStringVariable("ft_water$"));
        Assert.Equal("brine", res.Store.GetStringVariable("ft_libr$"));
        Assert.InRange(res.Store.GetVariable("rho_libr"), 1400.0, 1650.0);
        Assert.InRange(res.Store.GetVariable("cp_licl"), 2.0, 4.0);
        Assert.True(double.IsFinite(res.Store.GetVariable("g_steam")));
    }

    [Fact]
    public void Solver_BoundsAwareFD_And_BlockFlowDependencies_Verified()
    {
        string code = @"
{$GUESS x = 4.99999, y = 2.0}
{$BOUNDS x = [0, 5], y = [0, 10]}
a = 3
x + y = 7
x^2 - y = 18
z = x * y + a
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.InRange(res.Store!.GetVariable("x"), 4.52, 4.53); // x^2 + x - 25 = 0 => (-1 + sqrt(101))/2 = 4.5249378
        Assert.NotNull(res.SolveReport);
        Assert.True(res.SolveReport!.Blocks.Count >= 2);
        // Last block (z) must record dependency on earlier blocks
        Assert.Contains(res.SolveReport.Blocks, b => b.DependsOnBlocks != null && b.DependsOnBlocks.Count > 0);
    }

    [Fact]
    public void Ode_TrapezoidalRichardson_MatchesAnalyticalExponential()
    {
        string code = @"
$IntegralAutoStep Vary=1 Min=10 Max=1000 Reduce=1e-4 Increase=1e-6
k = 0.5
y = 1 + Integral(-k * y, t, 0, 2)
$IntegralTable t:0.5, y
";
        var opts = new LseRunOptions
        {
            SolverSettings = new SolverSettings { OdeMethod = OdeIntegrationMethod.TrapezoidalRichardson }
        };
        var res = LseEngine.Run(code, opts);
        Assert.True(res.Succeeded, res.FailureMessage);
        double expected = Math.Exp(-1.0);
        Assert.InRange(Math.Abs(res.Store!.GetVariable("y") - expected), 0.0, 5e-4);
    }

    [Theory]
    [InlineData(OptimizationAlgorithm.GoldenSection)]
    [InlineData(OptimizationAlgorithm.Quadratic)]
    [InlineData(OptimizationAlgorithm.Direct)]
    [InlineData(OptimizationAlgorithm.NelderMead)]
    [InlineData(OptimizationAlgorithm.VariableMetricBfgs)]
    [InlineData(OptimizationAlgorithm.Genetic)]
    public void Optimizers_AllSixMinmaxuAlgorithms_FindKnownOptimum(OptimizationAlgorithm algo)
    {
        string code = @"
x = 1
y = -(x - 3.2)^2 + 12.5
";
        var spec = new OptimizationSpec(
            "y",
            new[] { ("x", 0.0, 8.0) },
            Maximize: true,
            Algorithm: algo,
            Tolerance: 1e-4,
            MaxEvaluations: 160,
            GeneticPopulation: 16,
            GeneticGenerations: 14);
        var opt = LseEngine.RunOptimization(code, spec);
        Assert.True(opt.Converged);
        Assert.InRange(opt.OptimalDecisionVariables["x"], 2.9, 3.5);
        Assert.InRange(opt.OptimalObjective, 12.35, 12.51);
    }

    [Fact]
    public void Optimizers_2D_DirectAndBfgs_FindGlobalMinimum()
    {
        string code = @"
x = 0
y = 0
f = (x - 2.5)^2 + (y + 1.5)^2 + 4
";
        foreach (var algo in new[] { OptimizationAlgorithm.Direct, OptimizationAlgorithm.VariableMetricBfgs })
        {
            var opt = LseEngine.RunOptimization(code, new OptimizationSpec(
                "f",
                new[] { ("x", -2.0, 6.0), ("y", -5.0, 3.0) },
                Maximize: false,
                Algorithm: algo,
                MaxEvaluations: 250));
            Assert.True(opt.Converged);
            Assert.InRange(opt.OptimalDecisionVariables["x"], 2.2, 2.8);
            Assert.InRange(opt.OptimalDecisionVariables["y"], -1.8, -1.2);
            Assert.InRange(opt.OptimalObjective, 3.99, 4.15);
        }
    }

    [Fact]
    public void CurveFitEngine_QuadraticFit_RecoversExactCoefficients()
    {
        double[] xs = { 0, 1, 2, 3, 4, 5 };
        double[] ys = xs.Select(x => 1.5 - 2.0 * x + 0.75 * x * x).ToArray();
        var fit = CurveFitEngine.Fit(xs, ys, "poly2");
        Assert.InRange(fit.RSquared, 0.999999, 1.000001);
        Assert.InRange(fit.Rmse, 0.0, 1e-10);
        Assert.Equal(1.5, fit.Coefficients[0], 6);
        Assert.Equal(-2.0, fit.Coefficients[1], 6);
        Assert.Equal(0.75, fit.Coefficients[2], 6);
        Assert.Equal(120, fit.CurveX.Length);
    }

    [Fact]
    public void OfficialEesCorpus_All152BinariesDecodeAndCoreModelsMatchEesGroundTruth()
    {
        if (string.IsNullOrWhiteSpace(OfficialEesExamplesDir) || !Directory.Exists(OfficialEesExamplesDir))
            return; // Portable CI environment without optional local corpus path (set EES_CORPUS_DIR to enable)

        var eesFiles = Directory.GetFiles(OfficialEesExamplesDir, "*.ees", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(OfficialEesExamplesDir, "*.EES", SearchOption.AllDirectories))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f)
            .ToList();

        Assert.True(eesFiles.Count >= 150, $"Expected >=150 .EES examples, found {eesFiles.Count}");

        foreach (var file in eesFiles)
        {
            var doc = EesBinaryCodec.ReadFile(file);
            Assert.True(doc.IsBinarySource, $"{Path.GetFileName(file)} should be detected as binary EES");
            Assert.False(string.IsNullOrWhiteSpace(doc.EquationsText), $"{Path.GetFileName(file)} decoded empty equations");
        }

        // Verify numerical match against EES v10.561 stored ground-truth solutions in BasicEqn.EES & guesses.EES!
        var basicPath = Path.Combine(OfficialEesExamplesDir, "BasicEqn.EES");
        var basicDoc = EesBinaryCodec.ReadFile(basicPath);
        var basicRes = LseEngine.RunFile(basicPath);
        Assert.True(basicRes.Succeeded, $"BasicEqn.EES failed: {basicRes.FailureMessage}");
        foreach (var refVar in basicDoc.Variables.Where(v => v.SolvedValue.HasValue && v.Name is "x" or "y" or "alpha"))
        {
            double lseVal = basicRes.Store!.GetVariable(refVar.Name);
            double eesVal = refVar.SolvedValue!.Value;
            Assert.InRange(Math.Abs(lseVal - eesVal), 0.0, 1e-3 * Math.Max(1.0, Math.Abs(eesVal)));
        }

        var guessPath = Path.Combine(OfficialEesExamplesDir, "guesses.EES");
        var guessRes = LseEngine.RunFile(guessPath);
        Assert.True(guessRes.Succeeded, $"guesses.EES failed: {guessRes.FailureMessage}");
        Assert.InRange(Math.Abs(guessRes.Store!.GetVariable("x") - Math.Sqrt(5.0)), 0.0, 1e-6);
    }

    [Fact]
    public void EesBinaryCodec_ModifyAndResave_PreservesPostVariableTrailerLosslessly()
    {
        var doc = new EesDocument
        {
            VersionTag = "X10.561",
            EquationsText = "a = 2\nb = a + 3\n",
            RawPostVarTrailer = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x08, (byte)'L', (byte)'o', (byte)'o', (byte)'k', (byte)'u', (byte)'p', (byte)' ', (byte)'1' }
        };
        doc.Variables.Add(new EesVariableInfo { Name = "a", SolvedValue = 2, GuessValue = 1 });
        doc.Variables.Add(new EesVariableInfo { Name = "b", SolvedValue = 5, GuessValue = 1 });

        byte[] first = EesBinaryCodec.WriteBinary(doc);
        var loaded = EesBinaryCodec.ReadBinary(first);
        Assert.NotNull(loaded.RawPostVarTrailer);
        Assert.Equal(doc.RawPostVarTrailer, loaded.RawPostVarTrailer);

        // Modify equation text & re-save: post-variable trailer must remain byte-for-byte identical
        loaded.EquationsText = "a = 10\nb = a * 4\n";
        byte[] modified = EesBinaryCodec.WriteBinary(loaded);
        var reloaded = EesBinaryCodec.ReadBinary(modified);
        Assert.Contains("b = a * 4", reloaded.EquationsText);
        Assert.Equal(doc.RawPostVarTrailer, reloaded.RawPostVarTrailer);
    }

    [Fact]
    public void EesSyntaxSuperset_CaseArrayRangeConvertPercentSolidLiquidAndUnitConstants_Work()
    {
        string code = @"
$UnitSystem SI mass C kPa kJ Deg
Function SumSq(n, A[1..n])
    S := 0
    Duplicate i = 1, n
        S := S + A[i]^2
    End
    SumSq := S
End SumSq

Function SelectCoeff(Type$)
    Case Type$
        'A':: C[1..3] := [10, 20, 30]
        'B':: C[1..3] := [1, 2, 3]
        Else:: C[1..3] := [0, 0, 0]
    EndCase
    SelectCoeff := C[2]
End

n = 4
Duplicate i = 1, n
    X[i] = i
End
s2 = SumSq(n, X[1..n])
sel = SelectCoeff('A')
pct = 0.42 * Convert( , %)
rho_fe = rho_('Iron', 25 [C])
k_elbow = K_45deg_elbow(1e-5)
g_si = g#
p_atm = Po#
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal(30.0, res.Store!.GetVariable("s2"), 6); // 1+4+9+16
        Assert.Equal(20.0, res.Store.GetVariable("sel"), 6);
        Assert.Equal(42.0, res.Store.GetVariable("pct"), 6);
        Assert.InRange(res.Store.GetVariable("rho_fe"), 7800.0, 7950.0);
        Assert.InRange(res.Store.GetVariable("k_elbow"), 0.1, 0.5);
        Assert.InRange(res.Store.GetVariable("g_si"), 9.80, 9.81);
        Assert.InRange(res.Store.GetVariable("p_atm"), 101.3, 101.4);

        // Verify Eng unit-system constant adaptation
        var engRes = LseEngine.Run("$UnitSystem Eng mass F psia Btu Deg\ng_eng = g#\np_eng = Po#\n");
        Assert.True(engRes.Succeeded, engRes.FailureMessage);
        Assert.InRange(engRes.Store!.GetVariable("g_eng"), 32.17, 32.18);
        Assert.InRange(engRes.Store.GetVariable("p_eng"), 14.69, 14.70);
    }

    [Fact]
    public void ParallelAstCachedParametricSweep_ProducesExactOrderedResultsFast()
    {
        string code = @"
T = 100
y = T^2 + 2 * T - 5
";
        var tbl = LseEngine.RunParametricSweep(code, new ParametricSweepSpec("T", 1.0, 20.0, 20));
        Assert.Equal(20, tbl.ConvergedRuns);
        Assert.Equal(20, tbl.Rows.Count);
        Assert.Equal(-2.0, tbl.Rows[0]["y"], 6);
        Assert.Equal(435.0, tbl.Rows[19]["y"], 6);
    }

    [Fact]
    public void ComplexMode_NonlinearComplexEquation_SolvesExactComplexRoot()
    {
        string code = @"
$Complex On
$UnitSystem SI mass C kPa kJ Deg
z1 = 2 * CIS(60)
z^2 + 4 = 0
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        // z1 = 2*cos(60) + 2i*sin(60) = 1 + 1.73205i
        Assert.InRange(res.Store!.GetVariable("z1"), 0.999, 1.001);
        Assert.Contains("1.73205i", res.Store.GetUnit("z1"));
        // z = 0 +/- 2i
        Assert.InRange(Math.Abs(res.Store.GetVariable("z")), 0.0, 1e-6);
        Assert.Contains("2i", res.Store.GetUnit("z"));
    }

    [Fact]
    public void Residuals_ParenthesizedUnits_And_KelvinEconomicsCubicLibraries_Work()
    {
        string code = @"
P = 15 * Convert((lbm/ft^3)*(ft)/(s^2/ft), kPa)
pw = PWF(10, 0.03, 0.08)
b0 = Ber(1.0)
bi0 = Bei(1.0)
rc = RealCubicRoot(1, 0, 0, -27)
x^2 + y = 10
y - x = 2
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.True(res.Store!.GetVariable("P") > 0);
        Assert.InRange(res.Store.GetVariable("pw"), 7.0, 8.0);
        Assert.InRange(res.Store.GetVariable("b0"), 0.984, 0.985);
        Assert.InRange(res.Store.GetVariable("bi0"), 0.249, 0.250);
        Assert.InRange(res.Store.GetVariable("rc"), 2.9999, 3.0001);
        Assert.NotNull(res.SolveReport);
        Assert.True(res.SolveReport!.Residuals.Count >= 5);
        Assert.All(res.SolveReport.Residuals, r => Assert.InRange(r.Residual, 0.0, 1e-6));
    }

    [Fact]
    public void EmbeddedLookupTables_DecodeAndSolveOfficialCopperAndDragEesFiles()
    {
        if (string.IsNullOrWhiteSpace(OfficialEesExamplesDir) || !Directory.Exists(OfficialEesExamplesDir))
            return;

        var copperPath = Path.Combine(OfficialEesExamplesDir, "Copper.ees");
        var copperDoc = EesBinaryCodec.ReadFile(copperPath);
        Assert.True(copperDoc.EmbeddedLookupTables.HasTables, "Copper.ees should decode embedded Lookup 1 table");
        Assert.True(copperDoc.EmbeddedLookupTables.TryGetTable("Lookup 1", out var tbl));
        Assert.Equal(6, tbl.Rows.Count);
        Assert.Equal(200.0, tbl.Rows[0][0], 6);
        Assert.Equal(1200.0, tbl.Rows[5][0], 6);

        var copperRes = LseEngine.RunFile(copperPath);
        Assert.True(copperRes.Succeeded, $"Copper.ees failed: {copperRes.FailureMessage}");

        var dragPath = Path.Combine(OfficialEesExamplesDir, "drag.ees");
        var dragDoc = EesBinaryCodec.ReadFile(dragPath);
        Assert.True(dragDoc.EmbeddedLookupTables.TryGetTable("Lookup 1", out var dTbl));
        Assert.Equal(40, dTbl.Rows.Count);
        var dragRes = LseEngine.RunFile(dragPath);
        Assert.True(dragRes.Succeeded, $"drag.ees failed: {dragRes.FailureMessage}");
    }

    [Fact]
    public void Matrix2DArraySliceUnrolledSumAndMatrixInverse_SolveExact()
    {
        string code = @"
N = 3
A[1, 1..N] = [10, -1, -1]
A[2, 1..N] = [-1, 3.33, -1]
A[3, 1..N] = [-1, -1, 2]
B[1..N] = [940584, 4725, 0]
DUPLICATE i = 1, N
    B[i] = sum(A[i, k] * X[k], k = 1, N)
END
DUPLICATE i = 1, N
    DUPLICATE j = 1, N
        Id[i, j] = 1 - step(abs(i - j) - 1)
        Id[i, j] = sum(A[i, k] * Ainv[k, j], k = 1, N)
    END
END
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.InRange(res.Store!.GetVariable("Ainv[1,1]"), 0.11, 0.12);
        Assert.InRange(res.Store.GetVariable("X[1]"), 100000.0, 120000.0);
    }

    [Fact]
    public void BuiltInEngineeringLibrary_HxNasaNh3H2oCurveFit1DAndRk4_Work()
    {
        string code = @"
$UnitSystem SI mass C kPa kJ Deg
eps_cf = HX('counterflow', 2.0, 100, 200, 'epsilon')
eps_xu = HX('crossflow_both_unmixed', 0.432641, 72.577, 125.452, 'epsilon')
ntu_inv = HX('counterflow', eps_cf, 100, 200, 'NTU')
CALL NASA('OH', 1500 : cp_oh, h_oh, s_oh)
CALL NASA('C', 1000 : cp_c, h_c, s_c)
CALL NH3H2O(123, 353.15, 13.5, 0.38 : T_1, P_1, x_1, h_1, s_1, u_1, v_1, Qu1)
CALL NH3H2O(128, 388.15, 13.5, 1.0 : T_2, P_2, x_2, h_2, s_2, u_2, v_2, Qu2)
Function fRK4(x, y)
    fRK4 := (y + x)^2
End
y_rk4 = RK4(0, 1, 0.05, -1)
TU$ = UnitSystem$('Temperature')
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.InRange(res.Store!.GetVariable("eps_cf"), 0.77, 0.79);
        Assert.InRange(res.Store.GetVariable("eps_xu"), 0.31, 0.325);
        Assert.InRange(res.Store.GetVariable("ntu_inv"), 1.999, 2.001);
        Assert.True(res.Store.GetVariable("cp_oh") > 1.0 && res.Store.GetVariable("cp_c") > 0.5);
        Assert.InRange(res.Store.GetVariable("x_2"), 0.80, 0.99);
        // Exact analytical solution for y' = (y+x)^2, y(0) = -1 is y(x) = tan(x - pi/4) - x
        Assert.Equal(Math.Tan(1.0 - Math.PI / 4.0) - 1.0, res.Store.GetVariable("y_rk4"), 5);
        Assert.Equal("C", res.Store.GetStringVariable("TU$"));
    }

    [Fact]
    public void EnhancedConvergence_RationalDenominatorClearingAndPoleJump_SolveFromDefaultGuesses()
    {
        // Exact runaround_HX + Gas Turbine compressor efficiency pole-jump pattern from default guess=1.0
        string code = @"
$UnitSystem SI C kPa kJ mass deg
C_dot_h = 1.5
C_dot_c = 0.75
C_dot_L = 1.0
T_h_i = 200
T_c_i = 100
epsilon_h = 0.8
epsilon_c = 0.6
Q_dot = C_dot_c * (T_c_o - T_c_i)
Q_dot = C_dot_h * (T_h_i - T_h_o)
Q_dot = C_dot_L * (T_L_1 - T_L_2)
epsilon_h = Q_dot / (min(C_dot_L, C_dot_h) * (T_h_i - T_L_2))
epsilon_c = Q_dot / (min(C_dot_c, C_dot_L) * (T_L_1 - T_c_i))
epsilon = Q_dot / (min(C_dot_h, C_dot_c) * (T_h_i - T_c_i))
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        // Exact analytical solution: Q = 3600/89 kW, epsilon = 48/89 = 0.5393258427
        Assert.Equal(48.0 / 89.0, res.Store!.GetVariable("epsilon"), 10);
        Assert.Equal(100.0 + (3600.0 / 89.0) / 0.45, res.Store.GetVariable("T_L_1"), 8);
    }

    [Fact]
    public void OfficialEesCorpus_KeyRealWorldBenchmarks_SolveNatively()
    {
        if (string.IsNullOrWhiteSpace(OfficialEesExamplesDir) || !Directory.Exists(OfficialEesExamplesDir))
            return;

        string[] keyFiles =
        {
            "SteamCyc.ees", "Gas Turbine System.EES", "Matrix.ees", "Matrix2.ees",
            "HX_effectiveness.EES", "Absorp.ees", "curvefit.ees", "Rk4_test.ees",
            "runaround_HX.EES", "HeatEx.EES", "ChemEq.EES", "sonic_v.EES",
            "Diagram_graphics_control.EES", "Diagram_window_sliders.EES"
        };
        foreach (var fn in keyFiles)
        {
            string full = Path.Combine(OfficialEesExamplesDir, fn);
            if (!File.Exists(full)) continue;
            var r = LseEngine.RunFile(full);
            Assert.True(r.Succeeded, $"{fn} failed: {r.FailureMessage}");
        }
    }

    [Fact]
    public void Databases_NasaCea2041SpeciesAndCoolPropExpandedCatalogs_WorkNatively()
    {
        Assert.True(LibreSolvE.Core.Properties.NasaCeaDatabase.SpeciesCount >= 2000);
        Assert.True(LibreSolvE.Core.Properties.ThermophysicalProperties.SupportedFluids.Count >= 340);
        Assert.True(LibreSolvE.Core.Properties.ThermophysicalProperties.TotalSubstanceCount >= 2350);

        string code = @"
$UnitSystem SI K kPa kJ molar
CALL NASA('OH', 1500 : cp_OH, h_OH, s_OH)
CALL NASA('C(gr)', 1000 : cp_C, h_C, s_C)
CALL NASA('CO2', 2000 : cp_CO2, h_CO2, s_CO2)
mm_SF6 = MolarMass(SF6)
h_benz = Enthalpy_JANAF('C6H6', T=800)
T_sat_novec = T_sat(Novec649, P=101.325)
rho_ace = Density(Acetone, T=300, P=101.325)
k_alumina = Conductivity(Alumina, T=300)
k_aerogel = Conductivity(Aerogel, T=300)
rho_ti64 = Density(Ti_6Al_4V, T=300)
cp_pg = Cp(PG, T=300, C=30)
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.InRange(res.Store!.GetVariable("cp_OH"), 30.0, 36.0);
        Assert.InRange(res.Store.GetVariable("cp_C"), 18.0, 24.0);
        Assert.InRange(res.Store.GetVariable("cp_CO2"), 56.0, 63.0);
        Assert.InRange(res.Store.GetVariable("mm_SF6"), 145.5, 146.5);
        Assert.True(double.IsFinite(res.Store.GetVariable("h_benz")));
        Assert.InRange(res.Store.GetVariable("T_sat_novec"), 310.0, 335.0);
        // Under $UnitSystem ... molar, Density is kmol/m^3 (785 kg/m^3 / 58.08 kg/kmol ~ 11..15 kmol/m^3)
        Assert.InRange(res.Store.GetVariable("rho_ace"), 10.0, 16.0);
        Assert.InRange(res.Store.GetVariable("k_alumina"), 30.0, 42.0);
        Assert.InRange(res.Store.GetVariable("k_aerogel"), 0.010, 0.025);
        Assert.InRange(res.Store.GetVariable("rho_ti64"), 80.0, 110.0); // molar density of Ti_6Al_4V (~4430 / 46.5 = 95.3 kmol/m^3)
        Assert.InRange(res.Store.GetVariable("cp_pg"), 89.0, 92.0);       // kJ/kmol-K of the solution
    }

    [Fact]
    public void EesDllParity_GenEosPengRobinsonLiBrLiClAndViewFactors_AllAccurate()
    {
        string code = @"
$UnitSystem SI C kPa kJ mass
{ GEN_EOS Lee-Kesler }
Z_id = COMPRESS(1.5, 0.001, 0.2)
Z_real = COMPRESS(1.1, 1.5, 0.224)
h_dep_lk = ENTHDEP(1.1, 1.5, 0.224)
s_dep_lk = ENTRDEP(1.1, 1.5, 0.224)
phi_lk = FUGCOEF(1.1, 1.5, 0.224)

{ Peng-Robinson EOS }
CALL AB_PR(350, 304.13, 7377300, 0.224 : a_pr, b_pr, dadt_pr)
CALL AB_MIX_PR(0.5, a_pr, a_pr, b_pr, b_pr, 0.0 : am_pr, bm_pr)
Z_g = Z_G_PR(0.15, 0.04)
Z_l = Z_L_PR(0.15, 0.04)
phi_p = PHI_PR(0.15, 0.04, Z_g)

{ Aqueous LiBr / SSCLiBr / LiCl }
P_lb = P_LIBR(80, 0.55)
T_lb = T_LIBR(P_lb, 0.55)
X_lb = X_LIBR(80, P_lb)
h_lb = H_LIBR(80, 0.55)
T_cryst = LiBrSSCTCryst(0.62)
CALL LiBrSSCflash(h_lb + 40, P_lb * 0.5, 0.55 : T_fl, Q_fl, X_fl, hl_fl, hv_fl)
P_lc = P_LiCl(40, 0.30)
T_lc = T_LiCl(P_lc, 0.30)

{ 3D Radiation View Factors (analytical) }
F1_an = F3D_1(2, 2, 1)
F2_an = F3D_2(1, 2, 3)
F2_back = F3D_2(2, 1, 3)
F3_an = F3D_3(1, 1, 1)
F4_an = F3D_4(1, 2, 3)
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        var st = res.Store!;
        Assert.InRange(st.GetVariable("Z_id"), 0.995, 1.005);
        Assert.InRange(st.GetVariable("Z_real"), 0.45, 0.85);
        Assert.True(st.GetVariable("h_dep_lk") > 0.5);
        Assert.True(st.GetVariable("s_dep_lk") > 0.2);
        Assert.InRange(st.GetVariable("phi_lk"), 0.5, 0.95);
        Assert.Equal(st.GetVariable("a_pr"), st.GetVariable("am_pr"), 6);
        Assert.InRange(st.GetVariable("Z_g"), 0.80, 0.96);
        Assert.InRange(st.GetVariable("phi_p"), 0.80, 1.0);
        // LiBr round-trip T -> P -> T and T,P -> X
        Assert.Equal(80.0, st.GetVariable("T_lb"), 3);
        Assert.Equal(0.55, st.GetVariable("X_lb"), 3);
        Assert.InRange(st.GetVariable("T_cryst"), 25.0, 50.0);
        Assert.InRange(st.GetVariable("Q_fl"), 0.001, 0.25);
        Assert.Equal(40.0, st.GetVariable("T_lc"), 2);
        Assert.InRange(st.GetVariable("F1_an"), 0.4152, 0.4153);              // two 2 x 2 squares, 1 apart
        Assert.Equal(0.318997, st.GetVariable("F2_an"), 5);             // these two as computed by EES's own View Factors library
        Assert.Equal(0.771519, st.GetVariable("F4_an"), 5);
        Assert.Equal(1 * st.GetVariable("F2_an"), 2 * st.GetVariable("F2_back"), 9);     // reciprocity
        Assert.Equal((3 - Math.Sqrt(5)) / 2, st.GetVariable("F3_an"), 9);
    }

    [Fact]
    public void HandbookLibraries_HeatTransferThermocouplesMechanicsAndPhysics_WorkNatively()
    {
        string code = @"
$UnitSystem SI C kPa kJ mass
{ Internal & External Convection + Natural Convection + Pipe Dimensions }
CALL PipeFlow('Water', 40, 200, 0.5, 0.05, 10, 0.0001 : h_pipe, h_H, dP_pipe, Nu_pipe, f_pipe, Re_pipe)
CALL External_Flow_Plate('Air', 25, 75, 101.325, 5, 1.0 : Fd_p, h_p, Cf_p, Nu_p, Re_p)
CALL External_Flow_Cylinder('Air', 25, 75, 101.325, 5, 0.05 : Fd_c, h_c, Cd_c, Nu_c, Re_c)
CALL External_Flow_Sphere('Air', 25, 75, 101.325, 5, 0.05 : Fd_s, h_s, Cd_s, Nu_s, Re_s)
CALL FC_Plate_Vertical('Air', 80, 20, 101.325, 0.5 : h_fc, Nu_fc, Ra_fc)
CALL PipeDimensions(50, '40' : Do_2, Di_2, tw_2, A_2)

{ Boiling, Condensation, Fins, Shape Factors, Transient Conduction }
q_chf = Boiling_CHF('Water', 100)
h_cond = Condensation_Vertical_Plate('Water', 100, 90, 0.5)
eta_rect = Eta_Fin_Straight_Rect(0.002, 0.05, 50, 200)
eta_ann = Eta_Fin_Annular_Rect(0.002, 0.02, 0.05, 50, 200)
sf5 = SF_5(0.1, 0.2, 2, 5)
theta_wall = Transient_Plane_Wall(0.0, 0.5, 2.0)
rf_w = FoulingFactor('City Water')
eps_cu = Emissivity('Copper_Polished', 300)

{ NIST ITS-90 Thermocouples (Type K at 100 C = 4.096 mV) }
emf_K = VoltTC('K', 100)
T_K_inv = TempTC('K', emf_K)
emf_J = VoltTC('J', 200)
T_J_inv = TempTC('J', emf_J)

{ Mechanical Design & Physics }
CALL Inertia_Rect(0.1, 0.2 : A_r, Ix_r, Iy_r, Jo_r)
CALL Inertia_IBeam(0.1, 0.2, 0.01, 0.01 : A_i, Ix_i, Iy_i, Jo_i)
Kt_hole = SCF_Hole_Plate(0.02, 0.2)
D3_1 = Debye(1.0)
D_air_h2o = Fuller_Diffusion('Air', 'H2O', 25, 101.325)
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        var st = res.Store!;
        Assert.InRange(st.GetVariable("Re_pipe"), 12000.0, 30000.0);
        Assert.InRange(st.GetVariable("h_pipe"), 1000.0, 6000.0);
        Assert.InRange(st.GetVariable("h_p"), 8.0, 35.0);
        Assert.InRange(st.GetVariable("h_c"), 20.0, 80.0);
        Assert.InRange(st.GetVariable("h_s"), 20.0, 90.0);
        Assert.InRange(st.GetVariable("h_fc"), 3.0, 12.0);
        Assert.Equal(60.33, st.GetVariable("Do_2"), 4);
        Assert.Equal(Math.PI / 4 * 0.05251 * 0.05251, st.GetVariable("A_2"), 8);
        Assert.InRange(st.GetVariable("q_chf"), 0.8e6, 1.5e6);
        Assert.InRange(st.GetVariable("h_cond"), 4000.0, 12000.0);
        Assert.InRange(st.GetVariable("eta_rect"), 0.65, 0.95);
        Assert.InRange(st.GetVariable("eta_ann"), 0.65, 0.98);
        Assert.True(st.GetVariable("sf5") > 3.5);
        Assert.InRange(st.GetVariable("theta_wall"), 0.50, 0.72);
        Assert.Equal(0.00018, st.GetVariable("rf_w"), 5);
        Assert.Equal(0.03, st.GetVariable("eps_cu"), 3);
        Assert.InRange(st.GetVariable("emf_K"), 4.090, 4.102); // Exact NIST ITS-90 = 4.096 mV
        Assert.Equal(100.0, st.GetVariable("T_K_inv"), 3);
        Assert.Equal(200.0, st.GetVariable("T_J_inv"), 3);
        Assert.Equal(0.02, st.GetVariable("A_r"), 6);
        Assert.True(st.GetVariable("Ix_i") > 0);
        Assert.InRange(st.GetVariable("Kt_hole"), 2.65, 2.80);
        Assert.InRange(st.GetVariable("D3_1"), 0.67, 0.68); // Exact D_3(1) = 0.674415
        Assert.InRange(st.GetVariable("D_air_h2o"), 2.0e-5, 3.0e-5);
    }

    [Fact]
    public void UserlibLoader_LogParametricSweep_ContourGrid_AndLatexExport_AllWork()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"lse_userlib_test_{Guid.NewGuid():N}");
        string userlibDir = Path.Combine(tmpDir, "Userlib");
        Directory.CreateDirectory(userlibDir);
        try
        {
            File.WriteAllText(Path.Combine(userlibDir, "custom_math.lse"), "FUNCTION MyCube(x)\n  MyCube := x^3 + 2\nEND\n");
            File.WriteAllText(Path.Combine(userlibDir, "Props.csv"), "T,Val\n10,100\n20,400\n30,900\n");

            string model = "y = MyCube(3)\nv = INTERPOLATE('Props', 'Val', 'T', T=15)\n";
            var res = LseEngine.Run(model, new LseRunOptions { BaseDirectory = tmpDir });
            Assert.True(res.Succeeded, res.FailureMessage);
            Assert.Equal(29.0, res.Store!.GetVariable("y"), 6);
            // Cubic interpolation on exact y=T^2 points (10,100), (20,400), (30,900) yields exact 15^2 = 225
            Assert.Equal(225.0, res.Store.GetVariable("v"), 4);

            // Log-spaced parametric sweep
            var sw = LseEngine.RunParametricSweep("x = 1\ny = x^2\n", new ParametricSweepSpec("x", 1.0, 100.0, 3, IsLogSpaced: true));
            Assert.Equal(3, sw.ConvergedRuns);
            Assert.Equal(10.0, sw.Rows[1]["x"], 6);
            Assert.Equal(100.0, sw.Rows[1]["y"], 6);

            // Parallel 2D contour grid
            var grid = LseEngine.RunContourGrid("x = 1\ny = 1\nz = x^2 + 2*y\n", "x", 0, 4, "y", 0, 2, "z", 5, 3);
            Assert.Equal(15, grid.ConvergedCells);
            Assert.Equal(20.0, grid.ZMatrix[2, 4], 6); // x=4, y=2 => 16+4=20

            // LaTeX engineering summary
            string tex = EngineeringReportGenerator.GenerateLatexSummary("TestModel", res);
            Assert.Contains("\\begin{tabular}", tex);
            Assert.Contains("MyCube", tex, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void EesParity_Interpolate2D_Interpolate2DM_NLookupRowsCols_AndPsychrometricsWR()
    {
        var tables = new LookupTableStore();

        // 1. 3-column structured grid for Interpolate2D (z = 2*x + 3*y)
        var grid = new LookupTable("Map2D", new[] { "X", "Y", "Z" });
        foreach (double x in new[] { 10.0, 20.0, 30.0 })
            foreach (double y in new[] { 1.0, 2.0, 3.0 })
                grid.Rows.Add(new[] { x, y, 2.0 * x + 3.0 * y });
        tables.AddTable(grid);

        // 2. Matrix layout table for Interpolate2DM (Row 0 = col keys [NaN, 100, 200], Col 0 = row keys [NaN, 1, 2])
        var mat = new LookupTable("Mat2D", new[] { "RowKey", "C100", "C200" });
        mat.Rows.Add(new[] { double.NaN, 100.0, 200.0 });
        mat.Rows.Add(new[] { 1.0, 10.0, 20.0 });
        mat.Rows.Add(new[] { 2.0, 30.0, 50.0 });
        tables.AddTable(mat);

        string code = @"
$UnitSystem SI C kPa kJ mass
z_interp = Interpolate2D('Map2D', 'Z', X, Y, X=15, Y=2.5)
m_interp = Interpolate2DM('Mat2D', 150, 1.5)
nr = NLookupRows('Map2D')
nc = NLookupCols('Map2D')
ig_air = IsIdealGas('Air')
ig_steam = IsIdealGas('Steam')
P_atm = 101.325
w3 = 0.010
rh3 = 1.0
T3 = Temperature(AirH2O, P=P_atm, w=w3, r=rh3)
h3 = Enthalpy(AirH2O, P=P_atm, w=w3, r=rh3)
";
        var res = LseEngine.Run(code, new LseRunOptions { LookupTables = tables });
        Assert.True(res.Succeeded, res.FailureMessage);
        var st = res.Store!;
        Assert.Equal(37.5, st.GetVariable("z_interp"), 6); // 2*15 + 3*2.5 = 37.5
        Assert.Equal(27.5, st.GetVariable("m_interp"), 6); // avg of 10,20,30,50 = 27.5
        Assert.Equal(9.0, st.GetVariable("nr"), 6);
        Assert.Equal(3.0, st.GetVariable("nc"), 6);
        Assert.Equal(1.0, st.GetVariable("ig_air"), 6);
        Assert.Equal(0.0, st.GetVariable("ig_steam"), 6);
        Assert.InRange(st.GetVariable("T3"), 13.5, 14.5); // Saturation T at w=0.010, P=101.325 kPa is ~14.0 C
        Assert.InRange(st.GetVariable("h3"), 38.0, 41.0);
    }

    [Fact]
    public void EesParity_ImplicitOdeBalance_DaeHelpers_AndArrayRangeProcWithMaxCalls()
    {
        string code = @"
Procedure FillVals(N : A[1..4])
$maxCalls 5
  i = 0
  repeat
    i = i + 1
    A[i] = i * 2
  until (i >= N)
end
N = 4
Call FillVals(N : A[1..N])
sumA = sum(A[1..N])
{Implicit integral balance: 2*(y - 1) = integral(-2*y, t, 0, 1) => dy/dt = -y, y(0)=1 => y(1)=exp(-1)}
2*(y - 1) = integral(-2*y, t, 0, 1)
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal(20.0, res.Store!.GetVariable("sumA"), 6);
        Assert.InRange(Math.Abs(res.Store.GetVariable("y") - Math.Exp(-1.0)), 0.0, 5e-3);
    }

    [Fact]
    public void EesParity_ChemEq_UnboundedPositiveEquilibriumConvergesToPhysicalRoot()
    {
        string code = @"
$UnitSystem SI K bar kJ molar
Function Gibbs(IG$, T, P_ref)
  Gibbs := Enthalpy(IG$, T=T) - T * Entropy(IG$, T=T, P=P_ref)
End
a = 12.5 * 1.2
T = 1850
P = 1
P_ref = 1
R = R#
8 - b - c = 0
18 - 2*d = 0
2*a - 2*b - c - d - 2*f - g = 0
a*3.76*2 - 2*e - g = 0
n_tot = b + c + d + e + f + g
y_CO2 = b/n_tot; y_CO = c/n_tot; y_H2O = d/n_tot; y_N2 = e/n_tot; y_O2 = f/n_tot; y_NO = g/n_tot
g_CO2 = Gibbs('CO2', T, P_ref)
g_CO  = Gibbs('CO', T, P_ref)
g_N2  = Gibbs('N2', T, P_ref)
g_O2  = Gibbs('O2', T, P_ref)
g_NO  = Gibbs('NO', T, P_ref)
DG1 = 0.5*g_O2 + g_CO - g_CO2
DG2 = 2*g_NO - g_O2 - g_N2
DG1 = -R*T*ln(K_1)
DG2 = -R*T*ln(K_2)
K_1 = y_CO * sqrt(y_O2 * P / P_ref) / y_CO2
K_2 = y_NO^2 / (y_O2 * y_N2)
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        var st = res.Store!;
        Assert.InRange(st.GetVariable("b"), 7.9, 8.0);
        Assert.InRange(st.GetVariable("c"), 1e-4, 0.1);
        Assert.InRange(st.GetVariable("f"), 2.3, 2.6);
        Assert.InRange(st.GetVariable("g"), 0.05, 0.25);
    }

    [Fact]
    public void CraneMinorLosses_BrineConcentration_AndNoInventedExchangerData()
    {
        string code = @"
$UnitSystem SI C kPa kJ mass
K_exit = K_Sharp_Edged_Pipe_Exit('turbulent')
K_inlet = K_Sharp_Edged_Pipe_Inlet(0.05)
K_bend = K_ReturnBend(0.001)
ang = ANGLEDEG(1, 1)
rho_eg = Density(EG, T=20, C=40)
cp_pg = Cp(PG, T=20, C=30)
";
        var res = LseEngine.Run(code);
        Assert.True(res.Succeeded, res.FailureMessage);
        var st = res.Store!;
        // The Kays and London surfaces are measured data in EES's own library; LSE used to invent coefficients for them.
        var chx = LseEngine.Run("CALL CHX_geom_finned_tube('fc_tubes_s80-38T' : D_h)");
        Assert.False(chx.Succeeded);
        Assert.Contains("LSE_USERLIB_DIR", chx.FailureMessage);
        Assert.Equal(1.0, st.GetVariable("K_exit"), 4);
        Assert.Equal(0.5, st.GetVariable("K_inlet"), 4);
        Assert.True(st.GetVariable("K_bend") > 0);
        Assert.Equal(45.0, st.GetVariable("ang"), 6);
        Assert.InRange(st.GetVariable("rho_eg"), 1020.0, 1100.0);
        Assert.InRange(st.GetVariable("cp_pg"), 3.0, 4.2);
    }

    [Fact]
    public void OfficialEesCorpus_All143TopLevelExamples_SolveNatively()
    {
        if (string.IsNullOrWhiteSpace(OfficialEesExamplesDir) || !Directory.Exists(OfficialEesExamplesDir))
            return;

        var topFiles = Directory.GetFiles(OfficialEesExamplesDir, "*.ees", SearchOption.TopDirectoryOnly)
            .Concat(Directory.GetFiles(OfficialEesExamplesDir, "*.EES", SearchOption.TopDirectoryOnly))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f)
            .ToList();

        Assert.True(topFiles.Count >= 140, $"Expected >=140 top-level EES examples, found {topFiles.Count}");
        var failures = new List<string>();
        foreach (var file in topFiles)
        {
            var res = LseEngine.RunFile(file);
            if (!res.Succeeded)
                failures.Add($"{Path.GetFileName(file)}: {res.FailureMessage}");
        }
        Assert.True(failures.Count == 0, $"{failures.Count}/{topFiles.Count} Official EES examples failed:\n" + string.Join("\n", failures.Take(20)));
    }
}
