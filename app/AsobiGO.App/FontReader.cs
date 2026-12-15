namespace AsobiGO;

/* Reconoce todas las letras de una fuente ya localizada. Cada letra aporta unos candidatos por su
 * forma y se elige la secuencia completa que mejor encaja con los órdenes habituales (Viterbi). */
static class FontReader
{
    const float Follow = .16f, Shape = .4f;
    public const int Before = 128, After = 3500, Max = 6000;
    const int Top = 24;

    /* Letra i → carácter; i cuenta desde la más baja que se ha visto leer. */
    public static (Dictionary<int, char> Table, Dictionary<int, Doubt> Doubts) Read(byte[] rom, FontGuess g)
    {
        // Separar los colores ayuda con los kanji con borde y estorba en otras fuentes: gana lo que quede más ordenado.
        var best = ((bool[])(g.Format.Ink >= FontFinder.Set ? [false] : [false, true])).Select(split => Read(rom, g, split)).MaxBy(r => r.Links);
        return (best.Table, best.Doubts);
    }

    static (Dictionary<int, char> Table, Dictionary<int, Doubt> Doubts, int Links) Read(byte[] rom, FontGuess g, bool split)
    {
        var book = GlyphBook.Shared;
        var next = book.Successors().Select(s => s.ToHashSet()).ToArray();
        var before = next.Select(_ => new List<int>()).ToArray();
        for (int c = 0; c < next.Length; ++c) foreach (var s in next[c]) before[s].Add(c);
        var f = g.Format;
        int last = 0;
        while (last < Max && FontFinder.Address(g.Base, g.Stride, f, last) < g.Used[^1]) ++last;
        int first = -Before, n = Math.Min(last + After, Max) - first;
        // La fuente acaba donde hay un hueco largo.
        for (int i = last - first, empty = 0; i < n; ++i)
        {
            empty = FontFinder.Mask(rom, FontFinder.Address(g.Base, g.Stride, f, first + i), f).Any(b => b) ? 0 : empty + 1;
            if (empty == 64) n = i - 63;
        }
        // Algunas fuentes dejan vacía una columna de cada dos: se rellena con la de al lado.
        bool striped = g.Used.Select(a => FontFinder.Mask(rom, a, f)).Where(m => m.Any(b => b)).All(m => Enumerable.Range(0, m.Length).Where(p => m[p]).Select(p => p % f.Width % 2).Distinct().Count() == 1);
        bool[] Mask(int i, GlyphFormat format)
        {
            var m = FontFinder.Mask(rom, FontFinder.Address(g.Base, g.Stride, f, first + i), format);
            if (striped) for (int p = m.Length - 1; p > 0; --p) if (p % f.Width != 0) m[p] |= m[p - 1];
            return m;
        }
        var boxes = new GlyphBook.Box[n];
        var vectors = new float[n][];
        Parallel.For(0, n, FontFinder.Half, i =>
        {
            var m = Mask(i, f);
            int ink = m.Count(b => b);
            if (ink == 0 || ink > m.Length * .8) return;
            var v = new float[GlyphBook.Dim];
            GlyphBook.Feature(m, f.Width, f.Height, v, out boxes[i]);
            if (!Arrow(m, f.Width, boxes[i])) vectors[i] = v;
        });
        var (y0, y1) = Span(boxes[-first..(last - first + 1)].Where((_, i) => vectors[i - first] != null).ToArray());
        var (r0, r1) = book.Span();
        int links = 0;
        var inks = !split ? [] : FontFinder.Inks(rom, g.Used, f with { Ink = 0 }).Where(k => k != f.Ink).ToArray();
        static bool Near(GlyphBook.Box a, GlyphBook.Box b) => Math.Abs(a.X0 - b.X0) + Math.Abs(a.Y0 - b.Y0) + Math.Abs(a.X1 - b.X1) + Math.Abs(a.Y1 - b.Y1) <= 5;
        var cands = new List<(int C, float S)>[n];
        var all = new float[n][];
        var plain = new float[n][];
        Parallel.For(0, n, FontFinder.Half, i =>
        {
            cands[i] = [];
            if (vectors[i] == null) return;
            var sims = new float[book.Chars.Length];
            book.Compare(vectors[i], sims.Length, sims);
            if (striped)
            {
                // Estas letras son la mitad de anchas en pantalla; a las cifras, el alfabeto y los signos les va mejor así.
                var m = FontFinder.Mask(rom, FontFinder.Address(g.Base, g.Stride, f, first + i), f);
                var thin = new bool[f.Width / 2 * f.Height];
                for (int p = 0; p < m.Length; ++p) if (m[p]) thin[p / f.Width * (f.Width / 2) + p % f.Width / 2] = true;
                var v = new float[GlyphBook.Dim];
                var other = new float[sims.Length];
                GlyphBook.Feature(thin, f.Width / 2, f.Height, v, out _);
                book.Compare(v, book.Kanji, other);
                for (int c = book.Letters; c < book.Kanji; ++c) sims[c] = other[c];
            }
            plain[i] = (float[])sims.Clone();
            // Con borde o sombra los kanji se empastan: cuenta también cada color por separado.
            foreach (var ink in inks)
            {
                var m = Mask(i, f with { Ink = ink });
                var v = new float[GlyphBook.Dim];
                if (m.Count(b => b) < 6 || !GlyphBook.Feature(m, f.Width, f.Height, v, out var box) || box != boxes[i] && !Near(box, boxes[i])) continue;
                var other = new float[sims.Length];
                book.Compare(v, sims.Length, other);
                for (int c = 0; c < sims.Length; ++c) sims[c] = Math.Max(sims[c], other[c]);
            }
            float t = (boxes[i].Y0 - y0) / (y1 - y0), h = (boxes[i].Y1 - boxes[i].Y0) / (y1 - y0);
            for (int c = 0; c < sims.Length; ++c)
            {
                var s = book.Shape(c);
                float off = Math.Min(.5f, Math.Abs((s.Top - r0) / (r1 - r0) - t)) + Math.Min(.5f, Math.Abs(s.Height / (r1 - r0) - h));
                sims[c] += book.Prior(c) - Shape * off;
                if (c < book.Kana || c >= book.Kanji) continue;
                // En los signos cuentan más el sitio y las proporciones: un «！» no es tan ancho como un «？».
                float a = (boxes[i].X1 - boxes[i].X0) / (float)(boxes[i].Y1 - boxes[i].Y0), b = s.Width / s.Height;
                sims[c] -= .5f * Shape * off + .1f * (1 - Math.Min(a, b) / Math.Max(a, b));
            }
            // Con letra gruesa se confunden, pero la exclamación no tiene ningún renglón partido en dos.
            var shape = FontFinder.Mask(rom, FontFinder.Address(g.Base, g.Stride, f, first + i), f);
            // Algunas fuentes dejan vacía una columna de cada dos.
            int step = Enumerable.Range(0, shape.Length).Where(p => shape[p]).Select(p => p % f.Width % 2).Distinct().Count() == 1 ? 2 : 1;
            if (Enumerable.Range(0, f.Height).All(y => Enumerable.Range(0, f.Width).Count(x => shape[y * f.Width + x] && (x < step || !shape[y * f.Width + x - step])) <= 1))
            {
                // Un «？» sin gancho a la izquierda tampoco se parte, pero su renglón más ancho ocupa casi media altura.
                int wide = Enumerable.Range(0, f.Height).Max(y => Enumerable.Range(0, f.Width).Count(x => shape[y * f.Width + x]));
                bool hook = wide * step >= .8f * (boxes[i].X1 - boxes[i].X0) && boxes[i].X1 - boxes[i].X0 >= .5f * (boxes[i].Y1 - boxes[i].Y0) && Uneven(shape, boxes[i], f.Width, step);
                sims[book.Chars.IndexOf('？')] += hook ? .1f : -.2f;
                if (Enumerable.Range(boxes[i].Y0, boxes[i].Y1 - boxes[i].Y0).Any(y => !shape.AsSpan(y * f.Width, f.Width).Contains(true)) && !hook) sims[book.Chars.IndexOf('！')] += .1f;
            }
            Signs(shape, boxes[i], f.Width, step, y1 - y0, sims);
            all[i] = (float[])sims.Clone();
            for (int k = 0; k < Top; ++k)
            {
                int b = 0;
                for (int j = 1; j < sims.Length; ++j) if (sims[j] > sims[b]) b = j;
                cands[i].Add((b, sims[b]));
                sims[b] = -9;
            }
        });
        // La vecina propone la que le tocaría, aunque por su forma no estuviera entre las primeras.
        for (int round = 0; round < 3; ++round)
        {
            var old = cands.Select(c => c.ToArray()).ToArray();
            for (int i = 0; i < n; ++i)
            {
                if (all[i] == null) continue;
                var have = old[i].Select(c => c.C).ToHashSet();
                void Add(int c) { if (c < book.Kanji && have.Add(c)) cands[i].Add((c, all[i][c])); }
                if (i > 0) foreach (var c in old[i - 1].Where(c => c.C < book.Kanji)) foreach (var s in next[c.C]) Add(s);
                if (i + 1 < n) foreach (var c in old[i + 1].Where(c => c.C < book.Kanji)) foreach (var s in before[c.C]) Add(s);
            }
        }
        var result = new Dictionary<int, char>();
        // Solo donde los kanji van en el orden JIS se puede uno fiar de él. Al azar suben así un 1 % de las veces.
        var sorted = Enumerable.Repeat(true, n).ToArray();
        Choose(.03f);
        var at = Enumerable.Range(first, n).Select(i => book.Chars.IndexOf(result[i])).ToArray();
        for (int i = 0; i < n; ++i)
        {
            int pairs = 0, rising = 0;
            for (int j = Math.Max(1, i - 40); j < Math.Min(n, i + 40); ++j)
            {
                if (at[j - 1] < book.Kanji || at[j] < book.Kanji) continue;
                ++pairs;
                if (at[j] > at[j - 1] && at[j] - at[j - 1] < 80) ++rising;
            }
            sorted[i] = rising > pairs * .12;
        }
        // Un kanji suelto en medio de kana y signos casi siempre es un signo mal visto.
        for (int i = 0; i < n; ++i)
        {
            var near = Enumerable.Range(Math.Max(0, i - 20), Math.Min(n, i + 21) - Math.Max(0, i - 20)).Where(j => all[j] != null).ToArray();
            if (near.Length < 10 || near.Count(j => at[j] >= book.Kanji) > .25 * near.Length) continue;
            for (int k = 0; k < cands[i].Count; ++k) if (cands[i][k].C >= book.Kanji) cands[i][k] = (cands[i][k].C, cands[i][k].S - .15f);
        }
        Choose(.06f);
        // Una letra suelta no puede ser la misma que otra que va en su sitio de una serie: casi siempre es una parecida.
        var chain = new bool[n];
        for (int i = 1; i + 1 < n; ++i)
        {
            int a = Of(i - 1), b = Of(i), c = Of(i + 1);
            chain[i] = a >= 0 && b >= 0 && c >= 0 && b < book.Kana && next[a].Contains(b) && next[b].Contains(c);
        }
        var owned = Enumerable.Range(0, n).Where(i => chain[i]).Select(Of).ToHashSet();
        for (int i = 1; i + 1 < n; ++i)
        {
            if (all[i] == null || chain[i - 1] || chain[i] || chain[i + 1] || !owned.Contains(Of(i))) continue;
            for (int k = 0; k < cands[i].Count; ++k) if (owned.Contains(cands[i][k].C)) cands[i][k] = (cands[i][k].C, cands[i][k].S - .12f);
        }
        Choose(.06f);
        var series = book.Series().ToArray();
        var places = series.Select(s => { var pos = new Dictionary<char, int>(); for (int i = 0; i < s.Length; ++i) pos.TryAdd(s[i], i); return pos; }).ToArray();
        for (int round = 0; round < 8; ++round) Complete();
        // Una raya en medio de los kanji es 一.
        for (int i = 0; i < n; ++i)
            if (result[first + i] == 'ー' && i + 4 < n && Enumerable.Range(i + 1, 4).All(j => Of(j) >= book.Kanji)) result[first + i] = '一';

        bool InSeries(int i)
        {
            int a = i, b = i;
            while (a > 0 && Of(a - 1) is >= 0 and var x && Of(a) >= 0 && next[x].Contains(Of(a))) --a;
            while (b + 1 < n && Of(b + 1) is >= 0 and var y && Of(b) >= 0 && next[Of(b)].Contains(y)) ++b;
            return b - a >= 3;
        }

        // Letras que por su forma podrían ser otro kanji casi igual de bien.
        var doubts = new Dictionary<int, Doubt>();
        for (int i = 0; i < n; ++i)
        {
            int c = Of(i);
            if (all[i] == null || c < 0 || c < book.Kanji && InSeries(i)) continue;
            // Entre kanji en orden no hay duda.
            if (c >= book.Kanji && sorted[i] && Enumerable.Range(Math.Max(0, i - 3), Math.Min(n, i + 4) - Math.Max(0, i - 3)).Count(j => j != i && Of(j) >= book.Kanji && Math.Sign(Of(j) - c) == Math.Sign(j - i) && Math.Abs(Of(j) - c) < 150) >= 5) continue;
            // Los signos de siempre se distinguen bien por la forma.
            if ("ー、。・？！「」『』…～（）".Contains(book.Chars[c])) continue;
            float own = all[i][c];
            var like = cands[i].Select(x => x.C).Where(x => x >= book.Kanji && x != c).Select(x => (C: x, S: all[i][x])).Where(x => x.S > Math.Max(.3f, own - .14f)).OrderByDescending(x => x.S).Take(19).Prepend((C: c, S: own)).ToArray();
            if (like.Length > 1) doubts[first + i] = new(string.Concat(like.Select(x => book.Chars[x.C])), like.Select(x => x.S).ToArray());
        }
        return (result, doubts, links);

        // Comillas y rayas son tan simples que el parecido engaña: se miran los trazos.
        void Signs(bool[] m, GlyphBook.Box b, int width, int step, float line, float[] sims)
        {
            int w = (b.X1 - b.X0 + step - 1) / step, h = b.Y1 - b.Y0;
            bool At(int x, int y) => m[(b.Y0 + y) * width + b.X0 + x * step];
            int Row(int y) => Enumerable.Range(0, w).Count(x => At(x, y));
            int Column(int x) => Enumerable.Range(0, h).Count(y => At(x, y));
            if (w >= 5 && w >= 2 * h && h >= 2 && Enumerable.Range(0, h).Max(Row) < .75 * w) sims[book.Chars.IndexOf('ー')] -= .3f;
            if (w < 3 || h < 4 || h > .85f * line || h < w) return;
            int ink = Enumerable.Range(0, h).Sum(Row);
            // 『 y 』 son lo mismo pero huecos.
            var solid = Solid(w, h, At);
            int full = solid.Count(x => x);
            if (full > ink + 1)
            {
                bool In(int x, int y) => solid[y * w + x];
                int Rows(Func<int, int> row) => Enumerable.Range(0, h).TakeWhile(y => Enumerable.Range(0, w).Count(x => In(x, row(y))) >= w - 1).Count();
                int Columns(Func<int, int> column) => Enumerable.Range(0, w).TakeWhile(x => Enumerable.Range(0, h).Count(y => In(column(x), y)) >= h - 1).Count();
                void Hollow(int across, int down, char c)
                {
                    if (across > 1 && down > 1 && across < h && down < w && Math.Abs(across * w + down * h - across * down - full) <= 1) sims[book.Chars.IndexOf(c)] = .95f;
                }
                Hollow(Rows(k => k), Columns(k => k), '『');
                Hollow(Rows(k => h - 1 - k), Columns(k => w - 1 - k), '』');
                return;
            }
            bool Corner(Func<int, int> row, Func<int, int> column)
            {
                int across = 0, down = 0;
                while (across < h && Row(row(across)) >= w - 1) ++across;
                while (down < w && Column(column(down)) >= h - 1) ++down;
                return across > 0 && down > 0 && across <= h / 2 && down <= w / 2 && across * w + down * h - across * down - ink is 0 or 1; // a veces con la esquina redondeada
            }
            if (Corner(k => k, k => k)) sims[book.Chars.IndexOf('「')] = .95f;
            if (Corner(k => h - 1 - k, k => w - 1 - k)) sims[book.Chars.IndexOf('」')] = .95f;
        }

        int Of(int i) => result[first + i] == '　' ? -1 : book.Chars.IndexOf(result[first + i]);

        // Viterbi: una letra vacía corta la cadena.
        void Choose(float followKanji)
        {
            links = 0;
            var back = new int[n][];
            var total = new float[n][];
            for (int i = 0; i < n; ++i)
            {
                var c = cands[i];
                back[i] = new int[c.Count]; total[i] = new float[c.Count];
                var p = i > 0 ? cands[i - 1] : [];
                for (int k = 0; k < c.Count; ++k)
                {
                    float best = p.Count == 0 ? 0 : float.MinValue; int from = -1;
                    for (int j = 0; j < p.Count; ++j)
                    {
                        float t = total[i - 1][j];
                        if ((sorted[i] || c[k].C < book.Kanji) && next[p[j].C].Contains(c[k].C)) t += Follow;
                        else if (sorted[i] && p[j].C >= book.Kanji && c[k].C > p[j].C && c[k].C - p[j].C < 80) t += followKanji;
                        if (t > best) { best = t; from = j; }
                    }
                    total[i][k] = best + c[k].S; back[i][k] = from;
                }
            }
            int at = -1;
            for (int i = n - 1; i >= 0; --i)
            {
                if (cands[i].Count == 0) { at = -1; result[first + i] = '　'; continue; }
                if (at < 0) at = Array.IndexOf(total[i], total[i].Max());
                result[first + i] = book.Chars[cands[i][at].C];
                int from = back[i][at];
                if (from >= 0 && next[cands[i - 1][from].C].Contains(cands[i][at].C)) ++links;
                at = from;
            }
        }

        // Si muchas de las vecinas caen en su sitio de una serie, esta también. Manda la serie en la que caen más.
        void Complete()
        {
            var before = new Dictionary<int, char>(result);
            bool Linked(int i)
            {
                int a = book.Chars.IndexOf(before[first + i]), b = book.Chars.IndexOf(before[first + i + 1]);
                return a >= 0 && b >= 0 && a < book.Kanji && next[a].Contains(b);
            }
            for (int i = 0; i < n; ++i)
            {
                if (all[i] == null) continue;
                float best = 0;
                char put = before[first + i];
                bool inside = false, kanji = false, sure = false;
                for (int s = 0; s < series.Length; ++s)
                {
                    bool long_ = series[s].Length > 1000;
                    if (long_ && !sorted[i]) continue;
                    int near = long_ ? 30 : 12, lo = Math.Max(0, i - near), hi = Math.Min(n - 1, i + near);
                    var votes = Enumerable.Range(lo, hi - lo + 1).Where(j => all[j] != null && places[s].ContainsKey(before[first + j]))
                        .GroupBy(j => places[s][before[first + j]] - j).MaxBy(x => x.Count());
                    if (votes == null) continue;
                    int at = i + votes.Key, count = votes.Count();
                    if (at < 0 || at >= series[s].Length) continue;
                    int could = Enumerable.Range(lo, hi - lo + 1).Count(j => all[j] != null && j + votes.Key >= 0 && j + votes.Key < series[s].Length);
                    // En los kanji acertar varios con el mismo desfase por azar es casi imposible.
                    if (count < (long_ ? 4 : 6) || count < (long_ ? .1 : .3) * could) continue;
                    float support = count * count / (float)could;
                    if (support < best || support == best && series[s][at] != before[first + i]) continue;
                    (best, put, inside, kanji, sure) = (support, series[s][at], votes.Min() < i && votes.Max() > i, long_, count > .75f * could);
                }
                int c = book.Chars.IndexOf(put), now = book.Chars.IndexOf(before[first + i]);
                if (c == now) continue;
                // En el borde de la serie no se toca la que ya enlaza con una vecina.
                if (!inside && !kanji && (i > 0 && Linked(i - 1) || i + 1 < n && Linked(i))) continue;
                if (!(sure && inside && !kanji) && c >= 0 && plain[i][c] < plain[i][now] - (inside ? .5f : kanji ? .1f : .25f)) continue;
                result[first + i] = put;
            }
        }
    }

