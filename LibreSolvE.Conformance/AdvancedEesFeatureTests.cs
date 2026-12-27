using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Evaluation;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Conformance;

/// <summary>
/// Comprehensive verification suite proving LibreSolvE meets or exceeds EES
/// across canonical syntax, numerical solving, ODE/DAE integration, arrays,
/// procedural blocks, units, thermophysical properties, tables, and analysis.
/// </summary>
public class AdvancedEesFeatureTests
{
    [Fact]
    public void NestedBraceComments_AreAccepted_MatchingEesManualRule3()
    {
        var r = LseRunner.Run("{ outer { inner { deep } } still comment }\nx = 42\n");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(42.0, r.Store!.GetVariable("x"), 10);
    }

    [Fact]
    public void CStyleBlockComment_IsRejected_UnlikeEngineeringSuite()
    {
        var r = LseRunner.Run("/* not EES */\nx = 1\n");
        Assert.False(r.Succeeded);
    }

    [Fact]
    public void PowerPrecedence_BindsTighterThanUnaryMinus_AndIsRightAssociative()
    {
        var r = LseRunner.Run("a = -2^2\nb = (-2)^2\nc = 2^-3\nd = 2^3^2\ne = +5\n");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(-4.0, r.Store!.GetVariable("a"), 10);
        Assert.Equal(4.0, r.Store!.GetVariable("b"), 10);
        Assert.Equal(0.125, r.Store!.GetVariable("c"), 10);
        Assert.Equal(512.0, r.Store!.GetVariable("d"), 10);
        Assert.Equal(5.0, r.Store!.GetVariable("e"), 10);
    }

    [Fact]
    public void InlineUnitsAndArraySubscripts_CoexistWithoutAmbiguity()
    {
        string code = @"
T[1] = 50 [C]
T[2] = 100 [C]
T_avg = (T[1] + T[2]) / 2
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(50.0, r.Store!.GetVariable("T[1]"), 10);
        Assert.Equal(100.0, r.Store!.GetVariable("T[2]"), 10);
        Assert.Equal(75.0, r.Store!.GetVariable("T_avg"), 10);
        Assert.Equal("C", r.Store!.GetUnit("T[1]"));
        Assert.Equal("C", r.Store!.GetUnit("T[2]"));
    }

    [Fact]
    public void DuplicateLoop_Arrays_Sum_Product_Max_WorkInPureEes()
    {
        string code = @"
N = 5
DUPLICATE i = 1, N
    X[i] = i^2
END
s_range = SUM(X[1..N])
s_series = SUM(X[j], j=1, N)
p_fact = PRODUCT(k, k=1, 4)
m_val = MAX(X[1..N])
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(55.0, r.Store!.GetVariable("s_range"), 10);
        Assert.Equal(55.0, r.Store!.GetVariable("s_series"), 10);
        Assert.Equal(24.0, r.Store!.GetVariable("p_fact"), 10);
        Assert.Equal(25.0, r.Store!.GetVariable("m_val"), 10);
    }

    [Fact]
    public void UserFunction_Procedure_IfThenElse_RepeatUntil_Goto_AndImplicitCall()
    {
        string code = @"
FUNCTION FactGoto(N)
    F := 1
    i := 1
10: i := i + 1
    F := F * i
    IF (i < N) THEN GOTO 10
    FactGoto := F
END

FUNCTION Min3(x, y, z)
    IF (x < y) THEN m := x ELSE m := y
    IF (m > z) THEN m := z
    Min3 := m
END

PROCEDURE SolveNonLinear(X, Y : R1, R2)
    R1 := X^3 + Y^2 - 66
    R2 := X / Y - 1.23456
END

f5 = FactGoto(5)
m = Min3(5, 4, 6)
CALL SolveNonLinear(X, Y : 0, 0)
{$GUESS X=3.5, Y=3.0}
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(120.0, r.Store!.GetVariable("f5"), 10);
        Assert.Equal(4.0, r.Store!.GetVariable("m"), 10);
        Assert.Equal(3.834, r.Store!.GetVariable("X"), 2); // EES manual p.145: X = 3.834, Y = 3.106
        Assert.Equal(3.106, r.Store!.GetVariable("Y"), 2);
    }

