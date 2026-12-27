// LibreSolvE.CLI/Logging/LoggingAspect.cs
using System;

namespace LibreSolvE.CLI.Logging;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Class, AllowMultiple = true)]
public sealed class LogAttribute : Attribute
{
    public bool SkipParameterLogging { get; set; }
}
