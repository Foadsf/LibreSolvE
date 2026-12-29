using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace LibreSolvE.GUI.Views;

/// <summary>
/// The equations as Avalonia asks for them to lay them out. Only the lines near the visible part and near the caret are given as text;
/// each of the others is an empty box of the size that it will have. A text box lays out all of its text after every key, which takes
/// most of a second for some thousands of lines otherwise.
/// </summary>
internal sealed class EquationText : ITextSource
{
    /// <summary>In shorter texts every line is laid out.</summary>
    public const int Short = 250;

    private readonly string _text;
    private readonly int[] _starts;
    private readonly IReadOnlyList<ValueSpan<TextRunProperties>> _styles;
    private readonly TextRunProperties _plain;
    private readonly Size _letter;
    private readonly (int First, int Last)[] _shown;

    /// <param name="starts">Where each line starts; see <see cref="StartsOf"/>.</param>
    /// <param name="styles">In the order of the text.</param>
    /// <param name="letter">The size of a letter: the fonts of the editor have letters of one width.</param>
    /// <param name="shown">The lines to lay out, counted from 0.</param>
    public EquationText(string text, int[] starts, IReadOnlyList<ValueSpan<TextRunProperties>> styles, TextRunProperties plain, Size letter, params (int First, int Last)[] shown)
        => (_text, _starts, _styles, _plain, _letter, _shown) = (text, starts, styles, plain, letter, shown);

    public static int[] StartsOf(string text)
    {
        var starts = new List<int> { 0 };
        for (int at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1)) starts.Add(at + 1);
        return starts.ToArray();
    }

    /// <summary>The line of a character, counted from 0.</summary>
    public static int LineOf(int[] starts, int index)
    {
        int at = Array.BinarySearch(starts, index);
        return at >= 0 ? at : ~at - 1;
    }

    public TextRun? GetTextRun(int index)
    {
        if (index >= _text.Length) return new TextEndOfParagraph();
        int line = LineOf(_starts, index), start = _starts[line], next = line + 1 < _starts.Length ? _starts[line + 1] : _text.Length;
        int end = next; // without the marks that end the line
        while (end > start && _text[end - 1] is '\n' or '\r') end--;
        if (end > start && !IsShown(line)) return index < end ? new Box(end - index, new Size((end - index) * _letter.Width, _letter.Height), _plain) : new TextEndOfLine(next - index);

        int low = 0, high = _styles.Count; // the first style that ends after this character
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_styles[middle].Start + _styles[middle].Length <= index) low = middle + 1; else high = middle;
        }
        if (low == _styles.Count || _styles[low].Start >= next) return new TextCharacters(_text.AsMemory(index, next - index), _plain);
        var style = _styles[low];
        return index < style.Start
            ? new TextCharacters(_text.AsMemory(index, style.Start - index), _plain)
            : new TextCharacters(_text.AsMemory(index, Math.Min(style.Start + style.Length, next) - index), style.Value);
    }

    // The first and the last lines too: Ctrl+Home and Ctrl+End go there before anything else hears of it.
    private bool IsShown(int line)
    {
        if (line < 2 || line >= _starts.Length - 3) return true;
        foreach (var (first, last) in _shown) if (line >= first && line <= last) return true;
        return false;
    }

    private sealed class Box(int length, Size size, TextRunProperties look) : DrawableTextRun
    {
        public override TextRunProperties Properties => look; // Avalonia asks it how the box sits on the line
        public override int Length => length;
        public override Size Size => size;
        public override double Baseline => size.Height;
        public override void Draw(DrawingContext context, Point origin) { }
    }
}
