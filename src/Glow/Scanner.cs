using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Glow;

internal sealed record OcrWord(string Text, RectangleF Box);
internal sealed record OcrLine(OcrWord[] Words, bool Rtl);

/// <summary>
/// Reads the text on a monitor: a screenshot straight into memory, then Windows' own on-device OCR in every
/// installed recognizer language (here English and Arabic). Nothing is written anywhere; the pixels are
/// dropped as soon as OCR is done, and the words are dropped when Glow closes.
/// </summary>
internal static class Scanner
{
    public static IReadOnlyList<string> Languages { get; private set; } = FindLanguages();

    /// <summary>Look again (a language may have been added in Windows Settings since Glow started).</summary>
    public static bool Refresh()
    {
        var now = FindLanguages();
        bool changed = !now.SequenceEqual(Languages);
        Languages = now;
        return changed;
    }
    static readonly ConcurrentDictionary<string, ConcurrentBag<OcrEngine>> Pool = new();
    static int _poolGen;

    /// <summary>Forget the OCR engines (each holds tens of MB of models). A read still running keeps its own.</summary>
    public static void Release()
    {
        Interlocked.Increment(ref _poolGen);
        Pool.Clear();
    }

    static IReadOnlyList<string> FindLanguages()
    {
        try
        {
            var tags = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();
            if (tags.Count == 0 && OcrEngine.TryCreateFromUserProfileLanguages() is { } e) tags.Add(e.RecognizerLanguage.LanguageTag);
            // Latin-script languages first: their glows show up first, and most searches are English.
            return tags.OrderBy(t => IsRtlTag(t) ? 1 : 0).ToList();
        }
        catch (Exception ex)
        {
            Log.Write($"OCR languages unavailable: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    public static bool IsRtlTag(string tag) =>
        tag.StartsWith("ar", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("he", StringComparison.OrdinalIgnoreCase) ||
        tag.StartsWith("fa", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("ur", StringComparison.OrdinalIgnoreCase);

    /// <summary>The monitor's pixels, BGRA, plus a quick fingerprint to skip OCR when nothing changed.</summary>
    public static (byte[] Pixels, ulong Hash) Capture(Rectangle bounds)
    {
        using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        var data = bmp.LockBits(new Rectangle(Point.Empty, bounds.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var px = new byte[bounds.Width * bounds.Height * 4];
            for (int y = 0; y < bounds.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, px, y * bounds.Width * 4, bounds.Width * 4);
            ulong h = 1469598103934665603UL;
            for (int i = 0; i < px.Length; i += 4 * 7) { h ^= px[i] | (ulong)px[i + 1] << 8 | (ulong)px[i + 2] << 16; h *= 1099511628211UL; }
            return (px, h);
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>OCR the pixels in one language; boxes come back in screen coordinates.</summary>
    public static async Task<OcrLine[]> Read(byte[] px, Rectangle bounds, string tag)
    {
        int gen = Volatile.Read(ref _poolGen);
        var bag = Pool.GetOrAdd(tag, _ => new ConcurrentBag<OcrEngine>());
        if (!bag.TryTake(out var engine))
            engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(tag))
                     ?? throw new InvalidOperationException($"no OCR engine for {tag}");
        try
        {
            using var sb = SoftwareBitmap.CreateCopyFromBuffer(px.AsBuffer(), BitmapPixelFormat.Bgra8, bounds.Width, bounds.Height, BitmapAlphaMode.Ignore);
            var result = await engine.RecognizeAsync(sb);
            bool rtlLang = IsRtlTag(tag);
            var lines = new List<OcrLine>(result.Lines.Count);
            foreach (var l in result.Lines)
            {
                var words = l.Words.Select(w => new OcrWord(w.Text, new RectangleF(
                    (float)w.BoundingRect.X + bounds.X, (float)w.BoundingRect.Y + bounds.Y,
                    (float)w.BoundingRect.Width, (float)w.BoundingRect.Height))).ToArray();
                bool rtl = rtlLang && words.Any(w => Matcher.HasRtl(w.Text));
                // Windows lists an Arabic line's words left to right as they sit on the screen; reading
                // order is right to left.
                if (rtl) words = words.OrderByDescending(w => w.Box.X).ToArray();
                lines.Add(new OcrLine(words, rtl));
            }
            return lines.ToArray();
        }
        finally { if (gen == Volatile.Read(ref _poolGen)) bag.Add(engine); }
    }
}
