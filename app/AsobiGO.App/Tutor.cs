using System.Text.Json;
using System.Text.RegularExpressions;

namespace AsobiGO;

// Una parte de la frase y lo que se sabe de ella sin la IA.
// Extra: datos que solo ve la IA.
record Piece(string Ja, string Hint, string Extra = "");
record Example(string Ja, string Reading, string Meaning);

/* Explicaciones con la IA de config.json, en el idioma de la app. Todo queda en caché para no repetir. */
sealed class Tutor(Store store, string game, Dictionary<string, string> names)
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

    /* La app parte la frase y la IA explica cada parte; si se deja alguna, se pone lo que dice el diccionario. */
    public async Task<(string Translation, string Explanation)> Explain(string text, List<Piece> pieces, List<GrammarPoint> grammar, List<string> before)
    {
        // Las guardadas con versiones anteriores pueden saltarse partes: esas se piden otra vez.
        if (store.Cached(text) is { } hit && pieces.All(p => ("\n" + hit.Explanation).Contains($"\n{p.Ja}: "))) return hit;
        bool menu = text.Contains('／');
        var known = names.Where(n => text.Contains(n.Key) || before.Any(b => b.Contains(n.Key))).Select(n => $"{n.Key} = {n.Value}").ToList();
        var context = (En ? [
            menu ? "The text is a list of menu options or labels from the game, separated by ／: they are independent, not a sentence. Translate each one, in order, separated by \" / \", with the usual wording of a video game menu." : "It is a line of text from the game, usually dialogue.",
            known.Count == 0 ? "" : "Characters (names, not words; write them like this): " + string.Join(", ", known),
            before.Count == 0 || menu ? "" : "Previous lines, only to understand the context (do not translate them):\n" + string.Join("\n", before),
            grammar.Count == 0 ? "" : "Grammar in it: " + string.Join("; ", grammar.Select(g => $"{T(g.Name)}: {T(g.Es)}")),
        ] : new[] {
            menu ? "El texto es una lista de opciones de menú o rótulos del juego, separados por ／: son independientes, no una frase. Traduce cada uno, en orden, separados por « / », como se dirían en el menú de un videojuego." : "Es un texto del juego, normalmente un diálogo.",
            known.Count == 0 ? "" : "Personajes (son nombres, no palabras; escríbelos así): " + string.Join(", ", known),
            before.Count == 0 || menu ? "" : "Frases anteriores, solo para entender el contexto (no las traduzcas):\n" + string.Join("\n", before),
            grammar.Count == 0 ? "" : "Gramática que contiene: " + string.Join("; ", grammar.Select(g => $"{g.Name}: {g.Es}")),
        }).Where(l => l != "");
        var parts = string.Join("\n", pieces.Select((p, i) => $"{i + 1}. {p.Ja}" + (p.Hint == "" ? "" : $" → {p.Hint}") + (p.Extra == "" ? "" : $" [en inglés: {p.Extra}]")));
        var hidden = menu ? "" : string.Join(" ", Japanese.NoSubject(text));
        var subject = hidden == "" ? "" : En ? $"""
            "subject": the Japanese in "{hidden}" does not say who or what it is about. In one short sentence: who it probably refers to given the context, and, if that is not certain, who else it could be (I, you, he, she, they…). Do not pretend to be sure. The translation must fit this.

            """ : $"""
            "sujeto": en «{hidden}» el japonés no dice de quién o de qué habla. En una frase corta: a quién se refiere probablemente según el contexto y, si no es seguro, a quién más podría referirse (yo, tú, él, ella, ellos…). No finjas seguridad. La traducción tiene que encajar con esto.

            """;
        var json = await Ask($"frase|{text}", En ? $$"""
            Video game: {{game}}
            {{string.Join("\n", context)}}
            Sentence: {{text}}
            Parts of the sentence, with dictionary data:
            {{parts}}
            Return {{{(hidden == "" ? "" : "\"subject\": \"...\", ")}}"translation": "...", "parts": [{"n": 1, "ja": "...", "explanation": "..."}], "nuance": "..."}.
            {{subject}}"translation": a natural English translation, true to the character's tone.
            "parts": exactly {{pieces.Count}} items, one for each numbered part, in order and without skipping any, not even particles.
            "explanation": in English, one or two short sentences: what it means here and what it does in this sentence. If it is conjugated, which form it is.
            "nuance": one short sentence about the tone or register.
            Word meanings come from the dictionary data: when there are several, choose the one that fits the context and use that same one in the translation.
            Do not write readings or romaji.
            """ : $$"""
            Videojuego: {{game}}
            {{string.Join("\n", context)}}
            Frase: {{text}}
            Partes de la frase, con datos del diccionario:
            {{parts}}
            Devuelve {{{(hidden == "" ? "" : "\"sujeto\": \"...\", ")}}"traduccion": "...", "partes": [{"n": 1, "ja": "...", "explicacion": "..."}], "matiz": "..."}.
            {{subject}}"traduccion": traducción natural al español y fiel al tono del personaje.
            "partes": exactamente {{pieces.Count}} elementos, uno por cada parte numerada, en orden y sin saltarse ninguna, tampoco las partículas.
            "explicacion": una o dos frases cortas en español: qué significa aquí y qué hace en esta frase. Si está conjugada, qué forma es.
            "matiz": una frase corta sobre el tono o el registro.
            El significado de las palabras sale de los datos del diccionario: si hay varios, elige el que encaje con el contexto y usa ese mismo en la traducción.
            No escribas lecturas ni romaji.
            """, Translation, cache: false);
        var said = new string[pieces.Count];
        if (json.TryGetProperty(En ? "parts" : "partes", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var e in list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
            {
                // Vale el número si el texto coincide (sin la lectura que a veces le añade); si la IA se descuenta, manda el texto.
                var ja = Regex.Replace(Str(e, "ja"), @"\s*[(（].*$", "").Trim();
                int i = int.TryParse(Str(e, "n"), out var n) && n >= 1 && n <= pieces.Count && (ja == "" || pieces[n - 1].Ja == ja) ? n - 1 : pieces.FindIndex(p => p.Ja == ja);
                if (i >= 0) said[i] ??= Regex.Replace(Str(e, Explanation).Replace('\n', ' '), @"\s*[(（][ぁ-ヿ一-鿿～〜]+\s*[:\-,]\s*[A-Za-zāīūēō ]+[)）]", "").Trim(); // sin lecturas: se las inventa
            }
        var lines = pieces.Select((p, i) => $"{p.Ja}: {(string.IsNullOrEmpty(said[i]) ? p.Hint : said[i])}")
            .Append(hidden == "" ? "" : T("Sujeto omitido: el japonés no dice de quién habla; puede ser yo, tú, él…, según el contexto.") + (Str(json, En ? "subject" : "sujeto") is { Length: > 0 } who ? " " + T("La IA cree que:") + " " + who.Replace('\n', ' ') : ""))
            .Append(Str(json, En ? "nuance" : "matiz"));
        var result = (Str(json, Translation), string.Join("\n", lines.Where(l => l != "")));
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
        {(turns[^1].Image == null ? "" : "The image is the game's screen right now: answer about what it shows. If its dialogue matches the last sentence below, copy that sentence, which is exact; read anything else from the image and say so if you can't read it well. If they ask what they are seeing, describe the scene and what is happening. If they ask what it says, give the Japanese text, its reading and the full translation.")}
        {(phrase == "" ? "" : $"Last sentence seen in the game, in case they ask about it: {phrase}")}
        {(facts == "" ? "" : $"Dictionary data for this question (correct readings and meanings; use what is relevant and ignore the rest):\n{facts}")}
        """ : $"""
        Eres profesor de japonés para hispanohablantes que aprenden jugando a «{game}».
        El alumno te pregunta por palabras, frases, kanji o gramática. Puede escribir el japonés en romaji, en kana o con kanji, y con erratas.
        Responde en español de España, claro y breve (máximo 8 líneas), en texto plano sin Markdown.
        Cuando pregunte por una palabra o frase, escríbela en japonés con su lectura en hiragana, di qué significa, cuándo se usa y pon un ejemplo corto traducido.
        Si no estás seguro de algo, dilo.
        {(turns[^1].Image == null ? "" : "La imagen es la pantalla del juego ahora mismo: responde sobre lo que se ve en ella. Si su diálogo coincide con la última frase de abajo, copia esa frase, que es exacta; lo demás léelo de la imagen y avisa si no lo lees bien. Si pregunta qué está viendo, describe la escena y lo que pasa. Si pregunta qué pone, da el texto en japonés, su lectura y la traducción completa.")}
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