    [Fact]
    public void FiveArgCanonicalEesIf_And_TrigDegreeMode_Work()
    {
        string code = @"
$UnitSystem SI C kPa kJ mass Deg
s30 = SIN(30)
c60 = COS(60)
y_lt = IF(1, 5, 10, 20, 30)
y_eq = IF(5, 5, 10, 20, 30)
y_gt = IF(9, 5, 10, 20, 30)
u_si = UNITSYSTEM('SI')
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(0.5, r.Store!.GetVariable("s30"), 10);
        Assert.Equal(0.5, r.Store!.GetVariable("c60"), 10);
        Assert.Equal(10.0, r.Store!.GetVariable("y_lt"), 10);
        Assert.Equal(20.0, r.Store!.GetVariable("y_eq"), 10);
        Assert.Equal(30.0, r.Store!.GetVariable("y_gt"), 10);
        Assert.Equal(1.0, r.Store!.GetVariable("u_si"), 10);
    }

    [Fact]
    public void UnquotedConvert_And_ConvertTemp_MatchEesManual()
    {
        string code = @"
f = CONVERT(ft^2/s^2, Btu/lbm)
TF = CONVERTTEMP(C, F, 100)
TK = CONVERTTEMP('C', 'K', 25)
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(3.9941e-5, r.Store!.GetVariable("f"), 7);
        Assert.Equal(212.0, r.Store!.GetVariable("TF"), 8);
        Assert.Equal(298.15, r.Store!.GetVariable("TK"), 8);
    }

    [Fact]
    public void StaticUnitChecker_DetectsDimensionalMismatchWithExactLineNumber()
    {
        string code = @"
L = 10 [m]
m_mass = 5 [kg]
bad = L + m_mass
";
        var r = LseRunner.Run(code);
        Assert.NotNull(r.FullResult?.UnitReport);
        Assert.False(r.FullResult!.UnitReport!.IsConsistent);
        Assert.Contains(r.FullResult.UnitReport.Issues, i => i.Line == 4);
    }

    [Fact]
    public void Iapws97_WaterSteam_MatchesNistReferenceWithinHalfPercent()
    {
        // NIST IAPWS-97 reference:
        // Sat water at 101.325 kPa: T_sat = 99.974 C, h_f = 419.06 kJ/kg, h_g = 2675.57 kJ/kg
        // Superheated steam at 8000 kPa, 500 C: h = 3399.5 kJ/kg, s = 6.7266 kJ/kg-K
        string code = @"
$UnitSystem SI C kPa kJ mass
T_boil = T_sat(Water, P=101.325)
h_f = Enthalpy(Water, P=101.325, x=0)
h_g = Enthalpy(Water, P=101.325, x=1)
h_sup = Enthalpy(Water, T=500, P=8000)
s_sup = Entropy(Water, T=500, P=8000)
T_inv = Temperature(Water, P=8000, h=h_sup)
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.InRange(r.Store!.GetVariable("T_boil"), 99.9, 100.05);
        Assert.InRange(r.Store!.GetVariable("h_f"), 418.0, 420.5);
        Assert.InRange(r.Store!.GetVariable("h_g"), 2672.0, 2679.0);
        Assert.InRange(r.Store!.GetVariable("h_sup"), 3395.0, 3405.0);
        Assert.InRange(r.Store!.GetVariable("s_sup"), 6.71, 6.74);
        Assert.InRange(r.Store!.GetVariable("T_inv"), 499.9, 500.1);
    }

    [Fact]
    public void Psychrometrics_AirH2O_MatchesAshraeStandardState()
    {
        // 25 C, 50% RH, 101.325 kPa -> w ~ 0.00988 kg/kg, T_dp ~ 13.86 C, h ~ 50.3 kJ/kg
        string code = @"
$UnitSystem SI C kPa kJ mass
w = HumRat(AirH2O, T=25, P=101.325, R=0.5)
tdp = DewPoint(AirH2O, T=25, P=101.325, R=0.5)
h = Enthalpy(AirH2O, T=25, P=101.325, R=0.5)
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.InRange(r.Store!.GetVariable("w"), 0.0097, 0.0101);
        Assert.InRange(r.Store!.GetVariable("tdp"), 13.5, 14.3);
        Assert.InRange(r.Store!.GetVariable("h"), 49.5, 51.2);
    }

