using System.Text.Json;
using System.Text.RegularExpressions;

namespace AsobiGO;

record Example(string Ja, string Reading, string Meaning);

/* Explicaciones con la IA de config.json, en el idioma de la app. Todo queda en caché para no repetir. */
sealed class Tutor(Store store, string game)
{
    static string Teacher => En ? """
        You are a Japanese teacher for English speakers who are learning by playing a video game.
        The text may contain a misread character; if it is obvious, correct it silently.
        Write in English, clearly and briefly. Never use romaji: in explanations, write Japanese in its normal spelling followed by its reading in hiragana in parentheses, like 今日 (きょう).
        Reply only with a valid JSON object, with no text around it.
        """ : """
        Eres profesor de japonés para hispanohablantes que aprenden jugando a un videojuego.
        El texto puede tener algún carácter mal reconocido; si es evidente, corrígelo en silencio.
        Escribe en español de España, claro y breve. Escribe el japonés con su lectura en hiragana entre paréntesis.
        Responde solo con un objeto JSON válido, sin texto alrededor.
        """;

    public async Task<(string Translation, string Explanation)> Explain(string text)
    {
        if (store.Cached(text) is { } hit) return hit;
        var json = await Ask($"frase|{text}", En ? $$"""
            Game: {{game}}
            Sentence: {{text}}
            Return {"translation": "...", "explanation": "..."}.
            "translation": a natural English translation, true to the character's tone.
            "explanation": in English, 3 to 6 short lines separated by \n with the grammar needed to understand the sentence:
            conjugations (which form it is and how it is built), particles and nuances (register, who is speaking, set expressions).
            Put readings in hiragana, as in 今日 (きょう) or 一緒 (いっしょ). Do not write romaji such as "kyō" or "issho".
            """ : $$"""
            Juego: {{game}}
            Frase: {{text}}
            Devuelve {"traduccion": "...", "explicacion": "..."}.
            "traduccion": traducción natural y fiel al tono del personaje.
            "explicacion": entre 3 y 6 líneas cortas separadas por \n con la gramática necesaria para entender la frase:
            conjugaciones (qué forma es y cómo se construye), partículas y matices (registro, quién habla, expresiones hechas).
            """, Translation, cache: false);
        var result = (Str(json, Translation), Str(json, Explanation));
        store.Cache(text, result.Item1, result.Item2);
        return result;
    }

    public async Task<(string Explanation, List<Example> Examples)> GrammarPoint(string point, string phrase)
    {
        var json = await Ask($"gramatica|{point}", En ? $$"""
            Grammar point: {{point}}
            Sentence from the game where it appears: {{phrase}}
            Return {"explanation": "...", "examples": [{"ja": "...", "reading": "ひらがな", "en": "..."}]}.
            "explanation": in English, 2 to 4 lines separated by \n: what it means, how it is formed (which verb form it attaches to) and its register. Readings in hiragana, as in 食べる (たべる), not romaji.
            "examples": 3 short, natural, simple Japanese sentences that use it, in normal Japanese spelling ("ja", without parentheses), with their full reading in hiragana, never romaji ("reading"), and their English translation ("en").
            """ : $$"""
            Punto gramatical: {{point}}
            Frase del juego donde aparece: {{phrase}}
            Devuelve {"explicacion": "...", "ejemplos": [{"ja": "...", "lectura": "...", "es": "..."}]}.
            "explicacion": 2 a 4 líneas separadas por \n: qué significa, cómo se forma (con qué forma del verbo se une) y su registro.
            "ejemplos": 3 frases cortas y naturales de nivel sencillo que lo usen, con su lectura completa en hiragana y su traducción.
            """, Explanation);
        return (Str(json, Explanation), Examples(json));
    }

    public async Task<List<Example>> WordExamples(string word, string reading, string meaning)
    {
        var json = await Ask($"palabra|{word}|{reading}", En ? $$"""
            Word: {{word}} ({{reading}}), meaning: {{meaning}}
            Return {"examples": [{"ja": "...", "reading": "ひらがな", "en": "..."}]} with 3 short, natural, simple Japanese sentences
            that use that word in different contexts, in normal Japanese spelling ("ja", without parentheses), with their full reading in hiragana, never romaji ("reading"), and their English translation ("en").
            """ : $$"""
            Palabra: {{word}} ({{reading}}), significado: {{meaning}}
            Devuelve {"ejemplos": [{"ja": "...", "lectura": "...", "es": "..."}]} con 3 frases cortas y naturales,
            de nivel sencillo, que usen esa palabra en contextos distintos, con su lectura completa en hiragana y su traducción.
            """, En ? "examples" : "ejemplos");
        return Examples(json);
    }

