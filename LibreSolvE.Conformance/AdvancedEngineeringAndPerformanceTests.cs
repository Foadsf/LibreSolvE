// LibreSolvE.Conformance/AdvancedEngineeringAndPerformanceTests.cs
using System;
using System.Diagnostics;
using System.Linq;
using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>
/// Verifies EES-surpassing engineering capabilities and performance targets:
///   - Built-in Fluid Mechanics (Moody Colebrook-White), Heat Transfer (Gnielinski, Churchill-Bernstein,
///     Whitaker, LMTD, epsilon-NTU, View Factors, Blackbody Band Fraction), Compressible Gas Dynamics
///     (Isentropic, Normal Shock, Prandtl-Meyer), and Complex/Phasor algebra
///   - Multi-variable N-D bounded nonlinear optimization (Rosenbrock / 2D engineering design)
///   - 2D double-loop parametric sweeps
///   - Curve fitting (Linear, Polynomial, Exponential, Power-Law, Logarithmic with R^2 / RMSE)
///   - Self-contained HTML &amp; LaTeX Engineering Report generation with embedded SVG plots
///   - SparseNewton-RCM performance verification on large coupled 2D nonlinear PDEs.
/// </summary>
public class AdvancedEngineeringAndPerformanceTests
{
    [Fact]
    public void BuiltInHeatTransferFluidGasAndComplexLibraries_MatchTextbookBenchmarks()
    {
        string src = @"
$UnitSystem SI C kPa kJ mass Deg

{ 1. Fluid Mechanics: Colebrook-White Moody friction factor at Re=1e5, eps/D=0.001 }
f_moody = Moody_f(1e5, 0.001)

{ 2. Convection Heat Transfer }
Nu_db = Nu_Pipe_DittusBoelter(50000, 0.71, 1)
Nu_gn = Nu_Pipe_Gnielinski(50000, 0.71, f_moody)
Nu_fp = Nu_FlatPlate(1e5, 0.71)
Nu_cyl = Nu_Cylinder(1e4, 0.71)
Nu_sph = Nu_Sphere(100, 0.71)

{ 3. Heat Exchangers & Safe LMTD (including degenerate dT1 = dT2!) }
dT_lm_same = LMTD(40, 40)
dT_lm = LMTD(60, 20)
eps_cf = HX_Effectiveness_CounterFlow(2.0, 0.5)
eps_pf = HX_Effectiveness_ParallelFlow(2.0, 0.5)
eps_st = HX_Effectiveness_ShellTube(2.0, 0.5)

{ 4. Thermal Radiation: identical 1m x 1m parallel plates 1m apart -> exact F12 = 0.1998 }
F_12 = ViewFactor_ParallelPlates(1, 1, 1)
F_bb = Blackbody_Fraction(2897.8)

{ 5. Compressible Gas Dynamics: Mach 2.0, gamma = 1.4 }
T_T0 = Isentropic_T_ratio(2.0, 1.4)
P_P0 = Isentropic_P_ratio(2.0, 1.4)
A_Astar = Isentropic_Area_ratio(2.0, 1.4)
M2_shock = NormalShock_M2(2.0, 1.4)
P2_P1 = NormalShock_P_ratio(2.0, 1.4)
nu_PM = PrandtlMeyer(2.0, 1.4)

{ 6. Complex / Phasor AC Impedance: Z1 = 3 + j4, Z2 = 1 - j2 }
Z1_mag = Cmplx_Mag(3, 4)
Z1_ang = Cmplx_Angle(3, 4)
Zprod_re = Cmplx_MulRe(3, 4, 1, -2)
Zprod_im = Cmplx_MulIm(3, 4, 1, -2)
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        var s = res.Store!;

        Assert.InRange(s.GetVariable("f_moody"), 0.0220, 0.0224);       // Exact Colebrook: 0.02217
        Assert.InRange(s.GetVariable("Nu_db"), 110.0, 120.0);           // 115.6
        Assert.InRange(s.GetVariable("Nu_gn"), 100.0, 130.0);
        Assert.InRange(s.GetVariable("Nu_fp"), 185.0, 190.0);           // 0.664*sqrt(1e5)*0.71^(1/3) = 187.3
        Assert.InRange(s.GetVariable("Nu_cyl"), 45.0, 62.0);
        Assert.InRange(s.GetVariable("Nu_sph"), 6.0, 8.0);
        Assert.InRange(Math.Abs(s.GetVariable("dT_lm_same") - 40.0), 0.0, 1e-9);
        Assert.InRange(s.GetVariable("dT_lm"), 36.3, 36.5);             // 40 / ln(3) = 36.41
        Assert.InRange(s.GetVariable("eps_cf"), 0.76, 0.78);            // (1-exp(-1))/(1-0.5*exp(-1)) = 0.7745
        Assert.True(s.GetVariable("eps_cf") > s.GetVariable("eps_st"));
        Assert.True(s.GetVariable("eps_st") > s.GetVariable("eps_pf"));
        Assert.InRange(s.GetVariable("F_12"), 0.1995, 0.2002);          // Exact analytical: 0.199825
        Assert.InRange(s.GetVariable("F_bb"), 0.249, 0.252);            // Exact Wien peak fraction: 0.2501
        Assert.InRange(s.GetVariable("T_T0"), 0.555, 0.556);            // 1/1.8 = 0.55556
        Assert.InRange(s.GetVariable("P_P0"), 0.127, 0.1285);           // 0.12780
        Assert.InRange(s.GetVariable("A_Astar"), 1.687, 1.688);         // 1.6875
        Assert.InRange(s.GetVariable("M2_shock"), 0.577, 0.578);        // 0.57735
        Assert.InRange(s.GetVariable("P2_P1"), 4.499, 4.501);           // 4.500
        Assert.InRange(s.GetVariable("nu_PM"), 26.35, 26.40);           // 26.38 deg
        Assert.InRange(Math.Abs(s.GetVariable("Z1_mag") - 5.0), 0.0, 1e-9);
        Assert.InRange(s.GetVariable("Z1_ang"), 53.12, 53.14);
        Assert.InRange(Math.Abs(s.GetVariable("Zprod_re") - 11.0), 0.0, 1e-9);  // (3+4j)(1-2j) = 11 - 2j
        Assert.InRange(Math.Abs(s.GetVariable("Zprod_im") - (-2.0)), 0.0, 1e-9);
    }

