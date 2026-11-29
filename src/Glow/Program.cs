using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using static Glow.Native;

namespace Glow;

/// <summary>
/// Glow: Ctrl+F for the whole screen. Press the key, type, and every match glows on every monitor at once,
/// in any window and inside pictures (Windows' own OCR, on this PC). Tab / Enter steps through them,
/// Esc closes and gives focus back. A tray app; a second launch (or Glow.exe --open / --quit / --reload)
/// talks to the running copy over the "Glow" pipe, which only this Windows user can reach.
/// </summary>
internal static class Program
{
    public const string PipeName = "Glow";
    public const string Website = "https://p4rkr.online/tools/glow/";

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--export-icon")
        {
            AppIcon.Export(args[1]);
            return;
        }
        if (args.Length == 1 && args[0] is "--quit" or "--reload" or "--open" or "--close")
        {
            Send(args[0][2..]);
            return;
        }

        using var single = new Mutex(true, @"Local\Glow.SingleInstance", out bool first);
        if (!first)
        {
            // Already running: say so (people double-click again when nothing seems to happen).
            Send("hello");
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Write($"error: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crash: {e.ExceptionObject}");
        using var app = new GlowApp(atStartup: args.Contains("--startup"));
        Application.Run(app);
    }

    static void Send(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1000);
            using var w = new StreamWriter(pipe);
            w.Write(command);
        }
        catch { /* not running */ }
    }
}

internal sealed class GlowApp : ApplicationContext
{
    const int HotkeyId = 0x4701;
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;
    public static readonly string[] KeyChoices = { "Ctrl+Alt+F", "Ctrl+Alt+L", "Ctrl+Alt+Y", "Ctrl+Alt+F7", "Off" };

    readonly NotifyIcon _tray;
    readonly HotkeySink _sink;
    readonly SynchronizationContext _ui;
    readonly Pill _pill = new();
    readonly List<Overlay> _overlays = new();
    readonly System.Windows.Forms.Timer _refresh = new();
    /// <summary>A moment after closing: hand the OCR engines and screenshot memory back to Windows.</summary>
    readonly System.Windows.Forms.Timer _tidy = new() { Interval = 2000 };
    string _keyText = "";
    bool _keyOk;

    // One open "session": everything below is dropped when Glow closes.
    int _session;
    bool _open;
    IntPtr _prev;
    readonly Stopwatch _clock = new();
    Dictionary<string, OcrLine[]>[] _text = Array.Empty<Dictionary<string, OcrLine[]>>();
    ulong[] _hash = Array.Empty<ulong>();
    bool[] _busy = Array.Empty<bool>();
    long[] _readMs = Array.Empty<long>();
    readonly List<(RectangleF Box, int Mon)> _matches = new();
    int _current;
    bool _stepped;
    string _lastFolded = "";

    public GlowApp(bool atStartup)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _sink = new HotkeySink(() => { if (_open) Close(restore: true); else Open(); });
        _refresh.Tick += (_, _) => { for (int i = 0; i < _overlays.Count; i++) Scan(i); };
        _tidy.Tick += (_, _) => { _tidy.Stop(); if (!_open) Tidy(); };

        _pill.QueryChanged += _ => Rematch();
        _pill.Step += Step;
        _pill.Escape += () => Close(restore: true);
        _pill.Deactivated += () => Close(restore: false);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => _ui.Post(_ => { if (_open) Close(restore: true); DropOverlays(); }, null);

        _tray = new NotifyIcon { Icon = AppIcon.Tray(), Text = "Glow", Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Open(); };
        _tray.BalloonTipClicked += (_, _) => { if (_balloonOpensSettings) OpenUrl(OcrSettings); };

        Bind();
        ListenForCommands();
        Startup.Repair();
        Log.Write($"Glow {AppIcon.Version} started (key {_keyText}, OCR {string.Join(", ", Scanner.Languages)})");

