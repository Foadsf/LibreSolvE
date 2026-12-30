using LibreSolvE.Core.IO;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Diagrams;

public enum DiagramOrder { ToFront, Forward, Backward, ToBack }
public enum DiagramSide { Left, Center, Right, Top, Middle, Bottom }

/// <summary>Copying, ordering, turning and grouping of the items, and taking changes back.</summary>
public sealed partial class Diagram
{
    // ------------------------------------------------------------------ taking changes back

    /// <summary>All that can change in an item. The item itself stays the same one, so that it can stay selected.</summary>
    private sealed record Kept(DiagramItem Item, byte[] Record, byte[]? Text, List<EesSections.DiagramText>? Options, byte[]? Data, List<byte[]>? Strings, List<int>? Members,
        string? Name, string? Variable, string Units, (byte, byte) Format, (double, double) Limits, (int, string)[] References)
    {
        public static Kept Of(DiagramItem i) => new(i, (byte[])i.Record.Clone(), (byte[]?)i.Text?.Text.Clone(), i.Text?.Options, i.Shape?.Data, i.Shape?.Strings?.ToList(), i.Shape?.Members, i.Name, i.Variable, i.VariableUnits, i.Format, i.Limits, i.References.Select(r => (r.Key, r.Value)).ToArray());

        public void Restore()
        {
            Record.CopyTo(Item.Record, 0);
            if (Item.Text is { } text) (text.Text, text.Options) = (Text!, Options!);
            if (Item.Shape is { } shape) (shape.Data, shape.Strings, shape.Members) = (Data, Strings, Members);
            (Item.Name, Item.Variable, Item.VariableUnits, Item.Format, Item.Limits) = (Name, Variable, Units, Format, Limits);
            Item.References.Clear();
            foreach (var (at, name) in References) Item.References[at] = name;
        }
    }

    private sealed record Moment(int Version, Kept[] Items, DiagramItem[] Order, EesSections.DiagramText[] Texts, EesSections.Shape[] Shapes);

    private readonly List<Moment> _before = new(), _after = new();
    private Moment Now() => new(Version, AllItems.Select(Kept.Of).ToArray(), _items.ToArray(), _sections.DiagramTexts.ToArray(), _sections.DiagramShapes.ToArray());

    /// <summary>Call this before a change that the user can take back. Several changes until the next call are one step.</summary>
    public void BeginChange()
    {
        _before.RemoveAll(m => m.Version == Version);
        _before.Add(Now());
        if (_before.Count > 100) _before.RemoveAt(0);
        _after.Clear();
    }

    public bool CanUndo => _before.Any(m => m.Version != Version);
    public bool CanRedo => _after.Count > 0;
    public bool Undo() { _before.RemoveAll(m => m.Version == Version); return Step(_before, _after); }
    public bool Redo() => Step(_after, _before);
    public void ForgetChanges() { _before.Clear(); _after.Clear(); }

