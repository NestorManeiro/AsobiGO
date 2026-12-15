using System.Text;

namespace AsobiGO;

// Romaji (Hepburn y variantes comunes) a hiragana; null si la palabra no es romaji.
static class Romaji
{
    static readonly Dictionary<string, string> kana = Build();

    static Dictionary<string, string> Build()
    {
        var d = new Dictionary<string, string>();
        void Row(string c, string k) { for (int i = 0; i < 5; ++i) if (k[i] != '-') d[c + "aiueo"[i]] = k[i].ToString(); }
        Row("", "あいうえお"); Row("k", "かきくけこ"); Row("s", "さしすせそ"); Row("t", "たちつてと"); Row("n", "なにぬねの");
        Row("h", "はひふへほ"); Row("m", "まみむめも"); Row("y", "や-ゆ-よ"); Row("r", "らりるれろ"); Row("w", "わ---を");
        Row("g", "がぎぐげご"); Row("z", "ざじずぜぞ"); Row("d", "だぢづでど"); Row("b", "ばびぶべぼ"); Row("p", "ぱぴぷぺぽ");
        d["shi"] = "し"; d["chi"] = "ち"; d["tsu"] = "つ"; d["fu"] = "ふ"; d["ji"] = "じ";
        foreach (var (c, k) in new[] { ("ky", "き"), ("sh", "し"), ("sy", "し"), ("ch", "ち"), ("ty", "ち"), ("ny", "に"), ("hy", "ひ"), ("my", "み"), ("ry", "り"), ("gy", "ぎ"), ("j", "じ"), ("jy", "じ"), ("by", "び"), ("py", "ぴ") })
            foreach (var (v, y) in new[] { ("a", "ゃ"), ("u", "ゅ"), ("o", "ょ") }) d[c + v] = k + y;
        return d;
    }

    public static string? ToKana(string word)
    {
        word = word.ToLowerInvariant().Replace("ā", "aa").Replace("ū", "uu").Replace("ō", "ou");
        var s = new StringBuilder();
        for (int i = 0; i < word.Length;)
        {
            int n = Math.Min(3, word.Length - i);
            while (n > 0 && !kana.ContainsKey(word.Substring(i, n))) --n;
            if (n > 0) { s.Append(kana[word.Substring(i, n)]); i += n; }
            else if (word[i] == 'n') { s.Append('ん'); ++i; }
            else if (i + 1 < word.Length && word[i] == word[i + 1]) { s.Append('っ'); ++i; }
            else return null;
        }
        return s.ToString();
    }
}