        if (!Settings.Current.Welcomed)
        {
            Settings.Current.Welcomed = true;
            Settings.Save(Settings.Current);
            // The README promises Glow starts with Windows from the first run (tray to turn it off).
            if (!Startup.Enabled) Startup.Set(true);
            Hello();
        }
        else if (!atStartup) Hello();
    }

    const string NoOcr = "Text recognition missing: see the tray menu";
    const string OcrSettings = "ms-settings:regionlanguage";
    bool _balloonOpensSettings;

    /// <summary>"Glow is running": a notification from the tray icon (or, without OCR, how to add it).</summary>
    void Hello()
    {
        _balloonOpensSettings = Scanner.Languages.Count == 0;
        if (_balloonOpensSettings)
            _tray.ShowBalloonTip(8000, "Glow needs Windows' text recognition",
                "Click here, pick your language → Language options → add Optical character recognition.", ToolTipIcon.None);
        else
            _tray.ShowBalloonTip(5000, "Glow is running in the tray",
                _keyOk ? $"Press {_keyText} and type to find anything on screen." : "Click the tray icon to find anything on screen.", ToolTipIcon.None);
    }

    // ---- the key ----------------------------------------------------------------------------

    void Bind()
    {
        UnregisterHotKey(_sink.Handle, HotkeyId);
        _keyOk = false;
        var s = Settings.Current;
        _keyText = s.Key;
        if (!s.Enabled) Log.Write("Glow is switched off");
        else if (_keyText.Equals("Off", StringComparison.OrdinalIgnoreCase)) Log.Write("key is Off");
        else if (!TryParse(_keyText, out uint mods, out uint vk)) Log.Write($"\"{_keyText}\" isn't a key Glow understands");
        else if (!RegisterHotKey(_sink.Handle, HotkeyId, mods | MOD_NOREPEAT, vk))
        {
            Log.Write($"{_keyText} is already taken by another app");
            _tray.ShowBalloonTip(4000, "Glow", $"{_keyText} is already used by another app. Pick another key in the tray menu.", ToolTipIcon.None);
        }
        else _keyOk = true;
        _tray.Text = !s.Enabled ? "Glow (off)" : _keyOk ? $"Glow: {_keyText} to find on screen" : "Glow (no key)";
        _tray.ContextMenuStrip = BuildMenu();
        _pill.Exclude(!s.ShowInCaptures);
        foreach (var o in _overlays) o.Exclude(!s.ShowInCaptures);
        if (!s.Enabled && _open) Close(restore: true);
    }

    // ---- open / close -----------------------------------------------------------------------

    void Open()
    {
        if (_open || !Settings.Current.Enabled) return;
        if (Scanner.Languages.Count == 0 && Scanner.Refresh())
        {
            Log.Write($"OCR now: {string.Join(", ", Scanner.Languages)}");
            Bind();
        }
        _open = true;
        _tidy.Stop();
        _session++;
        _clock.Restart();
        _prev = GetForegroundWindow();
        // Opened from the tray icon: there's no window of yours to go back to.
        if (Pill.ClassOf(_prev) is "Shell_TrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland") _prev = IntPtr.Zero;

        var screens = Screen.AllScreens;
        if (_overlays.Count != screens.Length || _overlays.Where((o, i) => o.Bounds != screens[i].Bounds || o.Device != screens[i].DeviceName).Any())
        {
            DropOverlays();
            foreach (var s in screens) _overlays.Add(new Overlay(s));
        }
        int n = _overlays.Count;
        _text = Enumerable.Range(0, n).Select(_ => new Dictionary<string, OcrLine[]>()).ToArray();
        _hash = new ulong[n];
        _busy = new bool[n];
        _readMs = Enumerable.Repeat(-1L, n).ToArray();
        _matches.Clear();
        _current = 0; _stepped = false; _lastFolded = "";

        for (int i = 0; i < n; i++) Scan(i);
        _pill.Status = Scanner.Languages.Count == 0 ? NoOcr : "Esc to close";
        _pill.StatusFaint = true;
        _pill.Busy = true;
        _pill.Show(Screen.FromPoint(Cursor.Position));
        _refresh.Interval = Settings.Current.RefreshMs;
        _refresh.Start();
        Log.Write($"opened on {n} screen(s), pill up after {_clock.ElapsedMilliseconds} ms");
    }

    void Close(bool restore)
    {
        if (!_open) return;
        _open = false;
        _session++;          // late OCR results are thrown away
        _refresh.Stop();
        if (restore) _pill.GiveBack(_prev);
        string note = $"{_pill.FocusNote}; keys {_pill.KeyDowns}, chars {_pill.Chars}";
        _pill.Close();
        foreach (var o in _overlays) o.Hide();
        // Forget everything that was read off the screen.
        _text = Array.Empty<Dictionary<string, OcrLine[]>>();
        _matches.Clear();
        _tidy.Start();
        Log.Write($"closed ({(restore ? "Esc, focus given back" : "clicked away")}) after {_clock.ElapsedMilliseconds} ms ({note})");
    }

    /// <summary>
    /// Glow sits in the tray all day, so it shouldn't keep a search's worth of memory. Each read makes a
    /// full-monitor screenshot (~15 MB at 1440p) and every language keeps an OCR engine (tens of MB); .NET
    /// keeps freed memory for reuse instead of returning it. So once the pill has been closed for a moment
    /// (late OCR results have landed), drop the engines and do one compacting collection that gives the
    /// memory back. The next open makes new engines, which costs about 0.1 s.
    /// </summary>
    void Tidy()
    {
        long before = PrivateMb();
        Scanner.Release();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();     // the OCR engines' native memory is freed by their finalizers
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Log.Write($"tidied: {before} MB -> {PrivateMb()} MB private");
    }

    static long PrivateMb()
    {
        using var p = Process.GetCurrentProcess();
        return p.PrivateMemorySize64 / (1024 * 1024);
    }

    void DropOverlays()
    {
        foreach (var o in _overlays) o.Dispose();
        _overlays.Clear();
    }

    // ---- reading the screens ----------------------------------------------------------------

    void Scan(int i)
    {
        if (!_open || i >= _busy.Length || _busy[i] || Scanner.Languages.Count == 0) return;
        _busy[i] = true;
        int session = _session;
        var bounds = _overlays[i].Bounds;
        ulong last = _hash[i];
        Task.Run(async () =>
        {
            try
            {
                var (px, h) = Scanner.Capture(bounds);
                if (h == last) return;     // nothing moved on this monitor
                // Every language at once: English is ready in ~0.1 s, Arabic takes longer and follows.
                var firstMs = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
                await Task.WhenAll(Scanner.Languages.Select(tag => Task.Run(async () =>
                {
                    var lines = await Scanner.Read(px, bounds, tag);
                    firstMs[tag] = _clock.ElapsedMilliseconds;
                    _ui.Post(_ =>
                    {
                        if (session != _session) return;
                        _text[i][tag] = lines;
                        Rematch();
                    }, null);
                })));
                _ui.Post(_ =>
                {
                    if (session != _session) return;
                    _hash[i] = h;
                    if (_readMs[i] < 0)
                    {
                        _readMs[i] = _clock.ElapsedMilliseconds;
                        Log.Write($"screen {i + 1} ({bounds.Width}×{bounds.Height}) read: " +
                                  string.Join(", ", firstMs.OrderBy(x => x.Value).Select(x => $"{x.Key} {x.Value} ms")));
                        _pill.Busy = _readMs.Any(r => r < 0);
                        Rematch();
                    }
                }, null);
            }
            catch (Exception ex) { Log.Write($"reading screen {i + 1}: {ex.Message}"); }
            finally { _ui.Post(_ => { if (session == _session) _busy[i] = false; }, null); }
        });
    }

    // ---- matching ---------------------------------------------------------------------------

    void Rematch()
    {
        if (!_open) return;
        string folded = Matcher.FoldQuery(_pill.Query);
        bool newQuery = folded != _lastFolded;
        var keep = !newQuery && _current < _matches.Count ? Center(_matches[_current].Box) : (PointF?)null;
        _lastFolded = folded;
        _matches.Clear();

        int letters = folded.Count(char.IsLetterOrDigit);
        if (letters >= Settings.Current.MinLength)
        {
            bool rtl = Matcher.HasRtl(folded);
            var tags = Scanner.Languages.Where(t => Scanner.IsRtlTag(t) == rtl).ToList();
            if (tags.Count == 0) tags = Scanner.Languages.ToList();
            var boxes = new List<RectangleF>();
            for (int m = 0; m < _text.Length; m++)
            {
                boxes.Clear();
                foreach (var tag in tags)
                    if (_text[m].TryGetValue(tag, out var lines)) Matcher.Find(lines, folded, boxes);
                var kept = new List<RectangleF>();
                foreach (var b in boxes)
                {
                    if (b.IntersectsWith(_pill.ScreenRect)) continue;           // never our own pill
                    if (kept.Any(k => Overlap(k, b) > 0.4)) continue;         // same word seen by two languages
                    kept.Add(b);
                }
                foreach (var b in kept) _matches.Add((b, m));
            }
            // Reading order, starting on the monitor the pill is on, then left to right across monitors.
            int home = _overlays.FindIndex(o => o.Bounds.Contains(Point.Round(Center(_pill.ScreenRect))));
            var ordered = _matches
                .OrderBy(x => x.Mon == home ? 0 : 1)
                .ThenBy(x => _overlays[x.Mon].Bounds.X)
                .ThenBy(x => (int)Math.Round(Center(x.Box).Y / Math.Max(8, x.Box.Height)))
                .ThenBy(x => x.Box.X)
                .ToList();
            _matches.Clear();
            _matches.AddRange(ordered);
        }

        if (newQuery) { _current = 0; _stepped = false; }
        else if (keep is { } k && _matches.Count > 0)
            _current = _matches.Select((x, i) => (d: Dist(Center(x.Box), k), i)).MinBy(t => t.d).i;
        if (_current >= _matches.Count) _current = 0;

        Draw();
        UpdateStatus(folded, letters);
    }

    void Draw()
    {
        for (int m = 0; m < _overlays.Count; m++)
        {
            var mine = new List<RectangleF>();
            int cur = -1;
            for (int i = 0; i < _matches.Count; i++)
                if (_matches[i].Mon == m)
                {
                    if (i == _current) cur = mine.Count;
                    mine.Add(_matches[i].Box);
                }
            if (mine.Count == 0) _overlays[m].Hide();
            else _overlays[m].Render(mine, cur);
        }
    }

    void UpdateStatus(string folded, int letters)
    {
        bool reading = _readMs.Any(r => r < 0);
        string status; bool faint = false;
        if (Scanner.Languages.Count == 0) { status = NoOcr; faint = true; }
        else if (folded.Length == 0) { status = reading ? "Reading screens…" : "Esc to close"; faint = true; }
        else if (letters < Settings.Current.MinLength) { status = "Keep typing…"; faint = true; }
        else if (_matches.Count == 0) { status = reading ? "Reading screens…" : "No matches"; faint = true; }
        else
        {
            int screens = _matches.Select(x => x.Mon).Distinct().Count();
            string where = screens == 1 ? "1 screen" : $"{screens} screens";
            status = _stepped
                ? $"{_current + 1} of {_matches.Count} · {where}"
                : $"{_matches.Count} {(_matches.Count == 1 ? "match" : "matches")} · {where}";
        }
        _pill.Status = status;
        _pill.StatusFaint = faint;
        _pill.Redraw();
    }

    void Step(bool back)
    {
        if (_matches.Count == 0) return;
        _current = back ? (_current - 1 + _matches.Count) % _matches.Count : (_current + 1) % _matches.Count;
        _stepped = true;
        Draw();
        UpdateStatus(_lastFolded, _lastFolded.Count(char.IsLetterOrDigit));
        if (Settings.Current.MoveCursor)
        {
            var c = Center(_matches[_current].Box);
            SetCursorPos((int)c.X, (int)c.Y);
        }
    }

    static PointF Center(RectangleF r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
    static PointF Center(Rectangle r) => new(r.X + r.Width / 2f, r.Y + r.Height / 2f);
    static float Dist(PointF a, PointF b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
    static float Overlap(RectangleF a, RectangleF b)
    {
        var i = RectangleF.Intersect(a, b);
        if (i.IsEmpty) return 0;
        return i.Width * i.Height / Math.Min(a.Width * a.Height, b.Width * b.Height);
    }

    // ---- commands from Switchboard (and test scripts) ---------------------------------------

    void ListenForCommands()
    {
        Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync();
                    // A command ends with a newline or when the sender hangs up (Switchboard just writes and closes).
                    var sb = new StringBuilder();
                    var buf = new byte[256];
                    while (true)
                    {
                        int read = await server.ReadAsync(buf);
                        if (read == 0) break;
                        sb.Append(Encoding.UTF8.GetString(buf, 0, read));
                        if (sb.ToString().Contains('\n')) break;
                    }
                    string command = sb.ToString().Trim().ToLowerInvariant();
                    if (command != "state") Log.Write($"pipe command: {command}");
                    var done = new TaskCompletionSource<string>();
                    _ui.Post(_ =>
                    {
                        string reply = "";
                        switch (command)
                        {
                            case "quit": ExitThread(); break;
                            case "hello": Hello(); break;
                            case "reload": Settings.Reload(); Bind(); break;
                            case "open": Open(); break;
                            case "close": Close(restore: true); break;
                            case "state": reply = StateJson(); break;
                        }
                        done.SetResult(reply);
                    }, null);
                    string answer = await done.Task;
                    if (answer.Length > 0 && server.IsConnected)
                    {
                        var bytes = Encoding.UTF8.GetBytes(answer);
                        await server.WriteAsync(bytes);
                        await server.FlushAsync();
                    }
                }
                catch (Exception ex)
                {
                    Log.Write($"pipe: {ex.Message}");
                    await Task.Delay(500);
                }
            }
        });
    }

    /// <summary>For test scripts: where the glows are (boxes only, no text) and how long reading took.</summary>
    string StateJson() => JsonSerializer.Serialize(new
    {
        open = _open,
        status = _open ? _pill.Status : "",
        current = _current,
        screens = _overlays.Select(o => new { o.Device, x = o.Bounds.X, y = o.Bounds.Y, w = o.Bounds.Width, h = o.Bounds.Height }),
        readMs = _readMs,
        matches = _matches.Select(m => new { x = (int)m.Box.X, y = (int)m.Box.Y, w = (int)m.Box.Width, h = (int)m.Box.Height, mon = m.Mon }),
        foreground = (long)GetForegroundWindow(),
        pill = (long)_pill.Handle,
    });

    // ---- tray --------------------------------------------------------------------------------

    ContextMenuStrip BuildMenu()
    {
        var s = Settings.Current;
        var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Segoe UI", 9.5f) };
        menu.Items.Add(new ToolStripLabel(!s.Enabled ? "Glow is off" : _keyOk ? $"Press {_keyText} to find on screen" : "No key set"));
        menu.Items.Add(new ToolStripMenuItem("Find on screen", null, (_, _) => Open()) { Enabled = s.Enabled });
        menu.Items.Add(new ToolStripMenuItem("On", null, (_, _) => Change(x => x.Enabled = !x.Enabled)) { Checked = s.Enabled });
        var key = new ToolStripMenuItem("Key");
        foreach (var k in KeyChoices)
            key.DropDownItems.Add(new ToolStripMenuItem(k, null, (_, _) => Change(x => x.Key = k)) { Checked = s.Key.Equals(k, StringComparison.OrdinalIgnoreCase), ForeColor = DarkRenderer.Text });
        menu.Items.Add(key);
        menu.Items.Add(new ToolStripMenuItem("Move the mouse to each match", null, (_, _) => Change(x => x.MoveCursor = !x.MoveCursor)) { Checked = s.MoveCursor });
        menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, (_, _) => { Startup.Set(!Startup.Enabled); Bind(); }) { Checked = Startup.Enabled });
        menu.Items.Add(new ToolStripSeparator());
        string langs = Scanner.Languages.Count == 0 ? "none installed" : string.Join(", ", Scanner.Languages.Select(LangName));
        menu.Items.Add(new ToolStripLabel($"Reads: {langs}"));
        menu.Items.Add("Add a text recognition language…", null, (_, _) => OpenUrl(OcrSettings));
        menu.Items.Add(new ToolStripLabel("Everything stays on this PC"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add($"About Glow {AppIcon.Version}", null, (_, _) => OpenUrl(Program.Website));
        menu.Items.Add("Quit Glow", null, (_, _) => ExitThread());
        return menu;
    }

    static string LangName(string tag)
    {
        try { return new CultureInfo(tag).Parent.EnglishName is { Length: > 0 } n && n != "Invariant Language" ? n : new CultureInfo(tag).EnglishName; }
        catch { return tag; }
    }

    void Change(Action<Settings> edit)
    {
        edit(Settings.Current);
        Settings.Save(Settings.Current);
        Bind();
    }

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write($"open {url}: {ex.Message}"); }
    }

    protected override void ExitThreadCore()
    {
        Close(restore: true);
        UnregisterHotKey(_sink.Handle, HotkeyId);
        _tray.Visible = false;
        _tray.Dispose();
        _sink.DestroyHandle();
        DropOverlays();
        _pill.Dispose();
        Log.Write("Glow quit");
        base.ExitThreadCore();
    }

    // ---- key parsing (same names as Switchboard) ---------------------------------------------

    static bool TryParse(string text, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= MOD_CONTROL; continue;
                case "alt": mods |= MOD_ALT; continue;
                case "shift": mods |= MOD_SHIFT; continue;
                case "win" or "windows": mods |= MOD_WIN; continue;
            }
            if (vk != 0) return false;
            string t = raw.ToLowerInvariant();
            vk = t.Length == 1 && char.IsLetterOrDigit(t[0]) ? char.ToUpperInvariant(t[0])
                : t.Length >= 2 && t[0] == 'f' && int.TryParse(t[1..], out int f) && f is >= 1 and <= 24 ? (uint)(0x6F + f)
                : t switch { "space" => 0x20u, "`" or "backtick" => 0xC0u, "/" => 0xBFu, "." => 0xBEu, "," => 0xBCu, _ => 0u };
            if (vk == 0) return false;
        }
        return vk != 0;
    }

    /// <summary>A message-only window that receives WM_HOTKEY.</summary>
    sealed class HotkeySink : NativeWindow
    {
        readonly Action _pressed;
        public HotkeySink(Action pressed)
        {
            _pressed = pressed;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) /* HWND_MESSAGE */ });
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && (int)m.WParam == HotkeyId) _pressed();
            base.WndProc(ref m);
        }
    }
}

