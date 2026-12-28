using LibreSolvE.Core;
using LibreSolvE.Core.IO;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>$Include as EES files write it.</summary>
public sealed class IncludeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse_include").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private LseExecutionResult Run(string source)
    {
        string file = Path.Combine(_folder, "main.lse");
        File.WriteAllText(file, source);
        return LseEngine.RunFile(file);
    }

    [Theory]
    [InlineData("$Include 'part.ees'")]
    [InlineData("$Include part.ees")]
    [InlineData("$INCLUDE Part.EES  \"the cycle\"")]
    [InlineData("$include part.eez {the cycle}")]
    [InlineData("$Include sub folder\\part.txt")]
    [InlineData("$Include part.lib")]
    public void Equations_of_the_file_become_part_of_the_model(string line)
    {
        var part = new EesDocument { EquationsText = "a = 21" };
        EesBinaryCodec.WriteFile(part, Path.Combine(_folder, "part.ees"));
        EesBinaryCodec.WriteFile(part, Path.Combine(_folder, "part.eez"));
        Directory.CreateDirectory(Path.Combine(_folder, "sub folder"));
        File.WriteAllText(Path.Combine(_folder, "sub folder", "part.txt"), "a = 21");
        File.WriteAllText(Path.Combine(_folder, "part.lib"), "a = 21");

        var r = Run($"{line}\nb = 2 * a\n");
        Assert.True(r.Succeeded, r.FailureMessage);
        Assert.Equal(42, r.Store!.GetVariable("b"));
    }

    [Theory]
    [InlineData("$Include missing.ees", "missing.ees")]
    [InlineData("$Include 'missing.ees'", "missing.ees")]
    [InlineData("$Include", "needs the name")]
    [InlineData("$Include 'a.ees' 'b.ees'", "needs the name")]
    [InlineData("$Include '$USERLIB\\none.lib'", "none.lib")]
    public void What_cannot_be_included_is_an_error(string line, string message)
    {
        var r = Run($"{line}\nb = 1\n");
        Assert.False(r.Succeeded);
        Assert.Contains(message, r.FailureMessage);
    }

    [Fact]
    public void Macro_files_are_passed_over()
    {
        var r = Run("$Include plots.emf\nb = 1\n");
        Assert.True(r.Succeeded, r.FailureMessage);
    }
}