    // Campos de las respuestas.
    static string Translation => En ? "translation" : "traduccion";
    static string Explanation => En ? "explanation" : "explicacion";

    static List<Example> Examples(JsonElement json) =>
        json.TryGetProperty(En ? "examples" : "ejemplos", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => Example(Str(e, "ja"), Str(e, En ? "en" : "es"))).ToList()
            : [];

    // La lectura la pone el analizador: los modelos pequeños la dan a veces en romaji, mal o metida en la frase.
    static Example Example(string ja, string meaning)
    {
        ja = Regex.Replace(ja, @"\s*[(（][^)）]*[)）]", "").Trim();
        return new Example(ja, string.Concat(Japanese.Analyze(ja).SelectMany(w => w.Tail.Prepend(w.Head)).Select(m => m.Reading)), meaning);
    }

    static string Str(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? ""
        : v.ValueKind == JsonValueKind.Array ? string.Join("\n", v.EnumerateArray()) : v.ToString();

    // Conversación libre: el alumno escribe en romaji, kana o su idioma.
    public Task<string> Chat(List<Turn> turns, string phrase, string facts) => Ai.Ask(AiConfig.Current, En ? $"""
        You are a Japanese teacher for English speakers who are learning by playing "{game}".
        The student asks you about words, sentences, kanji or grammar. They may write Japanese in romaji, kana or kanji, and with typos.
        Reply in English, clearly and briefly (8 lines at most), in plain text without Markdown.
        When they ask about a word or sentence, write it in Japanese with its reading in hiragana (not romaji), say what it means and when it is used, and give a short translated example.
        If you are not sure about something, say so.
        {(phrase == "" ? "" : $"Last sentence seen in the game, in case they ask about it: {phrase}")}
        {(facts == "" ? "" : $"Dictionary data for this question (correct readings and meanings; use what is relevant and ignore the rest):\n{facts}")}
        """ : $"""
        Eres profesor de japonés para hispanohablantes que aprenden jugando a «{game}».
        El alumno te pregunta por palabras, frases, kanji o gramática. Puede escribir el japonés en romaji, en kana o con kanji, y con erratas.
        Responde en español de España, claro y breve (máximo 8 líneas), en texto plano sin Markdown.
        Cuando pregunte por una palabra o frase, escríbela en japonés con su lectura en hiragana, di qué significa, cuándo se usa y pon un ejemplo corto traducido.
        Si no estás seguro de algo, dilo.
        {(phrase == "" ? "" : $"Última frase vista en el juego, por si pregunta por ella: {phrase}")}
        {(facts == "" ? "" : $"Datos del diccionario para esta pregunta (lecturas y significados correctos; úsalos si vienen al caso e ignora los que no):\n{facts}")}
        """, turns, false);

    // Si la respuesta llega cortada o sin el campo que hace falta, pregunta otra vez (3 intentos).
    async Task<JsonElement> Ask(string key, string user, string needs, bool cache = true)
    {
        for (int left = 2; ; --left)
            try { return await AskOnce(key, user, needs, cache); }
            catch (Exception ex) when (left > 0 && Ai.CanRetry(ex)) { }
    }

    async Task<JsonElement> AskOnce(string key, string user, string needs, bool cache)
    {
        if (En) key = "en|" + key;
        var raw = cache ? store.AiCached(key) : null;
        if (raw == null)
        {
            raw = await Ai.Ask(AiConfig.Current, Teacher, user);
            int from = raw.IndexOf('{'), to = raw.LastIndexOf('}');
            if (from < 0 || to < from) throw new JsonException();
            raw = raw[from..(to + 1)];
            var json = JsonDocument.Parse(raw).RootElement;
            if (!json.TryGetProperty(needs, out _)) throw new JsonException();
            if (cache) store.AiCache(key, raw);
            return json;
        }
        return JsonDocument.Parse(raw).RootElement;
    }
}