    /* La letra con los huecos cerrados rellenos. */
    static bool[] Solid(int w, int h, Func<int, int, bool> ink)
    {
        var m = new bool[w * h];
        Array.Fill(m, true);
        var todo = new Stack<(int X, int Y)>();
        for (int x = 0; x < w; ++x) { todo.Push((x, 0)); todo.Push((x, h - 1)); }
        for (int y = 0; y < h; ++y) { todo.Push((0, y)); todo.Push((w - 1, y)); }
        while (todo.TryPop(out var p))
        {
            if (p.X < 0 || p.Y < 0 || p.X >= w || p.Y >= h || !m[p.Y * w + p.X] || ink(p.X, p.Y)) continue;
            m[p.Y * w + p.X] = false;
            todo.Push((p.X + 1, p.Y)); todo.Push((p.X - 1, p.Y)); todo.Push((p.X, p.Y + 1)); todo.Push((p.X, p.Y - 1));
        }
        return m;
    }

    // El primer renglón es ancho y el último estrecho.
    static bool Uneven(bool[] m, GlyphBook.Box b, int width, int step)
    {
        int Row(int y) => m.AsSpan(y * width, width).Count(true);
        return Row(b.Y0) >= 2 * Row(b.Y1 - 1) && Row(b.Y0) * step >= .6f * (b.X1 - b.X0);
    }