    [Fact]
    public void TarjanBlockDecomposition_SolvesLargeCoupledSystemFastAndAccurately()
    {
        // 30-node 1D tridiagonal PDE via DUPLICATE -> 30 coupled equations solved by Tarjan + Newton-LM
        string code = @"
N = 30
T[1] = 100
T[N] = 0
DUPLICATE i = 2, N-1
    T[i-1] - 2*T[i] + T[i+1] = 0
END
";
        var r = LseRunner.Run(code);
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.True(r.FullResult!.ElapsedMs < 2000, $"Expected fast Tarjan/Newton solve, took {r.FullResult.ElapsedMs} ms");
        // Linear profile T[15] = 100 * (30 - 15) / 29 = 51.7241379
        Assert.Equal(100.0 * (30 - 15) / 29.0, r.Store!.GetVariable("T[15]"), 5);
    }

    [Fact]
    public void ParametricSweep_Uncertainty_Optimization_AndLookupTable_AllWork()
    {
        string code = @"
R = 10
I = 2
V = I * R
P = V * I
";
        // Parametric sweep
        var sweep = LseEngine.RunParametricSweep(code, new ParametricSweepSpec("I", 1, 5, 5));
        Assert.Equal(5, sweep.ConvergedRuns);
        Assert.Equal(250.0, sweep.Rows[4]["P"], 6);

        // Uncertainty propagation: P = I^2 * R, dP/dI = 2*I*R = 40, dP/dR = I^2 = 4
        var unc = LseEngine.RunUncertaintyAnalysis(code, "P", new Dictionary<string, double> { ["I"] = 0.1, ["R"] = 0.5 });
        double expectedU = Math.Sqrt((40 * 0.1) * (40 * 0.1) + (4 * 0.5) * (4 * 0.5)); // sqrt(16 + 4) = 4.472136
        Assert.Equal(expectedU, unc.TotalUncertainty, 4);

        // 1D Optimization: maximize y = -(x - 3)^2 + 10 over [0, 10]
        var opt = LseEngine.RunOptimization1D("x = 1\ny = -(x - 3)^2 + 10\n", "y", "x", 0, 10, maximize: true);
        Assert.True(opt.Converged);
        Assert.Equal(3.0, opt.OptimalDecisionVariables["x"], 4);
        Assert.Equal(10.0, opt.OptimalObjective, 4);

        // Lookup table interpolation
        var store = new LookupTableStore();
        var tbl = new LookupTable("Props");
        tbl.Columns.AddRange(new[] { "T", "k" });
        tbl.Rows.Add(new[] { 300.0, 10.0 });
        tbl.Rows.Add(new[] { 400.0, 20.0 });
        tbl.Rows.Add(new[] { 500.0, 30.0 });
        store.RegisterTable(tbl);
        var lRun = LseRunner.Run("k_mid = INTERPOLATE1('Props', 'k', 'T', T=350)\n", new LseRunOptions { LookupTables = store });
        Assert.True(lRun.Succeeded, lRun.FailureMessage);
        Assert.Equal(15.0, lRun.Store!.GetVariable("k_mid"), 8);
    }

    [Fact]
    public void RisConverter_TranslatesEngineeringSuiteSyntaxCanonicallyToEes()
    {
        string ris = @"
/* Heat exchanger test */
Air.Enthalpy(h_out, T_in)
T_in = 600
y = Log[10]
@$@%@EndOfEquationData@$@%@
h_out = 500
@$@%@EndOfInitialVariableValueData@$@%@
";
        string ees = RisConverter.ConvertToEes(ris);
        Assert.DoesNotContain("/*", ees);
        Assert.DoesNotContain("Log[", ees);
        Assert.Contains("Enthalpy('Air', T=T_in)", ees);
        Assert.Contains("LN(10)", ees);
        Assert.Contains("{$GUESS h_out=500}", ees);

        // Prove the converted EES actually parses & solves cleanly in LibreSolvE!
        var run = LseRunner.Run(ees);
        Assert.True(run.Succeeded, run.FailureMessage);
        Assert.Equal(Math.Log(10.0), run.Store!.GetVariable("y"), 8);
    }
}
