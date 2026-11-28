using System.Text;

namespace Glow;

/// <summary>
/// Finds a typed word in OCR'd lines, case-insensitively, inside words and across them ("dark mo" finds
/// "dark mode"). Arabic is folded the forgiving way people search it: no harakat or tatweel, all alef forms
/// as ا, ى as ي, ة as ه, Arabic-Indic digits as 0–9. Each match becomes a box around just the matched part.
/// </summary>
internal static class Matcher
{
    public static bool HasRtl(string s) => s.Any(IsRtlChar);
    static bool IsRtlChar(char c) => c is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿';

    /// <summary>True when the first letter with a direction reads right to left.</summary>
    public static bool StartsRtl(string s)
    {
        foreach (char c in s)
        {
            if (IsRtlChar(c)) return true;
            if (char.IsLetter(c)) return false;
        }
        return false;
    }

    /// <summary>One character folded for searching; '\0' means "drop it".</summary>
    static char Fold(char c)
    {
        switch (c)
        {
            case >= 'ً' and <= 'ٟ': case 'ٰ': case 'ـ': return '\0';   // harakat, tatweel
            case 'أ' or 'إ' or 'آ' or 'ٱ': return 'ا';
            case 'ى': return 'ي';
            case 'ة': return 'ه';
            case 'ؤ': return 'و';
            case 'ئ': return 'ي';
            case >= '٠' and <= '٩': return (char)('0' + (c - '٠'));
            case >= '۰' and <= '۹': return (char)('0' + (c - '۰'));
            case '’' or '‘': return '\'';
        }
        if (char.IsWhiteSpace(c)) return ' ';
        return char.ToLowerInvariant(c);
    }

    public static string FoldQuery(string q)
    {
        var sb = new StringBuilder();
        foreach (char c in q.Trim())
        {
            char f = Fold(c);
            if (f == '\0' || (f == ' ' && sb.Length > 0 && sb[^1] == ' ')) continue;
            sb.Append(f);
        }
        return sb.ToString();
    }

    /// <summary>Boxes (screen coordinates) around every place the folded query appears.</summary>
    public static void Find(IEnumerable<OcrLine> lines, string folded, List<RectangleF> into)
    {
        if (folded.Length == 0) return;
        var text = new StringBuilder();
        var word = new List<int>();     // per folded char: which word
        var at = new List<int>();       // per folded char: its index inside that word's own text
        foreach (var line in lines)
        {
            text.Clear(); word.Clear(); at.Clear();
            for (int w = 0; w < line.Words.Length; w++)
            {
                if (w > 0) { text.Append(' '); word.Add(w); at.Add(-1); }
                string t = line.Words[w].Text;
                for (int i = 0; i < t.Length; i++)
                {
                    char f = Fold(t[i]);
                    if (f == '\0') continue;
                    text.Append(f); word.Add(w); at.Add(i);
                }
            }
            string s = text.ToString();
            int from = 0;
            while (from <= s.Length - folded.Length)
            {
                int hit = s.IndexOf(folded, from, StringComparison.Ordinal);
                if (hit < 0) break;
                into.Add(BoxFor(line, word, at, hit, hit + folded.Length));
                from = hit + folded.Length;
            }
        }
    }

    static RectangleF BoxFor(OcrLine line, List<int> word, List<int> at, int start, int end)
    {
        RectangleF box = RectangleF.Empty;
        int w0 = word[start], w1 = word[end - 1];
        for (int w = w0; w <= w1; w++)
        {
            var ow = line.Words[w];
            int len = Math.Max(1, ow.Text.Length);
            // The matched slice of this word, in the word's own characters.
            int a = 0, b = len;
            if (w == w0) a = FirstIndex(word, at, start, end, w, true) ?? 0;
            if (w == w1) b = (FirstIndex(word, at, start, end, w, false) ?? len - 1) + 1;
            float fa = a / (float)len, fb = b / (float)len;
            var r = ow.Box;
            var part = line.Rtl
                ? RectangleF.FromLTRB(r.Right - r.Width * fb, r.Top, r.Right - r.Width * fa, r.Bottom)
                : RectangleF.FromLTRB(r.Left + r.Width * fa, r.Top, r.Left + r.Width * fb, r.Bottom);
            box = box.IsEmpty ? part : RectangleF.Union(box, part);
        }
        return box;
    }

    /// <summary>The first (or last) word-character index of word <paramref name="w"/> inside [start, end).</summary>
    static int? FirstIndex(List<int> word, List<int> at, int start, int end, int w, bool first)
    {
        if (first) { for (int i = start; i < end; i++) if (word[i] == w && at[i] >= 0) return at[i]; }
        else { for (int i = end - 1; i >= start; i--) if (word[i] == w && at[i] >= 0) return at[i]; }
        return null;
    }
}