/// <summary>
/// Glow's icon: a purple rounded tile with a white glowing highlight box, drawn in code. The exe's .ico is
/// made from the same drawing (Glow.exe --export-icon Glow.ico) so the two can't drift apart.
/// </summary>
internal static class AppIcon
{
    public static string Version =>
        typeof(AppIcon).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float k = size / 32f;
        using var tile = new GraphicsPath();
        float r = 16 * k, x0 = 1 * k, x1 = 31 * k;
        tile.AddArc(x0, x0, r, r, 180, 90); tile.AddArc(x1 - r, x0, r, r, 270, 90);
        tile.AddArc(x1 - r, x1 - r, r, r, 0, 90); tile.AddArc(x0, x1 - r, r, r, 90, 90);
        tile.CloseFigure();
        using var purple = new SolidBrush(Color.FromArgb(0x87, 0x55, 0xE6));
        g.FillPath(purple, tile);
        var box = new RectangleF(6 * k, 11 * k, 20 * k, 10 * k);
        using var soft = new SolidBrush(Color.FromArgb(90, 255, 255, 255));
        g.FillRectangle(soft, box);
        using var pen = new Pen(Color.FromArgb(0xF8, 0xF8, 0xF8), 2.2f * k);
        g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
        using var ink = new Pen(Color.FromArgb(0xF8, 0xF8, 0xF8), 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(ink, 10 * k, 16 * k, 22 * k, 16 * k);
        return bmp;
    }

    /// <summary>The tray icon at the size Windows wants for this screen's scaling.</summary>
    public static Icon Tray()
    {
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bmp = Draw(size);
        var handle = bmp.GetHicon();
        using var temp = Icon.FromHandle(handle);
        var icon = (Icon)temp.Clone();
        DestroyIcon(handle);
        return icon;
    }

    /// <summary>Writes a multi-size .ico (PNG-compressed entries, Vista and later).</summary>
    public static void Export(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = sizes.Select(s =>
        {
            using var bmp = Draw(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
