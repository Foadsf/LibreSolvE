using LibreSolvE.Core.Diagrams;
using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Session;

/// <summary>A text or a drawing on a plot, by its place in <see cref="PlotData.Texts"/> or <see cref="PlotData.Shapes"/>.</summary>
public readonly record struct PlotItem(bool IsText, int Number);

public sealed partial class SessionPlot
{
    /// <summary>True for plots whose texts and drawings can be changed one by one: those with axes on paper.</summary>
    public bool HasItems => !Data.IsThreeDimensional;

    /// <summary>How many changes the plot has had, for <see cref="Undo"/>.</summary>
    public int Changes => _changes.Count;
    private readonly Stack<Action<PlotData, ModelSession?>> _undone = new();
    public bool CanRedo => _undone.Count > 0;

    /// <summary>Takes the last change back.</summary>
    /// <param name="least">The changes that stay in any case, from <see cref="Changes"/>.</param>
    public bool Undo(int least)
    {
        if (_changes.Count <= least) return false;
        _undone.Push(_changes[^1]);
        _changes.RemoveAt(_changes.Count - 1);
        Update();
        return true;
    }

    public bool Redo()
    {
        if (_undone.Count == 0) return false;
        _changes.Add(_undone.Pop());
        Update();
        return true;
    }

    /// <summary>Gives a plot that LibreSolvE laid out by itself texts of its own for the title, the axes and the legend, so that they can be moved.</summary>
    public void PlaceItems()
    {
        if (Data.Frame == null && HasItems) Change(EesPlotContent.PlaceCaptions);
    }

    /// <summary>Where an item is, in the pixels of <see cref="PlotData.Frame"/>. A line may run to the left or up.</summary>
    public static DiagramRect PlaceOf(PlotData data, PlotItem item)
    {
        if (!item.IsText) { PlotShape s = data.Shapes[item.Number]; return new(s.X1, s.Y1, s.X2 - s.X1, s.Y2 - s.Y1); }
        PlotText t = data.Texts[item.Number];
        return new(Math.Min(t.Left, t.Right), Math.Min(t.Top, t.Bottom), Math.Abs(t.Right - t.Left), Math.Abs(t.Bottom - t.Top));
    }

    private static bool Exists(PlotData data, PlotItem item) => item.Number >= 0 && item.Number < (item.IsText ? data.Texts.Count : data.Shapes.Count);

    /// <summary>Moves an item to a place, and gives a drawing the size of it. A text keeps its size.</summary>
    internal static void Put(PlotData data, PlotItem item, DiagramRect to)
    {
        int left = (int)Math.Round(to.Left), top = (int)Math.Round(to.Top);
        if (!item.IsText) { data.Shapes[item.Number] = data.Shapes[item.Number] with { X1 = left, Y1 = top, X2 = (int)Math.Round(to.Right), Y2 = (int)Math.Round(to.Bottom) }; return; }
        DiagramRect was = PlaceOf(data, item);
        data.Texts[item.Number] = data.Texts[item.Number] with { Left = left, Top = top, Right = left + (int)was.Width, Bottom = top + (int)was.Height };
    }

    public void Place(IReadOnlyDictionary<PlotItem, DiagramRect> places)
    {
        var all = places.ToArray();
        Change(data => { foreach (var (item, to) in all) if (Exists(data, item)) Put(data, item, to); });
    }

    /// <summary>Adds a text to the plot. Its place is in the pixels of the frame.</summary>
    public PlotItem Add(string text, int left, int top, int size = 14)
    {
        Change(data => data.Texts.Add(Sized(new PlotText { Text = text, Left = left, Top = top, Size = size })));
        return new(true, Data.Texts.Count - 1);
    }

    public PlotItem Add(PlotShape shape)
    {
        Change(data => data.Shapes.Add(shape));
        return new(false, Data.Shapes.Count - 1);
    }

