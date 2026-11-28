using System.Drawing.Drawing2D;
using static Glow.Native;

namespace Glow;

/// <summary>
/// One click-through layer over exactly one monitor that draws the soft purple glows. It never takes
/// focus and mouse clicks go straight through it to the window underneath.
/// </summary>
internal sealed class Overlay : LayeredWindow
{
    public Rectangle Bounds { get; }
    public string Device { get; }
    readonly float _scale;
    readonly System.Windows.Forms.Timer _fade = new() { Interval = 15 };
    DateTime _fadeStart;
    string _drawn = "";

    static readonly Color Accent = Color.FromArgb(0x87, 0x55, 0xE6);
    static readonly Color Bright = Color.FromArgb(0xB8, 0x96, 0xFF);

    public Overlay(Screen screen)
    {
        Bounds = screen.Bounds;
        Device = screen.DeviceName;
        _scale = ScaleAt(new Point(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2));
        Create(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
        _fade.Tick += (_, _) =>
        {
            double t = Math.Min(1, (DateTime.Now - _fadeStart).TotalMilliseconds / 160);
            Fade((byte)(255 * (1 - Math.Pow(1 - t, 3))));
            if (t >= 1) _fade.Stop();
        };
    }

    /// <summary>Draw these matches (screen coordinates); <paramref name="current"/> is the brighter one, or -1.</summary>
    public void Render(IReadOnlyList<RectangleF> boxes, int current)
    {
        // Skip the redraw when nothing changed: a full-monitor frame is a few MB.
        string key = current + ":" + string.Join(";", boxes.Select(b => $"{b.X:0},{b.Y:0},{b.Width:0},{b.Height:0}"));
        if (key == _drawn && Visible) return;
        _drawn = key;

        using (var g = Begin(Bounds.Width, Bounds.Height))
        {
            for (int i = 0; i < boxes.Count; i++)
                if (i != current) Draw(g, boxes[i], false);
            if (current >= 0 && current < boxes.Count) Draw(g, boxes[current], true);
        }
        bool first = !Visible;
        Present(Bounds.Location, first ? (byte)0 : Alpha);
        if (first)
        {
            ShowNoActivate();
            _fadeStart = DateTime.Now;
            _fade.Start();
        }
    }

    void Draw(Graphics g, RectangleF screenBox, bool current)
    {
        float s = _scale;
        var r = new RectangleF(screenBox.X - Bounds.X, screenBox.Y - Bounds.Y, screenBox.Width, screenBox.Height);
        r.Inflate(3 * s, 2 * s);
        float radius = Math.Min(6 * s, r.Height / 2);

        // The soft glow: rings that fade out as they grow.
        int rings = current ? 9 : 6;
        for (int i = rings; i >= 1; i--)
        {
            var o = r;
            float grow = i * (current ? 2.0f : 1.6f) * s;
            o.Inflate(grow, grow);
            int a = (int)((current ? 34 : 20) * Math.Pow(1 - (i - 1) / (double)rings, 1.6));
            using var b = new SolidBrush(Color.FromArgb(a, Accent));
            using var p = Rounded(o, radius + grow);
            g.FillPath(b, p);
        }
        using (var path = Rounded(r, radius))
        {
            using var fill = new SolidBrush(Color.FromArgb(current ? 92 : 58, current ? Bright : Accent));
            g.FillPath(fill, path);
            using var pen = new Pen(current ? Color.FromArgb(255, Bright) : Color.FromArgb(210, Accent), (current ? 2.2f : 1.5f) * s);
            g.DrawPath(pen, path);
        }
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public override void Hide()
    {
        _fade.Stop();
        base.Hide();
        _drawn = "";
        ReleaseCanvas();
    }
}
