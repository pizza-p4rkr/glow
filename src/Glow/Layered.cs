using System.Drawing.Imaging;
using static Glow.Native;

namespace Glow;

/// <summary>
/// A per-pixel-alpha window (UpdateLayeredWindow) drawn with GDI+ into its own bitmap. Everything is in
/// physical pixels: Glow is per-monitor DPI aware and these windows ignore DPI-change messages, so a
/// window placed on a monitor is exactly the size it was given, whatever that monitor's scaling.
/// </summary>
internal abstract class LayeredWindow : NativeWindow, IDisposable
{
    IntPtr _dc, _dib, _old, _bits;
    Bitmap? _canvas;
    protected int CanvasW, CanvasH;
    public Point Location { get; private set; }
    public bool Visible { get; private set; }
    byte _alpha = 255;

    protected void Create(int exStyle)
    {
        CreateHandle(new CreateParams
        {
            Caption = "Glow",
            ClassName = null,
            Style = WS_POPUP,
            ExStyle = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | exStyle,
            X = -32000, Y = -32000, Width = 1, Height = 1,
        });
        Exclude(!Settings.Current.ShowInCaptures);
    }

    /// <summary>Keep this window out of screen captures, so Glow never reads its own glows and pill.</summary>
    public void Exclude(bool on) => SetWindowDisplayAffinity(Handle, on ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);

    /// <summary>A cleared canvas of this size to draw the next frame on.</summary>
    protected Graphics Begin(int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        if (_canvas == null || w != CanvasW || h != CanvasH)
        {
            FreeCanvas();
            var screen = GetDC(IntPtr.Zero);
            _dc = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);
            var bi = new BITMAPINFOHEADER
            {
                biSize = System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32,
            };
            _dib = CreateDIBSection(_dc, ref bi, 0, out _bits, IntPtr.Zero, 0);
            _old = SelectObject(_dc, _dib);
            _canvas = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _bits);
            CanvasW = w; CanvasH = h;
        }
        var g = Graphics.FromImage(_canvas);
        g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        g.Clear(Color.Transparent);
        g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        return g;
    }

    /// <summary>Put the last drawn frame on screen at <paramref name="at"/> with an overall opacity.</summary>
    protected void Present(Point at, byte alpha)
    {
        if (_canvas == null) return;
        Location = at;
        _alpha = alpha;
        var pt = new POINT { X = at.X, Y = at.Y };
        var size = new SIZE { W = CanvasW, H = CanvasH };
        var src = new POINT();
        var blend = new BLENDFUNCTION { Op = 0, Flags = 0, Alpha = alpha, Format = 1 /* AC_SRC_ALPHA */ };
        UpdateLayeredWindow(Handle, IntPtr.Zero, ref pt, ref size, _dc, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
    }

    /// <summary>Change only the overall opacity (cheap: no redraw).</summary>
    protected void Fade(byte alpha) => Present(Location, alpha);
    protected byte Alpha => _alpha;

    /// <summary>Show and let it take focus (the pill). Goes through here so Hide() knows it is up.</summary>
    protected void ShowActivate()
    {
        Visible = true;
        ShowWindow(Handle, SW_SHOW);
    }

    protected void ShowNoActivate()
    {
        if (Visible) return;
        Visible = true;
        ShowWindow(Handle, SW_SHOWNOACTIVATE);
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public virtual void Hide()
    {
        if (!Visible) return;
        Visible = false;
        ShowWindow(Handle, SW_HIDE);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x02E0 /* WM_DPICHANGED */) { m.Result = IntPtr.Zero; return; }   // keep our own size
        base.WndProc(ref m);
    }

    void FreeCanvas()
    {
        _canvas?.Dispose(); _canvas = null;
        if (_dc != IntPtr.Zero) { SelectObject(_dc, _old); DeleteObject(_dib); DeleteDC(_dc); _dc = IntPtr.Zero; }
    }

    /// <summary>Drop the frame's memory (big for a full monitor) while Glow is closed.</summary>
    protected void ReleaseCanvas()
    {
        FreeCanvas();
        CanvasW = CanvasH = 0;
    }

    public void Dispose()
    {
        FreeCanvas();
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