    private bool Step(List<Moment> from, List<Moment> to)
    {
        if (from.Count == 0) return false;
        Moment then = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Now());
        _items.Clear();
        _items.AddRange(then.Order);
        _sections.DiagramTexts.Clear();
        _sections.DiagramTexts.AddRange(then.Texts);
        _sections.DiagramShapes.Clear();
        _sections.DiagramShapes.AddRange(then.Shapes);
        foreach (Kept item in then.Items) item.Restore();
        IsChanged = true;
        return true;
    }

    // ------------------------------------------------------------------ copies

    private static EesSections.DiagramText CopyOf(EesSections.DiagramText t) => new() { Record = (byte[])t.Record.Clone(), Text = (byte[])t.Text.Clone(), Options = t.Options.ConvertAll(CopyOf), PictureFrame = t.PictureFrame, Picture = t.Picture, PictureCount = t.PictureCount };
    private static EesSections.Shape CopyOf(EesSections.Shape s) => new() { Record = (byte[])s.Record.Clone(), Data = s.Data, Strings = s.Strings?.ToList() };

    private static DiagramItem CopyOf(DiagramItem item)
    {
        var parts = item.Parts.Select(CopyOf).ToArray();
        EesSections.Shape? shape = item.Shape != null ? CopyOf(item.Shape) : null;
        if (shape != null && parts.Length > 0) shape.Parts = Stored(parts);
        var copy = new DiagramItem { Text = item.Text != null ? CopyOf(item.Text) : null, Shape = shape, Kind = item.Kind, Parts = parts };
        (copy.Variable, copy.VariableUnits, copy.Format, copy.Limits) = (item.Variable, item.VariableUnits, item.Format, item.Limits);
        // Name.left and the like belong to the first item, or both would stand in the same place.
        foreach (var (at, name) in item.References)
            if (at == 1) copy.References[at] = name; else copy.Put16(at, 0);
        return copy;
    }

    /// <summary>Copies of items that do not belong to a window yet. They stay as they are when the items change.</summary>
    public static IReadOnlyList<DiagramItem> Copy(IEnumerable<DiagramItem> items) => items.Where(i => i.Shape?.Members == null).Select(CopyOf).ToArray();

    /// <summary>Puts copies of the items on a window, moved a little.</summary>
    public IReadOnlyList<DiagramItem> Paste(IEnumerable<DiagramItem> copies, int window, double right = 16, double down = 16)
    {
        var made = Copy(copies);
        foreach (DiagramItem item in made)
        {
            Shift(item, right, down);
            Insert(item, window);
        }
        if (made.Count > 0) IsChanged = true;
        return made;
    }

    private void Insert(DiagramItem item, int window)
    {
        void On(DiagramItem i) { i.Put16(i.Text != null ? 0x3D : 0x39, window); foreach (DiagramItem part in i.Parts) On(part); }
        On(item);
        if (item.Text != null) { _sections.DiagramTexts.Add(item.Text); _items.Add(item); return; }
        _sections.DiagramShapes.Add(item.Shape!);
        // Shapes are drawn before the texts.
        _items.Insert(_items.FindLastIndex(i => i.Shape != null) + 1, item);
    }

    private static void Shift(DiagramItem item, double dx, double dy)
    {
        foreach (DiagramItem part in item.Parts) Shift(part, dx, dy);
        item.Rect = item.Rect with { Left = item.Rect.Left + dx, Top = item.Rect.Top + dy };
    }

    // ------------------------------------------------------------------ order

    /// <summary>Changes what is drawn over what. EES draws all texts and controls over the drawings, so each goes in front of or behind its like.</summary>
    public void Arrange(IReadOnlyCollection<DiagramItem> items, DiagramOrder order)
    {
        foreach (bool shapes in new[] { true, false })
        {
            foreach (var window in items.Where(i => i.Shape != null == shapes).GroupBy(i => i.Window))
            {
                var all = _items.Where(i => i.Shape != null == shapes && i.Window == window.Key).ToList();
                var chosen = all.Where(window.Contains).ToList();
                var wanted = all.ToList();
                if (order is DiagramOrder.ToFront or DiagramOrder.ToBack)
                {
                    wanted.RemoveAll(chosen.Contains);
                    wanted.InsertRange(order == DiagramOrder.ToFront ? wanted.Count : 0, chosen);
                }
                else if (order == DiagramOrder.Forward)
                {
                    for (int i = wanted.Count - 2; i >= 0; i--) if (chosen.Contains(wanted[i]) && !chosen.Contains(wanted[i + 1])) (wanted[i], wanted[i + 1]) = (wanted[i + 1], wanted[i]);
                }
                else
                {
                    for (int i = 1; i < wanted.Count; i++) if (chosen.Contains(wanted[i]) && !chosen.Contains(wanted[i - 1])) (wanted[i], wanted[i - 1]) = (wanted[i - 1], wanted[i]);
                }
                if (wanted.SequenceEqual(all)) continue;
                var places = all.ConvertAll(i => _items.IndexOf(i));
                for (int i = 0; i < all.Count; i++) _items[places[i]] = wanted[i];
                if (shapes) KeepingMembers(() => Sort(_sections.DiagramShapes, all.ConvertAll(i => i.Shape!), wanted.ConvertAll(i => i.Shape!)));
                else Sort(_sections.DiagramTexts, all.ConvertAll(i => i.Text!), wanted.ConvertAll(i => i.Text!));
                IsChanged = true;
            }
        }
    }

    private static void Sort<T>(List<T> list, List<T> all, List<T> wanted)
    {
        var places = all.ConvertAll(list.IndexOf);
        places.Sort();
        for (int i = 0; i < places.Count; i++) list[places[i]] = wanted[i];
    }

    /// <summary>Some groups name their members by their number in the list of shapes.</summary>
    private void KeepingMembers(Action change)
    {
        var shapes = _sections.DiagramShapes;
        var named = shapes.Where(s => s.Members != null).Select(s => (Group: s, Members: s.Members!.Where(m => m >= 0 && m < shapes.Count).Select(m => shapes[m]).ToArray())).ToArray();
        change();
        foreach (var (group, members) in named) group.Members = members.Select(m => shapes.IndexOf(m)).Where(m => m >= 0).ToList();
    }

    /// <summary>Lines the items up with the outermost of them. <paramref name="placeOf"/> gives where an item is seen, as a text has no size of its own.</summary>
    public void Align(IReadOnlyCollection<DiagramItem> items, DiagramSide side, Func<DiagramItem, DiagramRect> placeOf)
    {
        if (items.Count < 2) return;
        double left = items.Min(i => placeOf(i).Left), right = items.Max(i => placeOf(i).Right), top = items.Min(i => placeOf(i).Top), bottom = items.Max(i => placeOf(i).Bottom);
        foreach (DiagramItem item in items)
        {
            DiagramRect r = placeOf(item);
            var (dx, dy) = side switch
            {
                DiagramSide.Left => (left - r.Left, 0.0),
                DiagramSide.Right => (right - r.Right, 0),
                DiagramSide.Center => ((left + right) / 2 - r.Left - r.Width / 2, 0),
                DiagramSide.Top => (0.0, top - r.Top),
                DiagramSide.Bottom => (0, bottom - r.Bottom),
                _ => (0, (top + bottom) / 2 - r.Top - r.Height / 2)
            };
            if (dx != 0 || dy != 0) Move(item, item.Rect with { Left = Math.Round(item.Rect.Left + dx), Top = Math.Round(item.Rect.Top + dy) });
        }
    }

    // ------------------------------------------------------------------ turning

    public static bool CanTurn(DiagramItem item) => item.Kind is DiagramKind.Line or DiagramKind.Box or DiagramKind.Ellipse or DiagramKind.Polygon or DiagramKind.Picture;

    /// <summary>Degrees counterclockwise.</summary>
    public static double AngleOf(DiagramItem item) => CanTurn(item) && item.Kind != DiagramKind.Line ? item.I16(0x19) : 0;

    public void Turn(DiagramItem item, double degrees)
    {
        if (!CanTurn(item)) throw new ArgumentException($"A {Words(item.Kind)} cannot be turned.");
        if (item.Kind == DiagramKind.Line)
        {
            var r = item.Rect;
            double cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2, turn = -degrees * Math.PI / 180;
            double w = r.Width * Math.Cos(turn) - r.Height * Math.Sin(turn), h = r.Width * Math.Sin(turn) + r.Height * Math.Cos(turn);
            item.Rect = new(Math.Round(cx - w / 2), Math.Round(cy - h / 2), Math.Round(w), Math.Round(h));
        }
        else item.Put16(0x19, ((item.I16(0x19) + degrees) % 360 + 540) % 360 - 180);
        IsChanged = true;
    }

    public void Flip(DiagramItem item, bool horizontally)
    {
        if (!CanTurn(item)) throw new ArgumentException($"A {Words(item.Kind)} cannot be flipped.");
        var r = item.Rect;
        if (item.Kind == DiagramKind.Line) item.Rect = horizontally ? new(r.Right, r.Top, -r.Width, r.Height) : new(r.Left, r.Bottom, r.Width, -r.Height);
        else if (item.Kind == DiagramKind.Polygon) SetPoints(item, PointsOf(item, r).Select(p => horizontally ? new ScenePoint(r.Left + r.Right - p.X, p.Y) : new ScenePoint(p.X, r.Top + r.Bottom - p.Y)).ToList());
        else if (item.Kind == DiagramKind.Picture) item.Record[horizontally ? 0x29 : 0x2A] ^= 1;
        // The mirror image of something that is turned is turned the other way.
        if (item.Kind != DiagramKind.Line) item.Put16(0x19, -item.I16(0x19));
        IsChanged = true;
    }

    // ------------------------------------------------------------------ polygons

    private const int MostPoints = 500;

    /// <summary>The corners as they are seen in <paramref name="r"/>, before the polygon is turned.</summary>
    public static IReadOnlyList<ScenePoint> PointsOf(DiagramItem polygon, DiagramRect r)
    {
        // The points stand in the file as they were drawn; the rectangle around them tells how they were moved since.
        byte[] data = polygon.Shape!.Data ?? Array.Empty<byte>();
        var points = Enumerable.Range(0, Math.Min(polygon.I16(0x1D), data.Length / 8)).Select(i => new ScenePoint(BitConverter.ToInt32(data, 8 * i), BitConverter.ToInt32(data, 8 * i + 4))).ToList();
        if (points.Count < 2) return Array.Empty<ScenePoint>();
        SceneBox was = SceneTransform.Around(points);
        double sx = was.Right > was.Left ? r.Width / (was.Right - was.Left) : 1, sy = was.Bottom > was.Top ? r.Height / (was.Bottom - was.Top) : 1;
        return points.ConvertAll(p => new ScenePoint(r.Left + (p.X - was.Left) * sx, r.Top + (p.Y - was.Top) * sy));
    }

    /// <summary>EES repeats the first corner at the end; these are the ones that differ.</summary>
    public static IReadOnlyList<ScenePoint> CornersOf(DiagramItem polygon) => PointsOf(polygon, polygon.Rect) is { Count: > 1 } p && p[0] == p[^1] ? p.Take(p.Count - 1).ToArray() : PointsOf(polygon, polygon.Rect);

    private void SetPoints(DiagramItem polygon, IReadOnlyList<ScenePoint> points)
    {
        var data = new byte[8 * MostPoints];
        for (int i = 0; i < points.Count; i++)
        {
            BitConverter.TryWriteBytes(data.AsSpan(8 * i), (int)Math.Round(points[i].X));
            BitConverter.TryWriteBytes(data.AsSpan(8 * i + 4), (int)Math.Round(points[i].Y));
        }
        polygon.Shape!.Data = data;
        polygon.Put16(0x1D, points.Count);
        SceneBox b = SceneTransform.Around(points);
        polygon.Rect = new(Math.Round(b.Left), Math.Round(b.Top), Math.Round(b.Right) - Math.Round(b.Left), Math.Round(b.Bottom) - Math.Round(b.Top));
        IsChanged = true;
    }

    private void SetCorners(DiagramItem polygon, IReadOnlyList<ScenePoint> corners) => SetPoints(polygon, corners.Append(corners[0]).ToArray());

    public void MoveCorner(DiagramItem polygon, int corner, double x, double y)
    {
        var corners = CornersOf(polygon).ToArray();
        corners[corner] = new(Math.Round(x), Math.Round(y));
        SetCorners(polygon, corners);
    }

    /// <summary>Puts a corner on the side that is nearest to a point. Returns its number.</summary>
    public int AddCorner(DiagramItem polygon, double x, double y)
    {
        var corners = CornersOf(polygon).ToList();
        if (corners.Count >= MostPoints - 1) throw new ArgumentException($"A polygon has at most {MostPoints - 1} corners.");
        double Away(int i)
        {
            ScenePoint a = corners[i], b = corners[(i + 1) % corners.Count];
            double dx = b.X - a.X, dy = b.Y - a.Y, long2 = dx * dx + dy * dy, t = long2 == 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / long2, 0, 1);
            return Math.Pow(a.X + t * dx - x, 2) + Math.Pow(a.Y + t * dy - y, 2);
        }
        int side = Enumerable.Range(0, corners.Count).MinBy(Away);
        corners.Insert(side + 1, new(x, y));
        SetCorners(polygon, corners);
        return side + 1;
    }

    /// <summary>Takes away the corner that is nearest to a point.</summary>
    public void RemoveCorner(DiagramItem polygon, double x, double y)
    {
        var corners = CornersOf(polygon).ToList();
        if (corners.Count <= 3) throw new ArgumentException("A polygon keeps three corners.");
        corners.Remove(corners.MinBy(p => Math.Pow(p.X - x, 2) + Math.Pow(p.Y - y, 2)));
        SetCorners(polygon, corners);
    }

    // ------------------------------------------------------------------ pictures and groups

    /// <summary>Puts a picture on a window, from the bytes of a Windows metafile (.emf or .wmf).</summary>
    public DiagramItem AddPicture(byte[] metafile, int window, double left, double top)
    {
        if (Metafile.Read(metafile) is not { } picture) throw new ArgumentException("This is not a Windows metafile that can be read.");
        double fit = Math.Min(1, 640 / Math.Max(1, picture.Width));
        return NewPicture(metafile, window, new(left, top, Math.Max(8, Math.Round(picture.Width * fit)), Math.Max(8, Math.Round(picture.Height * fit))));
    }

    /// <summary>Puts a picture on a window, from pixels by column and row: 0xRRGGBB, or -1 where it is clear.</summary>
    public DiagramItem AddPicture(int[,] pixels, int window, double left, double top) => AddPicture(MetafileWriter.Write(pixels), window, left, top);

    private DiagramItem NewPicture(byte[] data, int window, DiagramRect r, DiagramItem[]? parts = null)
    {
        var shape = new EesSections.Shape { Record = NewRecord(EesSections.ShapeSize, (0, 3)), Data = data };
        BitConverter.TryWriteBytes(shape.Record.AsSpan(0x5F), (float)(r.Height / Math.Max(1, r.Width)));
        if (parts != null)
        {
            shape.Parts = Stored(parts);
            shape.Record[0x67] = 1;
        }
        var item = new DiagramItem { Shape = shape, Kind = DiagramKind.Picture, Parts = parts ?? Array.Empty<DiagramItem>() };
        Insert(item, window);
        item.Rect = r;
        IsChanged = true;
        return item;
    }

    /// <summary>The parts of a group as the file has them: the drawings, and at the end a record with all texts.</summary>
    private static List<EesSections.Shape> Stored(IReadOnlyCollection<DiagramItem> parts)
    {
        var shapes = parts.Where(p => p.Shape != null).Select(p => p.Shape!).ToList();
        shapes.Add(new EesSections.Shape { Record = NewRecord(EesSections.ShapeSize, (0, 4)), Texts = parts.Where(p => p.Text != null).Select(p => p.Text!).ToList() });
        return shapes;
    }

    /// <summary>A group is a picture, so only what is drawn can be in it.</summary>
    public static bool CanGroup(DiagramItem item) => item.Kind == DiagramKind.Text && item.Variable == null || CanTurn(item) && item.References.Count == 0;

    /// <summary>Makes one item of several, as EES does: a picture that remembers what it was made of.</summary>
    public DiagramItem Group(IReadOnlyCollection<DiagramItem> items)
    {
        if (items.Count < 2) throw new ArgumentException("Select at least two items to group.");
        if (items.FirstOrDefault(i => !CanGroup(i)) is { } alive) throw new ArgumentException(alive.References.Count > 0 && CanTurn(alive)
            ? $"The {Words(alive.Kind)} goes by the variable {alive.References.OrderBy(r => r.Key).First().Value}, which it could not do in a group."
            : $"A {Words(alive.Kind)} would stop working in a group. Group only texts, lines, shapes and pictures.");
        var parts = _items.Where(items.Contains).ToArray();
        int window = parts[0].Window;
        var (place, scene) = Alone(parts, window);
        byte[] picture = MetafileWriter.Write(scene.Items, place.Left, place.Top, place.Width, place.Height);
        foreach (DiagramItem part in parts) Remove(part);
        return NewPicture(picture, window, place, parts);
    }

    /// <summary>The items drawn alone on a sheet, and the space that they need with a small rim.</summary>
    private (DiagramRect Place, DiagramScene Scene) Alone(IReadOnlyCollection<DiagramItem> items, int window)
    {
        var alone = new Diagram(new EesSections(), items.ToList(), Windows);
        var scene = DiagramScene.Build(alone, window, new DiagramValues(_ => null, _ => null, _ => null), showHidden: true);
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var (item, r) in scene.Places)
        {
            // What is turned reaches beyond its rectangle.
            double angle = AngleOf(item) * Math.PI / 180, cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
            double w = Math.Abs(r.Width * Math.Cos(angle)) + Math.Abs(r.Height * Math.Sin(angle)), h = Math.Abs(r.Width * Math.Sin(angle)) + Math.Abs(r.Height * Math.Cos(angle));
            (left, right, top, bottom) = (Math.Min(left, cx - w / 2), Math.Max(right, cx + w / 2), Math.Min(top, cy - h / 2), Math.Max(bottom, cy + h / 2));
        }
        (left, top) = (Math.Floor(left) - 2, Math.Floor(top) - 2);
        return (new(left, top, Math.Ceiling(right) + 2 - left, Math.Ceiling(bottom) + 2 - top), scene);
    }

    public static bool IsGroup(DiagramItem item) => item.Kind == DiagramKind.Picture && item.Parts.Count > 0;

    /// <summary>Puts the parts of a group back on the window, where the group is now.</summary>
    public IReadOnlyList<DiagramItem> Ungroup(DiagramItem group)
    {
        if (!IsGroup(group)) throw new ArgumentException("This is not a group.");
        var now = group.Rect;
        bool mirrored = group.Record[0x29] != 0, upsideDown = group.Record[0x2A] != 0;
        double angle = AngleOf(group);
        // EES moves the group but not its parts, so where they are follows from what is around them: here with a rim, in EES without.
        var (was, scene) = Alone(group.Parts, group.Window);
        var seen = scene.Places.DistinctBy(p => p.Item).ToDictionary(p => p.Item, p => p.Rect);
        double left = group.Parts.Min(p => Math.Min(p.Rect.Left, p.Rect.Right)), right = group.Parts.Max(p => Math.Max(p.Rect.Left, p.Rect.Right));
        double top = group.Parts.Min(p => Math.Min(p.Rect.Top, p.Rect.Bottom)), bottom = group.Parts.Max(p => Math.Max(p.Rect.Top, p.Rect.Bottom));
        if (Metafile.Read(group.Shape!.Data ?? Array.Empty<byte>()) is not { } picture || Math.Abs(picture.Width - was.Width) > 0.5 || Math.Abs(picture.Height - was.Height) > 0.5)
            was = new DiagramRect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        double sx = now.Width / was.Width, sy = now.Height / was.Height, cx = now.Left + now.Width / 2, cy = now.Top + now.Height / 2;
        var parts = group.Parts.ToArray();
        int window = group.Window;
        Remove(group);
        foreach (DiagramItem part in parts)
        {
            var r = part.Text != null && seen.TryGetValue(part, out var text) ? text : part.Rect;
            double w = r.Width * sx, h = r.Height * sy, x = now.Left + (r.Left - was.Left) * sx, y = now.Top + (r.Top - was.Top) * sy;
            if (mirrored) x = now.Left + now.Right - x - w;
            if (upsideDown) y = now.Top + now.Bottom - y - h;
            Insert(part, window);
            bool grows = part.Text != null && part.Rect.Width == 0;
            part.Rect = new(Math.Round(x), Math.Round(y), grows ? 0 : Math.Round(w), grows ? 0 : Math.Round(h));
            if (part.Text != null && Math.Abs(sy - 1) > 0.02) part.Put16(0x29, Math.Clamp(part.FontSize * sy, 6, 120));
            if (!CanTurn(part)) continue;
            if (mirrored) Flip(part, true);
            if (upsideDown) Flip(part, false);
            if (angle == 0) continue;
            double turn = -angle * Math.PI / 180, dx = x + w / 2 - cx, dy = y + h / 2 - cy;
            part.Rect = part.Rect with { Left = Math.Round(cx + dx * Math.Cos(turn) - dy * Math.Sin(turn) - part.Rect.Width / 2), Top = Math.Round(cy + dx * Math.Sin(turn) + dy * Math.Cos(turn) - part.Rect.Height / 2) };
            Turn(part, angle);
        }
        IsChanged = true;
        return parts;
    }
}
