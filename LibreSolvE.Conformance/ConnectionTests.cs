using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using LibreSolvE.Core.Connections;
using LibreSolvE.Core.Printing;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;
using LibreSolvE.Core.Session;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>What macros do outside LSE: printers, serial ports and the MATLAB language.</summary>
public sealed class ConnectionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("lse-connections-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private (ModelSession Session, List<string> Log, string? Error) Play(string macro, string model = "", bool mayRun = true)
    {
        var session = new ModelSession(new EesDocument { EquationsText = model }, Path.Combine(_folder, "model.lse")) { MayChangeFiles = true, MayRunPrograms = mayRun };
        var log = new List<string>();
        var runner = new MacroRunner(session, Array.Empty<string>()) { Logged = log.Add };
        return (session, log, runner.Run(macro) ? null : runner.Error);
    }

    // ------------------------------------------------------------------ printing

    /// <summary>The unpacked contents of a PDF, after checking that every entry of its table points at an object.</summary>
    private static string Contents(byte[] pdf)
    {
        string raw = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", raw);
        int table = int.Parse(raw[(raw.LastIndexOf("startxref") + 10)..].Split('\n')[0]);
        string[] entries = raw[table..].Split('\n').Skip(3).TakeWhile(l => l.EndsWith(" n ")).ToArray();
        Assert.True(entries.Length > 10);
        for (int i = 0; i < entries.Length; i++) Assert.StartsWith($"{i + 1} 0 obj\n", raw[int.Parse(entries[i][..10])..]);

        var all = new StringBuilder();
        for (int at = 0; (at = raw.IndexOf(">>stream\n", at, StringComparison.Ordinal)) >= 0;)
        {
            int start = at + 9, end = raw.IndexOf("\nendstream", start, StringComparison.Ordinal);
            using var unpacked = new StreamReader(new ZLibStream(new MemoryStream(pdf, start, end - start), CompressionMode.Decompress), Encoding.Latin1);
            all.Append(unpacked.ReadToEnd());
            at = end;
        }
        return all.ToString();
    }

    [Fact]
    public void Print_puts_the_chosen_windows_on_pages()
    {
        var (session, _, error) = Play("""
            Solve
            PrintSetup PRINTER='out.pdf' Orientation=LANDSCAPE Copies=2
            Print Equ For Sol
            """, "T_in = 20\nQ_dot = 3*T_in \"a (heat) flow\"\n$TabStops 1 in");
        Assert.Null(error);
        Assert.Equal((true, 2), (session.Printing.Landscape, session.Printing.Copies));
        byte[] pdf = File.ReadAllBytes(Path.Combine(_folder, "out.pdf"));
        string text = Contents(pdf);
        Assert.Contains("a \\(heat\\) flow", text);
        Assert.Contains("(Q_dot                    = 60", text);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(Encoding.Latin1.GetString(pdf), "/Type/Page/").Count);
    }

    [Fact]
    public void Print_refuses_what_is_not_there_and_what_may_not_print()
    {
        Assert.Contains("no plot 3", Play("PrintSetup Printer='a.pdf'\nPrint Plot3").Error);
        Assert.Contains("not solved", Play("PrintSetup Printer='a.pdf'\nPrint Sol").Error);
        Assert.Contains("not a window", Play("Print Everything").Error);
        var inside = new ModelSession(new EesDocument(), Path.Combine(_folder, "m.lse"));
        Assert.Throws<UnauthorizedAccessException>(() => inside.Print(new[] { "Equ" }));
    }

    [Fact]
    public void A_wide_table_is_cut_between_columns()
    {
        var table = new LibreSolvE.Core.Analysis.LookupTable("Wide", Enumerable.Range(0, 40).Select(c => $"C{c}"));
        table.Rows.Add(Enumerable.Range(0, 40).Select(c => 1000.5 + c).ToArray());
        var session = new ModelSession(new EesDocument(), Path.Combine(_folder, "m.lse"));
        session.Tables.AddTable(table);
        string text = Contents(PrintJob.ToPdf(session, new[] { "Look1" }));
        for (int c = 0; c < 40; c++) Assert.Contains($"{1000.5 + c}", text);
    }

    [Fact]
    public void A_drawing_in_a_pdf_has_its_text_symbols_and_pictures()
    {
        var items = new List<SceneItem>
        {
            new ScenePath(new ScenePoint[] { new(10, 10), new(90, 60) }, "#FF0000", 2),
            new SceneText(20, 40, PlotMarkup.Parse("\\sq\\n_1 [°C]"), 12),
            new SceneImage(5, 5, 20, 20, new[,] { { 0xFF0000, -1 }, { 0x00FF00, 0x0000FF } })
        };
        byte[] pdf = PdfWriter.Picture(items, 200, 100);
        string text = Contents(pdf);
        Assert.Contains("/F12 12 Tf", text); // Symbol
        Assert.Contains("(q) Tj", text);
        Assert.Contains("\\260C", text);
        Assert.Contains("1 0 0 RG", text);
        Assert.Contains("/SMask", Encoding.Latin1.GetString(pdf)); // one pixel is transparent
    }

    // ------------------------------------------------------------------ serial ports

    [Fact]
    public void Serial_commands_talk_to_a_device()
    {
        if (!OperatingSystem.IsLinux() || OctaveSession.OnPath("socat") == null) return;
        string here = Path.Combine(_folder, "here"), there = Path.Combine(_folder, "there");
        using var cable = Process.Start("socat", $"pty,raw,echo=0,link={here} pty,raw,echo=0,link={there}")!;
        try
        {
            for (int i = 0; i < 100 && !(File.Exists(here) && File.Exists(there)); i++) Thread.Sleep(20);
            var heard = new List<string>();
            // A thread of its own: in a full test run the pool may have none free for seconds.
            var device = Task.Factory.StartNew(() =>
            {
                using var line = new SerialLine(there, timeOut: 5000);
                line.Write("READY\r\n");
                heard.Add(line.ReadLine());
                line.Write("4.3E1\r\n");
                heard.Add(line.ReadLine());
                line.Write("Q7.25\r\n");
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var (session, _, error) = Play($"""
                P$='{here}'
                NewLookup 'Log' Rows=1 Cols=2
                Serial.Open Port=P$ Baud=19200 Parity=n Stop=1 BufferSize=2048 TimeOut=3000
                Serial.ReadString P$ S$
                X=21.5
                Serial.WriteNumber P$ X
                Serial.ReadNumber P$ Y
                Serial.WriteChar P$ 'he'
                Serial.WriteString P$ 'llo'
                Serial.ReadChar P$ C$
                Serial.ReadtoLookup P$ 'Log' 3 2
                Serial.Close P$
                Serial.Close P$
                """);
            Assert.Null(error);
            Assert.True(device.Wait(5000));
            Assert.Equal(new[] { "21.5", "hello" }, heard);
            Assert.Equal(("READY", "Q", 43.0), (session.Texts["S$"], session.Texts["C$"], session.Numbers["Y"]));
            Assert.Equal((3, 7.25), (session.Lookup("'Log'").Rows.Count, session.Lookup("'Log'").Rows[2][1]));
        }
        finally { cable.Kill(); }
    }

    [Fact]
    public void Serial_errors_say_what_is_wrong()
    {
        Assert.Contains("not open", Play("Serial.ReadChar COM1 A$").Error);
        Assert.Contains("parity", Play("Serial.Open Port=COM1 Parity=x").Error);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal("/dev/ttyS2", SerialLine.DeviceOf("COM3"));
            Assert.Contains("no serial port /dev/ttyNone", Play("Serial.Open Port=/dev/ttyNone").Error);
        }
        Assert.Null(Play("Serial.Close COM1").Error);
    }

    // ------------------------------------------------------------------ MATLAB language

    [Fact]
    public void Matlab_needs_permission_and_opening()
    {
        Assert.Contains("not allowed", Play("MATLAB.Open", mayRun: false).Error);
        Assert.Contains("MATLAB.Open comes before", Play("MATLAB.Execute('1')").Error);
        Assert.Null(Play("MATLAB.Quit").Error);
    }

    /// <summary>A stand-in that follows the folder protocol checks LSE's side of it on every computer.</summary>
    [Fact]
    public void Matlab_commands_go_through_the_folder_and_survive_a_restart()
    {
        if (OperatingSystem.IsWindows()) return;
        string program = Path.Combine(_folder, "octave-cli"), starts = Path.Combine(_folder, "starts");
        File.WriteAllText(program, $$"""
            #!/bin/sh
            echo start >> '{{starts}}'
            cd "$LSE_OCTAVE_FOLDER"
            answer() { printf '%s' "$1" > reply.new; mv reply.new "reply.$2"; }
            while [ ! -e stop ]; do
              if [ -e command.m ]; then
                c=$(cat command.m)
                case "$c" in
                  again) [ -e once ] || { touch once; answer '' again; exit 0; }; rm command.m; answer 'after' done;;
                  bad) rm command.m; answer "'bad' undefined" failed;;
                  die) echo 'out of memory' >&2; exit 3;;
                  *) rm command.m; answer "ans = $c" done;;
                esac
              else sleep 0.01; fi
            done
            """);
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string? before = Environment.GetEnvironmentVariable("LSE_OCTAVE"), lab = Environment.GetEnvironmentVariable("LSE_OCTALAB");
        try
        {
            Environment.SetEnvironmentVariable("LSE_OCTALAB", null);
            Environment.SetEnvironmentVariable("LSE_OCTAVE", program);
            var (session, log, error) = Play("""
                MATLAB.Open
                MATLAB.Execute('version')
                MATLAB.Execute('again')
                MATLAB.Quit
                """);
            Assert.Null(error);
            Assert.Contains("  ans = version", log);
            Assert.Contains("  after", log);
            Assert.Equal(2, File.ReadAllLines(starts).Length);
            session.Dispose();
            using (var failed = Play("MATLAB.Open\nMATLAB.Execute('bad')") is var f ? f.Session : null) Assert.Contains("'bad' undefined", f.Error);
            using (var died = Play("MATLAB.Open\nMATLAB.Execute('die')") is var d ? d.Session : null) Assert.Contains("out of memory", d.Error);
        }
        finally { Environment.SetEnvironmentVariable("LSE_OCTAVE", before); Environment.SetEnvironmentVariable("LSE_OCTALAB", lab); }
    }

    /// <summary>With the real program. The workflow on GitHub installs GNU Octave and OctaLab for it.</summary>
    [Theory]
    [InlineData("LSE_TEST_OCTAVE", "LSE_OCTAVE", "GNU Octave")]
    [InlineData("LSE_TEST_OCTALAB", "LSE_OCTALAB", "OctaLab")]
    public void Matlab_commands_run_in_the_real_program(string given, string variable, string name)
    {
        if (Environment.GetEnvironmentVariable(given) is not { Length: > 0 } program) return;
        string? before = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, program);
            using var octave = OctaveSession.Open(_folder);
            Assert.Equal(name, octave.Name);
            octave.Execute("a = 6;\nfor k = 1:2\n  a = a + k;\nend");
            Assert.Equal("ans = 18", octave.Execute("2*a"));
            Assert.Contains("nosuchthing", Assert.Throws<InvalidOperationException>(() => octave.Execute("nosuchthing + 1")).Message);
            Assert.Equal("", octave.Execute("clear all"));
            Assert.Equal("it's 3", octave.Execute("disp('it''s 3')"));
            Assert.Contains(Path.GetFileName(_folder), octave.Execute("disp(pwd)"));
            octave.Execute("b = [1 2; 3 4];");
            octave.Expire(); // as after four minutes
            Assert.Equal("10", octave.Execute("disp(sum(b(:)))"));
        }
        finally { Environment.SetEnvironmentVariable(variable, before); }
    }

    [Fact]
    public void A_report_follows_the_solution_and_is_printed_and_saved()
    {
        string folder = Directory.CreateTempSubdirectory("lse").FullName, file = Path.Combine(folder, "tank.lse");
        try
        {
            File.WriteAllText(file, "T_1 = 300 [K]\nm = 2 [kg]\ngas$ = 'Air'\nn = 2*2\n");
            File.WriteAllText(Path.Combine(folder, "tank.report.md"), "# Tank of {gas$}\n\nThe *mass* is **{m}** and {T_1:name} = {T_1:value}; 2*3 stays.\n- first {n}\n- {nothing}\n\n{Formatted Equations}\n\n{New Page}\n\n{Solution}\n");
            using var session = new ModelSession(file);
            Assert.True(session.Solve().Succeeded);
            Assert.Contains(PrintJob.PartsOf(session), p => p.Name == "Rep");
            var report = ModelReport.Read(session, session.ReportText);
            Assert.Equal(new[] { "nothing" }, report.Missing);
            string html = report.ToHtml("tank");
            Assert.Contains("<h1>Tank of Air</h1>", html);
            Assert.Contains("<b>2 kg</b>", html);
            Assert.Contains("= 300; 2*3 stays.", html);
            Assert.Contains("<li>first 4</li>", html);
            Assert.Contains("<svg", html);
            var strips = report.Layout(499);
            Assert.Single(strips, s => s.NewPage);
            Assert.All(strips, s => Assert.True(s.Height >= 0 && s.Scale > 0));
            Assert.Contains("/Count 2", System.Text.Encoding.Latin1.GetString(PrintJob.ReportPdf(session, session.ReportText)));
        }
        finally { Directory.Delete(folder, true); }
    }
}
