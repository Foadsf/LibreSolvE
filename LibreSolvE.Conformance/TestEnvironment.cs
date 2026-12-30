using System.Runtime.CompilerServices;

namespace LibreSolvE.Conformance;

internal static class TestEnvironment
{
    /// <summary>The tests must not depend on an EES library that happens to be set up on this computer.</summary>
    [ModuleInitializer]
    internal static void WithoutEesLibrary() => Environment.SetEnvironmentVariable("LSE_USERLIB_DIR", null);

    /// <summary>Nor may they leave anything among the user's own settings. The folder stays, because Wine takes long to set up a new one.</summary>
    [ModuleInitializer]
    internal static void WithoutSettingsOfTheUser()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LSE_DATA_FOLDER"))) Environment.SetEnvironmentVariable("LSE_DATA_FOLDER", Path.Combine(Path.GetTempPath(), $"LibreSolvE-tests-{Environment.UserName}"));
    }
}
