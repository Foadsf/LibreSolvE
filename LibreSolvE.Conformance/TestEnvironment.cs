using System.Runtime.CompilerServices;

namespace LibreSolvE.Conformance;

internal static class TestEnvironment
{
    /// <summary>The tests must not depend on an EES library that happens to be set up on this computer.</summary>
    [ModuleInitializer]
    internal static void WithoutEesLibrary() => Environment.SetEnvironmentVariable("LSE_USERLIB_DIR", null);
}
