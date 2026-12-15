using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace AsobiGO;

/* Caracteres de referencia pintados con fuentes del sistema, para reconocer
 * las letras de un juego por su forma. Todo se calcula en memoria. */
sealed class GlyphBook
{
    public const int S = 16, Dim = S * S;
    static readonly (string Face, int Size, bool Bold)[] Fonts =
        [("MS Gothic", 10, false), ("MS Gothic", 12, false), ("MS Gothic", 16, false), ("BIZ UDGothic", 14, true), ("Meiryo", 14, true), ("MS Gothic", 12, true)];

    public readonly string Chars;          // en orden JIS
    public readonly int Kana;              // cuántos del principio forman el juego rápido
    public readonly int Letters;           // dónde acaba el kana y empiezan cifras, alfabeto y signos
    public readonly int Rare;              // y los del segundo nivel
    public readonly int Kanji;             // dónde empiezan los kanji
    readonly float[] vectors;              // [fuente × carácter × Dim]
    readonly float[] top, height, width;   // caja de cada uno en proporción al cuadro

    readonly Dictionary<char, int> level = File.ReadLines(Paths.Asset("data", "jlpt_kanji.csv")).Skip(1).Select(l => l.Split(',')).ToDictionary(l => l[0][0], l => int.Parse(l[1]));

    static GlyphBook? shared;
    static readonly object gate = new();
    public static GlyphBook Shared { get { lock (gate) return shared ??= new GlyphBook(); } }

    public static void Release() { lock (gate) shared = null; }

