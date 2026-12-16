using System.Text.RegularExpressions;
using NMeCab.Specialized;

namespace AsobiGO;

record Morph(string Surface, string Pos, string Pos1, string Form, string Base, string Reading);

/* Una "palabra" para el estudiante: la raíz (verbo, nombre…) y lo que se le pega
 * (auxiliares, て, ば, いる…), que es lo que explica la conjugación. */
record Word(string Surface, string Reading, Morph Head, List<Morph> Tail)
{
    public bool HasKanji => Surface.Any(Japanese.IsKanji);
    public bool IsContent => Head.Pos is "名詞" or "動詞" or "形容詞" or "副詞" or "連体詞" or "感動詞"
                             && Head.Pos1 is not ("数" or "非自立" or "代名詞" or "接尾");
    public bool IsParticle => Head.Pos is "助詞" or "助動詞";
    /* Lo que se guarda en el vocabulario: todo menos partículas, auxiliares, números y signos. */
    public bool IsVocab => Head.Pos is "接続詞" || IsContent || Head.Pos == "名詞" && Head.Pos1 is "代名詞" or "非自立" && Head.Base is not ("ん" or "の");
}

static class Japanese
{
    static readonly MeCabIpaDicTagger tagger = MeCabIpaDicTagger.Create();

    public static bool IsKanji(char c) => c is >= '一' and <= '鿿' or '々';

    public static string ToHiragana(string s) =>
        new(s.Select(c => c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c).ToArray());

    static readonly Regex Slang = new("([そこど])(ー|う)(ゆ|ゆう|ゆー)(?![あ-んー])|([そこど])ーゆー|[あわ]は{2,}|は{3,}|やーい|いたっ(?=[！!。…]|$)");

