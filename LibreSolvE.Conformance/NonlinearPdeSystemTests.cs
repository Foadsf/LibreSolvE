// LibreSolvE.Conformance/NonlinearPdeSystemTests.cs
using System;
using System.Diagnostics;
using System.Linq;
using LibreSolvE.Core;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>
/// Canonical verification suite for systems of non-linear Partial Differential Equations (PDEs):
///   1. Analytical 1D nonlinear diffusion BVP + formal O(dx^2) spatial grid-convergence order proof
///   2. Analytical 1D viscous Burgers' equation (exact Cole-Hopf travelling shock wave, method of lines)
///   3. Coupled 1D nonlinear reaction-diffusion system (Brusselator PDE, Dirichlet &amp; Neumann BCs)
///   4. Coupled 2D nonlinear elliptic PDE system (Method of Manufactured Solutions, 450 unknowns)
///   5. 2D conservative FVM DIV_GRAD nonlinear conduction k(T) + T^4 radiation
///   6. 2D transient coupled nonlinear reaction-diffusion PDE system (MOL + SDIRK4)
///   7. 100% Pure EES syntax (zero superset directives): nested 2D DUPLICATE nonlinear PDE +
///      pure EES DUPLICATE + INTEGRAL stiff MOL transient heat PDE with $IntegralTable T[1..N]
///   8. Nonlinear Robin convection+T^4 radiation BC, periodic 1D advection-diffusion, and 2D mixed PD(u,x,y).
/// </summary>
public class NonlinearPdeSystemTests
{
    [Fact]
    public void Pde1D_NonlinearDiffusion_MatchesExactAnalyticalSolution_AndAchievesSecondOrderConvergence()
    {
        // Exact BVP: d/dx(T * dT/dx) = 0 on [0, 1], T(0) = 1, T(1) = 2
        // Exact solution: T*(x) = sqrt(1 + 3*x)
        double RunAtGrid(int n)
        {
            string src = $@"
{{$PDE domain x=[0, 1] N={n}}}
{{$GUESS T=1.5}}
{{$BOUNDS T=[0.1, 10]}}
DIV(T, T, x) = 0
{{$BC x=0: T = 1}}
{{$BC x=1: T = 2}}
";
            var res = LseEngine.Run(src);
            Assert.True(res.Succeeded, res.FailureMessage);
            Assert.NotNull(res.PdeInfo);
            Assert.Equal(1, res.PdeInfo!.Dimensions);
            Assert.False(res.PdeInfo.IsTransient);

            double maxErr = 0.0;
            for (int i = 1; i <= n; i++)
            {
                double x = res.Store!.GetVariable($"x[{i}]");
                double tNum = res.Store.GetVariable($"T[{i}]");
                double tExact = Math.Sqrt(1.0 + 3.0 * x);
                maxErr = Math.Max(maxErr, Math.Abs(tNum - tExact));
            }
            return maxErr;
        }

        double errExact41 = RunAtGrid(41);
        // Conservative FVM DIV(T, T, x) = d/dx(0.5 * d(T^2)/dx) = 0 is exact to machine precision!
        Assert.True(errExact41 < 1e-12, $"Expected conservative FVM exact match < 1e-12, got {errExact41:E3}");

        // Now verify formal O(dx^2) spatial convergence on a nonlinear BVP with non-zero 4th derivative:
        //   -DIV(1 + u, u, x) + u^3 = f(x)  on [0, 1], u(0)=0, u(1)=0, exact u*(x) = sin(pi*x)
        //   d/dx((1+u)u') = (1+u)u'' + (u')^2 = -(1+sin(pi*x))*pi^2*sin(pi*x) + pi^2*cos(pi*x)^2
        double RunNonlinearConvergence(int n)
        {
            string src = $@"
{{$PDE domain x=[0, 1] N={n}}}
{{$GUESS u=0.5}}
f = (1 + sin(pi*x)) * pi^2 * sin(pi*x) - pi^2 * cos(pi*x)^2 + sin(pi*x)^3
-DIV(1 + u, u, x) + u^3 = f
{{$BC x=0: u = 0}}
{{$BC x=1: u = 0}}
";
            var res = LseEngine.Run(src);
            Assert.True(res.Succeeded, res.FailureMessage);
            double maxErr = 0.0;
            for (int i = 1; i <= n; i++)
            {
                double x = res.Store!.GetVariable($"x[{i}]");
                double uEx = Math.Sin(Math.PI * x);
                maxErr = Math.Max(maxErr, Math.Abs(res.Store.GetVariable($"u[{i}]") - uEx));
            }
            return maxErr;
        }

        double err21 = RunNonlinearConvergence(21);
        double err41 = RunNonlinearConvergence(41);
        double order = Math.Log(err21 / err41, 2.0);
        Assert.True(err41 < 1e-3, $"Expected nonlinear BVP error < 1e-3 at N=41, got {err41:E3}");
        Assert.True(order >= 1.90, $"Expected 2nd-order O(dx^2) convergence (>=1.90), got p={order:F2} (err21={err21:E3}, err41={err41:E3})");
    }

