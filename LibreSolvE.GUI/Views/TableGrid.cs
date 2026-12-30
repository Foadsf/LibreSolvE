using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using LibreSolvE.Core.Session;

namespace LibreSolvE.GUI.Views;

/// <summary>What a table on the screen needs from the model that it belongs to.</summary>
public interface ITableHost
{
    /// <summary>The variables that can become a column.</summary>
    IReadOnlyList<string> VariableNames { get; }
    /// <summary>An expression of the equations of this model.</summary>
    double Evaluate(string expression);
    void TableChanged(GridTable table);
    void Report(string message);
}

/// <summary>
/// A table that is edited like a spreadsheet: typing replaces a cell, Enter opens it, and the right button has the commands for rows, columns
/// and cells. Only the cells in sight are drawn, so a table can be of any length.
/// </summary>
public sealed class TableGrid : Grid
{
    public static readonly StyledProperty<GridTable?> TableProperty = AvaloniaProperty.Register<TableGrid, GridTable?>(nameof(Table));
    public static readonly StyledProperty<ITableHost?> HostProperty = AvaloniaProperty.Register<TableGrid, ITableHost?>(nameof(Host));
    public GridTable? Table { get => GetValue(TableProperty); set => SetValue(TableProperty, value); }
    public ITableHost? Host { get => GetValue(HostProperty); set => SetValue(HostProperty, value); }