    /* Escrituras coloquiales y risas que MeCab parte letra a letra (そーゆー = そういう, わははは) se separan antes. */
    public static List<Word> Analyze(string text)
    {
        var words = new List<Word>();
        int at = 0;
        // Un menú: cada opción por su lado. En kana y sin frase alrededor, MeCab parte いどう en い + どう.
        if (text.Contains('／'))
        {
            foreach (var item in text.Split('／').Select(t => t.Trim('　', ' ')))
            {
                if (words.Count > 0) words.Add(new Word("／", "／", new Morph("／", "記号", "一般", "*", "／", "／"), []));
                var hira = ToHiragana(item);
                if (item.Length > 1 && hira.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ー') && IsWord(item)) words.Add(new Word(item, hira, new Morph(item, "名詞", "一般", "*", item, hira), []));
                else if (item != "") words.AddRange(Analyze(item));
            }
            return words;
        }
        foreach (Match s in Slang.Matches(text))
        {
            Parse(text[at..s.Index], words);
            bool laugh = s.Value.EndsWith("はは") || s.Value is "いたっ" or "やーい";
            var normal = laugh ? s.Value : s.Value[0] + "ういう";
            words.Add(new Word(s.Value, normal, new Morph(s.Value, laugh ? "感動詞" : "連体詞", "*", laugh ? "*" : "基本形", normal, normal), []));
            at = s.Index + s.Length;
        }
        Parse(text[at..], words);
        return words;
    }

    /* Oraciones con verbo o adjetivo en las que nada va marcado con は, が o も: el japonés no dice quién.
     * Sin contar órdenes y peticiones, que se dirigen a quien escucha. */
    public static List<string> NoSubject(string text) => Regex.Split(text, "(?<=[。！？…])").Where(s =>
    {
        var words = Analyze(s);
        // 弱いヤツ: el adjetivo acompaña a un nombre, no es lo que se dice de alguien.
        return words.Where((w, i) => w.Head.Pos is "動詞" or "形容詞" && w.Head.Pos1 == "自立" && !(i + 1 < words.Count && words[i + 1].Head is { Pos: "名詞", Pos1: not "非自立" } n && n.Base is not "クセ")).Any()
            && !words.Any(w => w.Head is { Pos: "助詞", Base: "は" or "が" or "も" or "って" } || w.Head is { Pos: "助詞", Pos1: "終助詞", Base: "な" })
            && !words.SelectMany(w => w.Tail.Prepend(w.Head)).Any(m => m.Form.StartsWith("命令") || m.Base is "ましょ" or "くださる");
    }).ToList();

    // Si está en el diccionario; lo pone la ventana al abrirlo.
    public static Func<string, bool> IsWord = _ => false;

    static void Parse(string text, List<Word> words)
    {
        foreach (var n in tagger.Parse(text))
        {
            var m = new Morph(n.Surface, n.PartsOfSpeech ?? "", n.PartsOfSpeechSection1 ?? "", n.Inflection ?? "",
                              n.OriginalForm is null or "*" ? n.Surface : n.OriginalForm,
                              ToHiragana(string.IsNullOrEmpty(n.Reading) || n.Reading == "*" ? n.Surface : n.Reading));
            // 行ったり来たり es ir y venir (いく), no 行う.
            if (m is { Surface: "行っ", Base: "行う" } && text.Contains("行ったり来")) m = m with { Base = "行く", Reading = "いっ" };
            // Adjetivos en katakana (トロイ, ウザイ): MeCab los toma por nombres.
            if (m.Pos == "名詞" && m.Surface.Length > 2 && m.Surface[^1] == 'イ' && m.Surface.All(c => c is >= 'ァ' and <= 'ヺ' or 'ー')
                && tagger.Parse(ToHiragana(m.Surface)) is [{ PartsOfSpeech: "形容詞", Inflection: "基本形" } i])
                m = new Morph(m.Surface, "形容詞", i.PartsOfSpeechSection1 ?? "", "基本形", i.OriginalForm, ToHiragana(m.Surface));
            // っ al final (くせにっ！): solo es énfasis.
            if (m.Surface is "っ" or "ッ" && words.Count > 0 && words[^1].Head.Pos != "記号")
                words[^1] = words[^1] with { Surface = words[^1].Surface + m.Surface, Reading = words[^1].Reading + "っ" };
            else if (words.Count > 0 && words[^1] is { Tail.Count: 0, Head.Pos: "感動詞" } cry && m.Pos == "感動詞" && m.Surface[0] is 'わ' or 'ぁ' or 'あ' or 'ー')
            {
                var whole = cry.Surface + m.Surface;
                words[^1] = new Word(whole, ToHiragana(whole), cry.Head with { Surface = whole, Base = whole, Reading = ToHiragana(whole) }, []);
            }
            else if (words.Count > 0 && Attaches(words[^1], m))
            {
                var w = words[^1];
                w.Tail.Add(m);
                words[^1] = w with { Surface = w.Surface + m.Surface, Reading = w.Reading + m.Reading };
            }
            else words.Add(new Word(m.Surface, m.Reading, m, []));
        }
    }

    static bool Attaches(Word prev, Morph m)
    {
        var last = prev.Tail.Count > 0 ? prev.Tail[^1] : prev.Head;
        bool verbal = prev.Head.Pos is "動詞" or "形容詞" || prev.Head.Pos1 == "形容動詞語幹" || prev.Head.Pos == "助動詞";
        if (m.Pos == "助動詞") return verbal || prev.Head.Pos == "名詞" && m.Base is "だ" or "です";
        if (m.Pos == "助詞" && m.Pos1 == "接続助詞" && m.Base is "て" or "で" or "ば" or "ちゃ" or "じゃ" || m.Pos == "助詞" && m.Base is "たり" or "だり") return verbal;
        if (m.Pos == "動詞" && m.Pos1 is "非自立" or "接尾") return verbal;
        if (m.Pos == "形容詞" && m.Pos1 is "非自立" or "接尾") return verbal;
        if (m.Pos == "動詞" && m.Base is "する" or "できる") return prev.Head.Pos1 == "サ変接続" && prev.Tail.Count == 0;
        if (m.Pos == "名詞" && m.Pos1 == "接尾" && last.Pos == "名詞") return true;
        return false;
    }

    static readonly Dictionary<string, string> PosEs = new()
    {
        ["名詞"] = "sustantivo", ["動詞"] = "verbo", ["形容詞"] = "adjetivo -i", ["副詞"] = "adverbio",
        ["助詞"] = "partícula", ["助動詞"] = "auxiliar", ["連体詞"] = "adnominal", ["接続詞"] = "conjunción",
        ["感動詞"] = "interjección", ["記号"] = "signo", ["接頭詞"] = "prefijo", ["フィラー"] = "muletilla",
    };

    /* En español, que es como se guarda en el vocabulario; se traduce al mostrarlo. */
    public static string Kind(Morph m) => m.Pos1 switch
    {
        "形容動詞語幹" => "adjetivo -na",
        "固有名詞" => "nombre propio",
        "代名詞" => "pronombre",
        "サ変接続" => "sustantivo (+する = verbo)",
        _ => PosEs.GetValueOrDefault(m.Pos, m.Pos),
    };

    static readonly Dictionary<string, string> FormEs = new()
    {
        ["基本形"] = "forma de diccionario",
        ["未然形"] = "base negativa (未然形)",
        ["未然ウ接続"] = "base volitiva",
        ["未然ヌ接続"] = "base negativa (ぬ)",
        ["未然レル接続"] = "base pasiva",
        ["連用形"] = "forma continuativa (連用形, la raíz de ～ます)",
        ["連用タ接続"] = "base de pasado / forma て",
        ["連用テ接続"] = "base de forma て",
        ["連用ゴザイ接続"] = "base cortés (ございます)",
        ["仮定形"] = "base condicional (仮定形)",
        ["仮定縮約１"] = "condicional contraído (coloquial)",
        ["命令ｅ"] = "imperativo", ["命令ｒｏ"] = "imperativo", ["命令ｙｏ"] = "imperativo", ["命令ｉ"] = "imperativo",
        ["体言接続"] = "forma ante sustantivo",
        ["音便基本形"] = "forma de diccionario (eufónica)",
        ["ガル接続"] = "raíz (＋がる)",
    };

    static readonly Dictionary<string, string> AuxEs = new()
    {
        ["ない"] = "negación: «no …»",
        ["たら"] = "condicional ～たら: «si …», «cuando …»",
        ["ぬ"] = "negación (antigua o formal)",
        ["ん"] = "negación (coloquial, = ない)",
        ["た"] = "pasado (o acción terminada)",
        ["だ"] = "cópula «es/está» (o pasado tras ん/い)",
        ["ます"] = "forma cortés",
        ["です"] = "cópula cortés «es/está»",
        ["たい"] = "deseo: «querer …»",
        ["れる"] = "pasiva o potencial",
        ["られる"] = "pasiva o potencial",
        ["せる"] = "causativa: «hacer que …»",
        ["させる"] = "causativa: «hacer que …»",
        ["う"] = "volitivo: «vamos a …», «creo que …»",
        ["よう"] = "volitivo: «vamos a …»",
        ["まい"] = "negativo volitivo: «no voy a …»",
        ["らしい"] = "«parece que», «según dicen»",
        ["そうだ"] = "«parece que …»",
        ["ようだ"] = "«parece que …», «como si …»",
        ["て"] = "forma て: une acciones («y …») o pide algo",
        ["で"] = "forma て: une acciones («y …»)",
        ["ば"] = "condicional: «si …»", ["たり"] = "«hacer cosas como…»", ["だり"] = "«hacer cosas como…»",
        ["ちゃ"] = "contracción de ては: «si … (mal)», «no debes …»",
        ["じゃ"] = "contracción de では",
        ["いる"] = "～ている: acción en curso o estado resultante",
        ["しまう"] = "～てしまう: acción completa o sin querer",
        ["ちゃう"] = "～ちゃう: = てしまう (coloquial)",
        ["やる"] = "～てやる: hacer algo por alguien / a alguien (coloquial)",
        ["あげる"] = "～てあげる: hacer algo por alguien",
        ["くれる"] = "～てくれる: alguien hace algo por mí",
        ["もらう"] = "～てもらう: conseguir que alguien haga algo",
        ["おく"] = "～ておく: hacer de antemano",
        ["みる"] = "～てみる: intentar, probar a hacer",
        ["いく"] = "～ていく: ir haciendo, alejarse",
        ["くる"] = "～てくる: venir haciendo, empezar a",
        ["ある"] = "～てある: estado dejado a propósito",
        ["する"] = "する: convierte el sustantivo en verbo «hacer …»",
        ["できる"] = "できる: «poder hacer …»",
        ["がる"] = "～がる: mostrar señales de …",
        ["すぎる"] = "～すぎる: demasiado",
        ["やすい"] = "～やすい: fácil de …",
        ["にくい"] = "～にくい: difícil de …",
        ["そう"] = "～そう: parece …",
        ["じゃん"] = "«¿no?», «¡si es que…!» (coloquial de じゃない)", ["や"] = "cópula del dialecto de Kansai (= だ)", ["なり"] = "cópula clásica «ser»",
        ["みたい"] = "«parece», «como»", ["とる"] = "～とる: = ている (dialectal)", ["とく"] = "～とく: = ておく, hacer de antemano (coloquial)", ["てる"] = "～てる: = ている, acción en curso o estado",
        ["ら"] = "plural (coloquial)", ["たち"] = "plural (personas)", ["さん"] = "tratamiento respetuoso",
        ["くん"] = "tratamiento (chicos)", ["ちゃん"] = "tratamiento cariñoso", ["様"] = "tratamiento muy respetuoso",
    };

    static readonly Dictionary<string, string> ParticleEs = new()
    {
        ["は"] = "tema de la frase", ["が"] = "sujeto (o «pero»)", ["を"] = "objeto directo",
        ["に"] = "destino, momento u objeto indirecto", ["へ"] = "dirección «hacia»", ["で"] = "lugar de la acción o medio",
        ["と"] = "«con», «y» o cita", ["も"] = "«también», «incluso»",
        ["か"] = "pregunta", ["ね"] = "«¿verdad?», busca acuerdo", ["よ"] = "afirma o informa con énfasis",
        ["から"] = "«desde» o «porque»", ["まで"] = "«hasta»", ["より"] = "«que» (comparación)", ["や"] = "«y» (lista abierta)",
        ["って"] = "cita o tema (coloquial)", ["けど"] = "«pero»", ["けれど"] = "«pero»", ["のに"] = "«aunque», «y eso que»",
        ["ぞ"] = "énfasis (masculino)", ["ぜ"] = "énfasis (masculino)", ["な"] = "exclamación o prohibición",
        ["わ"] = "énfasis suave", ["さ"] = "relleno, énfasis", ["ばかり"] = "«solo», «nada más que»",
        ["だけ"] = "«solo»", ["しか"] = "«solo» (con negación)", ["くらい"] = "«aproximadamente», «al menos»",
        ["ぐらい"] = "«aproximadamente», «al menos»", ["など"] = "«etcétera», «cosas como»", ["ほど"] = "«tanto como»",
        ["なら"] = "«si se trata de»", ["でも"] = "«incluso», «o algo así»", ["かな"] = "«me pregunto si…»",
        ["じゃん"] = "«¿no?» (coloquial)", ["し"] = "«y además»", ["ばっか"] = "«solo», «nada más que» (coloquial de ばかり)",
        ["なんか"] = "«cosas como…», quita importancia (coloquial)", ["なんて"] = "«cosas como…», sorpresa o desprecio", ["っていう"] = "«que dice/se llama…» (coloquial de という)",
        ["という"] = "«que se llama…», «que dice…»", ["ても"] = "«aunque», «por mucho que»", ["て"] = "forma て: une acciones («y …») o pide algo", ["ながら"] = "«mientras»", ["とか"] = "«cosas como…, o…»",
        ["だって"] = "«incluso», «hasta»; cita (coloquial)", ["こそ"] = "«precisamente», énfasis", ["さえ"] = "«incluso», «con solo»", ["すら"] = "«ni siquiera»", ["かい"] = "pregunta (masculino, amable)",
        ["かしら"] = "«me pregunto si…» (femenino)", ["ねえ"] = "«¿verdad?», busca acuerdo", ["なあ"] = "exclamación o reflexión", ["のみ"] = "«solo» (formal)", ["ので"] = "«porque», «como»",
        ["ものの"] = "«aunque»", ["として"] = "«como», en calidad de", ["について"] = "«sobre», «acerca de»", ["によって"] = "«según», «por medio de»", ["に対して"] = "«hacia», «frente a»",
        ["ば"] = "condicional: «si …»", ["たり"] = "«hacer cosas como…»", ["ずつ"] = "«de … en …», «cada uno»", ["きり"] = "«solo», «desde que»", ["まま"] = "«tal como está»", ["ちゃ"] = "contracción de ては", ["じゃ"] = "contracción de では",
        ["っけ"] = "«¿cómo era…?» (al recordar)", ["ってば"] = "insistencia: «¡que te digo que…!»", ["だの"] = "«que si… que si…»", ["やら"] = "«y cosas así», duda", ["とも"] = "«aunque»; «¡claro que…!»",
        ["もん"] = "«es que…» (justificación, coloquial)", ["の"] = "posesión «de», nominaliza o pregunta suave al final",
    };

    /* Significado de una partícula o un auxiliar suelto; vacío si no está en la lista. */
    public static string Gloss(Morph m) => T((m.Pos == "助詞" ? ParticleEs : AuxEs).GetValueOrDefault(m.Base, ""));

    /* Una línea por pieza: qué es la raíz y qué aporta cada añadido. */
    public static List<string> Explain(Word w)
    {
        var lines = new List<string>();
        var h = w.Head;
        if (h.Pos == "助詞") return lines;
        var form = FormEs.GetValueOrDefault(h.Form, h.Form == "*" ? "" : h.Form);
        lines.Add($"{h.Base}: {T(Kind(h))}" + (form != "" && (w.Tail.Count > 0 || h.Form != "基本形") ? T(", en {0}", T(form)) : ""));
        foreach (var t in w.Tail)
        {
            var key = t.Base;
            if (key == "だ" && t.Surface is "だ" or "で" && h.Pos == "動詞") key = "た";
            if (key == "た" && t.Form == "仮定形") key = "たら";
            var what = AuxEs.GetValueOrDefault(key, Kind(t));
            var tf = FormEs.GetValueOrDefault(t.Form, "");
            lines.Add($"＋{t.Surface}" + (t.Surface != t.Base ? $" ({t.Base})" : "") + $": {T(what)}" +
                      (tf != "" && t.Form != "基本形" && t != w.Tail[^1] ? T(", en {0}", T(tf)) : ""));
        }
        return lines;
    }
}