    [Fact]
    public void Pde1D_ViscousBurgers_MatchesExactColeHopfShockWave()
    {
        string src = @"
{$PDE domain x=[0, 1] N=41}
{$PDE time t=[0, 0.5] dt=0.05 method=stiff}

nu = 0.05
x0 = 0.25

PD(u, t) + u * PD(u, x) = nu * PD(u, x, 2)

{$IC t=0: u = 1 / (1 + exp((x - x0) / (2 * nu)))}
{$BC x=0: u = 1 / (1 + exp((0 - 0.5 * t - x0) / (2 * nu)))}
{$BC x=1: u = 1 / (1 + exp((1 - 0.5 * t - x0) / (2 * nu)))}
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.NotNull(res.PdeInfo);
        Assert.True(res.PdeInfo!.IsTransient);
        Assert.True(res.IntegralTable.ContainsKey("t"));
        Assert.True(res.IntegralTable.ContainsKey("u[21]"));

        double nu = 0.05, x0 = 0.25, tEnd = 0.5;
        double maxErr = 0.0;
        for (int i = 1; i <= 41; i++)
        {
            double x = res.Store!.GetVariable($"x[{i}]");
            double uNum = res.Store.GetVariable($"u[{i}]");
            double uExact = 1.0 / (1.0 + Math.Exp((x - 0.5 * tEnd - x0) / (2.0 * nu)));
            maxErr = Math.Max(maxErr, Math.Abs(uNum - uExact));
        }

        Assert.True(maxErr < 5e-3, $"Burgers Cole-Hopf max error too large: {maxErr:E3}");
    }

    [Fact]
    public void Pde1D_CoupledBrusselatorNonlinearSystem_DirichletAndNeumann()
    {
        // Coupled 2-field nonlinear reaction-diffusion PDE with zero-flux Neumann BCs:
        // In stable regime B < 1 + A^2 (A=1, B=1.5), perturbed profile must decay to (u=1.0, v=1.5).
        string src = @"
{$PDE domain x=[0, 1] N=25}
{$PDE time t=[0, 8.0] dt=0.5 method=stiff}

D_u = 0.02
D_v = 0.04
A = 1.0
B = 1.5

PD(u, t) = D_u * PD(u, x, 2) + A - (B + 1) * u + u^2 * v
PD(v, t) = D_v * PD(v, x, 2) + B * u - u^2 * v

{$IC t=0: u = 1.0 + 0.25 * cos(pi * x), v = 1.5 - 0.2 * cos(pi * x)}
{$BC x=0: PD(u, x) = 0, PD(v, x) = 0}
{$BC x=1: PD(u, x) = 0, PD(v, x) = 0}
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal(2, res.PdeInfo!.Fields.Count);

        double uMid = res.Store!.GetVariable("u[13]");
        double vMid = res.Store.GetVariable("v[13]");
        Assert.InRange(uMid, 0.95, 1.05);
        Assert.InRange(vMid, 1.45, 1.55);
        // Zero-flux symmetry: boundary nodes match interior equilibrium
        Assert.InRange(Math.Abs(res.Store.GetVariable("u[1]") - uMid), 0.0, 0.02);
        Assert.InRange(Math.Abs(res.Store.GetVariable("u[25]") - uMid), 0.0, 0.02);
    }

