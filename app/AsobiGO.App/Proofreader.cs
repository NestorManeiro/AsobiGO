using NMeCab;
using NMeCab.Specialized;

namespace AsobiGO;

/* Decide los kanji dudosos por el contexto: en cada frase prueba las letras parecidas y solo cambia la que no
 * forma ninguna palabra del diccionario por otra que sí. Las letras dudosas viajan dentro del texto como caracteres de uso privado, uno por letra. */
sealed class Proofreader
{
    const char First = '\uE000';
    const int Max = 6400, Window = 14, Pairs = 8;
    const double Weight = 30000, Limit = 5000;

    sealed class Letter(int index, string chars, float[] scores, int now)
    {
        public readonly int Index = index;
        public readonly string Chars = chars;
        public readonly float[] Scores = scores;
        public readonly double[] Cost = new double[chars.Length];
        public readonly int[] Words = new int[chars.Length]; // frases en las que cada opción forma palabra
        public int Now = now, Tries;
    }

    static readonly Lazy<MeCabIpaDicTagger> tagger = new(() => MeCabIpaDicTagger.Create());
    readonly List<Letter> letters = [];
    readonly HashSet<string> seen = [];
    readonly LearnedFont font;

    /* La tabla de la fuente con las letras dudosas marcadas. */
    public Dictionary<int, string> Table { get; }

    public Proofreader(LearnedFont font)
    {
        this.font = font;
        Table = new(font.Table);
        foreach (var (i, d) in font.Doubts)
        {
            // Si alguien la ha corregido a mano con otra letra, no se toca.
            int now = font.Table.TryGetValue(i, out var c) && c.Length == 1 ? d.Chars.IndexOf(c[0]) : -1;
            if (now < 0 || letters.Count == Max) continue;
            Table[i] = ((char)(First + letters.Count)).ToString();
            letters.Add(new(i, d.Chars, d.Scores, now));
        }
        // Dos letras sueltas y seguidas en una fuente de kana suelen ser los dos kanji de una palabra (太郎).
        for (int i = 0; i + 1 < letters.Count; ++i)
        {
            Letter a = letters[i], b = letters[i + 1];
            if (b.Index != a.Index + 1 || Kanji(a.Chars[a.Now]) || Kanji(b.Chars[b.Now])) continue;
            var words = (from x in Enumerable.Range(0, a.Chars.Length) where Kanji(a.Chars[x])
                         from y in Enumerable.Range(0, b.Chars.Length) where Kanji(b.Chars[y])
                         let like = a.Scores[x] + b.Scores[y] where like > a.Scores[a.Now] + b.Scores[b.Now] + .2f
                         orderby like descending select (x, y)).Where(w => Try([a.Chars[w.x], b.Chars[w.y]], 0).Word).Take(1).ToArray();
            if (words.Length == 0) continue;
            (a.Now, b.Now) = words[0];
            foreach (var l in (Letter[])[a, b]) { l.Words[l.Now] = 2; font.Table[l.Index] = l.Chars[l.Now].ToString(); }
        }
    }

    Letter? At(char c) => c >= First && c - First < letters.Count ? letters[c - First] : null;

    public string Resolve(string text) => letters.Count == 0 ? text : string.Concat(text.Select(c => At(c) is { } l ? l.Chars[l.Now] : c));

    /* Hay juegos que pintan las líneas del final al principio: las frases empezarían por lo que solo puede ir detrás. */
    public bool Backwards => votes > 0;
    int votes;

    public string Order(string text)
    {
        var back = string.Concat(text.Reverse());
        var clear = Resolve(text).Trim('　');
        if (clear.Length < 2) return Backwards ? back : text;
        bool first = Late(clear[0]), last = Late(clear[^1]);
        if (first && !last) ++votes;
        else if (last && !first) --votes;
        // Con signos en las dos puntas, la que se entienda mejor; solo para esta frase.
        else if (first && votes == 0)
        {
            double a = Try(clear.ToCharArray(), 0).Cost, b = Try(clear.Reverse().ToArray(), 0).Cost;
            return b < .85 * a ? back : text;
        }
        votes = Math.Clamp(votes, -5, 5);
        return Backwards ? back : text;
    }

