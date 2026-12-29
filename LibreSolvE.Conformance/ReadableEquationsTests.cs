using LibreSolvE.Core;
using LibreSolvE.Core.Analysis;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Formatting;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Session;
using LibreSolvE.Core.Solver;
using LibreSolvE.Core.Units;
using Xunit;

namespace LibreSolvE.Conformance;

/// <summary>Equations as the windows show them: coloured, in two dimensions, as LaTeX and as plain text, and what is said about them.</summary>
public sealed class ReadableEquationsTests
{
    private static ExpressionNode Right(string expression) => ((EquationNode)LseEngine.ParseToAst("zz = " + expression).Statements.Single()).RightHandSide;

    [Theory]
    [InlineData("a+b*c", "a + b * c")]
    [InlineData("(a+b)*c", "(a + b) * c")]
    [InlineData("a-(b-c)", "a - (b - c)")]
    [InlineData("a/(b*c)", "a / (b * c)")]
    [InlineData("(a^b)^c", null)]
    [InlineData("a^(b^c)", null)]
    [InlineData("-(a+b)^2", null)]
    [InlineData("(-a)^2", null)]
    [InlineData("a*(-b)", null)]
    [InlineData("a-(-b)", null)]
    [InlineData("2^(-a)", null)]
    [InlineData("a/b/c*d", null)]
    [InlineData("a/(b/(c-d))-(a-b+c)", null)]
    public void Text_has_the_brackets_it_needs(string expression, string? text)
    {
        string shown = Right(expression).ToString()!;
        if (text != null) Assert.Equal(text, shown);
        // Read again it has to mean the same.
        const string values = "a=1.7\nb=2.3\nc=0.6\nd=3.1\n";
        double Value(string e) => LseEngine.Run(values + "zz = " + e).Store!.GetVariable("zz");
        Assert.Equal(Value(expression), Value(shown), 1e-12);
    }

    [Fact]
    public void Colours_cover_comments_directives_functions_units_and_numbers()
    {
        const string text = "$UnitSystem SI\n\"Heat\" q = Enthalpy(Water, T=20 [C]) {hidden}\nF$ = 'text'";
        var pieces = EquationColors.Of(text);
        string Piece(EquationPart part) => string.Join('|', pieces.Where(p => p.Part == part).Select(p => text.Substring(p.Start, p.Length)));
        Assert.StartsWith("$UnitSystem", Piece(EquationPart.Directive));
        Assert.Contains("\"Heat\"", Piece(EquationPart.Comment) + Piece(EquationPart.Heading));
        Assert.Contains("Enthalpy", Piece(EquationPart.Function));
        Assert.Contains("[C]", Piece(EquationPart.Unit));
        Assert.Contains("20", Piece(EquationPart.Number));
        Assert.Contains("'text'", Piece(EquationPart.Text));
        Assert.Contains("hidden", string.Concat(Piece(EquationPart.Hidden), Piece(EquationPart.Comment)));
        // In order and without overlap, whatever is typed.
        foreach (string any in new[] { text, "\"open", "{open", "'open", "x=[", "$", "", "\n\n", "a=1\r\nb=2" })
        {
            int end = 0;
            foreach (var p in EquationColors.Of(any)) { Assert.True(p.Start >= end && p.Length > 0 && p.End <= any.Length, any); end = p.End; }
        }
    }

    [Fact]
    public void Latex_has_fractions_roots_greek_letters_and_indices()
    {
        string latex = MathNotation.Latex(MathNotation.Of(Right("sqrt(alpha_1)/(b+1)")));
        Assert.Contains("\\frac{", latex);
        Assert.Contains("\\sqrt{", latex);
        Assert.Contains("\\alpha", latex);
        Assert.Contains("_{", latex);
        Assert.Contains("\\dot{", MathNotation.Latex(MathNotation.OfName("m_dot[3]")));
        Assert.Equal(latex.Count(c => c == '{'), latex.Count(c => c == '}'));
        Assert.DoesNotContain("50%", MathNotation.LatexEscape("50% & more_").Replace("50\\%", ""));
    }

    [Fact]
    public void A_page_of_formulas_keeps_its_lines_apart()
    {
        const string text = "\"First\"\nx = (a+b)/sqrt(c)\nDUPLICATE i=1,3\nT[i] = i^2\nEND\na=1; b=2; c=4\ny = Integral(x, t, 0, 1)\n";
        var entries = MathNotation.Of(LseEngine.ParseToAst(text), text);
        var page = new MathLayout().Page(entries, 700);
        Assert.True(page.Count >= 7, $"{page.Count} lines");
        for (int i = 1; i < page.Count; i++) Assert.True(page[i].Top >= page[i - 1].Top + page[i - 1].Height - 0.01, $"line {i} overlaps");
        Assert.All(page, l => Assert.True(double.IsFinite(l.Width) && l.Height > 0));
        Assert.Contains(page, l => l.Line == 2);
        string svg = MathSvg.Of(page);
        System.Xml.Linq.XDocument.Parse(svg);
    }

