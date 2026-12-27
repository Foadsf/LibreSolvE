// LibreSolvE.GUI/Logging/LoggingAspect.cs
using System;

namespace LibreSolvE.GUI.AOP;

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Class, AllowMultiple = true)]
public sealed class LogAttribute : Attribute
{
    public bool SkipParameterLogging { get; set; }
    public static void LogMessage(string message, params object[] args) => Serilog.Log.Debug(message, args);
}