    static bool Late(char c) => "。、！？」』）ーっゃゅょぁぃぅぇぉッャュョァィゥェォん".Contains(c);

    /* Aprende de una frase terminada. Devuelve si ha cambiado alguna letra. */
    public bool Learn(string text)
    {
        if (!text.Any(c => At(c) != null) || !seen.Add(text)) return false;
        bool changed = false;
        for (int p = 0; p < text.Length; ++p)
        {
            // Con dos frases en las que ya forma palabra, o ocho sin aclararlo, no se le da más vueltas.
            if (At(text[p]) is not { } l || l.Words[l.Now] >= 2 || l.Tries >= 8) continue;
            int a = p, b = p + 1;
            while (a > 0 && p - a < Window && !Ends(text[a - 1])) --a;
            while (b < text.Length && b - p < Window && !Ends(text[b])) ++b;
            if (b - a < 2) continue;
            ++l.Tries;
            var chars = Resolve(text[a..b]).ToCharArray();
            // Dos dudosas seguidas se deciden a la vez.
            var next = p + 1 < b && At(text[p + 1]) is { } r && r != l ? (r, p + 1 - a) : p > a && At(text[p - 1]) is { } q && q != l ? (q, p - 1 - a) : default((Letter L, int At)?);
            var cost = new double[l.Chars.Length];
            var word = new bool[l.Chars.Length];
            for (int k = 0; k < cost.Length; ++k)
            {
                chars[p - a] = l.Chars[k];
                (cost[k], word[k]) = Try(chars, p - a);
                if (next is not { } other) continue;
                char old = chars[other.Item2];
                for (int j = 0; j < Math.Min(Pairs, other.Item1.Chars.Length); ++j)
                {
                    if (j == other.Item1.Now) continue;
                    chars[other.Item2] = other.Item1.Chars[j];
                    var (c, w) = Try(chars, p - a);
                    c += Weight * Math.Max(0, other.Item1.Scores[other.Item1.Now] - other.Item1.Scores[j]);
                    if (w && !word[k] || w == word[k] && c < cost[k]) (cost[k], word[k]) = (c, w);
                }
                chars[other.Item2] = old;
            }
            double now = cost[l.Now];
            for (int k = 0; k < cost.Length; ++k)
            {
                l.Cost[k] += Math.Clamp(cost[k] - now, -Limit, Limit);
                if (word[k]) ++l.Words[k];
            }
            int need = 2 * l.Words[l.Now] + 1;
            var better = Enumerable.Range(0, cost.Length).Where(k => l.Words[k] >= need).ToArray();
            if (better.Length == 0) continue;
            int best = better.MinBy(k => l.Cost[k] - Weight * l.Scores[k] - Limit * l.Words[k]);
            l.Now = best;
            font.Table[l.Index] = l.Chars[best].ToString();
            changed = true;
        }
        return changed;
    }

    static bool Kanji(char c) => c is >= '一' and <= '龥';

    static bool Ends(char c) => "。！？…　 「」『』（）、".Contains(c);

    /* Lo que le cuesta al analizador la frase, y si la letra de ese sitio cae dentro de una palabra conocida. */
    static (double Cost, bool Word) Try(char[] text, int at)
    {
        var nodes = tagger.Value.Parse(new string(text));
        bool word = false;
        int end = 0;
        foreach (var n in nodes)
        {
            end += n.Surface.Length;
            if (end <= at) continue;
            word = n.Surface.Length > 1 && n.Stat == MeCabNodeStat.Nor;
            break;
        }
        return (nodes.Length == 0 ? 0 : nodes[^1].Cost, word);
    }
}
