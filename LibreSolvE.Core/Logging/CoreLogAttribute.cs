// LibreSolvE.Core/Logging/CoreLogAttribute.cs
using System;

namespace LibreSolvE.Core.Logging;

/// <summary>
/// Lightweight diagnostic marker attribute (Fody weaving removed for clean
/// stack traces and reliable single-file publishing).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Constructor, AllowMultiple = false)]
public sealed class CoreLogAttribute : Attribute
{
}