    private readonly Surface _surface;
    private readonly ScrollBar _across = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false }, _down = new() { Orientation = Orientation.Vertical, AllowAutoHide = false };
    private readonly TextBox _entry = new() { IsVisible = false, Padding = new Thickness(4, 1), MinHeight = 0, BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 12 };

    /// <summary>The value of the chosen cell with all its digits, or the statistics of several cells.</summary>
    private readonly TextBlock _about = new()
    {
        FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis,
        [!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("TextMuted")
    };

    public TableGrid()
    {
        (ColumnDefinitions, RowDefinitions) = (new ColumnDefinitions("*,Auto"), new RowDefinitions("*,Auto,Auto"));
        _surface = new Surface(this) { ClipToBounds = true };
        var canvas = new Canvas { ClipToBounds = true, Children = { _entry } };
        canvas.Background = null; // the pointer goes through to the cells
        SetColumn(_down, 1);
        SetRow(_across, 1);
        var foot = new Border
        {
            Child = _about, Padding = new Thickness(8, 3), BorderThickness = new Thickness(0, 1, 0, 0),
            [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("CardAltBg"),
            [!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BorderHairline")
        };
        SetRow(foot, 2);
        SetColumnSpan(foot, 2);
        AutomationProperties.SetName(_about, "Statistics of the chosen cells");
        Children.AddRange(new Control[] { _surface, canvas, _down, _across, foot });
        _down.ValueChanged += (_, _) => { Leave(keep: true); _surface.InvalidateVisual(); };
        _across.ValueChanged += (_, _) => { Leave(keep: true); _surface.InvalidateVisual(); };
        _entry.KeyDown += OnEntryKey;
        _entry.LostFocus += (_, _) => Leave(keep: true);
        AutomationProperties.SetName(_entry, "Cell");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TableProperty) return;
        if (change.GetOldValue<GridTable?>()?.Source == change.GetNewValue<GridTable?>()?.Source) { Refresh(); return; }
        (_open, _entry.IsVisible) = (null, false);
        (_surface.Row, _surface.Column, _surface.ToRow, _surface.ToColumn) = (0, 0, 0, 0);
        (_down.Value, _across.Value) = (0, 0);
        Refresh();
    }

    /// <summary>Shows the table again after something else changed it.</summary>
    public void Refresh()
    {
        _surface.Measure();
        _surface.InvalidateVisual();
    }

    // ------------------------------------------------------------------ entering values

    private (int Row, int Column)? _open;

    private void Open(string? typed)
    {
        if (Table is not { } table || _surface.Row >= table.RowCount || _surface.Column >= table.ColumnCount) return;
        _surface.BringIntoSight(_surface.Row, _surface.Column);
        var at = _surface.CellAt(_surface.Row, _surface.Column);
        _open = (_surface.Row, _surface.Column);
        Canvas.SetLeft(_entry, at.X);
        Canvas.SetTop(_entry, at.Y);
        (_entry.Width, _entry.Height) = (Math.Max(at.Width, 90), at.Height);
        _entry.Text = typed ?? table.EditText(_surface.Row, _surface.Column);
        _entry.IsVisible = true;
        _entry.Focus();
        if (typed == null) _entry.SelectAll(); else _entry.CaretIndex = typed.Length;
    }

    private void Leave(bool keep)
    {
        if (_open is not { } cell || Table is not { } table) return;
        _open = null;
        bool hadFocus = _entry.IsFocused;
        _entry.IsVisible = false;
        if (keep && _entry.Text != table.EditText(cell.Row, cell.Column)) Change(t => t.Enter(cell.Row, cell.Column, _entry.Text ?? ""));
        if (hadFocus) _surface.Focus();
    }

    /// <summary>Takes over a cell that is still open.</summary>
    public void Commit() => Leave(keep: true);

    private void OnEntryKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter: Leave(true); _surface.Go(1, 0); break;
            case Key.Tab: Leave(true); _surface.Go(0, e.KeyModifiers == KeyModifiers.Shift ? -1 : 1); break;
            case Key.Up: Leave(true); _surface.Go(-1, 0); break;
            case Key.Down: Leave(true); _surface.Go(1, 0); break;
            case Key.Escape: Leave(false); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Change(Action<GridTable> change)
    {
        if (Table is not { } table) return;
        try { change(table); Host?.Report(""); }
        catch (Exception wrong) when (wrong is FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException) { Host?.Report(wrong.Message); }
        Refresh();
        Host?.TableChanged(table);
    }

    // ------------------------------------------------------------------ commands

    private async void Copy(bool headings, bool exponents = false)
    {
        var (r, c, r2, c2) = _surface.Selection;
        if (Table is { } table && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(table.Copy(r, c, r2, c2, headings, exponents));
    }

    private async void Paste()
    {
        if (Table == null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || await clipboard.GetTextAsync() is not { Length: > 0 } text) return;
        var (r, c, _, _) = _surface.Selection;
        Change(t => t.Paste(r, c, text));
    }

    private void Clear() { var (r, c, r2, c2) = _surface.Selection; Change(t => t.Clear(r, c, r2, c2)); }

    /// <summary>A command of the Edit menu.</summary>
    public void Edit(string command)
    {
        switch (command)
        {
            case "Cut": Copy(false); Clear(); break;
            case "Copy": Copy(false); break;
            case "PasteSpecial": PasteSpecial(); break;
            case "CopyHeadings": Copy(true); break;
            case "Paste": Paste(); break;
            case "Delete": Clear(); break;
            case "SelectAll": _surface.SelectAll(); break;
        }
    }

    /// <summary>Alter Values for the column of the selected cell.</summary>
    public async void AlterValues()
    {
        if (Table is not { ColumnCount: > 0 } table || TopLevel.GetTopLevel(this) is not Window owner) return;
        var (r, c, r2, _) = _surface.Selection;
        await AlterValuesDialog.For(table, c, r2 > r ? r : 0, r2 > r ? r2 : table.RowCount - 1, Host, () => Change(_ => { })).ShowDialog<bool>(owner);
        _surface.Focus();
    }

    public async void InsertColumns()
    {
        if (Table is not { } table || TopLevel.GetTopLevel(this) is not Window owner) return;
        int at = table.ColumnCount == 0 ? 0 : Math.Min(_surface.Column, table.ColumnCount - 1) + 1;
        if (table is ArrayGrid) { Change(t => t.InsertColumn(at, "")); return; }
        if (table is ParametricGrid)
        {
            var shown = Enumerable.Range(0, table.ColumnCount).Select(c => table.Heading(c).Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var chosen = await VariableListDialog.Ask(owner, "Insert variables", (Host?.VariableNames ?? Array.Empty<string>()).Where(n => !shown.Contains(n)).ToList(), null, null);
            if (chosen != null) Change(t => { foreach (string name in chosen.Value.Variables) t.InsertColumn(at++, name); });
            return;
        }
        if (await SmallDialog.Ask(owner, "Insert column", ("Name", $"Column{table.ColumnCount + 1}"), ("Units", "")) is { } entered) Change(t => t.InsertColumn(at, entered[0], entered[1]));
    }

    public void DeleteColumns()
    {
        if (Table is not { } table) return;
        var (_, c, _, c2) = _surface.Selection;
        c2 = Math.Min(c2, table.ColumnCount - 1);
        if (c2 - c + 1 >= table.ColumnCount) { Host?.Report("A table keeps at least one column. Delete the table instead."); return; }
        Change(t => { for (int i = c2; i >= c; i--) t.DeleteColumn(i); });
        _surface.Select(_surface.Row, c);
    }

    public async void InsertRows()
    {
        if (Table == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var (r, _, r2, _) = _surface.Selection;
        if (await SmallDialog.Ask(owner, "Insert rows", ("Rows", (r2 - r + 1).ToString(CultureInfo.InvariantCulture)), ("After row", (Table.RowCount == 0 ? 0 : r2 + 1).ToString(CultureInfo.InvariantCulture))) is { } given)
            Change(t => t.InsertRows(Whole(given[1], 0, t.RowCount), Whole(given[0], 1, 1_000_000)));
    }

    private static int Whole(string text, int least, int most) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= least && n <= most ? n : throw new FormatException($"'{text}' is not a whole number from {least} to {most}.");

    public void DeleteRows()
    {
        var (r, _, r2, _) = _surface.Selection;
        if (Table is not { } table) return;
        if (r == 0 && r2 >= table.RowCount - 1) { Host?.Report("A table keeps at least one row. Delete the table instead."); return; }
        Change(t => t.DeleteRows(r, r2 - r + 1));
        _surface.Select(Math.Min(r, table.RowCount - 1), _surface.Column);
    }

    private async void SortSome()
    {
        if (Table is not { RowCount: > 0 } table || TopLevel.GetTopLevel(this) is not Window owner) return;
        var (r, c, r2, _) = _surface.Selection;
        await TableDialogs.Sort(table, Math.Min(c, table.ColumnCount - 1), r2 > r ? r : 0, r2 > r ? Math.Min(r2, table.RowCount - 1) : table.RowCount - 1, Change).ShowDialog<bool>(owner);
        _surface.Focus();
    }

    /// <summary>EES's Paste Special: with the names and units of the columns.</summary>
    public async void PasteSpecial()
    {
        if (Table is not { NamesColumns: true } table || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (owner.Clipboard is not { } clipboard || await clipboard.GetTextAsync() is not { Length: > 0 } text) { Host?.Report("There is no text on the clipboard."); return; }
        var (r, c, _, _) = _surface.Selection;
        await TableDialogs.PasteSpecial(table, r, c, text, () => Change(_ => { })).ShowDialog<bool>(owner);
        _surface.Focus();
    }

    /// <summary>The name and units of a Lookup column.</summary>
    public async void NameColumn()
    {
        if (Table is not { NamesColumns: true } table || TopLevel.GetTopLevel(this) is not Window owner) return;
        int c = Math.Min(_surface.Column, table.ColumnCount - 1);
        var (name, unit) = table.Heading(c);
        TextBox names = new() { Text = name }, units = new() { Text = unit };
        await SmallDialog.Build("Column", 380, new (string, Control)[] { ("Name", names), ("Units", units) }, () => { table.Rename(c, names.Text ?? "", units.Text ?? ""); Change(_ => { }); }).ShowDialog<bool>(owner);
        _surface.Focus();
    }

    private void Sort(bool descending) { int c = _surface.Column; Change(t => t.Sort(c, descending)); }

    /// <summary>The formats that EES has, to choose from; the one that counts is marked.</summary>
    public static IEnumerable<object> Formats(string now, Action<string> choose)
    {
        char kind = '\0';
        foreach (var (format, name) in Core.Formatting.DisplayFormat.Choices)
        {
            char first = format.Length > 0 ? format[0] : 'A';
            if (kind != '\0' && first is 'T' or 'D' or 'H' && first != kind) yield return new Separator();
            kind = first;
            bool isIt = now.Equals(format, StringComparison.OrdinalIgnoreCase) || now.Length > 0 && format.Length > 0 && first is not ('T' or 'D') && char.ToUpperInvariant(now[0]) == first;
            var item = new MenuItem { Header = name, InputGesture = null, ToggleType = MenuItemToggleType.Radio, IsChecked = isIt };
            item.Click += (_, _) => choose(format);
            yield return item;
        }
    }

    /// <summary>EES's colours are strong; over the background of the window they are light enough to read numbers on, in the light and in the dark theme.</summary>
    private static IBrush Tint(int colour) => Tints[colour];
    private static readonly IBrush[] Tints = Core.IO.TableLook.Colours.Select((c, i) => (IBrush)new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(c.Colour), i == 0 ? 0 : i == 7 ? 0.55 : 0.32)).ToArray();

    private static List<MenuItem> Colours(int now, bool ofRow, Action<int> choose)
    {
        var items = new List<MenuItem>();
        for (int i = ofRow ? -1 : 0; i < Core.IO.TableLook.Colours.Count; i++)
        {
            int colour = i;
            string name = i < 0 ? "None (as the columns)" : i == 0 && !ofRow ? "None" : Core.IO.TableLook.Colours[i].Name;
            var item = new MenuItem { Header = name, ToggleType = MenuItemToggleType.Radio, IsChecked = i == now };
            if (i > 0) item.Header = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                Children = { new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Background = Tint(i) }, new TextBlock { Text = name } }
            };
            AutomationProperties.SetName(item, name);
            item.Click += (_, _) => choose(colour);
            items.Add(item);
        }
        return items;
    }

    private void OpenMenu(bool onHeading, bool onNumber)
    {
        MenuItem Item(string header, Action run) { var item = new MenuItem { Header = header }; item.Click += (_, _) => run(); return item; }
        var items = new List<object>();
        if (onHeading) items.AddRange(new object[] { Item("Alter values...", AlterValues), Item("Sort increasing", () => Sort(false)), Item("Sort decreasing", () => Sort(true)), Item("Sort...", SortSome), new Separator(), Item("Insert column...", InsertColumns), Item("Delete columns", DeleteColumns) });
        else if (onNumber) items.AddRange(new object[] { Item("Insert rows...", InsertRows), Item("Delete rows", DeleteRows) });
        else items.AddRange(new object[]
        {
            Item("Cut", () => Edit("Cut")), Item("Copy", () => Copy(false)), Item("Copy with headings", () => Copy(true)), Item("Copy (E-format)", () => Copy(false, true)), Item("Paste", Paste), Item("Clear", Clear), new Separator(),
            Item("Alter values...", AlterValues), Item("Insert rows...", InsertRows), Item("Delete rows", DeleteRows), Item("Insert column...", InsertColumns), Item("Delete columns", DeleteColumns)
        });
        if (!onNumber && Table is { ColumnCount: > 1 } wide && _surface.Selection is var (_, one, _, other) && one == other && one < wide.ColumnCount)
        {
            MenuItem To(string header, int to) { var item = Item(header, () => { Change(t => t.MoveColumn(one, to)); _surface.Select(_surface.Row, to); }); item.IsEnabled = to >= 0 && to < wide.ColumnCount && to != one; return item; }
            items.Add(new MenuItem { Header = "Move column", ItemsSource = new[] { To("Left", one - 1), To("Right", one + 1), To("To the first place", 0), To("To the last place", wide.ColumnCount - 1) } });
        }
        if (Table is { NamesColumns: true } && !onNumber)
        {
            items.Insert(onHeading ? 0 : items.FindIndex(i => i is MenuItem { Header: "Paste" }) + 1, onHeading ? Item("Name and units...", NameColumn) : Item("Paste special...", PasteSpecial));
            if (onHeading) items.Insert(1, new Separator());
        }
        if (!onNumber && Table is { TakesFormat: true } table)
        {
            var (_, c1, _, c2) = _surface.Selection;
            items.Add(new Separator());
            items.Add(new MenuItem { Header = "Format", ItemsSource = Formats(table.FormatOf(c1), f => Change(t => { for (int c = c1; c <= c2; c++) t.SetFormat(c, f); })).ToList() });
        }
        if (Table is { Look: { } look } shown && shown.RowCount > 0 && shown.ColumnCount > 0)
        {
            var (r1, c1, r2, c2) = _surface.Selection;
            c2 = Math.Min(c2, shown.ColumnCount - 1);
            void Rows(int? colour, bool? line) => Change(_ => { for (int r = r1; r <= r2; r++) look.SetRow(r, colour ?? look.RowColour(r), line ?? look.HasLine(r)); });
            if (onNumber || onHeading) items.Add(new Separator());
            if (!onNumber) items.Add(new MenuItem { Header = "Column color", ItemsSource = Colours(look.ColumnColour(shown.Heading(c1).Name), false, i => Change(t => { for (int c = c1; c <= c2; c++) look.SetColumn(t.Heading(c).Name, i); })) });
            if (!onHeading)
            {
                items.Add(new MenuItem { Header = "Row color", ItemsSource = Colours(look.RowColour(r1), true, i => Rows(i, null)) });
                bool has = look.HasLine(r1);
                items.Add(Item(has ? "Remove line below row" : "Add line below row", () => Rows(null, !has)));
            }
        }
        var menu = new ContextMenu { ItemsSource = items };
        menu.Open(_surface);
    }

    // ------------------------------------------------------------------ the cells

    private sealed class Surface : Control
    {
        private const double RowHeight = 22, NumberWidth = 54;
        private readonly TableGrid _owner;
        private double[] _left = { 0 };
        private bool _heading;
        public int Row, Column, ToRow, ToColumn;

        public Surface(TableGrid owner)
        {
            _owner = owner;
            Focusable = true;
            AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        }

        private GridTable? Table => _owner.Table;
        private double HeadingHeight => _heading ? 38 : 24;
        private int FirstRow => (int)_owner._down.Value;
        private int FullRows => Math.Max(1, (int)((Bounds.Height - HeadingHeight) / RowHeight));

        public (int Row, int Column, int ToRow, int ToColumn) Selection => (Math.Min(Row, ToRow), Math.Min(Column, ToColumn), Math.Max(Row, ToRow), Math.Max(Column, ToColumn));

        private IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out object? found) && found is IBrush brush ? brush : Brushes.Gray;
        private static readonly Typeface Face = new("Cascadia Code,Consolas,DejaVu Sans Mono,Monospace"), Bold = new(Face.FontFamily, weight: FontWeight.SemiBold);
        private static FormattedText Say(string text, IBrush brush, bool bold = false, double size = 12) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? Bold : Face, size, brush);

        /// <summary>The widths of the columns and the ranges of the scroll bars.</summary>
        public void Measure()
        {
            int columns = Table?.ColumnCount ?? 0, rows = Table?.RowCount ?? 0;
            _heading = false;
            _left = new double[columns + 1];
            double letter = Say("0000000000", Brushes.Black).Width / 10;
            for (int c = 0; c < columns; c++)
            {
                var (name, unit) = Table!.Heading(c);
                _heading |= unit.Length > 0;
                int longest = Math.Max(name.Length, unit.Length + 2);
                for (int r = 0; r < Math.Min(rows, 300); r++) longest = Math.Max(longest, Table.Text(r, c).Length);
                _left[c + 1] = _left[c] + Math.Clamp(longest * letter + 18, 74, 320);
            }
            (Row, ToRow) = (Math.Clamp(Row, 0, Math.Max(0, rows - 1)), Math.Clamp(ToRow, 0, Math.Max(0, rows - 1)));
            (Column, ToColumn) = (Math.Clamp(Column, 0, Math.Max(0, columns - 1)), Math.Clamp(ToColumn, 0, Math.Max(0, columns - 1)));
            var (down, across) = (_owner._down, _owner._across);
            (down.Maximum, down.ViewportSize, down.LargeChange, down.SmallChange) = (Math.Max(0, rows - FullRows), FullRows, FullRows, 1);
            double room = Math.Max(1, Bounds.Width - NumberWidth);
            (across.Maximum, across.ViewportSize, across.LargeChange, across.SmallChange) = (Math.Max(0, _left[columns] - room), room, room, 30);
            down.IsVisible = down.Maximum > 0;
            across.IsVisible = across.Maximum > 0;
            Describe();
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e) { base.OnSizeChanged(e); Measure(); InvalidateVisual(); }

        private void Describe()
        {
            var (r1, c1, r2, c2) = Selection;
            _owner._about.Text = Table?.About(r1, c1, r2, c2) ?? "";
            if (Table is not { RowCount: > 0, ColumnCount: > 0 } table) { AutomationProperties.SetName(this, "Empty table"); return; }
            string value = table.Text(Row, Column);
            AutomationProperties.SetName(this, $"{table.Name}, {table.Heading(Column).Name}, row {Row + 1}, {(value.Length == 0 ? "empty" : value)}");
        }

        public Rect CellAt(int row, int column) => new(NumberWidth + _left[column] - _owner._across.Value, HeadingHeight + (row - FirstRow) * RowHeight, _left[column + 1] - _left[column], RowHeight);

        public override void Render(DrawingContext d)
        {
            d.FillRectangle(Brush("SurfaceBg"), new Rect(Bounds.Size)); // also lets the pointer hit the empty part
            if (Table is not { } table) return;
            IBrush ink = Brush("TextPrimary"), calculated = Brush("AccentSoftText"), muted = Brush("TextMuted"), head = Brush("CardAltBg"), chosen = Brush("AccentSoftBorder");
            var line = new Pen(Brush("BorderHairline"));
            var (r1, c1, r2, c2) = Selection;
            int last = Math.Min(table.RowCount - 1, FirstRow + (int)Math.Ceiling((Bounds.Height - HeadingHeight) / RowHeight));
            using (d.PushClip(new Rect(NumberWidth, 0, Math.Max(0, Bounds.Width - NumberWidth), Bounds.Height)))
                for (int c = 0; c < table.ColumnCount; c++)
                {
                    var top = CellAt(FirstRow, c);
                    if (top.Right < NumberWidth || top.X > Bounds.Width) continue;
                    for (int r = FirstRow; r <= last; r++)
                    {
                        var cell = CellAt(r, c);
                        if (table.Look?.At(r, table.Heading(c).Name) is > 0 and var colour) d.FillRectangle(Tint(colour), cell);
                        if (r >= r1 && r <= r2 && c >= c1 && c <= c2) d.FillRectangle(chosen, cell);
                        d.DrawLine(line, cell.BottomLeft, cell.BottomRight);
                        d.DrawLine(line, cell.TopRight, cell.BottomRight);
                        string text = table.Text(r, c);
                        if (text.Length == 0) continue;
                        bool entered = table.IsEntered(r, c);
                        var said = Say(text, entered ? ink : calculated, entered && table is ParametricGrid);
                        said.MaxTextWidth = cell.Width - 8;
                        said.MaxLineCount = 1;
                        said.Trimming = TextTrimming.CharacterEllipsis;
                        d.DrawText(said, new Point(table[r, c].Text == null ? Math.Max(cell.X + 4, cell.Right - 6 - said.Width) : cell.X + 5, cell.Y + (RowHeight - said.Height) / 2));
                    }
                    var heading = new Rect(top.X, 0, top.Width, HeadingHeight);
                    d.FillRectangle(c >= c1 && c <= c2 ? chosen : head, heading);
                    d.DrawLine(line, heading.TopRight, heading.BottomRight);
                    var (name, unit) = table.Heading(c);
                    var title = Say(name, ink, true);
                    (title.MaxTextWidth, title.MaxLineCount, title.Trimming) = (heading.Width - 8, 1, TextTrimming.CharacterEllipsis);
                    d.DrawText(title, new Point(heading.X + 6, 4));
                    if (unit.Length > 0) d.DrawText(Say($"[{unit}]", muted, size: 11), new Point(heading.X + 6, 20));
                }
            for (int r = FirstRow; r <= last; r++)
            {
                var cell = new Rect(0, HeadingHeight + (r - FirstRow) * RowHeight, NumberWidth, RowHeight);
                d.FillRectangle(r >= r1 && r <= r2 ? chosen : head, cell);
                d.DrawLine(line, cell.BottomLeft, cell.BottomRight);
                var number = Say((r + 1).ToString(CultureInfo.InvariantCulture), muted, size: 11);
                d.DrawText(number, new Point(cell.Right - 8 - number.Width, cell.Y + (RowHeight - number.Height) / 2));
            }
            for (int r = FirstRow; table.Look is { HasRows: true } look && r <= last; r++)
                if (look.HasLine(r) && HeadingHeight + (r - FirstRow + 1) * RowHeight is var y) d.DrawLine(new Pen(ink, 1.5), new Point(NumberWidth, y), new Point(Math.Min(Bounds.Width, NumberWidth + _left[^1] - _owner._across.Value), y));
            d.FillRectangle(head, new Rect(0, 0, NumberWidth, HeadingHeight));
            d.DrawLine(line, new Point(0, HeadingHeight), new Point(Bounds.Width, HeadingHeight));
            d.DrawLine(line, new Point(NumberWidth, 0), new Point(NumberWidth, Bounds.Height));
            if (table.RowCount == 0 || table.ColumnCount == 0) return;
            var current = CellAt(Row, Column);
            if (Row >= FirstRow && current.X >= NumberWidth - 1) d.DrawRectangle(new Pen(Brush("AccentPrimary"), IsFocused ? 2 : 1), current.Deflate(1));
        }

        public void BringIntoSight(int row, int column)
        {
            var (down, across) = (_owner._down, _owner._across);
            if (row < down.Value) down.Value = row;
            else if (row >= FirstRow + FullRows) down.Value = row - FullRows + 1;
            double room = Bounds.Width - NumberWidth;
            if (_left[column] < across.Value) across.Value = _left[column];
            else if (_left[column + 1] > across.Value + room) across.Value = Math.Min(_left[column], _left[column + 1] - room);
        }

        public void Select(int row, int column, bool extend = false)
        {
            if (Table is not { RowCount: > 0, ColumnCount: > 0 } table) return;
            (row, column) = (Math.Clamp(row, 0, table.RowCount - 1), Math.Clamp(column, 0, table.ColumnCount - 1));
            // The far end of the selection moves; the cell where it began stays the current one.
            (ToRow, ToColumn) = (row, column);
            if (!extend) (Row, Column) = (row, column);
            BringIntoSight(row, column);
            Describe();
            InvalidateVisual();
        }

        public void Go(int rows, int columns) => Select(Row + rows, Column + columns);
        public void SelectAll() { if (Table is { } t) { (Row, Column, ToRow, ToColumn) = (0, 0, t.RowCount - 1, t.ColumnCount - 1); InvalidateVisual(); } }

        protected override void OnGotFocus(GotFocusEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }
        protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || Table is not { } table) return;
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            void Move(int rows, int columns) { if (shift) Select(ToRow + rows, ToColumn + columns, true); else Go(rows, columns); }
            switch (e.Key)
            {
                case Key.Up: Move(ctrl ? -table.RowCount : -1, 0); break;
                case Key.Down: Move(ctrl ? table.RowCount : 1, 0); break;
                case Key.Left: Move(0, ctrl ? -table.ColumnCount : -1); break;
                case Key.Right: Move(0, ctrl ? table.ColumnCount : 1); break;
                case Key.PageUp: Move(-FullRows, 0); break;
                case Key.PageDown: Move(FullRows, 0); break;
                case Key.Home: Select(ctrl ? 0 : ToRow, 0, shift); break;
                case Key.End: Select(ctrl ? table.RowCount - 1 : ToRow, table.ColumnCount - 1, shift); break;
                case Key.Enter: _owner.Open(null); break;
                case Key.Delete or Key.Back: _owner.Clear(); break;
                case Key.C when ctrl: _owner.Copy(shift); break;
                case Key.X when ctrl: _owner.Edit("Cut"); break;
                case Key.V when ctrl: _owner.Paste(); break;
                case Key.A when ctrl: SelectAll(); break;
                case Key.Apps: _owner.OpenMenu(false, false); break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnTextInput(TextInputEventArgs e)
        {
            base.OnTextInput(e);
            if (e.Handled || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            _owner.Open(e.Text);
            e.Handled = true;
        }

        private bool _pulling;

        private (int Row, int Column) CellUnder(Point p)
        {
            int row = p.Y < HeadingHeight ? -1 : FirstRow + (int)((p.Y - HeadingHeight) / RowHeight);
            double x = p.X - NumberWidth + _owner._across.Value;
            return (row, p.X < NumberWidth ? -1 : Math.Max(0, Array.FindLastIndex(_left, l => l <= x)));
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            _owner.Leave(keep: true);
            Focus();
            e.Handled = true;
            if (Table is not { RowCount: > 0, ColumnCount: > 0 } table) return;
            var point = e.GetCurrentPoint(this);
            var (row, column) = CellUnder(point.Position);
            var (r1, c1, r2, c2) = Selection;
            bool right = point.Properties.IsRightButtonPressed, onHeading = row < 0, onNumber = column < 0;
            bool inside = (onHeading || row >= r1 && row <= r2) && (onNumber || column >= c1 && column <= c2);
            if (onHeading && onNumber) SelectAll();
            else if (right && inside && (!onHeading || r1 == 0 && r2 == table.RowCount - 1) && (!onNumber || c1 == 0 && c2 == table.ColumnCount - 1)) { }
            else if (onHeading)
            {
                (Row, Column, ToRow, ToColumn) = (0, e.KeyModifiers == KeyModifiers.Shift ? Column : Math.Min(column, table.ColumnCount - 1), table.RowCount - 1, Math.Min(column, table.ColumnCount - 1));
                Describe();
                InvalidateVisual();
            }
            else if (onNumber)
            {
                row = Math.Min(row, table.RowCount - 1);
                (Row, Column, ToRow, ToColumn) = (e.KeyModifiers == KeyModifiers.Shift ? Row : row, 0, row, table.ColumnCount - 1);
                InvalidateVisual();
            }
            else Select(row, column, e.KeyModifiers == KeyModifiers.Shift);
            if (right) _owner.OpenMenu(onHeading, onNumber);
            else if (e.ClickCount == 2) { if (onHeading) { if (_owner.Table is { NamesColumns: true }) _owner.NameColumn(); else _owner.AlterValues(); } else if (!onNumber) _owner.Open(null); }
            else _pulling = !onHeading && !onNumber;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_pulling && CellUnder(e.GetPosition(this)) is { Row: >= 0, Column: >= 0 } at && (at.Row, at.Column) != (ToRow, ToColumn)) Select(at.Row, at.Column, extend: true);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _pulling = false; }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.KeyModifiers == KeyModifiers.Shift || e.Delta.X != 0) _owner._across.Value -= 40 * (e.Delta.X != 0 ? e.Delta.X : e.Delta.Y);
            else _owner._down.Value -= 3 * e.Delta.Y;
            e.Handled = true;
        }
    }
}
