using LibreSolvE.Core.Connections;

namespace LibreSolvE.Core.Session;

/// <summary>What macros keep open between commands: the MATLAB language session and serial ports.</summary>
public sealed partial class ModelSession : IDisposable
{
    internal OctaveSession? Octave { get; set; }
    internal Dictionary<string, SerialLine> SerialLines { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal void CloseSerial(string port)
    {
        if (SerialLines.Remove(port, out var line)) line.Dispose();
    }

    public void Dispose()
    {
        Octave?.Dispose();
        Octave = null;
        foreach (var line in SerialLines.Values) line.Dispose();
        SerialLines.Clear();
    }
}
