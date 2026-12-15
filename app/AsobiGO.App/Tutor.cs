using System.Text.Json;

namespace AsobiGO;

record Example(string Ja, string Lectura, string Es);

/* Explicaciones con la IA de config.json. Todo queda en caché para no repetir. */
sealed class Tutor(Store store, string game)
{
    const string Teacher = """
        Eres profesor de japonés para hispanohablantes que aprenden jugando a un videojuego.
        El texto puede tener algún carácter mal reconocido; si es evidente, corrígelo en silencio.
        Escribe en español de España, claro y breve. Escribe el japonés con su lectura en hiragana entre paréntesis.
        Responde solo con un objeto JSON válido, sin texto alrededor.
        """;

    public async Task<(string Translation, string Explanation)> Explain(string text)
    {
        if (store.Cached(text) is { } hit) return hit;
        var json = await Ask($"frase|{text}", $$"""
            Juego: {{game}}
            Frase: {{text}}
            Devuelve {"traduccion": "...", "explicacion": "..."}.
            "traduccion": traducción natural y fiel al tono del personaje.
            "explicacion": entre 3 y 6 líneas cortas separadas por \n con la gramática necesaria para entender la frase:
            conjugaciones (qué forma es y cómo se construye), partículas y matices (registro, quién habla, expresiones hechas).
            """, "traduccion", cache: false);
        var result = (Str(json, "traduccion"), Str(json, "explicacion"));
        store.Cache(text, result.Item1, result.Item2);
        return result;
    }

    public async Task<(string Explanation, List<Example> Examples)> GrammarPoint(string point, string phrase)
    {
        var json = await Ask($"gramatica|{point}", $$"""
            Punto gramatical: {{point}}
            Frase del juego donde aparece: {{phrase}}
            Devuelve {"explicacion": "...", "ejemplos": [{"ja": "...", "lectura": "...", "es": "..."}]}.
            "explicacion": 2 a 4 líneas separadas por \n: qué significa, cómo se forma (con qué forma del verbo se une) y su registro.
            "ejemplos": 3 frases cortas y naturales de nivel sencillo que lo usen, con su lectura completa en hiragana y su traducción.
            """, "explicacion");
        return (Str(json, "explicacion"), Examples(json));
    }

    public async Task<List<Example>> WordExamples(string word, string reading, string meaning)
    {
        var json = await Ask($"palabra|{word}|{reading}", $$"""
            Palabra: {{word}} ({{reading}}), significado: {{meaning}}
            Devuelve {"ejemplos": [{"ja": "...", "lectura": "...", "es": "..."}]} con 3 frases cortas y naturales,
            de nivel sencillo, que usen esa palabra en contextos distintos, con su lectura completa en hiragana y su traducción.
            """, "ejemplos");
        return Examples(json);
    }

    static List<Example> Examples(JsonElement json) =>
        json.TryGetProperty("ejemplos", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => new Example(Str(e, "ja"), Str(e, "lectura"), Str(e, "es"))).ToList()
            : [];

    static string Str(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? ""
        : v.ValueKind == JsonValueKind.Array ? string.Join("\n", v.EnumerateArray()) : v.ToString();

    // Conversación libre: el alumno escribe en romaji, kana o español.
    public Task<string> Chat(List<Turn> turns, string phrase, string facts) => Ai.Ask(AiConfig.Current, $"""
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