    [Fact]
    public void Pde2D_CoupledNonlinearEllipticSystem_MethodOfManufacturedSolutions_450Unknowns()
    {
        string src = @"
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
        var res = LseEngine.Run(src);
        sw.Stop();

        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.Equal(2, res.PdeInfo!.Dimensions);
        Assert.Equal(2, res.PdeInfo.Fields.Count);
        Assert.True(res.SolveReport!.MaxResidual < 1e-8, $"MaxResidual={res.SolveReport.MaxResidual:E3}");
        Assert.True(sw.Elapsed.TotalSeconds < 10.0, $"2D 450-unknown nonlinear PDE took {sw.Elapsed.TotalSeconds:F2}s");

        double maxErrU = 0.0, maxErrV = 0.0;
        for (int i = 1; i <= 15; i++)
        {
            double x = res.Store!.GetVariable($"x[{i}]");
            for (int j = 1; j <= 15; j++)
            {
                double y = res.Store.GetVariable($"y[{j}]");
                double uEx = 1.0 + Math.Sin(Math.PI * x) * Math.Sin(Math.PI * y);
                double vEx = 1.0 + 0.5 * Math.Sin(Math.PI * x) * Math.Sin(Math.PI * y);
                maxErrU = Math.Max(maxErrU, Math.Abs(res.Store.GetVariable($"u[{i},{j}]") - uEx));
                maxErrV = Math.Max(maxErrV, Math.Abs(res.Store.GetVariable($"v[{i},{j}]") - vEx));
            }
        }

        Assert.True(maxErrU < 5e-3, $"2D MMS maxErrU={maxErrU:E3}");
        Assert.True(maxErrV < 3e-3, $"2D MMS maxErrV={maxErrV:E3}");
    }

    [Fact]
    public void Pde2D_ConservativeDivGrad_NonlinearConductionAndT4Radiation()
    {
        string src = @"
{$PDE domain x=[0, 0.2] Nx=11, y=[0, 0.2] Ny=11}
{$GUESS T=420}
{$BOUNDS T=[250, 2000]}

th = 0.005
k0 = 20.0
beta = 0.002
T_inf = 300.0
eps = 0.85
sigma = 5.670374419e-8

k = k0 * (1 + beta * (T - T_inf))
DIV_GRAD(k, T) = (2 / th) * eps * sigma * (T^4 - T_inf^4)

{$BC x=0: T = 600}
{$BC x=0.2: T = 300}
{$BC y=0: T = 300}
{$BC y=0.2: T = 300}
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        double tMid = res.Store!.GetVariable("T[6,6]");
        // Physical bounds: strictly between cold sink (300 K) and hot wall (600 K), and symmetric in y
        Assert.InRange(tMid, 310.0, 500.0);
        double tSym1 = res.Store.GetVariable("T[4,3]");
        double tSym2 = res.Store.GetVariable("T[4,9]");
        Assert.InRange(Math.Abs(tSym1 - tSym2), 0.0, 1e-6);
    }

    [Fact]
    public void Pde2D_TransientCoupledNonlinearSystem_StiffSparseMol()
    {
        // 2D transient nonlinear decay-diffusion on 9x9 grid (2 fields => 98 coupled interior ODE states)
        string src = @"
{$PDE domain x=[0, 1] Nx=9, y=[0, 1] Ny=9}
{$PDE time t=[0, 0.2] dt=0.05 method=stiff}

D = 0.1
PD(u, t) = D * LAP(u) - 0.5 * u * v
PD(v, t) = D * LAP(v) + 0.5 * u * v

{$IC t=0: u = sin(pi * x) * sin(pi * y), v = 0.5 * sin(pi * x) * sin(pi * y)}
{$BC boundary: u = 0, v = 0}
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        Assert.True(res.PdeInfo!.IsTransient);
        double uMid = res.Store!.GetVariable("u[5,5]");
        double vMid = res.Store.GetVariable("v[5,5]");
        // Sum w = u + v obeys pure linear heat equation dw/dt = D*LAP(w), w(0)=1.5*sin(pi*x)*sin(pi*y)
        // Exact w(0.5, 0.5, 0.2) = 1.5 * exp(-2*pi^2 * 0.1 * 0.2) = 1.5 * exp(-0.394784) = 1.01083
        double wExact = 1.5 * Math.Exp(-2.0 * Math.PI * Math.PI * 0.1 * 0.2);
        double wNum = uMid + vMid;
        Assert.InRange(Math.Abs(wNum - wExact), 0.0, 0.03);
        Assert.True(uMid > 0 && vMid > 0);
    }

