using System.Numerics;

namespace AsobiGO;

struct Run { public uint Pc, Start, Length, Frame; }

/* Cómo están guardadas las letras de un juego. */
enum GlyphLayout { Rows, Tiles, Strips, Columns }

/* Orden de los puntos: de menor a mayor, al revés en cada byte, o al revés en cada 2 o 4 bytes. */
enum BitOrder { Lsb, Msb, Msb16, Msb32 }

record GlyphFormat(int Bpp, int Width, int Height, GlyphLayout Layout, BitOrder Bits, int Shift, int Pair, byte Xor, int Ink);

record FontGuess(uint Pc, uint Base, uint Stride, GlyphFormat Format, float Score, uint[] Used);

/* Encuentra sola la fuente de letras: busca código que lee bloques del mismo tamaño
 * y comprueba, en todos los formatos habituales, si lo que lee se parece a kana. */
static class FontFinder
{
    // Se busca mientras se juega: se dejan núcleos libres para el emulador.
    public static readonly ParallelOptions Half = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
    const int Samples = 48, Formats = 48;

    public static List<FontGuess> Find(byte[] rom, Run[] runs)
    {
        var found = new List<FontGuess>();
        var tasks = new List<(uint Pc, uint Stride, uint[] Used, int Length, int Pair)>();
        foreach (var g in runs.Where(r => r.Start >> 24 is >= 8 and < 14).GroupBy(r => r.Pc))
        {
            var all = g.Select(r => r.Start).Distinct().Order().ToArray();
            if (all.Length < 10) continue;
            foreach (var u in Clusters(all))
            {
                if (u.Length < 10) continue;
                var (stride, rest) = Stride(u);
                if (stride == 0) continue;
                var used = u.Where(a => a % stride == rest).ToArray();
                var set = used.ToHashSet();
                var mine = g.Where(r => set.Contains(r.Start)).ToArray();
                int length = mine.GroupBy(r => (int)r.Length).MaxBy(x => x.Count())!.Key;
                tasks.Add((g.Key, stride, used, length, Pair(mine, stride)));
            }
        }
        var next = GlyphBook.Shared.Successors();
        Parallel.ForEach(tasks, Half, t =>
        {
            var formats = Evaluate(rom, t.Pc, t.Stride, t.Used, t.Length, t.Pair);
            if (formats.Count == 0) return;
            var best = formats.Select(f => f with { Score = Order(rom, f, next) + 20 * f.Score - (f.Format.Shift < 0 ? 5 - .1f * f.Format.Shift : 0) }).MaxBy(f => f.Score)!;
            lock (found) found.Add(best);
        });
        return found.OrderByDescending(f => f.Score).ToList();
    }

    /* Letras seguidas en la ROM que además van en orden (あいうえお…): por azar casi no pasa.
     * Devuelve cuántas letras forman parte de cadenas de cuatro o más. */
    static float Order(byte[] rom, FontGuess g, int[][] next)
    {
        const int Top = 6, Before = 96, After = 480;
        var book = GlyphBook.Shared;
        var length = new Dictionary<int, int>();
        var sims = new float[book.Kana];
        Span<float> v = stackalloc float[GlyphBook.Dim];
        int total = 0;
        for (int i = -Before; i < After; ++i)
        {
            var now = new Dictionary<int, int>();
            var m = Mask(rom, Address(g.Base, g.Stride, g.Format, i), g.Format);
            int ink = m.Count(b => b);
            if (ink > 3 && ink < m.Length * .7 && GlyphBook.Feature(m, g.Format.Width, g.Format.Height, v, out _))
            {
                book.Compare(v, book.Kana, sims);
                for (int k = 0; k < Top; ++k)
                {
                    int c = 0;
                    for (int j = 1; j < sims.Length; ++j) if (sims[j] > sims[c]) c = j;
                    if (sims[c] < .55f) break;
                    sims[c] = -1;
                    int prev = 0;
                    foreach (var (p, l) in length) if (Array.IndexOf(next[p], c) >= 0) prev = Math.Max(prev, l);
                    now[c] = prev + 1;
                }
            }
            int best = length.Count > 0 ? length.Values.Max() : 0, cont = now.Count > 0 ? now.Values.Max() : 0;
            if (best >= 4 && cont <= best) total += best;
            if (best >= 4 && cont <= best) now = now.ToDictionary(x => x.Key, _ => 1);
            length = now;
        }
        return total;
    }

    /* Dirección de la letra i contando desde `start`; en parejas de azulejos se saltan las filas de abajo. */
    public static uint Address(uint start, uint stride, GlyphFormat f, int i)
    {
        if (f.Pair == 0 || f.Pair == stride) return (uint)(start + i * (f.Pair == 0 ? stride : 2 * stride));
        int row = f.Pair / (int)stride;
        int r = Math.DivRem(i, row, out int c);
        if (c < 0) { --r; c += row; }
        return (uint)(start + r * 2 * f.Pair + c * stride);
    }

