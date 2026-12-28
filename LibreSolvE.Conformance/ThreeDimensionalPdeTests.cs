using System.Globalization;
using LibreSolvE.Core;
using Xunit;
using Xunit.Abstractions;

namespace LibreSolvE.Conformance;

/// <summary>Partial differential equations in three dimensions, against solutions known in closed form.</summary>
public class ThreeDimensionalPdeTests
{
    private readonly ITestOutputHelper _output;
    public ThreeDimensionalPdeTests(ITestOutputHelper output) => _output = output;

    private static double LargestError(LseExecutionResult result, string field, Func<double, double, double, double> exact)
    {
        Assert.True(result.Succeeded, result.FailureMessage);
        IReadOnlyList<int> n = result.PdeInfo!.GridCounts;
        double worst = 0;
        double X(string axis, int i) => result.Store!.GetVariable($"{axis}[{i}]");
        for (int i = 1; i <= n[0]; i++)
            for (int j = 1; j <= n[1]; j++)
                for (int k = 1; k <= n[2]; k++)
                    worst = Math.Max(worst, Math.Abs(result.Store!.GetVariable($"{field}[{i},{j},{k}]") - exact(X("x", i), X("y", j), X("z", k))));
        return worst;
    }

    /// <summary>div(u grad u) = 0 with u² = 10 + x² + y² - 2z². The fluxes between cells are exact for a quadratic u², so the error is rounding only.</summary>
    [Fact]
    public void Nonlinear_conduction_is_exact_when_the_fluxes_are()
    {
        var result = LseEngine.Run(@"
{$PDE domain x=[0, 1] Nx=6, y=[0, 2] Ny=7, z=[0, 1.5] Nz=8}
{$GUESS u=3}
{$BOUNDS u=[0.5, 10]}
DIV_GRAD(u, u) = 0
{$BC boundary: u = sqrt(10 + x^2 + y^2 - 2*z^2)}
");
        Assert.Equal(3, result.PdeInfo!.Dimensions);
        double error = LargestError(result, "u", (x, y, z) => Math.Sqrt(10 + x * x + y * y - 2 * z * z));
        Assert.True(error < 1e-9, $"largest error {error:E2}");
    }

    /// <summary>Two coupled nonlinear equations with u = sin(x) cos(y) exp(z/2) and v = 1 + x y z² : the error falls with the square of the cell size.</summary>
    [Fact]
    public void A_coupled_nonlinear_system_converges_with_second_order()
    {
        double Error(int n)
        {
            var result = LseEngine.Run($@"
{{$PDE domain x=[0, 1] Nx={n}, y=[0, 1] Ny={n}, z=[0, 1] Nz={n}}}
{{$GUESS u=0.5, v=1}}
ue = sin(x)*cos(y)*exp(z/2)
ve = 1 + x*y*z^2
LAP(u) + u*v = -1.75*ue + ue*ve
LAP(v) - v^2 + u*PD(v, x) = 2*x*y - ve^2 + ue*y*z^2
{{$BC boundary: u = sin(x)*cos(y)*exp(z/2), v = 1 + x*y*z^2}}
");
            return Math.Max(LargestError(result, "u", (x, y, z) => Math.Sin(x) * Math.Cos(y) * Math.Exp(z / 2)), LargestError(result, "v", (x, y, z) => 1 + x * y * z * z));
        }
        double coarse = Error(5), fine = Error(9);
        double order = Math.Log2(coarse / fine);
        _output.WriteLine($"errors {coarse:E3}, {fine:E3}, order {order:F2}");
        Assert.InRange(order, 1.8, 2.3);
    }

    /// <summary>
    /// Heat conduction in a cube with cold walls. On the grid, sin(πx) sin(πy) sin(πz) decays with the rate
    /// 12 a/h² sin²(πh/2) precisely, so this checks the time integration apart from the error of the grid.
    /// </summary>
    [Fact]
    public void Heat_in_a_cube_decays_at_the_rate_of_the_grid()
    {
        const int n = 7;
        const double a = 0.1, end = 0.2;
        var result = LseEngine.Run($@"
{{$PDE domain x=[0, 1] Nx={n}, y=[0, 1] Ny={n}, z=[0, 1] Nz={n}}}
{{$PDE time t=[0, {end.ToString(CultureInfo.InvariantCulture)}] dt=0.05 method=stiff}}
PD(Tc, t) = 0.1*LAP(Tc)
{{$BC boundary: Tc = 0}}
{{$IC t=0: Tc = sin(pi*x)*sin(pi*y)*sin(pi*z)}}
$UnitSystem SI rad
");
        Assert.True(result.PdeInfo!.IsTransient);
        double h = 1.0 / (n - 1), rate = 12 * a / (h * h) * Math.Pow(Math.Sin(Math.PI * h / 2), 2), left = Math.Exp(-rate * end);
        double error = LargestError(result, "Tc", (x, y, z) => left * Math.Sin(Math.PI * x) * Math.Sin(Math.PI * y) * Math.Sin(Math.PI * z));
        Assert.True(error < 1e-5, $"largest error {error:E2}, amplitude {left:F4}");
        Assert.Contains("Tc[4,4,4]", result.IntegralTable.Keys);
    }

    /// <summary>u = x² + y z + 2 x z: gradients on walls, a flux in the third direction and a mixed derivative are all exact for it.</summary>
    [Fact]
    public void Gradients_on_walls_and_mixed_derivatives_are_exact_for_a_quadratic()
    {
        var result = LseEngine.Run(@"
{$PDE domain x=[0, 1] Nx=5, y=[0, 1] Ny=4, z=[0, 1] Nz=6}
LAP(u) + PD(u, x, z) + PD(u, y, z) = 5
{$BC x=0: u = y*z}
{$BC x=1: PD(u, x) = 2 + 2*z}
{$BC y=0: u = x^2 + 2*x*z}
{$BC y=1: PD(u, y) + u = z + x^2 + z + 2*x*z}
{$BC z=0: u = x^2}
{$BC z=1: PD(u, z) = y + 2*x}
");
        double error = LargestError(result, "u", (x, y, z) => x * x + y * z + 2 * x * z);
        Assert.True(error < 1e-9, $"largest error {error:E2}");
    }

    [Fact]
    public void A_periodic_direction_has_no_walls()
    {
        // u = cos(2πx) (y + z): periodic along x, so no condition is given there
        var result = LseEngine.Run(@"
{$PDE domain x=[0, 1] Nx=8 periodic, y=[0, 1] Ny=4, z=[0, 1] Nz=4}
$UnitSystem SI rad
lambda = 4*8^2*sin(pi/8)^2
LAP(u) = -lambda*cos(2*pi*x)*(y + z)
{$BC boundary: u = cos(2*pi*x)*(y + z)}
");
        double error = LargestError(result, "u", (x, y, z) => Math.Cos(2 * Math.PI * x) * (y + z));
        Assert.True(error < 1e-9, $"largest error {error:E2}");
    }

    /// <summary>A second derivative in a condition at a wall used the value at the wall twice, which is wrong by more than 100%.</summary>
    [Fact]
    public void A_second_derivative_at_a_wall_is_taken_inward()
    {
        // u'' = 6x with u = x³ + 1; at x = 1 the condition is u'' = 6
        var result = LseEngine.Run(@"
{$PDE domain x=[0, 1] N=9}
PD(u, x, 2) + u = 6*x + x^3 + 1
{$BC x=0: u = 1}
{$BC x=1: PD(u, x, 2) + u = 8}
");
        Assert.True(result.Succeeded, result.FailureMessage);
        for (int i = 1; i <= 9; i++) Assert.Equal(Math.Pow((i - 1) / 8.0, 3) + 1, result.Store!.GetVariable($"u[{i}]"), 9);
    }

    /// <summary>
    /// The conductivity as an unknown of its own, as one writes it for a real material: about 5000 coupled equations, whose
    /// matrix needs pivots away from the diagonal. It failed after two minutes.
    /// </summary>
    [Fact]
    public void Conductivity_can_be_a_field_of_its_own()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = LseEngine.Run(@"
{$PDE domain x=[0, 1] Nx=16, y=[0, 2] Ny=15, z=[0, 1.5] Nz=15}
{$GUESS u=3}
k = 0.03*u
DIV_GRAD(k, u) = 0
{$BC boundary: u = sqrt(10 + x^2 + y^2 - 2*z^2)}
");
        double error = LargestError(result, "u", (x, y, z) => Math.Sqrt(10 + x * x + y * y - 2 * z * z));
        _output.WriteLine($"largest error {error:E2}, {clock.ElapsedMilliseconds} ms");
        Assert.True(error < 1e-8, $"largest error {error:E2}");
        Assert.True(clock.Elapsed.TotalSeconds < 30, $"{clock.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public void Mistakes_are_named()
    {
        string Fail(string source)
        {
            var result = LseEngine.Run(source);
            Assert.False(result.Succeeded);
            return result.FailureMessage!;
        }
        Assert.Contains("z=max", Fail("{$PDE domain x=[0, 1] Nx=4, y=[0, 1] Ny=4, z=[0, 1] Nz=4}\nLAP(u) = 0\n{$BC x=0: u = 0}\n{$BC x=1: u = 0}\n{$BC y=0: u = 0}\n{$BC y=1: u = 0}\n{$BC z=0: u = 0}"));
        Assert.Contains("the time", Fail("{$PDE domain x=[0, 1] N=9}\n{$PDE time t=[0, 1] dt=0.1}\nPD(T, t) = LAP(T)\n{$BC boundary: T = 0}\n{$IC t=0: T = sin(x)}"));
        Assert.Contains("nodes", Fail("{$PDE domain x=[0, 1] Nx=100, y=[0, 1] Ny=100, z=[0, 1] Nz=100}\nLAP(u) = 0\n{$BC boundary: u = 0}"));
        Assert.Contains("DIV_GRAD", Fail("{$PDE domain x=[0, 1] Nx=4, y=[0, 1] Ny=4}\nDIV(1, u) = 0\n{$BC boundary: u = 0}"));
        Assert.Contains("one, two or three", Fail("{$PDE domain x=[0, 1] N=4, y=[0, 1] N=4, z=[0, 1] N=4, w=[0, 1] N=4}\nLAP(u) = 0\n{$BC boundary: u = 0}"));
    }
}
