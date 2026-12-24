using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ConfigPad;

/// <summary>The controller drawing. Each control shows what the game gets from it, and lights up
/// while pressed. Clicking a control selects it.</summary>
public sealed class PadView : FrameworkElement
{
    const double W = 620, H = 440;

    static Brush Hex(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
    static Pen Line(string c, double t) { var p = new Pen(Hex(c), t); p.Freeze(); return p; }

    static readonly Brush Shell = Hex("#2B8C8B"), Dark = Hex("#12393C"), Well = Hex("#1D6A6B"), Label = Hex("#EAF4F1"),
        Changed = Hex("#FFC02E"), Ink = Hex("#0E2A2C"), Lit = Brushes.White, Faint = Hex("#8FBFBB");
    static readonly Pen Edge = Line("#1A5F61", 2.5), Trace = Line("#48A5A1", 2), OffRing = Line("#8FBFBB", 1.5), Pick = Line("#0E2A2C", 3);
    static readonly Geometry Body = Geometry.Parse(
        "M310,112 L236,112 C214,112 210,98 188,96 C148,92 108,108 90,142 C58,207 28,312 32,382 C35,427 70,445 100,425 C136,400 152,350 194,340 L426,340 C468,350 484,400 520,425 C550,445 585,427 588,382 C592,312 562,207 530,142 C512,108 472,92 432,96 C410,98 406,112 384,112 Z");
    // Circuit board seen through the tinted shell.
    static readonly Geometry Board = Geometry.Parse(
        "M96,190 L74,240 L74,330 M108,250 L90,290 L90,372 M524,190 L546,240 L546,330 M512,250 L530,290 L530,372 M262,322 L262,300 L282,280 L338,280 L358,300 L358,322 M276,326 L276,308 L288,296 L332,296 L344,308 L344,326 M205,128 L225,148 L225,170 M415,128 L395,148 L395,170");
    static readonly Typeface Face = new(new FontFamily("Bahnschrift, Segoe UI Symbol"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    Profile _profile = new();
    PadState _state = new();
    bool _ps;
    Part _selected = new(Ctl.A);
    readonly List<(Part Part, Geometry Shape)> _hits = [];

    public event Action<Part>? Picked;

    public void Show(Profile p, bool ps, Part selected) { _profile = p; _ps = ps; _selected = selected; InvalidateVisual(); }

    public void Live(PadState s)
    {
        if (s.Same(_state)) return;
        _state = s;
        InvalidateVisual();
    }

    Matrix Fit()
    {
        double k = Math.Min(ActualWidth / W, ActualHeight / H);
        return new Matrix(k, 0, 0, k, (ActualWidth - W * k) / 2, (ActualHeight - H * k) / 2);
    }

    protected override Size MeasureOverride(Size s) =>
        new(double.IsInfinity(s.Width) ? W : s.Width, double.IsInfinity(s.Height) ? H : s.Height);

    protected override void OnRender(DrawingContext dc)
    {
        // A transparent fill keeps mouse moves coming when the pointer leaves the shell.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        dc.PushTransform(new MatrixTransform(Fit()));
        _hits.Clear();

        Block(dc, Ctl.LT, new Rect(118, 6, 84, 42), 14);
        Block(dc, Ctl.RT, new Rect(418, 6, 84, 42), 14);
        Block(dc, Ctl.LB, new Rect(104, 56, 122, 34), 12);
        Block(dc, Ctl.RB, new Rect(394, 56, 122, 34), 12);

        dc.DrawGeometry(Shell, Edge, Body);
        dc.DrawGeometry(null, Trace, Board);

        Point upper = new(158, 188), lower = new(234, 272);
        DPad(dc, _ps ? upper : lower);
        Stick(dc, Part.LeftStick, Ctl.L3, _ps ? lower : upper, _state.LX, _state.LY);
        Stick(dc, Part.RightStick, Ctl.R3, new Point(386, 272), _state.RX, _state.RY);

        Round(dc, Ctl.Y, new(462, 151), 19);
        Round(dc, Ctl.A, new(462, 225), 19);
        Round(dc, Ctl.X, new(425, 188), 19);
        Round(dc, Ctl.B, new(499, 188), 19);
        Round(dc, Ctl.Guide, new(310, 146), 19);
        Block(dc, Ctl.Back, new Rect(238, 182, 56, 24), 12);
        Block(dc, Ctl.Start, new Rect(326, 182, 56, 24), 12);
        dc.Pop();
    }

    void Round(DrawingContext dc, Ctl c, Point at, double r) => Button(dc, c, new EllipseGeometry(at, r, r), at, r * 1.7);

    void Block(DrawingContext dc, Ctl c, Rect r, double radius) =>
        Button(dc, c, new RectangleGeometry(r, radius, radius), new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width - 8);

    void Button(DrawingContext dc, Ctl c, Geometry shape, Point at, double room)
    {
        var part = new Part(c);
        var (fill, text, pen) = Look(part);
        dc.DrawGeometry(fill, _selected == part ? Pick : pen, shape);
        Text(dc, part.IsOff(_profile) ? "Off" : Names.Short(_profile[c], _ps), at, 17, room, text);
        _hits.Add((part, shape));
    }

    (Brush Fill, Brush Text, Pen? Pen) Look(Part p)
    {
        if (p.IsPressed(_state)) return (Lit, Ink, null);
        if (p.IsOff(_profile)) return (Well, Faint, OffRing);
        return p.IsChanged(_profile) ? (Changed, Ink, null) : (Dark, Label, null);
    }

    void DPad(DrawingContext dc, Point at)
    {
        dc.DrawEllipse(Well, null, at, 50, 50);
        foreach (var (c, dx, dy) in new[] { (Ctl.Up, 0, -1), (Ctl.Down, 0, 1), (Ctl.Left, -1, 0), (Ctl.Right, 1, 0) })
        {
            var mid = new Point(at.X + dx * 28, at.Y + dy * 28);
            Button(dc, c, new RectangleGeometry(new Rect(mid.X - 14, mid.Y - 14, 28, 28), 5, 5), mid, 25);
        }
    }

    void Stick(DrawingContext dc, Part part, Ctl click, Point at, float x, float y)
    {
        var ring = new EllipseGeometry(at, 47, 47);
        dc.DrawGeometry(Well, _selected == part ? Pick : null, ring);
        _hits.Add((part, ring));

        var cap = new Point(at.X + x * 11, at.Y - y * 11);
        var (fill, text, pen) = Look(part);
        dc.DrawEllipse(fill, pen, cap, 35, 35);
        string label = part.IsOff(_profile) ? "Off" : part.Map(_profile).To switch
        { StickTo.LeftStick => "L", StickTo.RightStick => "R", StickTo.DPad => "D-pad", _ => _ps ? "△○✕□" : "ABXY" };
        Text(dc, label, new Point(cap.X, cap.Y - 21), 12, 44, text);
        Button(dc, click, new EllipseGeometry(new Point(cap.X, cap.Y + 7), 17, 17), new Point(cap.X, cap.Y + 7), 28);
    }

    void Text(DrawingContext dc, string s, Point at, double size, double room, Brush brush)
    {
        FormattedText t;
        do t = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        while (t.Width > room && --size > 8);
        dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
    }

    Part? At(Point p)
    {
        var m = Fit();
        if (!m.HasInverse) return null;
        m.Invert();
        p = m.Transform(p);
        for (int i = _hits.Count - 1; i >= 0; i--) if (_hits[i].Shape.FillContains(p)) return _hits[i].Part;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e) => Cursor = At(e.GetPosition(this)) == null ? null : Cursors.Hand;
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { if (At(e.GetPosition(this)) is { } p) Picked?.Invoke(p); }
}
