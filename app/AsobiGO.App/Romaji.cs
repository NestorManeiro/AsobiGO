using System.Text;

namespace AsobiGO;

// Romaji (Hepburn y variantes comunes) a hiragana y al revés.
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

    static readonly Dictionary<string, string> latin = Reverse();

    static Dictionary<string, string> Reverse()
    {
        var d = new Dictionary<string, string>
        {
            ["し"] = "shi", ["ち"] = "chi", ["つ"] = "tsu", ["ふ"] = "fu", ["じ"] = "ji", ["ぢ"] = "ji", ["づ"] = "zu", ["を"] = "o", ["ゔ"] = "vu",
            ["ぢゃ"] = "ja", ["ぢゅ"] = "ju", ["ぢょ"] = "jo", ["てぃ"] = "ti", ["でぃ"] = "di", ["とぅ"] = "tu", ["どぅ"] = "du", ["でゅ"] = "dyu", ["うぃ"] = "wi", ["うぇ"] = "we", ["うぉ"] = "wo",
            ["しぇ"] = "she", ["じぇ"] = "je", ["ちぇ"] = "che", ["ふぁ"] = "fa", ["ふぃ"] = "fi", ["ふぇ"] = "fe", ["ふぉ"] = "fo", ["つぁ"] = "tsa", ["つぇ"] = "tse", ["つぉ"] = "tso",
            ["ゔぁ"] = "va", ["ゔぃ"] = "vi", ["ゔぇ"] = "ve", ["ゔぉ"] = "vo", ["いぇ"] = "ye",
            ["ぁ"] = "a", ["ぃ"] = "i", ["ぅ"] = "u", ["ぇ"] = "e", ["ぉ"] = "o", ["ゃ"] = "ya", ["ゅ"] = "yu", ["ょ"] = "yo", ["ゎ"] = "wa",
            ["、"] = ",", ["。"] = ".", ["！"] = "!", ["？"] = "?", ["「"] = "\"", ["」"] = "\"", ["『"] = "\"", ["』"] = "\"", ["・"] = " ", ["　"] = " ", ["〜"] = "~", ["～"] = "~", ["（"] = "(", ["）"] = ")",
        };
        foreach (var (r, k) in kana) d.TryAdd(k, r);
        return d;
    }

    // Letra a letra, como se escribiría en un teclado: とうきょう = toukyou, コーヒー = koohii.
    public static string FromKana(string text)
    {
        text = Japanese.ToHiragana(text);
        var s = new StringBuilder();
        bool twice = false;
        for (int i = 0; i < text.Length; ++i)
        {
            char c = text[i];
            if (c == 'っ') { twice = true; continue; }
            string r;
            if (c == 'ん') r = i + 1 < text.Length && "あいうえおやゆよ".Contains(text[i + 1]) ? "n'" : "n";
            else if (c == 'ー') r = s.Length > 0 && "aiueo".Contains(s[^1]) ? s[^1].ToString() : "";
            else if (i + 1 < text.Length && latin.TryGetValue(text.Substring(i, 2), out var two)) { r = two; ++i; }
            else r = latin.GetValueOrDefault(c.ToString(), c.ToString());
            if (twice && r != "" && char.IsAsciiLetter(r[0]) && !"aiueon".Contains(r[0])) s.Append(r.StartsWith("ch") ? 't' : r[0]);
            twice = false;
            s.Append(r);
        }
        return s.ToString();
    }

    // は y へ suenan «wa» y «e» como partículas y al final de こんにちは, では, または…
    static string Spoken(string reading, string pos) =>
        pos == "助詞" && reading == "へ" ? "え"
        : pos is "助詞" or "接続詞" or "感動詞" && reading.EndsWith('は') && !reading.EndsWith("はは") ? reading[..^1] + "わ" : reading;

    // «desu» y «da» van aparte cuando siguen a un nombre.
    public static string Of(Word w) => FromKana(string.Concat(w.Tail.Prepend(w.Head).Select(m =>
        (m != w.Head && m.Base is "だ" or "です" && w.Head.Pos == "名詞" && w.Head.Surface != "ん" ? " " : "") + Spoken(m.Reading, m.Pos))));

    public static string OfLemma(string reading, string kind) =>
        FromKana(Spoken(reading, kind switch { "conjunción" => "接続詞", "interjección" => "感動詞", _ => "" }));

    // La frase entera, con espacios entre palabras.
    public static string Of(string text)
    {
        var s = new StringBuilder();
        bool open = true;
        foreach (var w in Japanese.Analyze(text))
        {
            bool opens = w.Surface[^1] is '「' or '『' or '（';
            if (!open && (opens || w.Head.Pos != "記号")) s.Append(' ');
            s.Append(Of(w));
            open = opens;
        }
        return System.Text.RegularExpressions.Regex.Replace(s.ToString(), @"\s+", " ").Trim();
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
            else if (i + 1 < word.Length && (word[i] == word[i + 1] || word[i] == 't' && word[i + 1] == 'c')) { s.Append('っ'); ++i; }
            else return null;
        }
        return s.ToString();
    }
}