    static IEnumerable<uint[]> Clusters(uint[] u)
    {
        int a = 0;
        if (u[^1] - u[0] < 0x100000) yield return u;
        for (int i = 1; i <= u.Length; ++i)
            if ((i == u.Length && a > 0) || (i < u.Length && u[i] - u[i - 1] > 0x4000)) { yield return u[a..i]; a = i; }
    }

    static (uint, uint) Stride(uint[] u)
    {
        for (uint g = 512; g >= 8; --g)
        {
            var best = u.GroupBy(a => a % g).MaxBy(x => x.Count())!;
            int n = best.Count();
            // Con pocas muestras un paso grande encaja por azar: se exige cubrir casi todo.
            if (n >= 10 && n >= .85 * u.Length) return (g, best.Key);
        }
        return (0, 0);
    }

    /* Letras partidas en dos azulejos separados (arriba y abajo): distancia entre ambos. */
    static int Pair(Run[] runs, uint stride)
    {
        if (stride is not (16 or 32)) return 0;
        var d = new Dictionary<int, int>();
        for (int i = 1; i < runs.Length; ++i)
        {
            int x = (int)(runs[i].Start - runs[i - 1].Start);
            if (x > 0 && x % stride == 0) d[x] = d.GetValueOrDefault(x) + 1;
        }
        if (d.Count == 0) return 0;
        var m = d.MaxBy(x => x.Value);
        return m.Value > runs.Length * .3 ? m.Key : 0;
    }

    static List<FontGuess> Evaluate(byte[] rom, uint pc, uint stride, uint[] used, int length, int pair)
    {
        if (pair > 0)
        {
            var set = used.ToHashSet();
            var upper = used.Where(a => set.Contains(a + (uint)pair)).ToArray();
            if (upper.Length >= 10) used = upper; else pair = 0;
        }
        var sample = used.Length <= Samples ? used : Enumerable.Range(0, Samples).Select(i => used[i * used.Length / Samples]).ToArray();
        var shifts = new List<int> { 0, 2, 4 };
        if (length < stride * .7) for (int s = 4; s < stride; s += 4) shifts.Add(-s);
        var all = new List<FontGuess>();
        foreach (var bpp in (int[])[1, 2, 4])
            foreach (var w in (int[])[8, 12, 16])
                foreach (var layout in Enum.GetValues<GlyphLayout>())
                {
                    bool tiles = layout == GlyphLayout.Tiles;
                    if ((tiles || layout == GlyphLayout.Strips) && w != 16) continue;
                    if (layout == GlyphLayout.Columns && (stride != 36 || w != 12 || bpp != 2)) continue;
                    if (pair > 0 && (w != 8 || stride * 8 / bpp != 64)) continue;
                    foreach (var shift in shifts)
                    {
                        int size = pair > 0 ? (int)stride * 2 : (int)stride - Math.Max(shift, 0);
                        int h = Math.Min(size * 8 / bpp / w, 24);
                        if (h is < 8 or > 20 || (tiles && (h % 8 != 0 || w == 8))) continue;
                        if (shift > 0 && size * 8 / bpp % w != 0) continue;
                        byte xor = Background(rom, sample, shift, pair > 0 ? (int)stride : size);
                        foreach (var bits in Enum.GetValues<BitOrder>())
                            foreach (var ink in Inks(rom, sample, new GlyphFormat(bpp, w, h, layout, bits, shift, pair, xor, 0)))
                            {
                                var f = new GlyphFormat(bpp, w, h, layout, bits, shift, pair, xor, ink);
                                float s = Score(rom, sample, f);
                                if (s > .5f) all.Add(new(pc, used[0], stride, f, s, used));
                            }
                    }
                }
        return all.OrderByDescending(f => f.Score).Take(Formats).ToList();
    }