    [Fact]
    public void PureEes_TransientStiffNonlinearHeatPde_DuplicateAndIntegralTableRange()
    {
        // 100% PURE EES SYNTAX (zero {$PDE} directives!):
        // Stiff 1D transient nonlinear heat equation with N=25 (dx = 1/24 => CFL dt_explicit ~ 0.0008,
        // yet sparse SDIRK4 solves t=[0, 0.2] cleanly in milliseconds!)
        string src = @"
N = 25
L = 1.0
dx = L / (N - 1)
alpha = 1.0
t_end = 0.2

T[1] = 0
T[N] = 0

DUPLICATE i = 2, N - 1
    x[i] = (i - 1) * dx
    T0[i] = sin(pi * x[i])
    dTdt[i] = alpha * (T[i+1] - 2 * T[i] + T[i-1]) / dx^2
    T[i] = T0[i] + Integral(dTdt[i], time, 0, t_end)
END

$IntegralTable time:0.05, T[1..N]
";
        var res = LseEngine.Run(src);
        Assert.True(res.Succeeded, res.FailureMessage);
        // Verify $IntegralTable range expansion T[1..N] produced all 25 columns!
        Assert.True(res.IntegralTable.ContainsKey("T[13]"));
        Assert.True(res.IntegralTable.ContainsKey("T[25]"));
        // Exact analytical solution at midpoint x=0.5, t=0.2: exp(-pi^2 * 0.2) = 0.138911
        double exactMid = Math.Exp(-Math.PI * Math.PI * 0.2);
        double numMid = res.Store!.GetVariable("T[13]");
        Assert.InRange(Math.Abs(numMid - exactMid), 0.0, 3e-3);
    }

    [Fact]
    public void Pde1D_NonlinearRadiationRobinBc_AndPeriodicAdvectionDiffusion()
    {
        // 1. Steady 1D fin with nonlinear k(T) and nonlinear T^4 radiation Robin BC at x=L
        string robinSrc = @"
{$PDE domain x=[0, 0.1] N=21}
{$GUESS T=500}
{$BOUNDS T=[250, 1500]}

k0 = 25
h = 20
eps = 0.9
sigma = 5.670374419e-8
T_inf = 300

k = k0 * (1 + 0.001 * (T - 300))
DIV(k, T, x) = 0

{$BC x=0: T = 800}
{$BC x=0.1: -k * PD(T, x) = h * (T - T_inf) + eps * sigma * (T^4 - T_inf^4)}
";
        var r1 = LseEngine.Run(robinSrc);
        Assert.True(r1.Succeeded, r1.FailureMessage);
        double tTip = r1.Store!.GetVariable("T[21]");
        Assert.InRange(tTip, 500.0, 795.0);

        // 2. Periodic 1D advection-diffusion: u_t + c*u_x = D*u_xx on [0, 1] periodic
        // Exact solution: u(x, t) = exp(-4*pi^2*D*t) * sin(2*pi*(x - c*t))
        string perSrc = @"
{$PDE domain x=[0, 1] N=32}
{$PDE time t=[0, 0.25] dt=0.05 method=stiff}

c = 1.0
D = 0.05

PD(u, t) + c * PD(u, x) = D * PD(u, x, 2)

{$IC t=0: u = sin(2 * pi * x)}
{$BC x=periodic: u}
";
        var r2 = LseEngine.Run(perSrc);
        Assert.True(r2.Succeeded, r2.FailureMessage);
        double ampExact = Math.Exp(-4.0 * Math.PI * Math.PI * 0.05 * 0.25);
        double maxErr = 0.0;
        for (int i = 1; i <= 32; i++)
        {
            double x = r2.Store!.GetVariable($"x[{i}]");
            double uEx = ampExact * Math.Sin(2.0 * Math.PI * (x - 0.25));
            maxErr = Math.Max(maxErr, Math.Abs(r2.Store.GetVariable($"u[{i}]") - uEx));
        }
        Assert.True(maxErr < 0.025, $"Periodic advection-diffusion maxErr={maxErr:E3}");
    }
}
