using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.IO;
using Xunit;
using Xunit.Abstractions;

namespace LibreSolvE.Conformance;

/// <summary>Needs F-Chart's example files, which are not ours to publish. Reported as skipped, never as passed, without them.</summary>
public sealed class CorpusFactAttribute : FactAttribute
{
    public const string Variable = "EES_CORPUS_DIR";
    public static string? Folder => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } d && Directory.Exists(d) ? d : null;

    public CorpusFactAttribute()
    {
        if (Folder == null) Skip = $"Set {Variable} to the Examples folder of an EES installation.";
    }
}

/// <summary>A <see cref="CorpusFactAttribute"/> with several cases.</summary>
public sealed class CorpusTheoryAttribute : TheoryAttribute
{
    public CorpusTheoryAttribute() => Skip = new CorpusFactAttribute().Skip;
}

/// <summary>EES's own example files: read, written back, solved, and compared with the solutions EES saved in them.</summary>
public class EesCorpusTests
{
    private readonly ITestOutputHelper _output;
    public EesCorpusTests(ITestOutputHelper output) => _output = output;

    private static List<string> Files() => Directory.EnumerateFiles(CorpusFactAttribute.Folder!)
        .Where(f => Path.GetExtension(f).Equals(".ees", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    [CorpusFact]
    public void Every_file_is_written_back_byte_for_byte()
    {
        var problems = new List<string>();
        foreach (string file in Files())
        {
            byte[] original = File.ReadAllBytes(file);
            var doc = EesBinaryCodec.ReadBytes(original, file);
            foreach (var (what, copy) in new[] { ("read and written", doc), ("copied for editing", doc.CloneForEditing()) })
            {
                byte[] written = EesBinaryCodec.WriteBinary(copy);
                if (written.AsSpan().SequenceEqual(original)) continue;
                int at = Enumerable.Range(0, Math.Min(written.Length, original.Length)).FirstOrDefault(i => written[i] != original[i], -1);
                problems.Add($"{Path.GetFileName(file)} {what}: {original.Length} -> {written.Length} bytes, first difference at {at}");
            }
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differences\n" + string.Join("\n", problems.Take(30)));
    }

    /// <summary>Tables, plots and diagrams are read as records, not guessed at; files from before EES 9.37 have another layout.</summary>
    [CorpusFact]
    public void The_contents_of_every_file_are_read_as_records()
    {
        var docs = Files().Select(f => (Name: Path.GetFileName(f), Doc: EesBinaryCodec.ReadBytes(File.ReadAllBytes(f), f))).ToList();
        Assert.All(docs, d => Assert.True(d.Doc.Sections != null, d.Name));
        _output.WriteLine($"{docs.Count} files, of which old: {string.Join(", ", docs.Where(d => d.Doc.IsOldLayout).Select(d => $"{d.Name} ({d.Doc.Variables.Count} variables, {d.Doc.ParametricTables.Count} tables, {d.Doc.Plots.Count} plots)"))}");
        Assert.InRange(docs.Count(d => d.Doc.IsOldLayout), 1, 3);
    }

    /// <summary>Changing one equation leaves everything behind the equations (variables, tables, plots, diagram) as it was.</summary>
    [CorpusFact]
    public void An_edited_equation_changes_nothing_else_in_the_file()
    {
        var problems = new List<string>();
        foreach (string file in Files())
        {
            byte[] original = File.ReadAllBytes(file);
            var doc = EesBinaryCodec.ReadBytes(original, file).CloneForEditing();
            doc.EquationsText += "\nlse_added = 1\n";
            byte[] written = EesBinaryCodec.WriteBinary(doc);
            if (!Tail(written).SequenceEqual(Tail(original))) problems.Add(Path.GetFileName(file));
            else if (!EesBinaryCodec.ReadBytes(written, file).EquationsText.Contains("lse_added = 1")) problems.Add(Path.GetFileName(file) + ": the edit is lost");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        static ReadOnlySpan<byte> Tail(byte[] b) => b.AsSpan(20 + (int)BitConverter.ToUInt32(b, 16));
    }

    /// <summary>
    /// Data/ees-corpus-baseline.txt holds the verdict for every file, including those that do not agree. A file may only move to a better
    /// one; then the baseline is to be updated.
    /// </summary>
    [CorpusFact]
    public void Solutions_agree_with_EES_at_least_as_well_as_recorded()
    {
        var expected = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "ees-corpus-baseline.txt"))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')).ToDictionary(p => p[1], p => Enum.Parse<EesAgreement>(p[0]));
        var results = Files().AsParallel().WithDegreeOfParallelism(Math.Max(1, Environment.ProcessorCount / 2))
            .Select(f => EesStoredSolutionComparer.CompareFile(f, timeoutSeconds: 20)).ToDictionary(r => Path.GetFileName(r.File));
        foreach (var group in results.Values.GroupBy(r => r.Agreement).OrderBy(g => g.Key)) _output.WriteLine($"{group.Key}: {group.Count()}");

        Assert.Empty(expected.Keys.Except(results.Keys));
        var worse = results.Where(r => expected.TryGetValue(r.Key, out var was) && was != r.Value.Agreement
                && (was == EesAgreement.Match || r.Value.Agreement == EesAgreement.NotSolved))
            .Select(r => $"{r.Key}: {expected[r.Key]} -> {r.Value.Agreement} {r.Value.FailureMessage}").ToList();
        Assert.True(worse.Count == 0, string.Join("\n", worse));
    }
}
