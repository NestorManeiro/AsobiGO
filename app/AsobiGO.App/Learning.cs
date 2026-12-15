using System.Text.Json;
using System.Text.RegularExpressions;

namespace AsobiGO;

record GrammarPoint(string Name, int N, string Es);

/* Puntos gramaticales de la frase: patrones de data/grammar.json sobre el texto
 * y, para lo que el texto solo no distingue, las piezas de MeCab. */
static class Grammar
{
    record Pattern(string P, string Name, int N, string Es);

    static readonly List<(Regex Re, GrammarPoint Point)> patterns =
        JsonSerializer.Deserialize<List<Pattern>>(File.ReadAllText(Paths.Asset("data", "grammar.json")),
                                                  new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!
            .Select(p => (new Regex(p.P), new GrammarPoint(p.Name, p.N, p.Es))).ToList();

    public static List<GrammarPoint> Detect(string text, List<Word> words)
    {
        var found = patterns.Where(p => p.Re.IsMatch(text)).Select(p => p.Point).ToList();
        foreach (var m in words.SelectMany(w => w.Tail))
        {
            if (m.Base is "れる" or "られる")
                found.Add(new GrammarPoint("pasiva / potencial 〜れる・〜られる", 4, "«ser …» (pasiva), «poder …» o respeto hacia quien actúa"));
            else if (m.Base is "せる" or "させる")
                found.Add(new GrammarPoint("causativa 〜せる・〜させる", 4, "«hacer que alguien …» o «dejar que …»"));
            else if (m.Base == "そう" || m.Surface.StartsWith("そう") && m.Pos == "名詞")
                found.Add(new GrammarPoint("〜そう", 4, "«parece que …» por el aspecto"));
        }
        var all = words.SelectMany(w => w.Tail.Prepend(w.Head)).ToList();
        for (int i = 0; i < all.Count; ++i)
        {
            var m = all[i];
            if (m.Pos == "名詞" && m.Pos1 == "非自立" && m.Base is "ん" or "の" && i + 1 < all.Count && all[i + 1].Base is "だ" or "です" or "じゃ")
                found.Add(new GrammarPoint("〜んだ / 〜のだ", 4, "explicación o énfasis: «es que…»"));
            else if (m.Pos == "助動詞" && m.Base == "たい")
                found.Add(new GrammarPoint("〜たい", 5, "deseo: «quiero…»"));
            else if (m.Pos == "助動詞" && m.Base is "ぬ" or "ん" && i > 0 && all[i - 1].Pos == "動詞")
                found.Add(new GrammarPoint("〜ぬ / 〜ん (negación)", 2, "= ない: solemne o antiguo con ぬ, coloquial con ん"));
        }
        if (found.Any(p => p.Name == "〜ばいい")) found.RemoveAll(p => p.Name == "〜ば");
        return found.DistinctBy(p => p.Name).OrderByDescending(p => p.N).ToList();
    }
}

/* Guion del juego (texto local, nunca se distribuye) para sacar ejemplos reales. */
sealed class Script
{
    readonly string[] lines;

    public Script(string path) =>
        lines = File.Exists(path)
            ? File.ReadLines(path).Select(l => l.Trim('□', ' ').Replace('?', '？').Replace('!', '！')).Where(l => l.Length >= 4 && !l.Contains('□')).Distinct().ToArray()
            : [];

    public bool Loaded => lines.Length > 0;

    /* Busca por la raíz: en verbos y adjetivos quita la terminación para encontrar las formas conjugadas. */
    public (int Count, List<string> Examples) Find(Word w, string current)
    {
        var key = w.Head.Base;
        if (w.Head.Pos is "動詞" or "形容詞" && key.Length >= 2) key = key[..^1];
        if (key.Length == 1 && !Japanese.IsKanji(key[0])) return (0, []);
        var hits = lines.Where(l => l.Contains(key) && !l.Contains(current) && !current.Contains(l)).ToList();
        return (hits.Count, hits.Where(l => l.Length <= 40).OrderBy(l => l.Length).Take(3).ToList());
    }
}
