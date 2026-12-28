using LibreSolvE.Core;
using Xunit;

namespace LibreSolvE.Conformance;

public class UnitSystemLineTests
{
    [Theory]
    [InlineData("x=1", "$UnitSystem Eng mass F psia Btu Deg\nx=1")]
    [InlineData("$UnitSystem SI C kPa {mine}\nx=1", "$UnitSystem Eng mass F psia Btu Deg {mine}\nx=1")]
    [InlineData("a=1\n  $unitsystem SI\r\n$UnitSystem Rad \"c\"\nx=1", "a=1\n  $unitsystem SI\r\n$UnitSystem Eng mass F psia Btu Deg \"c\"\nx=1")]
    [InlineData("$UnitSystem SI", "$UnitSystem Eng mass F psia Btu Deg")]
    public void Chosen_units_go_into_the_last_line_that_sets_them(string equations, string expected)
    {
        var units = new LibreSolvE.Core.Units.UnitSystemConfig { IsSI = false, TemperatureUnit = "F", PressureUnit = "psia", EnergyUnit = "Btu", TrigInDegrees = true };
        string written = units.WriteInto(equations);
        Assert.Equal(expected, written);
        Assert.Equal(units.ToString(), LseEngine.Run(written + "\ny=sin(30)").UnitSystem.ToString());
    }
}