    /* Qué colores son letra: todos, uno solo, o todos menos uno (la sombra o el borde). */
    public static List<int> Inks(byte[] rom, uint[] sample, GlyphFormat f)
    {
        var inks = new List<int> { 0 };
        if (f.Bpp == 1) return inks;
        var colors = Enumerable.Range(1, (1 << f.Bpp) - 1).Select(c => (c, sample.Take(12).Sum(a => Mask(rom, a, f with { Ink = c }).Count(b => b)))).Where(x => x.Item2 > 0).OrderByDescending(x => x.Item2).Take(4).ToArray();
        if (colors.Length < 2) return inks;
        // En las letras con contorno, el relleno son los colores que nunca tocan el fondo.
        if (f.Bpp == 4)
        {
            int[] count = new int[16], edge = new int[16];
            foreach (var a in sample.Take(24))
            {
                var each = Enumerable.Range(1, 15).Select(c => Mask(rom, a, f with { Ink = c })).ToArray();
                int Color(int x, int y) => x < 0 || y < 0 || x >= f.Width || y >= f.Height ? 0 : Array.FindIndex(each, m => m[y * f.Width + x]) + 1;
                for (int y = 0; y < f.Height; ++y)
                    for (int x = 0; x < f.Width; ++x)
                    {
                        int c = Color(x, y);
                        if (c == 0) continue;
                        ++count[c];
                        if (Color(x - 1, y) == 0 || Color(x + 1, y) == 0 || Color(x, y - 1) == 0 || Color(x, y + 1) == 0) ++edge[c];
                    }
            }
            int fill = Enumerable.Range(1, 15).Where(c => count[c] > 0 && edge[c] < .05 * count[c]).Sum(c => 1 << c);
            if (fill != 0) inks.Add(Set | fill);
        }
        foreach (var (c, _) in colors) inks.Add(c);
        if (colors.Length > 2) foreach (var (c, _) in colors) inks.Add(Without + c);
        return inks;
    }

    const int Without = 16;
    public const int Set = 1 << 16;
    static bool IsInk(int color, int ink) => ink >= Set ? (ink >> color & 1) != 0 : ink == 0 ? color != 0 : ink < Without ? color == ink : color != 0 && color != ink - Without;

    static byte Background(byte[] rom, uint[] sample, int shift, int size)
    {
        var n = new int[256];
        foreach (var a in sample)
            for (int i = 0; i < size; ++i) ++n[At(rom, a + shift + i)];
        return (byte)Array.IndexOf(n, n.Max());
    }

    static byte At(byte[] rom, long address) { long o = address & 0x1FFFFFF; return o < rom.Length ? rom[o] : (byte)0; }

    /* Puntos de tinta de una letra. */
    public static bool[] Mask(byte[] rom, uint address, GlyphFormat f)
    {
        var m = new bool[f.Width * f.Height];
        int per = 8 / f.Bpp, v = (1 << f.Bpp) - 1;
        for (int y = 0; y < f.Height; ++y)
            for (int x = 0; x < f.Width; ++x)
            {
                if (f.Layout == GlyphLayout.Columns)
                {
                    // 12×12 en bloques de cuatro filas: medio byte por columna, 8 + 4 columnas y dos planos.
                    int at = x < 8 ? y / 4 * 8 + x / 2 : 24 + y / 4 * 4 + (x - 8) / 2, nib = x % 2 * 4 + y % 4;
                    int p0 = At(rom, address + f.Shift + at) >> nib & 1, p1 = At(rom, address + f.Shift + at + (x < 8 ? 4 : 2)) >> nib & 1;
                    int k = p0 | p1 << 1;
                    m[y * f.Width + x] = IsInk(k, f.Ink);
                    continue;
                }
                int p = f.Layout == GlyphLayout.Strips ? (x / 8 * f.Height + y) * 8 + x % 8 : f.Layout == GlyphLayout.Tiles ? (y / 8 * (f.Width / 8) + x / 8) * 64 + y % 8 * 8 + x % 8 : y * f.Width + x;
                long a = address + f.Shift + p / per;
                if (f.Pair > 0 && y >= 8) a = address + f.Shift + f.Pair + (p - 64) / per;
                if (f.Bits == BitOrder.Msb16) a ^= 1; else if (f.Bits == BitOrder.Msb32) a ^= 3;
                int bit = p % per * f.Bpp;
                if (f.Bits != BitOrder.Lsb) bit = 8 - f.Bpp - bit;
                int c = (At(rom, a) ^ f.Xor) >> bit & v;
                m[y * f.Width + x] = IsInk(c, f.Ink);
            }
        return m;
    }

    static float Score(byte[] rom, uint[] sample, GlyphFormat f)
    {
        var book = GlyphBook.Shared;
        Span<float> v = stackalloc float[GlyphBook.Dim];
        var sims = new float[book.Kana];
        var seen = new HashSet<int>();
        float sum = 0; int n = 0;
        for (int i = 0; i < sample.Length; ++i)
        {
            var m = Mask(rom, sample[i], f);
            int ink = m.Count(b => b);
            if (ink == 0) continue;
            if (ink > m.Length * .7) { ++n; continue; }
            GlyphBook.Feature(m, f.Width, f.Height, v, out _);
            book.Compare(v, book.Kana, sims);
            int k = Array.IndexOf(sims, sims.Max());
            sum += sims[k]; seen.Add(k); ++n;
            if (i == 11 && sum / n < .5f) return sum / n;
        }
        return n < 8 ? 0 : sum / n * (.5f + .5f * Math.Min(1, seen.Count / (.6f * n)));
    }
}