    /* Triángulo macizo que apunta a la derecha: el cursor de los menús, que no es una letra. */
    static bool Arrow(bool[] m, int width, GlyphBook.Box b)
    {
        int h = b.Y1 - b.Y0, w = b.X1 - b.X0, ink = m.Count(x => x);
        if (h < 5 || w < 3 || w > h) return false;
        var rows = Enumerable.Range(b.Y0, h).Select(y => m.AsSpan(y * width + b.X0, w).IndexOf(false) is var e && e < 0 ? w : e).ToArray();
        int peak = Array.IndexOf(rows, w);
        return rows.Sum() == ink && rows.Min() > 0 && rows[0] <= 2 && rows[^1] <= 2 && Math.Abs(peak - (h - 1) / 2f) <= 1.5f
            && Enumerable.Range(1, h - 1).All(y => y <= peak ? rows[y] >= rows[y - 1] : rows[y] <= rows[y - 1]);
    }

    /* Renglón de la fuente: de dónde a dónde llegan casi todas las letras. */
    static (float, float) Span(GlyphBook.Box[] b)
    {
        var top = b.Select(x => x.Y0).Order().ToArray(); var bottom = b.Select(x => x.Y1).Order().ToArray();
        return (top[b.Length / 8], bottom[b.Length * 7 / 8]);
    }
}
