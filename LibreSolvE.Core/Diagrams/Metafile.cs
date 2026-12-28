using System.Buffers.Binary;
using System.Text;
using LibreSolvE.Core.Plotting;

namespace LibreSolvE.Core.Diagrams;

/// <summary>
/// A Windows metafile, the format of the pictures on a Diagram window, as lines, areas, texts and images. Both
/// enhanced metafiles (EMF) and the older ones with a size in front (WMF) are read.
/// </summary>
public sealed class Metafile
{
    /// <summary>The picture in a square of 1 by 1.</summary>
    public IReadOnlyList<SceneItem> Items => _items;
    /// <summary>The natural size in pixels of 1/96 inch.</summary>
    public double Width { get; private set; } = 1;
    public double Height { get; private set; } = 1;

    private readonly List<SceneItem> _items = new();

    private Metafile() { }

    /// <summary>Null when the bytes are no metafile.</summary>
    public static Metafile? Read(byte[] data)
    {
        try
        {
            var picture = new Metafile();
            if (data.Length > 88 && I32(data, 0) == 1 && I32(data, 40) == 0x464D4520) new Player(picture).PlayEnhanced(data);
            else if (data.Length > 40 && U32(data, 0) == 0x9AC6CDD7) new Player(picture).PlayOld(data);
            else return null;
            return picture;
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { return null; }
    }

    /// <summary>The picture in a rectangle, turned counterclockwise around its middle.</summary>
    public IEnumerable<SceneItem> Place(double left, double top, double width, double height, double angle = 0, bool flipHorizontally = false, bool flipVertically = false)
    {
        double turn = -angle * Math.PI / 180, cos = Math.Cos(turn), sin = Math.Sin(turn);
        ScenePoint To(double x, double y)
        {
            double dx = ((flipHorizontally ? 1 - x : x) - 0.5) * width, dy = ((flipVertically ? 1 - y : y) - 0.5) * height;
            return new(left + width / 2 + dx * cos - dy * sin, top + height / 2 + dx * sin + dy * cos);
        }
        return SceneTransform.Apply(_items, p => To(p.X, p.Y), Math.Sqrt(Math.Abs(width * height)), height, width, angle, 0.75);
    }

    private static int I32(byte[] d, int at) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(at));
    private static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));
    private static int I16(byte[] d, int at) => BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(at));
    private static int U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    private static float F32(byte[] d, int at) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(at));

    /// <summary>Colours of Windows have red in the lowest byte.</summary>
    internal static string Color(uint bgr) => $"#{bgr & 0xFF:X2}{bgr >> 8 & 0xFF:X2}{bgr >> 16 & 0xFF:X2}";

    private readonly record struct Matrix(double A, double B, double C, double D, double X, double Y)
    {
        public static readonly Matrix One = new(1, 0, 0, 1, 0, 0);
        public ScenePoint Of(double x, double y) => new(A * x + C * y + X, B * x + D * y + Y);
        /// <summary>First this one, then the other.</summary>
        public Matrix Then(Matrix o) => new(A * o.A + B * o.C, A * o.B + B * o.D, C * o.A + D * o.C, C * o.B + D * o.D, X * o.A + Y * o.C + o.X, X * o.B + Y * o.D + o.Y);
        public double Size => Math.Sqrt(Math.Abs(A * D - B * C));
    }

    private sealed record Pen(string? Color, double Width, string Dash);
    private sealed record Brush(string? Color);
    private sealed record Font(double Height, double Escapement, bool Bold, bool Italic, bool Underlined, string Face);

    /// <summary>What SaveDC keeps.</summary>
    private sealed record State
    {
        public Matrix World = Matrix.One;
        public int Mode = 1;
        public (double X, double Y) WindowAt, WindowSize = (1, 1), ViewAt, ViewSize = (1, 1);
        public Pen Pen = new("#000000", 0, "solid");
        public Brush Brush = new("#FFFFFF");
        public Font Font = new(-12, 0, false, false, false, "");
        public string TextColor = "#000000", BackColor = "#FFFFFF";
        public bool Opaque = true, Winding, NoDrawing;
        public int Align;
        public ScenePoint At;
        public SceneBox? Clip;
        public State Copy() => (State)MemberwiseClone();
    }

    private sealed class Player(Metafile picture)
    {
        private State _s = new();
        private readonly Stack<State> _saved = new();
        private readonly Dictionary<int, object?> _objects = new();
        private List<(List<ScenePoint> Points, bool Closed)>? _path;
        private bool _pathOpen;
        /// <summary>From the pixels of the device the metafile was made on to the square of 1 by 1.</summary>
        private double _left, _top, _width = 1, _height = 1;
        private double _unitsX = 1, _unitsY = 1;
        private (SceneBox At, int[,] Pixels)? _mask;

        // --------------------------------------------------- coordinates

        private Matrix Page()
        {
            double sx = 1, sy = 1;
            switch (_s.Mode)
            {
                case 7 or 8:
                    sx = _s.ViewSize.X / _s.WindowSize.X;
                    sy = _s.ViewSize.Y / _s.WindowSize.Y;
                    if (_s.Mode == 7) (sx, sy) = (Math.CopySign(Math.Min(Math.Abs(sx), Math.Abs(sy)), sx), Math.CopySign(Math.Min(Math.Abs(sx), Math.Abs(sy)), sy));
                    break;
                case 2 or 3 or 4 or 5 or 6: // tenths and hundredths of a millimetre, hundredths and thousandths of an inch, twentieths of a point
                    double mm = _s.Mode switch { 2 => 0.1, 3 => 0.01, 4 => 0.254, 5 => 0.0254, _ => 25.4 / 1440 };
                    (sx, sy) = (mm * _unitsX, -mm * _unitsY);
                    break;
            }
            return new Matrix(sx, 0, 0, sy, _s.ViewAt.X - _s.WindowAt.X * sx, _s.ViewAt.Y - _s.WindowAt.Y * sy);
        }

        private Matrix All => _s.World.Then(Page()).Then(new Matrix(1 / _width, 0, 0, 1 / _height, -_left / _width, -_top / _height));

        private ScenePoint To(double x, double y) => All.Of(x, y);

        private List<ScenePoint> Points(byte[] d, int at, int count, bool small)
        {
            if (count < 0 || at + (long)count * (small ? 4 : 8) > d.Length) throw new ArgumentException("Points beyond the end of the metafile.");
            Matrix all = All;
            var points = new List<ScenePoint>(count);
            for (int i = 0; i < count; i++)
                points.Add(small ? all.Of(I16(d, at + 4 * i), I16(d, at + 4 * i + 2)) : all.Of(I32(d, at + 8 * i), I32(d, at + 8 * i + 4)));
            return points;
        }

        // --------------------------------------------------- drawing

        private void Add(SceneItem item) => picture._items.Add(_s.Clip is { } clip ? item with { Within = clip } : item);

        private void Draw(IEnumerable<(List<ScenePoint> Points, bool Closed)> figures, bool fill, bool stroke)
        {
            var parts = figures.Where(f => f.Points.Count > 1).Select(f => new SceneFigure(f.Points, f.Closed)).ToArray();
            if (parts.Length == 0 || _s.NoDrawing) return;
            string? ink = stroke ? _s.Pen.Color : null, paint = fill ? _s.Brush.Color : null;
            if (ink == null && paint == null) return;
            double width = _s.Pen.Width * _s.World.Then(Page()).Size / Math.Sqrt(_width * _height);
            Add(new SceneFigures(parts, ink, width, paint, !_s.Winding, _s.Pen.Dash));
        }

        private void Shape(List<ScenePoint> points, bool closed, bool fill)
        {
            if (_path != null && _pathOpen) _path.Add((points, closed));
            else Draw(new[] { (points, closed) }, fill, true);
        }

        private void LineTo(IReadOnlyList<ScenePoint> to)
        {
            if (to.Count == 0) return;
            if (_path != null && _pathOpen)
            {
                if (_path.Count == 0 || _path[^1].Closed || _path[^1].Points[^1] != _s.At) _path.Add((new List<ScenePoint> { _s.At }, false));
                _path[^1].Points.AddRange(to);
            }
            else
            {
                // Lines drawn one after another with the same pen are one line.
                if (picture._items.Count > 0 && picture._items[^1] is SceneFigures { Fill: null, Figures: [{ Closed: false, Points: List<ScenePoint> before }] } last && before[^1] == _s.At && last.Stroke == _s.Pen.Color && last.Dash == _s.Pen.Dash && last.Within == _s.Clip) before.AddRange(to);
                else
                {
                    var points = new List<ScenePoint> { _s.At };
                    points.AddRange(to);
                    Draw(new[] { (points, false) }, false, true);
                }
            }
            _s.At = to[^1];
        }

        private static List<ScenePoint> Curve(IReadOnlyList<ScenePoint> p)
        {
            var points = new List<ScenePoint> { p[0] };
            for (int i = 0; i + 3 < p.Count; i += 3)
                for (int k = 1; k <= 12; k++)
                {
                    double t = k / 12.0, u = 1 - t, a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, e = t * t * t;
                    points.Add(new(a * p[i].X + b * p[i + 1].X + c * p[i + 2].X + e * p[i + 3].X, a * p[i].Y + b * p[i + 1].Y + c * p[i + 2].Y + e * p[i + 3].Y));
                }
            return points;
        }

        private void Box(double l, double t, double r, double b) => Shape(new() { To(l, t), To(r, t), To(r, b), To(l, b) }, true, true);

        private void Ellipse(double l, double t, double r, double b) => Shape(Arc(l, t, r, b, 0, 2 * Math.PI, 48), true, true);

        private List<ScenePoint> Arc(double l, double t, double r, double b, double from, double sweep, int steps)
        {
            var points = new List<ScenePoint>(steps + 1);
            for (int i = 0; i <= steps; i++)
            {
                double at = from + sweep * i / steps;
                points.Add(To((l + r) / 2 + (r - l) / 2 * Math.Cos(at), (t + b) / 2 - (b - t) / 2 * Math.Sin(at)));
            }
            return points;
        }

        /// <summary>Kind 0 an arc, 1 a chord, 2 a slice of a pie.</summary>
        private void Arc(double l, double t, double r, double b, double x1, double y1, double x2, double y2, int kind)
        {
            double cx = (l + r) / 2, cy = (t + b) / 2, rx = Math.Max(1e-9, Math.Abs(r - l) / 2), ry = Math.Max(1e-9, Math.Abs(b - t) / 2);
            double from = Math.Atan2(-(y1 - cy) / ry, (x1 - cx) / rx), to = Math.Atan2(-(y2 - cy) / ry, (x2 - cx) / rx);
            double sweep = to - from;
            while (sweep <= 1e-9) sweep += 2 * Math.PI;
            var points = Arc(l, t, r, b, from, sweep, 36);
            if (kind == 2) points.Add(To(cx, cy));
            Shape(points, kind != 0, kind != 0);
        }

        private void RoundBox(double l, double t, double r, double b, double w, double h)
        {
            (w, h) = (Math.Min(Math.Abs(w), Math.Abs(r - l)), Math.Min(Math.Abs(h), Math.Abs(b - t)));
            var points = new List<ScenePoint>();
            points.AddRange(Arc(r - w, t, r, t + h, 0, Math.PI / 2, 8));
            points.AddRange(Arc(l, t, l + w, t + h, Math.PI / 2, Math.PI / 2, 8));
            points.AddRange(Arc(l, b - h, l + w, b, Math.PI, Math.PI / 2, 8));
            points.AddRange(Arc(r - w, b - h, r, b, 1.5 * Math.PI, Math.PI / 2, 8));
            Shape(points, true, true);
        }

        private void Text(double x, double y, string text, int[]? advances, SceneBox? box, bool opaque)
        {
            Font font = _s.Font;
            Matrix page = _s.World.Then(Page());
            double scale = page.Size / _height;
            double cell = Math.Abs(font.Height) * scale, size = font.Height < 0 ? cell : cell / 1.15;
            if (box is { } filled && opaque) Fill(filled, _s.BackColor);
            if (text.Trim().Length == 0) return;
            double length = advances == null || advances.Length < text.Length ? 0 : advances.Take(text.Length).Sum() * Math.Abs(_s.World.A == 0 ? _s.World.B * Page().D : _s.World.A * Page().A);
            ScenePoint at = (_s.Align & 1) != 0 ? _s.At : To(x, y);
            double turn = font.Escapement / 10 * Math.PI / 180;
            // The reference point is on top of the text, at its foot (8) or on its base line (24).
            double down = (_s.Align & 24) switch { 24 => 0, 8 => -0.212 * size, _ => 0.905 * size };
            var place = new ScenePoint(at.X + Math.Sin(turn) * down * _height / _width, at.Y + Math.Cos(turn) * down);
            SceneAnchor anchor = (_s.Align & 6) switch { 6 => SceneAnchor.Middle, 2 => SceneAnchor.End, _ => SceneAnchor.Start };
            bool symbol = font.Face.Equals("Symbol", StringComparison.OrdinalIgnoreCase);
            if (symbol) text = PlotMarkup.FromSymbolFont(text);
            else if (font.Face.Equals("MT Extra", StringComparison.OrdinalIgnoreCase)) text = text.Replace('\uF026', '\u02D9').Replace('&', '\u02D9'); // the dot of a flow rate
            Add(new SceneText(place.X, place.Y, new[] { new TextRun(text, 0, font.Bold, font.Italic, font.Underlined) }, size, anchor, font.Escapement / 10, _s.TextColor) { Font = font.Face.Length == 0 || symbol ? null : font.Face, Length = length / _width });
            if ((_s.Align & 1) != 0 && length > 0) _s.At = new(_s.At.X + length / _width * Math.Cos(turn), _s.At.Y - length / _height * Math.Sin(turn));
        }

        private void Fill(SceneBox box, string? color)
        {
            if (color == null) return;
            var points = new List<ScenePoint> { To(box.Left, box.Top), To(box.Right, box.Top), To(box.Right, box.Bottom), To(box.Left, box.Bottom) };
            Add(new SceneFigures(new[] { new SceneFigure(points, true) }, null, 1, color));
        }

        /// <summary>Copies pixels. AND with a mask and then OR with a picture is how Windows draws a picture with holes.</summary>
        private void Image(double x, double y, double w, double h, uint operation, int[,]? pixels)
        {
            if (pixels == null)
            {
                string? color = operation switch { 0xF00021 or 0x5A0049 => _s.Brush.Color, 0x42 => "#000000", 0xFF0062 => "#FFFFFF", _ => null };
                Fill(new SceneBox(x, y, x + w, y + h), color);
                return;
            }
            ScenePoint a = To(x, y), b = To(x + w, y + h);
            var place = new SceneBox(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            if (operation == 0x8800C6) { _mask = (place, pixels); return; }
            if (operation == 0xAA0029) return;
            if (operation == 0xEE0086 && _mask is { } mask && mask.At == place)
            {
                int mw = mask.Pixels.GetLength(0), mh = mask.Pixels.GetLength(1), pw = pixels.GetLength(0), ph = pixels.GetLength(1);
                for (int i = 0; i < pw; i++) for (int j = 0; j < ph; j++) if (mask.Pixels[i * mw / pw, j * mh / ph] == 0xFFFFFF && pixels[i, j] == 0) pixels[i, j] = -1;
                _mask = null;
            }
            if (b.X < a.X || b.Y < a.Y) pixels = SceneTransform.Mirror(pixels, b.X < a.X, b.Y < a.Y);
            Add(new SceneImage(place.Left, place.Top, place.Right - place.Left, place.Bottom - place.Top, pixels));
        }

        /// <summary>The pixels of a bitmap without file header; null when its kind is not known.</summary>
        private static int[,]? Bitmap(byte[] d, int header, int bits, int fromX, int fromY, int takeX, int takeY)
        {
            int headerSize = I32(d, header);
            bool core = headerSize == 12;
            int w = core ? U16(d, header + 4) : I32(d, header + 4), h = core ? U16(d, header + 6) : I32(d, header + 8);
            int depth = U16(d, header + (core ? 10 : 14)), packing = core ? 0 : I32(d, header + 16);
            bool downward = h < 0;
            h = Math.Abs(h);
            if (w <= 0 || h <= 0 || (long)w * h > 50_000_000 || packing is not (0 or 3)) return null;
            int palette = header + headerSize, entry = core ? 3 : 4;
            uint red = 0x7C00, green = 0x3E0, blue = 0x1F;
            if (packing == 3) (red, green, blue) = (U32(d, header + 40), U32(d, header + 44), U32(d, header + 48));
            else if (depth == 32) (red, green, blue) = (0xFF0000, 0xFF00, 0xFF);
            static int Part(uint value, uint mask) => mask == 0 ? 0 : (int)((value & mask) * 255UL / mask);
            int stride = (w * depth + 31) / 32 * 4;
            (takeX, takeY) = (Math.Clamp(Math.Abs(takeX), 1, w), Math.Clamp(Math.Abs(takeY), 1, h));
            (fromX, fromY) = (Math.Clamp(fromX, 0, w - takeX), Math.Clamp(fromY, 0, h - takeY));
            var pixels = new int[takeX, takeY];
            for (int j = 0; j < takeY; j++)
            {
                int y = fromY + j, line = bits + (downward ? y : h - 1 - y) * stride;
                for (int i = 0; i < takeX; i++)
                {
                    int x = fromX + i;
                    int Entry(int index) { int at = palette + index * entry; return d[at + 2] << 16 | d[at + 1] << 8 | d[at]; }
                    pixels[i, j] = depth switch
                    {
                        1 => Entry(d[line + x / 8] >> (7 - x % 8) & 1),
                        4 => Entry(d[line + x / 2] >> (x % 2 == 0 ? 4 : 0) & 15),
                        8 => Entry(d[line + x]),
                        16 => U16(d, line + 2 * x) is var v ? Part((uint)v, red) << 16 | Part((uint)v, green) << 8 | Part((uint)v, blue) : 0,
                        24 => d[line + 3 * x + 2] << 16 | d[line + 3 * x + 1] << 8 | d[line + 3 * x],
                        32 => U32(d, line + 4 * x) is var u ? Part(u, red) << 16 | Part(u, green) << 8 | Part(u, blue) : 0,
                        _ => throw new ArgumentException($"A bitmap of {depth} bits.")
                    };
                }
            }
            return pixels;
        }

        /// <summary>One colour for a brush that is a small pattern.</summary>
        private static string AverageOf(int[,] pixels)
        {
            long r = 0, g = 0, b = 0;
            foreach (int p in pixels) (r, g, b) = (r + (p >> 16 & 255), g + (p >> 8 & 255), b + (p & 255));
            int n = pixels.Length;
            return $"#{r / n:X2}{g / n:X2}{b / n:X2}";
        }

        private void ClipTo(SceneBox? box, bool intersect)
        {
            if (box is { } b && intersect && _s.Clip is { } c)
                box = new SceneBox(Math.Max(b.Left, c.Left), Math.Max(b.Top, c.Top), Math.Max(Math.Max(b.Left, c.Left), Math.Min(b.Right, c.Right)), Math.Max(Math.Max(b.Top, c.Top), Math.Min(b.Bottom, c.Bottom)));
            _s.Clip = box;
        }

        private SceneBox DeviceBox(double l, double t, double r, double b) => new((l - _left) / _width, (t - _top) / _height, (r - _left) / _width, (b - _top) / _height);

        private static string DashOf(int style) => (style & 15) switch { 1 => "dashed", 2 => "dotted", 3 or 4 => "dashdot", _ => "solid" };

        private void Select(object? thing)
        {
            switch (thing)
            {
                case Pen pen: _s.Pen = pen; break;
                case Brush brush: _s.Brush = brush; break;
                case Font font: _s.Font = font; break;
            }
        }

        private void Restore(int how)
        {
            int count = how < 0 ? -how : _saved.Count - how + 1;
            while (count-- > 0 && _saved.TryPop(out State? state)) _s = state;
        }

        // --------------------------------------------------- enhanced metafiles

        public void PlayEnhanced(byte[] d)
        {
            // The frame is in hundredths of a millimetre, the drawing in pixels of a device of a known size in both.
            double perMmX = I32(d, 72) / Math.Max(1.0, I32(d, 80)), perMmY = I32(d, 76) / Math.Max(1.0, I32(d, 84));
            (_unitsX, _unitsY) = (perMmX, perMmY);
            (_left, _top) = (I32(d, 24) / 100.0 * perMmX, I32(d, 28) / 100.0 * perMmY);
            (_width, _height) = ((I32(d, 32) - I32(d, 24)) / 100.0 * perMmX, (I32(d, 36) - I32(d, 28)) / 100.0 * perMmY);
            if (!(_width > 0) || !(_height > 0)) (_left, _top, _width, _height) = (I32(d, 8), I32(d, 12), Math.Max(1, I32(d, 16) - I32(d, 8)), Math.Max(1, I32(d, 20) - I32(d, 12)));
            (picture.Width, picture.Height) = ((I32(d, 32) - I32(d, 24)) / 2540.0 * 96, (I32(d, 36) - I32(d, 28)) / 2540.0 * 96);
            for (int at = 0; at + 8 <= d.Length;)
            {
                int type = I32(d, at), size = I32(d, at + 4);
                if (size < 8 || at + size > d.Length || type == 14) break;
                try { Enhanced(type, d.AsSpan(at, size).ToArray()); }
                catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { } // one damaged record
                at += size;
            }
        }

        private void Enhanced(int type, byte[] r)
        {
            int A(int i) => I32(r, 8 + 4 * i);
            switch (type)
            {
                case 2 or 85: Shape(Curve(Points(r, 28, A(4), type == 85)), false, false); break;
                case 3 or 86: Shape(Points(r, 28, A(4), type == 86), true, true); break;
                case 4 or 87: Shape(Points(r, 28, A(4), type == 87), false, false); break;
                case 5 or 88: LineTo(Curve(Points(r, 28, A(4), type == 88).Prepend(_s.At).ToList()).Skip(1).ToList()); break;
                case 6 or 89: LineTo(Points(r, 28, A(4), type == 89)); break;
                case 7 or 8 or 90 or 91:
                    bool small = type >= 90, closed = type is 8 or 91;
                    int parts = A(4), at = 32 + 4 * parts;
                    var figures = new List<(List<ScenePoint>, bool)>();
                    for (int i = 0; i < parts; i++)
                    {
                        int n = I32(r, 32 + 4 * i);
                        figures.Add((Points(r, at, n, small), closed));
                        at += n * (small ? 4 : 8);
                    }
                    if (_path != null && _pathOpen) _path.AddRange(figures); else Draw(figures, closed, true);
                    break;
                case 9: if (A(0) != 0 && A(1) != 0) _s.WindowSize = (A(0), A(1)); break;
                case 10: _s.WindowAt = (A(0), A(1)); break;
                case 11: if (A(0) != 0 && A(1) != 0) _s.ViewSize = (A(0), A(1)); break;
                case 12: _s.ViewAt = (A(0), A(1)); break;
                case 17: _s.Mode = A(0); break;
                case 18: _s.Opaque = A(0) == 2; break;
                case 19: _s.Winding = A(0) == 2; break;
                case 20: _s.NoDrawing = A(0) == 11; break;
                case 22: _s.Align = A(0); break;
                case 24: _s.TextColor = Color(U32(r, 8)); break;
                case 25: _s.BackColor = Color(U32(r, 8)); break;
                case 27: _s.At = To(A(0), A(1)); break;
                case 30:
                    ScenePoint p = To(A(0), A(1)), q = To(A(2), A(3));
                    ClipTo(new SceneBox(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Max(p.X, q.X), Math.Max(p.Y, q.Y)), true);
                    break;
                case 33: _saved.Push(_s.Copy()); break;
                case 34: Restore(A(0)); break;
                case 35: _s.World = World(r); break;
                case 36:
                    _s.World = I32(r, 32) switch { 1 => Matrix.One, 2 => World(r).Then(_s.World), 3 => _s.World.Then(World(r)), _ => World(r) };
                    break;
                case 37: Select(U32(r, 8) >= 0x80000000 ? Stock((int)(U32(r, 8) & 0xFF)) : _objects.GetValueOrDefault(A(0))); break;
                case 38: _objects[A(0)] = new Pen((A(1) & 15) == 5 ? null : Color(U32(r, 24)), A(2), DashOf(A(1))); break;
                case 39: _objects[A(0)] = new Brush(A(1) == 1 ? null : Color(U32(r, 16))); break;
                case 40: _objects.Remove(A(0)); break;
                case 42: Ellipse(A(0), A(1), A(2), A(3)); break;
                case 43: Box(A(0), A(1), A(2), A(3)); break;
                case 44: RoundBox(A(0), A(1), A(2), A(3), A(4), A(5)); break;
                case 45 or 46 or 47: Arc(A(0), A(1), A(2), A(3), A(4), A(5), A(6), A(7), type - 45); break;
                case 54: LineTo(new[] { To(A(0), A(1)) }); break;
                case 59: (_path, _pathOpen) = (new(), true); break;
                case 60: _pathOpen = false; break;
                case 61: if (_path is { Count: > 0 } open) open[^1] = (open[^1].Points, true); break;
                case 62 or 63 or 64:
                    if (_path != null) Draw(type == 64 ? _path : _path.Select(f => (f.Points, type == 62 || f.Closed)), type != 64, type != 62);
                    _path = null;
                    break;
                case 67:
                    if (_path is { Count: > 0 } outline) ClipTo(SceneTransform.Around(outline.SelectMany(f => f.Points).ToList()), A(0) == 1);
                    _path = null;
                    break;
                case 75:
                    if (A(0) < 32) ClipTo(null, false);
                    else ClipTo(DeviceBox(I32(r, 32), I32(r, 36), I32(r, 40), I32(r, 44)), A(1) == 1);
                    break;
                case 76 or 77:
                    int header = I32(r, 84), bits = I32(r, 92), takeX = type == 77 ? I32(r, 100) : A(6), takeY = type == 77 ? I32(r, 104) : A(7);
                    Image(A(4), A(5), A(6), A(7), U32(r, 40), header == 0 ? null : Bitmap(r, header, bits, I32(r, 44), I32(r, 48), takeX, takeY));
                    break;
                case 81:
                    int height = Math.Abs(I32(r, I32(r, 48) + 8)); // its y counts from the foot of the bitmap
                    if (Bitmap(r, I32(r, 48), I32(r, 56), A(6), height - A(7) - A(9), A(8), A(9)) is { } copied) Image(A(4), A(5), I32(r, 72), I32(r, 76), U32(r, 68), copied);
                    break;
                case 82:
                    string face = Encoding.Unicode.GetString(r, 12 + 28, 64);
                    _objects[A(0)] = new Font(I32(r, 12), I32(r, 20), I32(r, 28) >= 600, r[32] != 0, r[33] != 0, face.Split('\0')[0]);
                    break;
                case 83 or 84:
                    int count = I32(r, 44), text = I32(r, 48), options = I32(r, 52), steps = I32(r, 72);
                    if ((options & 0x10) != 0) break; // numbers of glyphs instead of letters
                    string words = type == 84 ? Encoding.Unicode.GetString(r, text, 2 * count) : EesText(r, text, count);
                    int[]? advances = steps > 0 && steps + 4L * count <= r.Length ? Enumerable.Range(0, count).Select(i => I32(r, steps + 4 * i)).ToArray() : null;
                    Text(I32(r, 36), I32(r, 40), words, advances, (options & 2) != 0 ? new SceneBox(I32(r, 56), I32(r, 60), I32(r, 64), I32(r, 68)) : null, true);
                    break;
                case 94:
                    if (Bitmap(r, I32(r, 16), I32(r, 24), 0, 0, 64, 64) is { } pattern) _objects[A(0)] = new Brush(AverageOf(pattern));
                    break;
                case 95: _objects[A(0)] = new Pen((I32(r, 28) & 15) == 5 ? null : Color(U32(r, 40)), I32(r, 32), DashOf(I32(r, 28))); break;
            }
        }

        private static string EesText(byte[] d, int at, int count) => string.Concat(d.Skip(at).Take(count).Select(b => (char)b));

        private static Matrix World(byte[] r) => new(F32(r, 8), F32(r, 12), F32(r, 16), F32(r, 20), F32(r, 24), F32(r, 28));

        private static object? Stock(int number) => number switch
        {
            0 => new Brush("#FFFFFF"), 1 => new Brush("#C0C0C0"), 2 => new Brush("#808080"), 3 => new Brush("#404040"), 4 => new Brush("#000000"), 5 => new Brush(null),
            6 => new Pen("#FFFFFF", 0, "solid"), 7 => new Pen("#000000", 0, "solid"), 8 => new Pen(null, 0, "solid"),
            >= 10 and <= 17 => new Font(-13, 0, false, false, false, ""), _ => null
        };

        // --------------------------------------------------- metafiles of 16-bit Windows

        public void PlayOld(byte[] d)
        {
            double inch = Math.Max(1, U16(d, 14));
            (_left, _top, _width, _height) = (I16(d, 6), I16(d, 8), I16(d, 10) - I16(d, 6), I16(d, 12) - I16(d, 8));
            (picture.Width, picture.Height) = (Math.Abs(_width) / inch * 96, Math.Abs(_height) / inch * 96);
            // The window of the drawing is the whole picture, whatever units it uses.
            (_s.Mode, _s.WindowAt, _s.WindowSize) = (8, (_left, _top), (_width, _height));
            (_left, _top, _width, _height) = (0, 0, 1, 1);
            for (int at = 22 + 2 * U16(d, 24); at + 6 <= d.Length;)
            {
                long size = 2L * U32(d, at);
                int function = U16(d, at + 4);
                if (size < 6 || at + size > d.Length || function == 0) break;
                try { Old(function, d.AsSpan(at, (int)size).ToArray()); }
                catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { }
                at += (int)size;
            }
        }

        private void Remember(object? thing)
        {
            int free = 0;
            while (_objects.ContainsKey(free)) free++;
            _objects[free] = thing;
        }

        private void Old(int function, byte[] r)
        {
            // The parameters stand in the reverse order.
            int P(int i) => I16(r, 6 + 2 * i);
            switch (function)
            {
                case 0x020B: _s.WindowAt = (P(1), P(0)); break;
                case 0x020C: if (P(0) != 0 && P(1) != 0) _s.WindowSize = (P(1), P(0)); break;
                case 0x0102: _s.Opaque = P(0) == 2; break;
                case 0x0106: _s.Winding = P(0) == 2; break;
                case 0x0104: _s.NoDrawing = P(0) == 11; break;
                case 0x012E: _s.Align = P(0); break;
                case 0x0209: _s.TextColor = Color(U32(r, 6)); break;
                case 0x0201: _s.BackColor = Color(U32(r, 6)); break;
                case 0x001E: _saved.Push(_s.Copy()); break;
                case 0x0127: Restore(P(0)); break;
                case 0x012D: Select(_objects.GetValueOrDefault(P(0))); break;
                case 0x01F0: _objects.Remove(P(0)); break;
                case 0x02FA: Remember(new Pen((P(0) & 15) == 5 ? null : Color(U32(r, 12)), P(1), DashOf(P(0)))); break;
                case 0x02FC: Remember(new Brush(P(0) == 1 ? null : Color(U32(r, 8)))); break;
                case 0x02FB: Remember(new Font(P(0), P(2), P(4) >= 600, r[16] != 0, r[17] != 0, EesText(r, 24, Math.Min(32, r.Length - 24)).Split('\0')[0])); break;
                case 0x00F7 or 0x06FF: Remember(null); break;
                case 0x0142: Remember(Bitmap(r, 10, 10 + I32(r, 10) + 4 * Colors(r, 10), 0, 0, 64, 64) is { } pattern ? new Brush(AverageOf(pattern)) : null); break;
                case 0x0214: _s.At = To(P(1), P(0)); break;
                case 0x0213: LineTo(new[] { To(P(1), P(0)) }); break;
                case 0x0324: Shape(Points(r, 8, P(0), true), true, true); break;
                case 0x0325: Shape(Points(r, 8, P(0), true), false, false); break;
                case 0x0538:
                    int parts = P(0), at = 8 + 2 * parts;
                    var figures = new List<(List<ScenePoint>, bool)>();
                    for (int i = 0; i < parts; at += 4 * U16(r, 8 + 2 * i++)) figures.Add((Points(r, at, U16(r, 8 + 2 * i), true), true));
                    Draw(figures, true, true);
                    break;
                case 0x041B: Box(P(3), P(2), P(1), P(0)); break;
                case 0x0418: Ellipse(P(3), P(2), P(1), P(0)); break;
                case 0x061C: RoundBox(P(5), P(4), P(3), P(2), P(1), P(0)); break;
                case 0x0817 or 0x0830 or 0x081A: Arc(P(7), P(6), P(5), P(4), P(3), P(2), P(1), P(0), function switch { 0x0817 => 0, 0x0830 => 1, _ => 2 }); break;
                case 0x0521: Text(P(P(0) is var n ? 2 + (n + 1) / 2 : 0), P(1 + (P(0) + 1) / 2), EesText(r, 8, P(0)), null, null, false); break;
                case 0x0A32:
                    int count = P(2), options = P(3), text = 14 + (options != 0 ? 8 : 0), steps = text + (count + 1) / 2 * 2;
                    int[]? advances = steps + 2 * count <= r.Length ? Enumerable.Range(0, count).Select(i => I16(r, steps + 2 * i)).ToArray() : null;
                    Text(P(1), P(0), EesText(r, text, count), advances, (options & 2) != 0 ? new SceneBox(P(4), P(5), P(6), P(7)) : null, true);
                    break;
                case 0x061D: Image(P(5), P(4), P(3), P(2), U32(r, 6), null); break;
                case 0x0F43 or 0x0B41 or 0x0940:
                    int shift = function == 0x0F43 ? 1 : 0, header = function switch { 0x0F43 => 28, 0x0B41 => 26, _ => 22 };
                    if (function == 0x0940) // without a size of its own in the source
                    {
                        if (Bitmap(r, header, header + I32(r, header) + 4 * Colors(r, header), P(3), P(2), P(5), P(4)) is { } plain) Image(P(7), P(6), P(5), P(4), U32(r, 6), plain);
                        break;
                    }
                    if (Bitmap(r, header, header + I32(r, header) + 4 * Colors(r, header), P(5 + shift), P(4 + shift), P(3 + shift), P(2 + shift)) is { } pixels)
                        Image(P(9 + shift), P(8 + shift), P(7 + shift), P(6 + shift), U32(r, 6), pixels);
                    break;
                case 0x0416: ClipTo(SceneTransform.Around(new[] { To(P(3), P(2)), To(P(1), P(0)) }), true); break;
            }
        }

        private static int Colors(byte[] d, int header)
        {
            int depth = U16(d, header + 14), used = I32(d, header + 32);
            return used > 0 ? used : depth <= 8 ? 1 << depth : 0;
        }
    }
}
