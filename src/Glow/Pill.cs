using System.Drawing.Drawing2D;
using System.Drawing.Text;
using static Glow.Native;

namespace Glow;

/// <summary>
/// The small dark search pill at the top centre of a monitor: a glowing dot, what you typed, and the match
/// count. It is the only Glow window that takes focus (it needs the typing); it draws its own text box.
/// </summary>
internal sealed class Pill : LayeredWindow
{
    public event Action<string>? QueryChanged;
    public event Action<bool>? Step;          // true = backwards
    public event Action? Escape;
    public event Action? Deactivated;

    public string Query { get; private set; } = "";
    public string Status { get; set; } = "";
    public bool StatusFaint { get; set; } = true;
    public bool Busy { get; set; }
    public Rectangle ScreenRect { get; private set; }
    public bool Open { get; private set; }
    /// <summary>Counts for the log (never the keys themselves): key presses and characters this session.</summary>
    public int KeyDowns, Chars;
    public string FocusNote = "";

    const int W = 520, H = 52, Margin = 18;
    float _s = 1;
    Point _home;
    DateTime _openedAt;
    bool _ignoreDeactivate;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 16 };

    static readonly Color Surface = Color.FromArgb(0x17, 0x17, 0x17);
    static readonly Color BorderStrong = Color.FromArgb(0x38, 0x38, 0x38);
    static readonly Color Text = Color.FromArgb(0xEE, 0xEE, 0xEE);
    static readonly Color Muted = Color.FromArgb(0x98, 0x98, 0x98);
    static readonly Color Faint = Color.FromArgb(0x63, 0x63, 0x63);
    static readonly Color Accent = Color.FromArgb(0x87, 0x55, 0xE6);
    static readonly string UiFont = FontExists("Geist") ? "Geist" : "Segoe UI";

    public Pill()
    {
        Create(0);
        _tick.Tick += (_, _) => { Watch(); Redraw(); };
        Application.AddMessageFilter(new KeyRoute(this));
    }

    /// <summary>
    /// WinForms' message loop doesn't treat this plain window as a text box: it swallows Tab/Enter/Esc and
    /// never turns typed keys into characters. So the pill's keyboard messages skip WinForms and go
    /// through Windows' own translate + dispatch.
    /// </summary>
    sealed class KeyRoute : IMessageFilter
    {
        readonly Pill _pill;
        public KeyRoute(Pill pill) => _pill = pill;
        public bool PreFilterMessage(ref Message m)
        {
            if (m.HWnd != _pill.Handle || m.Msg is < 0x100 or > 0x109) return false;
            var msg = new MSG { hwnd = m.HWnd, message = (uint)m.Msg, wParam = m.WParam, lParam = m.LParam };
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
            return true;
        }
    }

    /// <summary>Show on this monitor (top centre of its work area) and take the keyboard.</summary>
    public void Show(Screen screen)
    {
        var wa = screen.WorkingArea;
        _s = ScaleAt(new Point(wa.X + wa.Width / 2, wa.Y + wa.Height / 2));
        int w = (int)((W + 2 * Margin) * _s), h = (int)((H + 2 * Margin) * _s);
        _home = new Point(wa.X + (wa.Width - w) / 2, wa.Y + (int)(14 * _s));
        ScreenRect = new Rectangle(_home.X + (int)(Margin * _s), _home.Y + (int)(Margin * _s), (int)(W * _s), (int)(H * _s));
        Query = "";
        KeyDowns = Chars = 0;
        Open = true;
        _openedAt = DateTime.Now;
        Redraw();
        ShowActivate();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
        TakeFocus();
        _tick.Start();
    }

    DateTime _unfocusedSince = DateTime.MinValue;

    /// <summary>
    /// Safety net: a pill without the keyboard can't be typed into or closed with Esc, so it would look
    /// frozen. If Windows wouldn't give it focus (some full-screen apps block that) or took it away without
    /// telling us, close Glow after 1 s instead of leaving it stuck on screen.
    /// </summary>
    void Watch()
    {
        if (!Open || _ignoreDeactivate) return;
        if (GetForegroundWindow() == Handle) { _unfocusedSince = DateTime.MinValue; return; }
        if (_unfocusedSince == DateTime.MinValue) { _unfocusedSince = DateTime.Now; return; }
        if ((DateTime.Now - _unfocusedSince).TotalMilliseconds < 1000) return;
        _unfocusedSince = DateTime.MinValue;
        FocusNote += $"; no focus (foreground {ClassOf(GetForegroundWindow())})";
        Deactivated?.Invoke();
    }

    void TakeFocus()
    {
        _unfocusedSince = DateTime.MinValue;
        if (!SetForegroundWindow(Handle) || GetForegroundWindow() != Handle)
        {
            // Borrow the foreground window's input queue for a moment: Windows then lets us take over.
            // Never with a hung app: sharing its input queue would freeze Glow along with it.
            var fgWnd = GetForegroundWindow();
            uint fg = GetWindowThreadProcessId(fgWnd, out _), me = GetCurrentThreadId();
            if (fg != me && !IsHungAppWindow(fgWnd) && AttachThreadInput(me, fg, true))
            {
                BringWindowToTop(Handle);
                SetForegroundWindow(Handle);
                AttachThreadInput(me, fg, false);
            }
        }
        SetFocus(Handle);
        FocusNote = $"foreground={(GetForegroundWindow() == Handle ? "pill" : ClassOf(GetForegroundWindow()))}, focus={(GetFocus() == Handle ? "pill" : ClassOf(GetFocus()))}";
    }

    /// <summary>A window's class name (not its title) for the log.</summary>
    public static string ClassOf(IntPtr h)
    {
        var sb = new System.Text.StringBuilder(128);
        return h == IntPtr.Zero ? "none" : GetClassName(h, sb, 128) > 0 ? sb.ToString() : "?";
    }

    public void Close()
    {
        if (!Open) return;
        Open = false;
        _tick.Stop();
        _ignoreDeactivate = true;
        Hide();
        _ignoreDeactivate = false;
        Query = "";
        ReleaseCanvas();
    }

    /// <summary>Hand the foreground back without counting it as "clicked away".</summary>
    public void GiveBack(IntPtr to)
    {
        _ignoreDeactivate = true;
        if (to != IntPtr.Zero && IsWindow(to)) SetForegroundWindow(to);
        _ignoreDeactivate = false;
    }

    public void Redraw()
    {
        if (!Open) return;
        float s = _s;
        double t = Math.Min(1, (DateTime.Now - _openedAt).TotalMilliseconds / 220);
        double ease = 1 - Math.Pow(1 - t, 3);
        int cw = (int)((W + 2 * Margin) * s), ch = (int)((H + 2 * Margin) * s);
        using (var g = Begin(cw, ch))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var body = new RectangleF(Margin * s, Margin * s, W * s, H * s);

            // A soft, low shadow (house style: almost none).
            for (int i = 6; i >= 1; i--)
            {
                var o = body; o.Offset(0, 3 * s); o.Inflate(i * 2 * s, i * 2 * s);
                using var sh = new SolidBrush(Color.FromArgb((int)(10 * (1 - (i - 1) / 6.0)), 0, 0, 0));
                using var sp = Rounded(o, o.Height / 2);
                g.FillPath(sh, sp);
            }
            using (var path = Rounded(body, body.Height / 2))
            {
                using var fill = new SolidBrush(Surface);
                g.FillPath(fill, path);
                using var pen = new Pen(BorderStrong, 1 * s);
                g.DrawPath(pen, path);
            }

            // The glowing dot; it breathes while screens are being read.
            float cx = body.X + 26 * s, cy = body.Y + body.Height / 2;
            double pulse = Busy ? 0.5 + 0.5 * Math.Sin((DateTime.Now - _openedAt).TotalMilliseconds / 160) : 1;
            for (int i = 5; i >= 1; i--)
            {
                float r = (4 + i * 2.2f) * s;
                using var gb = new SolidBrush(Color.FromArgb((int)(26 * pulse * (1 - (i - 1) / 5.0)), Accent));
                g.FillEllipse(gb, cx - r, cy - r, 2 * r, 2 * r);
            }
            using (var dot = new SolidBrush(Accent)) g.FillEllipse(dot, cx - 4.5f * s, cy - 4.5f * s, 9 * s, 9 * s);

            // Status on the right.
            using var small = new Font(UiFont, 13 * s, GraphicsUnit.Pixel);
            var fmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
            float statusW = string.IsNullOrEmpty(Status) ? 0 : g.MeasureString(Status, small, 1000, fmt).Width;
            float right = body.Right - 22 * s;
            if (statusW > 0)
            {
                using var sb = new SolidBrush(StatusFaint ? Faint : Muted);
                g.DrawString(Status, small, sb, right - statusW, cy - small.Height / 2f, fmt);
            }

            // The text box.
            float left = body.X + 46 * s, areaRight = right - (statusW > 0 ? statusW + 16 * s : 0);
            using var big = new Font("Segoe UI", 15.5f * s, GraphicsUnit.Pixel);
            float ty = cy - big.Height / 2f;
            var clip = g.Clip;
            g.SetClip(new RectangleF(left - 2 * s, body.Y, areaRight - left + 4 * s, body.Height));
            bool caretOn = ((int)((DateTime.Now - _openedAt).TotalMilliseconds / 530) % 2) == 0;
            if (Query.Length == 0)
            {
                using var pb = new SolidBrush(Faint);
                g.DrawString("Find on every screen", big, pb, left, ty, fmt);
                if (caretOn) DrawCaret(g, left, cy, s);
            }
            else
            {
                bool rtl = Matcher.StartsRtl(Query);
                float tw = g.MeasureString(Query, big, 100000, fmt).Width;
                float area = areaRight - left;
                using var tb = new SolidBrush(Text);
                if (!rtl)
                {
                    float x = tw <= area ? left : areaRight - tw;
                    g.DrawString(Query, big, tb, x, ty, fmt);
                    if (caretOn) DrawCaret(g, x + tw + 1 * s, cy, s);
                }
                else
                {
                    // Arabic: the text grows leftwards from the box's right edge and the caret sits on its left.
                    float r = tw <= area ? areaRight : left + tw;
                    var rf = new StringFormat(fmt) { FormatFlags = fmt.FormatFlags | StringFormatFlags.DirectionRightToLeft };
                    g.DrawString(Query, big, tb, new RectangleF(r - tw - 4 * s, ty, tw + 4 * s, big.Height * 1.4f), rf);
                    if (caretOn) DrawCaret(g, r - tw - 2 * s, cy, s);
                }
            }
            g.Clip = clip;
        }
        int rise = (int)(6 * s * (1 - ease));
        Present(new Point(_home.X, _home.Y + rise), (byte)(255 * ease));
    }

    static void DrawCaret(Graphics g, float x, float cy, float s)
    {
        using var p = new Pen(Accent, 2 * s);
        g.DrawLine(p, x, cy - 10 * s, x, cy + 10 * s);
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

    static bool FontExists(string name)
    {
        using var f = new Font(name, 10);
        return f.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    void SetQuery(string q)
    {
        if (q == Query) return;
        Query = q;
        _openedAt = _openedAt.AddMilliseconds(-((DateTime.Now - _openedAt).TotalMilliseconds % 1060)); // caret visible now
        QueryChanged?.Invoke(q);
        Redraw();
    }

    protected override void WndProc(ref Message m)
    {
        // Without keyboard focus inside the active window, Windows sends keys as WM_SYS* messages; take
        // them as plain typing unless Alt really is down.
        bool sys = m.Msg is WM_SYSKEYDOWN or 0x0106 /* WM_SYSCHAR */;
        if (sys && Down(0x12)) { base.WndProc(ref m); return; }
        switch (m.Msg)
        {
            case WM_CHAR:
            case 0x0106:
            {
                char c = (char)(long)m.WParam;
                Chars++;
                if (c >= 0x20 && c != 0x7F) SetQuery(Query + c);
                return;
            }
            case WM_KEYDOWN:
            case WM_SYSKEYDOWN:
            {
                int vk = (int)(long)m.WParam;
                KeyDowns++;
                bool ctrl = Down(0x11), shift = Down(0x10);
                switch (vk)
                {
                    case 0x1B: Escape?.Invoke(); return;
                    case 0x09: case 0x0D: Step?.Invoke(shift); return;
                    case 0x26: Step?.Invoke(true); return;     // Up
                    case 0x28: Step?.Invoke(false); return;    // Down
                    case 0x08:
                        if (Query.Length == 0) return;
                        if (ctrl) SetQuery(Query.TrimEnd()[..Math.Max(0, Query.TrimEnd().LastIndexOf(' ') + 1)]);
                        else
                        {
                            int cut = Query.Length >= 2 && char.IsLowSurrogate(Query[^1]) ? 2 : 1;
                            SetQuery(Query[..^cut]);
                        }
                        return;
                    case 0x56 when ctrl:   // Ctrl+V: the first line of copied text
                        try
                        {
                            if (Clipboard.ContainsText())
                            {
                                string t = Clipboard.GetText().Replace("\r", "").Split('\n')[0].Trim();
                                if (t.Length > 0) SetQuery(Query + t[..Math.Min(t.Length, 120)]);
                            }
                        }
                        catch { }
                        return;
                }
                break;
            }
            case WM_ACTIVATE:
                if (((long)m.WParam & 0xFFFF) == 0 && Open && !_ignoreDeactivate)
                {
                    FocusNote += $"; lost to {ClassOf(m.LParam)}";
                    Deactivated?.Invoke();
                }
                else if (((long)m.WParam & 0xFFFF) != 0) SetFocus(Handle);   // active → also the keyboard
                break;
            case 0x0010: // WM_CLOSE (Alt+F4): close Glow, keep the window
                Escape?.Invoke();
                return;
        }
        base.WndProc(ref m);
    }
}