    /// <summary>The same items again, a little lower and to the right.</summary>
    public IReadOnlyList<PlotItem> Repeat(IReadOnlyCollection<PlotItem> items)
    {
        var chosen = items.OrderBy(i => i.Number).ToArray();
        int texts = Data.Texts.Count, shapes = Data.Shapes.Count;
        Change(data =>
        {
            foreach (PlotItem item in chosen.Where(i => Exists(data, i)))
            {
                if (item.IsText) data.Texts.Add(data.Texts[item.Number]); else data.Shapes.Add(data.Shapes[item.Number]);
                PlotItem copy = new(item.IsText, (item.IsText ? data.Texts.Count : data.Shapes.Count) - 1);
                DiagramRect r = PlaceOf(data, copy);
                Put(data, copy, r with { Left = r.Left + 14, Top = r.Top + 14 });
            }
        });
        return Enumerable.Range(texts, Data.Texts.Count - texts).Select(i => new PlotItem(true, i)).Concat(Enumerable.Range(shapes, Data.Shapes.Count - shapes).Select(i => new PlotItem(false, i))).ToArray();
    }

    public void Remove(IReadOnlyCollection<PlotItem> items)
    {
        var chosen = items.OrderByDescending(i => i.Number).ToArray();
        Change(data => { foreach (PlotItem item in chosen.Where(i => Exists(data, i))) if (item.IsText) data.Texts.RemoveAt(item.Number); else data.Shapes.RemoveAt(item.Number); });
    }

    /// <summary>Changes what items say or look like, as one step that can be taken back.</summary>
    public void Set(IReadOnlyDictionary<PlotItem, PlotText> texts) => Change(data => { foreach (var (item, text) in texts) if (Exists(data, item)) data.Texts[item.Number] = Sized(text); });
    public void Set(IReadOnlyDictionary<PlotItem, PlotShape> shapes) => Change(data => { foreach (var (item, shape) in shapes) if (Exists(data, item)) data.Shapes[item.Number] = shape; });

    /// <summary>Changes the order in which items are drawn; the last one is in front. Texts are always in front of drawings, as in EES.</summary>
    /// <returns>The same items in their new places.</returns>
    public IReadOnlyList<PlotItem> Arrange(IReadOnlyCollection<PlotItem> items, DiagramOrder order)
    {
        var moved = new List<PlotItem>();
        int[] texts = items.Where(i => i.IsText).Select(i => i.Number).ToArray(), shapes = items.Where(i => !i.IsText).Select(i => i.Number).ToArray();
        Change(data =>
        {
            moved.Clear();
            moved.AddRange(Ordered(data.Texts, texts, order).Select(i => new PlotItem(true, i)));
            moved.AddRange(Ordered(data.Shapes, shapes, order).Select(i => new PlotItem(false, i)));
        });
        return moved.ToArray();
    }

    private static List<int> Ordered<T>(List<T> all, int[] chosen, DiagramOrder order)
    {
        var line = all.Select((item, i) => (Item: item, Chosen: chosen.Contains(i))).ToList();
        if (order is DiagramOrder.ToFront or DiagramOrder.ToBack) line = line.OrderBy(i => i.Chosen == (order == DiagramOrder.ToFront)).ToList();
        else if (order == DiagramOrder.Forward) { for (int i = line.Count - 2; i >= 0; i--) if (line[i].Chosen && !line[i + 1].Chosen) (line[i], line[i + 1]) = (line[i + 1], line[i]); }
        else for (int i = 1; i < line.Count; i++) if (line[i].Chosen && !line[i - 1].Chosen) (line[i], line[i - 1]) = (line[i - 1], line[i]);
        for (int i = 0; i < line.Count; i++) all[i] = line[i].Item;
        return Enumerable.Range(0, line.Count).Where(i => line[i].Chosen).ToList();
    }

    /// <summary>A text with the room that it needs at its size, from the same upper left corner.</summary>
    private static PlotText Sized(PlotText text)
    {
        int long_ = EesPlotContent.Width(text.Text, text.Size), high = text.Size + 4, left = Math.Min(text.Left, text.Right == 0 ? text.Left : text.Right), top = Math.Min(text.Top, text.Bottom == 0 ? text.Top : text.Bottom);
        return text with { Left = left, Top = top, Right = left + (text.Angle == 0 ? long_ : high), Bottom = top + (text.Angle == 0 ? high : long_) };
    }
}