    [Fact]
    public void MultiVariableNDOptimization_FindsExact2DOptimum()
    {
        // Maximize f(x, y) = 25 - (x - 3)^2 - 2*(y - 4)^2 on [0, 10] x [0, 10] => max = 25 at (3, 4)
        string src = @"
x = 1
y = 1
Obj = 25 - (x - 3)^2 - 2 * (y - 4)^2
";
        var opt = LseEngine.RunOptimizationND(
            src, "Obj",
            new[] { ("x", 0.0, 10.0), ("y", 0.0, 10.0) },
            maximize: true);

        Assert.True(opt.Converged);
        Assert.InRange(opt.OptimalObjective, 24.999, 25.001);
        Assert.InRange(opt.OptimalDecisionVariables["x"], 2.99, 3.01);
        Assert.InRange(opt.OptimalDecisionVariables["y"], 3.99, 4.01);
    }

    [Fact]
    public void ParametricSweep2D_CurveFitting_AndHtmlLatexReport_WorkEndToEnd()
    {
        // 1. 2D Parametric Sweep
        string src = "a = 2\nb = 3\nz = a^2 + 2*b";
        var sw2d = LseEngine.RunParametricSweep2D(
            src,
            new ParametricSweepSpec("a", 1, 3, 3),
            new ParametricSweepSpec("b", 1, 2, 2));
        Assert.Equal(6, sw2d.TotalRuns);
        Assert.Equal(6, sw2d.ConvergedRuns);
        Assert.Equal(13.0, sw2d.Rows.Last()["z"], 6);

        // 2. Curve Fitting (Quadratic, Exponential, Power-Law)
        double[] xs = { 1, 2, 3, 4, 5 };
        var polyFit = CurveFitter.Fit(xs, xs.Select(x => 1.5 + 2.0 * x + 0.5 * x * x).ToArray(), "poly2");
        Assert.True(polyFit.RSquared > 0.999999);
        Assert.InRange(polyFit.Coefficients[2], 0.4999, 0.5001);

        var expFit = CurveFitter.Fit(xs, xs.Select(x => 3.0 * Math.Exp(0.4 * x)).ToArray(), "exp");
        Assert.True(expFit.RSquared > 0.999999);
        Assert.InRange(expFit.Coefficients[0], 2.999, 3.001);
        Assert.InRange(expFit.Coefficients[1], 0.3999, 0.4001);

        var powFit = CurveFitter.Fit(xs, xs.Select(x => 2.5 * Math.Pow(x, 1.8)).ToArray(), "power");
        Assert.True(powFit.RSquared > 0.999999);
        Assert.InRange(powFit.Coefficients[1], 1.7999, 1.8001);

        // 3. Standalone HTML & LaTeX Report Generation with embedded SVG Property Plot
        string rankine = @"
$UnitSystem SI C kPa kJ mass
T_1 = 45.8; P_1 = 10; h_1 = Enthalpy(Water, P=P_1, x=0); s_1 = Entropy(Water, P=P_1, x=0)
P_2 = 8000; h_2 = h_1 + Volume(Water, P=P_1, x=0)*(P_2 - P_1); T_2 = Temperature(Water, P=P_2, h=h_2); s_2 = Entropy(Water, P=P_2, h=h_2)
P_3 = 8000; T_3 = 500; h_3 = Enthalpy(Water, T=T_3, P=P_3); s_3 = Entropy(Water, T=T_3, P=P_3)
P_4 = 10; h_4 = Enthalpy(Water, P=P_4, s=s_3); T_4 = Temperature(Water, P=P_4, h=h_4); s_4 = s_3
{$PROPPLOT T-s Water states=[1, 2, 3, 4] title=""Rankine Cycle T-s""}
";
        var res = LseEngine.Run(rankine);
        Assert.True(res.Succeeded, res.FailureMessage);
        string html = EngineeringReportGenerator.GenerateHtmlReport("Rankine Cycle", rankine, res);
        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("<svg", html);
        Assert.Contains("Rankine Cycle T-s", html);
        Assert.Contains("3399.", html);
        string tex = EngineeringReportGenerator.GenerateLatexSummary("Rankine Cycle", res);
        Assert.Contains("\\begin{align*}", tex);
    }

    [Fact]
    public void PerformanceGate_LargeCoupled2DNonlinearPde_SolvesFastWithForwardSparseNewton()
    {
        // Warmup JIT
        LseEngine.Run("x + y = 3; x - y = 1");
        string pde2d = @"
{$PDE domain x=[0, 1] Nx=15, y=[0, 1] Ny=15}
{$GUESS u=1.2, v=1.1}
u_ex = 1 + sin(pi * x) * sin(pi * y)
v_ex = 1 + 0.5 * sin(pi * x) * sin(pi * y)
f1 = 2 * pi^2 * sin(pi * x) * sin(pi * y) + u_ex^2 - v_ex
f2 = pi^2 * sin(pi * x) * sin(pi * y) + u_ex * v_ex
-LAP(u) + u^2 - v = f1
-LAP(v) + u * v = f2
{$BC boundary: u = 1, v = 1}
";
        var sw = Stopwatch.StartNew();
        var res = LseEngine.Run(pde2d);
        sw.Stop();
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.True(res.SolveReport!.MaxResidual < 1e-10);
        Assert.True(sw.ElapsedMilliseconds < 2500, $"Expected 338-unknown 2D nonlinear PDE < 2500 ms, took {sw.ElapsedMilliseconds} ms");
    }
}
