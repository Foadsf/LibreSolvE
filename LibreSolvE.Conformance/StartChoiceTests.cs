using LibreSolvE.Core.Session;

namespace LibreSolvE.Conformance;

/// <summary>One program with three faces: which one opens depends on how it is started.</summary>
public class StartChoiceTests
{
    private static readonly Start InTerminal = new(true, false, false), DoubleClick = new(false, true, false), Dropped = new(false, true, true), InScript = new(false, false, false);

    private static (Face Face, string[] Args) Choose(Start start, params string[] args) => StartChoice.Choose(args, start, f => f.EndsWith(".lse") || f.EndsWith(".emf"));

    [Fact]
    public void Without_arguments_the_place_decides()
    {
        Assert.Equal(Face.TerminalApp, Choose(InTerminal).Face);
        Assert.Equal(Face.WindowApp, Choose(DoubleClick).Face);
        Assert.Equal(Face.WindowApp, Choose(Dropped).Face);
        Assert.Equal(Face.CommandLine, Choose(InScript).Face);
    }

    [Theory]
    [InlineData("model.lse")]
    [InlineData("model.lse", "--json")]
    [InlineData("missing.ees")]
    [InlineData("plots", "model.lse")]
    [InlineData("--help")]
    public void Arguments_are_for_the_command_line(params string[] args)
    {
        foreach (var start in new[] { InTerminal, DoubleClick, InScript })
        {
            var (face, rest) = Choose(start, args);
            Assert.Equal(Face.CommandLine, face);
            Assert.Equal(args, rest);
        }
    }

    [Fact]
    public void Files_from_a_file_manager_open_in_a_window()
    {
        Assert.Equal(Face.WindowApp, Choose(Dropped, "model.lse").Face);
        Assert.Equal(Face.WindowApp, Choose(Dropped, "model.lse", "play.emf").Face);
        // A shortcut with options, or with a command, is meant as it says.
        Assert.Equal(Face.CommandLine, Choose(Dropped, "model.lse", "--json").Face);
        Assert.Equal(Face.CommandLine, Choose(Dropped, "plots", "model.lse").Face);
    }

    [Fact]
    public void An_app_can_be_asked_for_from_anywhere()
    {
        foreach (var start in new[] { InTerminal, DoubleClick, Dropped, InScript })
        {
            var (face, rest) = Choose(start, "--gui", "model.lse");
            Assert.Equal(Face.WindowApp, face);
            Assert.Equal(new[] { "model.lse" }, rest);
            Assert.Equal(Face.TerminalApp, Choose(start, "model.lse", "--tui").Face);
            Assert.Equal(Face.CommandLine, Choose(start, "--gui", "--help").Face);
        }
    }

    [Fact]
    public void What_an_app_cannot_do_is_refused()
    {
        Assert.Contains("--json", Assert.Throws<ArgumentException>(() => Choose(InTerminal, "--gui", "model.lse", "--json")).Message);
        Assert.Throws<ArgumentException>(() => Choose(InTerminal, "--gui", "--tui"));
    }
}