    GlyphBook()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var sjis = Encoding.GetEncoding(932);
        var fast = new StringBuilder();
        for (char c = 'ぁ'; c <= 'ん'; ++c) fast.Append(c);
        for (char c = 'ァ'; c <= 'ヶ'; ++c) fast.Append(c);
        Letters = fast.Length;
        for (char c = '0'; c <= '9'; ++c) fast.Append((char)(c + 0xFEE0));
        for (char c = 'A'; c <= 'Z'; ++c) fast.Append((char)(c + 0xFEE0));
        Kana = fast.Length;
        for (char c = 'a'; c <= 'z'; ++c) fast.Append((char)(c + 0xFEE0));
        fast.Append("、。・：；？！ー／～｜…‥‘’“”（）［］｛｝〈〉《》「」『』【】＋－±×÷＝＜＞∞♂♀°￥＄％＃＆＊＠☆★○●◎◇◆□■△▲▽▼※→←↑↓♪♭♯々〆♥");
        Kanji = fast.Length;
        for (int hi = 0x88; hi <= 0xEA; ++hi)
        {
            if (hi is >= 0xA0 and < 0xE0) continue;
            for (int lo = 0x40; lo <= 0xFC; ++lo)
            {
                if (lo == 0x7F || (hi == 0x88 && lo < 0x9F)) continue;
                if (hi == 0x98 && lo == 0x9F) Rare = fast.Length;
                var s = sjis.GetString([(byte)hi, (byte)lo]);
                if (s.Length == 1 && s[0] is >= '一' and <= '龥') fast.Append(s[0]);
            }
        }
        Chars = fast.ToString();
        int n = Chars.Length;
        vectors = new float[Fonts.Length * n * Dim];
        top = new float[n]; height = new float[n]; width = new float[n];
        for (int f = 0; f < Fonts.Length; ++f) Render(f, n);
    }

    void Render(int f, int n)
    {
        var (face, size, bold) = Fonts[f];
        var dc = CreateCompatibleDC(0);
        var font = CreateFontW(-size, 0, 0, 0, bold ? 700 : 400, 0, 0, 0, 128, 0, 0, 3, 0, face);
        var old = SelectObject(dc, font);
        var id = new MAT2 { m11 = 0x10000, m22 = 0x10000 };
        var buf = new byte[4096];
        for (int i = 0; i < n; ++i)
        {
            uint len = GetGlyphOutlineW(dc, Chars[i], 1, out var m, (uint)buf.Length, buf, ref id);
            if (len is 0 or uint.MaxValue) continue;
            int w = (int)m.w, h = (int)m.h, pitch = (w + 31) / 32 * 4;
            var mask = new bool[w * h];
            for (int y = 0; y < h; ++y)
                for (int x = 0; x < w; ++x) mask[y * w + x] = (buf[y * pitch + (x >> 3)] >> (7 - (x & 7)) & 1) != 0;
            Feature(mask, w, h, vectors.AsSpan((f * n + i) * Dim, Dim), out var box);
            if (f != 2) continue;
            top[i] = (size * .86f - m.oy + box.Y0) / size; height[i] = (box.Y1 - box.Y0) / (float)size; width[i] = (box.X1 - box.X0) / (float)size;
        }
        SelectObject(dc, old);
        DeleteObject(font);
        DeleteDC(dc);
    }

    public record struct Box(int X0, int Y0, int X1, int Y1);

    /* Recorte al contorno, cuadrado, S×S, desenfoque y norma 1: comparar es un producto escalar. */
    public static bool Feature(bool[] mask, int w, int h, Span<float> v, out Box box)
    {
        int x0 = w, y0 = h, x1 = 0, y1 = 0;
        for (int y = 0; y < h; ++y)
            for (int x = 0; x < w; ++x)
                if (mask[y * w + x]) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x + 1); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y + 1); }
        box = new(x0, y0, x1, y1);
        v.Clear();
        if (x1 <= x0) return false;
        int bw = x1 - x0, bh = y1 - y0;
        float side = Math.Max(bw, bh), ox = x0 - (side - bw) / 2, oy = y0 - (side - bh) / 2;
        Span<float> a = stackalloc float[Dim], b = stackalloc float[Dim];
        const int Sub = 3;
        for (int y = 0; y < S * Sub; ++y)
            for (int x = 0; x < S * Sub; ++x)
            {
                int px = (int)MathF.Floor(ox + (x + .5f) * side / (S * Sub)), py = (int)MathF.Floor(oy + (y + .5f) * side / (S * Sub));
                if (px >= x0 && px < x1 && py >= y0 && py < y1 && mask[py * w + px]) a[y / Sub * S + x / Sub] += 1;
            }
        ReadOnlySpan<float> k = [.03f, .22f, .50f, .22f, .03f];
        for (int y = 0; y < S; ++y)
            for (int x = 0; x < S; ++x)
                for (int d = -2; d <= 2; ++d) if (x + d is >= 0 and < S) b[y * S + x] += k[d + 2] * a[y * S + x + d];
        float mean = 0;
        for (int y = 0; y < S; ++y)
            for (int x = 0; x < S; ++x)
            {
                float t = 0;
                for (int d = -2; d <= 2; ++d) if (y + d is >= 0 and < S) t += k[d + 2] * b[(y + d) * S + x];
                v[y * S + x] = t; mean += t;
            }
        mean /= Dim;
        float norm = 0;
        for (int i = 0; i < Dim; ++i) { v[i] -= mean; norm += v[i] * v[i]; }
        norm = MathF.Sqrt(norm);
        if (norm < 1e-4f) { v.Clear(); v[0] = 1e-6f; return true; }
        for (int i = 0; i < Dim; ++i) v[i] /= norm;
        return true;
    }

    /* Órdenes en que suelen ir las letras en una fuente: cuál sigue a cuál. */
    static readonly string[] Orders =
    [
        "あいうえおかきくけこさしすせそたちつてとなにぬねのはひふへほまみむめもやゆよらりるれろわをん",
        "がぎぐげござじずぜぞだぢづでどばびぶべぼぱぴぷぺぽ", "ぁぃぅぇぉゃゅょっ", "ぁぃぅぇぉっゃゅょ",
        "アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワヲン",
        "ガギグゲゴザジズゼゾダヂヅデドバビブベボパピプペポ", "ァィゥェォャュョッ", "ァィゥェォッャュョ", "０１２３４５６７８９", "９Ａ", "Ｚａ", "ｚあ", "ｚぁ", "Ｚあ", "Ｚぁ", "９あ", "９ぁ",
        "んが", "ンガ", "ょが", "ョガ", "ぽっ", "ポッ", "、。", "！？", "？！", "。！", "っア", "ッあ", "。・", "・…",
        // Como en el juego de caracteres de media anchura de JIS.
        "をぁぃぅぇぉゃゅょっあいうえおかきくけこさしすせそたちつてとなにぬねのはひふへほまみむめもやゆよらりるれろわんがぎぐげござじずぜぞだぢづでどばびぶべぼぱぴぷぺぽ", "ヲァィゥェォャュョッアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワンガギグゲゴザジズゼゾダヂヅデドバビブベボパピプペポ",
    ];

    const string Symbols = "　、。，．・：；？！゛゜´｀¨＾￣＿ヽヾゝゞ〃仝々〆〇ー―‐／＼～∥｜…‥‘’“”（）〔〕［］｛｝〈〉《》「」『』【】＋－±×÷＝≠＜＞≦≧∞∴♂♀°′″℃￥＄￠￡％＃＆＊＠§☆★○●◎◇◆□■△▲▽▼※〒→←↑↓〓";

    /* Series largas enteras, para completar los huecos de una que se ha reconocido en su mayor parte. */
    public IEnumerable<string> Series() =>
        Orders.Where(o => o.Length >= 9).Concat([Symbols, Range('ぁ', 'ん'), Range('ァ', 'ヶ'),
            // Muchos juegos quitan las que ya no se usan.
            Range('ぁ', 'ん').Replace("ゐゑ", ""), Range('ァ', 'ヶ').Replace("ヰヱ", ""), Range('ぁ', 'ん').Replace("ゎゐゑ", ""), Range('ァ', 'ヶ').Replace("ヮワヰヱ", "ワ"), Range('０', '９') + Range('Ａ', 'Ｚ'), Range('Ａ', 'Ｚ'), Range('ａ', 'ｚ'), Chars[Kanji..]]);

    static string Range(char a, char b) => string.Concat(Enumerable.Range(a, b - a + 1).Select(c => (char)c));

    public int[][] Successors()
    {
        var at = new Dictionary<char, int>();
        for (int i = 0; i < Chars.Length; ++i) at.TryAdd(Chars[i], i);
        var next = new HashSet<int>[Chars.Length];
        for (int i = 0; i < next.Length; ++i) { next[i] = []; if (i + 1 < next.Length) next[i].Add(i + 1); }
        foreach (var o in Orders)
            for (int i = 1; i < o.Length; ++i) next[at[o[i - 1]]].Add(at[o[i]]);
        return next.Select(s => s.ToArray()).ToArray();
    }

    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var s = Vector<float>.Zero;
        for (int i = 0; i < Dim; i += Vector<float>.Count) s += new Vector<float>(a[i..]) * new Vector<float>(b[i..]);
        return Vector.Sum(s);
    }

    /* Parecido de una letra con los primeros `count` caracteres (el mejor de todas las fuentes). */
    public void Compare(ReadOnlySpan<float> v, int count, Span<float> sims)
    {
        int n = Chars.Length;
        sims[..count].Fill(-1);
        for (int f = 0; f < Fonts.Length; ++f)
            for (int i = 0; i < count; ++i)
                sims[i] = Math.Max(sims[i], Dot(v, vectors.AsSpan((f * n + i) * Dim, Dim)));
    }

    /* Lo raro tiene que parecerse más para ganar: kanji que no están en las listas del JLPT y signos poco usados. */
    public float Prior(int i) =>
        i < Kana ? 0 : i >= Kanji ? (Chars[i] == '一' ? -.1f : level.TryGetValue(Chars[i], out _) ? 0 : i >= Rare ? -.06f : -.04f) : Chars[i] == 'ー' ? .08f :
        "、。・？！「」『』…～（）".Contains(Chars[i]) ? .05f : "▲△▼▽‥■□◆◇●→←↑↓♪♭♯♂♀∞′″°‘’“”｜－".Contains(Chars[i]) ? -.12f : -.02f;

    public (float Top, float Height, float Width) Shape(int i) => (top[i], height[i], width[i]);

    public (float, float) Span()
    {
        var a = Enumerable.Range(0, Kana).Select(i => top[i]).Order().ToArray();
        var b = Enumerable.Range(0, Kana).Select(i => top[i] + height[i]).Order().ToArray();
        return (a[Kana / 8], b[Kana * 7 / 8]);
    }

    [StructLayout(LayoutKind.Sequential)] struct GLYPHMETRICS { public uint w, h; public int ox, oy; public short cx, cy; }
    [StructLayout(LayoutKind.Sequential)] struct MAT2 { public int m11, m12, m21, m22; }
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32")] static extern bool DeleteObject(nint o);
    [DllImport("gdi32", CharSet = CharSet.Unicode)] static extern nint CreateFontW(int h, int w, int esc, int ori, int weight, uint it, uint ul, uint so, uint charset, uint outp, uint clip, uint quality, uint pitch, string face);
    [DllImport("gdi32")] static extern uint GetGlyphOutlineW(nint dc, uint ch, uint format, out GLYPHMETRICS m, uint size, byte[] buf, ref MAT2 mat);
}