    [Fact]
    public void The_structure_finds_blocks_in_order_also_in_a_very_long_chain()
    {
        const int n = 60000;
        // Each equation needs the variable before it; they are given backwards.
        var equations = Enumerable.Range(0, n).Select(i => n - 1 - i).Select(v => v == 0 ? new List<int> { 0 } : new List<int> { v - 1, v }).ToList();
        var structure = new EquationStructure(equations, n);
        Assert.Equal(n, structure.Matched);
        var needs = Enumerable.Range(0, n).Select(e => equations[e].Where(v => v != structure.VariableOf[e]).Select(v => structure.EquationOf[v]).ToList()).ToList();
        var groups = EquationStructure.Groups(needs);
        Assert.Equal(n, groups.Count);
        Assert.Equal(n - 1, groups[0].Single());
        Assert.Equal(0, groups[^1].Single());
        // Two that need each other are one block.
        Assert.Equal(new[] { 1, 2 }, EquationStructure.Groups(new[] { new List<int> { 1 }, new List<int> { 0 }, new List<int> { 0 } }).Select(g => g.Count).Order());
    }

    [Fact]
    public void As_many_equations_as_variables_can_still_leave_some_open()
    {
        var run = LseEngine.Run("x + y = 3\nx - y = 1\nz = x*w\nx = 2");
        Assert.False(run.Succeeded);
        Assert.Contains("z", run.FailureMessage);
        Assert.Contains("w", run.FailureMessage);
        var check = ModelCheck.Of(run);
        Assert.NotNull(check);
        Assert.Equal((4, 4), (check!.Equations, check.Variables));
        Assert.Equal(new[] { "w", "z" }, check.Open.Order(StringComparer.OrdinalIgnoreCase).Select(v => v.ToLowerInvariant()));
        Assert.NotEmpty(check.Surplus);
    }

    [Fact]
    public void Check_counts_without_solving()
    {
        var good = LseEngine.Run("x^2 = 2\ny = x", new LseRunOptions { CheckOnly = true });
        Assert.Equal((2, 2), (ModelCheck.Of(good)!.Equations, ModelCheck.Of(good)!.Variables));
        // This has no solution, and Check does not look for one.
        var check = ModelCheck.Of(LseEngine.Run("x^2 = -1", new LseRunOptions { CheckOnly = true }))!;
        Assert.Equal((1, 1), (check.Equations, check.Variables));
        var surplus = ModelCheck.Of(LseEngine.Run("w = 1\nw = 2\ny = 3*v", new LseRunOptions { CheckOnly = true }))!;
        Assert.NotEmpty(surplus.Surplus);
        Assert.Equal(new[] { "v", "y" }, surplus.Open.Select(v => v.ToLowerInvariant()).Order());
    }

    [Fact]
    public void Help_describes_everything_it_lists()
    {
        var topics = HelpTopics.All();
        Assert.True(topics.Count > 300, $"{topics.Count} topics");
        Assert.Empty(topics.Where(t => string.IsNullOrWhiteSpace(t.Text) || string.IsNullOrWhiteSpace(t.Name)).Select(t => t.Name));
        Assert.Empty(topics.GroupBy(t => (t.Group, t.Name.ToUpperInvariant())).Where(g => g.Count() > 1).Select(g => g.Key));
        var directives = EesPreprocessor.Directives.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Empty(topics.Where(t => t.Name.StartsWith('$')).Select(t => t.Name.TrimStart('$')).Where(d => !directives.Contains(d)));
        Assert.Equal("Enthalpy", HelpTopics.Find(topics, "enthalpy").First().Name);
    }

    [Fact]
    public void Every_unit_of_a_list_measures_the_same_thing()
    {
        foreach (var (kind, units) in DimensionalUnits.UnitsByKind())
        {
            DimensionVector? first = null;
            foreach (string unit in units)
            {
                Assert.True(DimensionalUnits.TryParse(unit, out var parsed), $"{kind}: {unit}");
                Assert.True(first is not { } one || one.HasSameDimensions(parsed), $"{kind}: {unit}");
                first ??= parsed;
            }
        }
    }

    [Fact]
    public void A_text_prints_as_a_pdf()
    {
        byte[] pdf = Core.Printing.PrintJob.TextPdf("Selection", string.Join('\n', Enumerable.Range(1, 200).Select(i => $"x[{i}] = {i} \"é\"")));
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(pdf, 0, 5));
        Assert.True(System.Text.Encoding.Latin1.GetString(pdf).Split("/Type /Page").Length > 3 || pdf.Length > 5000);
    }

    [Fact]
    public void The_help_index_has_what_the_libraries_define()
    {
        string folder = Directory.CreateTempSubdirectory("lse-help-").FullName, libraries = Directory.CreateDirectory(Path.Combine(folder, "Userlib")).FullName;
        try
        {
            File.WriteAllText(Path.Combine(libraries, "fins.lib"), "FUNCTION FinEff(m,\r\n   L)\r\n{Efficiency of a fin}\r\n\"m in 1/m\"\r\nFinEff := tanh(m*L)/(m*L)\r\nEND\r\n\r\nPROCEDURE Two(a : b, c)\r\nb := a\r\nc := 2*a\r\nEND\r\n");
            File.WriteAllText(Path.Combine(libraries, "fins.htm"), "<html></html>");
            var found = HelpTopics.OfLibraries(folder).Where(t => t.Group.EndsWith("fins.lib")).ToList();
            Assert.Equal(new[] { "FinEff", "Two" }, found.Select(t => t.Name));
            Assert.Equal(("FinEff(m, L)", "CALL Two(a : b, c)"), (found[0].Usage, found[1].Usage));
            Assert.StartsWith("Efficiency of a fin\nm in 1/m", found[0].Text);
            Assert.EndsWith("fins.htm", found[0].File);
            Assert.Contains(HelpTopics.Find(HelpTopics.All(folder), HelpTopics.ExternalLibraries), t => t.Name == "Two");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
